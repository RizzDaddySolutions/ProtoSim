using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ProtoSim.Core.Logic;

/// <summary>
/// Fills a program's parameter references (<c>{Name}</c> in block settings) with an instance's values.
/// A reference can be the whole setting (<c>{Level}</c>) or part of it (<c>{Unit}/Level</c>).
/// Write <c>{{</c> and <c>}}</c> for literal braces.
/// </summary>
public static partial class LogicBinding
{
    [GeneratedRegex(@"\{\{|\}\}|\{([^{}]*)\}")]
    private static partial Regex Reference();

    /// <summary>Names of the parameters a setting refers to.</summary>
    public static IEnumerable<string> References(string text)
    {
        foreach (Match m in Reference().Matches(text))
            if (m.Groups[1].Success) yield return m.Groups[1].Value.Trim();
    }

    /// <summary>
    /// The value each parameter takes in <paramref name="instance"/>: its argument, else the parameter's default.
    /// A value may itself refer to other parameters, e.g. a Tag parameter of <c>TANK{Tank Number}.LEVEL</c> with
    /// Tank Number = 14 becomes <c>TANK14.LEVEL</c>. Loops and unknown names are reported to <paramref name="problems"/>.
    /// </summary>
    public static Dictionary<string, string> Values(LogicProgram program, LogicInstance? instance, ICollection<string>? problems = null)
    {
        var raw = Raw(program, instance);
        var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var resolving = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknown = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var loops = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        string? Resolve(string name)
        {
            if (!raw.TryGetValue(name, out var text)) return null;
            if (resolved.TryGetValue(name, out var done)) return done;
            if (!resolving.Add(name)) { loops.Add(name); return string.Empty; }
            var value = Substitute(text, Resolve, unknown).Trim();
            resolving.Remove(name);
            resolved[name] = value;
            return value;
        }

        foreach (var name in raw.Keys) Resolve(name);
        if (problems != null)
        {
            foreach (var name in loops) problems.Add($"Parameter '{name}' refers to itself");
            foreach (var name in unknown) problems.Add(name.Length == 0 ? "A parameter value contains '{}'" : $"No parameter named '{name}'");
        }
        return resolved;
    }

    /// <summary>Each parameter's text before references are filled in: the instance's argument, else the default.</summary>
    public static Dictionary<string, string> Raw(LogicProgram program, LogicInstance? instance)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in program.Parameters)
        {
            var arg = instance?.Argument(p.Name).Trim() ?? string.Empty;
            values[p.Name] = arg.Length > 0 ? arg : p.Default.Trim();
        }
        return values;
    }

    /// <summary>Replaces the references in <paramref name="text"/>. Unknown names are reported and left empty.</summary>
    public static string Substitute(string text, IReadOnlyDictionary<string, string> values, ICollection<string>? unknown = null) =>
        Substitute(text, name => values.TryGetValue(name, out var v) ? v : null, unknown);

    /// <summary>Replaces the references in <paramref name="text"/> with what <paramref name="lookup"/> gives (null: unknown name).</summary>
    public static string Substitute(string text, Func<string, string?> lookup, ICollection<string>? unknown = null)
    {
        if (text.IndexOf('{') < 0 && text.IndexOf('}') < 0) return text;
        return Reference().Replace(text, m =>
        {
            if (m.Value == "{{") return "{";
            if (m.Value == "}}") return "}";
            var name = m.Groups[1].Value.Trim();
            if (lookup(name) is { } v) return v;
            unknown?.Add(name);
            return string.Empty;
        });
    }

    /// <summary>
    /// A copy of <paramref name="program"/> with every block setting filled in for <paramref name="instance"/>
    /// (null: parameter defaults), and the problems found: missing values, values of the wrong kind, unknown names.
    /// </summary>
    public static LogicProgram Bind(LogicProgram program, LogicInstance? instance, List<string> problems)
    {
        var values = Values(program, instance, problems);
        foreach (var p in program.Parameters)
        {
            var v = values[p.Name];
            if (v.Length == 0)
            {
                if (UsedBy(program, p.Name)) problems.Add($"Parameter '{p.Name}' has no value");
                continue;
            }
            if (p.Kind == LogicParameterKind.Number && !double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                problems.Add($"Parameter '{p.Name}': '{v}' is not a number");
            if (p.Kind == LogicParameterKind.Bool && ParseBool(v) == null)
                problems.Add($"Parameter '{p.Name}': '{v}' is not true or false");
            if (p.Kind == LogicParameterKind.Bool && ParseBool(v) is { } b) values[p.Name] = b ? "1" : "0";
        }

        var bound = program.Clone();
        bound.Blocks.RemoveAll(b => BlockLibrary.IsComment(b.Type));
        bound.Wires.RemoveAll(w => !bound.Blocks.Any(b => b.Id == w.FromBlock) || !bound.Blocks.Any(b => b.Id == w.ToBlock));
        var unknown = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var block in bound.Blocks)
            foreach (var key in block.Params.Keys.ToList())
                block.Params[key] = Substitute(block.Params[key], values, unknown);
        foreach (var name in unknown)
            problems.Add(name.Length == 0 ? "A setting contains '{}'" : $"No parameter named '{name}'");
        return bound;
    }

    /// <summary>
    /// Checks an instance before it runs: every parameter's value, with references filled in, and for Tag parameters
    /// whether the tag exists; then every block tag setting (which may build a tag name from parameters).
    /// </summary>
    public static InstanceCheck Check(LogicProgram program, LogicInstance? instance, ITagDirectory? tags)
    {
        var problems = new List<string>();
        var bound = Bind(program, instance, problems);
        var raw = Raw(program, instance);
        var values = Values(program, instance);
        var parameters = new List<ParameterCheck>();
        foreach (var p in program.Parameters)
        {
            var value = values[p.Name];
            string? problem = null;
            if (value.Length == 0) problem = UsedBy(program, p.Name) ? "No value" : null;
            else if (p.Kind == LogicParameterKind.Number && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) problem = $"'{value}' is not a number";
            else if (p.Kind == LogicParameterKind.Bool && ParseBool(value) == null) problem = $"'{value}' is not true or false";
            else if (p.Kind == LogicParameterKind.Tag && tags != null && tags.Find(value) == null) problem = $"No tag '{value}'";
            bool fromDefault = instance == null || instance.Argument(p.Name).Trim().Length == 0;
            parameters.Add(new ParameterCheck(p.Name, p.Kind, raw[p.Name], value, fromDefault, problem));
        }
        if (tags != null)
        {
            foreach (var block in bound.Blocks)
            {
                if (BlockLibrary.Find(block.Type) is not { } def) continue;
                foreach (var setting in def.Parameters.Where(d => d.Kind == ParamKind.Tag))
                {
                    var reference = block.Param(setting.Name).Trim();
                    if (reference.Length > 0 && tags.Find(reference) == null)
                    {
                        var title = block.Label.Length > 0 ? block.Label : def.DisplayName;
                        problems.Add($"{title}: no tag '{reference}'");
                    }
                }
            }
        }
        return new InstanceCheck(parameters, problems.Distinct().ToList());
    }

    public static bool? ParseBool(string text) => text.Trim().ToLowerInvariant() switch
    {
        "true" or "1" or "yes" or "on" => true,
        "false" or "0" or "no" or "off" => false,
        _ => null,
    };

    /// <summary>True when any block setting refers to the parameter. A comment's text doesn't count.</summary>
    public static bool UsedBy(LogicProgram program, string parameter) =>
        program.Blocks.Any(b => !BlockLibrary.IsComment(b.Type) && b.Params.Values.Any(v => References(v).Any(r => string.Equals(r, parameter, StringComparison.OrdinalIgnoreCase))));

    /// <summary>Renames <c>{old}</c> to <c>{new}</c> in every block setting.</summary>
    public static void RenameReferences(LogicProgram program, string oldName, string newName)
    {
        foreach (var block in program.Blocks)
        {
            foreach (var key in block.Params.Keys.ToList())
            {
                var text = block.Params[key];
                if (text.IndexOf('{') < 0) continue;
                block.Params[key] = Reference().Replace(text, m =>
                    m.Groups[1].Success && string.Equals(m.Groups[1].Value.Trim(), oldName, StringComparison.OrdinalIgnoreCase)
                        ? "{" + newName + "}" : m.Value);
            }
        }
    }

    /// <summary>A parameter reference as it is typed into a block setting.</summary>
    public static string Placeholder(string name) => "{" + name + "}";

    /// <summary><paramref name="wanted"/> without braces and surrounding spaces, usable as a parameter name.</summary>
    public static string CleanName(string wanted)
    {
        var sb = new StringBuilder();
        foreach (var c in wanted.Trim())
            if (c is not ('{' or '}')) sb.Append(c);
        return sb.ToString().Trim();
    }
}

