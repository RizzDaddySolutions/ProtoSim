using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProtoSim.Core.Data;
using ProtoSim.Core.Simulation;

namespace ProtoSim.App.Services;

public enum TagFileFormat { Csv, Json }

/// <summary>Reads and writes tag lists as CSV (for spreadsheets) or JSON (for scripts and other tools).</summary>
public static class TagFiles
{
    public static void Write(string path, IEnumerable<SimTag> tags, TagFileFormat format)
    {
        if (format == TagFileFormat.Json) TagJson.Write(path, tags);
        else TagCsv.Write(path, tags);
    }

    /// <summary>Reads either format: a .json file, or any file whose content starts with '[' or '{', is JSON; anything else is CSV.</summary>
    public static List<SimTag> Read(string path) => IsJson(path) ? TagJson.Read(path) : TagCsv.Read(path);

    private static bool IsJson(string path)
    {
        if (string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase)) return false;
        using var reader = new StreamReader(path);
        int c;
        while ((c = reader.Read()) >= 0)
        {
            if (char.IsWhiteSpace((char)c) || c == '\uFEFF') continue;
            return c is '[' or '{';
        }
        return false;
    }
}

/// <summary>Tags as CSV so they can be edited in a spreadsheet.</summary>
public static class TagCsv
{
    private static readonly string[] Columns =
        ["Name", "Address", "DataType", "Simulate", "Simulation", "Min", "Max", "PeriodSeconds", "Step", "IntervalMs", "Writeable", "Description", "ClientId", "ClientTagId"];

    public static void Write(string path, IEnumerable<SimTag> tags)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", Columns));
        foreach (var t in tags)
        {
            var s = t.Simulation;
            sb.AppendLine(string.Join(",",
                Quote(t.Name), Quote(t.Address), t.DataType, s.Enabled, s.Kind,
                s.Min.ToString(inv), s.Max.ToString(inv), s.PeriodSeconds.ToString(inv), s.Step.ToString(inv),
                s.IntervalMs.ToString(inv), t.Writable, Quote(t.Description), Quote(t.ClientId ?? string.Empty), Quote(t.ClientTagId ?? string.Empty)));
        }
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    public static List<SimTag> Read(string path)
    {
        var lines = File.ReadAllLines(path).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        if (lines.Count == 0) return [];

        var header = Split(lines[0]);
        int Col(string name) => header.FindIndex(h => h.Equals(name, StringComparison.OrdinalIgnoreCase));
        int name = Col("Name"), address = Col("Address");
        if (name < 0 || address < 0) throw new FormatException("CSV must have at least Name and Address columns.");

        var inv = CultureInfo.InvariantCulture;
        var result = new List<SimTag>();
        for (int i = 1; i < lines.Count; i++)
        {
            var f = Split(lines[i]);
            string Get(string col) { int c = Col(col); return c >= 0 && c < f.Count ? f[c] : string.Empty; }
            double Num(string col, double def) => double.TryParse(Get(col), NumberStyles.Float, inv, out var v) ? v : def;
            T En<T>(string col, T def) where T : struct, Enum => Enum.TryParse<T>(Get(col), true, out var v) ? v : def;

            result.Add(new SimTag
            {
                Name = Get("Name"),
                Address = Get("Address"),
                DataType = En("DataType", TagDataType.UInt16),
                // Older files have a WordOrder column; Modbus devices now take the order from their settings.
                WordOrder = En("WordOrder", WordOrder.ABCD),
                Description = Get("Description"),
                ClientId = string.IsNullOrEmpty(Get("ClientId")) ? null : Get("ClientId"),
                ClientTagId = string.IsNullOrEmpty(Get("ClientTagId")) ? null : Get("ClientTagId"),
                Writable = bool.TryParse(Get("Writeable"), out var writable) && writable,
                Simulation = new SimulationSettings
                {
                    Enabled = bool.TryParse(Get("Simulate"), out var enabled) && enabled,
                    Kind = En("Simulation", SimulationKind.Sine),
                    Min = Num("Min", 0),
                    Max = Num("Max", 100),
                    PeriodSeconds = Num("PeriodSeconds", 10),
                    Step = Num("Step", 1),
                    IntervalMs = (int)Num("IntervalMs", 500),
                },
            });
        }
        return result;
    }

