using ProtoSim.Core.Data;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Protocols.Iec61499;

/// <summary>
/// IEC 61499 management protocol: a client that writes and watches function block pins on a runtime
/// (EcoStruxure Automation Expert, 4diac FORTE, FBDK...), and a simulated device that answers the same commands.
/// </summary>
public sealed class Iec61499Plugin : IProtocolPlugin
{
    public string Id => "iec61499";
    public string DisplayName => "IEC 61499 device";
    public string Description =>
        "IEC 61499 management interface (XML commands over TCP 61499): write, force and watch function block pins as Resource.FB.Pin, trigger events and query FB instances.";
    public Type ServerSettingsType => typeof(Iec61499Settings);
    public string AddressHelp => Iec61499Address.Help;

    public string DefaultTagAddress(int n) => $"RES0.FB{n}.VALUE";

    public string SuggestTagAddress(IReadOnlyList<(string Address, TagDataType Type)> existing, TagDataType type, string nameHint)
    {
        var name = IProtocolPlugin.Slug(nameHint).Replace('-', '_');
        if (char.IsAsciiDigit(name[0])) name = "FB_" + name;
        return IProtocolPlugin.UniqueAddress($"RES0.{name}.VALUE", existing);
    }

    public object CreateServerSettings(IEnumerable<object> existing)
    {
        var used = existing.OfType<Iec61499Settings>().Select(s => s.Port).ToHashSet();
        int port = Iec61499Wire.DefaultPort;
        while (used.Contains(port)) port++;
        return new Iec61499Settings { Port = port };
    }

    public IDeviceDataModel CreateDataModel(object serverSettings) => new Iec61499DataModel();

    public IProtocolServer CreateServer(object serverSettings, IDeviceDataModel dataModel, ServerContext context) =>
        new Iec61499Device((Iec61499Settings)serverSettings, (Iec61499DataModel)dataModel, context);

    public IEnumerable<SimTag> CreateSampleTags()
    {
        yield return new SimTag
        {
            Name = "Tank level", Address = "RES0.TankLevel.PV", DataType = TagDataType.Float32, Description = "Output of an analog input FB (%)",
            Simulation = new SimulationSettings { Enabled = true, Kind = SimulationKind.Sine, Min = 20, Max = 80, PeriodSeconds = 60, IntervalMs = 500 },
        };
        yield return new SimTag { Name = "Pump start", Address = "RES0.PumpCtl.START", DataType = TagDataType.Bool, Description = "Data input; WRITE TRUE to start", Writable = true };
        yield return new SimTag { Name = "Pump speed setpoint", Address = "RES0.PumpCtl.SPEED_SP", DataType = TagDataType.Float32, Description = "Data input (%)", Writable = true };
        yield return new SimTag
        {
            Name = "Pump running", Address = "RES0.PumpCtl.RUNNING", DataType = TagDataType.Bool, Description = "Data output",
            Simulation = new SimulationSettings { Enabled = true, Kind = SimulationKind.Toggle, PeriodSeconds = 30, IntervalMs = 15_000 },
        };
        yield return new SimTag
        {
            Name = "Batch count", Address = "RES0.Line1.Counter.CV", DataType = TagDataType.Int32, Description = "Counter FB inside subapplication Line1",
            Simulation = new SimulationSettings { Enabled = true, Kind = SimulationKind.Counter, Min = 0, Max = 10_000, Step = 1, IntervalMs = 2000 },
        };
        yield return new SimTag { Name = "Reset", Address = "RES0.Line1.Counter.R", DataType = TagDataType.Int32, Description = "Event input; each trigger adds 1", Writable = true };
        yield return new SimTag { Name = "Recipe", Address = "RES0.Recipe.NAME", DataType = TagDataType.String, Description = "STRING data input", Writable = true };
    }

    public string DescribeServer(object serverSettings)
    {
        var s = (Iec61499Settings)serverSettings;
        return $"{s.BindAddress}:{s.Port}/tcp";
    }

    public string? ClientEndpointGroup => "Network";

    public string? ClientEndpoint(object serverSettings, string? serverHost)
    {
        var s = (Iec61499Settings)serverSettings;
        var host = LinkHost.IsLocal(s.BindAddress) || s.BindAddress == "::" ? serverHost ?? "localhost" : s.BindAddress;
        return $"{host}:{s.Port}";
    }

    // ---- Client ----

    public Type? ClientSettingsType => typeof(Iec61499ClientSettings);
    public Type? ClientRequestType => typeof(Iec61499Request);
    public object CreateClientSettings() => new Iec61499ClientSettings();
    public object CreateClientSettingsFor(object serverSettings) =>
        new Iec61499ClientSettings { Host = "127.0.0.1", Port = ((Iec61499Settings)serverSettings).Port };
    public object CreateClientRequest() => new Iec61499Request();
    public IProtocolClient CreateClient(object clientSettings, ClientContext context) => new Iec61499Client((Iec61499ClientSettings)clientSettings, context);
    public string DescribeClient(object clientSettings)
    {
        var s = (Iec61499ClientSettings)clientSettings;
        return $"{s.Host}:{s.Port}";
    }

    // ---- Network links: pins are read through watches and written with WRITE ----

    public bool SupportsLinks => true;

    public IReadOnlyList<LinkRead> CreateLinkReads(IReadOnlyList<LinkPoint> points)
    {
        var keys = points.Select(p => Iec61499Address.Parse(p.Address).Key).ToList();
        var reads = new List<LinkRead>();
        for (int start = 0; start < keys.Count; start += 64)
        {
            var chunk = Enumerable.Range(start, Math.Min(64, keys.Count - start)).ToList();
            reads.Add(new LinkRead(new Iec61499Request { Operation = Iec61499Operation.Read, Pins = string.Join(",", chunk.Select(i => keys[i])) }, chunk)
            {
                RowAddresses = chunk.Select(i => keys[i]).ToList(),
            });
        }
        return reads;
    }

    public object CreateLinkWrite(LinkPoint point, object value)
    {
        var a = Iec61499Address.Parse(point.Address);
        return new Iec61499Request
        {
            Operation = Iec61499Operation.Write,
            Pins = a.Key,
            Value = Iec61499Literal.Format(ValueConverter.Coerce(value, point.DataType), point.DataType),
        };
    }
}
