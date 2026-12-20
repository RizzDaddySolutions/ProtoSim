using ProtoSim.Core.Data;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Protocols.Modicon;

/// <summary>
/// An emulated Schneider Electric Modicon M580: runs a program imported from a Control Expert export (.XEF/.ZEF) and
/// serves its memory over Modbus TCP (%MW = holding registers, %M = coils) and UMAS, so SCADA, OFS and HMIs connect
/// as they would to the real controller.
/// </summary>
public sealed class M580Plugin : IProtocolPlugin
{
    public string Id => "modicon-m580";
    public string DisplayName => "Modicon M580 (emulated PLC)";
    public string Description =>
        "Emulates a Schneider Electric M580 running a program imported from Control Expert (.XEF or .ZEF export, ST sections). Clients connect over Modbus TCP (port 502, %MW = holding registers, %M = coils) or UMAS (function code 90, used by OFS and Control Expert).";

    public Type ServerSettingsType => typeof(M580Settings);

    public string AddressHelp =>
        "A variable of the imported program (Pump1.Speed, Levels[3], Timer1.ET) or an address: %MW100, %M10, %MD20 (DINT), %MF30 (REAL), %MW5.3 (bit 3), %S6, %SW30, %I0.1.2, %IW0.2.0.";

    public string DefaultTagAddress(int n) => $"%MW{100 + n}";

    public string SuggestTagAddress(IReadOnlyList<(string Address, TagDataType Type)> existing, TagDataType type, string nameHint)
    {
        var used = new HashSet<int>();
        foreach (var (address, t) in existing)
        {
            var a = address.Trim().ToUpperInvariant();
            if (!a.StartsWith("%MW", StringComparison.Ordinal) || !int.TryParse(a[3..].Split('.')[0], out int n)) continue;
            int words = Math.Max(1, RegisterCodec.WordCount(t == TagDataType.String ? TagDataType.UInt16 : t));
            for (int i = 0; i < words; i++) used.Add(n + i);
        }
        if (type == TagDataType.Bool)
        {
            var bits = existing.Select(e => e.Address.Trim().ToUpperInvariant()).ToHashSet();
            for (int n = 0; ; n++) if (!bits.Contains($"%M{n}")) return $"%M{n}";
        }
        int need = Math.Max(1, RegisterCodec.WordCount(type == TagDataType.String ? TagDataType.UInt16 : type));
        for (int start = 100; ; start += need)
            if (Enumerable.Range(start, need).All(i => !used.Contains(i))) return $"%MW{start}";
    }

    public object CreateServerSettings(IEnumerable<object> existing)
    {
        var used = existing.OfType<Core.Protocols.ITcpServerSettings>().Select(s => s.Port).ToHashSet();
        int port = 502;
        while (used.Contains(port)) port = port == 502 ? 5020 : port + 1;
        return new M580Settings { Port = port };
    }

    public IDeviceDataModel CreateDataModel(object serverSettings) => new M580DataModel((M580Settings)serverSettings);

    public IProtocolServer CreateServer(object serverSettings, IDeviceDataModel dataModel, ServerContext context) =>
        new M580Server((M580Settings)serverSettings, (M580DataModel)dataModel, context);

    public IEnumerable<SimTag> CreateSampleTags()
    {
        yield return new SimTag { Name = "Setpoint", Address = "%MW100", DataType = TagDataType.Int16, Description = "Writable by clients", Writable = true };
        yield return new SimTag { Name = "Start command", Address = "%M10", DataType = TagDataType.Bool, Description = "Writable by clients", Writable = true };
    }

    public string DescribeServer(object serverSettings)
    {
        var s = (M580Settings)serverSettings;
        var program = string.IsNullOrEmpty(s.ProgramFileName) ? "no program" : s.ProgramFileName;
        return $"{s.BindAddress}:{s.Port} · {program}";
    }

    public string? ClientEndpointGroup => "Network";

    public string? ClientEndpoint(object serverSettings, string? serverHost)
    {
        var s = (M580Settings)serverSettings;
        var host = LinkHost.IsLocal(s.BindAddress) || s.BindAddress == "::" ? serverHost ?? "localhost" : s.BindAddress;
        return $"{host}:{s.Port}";
    }
}
