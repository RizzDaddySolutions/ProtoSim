using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ProtoSim.Core.Data;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Core.Lookups;

/// <summary>
/// A fixed list of texts for the String tags whose name matches a pattern. With <see cref="Numbered"/>, the number in the
/// tag's name picks the value: with the pattern "PMP-x.CNDx.DESC" and first number 1, CND1 always holds the first value and
/// CND2 the second. Without it, each endpoint's matching tags take the values in the order they are listed.
/// </summary>
public sealed class LookupTable
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;

    /// <summary>Tag name patterns; a tag has to match one of them (see <see cref="LookupPattern"/>).</summary>
    public List<string> Patterns { get; set; } = [];

    /// <summary>Whether the number in the tag's name picks the value; otherwise the tags take the values in order.</summary>
    public bool Numbered { get; set; } = true;

    /// <summary>
    /// The number that picks the first value; a name without a number gets the first value too. New tables start at 0
    /// (<see cref="DefaultFirstNumber"/>), but project files from before this setting existed counted from 1.
    /// </summary>
    public int FirstNumber { get; set; } = 1;

    /// <summary>The first number of new tables, and of imported ones that don't say.</summary>
    public const int DefaultFirstNumber = 0;

    public List<string> Values { get; set; } = [];

    public LookupTable Clone() => new() { Id = Id, Name = Name, Patterns = [.. Patterns], Numbered = Numbered, FirstNumber = FirstNumber, Values = [.. Values] };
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
    /// placeholder (all its digits, so CND1x picks 12 in CND12); null when there is none.
    /// </summary>
    public bool Match(string name, out int? number)
    {
        number = null;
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

/// <summary>
/// A tag that matches a lookup table. <see cref="Number"/> is the number in its name, null without one or when the table
/// doesn't use numbers. <see cref="Value"/> is null when the table has no value for the tag.
/// </summary>
public sealed record LookupMatch(LookupTable Table, int? Number, string? Value)
{
    /// <summary>Why <paramref name="tag"/>, whose name matches, doesn't get its value from the table; null when it does.</summary>
    public string? Problem(SimTag tag) =>
        !LookupSet.CanLookUp(tag) ? tag.IsClientBound && tag.DataType == TagDataType.String ? "Uses a remote tag" : "Not a String tag"
        : Value != null ? null
        : Number is { } n ? $"No value for number {n}" : "No value left in the list";
}

/// <summary>A project's lookup tables, ready for matching. Doesn't change once made.</summary>
public sealed class LookupSet
{
    public static LookupSet Empty { get; } = new([]);

    private readonly (LookupTable Table, LookupPattern[] Patterns)[] _tables;

    public LookupSet(IEnumerable<LookupTable> tables) =>
        _tables = tables.Select(t => t.Clone())
            .Select(t => (t, t.Patterns.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => new LookupPattern(p)).ToArray())).ToArray();

    /// <summary>Only String tags with the internal source take their value from a table.</summary>
    internal static bool CanLookUp(SimTag tag) => tag.DataType == TagDataType.String && !tag.IsClientBound;

    /// <summary>The first table with a pattern that matches the name, by its index, and the number in the name; table -1 when there is none.</summary>
    private (int Table, int? Number) Find(string name)
    {
        for (int i = 0; i < _tables.Length; i++)
            foreach (var pattern in _tables[i].Patterns)
                if (pattern.Match(name, out var number))
                    return (i, number);
        return (-1, null);
    }

    /// <summary>
    /// The match of each of one endpoint's tags, null for tags no table matches. Takes all the endpoint's tags, in order,
    /// because a table without numbers hands out its values in that order.
    /// </summary>
    public IEnumerable<(SimTag Tag, LookupMatch? Match)> Match(IEnumerable<SimTag> tags)
    {
        var next = new int[_tables.Length];
        foreach (var tag in tags)
        {
            // Matching a name is much slower than this comparison, and names rarely change.
            if (tag.LookupKey is not { } key || !ReferenceEquals(key.Set, this) || key.Name != tag.Name)
                tag.LookupKey = key = (this, tag.Name, Find(tag.Name));
            if (key.Found.Table < 0) { yield return (tag, null); continue; }
            var table = _tables[key.Found.Table].Table;
            int? number = table.Numbered ? key.Found.Number : null;
            // Tags that can't take a value don't use one up.
            int index = table.Numbered ? (number ?? table.FirstNumber) - table.FirstNumber : CanLookUp(tag) ? next[key.Found.Table]++ : -1;
            yield return (tag, new(table, number, index >= 0 && index < table.Values.Count ? table.Values[index] : null));
        }
    }

    /// <summary>
    /// Marks each of one endpoint's tags with the value its table gives it, which also makes it read-only, and with
    /// <paramref name="writeValues"/> puts that value into the tag. Called a few times a second, so renamed tags and edited
    /// tables are picked up, and a value changed some other way is put back.
    /// </summary>
    public void Apply(IEnumerable<SimTag> tags, bool writeValues = true)
    {
        foreach (var (tag, match) in Match(tags))
        {
            if (match?.Value is not { } value || !CanLookUp(tag)) { tag.Lookup = null; continue; }
            if (tag.Lookup is not { } lookup || lookup.Value != value || lookup.Table != match.Table.Name) tag.Lookup = lookup = new(match.Table.Name, value);
            if (!writeValues || tag.Binding is not { } binding) continue;
            try
            {
                if (ValueConverter.Format(binding.Read()) != lookup.Value) binding.Write(lookup.Value);
            }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or InvalidOperationException) { }
        }
    }
}