/// <summary>One parameter of an instance as it will run.</summary>
/// <param name="Text">The value as typed (or the default), before references are filled in.</param>
/// <param name="Value">The value with references filled in, e.g. the tag name it resolves to.</param>
/// <param name="Problem">Why the value won't work (missing, not a number, no such tag), or null.</param>
public sealed record ParameterCheck(string Name, LogicParameterKind Kind, string Text, string Value, bool FromDefault, string? Problem);

/// <summary>What <see cref="LogicBinding.Check"/> found for one instance.</summary>
public sealed record InstanceCheck(IReadOnlyList<ParameterCheck> Parameters, IReadOnlyList<string> Problems)
{
    public bool IsOk => Problems.Count == 0 && Parameters.All(p => p.Problem == null);

    /// <summary>Every problem, one per line.</summary>
    public string Describe() => string.Join("\n",
        Parameters.Where(p => p.Problem != null).Select(p => $"{p.Name}: {p.Problem}")
            .Concat(Problems.Where(pr => !Parameters.Any(p => p.Problem != null && pr.Contains($"'{p.Name}'"))))
            .Distinct());
}

/// <summary>Project-level logic setup: programs, their instances and the engine scan rate.</summary>
public static class LogicSetup
{
    public const int DefaultScanMs = 100;
    public const int MinScanMs = 1;
    public const int MaxScanMs = 60_000;

    public static int ClampScanMs(int ms) => Math.Clamp(ms, MinScanMs, MaxScanMs);

    /// <summary>
    /// Brings logic from before programs had instances up to date: when <paramref name="instances"/> is null (an old
    /// file), every program gets one instance with the program's id, so it runs as before. When
    /// <paramref name="scanMs"/> is null, the engine takes the fastest of the old per-program scan intervals.
    /// </summary>
    public static (List<LogicInstance> Instances, int ScanMs) Migrate(IReadOnlyList<LogicProgram> programs, List<LogicInstance>? instances, int? scanMs)
    {
        var list = instances ?? programs.Select(p => new LogicInstance { Id = p.Id, Name = p.Name, ProgramId = p.Id }).ToList();
        int rate = scanMs ?? programs.Select(p => p.ScanMs).OfType<int>().Where(v => v > 0).DefaultIfEmpty(DefaultScanMs).Min();
        foreach (var p in programs) p.ScanMs = null;
        foreach (var i in list) i.Arguments = new Dictionary<string, string>(i.Arguments ?? [], StringComparer.OrdinalIgnoreCase);
        return (list, ClampScanMs(rate));
    }
}