    private static string Quote(string s) => s.IndexOfAny([',', '"', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    private static List<string> Split(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(sb.ToString().Trim()); sb.Clear(); }
            else sb.Append(c);
        }
        fields.Add(sb.ToString().Trim());
        return fields;
    }
}

/// <summary>
/// Tags as a JSON array, one object per tag with the same fields as the CSV columns:
/// <c>[{ "name": "Tank level", "address": "HR:0", "dataType": "Float32", "writeable": false, "description": "",
/// "simulation": { "enabled": true, "kind": "Sine", "min": 0, "max": 100, "periodSeconds": 30, "step": 1, "intervalMs": 250 } }]</c>.
/// Reading also accepts <c>{ "tags": [ ... ] }</c>. Names are matched without regard to case.
/// </summary>
public static class TagJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed class Entry
    {
        public string Name { get; set; } = string.Empty;
        public string Address { get; set; } = string.Empty;
        public TagDataType DataType { get; set; } = TagDataType.UInt16;
        public bool Writeable { get; set; }
        public string Description { get; set; } = string.Empty;
        public string? ClientId { get; set; }
        public string? ClientTagId { get; set; }
        public SimulationEntry Simulation { get; set; } = new();

        /// <summary>Accepted for files written by hand with the code's spelling.</summary>
        [JsonPropertyName("writable"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? WritableAlias { get => null; set { if (value is { } v) Writeable = v; } }
    }

    private sealed class SimulationEntry
    {
        public bool Enabled { get; set; }
        public SimulationKind Kind { get; set; } = SimulationKind.Sine;
        public double Min { get; set; }
        public double Max { get; set; } = 100;
        public double PeriodSeconds { get; set; } = 10;
        public double Step { get; set; } = 1;
        public int IntervalMs { get; set; } = 500;
    }

    private sealed class Wrapper
    {
        public List<Entry>? Tags { get; set; }
    }

    public static void Write(string path, IEnumerable<SimTag> tags)
    {
        var entries = tags.Select(t => new Entry
        {
            Name = t.Name,
            Address = t.Address,
            DataType = t.DataType,
            Writeable = t.Writable,
            Description = t.Description,
            ClientId = t.ClientId,
            ClientTagId = t.ClientTagId,
            Simulation = new SimulationEntry
            {
                Enabled = t.Simulation.Enabled,
                Kind = t.Simulation.Kind,
                Min = t.Simulation.Min,
                Max = t.Simulation.Max,
                PeriodSeconds = t.Simulation.PeriodSeconds,
                Step = t.Simulation.Step,
                IntervalMs = t.Simulation.IntervalMs,
            },
        }).ToList();
        File.WriteAllText(path, JsonSerializer.Serialize(entries, Options), new UTF8Encoding(false));
    }

    public static List<SimTag> Read(string path)
    {
        var text = File.ReadAllText(path);
        List<Entry>? entries;
        try
        {
            entries = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith('{')
                ? JsonSerializer.Deserialize<Wrapper>(text, Options)?.Tags
                : JsonSerializer.Deserialize<List<Entry>>(text, Options);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Not a valid tag JSON file: {ex.Message}", ex);
        }
        if (entries == null) return [];
        if (entries.Any(e => e == null || string.IsNullOrWhiteSpace(e.Name) || string.IsNullOrWhiteSpace(e.Address)))
            throw new FormatException("Every tag in the JSON file needs a name and an address.");

        return entries.Select(e => new SimTag
        {
            Name = e.Name.Trim(),
            Address = e.Address.Trim(),
            DataType = e.DataType,
            Description = e.Description ?? string.Empty,
            Writable = e.Writeable,
            ClientId = e.ClientId,
            ClientTagId = e.ClientTagId,
            Simulation = new SimulationSettings
            {
                Enabled = e.Simulation?.Enabled ?? false,
                Kind = e.Simulation?.Kind ?? SimulationKind.Sine,
                Min = e.Simulation?.Min ?? 0,
                Max = e.Simulation?.Max ?? 100,
                PeriodSeconds = e.Simulation?.PeriodSeconds ?? 10,
                Step = e.Simulation?.Step ?? 1,
                IntervalMs = e.Simulation?.IntervalMs ?? 500,
            },
        }).ToList();
    }
}
