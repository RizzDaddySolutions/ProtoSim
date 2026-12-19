using ProtoSim.Core.Data;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Protocols.Script;

public sealed class ScriptPlugin : IProtocolPlugin
{
    public string Id => "scripted";
    public string DisplayName => "Scripted device";
    public string Description => "Text request/reply device over TCP, UDP or a serial port, defined by rules with tag values in the replies: instruments, scales, barcode readers, legacy ASCII protocols.";
    public Type ServerSettingsType => typeof(ScriptSettings);
    public Type? ClientSettingsType => typeof(ScriptClientSettings);
    public Type? ClientRequestType => typeof(ScriptClientRequest);
    public object CreateClientSettings() => new ScriptClientSettings();
    public object CreateClientSettingsFor(object serverSettings)
    {
        var s = (ScriptSettings)serverSettings;
        return new ScriptClientSettings
        {
            Transport = s.Transport, Host = "127.0.0.1", Port = s.Port, PortName = s.PortName, BaudRate = s.BaudRate,
            DataBits = s.DataBits, Parity = s.Parity, StopBits = s.StopBits,
        };
    }
    public object CreateClientRequest() => new ScriptClientRequest();
    public IProtocolClient CreateClient(object clientSettings, ClientContext context) => new ScriptClient((ScriptClientSettings)clientSettings, context);
    public string DescribeClient(object clientSettings)
    {
        var s = (ScriptClientSettings)clientSettings;
        return s.Transport == ScriptTransport.Serial ? $"{s.PortName} {s.BaudRate}" : $"{s.Transport.ToString().ToUpperInvariant()} {s.Host}:{s.Port}";
    }
    /// <summary>Link addresses are literal request commands, not local script tag names.</summary>
    public bool SupportsLinks => true;
    public bool SupportsLinkWrites => false;

    public string LinkSourceAddress(object serverSettings, string tagAddress) =>
        throw new NotSupportedException("A scripted tag does not identify a request command; enter a device-specific read command.");

    public IReadOnlyList<LinkRead> CreateLinkReads(IReadOnlyList<LinkPoint> points)
    {
        var reads = new List<LinkRead>();
        for (int i = 0; i < points.Count; i++)
        {
            var command = (points[i].Address ?? string.Empty).Trim();
            if (command.Length == 0 || command.IndexOfAny(['\r', '\n']) >= 0)
                throw new FormatException("Enter one non-empty scripted read command per point.");
            reads.Add(new LinkRead(new ScriptClientRequest { Operation = ScriptClientOperation.Send, Commands = command }, [i])
            {
                Value = (_, row) => row.Raw == "no reply" ? null : row.Typed,
            });
        }
        return reads;
    }

    public string AddressHelp => "Server tags: " + ScriptDataModel.Help +
        @" Client tags: one read command per address, e.g. MEAS:TEMP?; escapes like \r, \n and \xHH are supported. The entire reply is the value; client tags are read-only.";
    public string DefaultTagAddress(int n) => $"Value{n}";

    public object CreateServerSettings(IEnumerable<object> existing)
    {
        var used = existing.OfType<ScriptSettings>().Select(s => s.Port).ToHashSet();
        int port = 10001;
        while (used.Contains(port)) port++;
        return new ScriptSettings { Port = port };
    }

    public IDeviceDataModel CreateDataModel(object serverSettings) => new ScriptDataModel();

    public IProtocolServer CreateServer(object serverSettings, IDeviceDataModel dataModel, ServerContext context)
    {
        var s = (ScriptSettings)serverSettings;
        var m = (ScriptDataModel)dataModel;
        return s.Transport switch
        {
            ScriptTransport.Udp => new ScriptUdpServer(s, m, context),
            ScriptTransport.Serial => new ScriptSerialServer(s, m, context),
            _ => new ScriptTcpServer(s, m, context),
        };
    }

    public IEnumerable<SimTag> CreateSampleTags()
    {
        yield return new SimTag
        {
            Name = "Temperature", Address = "Temperature", DataType = TagDataType.Float32, Description = "MEAS:TEMP?",
            Simulation = new SimulationSettings { Enabled = true, Kind = SimulationKind.RandomWalk, Min = 20, Max = 30, Step = 0.05, IntervalMs = 500 },
        };
        yield return new SimTag
        {
            Name = "Pressure", Address = "Pressure", DataType = TagDataType.Float32, Description = "MEAS:PRES?",
            Simulation = new SimulationSettings { Enabled = true, Kind = SimulationKind.Sine, Min = 990, Max = 1030, PeriodSeconds = 60, IntervalMs = 500 },
        };
        yield return new SimTag { Name = "Setpoint", Address = "Setpoint", DataType = TagDataType.Float64, Description = "SOUR:VOLT? / SOUR:VOLT <v>" };
        yield return new SimTag { Name = "Output", Address = "Output", DataType = TagDataType.Bool, Description = "OUTP? / OUTP ON|OFF" };
    }

    public string DescribeServer(object serverSettings)
    {
        var s = (ScriptSettings)serverSettings;
        return s.Transport switch
        {
            ScriptTransport.Serial => $"{s.PortName} {s.BaudRate} · scripted",
            ScriptTransport.Udp => $"{s.BindAddress}:{s.Port}/udp · scripted",
            _ => $"{s.BindAddress}:{s.Port}/tcp · scripted",
        };
    }
}
