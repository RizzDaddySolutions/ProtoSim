using System.Text.Json.Serialization;

namespace ProtoSim.Core.Logic;

/// <summary>
/// A function block program: blocks wired together. A program is a template: it declares <see cref="Parameters"/>,
/// and block settings refer to them as <c>{Name}</c>. It runs once per <see cref="LogicInstance"/>, which supplies
/// the parameter values (usually tags), so one program can drive any number of identical pieces of equipment.
/// Saved with the project, and can be exported and imported on its own (<see cref="LogicExchange"/>).
/// </summary>
public sealed class LogicProgram
{
    /// <summary>Stable identity; instances refer to it.</summary>
    public string Id { get; set; } = LogicBlock.NewId();
    public string Name { get; set; } = "Program";

    /// <summary>When false, none of the program's instances run.</summary>
    public bool Enabled { get; set; } = true;

    public string Description { get; set; } = string.Empty;
    public List<LogicParameter> Parameters { get; set; } = [];
    public List<LogicBlock> Blocks { get; set; } = [];
    public List<LogicWire> Wires { get; set; } = [];

    /// <summary>Per-program scan interval from before the engine had one fixed scan rate. Read only to migrate old files.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ScanMs { get; set; }

    public LogicParameter? FindParameter(string name) =>
        Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>A deep copy, so the scan thread never sees edits half-made.</summary>
    public LogicProgram Clone() => new()
    {
        Id = Id,
        Name = Name,
        Enabled = Enabled,
        Description = Description,
        Parameters = Parameters.Select(p => p.Clone()).ToList(),
        Blocks = Blocks.Select(b => b.Clone()).ToList(),
        Wires = Wires.Select(w => w.Clone()).ToList(),
    };
}

public enum LogicParameterKind
{
    /// <summary>A "Device/Tag" reference.</summary>
    Tag,
    Number,
    Bool,
    Text,
}

/// <summary>An input of a program, filled in by each instance. Blocks use it as <c>{Name}</c> in any setting.</summary>
public sealed class LogicParameter
{
    public string Name { get; set; } = string.Empty;
    public LogicParameterKind Kind { get; set; } = LogicParameterKind.Tag;

    /// <summary>Used when an instance leaves the parameter empty. Empty means the instance must supply it.</summary>
    public string Default { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public LogicParameter Clone() => new() { Name = Name, Kind = Kind, Default = Default, Description = Description };
}

/// <summary>One running copy of a program with its own parameter values and its own block state.</summary>
public sealed class LogicInstance
{
    public string Id { get; set; } = LogicBlock.NewId();
    public string Name { get; set; } = "Instance";

    /// <summary><see cref="LogicProgram.Id"/> of the program this instance runs.</summary>
    public string ProgramId { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    /// <summary>Parameter values by parameter name; a missing or empty value uses the parameter's default.</summary>
    public Dictionary<string, string> Arguments { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string Argument(string name) => Arguments.TryGetValue(name, out var v) ? v : string.Empty;

    public LogicInstance Clone() => new()
    {
        Id = Id,
        Name = Name,
        ProgramId = ProgramId,
        Enabled = Enabled,
        Arguments = new Dictionary<string, string>(Arguments, StringComparer.OrdinalIgnoreCase),
    };
}

/// <summary>One block instance on the canvas.</summary>
public sealed class LogicBlock
{
    public string Id { get; set; } = NewId();
    public string Type { get; set; } = string.Empty;
    public double X { get; set; }
    public double Y { get; set; }

    /// <summary>Optional canvas size; zero uses the default size for this block type.</summary>
    public double Width { get; set; }
    public double Height { get; set; }

    /// <summary>Optional label shown in the block header instead of the type name.</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>
    /// Parameter values as invariant-culture text, keyed by parameter name.
    /// A value may refer to program parameters as <c>{Name}</c>; see <see cref="LogicBinding"/>.
    /// </summary>
    public Dictionary<string, string> Params { get; set; } = new(StringComparer.Ordinal);

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public string Param(string name, string fallback = "") => Params.TryGetValue(name, out var v) ? v : fallback;

    public LogicBlock Clone() => new()
    {
        Id = Id, Type = Type, X = X, Y = Y, Width = Width, Height = Height, Label = Label,
        Params = new Dictionary<string, string>(Params, StringComparer.Ordinal),
    };
}

/// <summary>A connection from one block's output to another block's input.</summary>
public sealed class LogicWire
{
    public string FromBlock { get; set; } = string.Empty;
    public string FromPort { get; set; } = string.Empty;
    public string ToBlock { get; set; } = string.Empty;
    public string ToPort { get; set; } = string.Empty;

    public LogicWire Clone() => new() { FromBlock = FromBlock, FromPort = FromPort, ToBlock = ToBlock, ToPort = ToPort };
}

/// <summary>Finds tags anywhere in the project by "Device/Tag" reference. Must be safe to call from the scan thread.</summary>
public interface ITagDirectory
{
    Simulation.SimTag? Find(string reference);
}

public static class TagNames
{
    /// <summary>
    /// Adds each tag under its bare name (e.g. <c>TANK14.LEVEL</c>) when no other tag in the project has that name,
    /// so a reference doesn't need the device when the name alone is unambiguous.
    /// </summary>
    public static void AddUnique(Dictionary<string, Simulation.SimTag> map, IEnumerable<Simulation.SimTag> tags)
    {
        foreach (var g in tags.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            if (g.Count() == 1 && g.Key.Length > 0) map.TryAdd(g.Key, g.First());
    }
}
