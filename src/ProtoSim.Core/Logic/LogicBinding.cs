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

    /// <summary>The value each parameter takes in <paramref name="instance"/>: its argument, else the parameter's default.</summary>
    public static Dictionary<string, string> Values(LogicProgram program, LogicInstance? instance)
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
    public static string Substitute(string text, IReadOnlyDictionary<string, string> values, ICollection<string>? unknown = null)
    {
        if (text.IndexOf('{') < 0 && text.IndexOf('}') < 0) return text;
        return Reference().Replace(text, m =>
        {
            if (m.Value == "{{") return "{";
            if (m.Value == "}}") return "}";
            var name = m.Groups[1].Value.Trim();
            if (values.TryGetValue(name, out var v)) return v;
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
        var values = Values(program, instance);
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
        var unknown = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var block in bound.Blocks)
            foreach (var key in block.Params.Keys.ToList())
                block.Params[key] = Substitute(block.Params[key], values, unknown);
        foreach (var name in unknown)
            problems.Add(name.Length == 0 ? "A setting contains '{}'" : $"No parameter named '{name}'");
        return bound;
    }

    public static bool? ParseBool(string text) => text.Trim().ToLowerInvariant() switch
    {
        "true" or "1" or "yes" or "on" => true,
        "false" or "0" or "no" or "off" => false,
        _ => null,
    };

    /// <summary>True when any block setting refers to the parameter.</summary>
    public static bool UsedBy(LogicProgram program, string parameter) =>
        program.Blocks.Any(b => b.Params.Values.Any(v => References(v).Any(r => string.Equals(r, parameter, StringComparison.OrdinalIgnoreCase))));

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
