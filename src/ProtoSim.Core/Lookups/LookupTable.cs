using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ProtoSim.Core.Data;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Core.Lookups;

/// <summary>
/// A fixed list of texts for the String tags whose name matches a pattern. The number in the tag's name picks the value:
/// with the pattern "PMP-xx.CNDx.DESC", CND1 always holds the first value and CND2 the second.
/// </summary>
public sealed class LookupTable
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;

    /// <summary>Tag name patterns; a tag has to match one of them (see <see cref="LookupPattern"/>).</summary>
    public List<string> Patterns { get; set; } = [];

    /// <summary>The values in order: number 1 in the tag's name picks the first.</summary>
    public List<string> Values { get; set; } = [];

    public LookupTable Clone() => new() { Id = Id, Name = Name, Patterns = [.. Patterns], Values = [.. Values] };
}

/// <summary>The value a lookup table gives a tag, and the table's name to tell the user where it comes from.</summary>
public sealed record LookupValue(string Table, string Value);

/// <summary>
/// A tag name pattern: x or # is one digit, * is any text, and everything else is itself (upper and lower case are the
/// same, except that only a lower-case x is a digit). A lower-case x also matches the letter x, so names such as "Max" can
/// be written as they are. The web UI's lookups.js matches the same way.
/// </summary>
public sealed class LookupPattern
{
    private readonly Regex _regex;

    public LookupPattern(string pattern)
    {
        var sb = new StringBuilder("^");
        var text = pattern.Trim();
        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            if (c is 'x' or '#')
            {
                sb.Append('(');
                for (; i < text.Length && text[i] is 'x' or '#'; i++) sb.Append(text[i] == 'x' ? "[0-9x]" : "[0-9]");
                sb.Append(')');
                continue;
            }
            sb.Append(c == '*' ? ".*" : Regex.Escape(c.ToString()));
            i++;
        }
        // The time limit is for patterns with many asterisks, which could otherwise take very long on a long name.
        _regex = new Regex(sb.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromMilliseconds(100));
    }

    /// <summary>
    /// Whether <paramref name="name"/> matches. <paramref name="number"/> is the number in the name at the pattern's last
    /// digit placeholder (all its digits, so CND1x picks 12 in CND12); null when the pattern has none.
    /// </summary>
    public bool Match(string name, out int? number)
    {
        number = null;
        Match m;
        try { m = _regex.Match(name); }
        catch (RegexMatchTimeoutException) { return false; }
        if (!m.Success) return false;
        for (int g = m.Groups.Count - 1; g > 0; g--)
        {
            var group = m.Groups[g];
            if (!group.Value.All(char.IsAsciiDigit)) continue; // an x that was the letter x
            int start = group.Index, end = group.Index + group.Length;
            while (start > 0 && char.IsAsciiDigit(name[start - 1])) start--;
            while (end < name.Length && char.IsAsciiDigit(name[end])) end++;
            if (int.TryParse(name.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out int n)) number = n;
            break;
        }
        return true;
    }
}

/// <summary>A tag that matches a lookup table. <see cref="Value"/> is null when the table has no value for its number.</summary>
public sealed record LookupMatch(LookupTable Table, int? Number, string? Value)
{
    /// <summary>Why <paramref name="tag"/>, whose name matches, doesn't get its value from the table; null when it does.</summary>
    public string? Problem(SimTag tag) =>
        tag.DataType != TagDataType.String ? "Not a String tag"
        : tag.IsClientBound ? "Uses a remote tag"
        : Number == null ? "The pattern has no x or #"
        : Value == null ? $"No value for number {Number}" : null;
}

/// <summary>A project's lookup tables, ready for matching. Doesn't change once made.</summary>
public sealed class LookupSet
{
    public static LookupSet Empty { get; } = new([]);

    private readonly (LookupTable Table, LookupPattern[] Patterns)[] _tables;

    public LookupSet(IEnumerable<LookupTable> tables) =>
        _tables = tables.Select(t => t.Clone())
            .Select(t => (t, t.Patterns.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => new LookupPattern(p)).ToArray())).ToArray();

    /// <summary>The first table with a pattern that matches the tag's name; null when there is none.</summary>
    public LookupMatch? Match(string name)
    {
        foreach (var (table, patterns) in _tables)
            foreach (var pattern in patterns)
                if (pattern.Match(name, out var number))
                    return new(table, number, number is { } n && n >= 1 && n <= table.Values.Count ? table.Values[n - 1] : null);
        return null;
    }

    /// <summary>The match for a tag. Only String tags with the internal source take their value from a table.</summary>
    public LookupMatch? Match(SimTag tag) =>
        _tables.Length == 0 || tag.DataType != TagDataType.String || tag.IsClientBound ? null : Match(tag.Name);

    /// <summary>
    /// Marks each tag with the value its table gives it, which also makes it read-only, and with
    /// <paramref name="writeValues"/> puts that value into the tag. Called a few times a second, so renamed tags and edited
    /// tables are picked up, and a value changed some other way is put back.
    /// </summary>
    public void Apply(IEnumerable<SimTag> tags, bool writeValues = true)
    {
        foreach (var tag in tags)
        {
            // Matching a name is much slower than this comparison, and names rarely change.
            var key = (this, tag.Name, tag.DataType, tag.IsClientBound);
            if (!key.Equals(tag.LookupKey))
            {
                tag.LookupKey = key;
                tag.Lookup = Match(tag) is { Value: { } value } match ? new LookupValue(match.Table.Name, value) : null;
            }
            if (!writeValues || tag.Lookup is not { } lookup || tag.Binding is not { } binding) continue;
            try
            {
                if (ValueConverter.Format(binding.Read()) != lookup.Value) binding.Write(lookup.Value);
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or InvalidOperationException) { }
        }
    }
}
