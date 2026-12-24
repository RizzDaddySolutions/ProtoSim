using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ProtoSim.Core.Data;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Core.Lookups;

/// <summary>
/// A fixed list of texts for the String tags whose name matches a pattern. The number in the tag's name picks the value:
/// with the pattern "PMP-xx.CNDx.DESC", CND0 always holds the first value and CND1 the second.
/// </summary>
public sealed class LookupTable
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;

    /// <summary>Tag name patterns; a tag has to match one of them (see <see cref="LookupPattern"/>).</summary>
    public List<string> Patterns { get; set; } = [];

    /// <summary>The values in order: number 0 in the tag's name, or no number, picks the first.</summary>
    public List<string> Values { get; set; } = [];

    public LookupTable Clone() => new() { Id = Id, Name = Name, Patterns = [.. Patterns], Values = [.. Values] };
}

/// <summary>The value a lookup table gives a tag, and the table's name to tell the user where it comes from.</summary>
public sealed record LookupValue(string Table, string Value);

/// <summary>
/// A tag name pattern: x or # is a number of any length, which may also be missing (several in a row are one number), * is
/// any text, and everything else is itself (upper and lower case are the same, except that only a lower-case x is a number).
/// A lower-case x also matches the letter x, so names such as "Max" can be written as they are. The web UI's
/// lookupmatch.js matches the same way.
/// </summary>
public sealed class LookupPattern
{
    /// <summary>With a number at every placeholder, and with numbers that may be missing. The first is preferred, so that an * doesn't swallow the number.</summary>
    private readonly Regex _numbered, _optional;

    /// <summary>For each placeholder, how many letters x it stands for when it isn't a number.</summary>
    private readonly List<int> _letters = [];

    public LookupPattern(string pattern)
    {
        var numbered = new StringBuilder("^");
        var optional = new StringBuilder("^");
        var text = pattern.Trim();
        for (int i = 0; i < text.Length;)
        {
            char c = text[i];
            if (c is 'x' or '#')
            {
                int start = i;
                while (i < text.Length && text[i] is 'x' or '#') i++;
                int letters = text.AsSpan(start, i - start).Contains('#') ? 0 : i - start;
                _letters.Add(letters);
                // Letters before the number are for names such as Max1, written as Maxx.
                numbered.Append(letters == 0 ? "([0-9]+)" : $"(x{{0,{letters - 1}}}[0-9]+|x{{{letters}}})");
                optional.Append(letters == 0 ? "([0-9]*)" : $"(x{{0,{letters}}}[0-9]*)");
                continue;
            }
            var part = c == '*' ? ".*" : Regex.Escape(c.ToString());
            numbered.Append(part);
            optional.Append(part);
            i++;
        }
        // The time limit is for patterns with many asterisks, which could otherwise take very long on a long name.
        Regex Compile(StringBuilder sb) =>
            new(sb.Append('$').ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromMilliseconds(100));
        _numbered = Compile(numbered);
        _optional = Compile(optional);
    }

    /// <summary>
    /// Whether <paramref name="name"/> matches. <paramref name="number"/> is the number in the name at the pattern's last
    /// placeholder (all its digits, so CND1x picks 12 in CND12); 0 when there is none.
    /// </summary>
    public bool Match(string name, out int number)
    {
        number = 0;
        Match m;
        try
        {
            m = _numbered.Match(name);
            if (!m.Success) m = _optional.Match(name);
        }
        catch (RegexMatchTimeoutException) { return false; }
        if (!m.Success) return false;
        for (int g = m.Groups.Count - 1; g > 0; g--)
        {
            var group = m.Groups[g];
            int start = group.Index + group.Length, end = start;
            bool hasDigits = group.Length > 0 && char.IsAsciiDigit(name[start - 1]);
            if (!hasDigits && group.Length > 0 && group.Length == _letters[g - 1]) continue; // an x that was the letter x
            while (start > 0 && char.IsAsciiDigit(name[start - 1])) start--;
            while (end < name.Length && char.IsAsciiDigit(name[end])) end++;
            if (end > start) number = int.TryParse(name.AsSpan(start, end - start), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : int.MaxValue;
            break;
        }
        return true;
    }
}

/// <summary>A tag that matches a lookup table. <see cref="Value"/> is null when the table has no value for its number.</summary>
public sealed record LookupMatch(LookupTable Table, int Number, string? Value)
{
    /// <summary>Why <paramref name="tag"/>, whose name matches, doesn't get its value from the table; null when it does.</summary>
    public string? Problem(SimTag tag) =>
        tag.DataType != TagDataType.String ? "Not a String tag"
        : tag.IsClientBound ? "Uses a remote tag"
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
                    return new(table, number, number < table.Values.Count ? table.Values[number] : null);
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
