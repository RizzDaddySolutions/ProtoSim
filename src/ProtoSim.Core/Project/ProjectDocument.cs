using System.Text.Json;
using System.Text.Json.Serialization;
using ProtoSim.Core.Data;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Core.Project;

/// <summary>On-disk project format (.psim, JSON).</summary>
public sealed class ProjectDocument : IJsonOnDeserialized
{
    public int Version { get; set; } = 1;
    public List<DeviceDocument> Devices { get; set; } = [];

    /// <summary>Protocol clients and their remote tag tables.</summary>
    public List<ClientDocument> Clients { get; set; } = [];

    /// <summary>Legacy network links, read only for migration to clients and endpoint source references.</summary>
    public List<Network.LinkDocument> Links { get; set; } = [];

    /// <summary>Function block programs that wire tags across devices. They run through <see cref="LogicInstances"/>.</summary>
    public List<Logic.LogicProgram> Logic { get; set; } = [];

    private List<Logic.LogicInstance>? _logicInstances;
    private int? _logicScanMs;

    /// <summary>The running copies of <see cref="Logic"/> programs, each with its own parameter values (tags).</summary>
    public List<Logic.LogicInstance> LogicInstances
    {
        get => _logicInstances ??= [];
        set => _logicInstances = value;
    }

    /// <summary>The logic engine's fixed scan interval in milliseconds.</summary>
    public int LogicScanMs
    {
        get => _logicScanMs ?? ProtoSim.Core.Logic.LogicSetup.DefaultScanMs;
        set => _logicScanMs = value;
    }

    /// <summary>Start the logic engine when the project opens.</summary>
    public bool LogicAutoRun { get; set; }

    /// <summary>The equipment model: nested nodes with project tags assigned to them.</summary>
    public List<Equipment.EquipmentNode> Equipment { get; set; } = [];

    /// <summary>Dashboards of simulation panels generated from <see cref="Equipment"/> nodes.</summary>
    public List<Equipment.Dashboard> Dashboards { get; set; } = [];

    /// <summary>Fixed lists of values for the String tags whose names match a pattern.</summary>
    public List<Lookups.LookupTable> LookupTables { get; set; } = [];

    /// <summary>Files from before program instances: every program gets one instance, and the engine its fastest scan rate.</summary>
    void IJsonOnDeserialized.OnDeserialized()
    {
        var (instances, scanMs) = ProtoSim.Core.Logic.LogicSetup.Migrate(Logic, _logicInstances, _logicScanMs);
        _logicInstances = instances;
        _logicScanMs = scanMs;
    }
}

public sealed class DeviceDocument
{
    public string PluginId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool AutoStart { get; set; }

    /// <summary>Name of the collapsible group the device is listed in; null when it isn't in one.</summary>
    public string? Group { get; set; }

    public JsonElement? Settings { get; set; }
    public FaultSettings Faults { get; set; } = new();
    public List<TagDocument> Tags { get; set; } = [];

    /// <summary>Non-zero values per area, keyed by area short name.</summary>
    public Dictionary<string, Dictionary<int, ushort>> Data { get; set; } = [];

    /// <summary>Scenario script text; null in files from before scenarios existed.</summary>
    public string? Scenario { get; set; }
}

public sealed class TagDocument
{
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public TagDataType DataType { get; set; }
    public WordOrder WordOrder { get; set; }
    public string Description { get; set; } = string.Empty;
    public SimulationSettings Simulation { get; set; } = new();
    public string? ClientId { get; set; }
    public string? ClientTagId { get; set; }

    /// <summary>Whether external clients may write the tag. Off by default, also in files from before the setting existed.</summary>
    public bool Writable { get; set; }

    /// <summary>
    /// Last value of a non-simulated tag. Needed for protocols whose memory isn't
    /// saved as register tables (e.g. OPC UA); harmless duplication for Modbus.
    /// </summary>
    public string? Value { get; set; }

    public static TagDocument From(SimTag t)
    {
        string? value = null;
        if (!t.IsSimulated && t.Binding is { } b)
        {
            try { value = ValueConverter.Format(b.Read()); } catch (Exception) { }
        }
        return new()
        {
            Name = t.Name,
            Address = t.Address,
            DataType = t.DataType,
            WordOrder = t.WordOrder,
            Description = t.Description,
            Simulation = t.Simulation.Clone(),
            Writable = t.Writable,
            ClientId = t.ClientId,
            ClientTagId = t.ClientTagId,
            Value = value,
        };
    }

    public SimTag ToTag() => new()
    {
        Name = Name,
        Address = Address,
        DataType = DataType,
        WordOrder = WordOrder,
        Description = Description,
        Simulation = Simulation.Clone(),
        Writable = Writable,
        ClientId = ClientId,
        ClientTagId = ClientTagId,
    };
}

public sealed class ClientDocument
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public List<ClientTagDocument> Tags { get; set; } = [];
    public string PluginId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public JsonElement? Settings { get; set; }
    public JsonElement? Request { get; set; }
    public int PollIntervalMs { get; set; } = 1000;

    /// <summary>Start polling when the project opens.</summary>
    public bool AutoPoll { get; set; }

    /// <summary>Result rows copied into project tags.</summary>
    public List<ClientTagMapping> Mappings { get; set; } = [];
}

/// <summary>Word order moved from each tag to the device settings (Modbus); helpers for the change.</summary>
public static class DeviceWordOrder
{
    /// <summary>The order a tag's value is really encoded with: the device's when it sets one, else the tag's own.</summary>
    public static WordOrder Effective(object settings, SimTag tag) => settings is IWordOrderSettings w ? w.WordOrder : tag.WordOrder;

    /// <summary>
    /// Files from before the device setting kept the order on each tag. When <paramref name="json"/> has no word order,
    /// the device takes the order most of its multi-register tags used, so their values keep their meaning.
    /// </summary>
    public static void Migrate(object settings, JsonElement? json, IEnumerable<TagDocument> tags)
    {
        if (settings is not IWordOrderSettings w) return;
        if (json is { ValueKind: JsonValueKind.Object } e &&
            e.EnumerateObject().Any(p => p.Name.Equals(nameof(IWordOrderSettings.WordOrder), StringComparison.OrdinalIgnoreCase))) return;
        var used = tags.Where(t => t.DataType is TagDataType.Int32 or TagDataType.UInt32 or TagDataType.Int64
                or TagDataType.UInt64 or TagDataType.Float32 or TagDataType.Float64)
            .GroupBy(t => t.WordOrder).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (used != null) w.WordOrder = used.Key;
    }
}

public static class ProjectSerializer
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static async Task SaveAsync(ProjectDocument doc, string path)
    {
        await using var stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, doc, Options);
    }

    public static async Task<ProjectDocument> LoadAsync(string path)
    {
        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<ProjectDocument>(stream, Options)
               ?? throw new InvalidDataException("Project file is empty.");
    }

    public static JsonElement ToElement(object value) => JsonSerializer.SerializeToElement(value, value.GetType(), Options);

    /// <summary>Deserializes into <paramref name="type"/>, or returns null when there is nothing to read.</summary>
    public static object? FromElement(JsonElement? element, Type type) =>
        element is { ValueKind: JsonValueKind.Object } e ? e.Deserialize(type, Options) : null;
}
