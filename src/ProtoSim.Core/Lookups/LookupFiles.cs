using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProtoSim.Core.Logic;

namespace ProtoSim.Core.Lookups;

/// <summary>What importing lookup tables did.</summary>
public sealed record LookupImportResult(int Added, int Replaced);

/// <summary>
/// Exports and imports lookup tables as CSV (one row per value) or JSON. The web UI's lookups.js reads and writes the
/// same files.
/// </summary>
public static class LookupFiles
{
    /// <summary>Separates a table's patterns in one CSV cell.</summary>
    public const char PatternSeparator = '|';

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class TableFile
    {
        public string? Name { get; set; }
        public List<string>? Patterns { get; set; }

        /// <summary>Accepted instead of <see cref="Patterns"/> for a table with one pattern; never written.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Pattern { get; set; }
        public List<string>? Values { get; set; }
    }

    private sealed class FileShape
    {
        public List<TableFile>? LookupTables { get; set; }
    }

    // ---- Writing ----

    public static string Write(IEnumerable<LookupTable> tables, bool json)
    {
        if (json)
            return JsonSerializer.Serialize(new FileShape
            {
                LookupTables = tables.Select(t => new TableFile { Name = t.Name, Patterns = t.Patterns, Values = t.Values }).ToList(),
            }, Json);

        var sb = new StringBuilder("Table,Pattern,Number,Value\r\n");
        foreach (var t in tables)
        {
            var start = Quote(t.Name) + "," + Quote(string.Join(PatternSeparator, t.Patterns)) + ",";
            // A table without values still gets a row, so it comes back.
            if (t.Values.Count == 0) sb.Append(start).Append(",\r\n");
            for (int i = 0; i < t.Values.Count; i++)
                sb.Append(start).Append((i + 1).ToString(CultureInfo.InvariantCulture)).Append(',').Append(Quote(t.Values[i])).Append("\r\n");
        }
        return sb.ToString();
    }

    private static string Quote(string s) => s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    // ---- Reading ----

    /// <summary>Reads a file's tables. Throws <see cref="InvalidDataException"/> with a readable message when it can't.</summary>
    public static List<LookupTable> Read(string text)
    {
        text = text.TrimStart('\uFEFF');
        var start = text.TrimStart();
        var tables = start.StartsWith('{') || start.StartsWith('[') ? ReadJson(start) : ReadCsv(text);
        return tables.Count > 0 ? tables : throw new InvalidDataException("The file contains no lookup tables.");
    }

    private static List<LookupTable> ReadJson(string text)
    {
        List<TableFile>? files;
        try
        {
            files = text.StartsWith('[')
                ? JsonSerializer.Deserialize<List<TableFile>>(text, Json)
                : JsonSerializer.Deserialize<FileShape>(text, Json)?.LookupTables;
        }
        catch (JsonException ex) { throw new InvalidDataException($"Not a valid lookup table JSON file: {ex.Message}"); }
        var tables = new List<LookupTable>();
        foreach (var f in files ?? [])
        {
            if (f == null) continue;
            var patterns = Clean((f.Patterns ?? []).Append(f.Pattern));
            var name = f.Name?.Trim() is { Length: > 0 } n ? n : patterns.FirstOrDefault();
            if (name == null) throw new InvalidDataException("Every lookup table in the JSON file needs a name or a pattern.");
            var table = Table(tables, name);
            table.Patterns = Clean(table.Patterns.Concat(patterns));
            table.Values.AddRange((f.Values ?? []).Select(v => v ?? string.Empty));
        }
        return tables;
    }

    private static List<LookupTable> ReadCsv(string text)
    {
        var rows = LogicExchange.ReadCsv(text).Where(r => r.Any(c => c.Trim().Length > 0)).ToList();
        if (rows.Count == 0) return [];
        var header = rows[0].Select(c => c.Trim()).ToList();
        int Column(string name) => header.FindIndex(c => c.Equals(name, StringComparison.OrdinalIgnoreCase));
        int nameAt = Column("Table"), patternAt = Column("Pattern"), numberAt = Column("Number"), valueAt = Column("Value");
        if (patternAt < 0 || valueAt < 0) throw new InvalidDataException("CSV must have at least Pattern and Value columns.");

        var tables = new List<LookupTable>();
        foreach (var row in rows.Skip(1))
        {
            string Cell(int at) => at >= 0 && at < row.Count ? row[at] : string.Empty;
            var patterns = Clean(Cell(patternAt).Split(PatternSeparator));
            var name = Cell(nameAt).Trim();
            if (name.Length == 0) name = patterns.FirstOrDefault() ?? throw new InvalidDataException("Every CSV row needs a table name or a pattern.");
            var table = Table(tables, name);
            table.Patterns = Clean(table.Patterns.Concat(patterns));

            var number = Cell(numberAt).Trim();
            var value = Cell(valueAt);
            if (number.Length == 0)
            {
                if (value.Length > 0) table.Values.Add(value); // no number: the next value
                continue;
            }
            if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n is < 1 or > MaxValues)
                throw new InvalidDataException($"'{number}' in table '{name}' isn't a valid number. Use whole numbers from 1 to {MaxValues}.");
            while (table.Values.Count < n) table.Values.Add(string.Empty);
            table.Values[n - 1] = value;
        }
        return tables;
    }

    private const int MaxValues = 10_000;

    private static LookupTable Table(List<LookupTable> tables, string name)
    {
        var table = tables.FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (table == null) tables.Add(table = new LookupTable { Name = name });
        return table;
    }

    private static List<string> Clean(IEnumerable<string?> patterns) =>
        patterns.Select(p => p?.Trim() ?? string.Empty).Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>Adds imported tables to <paramref name="tables"/>; one with the name of an existing table replaces its patterns and values.</summary>
    public static LookupImportResult Merge(List<LookupTable> tables, IEnumerable<LookupTable> imported)
    {
        int added = 0, replaced = 0;
        foreach (var t in imported)
        {
            var existing = tables.FirstOrDefault(x => x.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase));
            if (existing == null) { tables.Add(t); added++; continue; }
            existing.Patterns = [.. t.Patterns];
            existing.Values = [.. t.Values];
            replaced++;
        }
        return new(added, replaced);
    }
}
