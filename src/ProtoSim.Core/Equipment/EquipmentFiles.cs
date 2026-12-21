using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProtoSim.Core.Equipment;

/// <summary>What importing an equipment model or a dashboard did.</summary>
public sealed record EquipmentImportResult(int NodesAdded, int TagsAssigned, int Skipped);

/// <summary>
/// Exports and imports the equipment model and single dashboards as CSV or JSON (the Export and Import… buttons on
/// the Equipment page). Nodes are written by their path ("Line 1 / Pump 1"), so a file can be imported into another
/// project; tags by their reference ("Device/Tag"). The web UI's dashboard.js reads and writes the same files.
/// </summary>
public static class EquipmentFiles
{
    public const string PathSeparator = " / ";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly string[] EquipmentColumns = ["Path", "Tag", "Direction", "Label"];
    private static readonly string[] DashboardColumns = ["Dashboard", "IncludeReadOnly", "Node", "Order", "Hidden"];

    // ---- File shapes ----

    public sealed class NodeFile
    {
        public string Name { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public List<TagFile> Tags { get; set; } = [];
        public List<NodeFile> Children { get; set; } = [];
    }

    public sealed class TagFile
    {
        public string Reference { get; set; } = string.Empty;
        public EquipmentTagDirection Direction { get; set; }
        public string Label { get; set; } = string.Empty;
    }

    public sealed class EquipmentFile
    {
        public List<NodeFile> Equipment { get; set; } = [];
    }

    public sealed class DashboardFile
    {
        public string Name { get; set; } = "Dashboard";
        public bool IncludeReadOnly { get; set; }

        /// <summary>Files exported when the check box was Include outputs; never written.</summary>
        [JsonPropertyName("includeOutputs")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool LegacyIncludeOutputs { get => false; set { if (value) IncludeReadOnly = true; } }
        public List<PanelFile> Panels { get; set; } = [];
    }

    public sealed class PanelFile
    {
        /// <summary>The node's path: "Line 1 / Pump 1".</summary>
        public string Node { get; set; } = string.Empty;
        public List<string> Order { get; set; } = [];
        public List<string> Hidden { get; set; } = [];
    }

    public static bool IsJson(string text) => text.TrimStart().StartsWith('{') || text.TrimStart().StartsWith('[');

    /// <summary>A node's path from the top of the model: "Line 1 / Pump 1".</summary>
    public static string PathOf(IEnumerable<EquipmentNode> roots, EquipmentNode node)
    {
        var parents = EquipmentTree.Walk(roots).ToDictionary(x => x.Node, x => x.Parent);
        var names = new List<string>();
        for (EquipmentNode? n = node; n != null; n = parents.GetValueOrDefault(n)) names.Insert(0, n.Name);
        return string.Join(PathSeparator, names);
    }

    private static string[] SplitPath(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The node at <paramref name="path"/>; null when there is none (names match in any case).</summary>
    public static EquipmentNode? FindPath(IEnumerable<EquipmentNode> roots, string path)
    {
        EquipmentNode? node = null;
        var list = roots;
        foreach (var name in SplitPath(path))
        {
            node = list.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
            if (node == null) return null;
            list = node.Children;
        }
        return node;
    }

    // ---- Equipment model ----

    public static string WriteEquipment(IEnumerable<EquipmentNode> roots, bool json)
    {
        if (json)
        {
            NodeFile ToFile(EquipmentNode n) => new()
            {
                Name = n.Name,
                Description = n.Description,
                Tags = n.Tags.Select(t => new TagFile { Reference = t.Reference, Direction = t.Direction, Label = t.Label }).ToList(),
                Children = n.Children.Select(ToFile).ToList(),
            };
            return JsonSerializer.Serialize(new EquipmentFile { Equipment = roots.Select(ToFile).ToList() }, Json);
        }
        var sb = new StringBuilder(string.Join(',', EquipmentColumns)).Append("\r\n");
        var list = roots.ToList();
        foreach (var (node, _) in EquipmentTree.Walk(list))
        {
            var path = PathOf(list, node);
            // A node without tags still gets a row, so the hierarchy comes back as it was.
            if (node.Tags.Count == 0) sb.Append(Quote(path)).Append(",,,\r\n");
            foreach (var t in node.Tags)
                sb.Append(Quote(path)).Append(',').Append(Quote(t.Reference)).Append(',').Append(t.Direction).Append(',').Append(Quote(t.Label)).Append("\r\n");
        }
        return sb.ToString();
    }

    /// <summary>
    /// Imports an equipment file into <paramref name="roots"/>: nodes that already exist at the same path are reused,
    /// and tags already assigned to their node are skipped.
    /// </summary>
    public static EquipmentImportResult ReadEquipment(List<EquipmentNode> roots, string text)
    {
        int nodes = 0, tags = 0, skipped = 0;
        EquipmentNode Ensure(List<EquipmentNode> list, string name)
        {
            var n = list.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (n != null) return n;
            n = new EquipmentNode { Name = name };
            list.Add(n);
            nodes++;
            return n;
        }
        void AddTag(EquipmentNode node, string reference, EquipmentTagDirection direction, string label)
        {
            if (reference.Length == 0) return;
            if (node.Tags.Any(t => string.Equals(t.Reference, reference, StringComparison.OrdinalIgnoreCase))) { skipped++; return; }
            node.Tags.Add(new EquipmentTag { Reference = reference, Direction = direction, Label = label.Trim() });
            tags++;
        }

        if (IsJson(text))
        {
            var file = JsonSerializer.Deserialize<EquipmentFile>(text, Json) ?? throw new InvalidDataException("The file contains no equipment model.");
            void Add(List<EquipmentNode> list, NodeFile f)
            {
                if (f.Name.Trim().Length == 0) return;
                var n = Ensure(list, f.Name.Trim());
                if (n.Description.Length == 0) n.Description = f.Description ?? string.Empty;
                foreach (var t in f.Tags ?? []) AddTag(n, (t.Reference ?? string.Empty).Trim(), t.Direction, t.Label ?? string.Empty);
                foreach (var c in f.Children ?? []) Add(n.Children, c);
            }
            foreach (var f in file.Equipment ?? []) Add(roots, f);
            return new EquipmentImportResult(nodes, tags, skipped);
        }

        var rows = ReadCsv(text, EquipmentColumns, "Path");
        foreach (var row in rows)
        {
            var names = SplitPath(row["Path"]);
            if (names.Length == 0) continue;
            var list = roots;
            EquipmentNode? node = null;
            foreach (var name in names) { node = Ensure(list, name); list = node.Children; }
            var direction = Enum.TryParse<EquipmentTagDirection>(row["Direction"], true, out var d) ? d : EquipmentTagDirection.Input;
            AddTag(node!, row["Tag"].Trim(), direction, row["Label"]);
        }
        return new EquipmentImportResult(nodes, tags, skipped);
    }

    // ---- Dashboards ----

    public static string WriteDashboard(IEnumerable<EquipmentNode> roots, Dashboard dashboard, bool json)
    {
        var list = roots.ToList();
        var panels = dashboard.Panels.Select(p => (Panel: p, Node: EquipmentTree.Find(list, p.NodeId))).Where(x => x.Node != null)
            .Select(x => new PanelFile { Node = PathOf(list, x.Node!), Order = [.. x.Panel.Order], Hidden = [.. x.Panel.Hidden] }).ToList();
        if (json) return JsonSerializer.Serialize(new DashboardFile { Name = dashboard.Name, IncludeReadOnly = dashboard.IncludeReadOnly, Panels = panels }, Json);
        var sb = new StringBuilder(string.Join(',', DashboardColumns)).Append("\r\n");
        foreach (var p in panels)
            sb.Append(Quote(dashboard.Name)).Append(',').Append(dashboard.IncludeReadOnly ? "True" : "False").Append(',').Append(Quote(p.Node)).Append(',')
              .Append(Quote(string.Join(';', p.Order))).Append(',').Append(Quote(string.Join(';', p.Hidden))).Append("\r\n");
        if (panels.Count == 0) sb.Append(Quote(dashboard.Name)).Append(',').Append(dashboard.IncludeReadOnly ? "True" : "False").Append(",,,\r\n");
        return sb.ToString();
    }

    /// <summary>
    /// Reads a dashboard file into a new dashboard. Panels whose node isn't in <paramref name="roots"/> are skipped
    /// (<see cref="EquipmentImportResult.Skipped"/>).
    /// </summary>
    public static (Dashboard Dashboard, int Skipped) ReadDashboard(IReadOnlyList<EquipmentNode> roots, string text)
    {
        DashboardFile file;
        if (IsJson(text)) file = JsonSerializer.Deserialize<DashboardFile>(text, Json) ?? throw new InvalidDataException("The file contains no dashboard.");
        else
        {
            var rows = ReadCsv(text, DashboardColumns, "Node");
            file = new DashboardFile
            {
                Name = rows.Select(r => r["Dashboard"].Trim()).FirstOrDefault(n => n.Length > 0) ?? "Dashboard",
                IncludeReadOnly = rows.Any(r => r["IncludeReadOnly"].Trim().Equals("true", StringComparison.OrdinalIgnoreCase)),
                Panels = rows.Where(r => r["Node"].Trim().Length > 0).Select(r => new PanelFile
                {
                    Node = r["Node"],
                    Order = [.. r["Order"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
                    Hidden = [.. r["Hidden"].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
                }).ToList(),
            };
        }
        var dashboard = new Dashboard { Name = string.IsNullOrWhiteSpace(file.Name) ? "Dashboard" : file.Name.Trim(), IncludeReadOnly = file.IncludeReadOnly };
        int skipped = 0;
        foreach (var p in file.Panels ?? [])
        {
            var node = FindPath(roots, p.Node ?? string.Empty);
            if (node == null || dashboard.Panels.Any(x => x.NodeId == node.Id)) { skipped++; continue; }
            dashboard.Panels.Add(new DashboardPanel { NodeId = node.Id, Order = [.. p.Order ?? []], Hidden = [.. p.Hidden ?? []] });
        }
        return (dashboard, skipped);
    }

    // ---- CSV ----

    private static string Quote(string s) => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    /// <summary>Rows of a CSV file with a header, by column name (missing columns read as empty).</summary>
    private static List<Dictionary<string, string>> ReadCsv(string text, string[] columns, string required)
    {
        var lines = SplitRecords(text);
        if (lines.Count == 0) return [];
        var header = lines[0].Select(h => h.Trim()).ToList();
        if (!header.Contains(required, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException($"The CSV file has no {required} column. Expected columns: {string.Join(", ", columns)}.");
        var rows = new List<Dictionary<string, string>>();
        foreach (var fields in lines.Skip(1))
        {
            if (fields.All(f => f.Trim().Length == 0)) continue;
            var row = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in columns)
            {
                int i = header.FindIndex(h => string.Equals(h, c, StringComparison.OrdinalIgnoreCase));
                // Dashboard files exported when the check box was Include outputs.
                if (i < 0 && c == "IncludeReadOnly") i = header.FindIndex(h => string.Equals(h, "IncludeOutputs", StringComparison.OrdinalIgnoreCase));
                row[c] = i >= 0 && i < fields.Count ? fields[i] : string.Empty;
            }
            rows.Add(row);
        }
        return rows;
    }

    /// <summary>Splits CSV text into records of fields; quoted fields may hold commas, quotes and line breaks.</summary>
    private static List<List<string>> SplitRecords(string text)
    {
        var records = new List<List<string>>();
        var fields = new List<string>();
        var cur = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cur.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cur.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(cur.ToString()); cur.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                fields.Add(cur.ToString());
                cur.Clear();
                records.Add(fields);
                fields = [];
            }
            else cur.Append(c);
        }
        if (cur.Length > 0 || fields.Count > 0) { fields.Add(cur.ToString()); records.Add(fields); }
        if (records.Count > 0 && records[0].Count > 0) records[0][0] = records[0][0].TrimStart('\uFEFF');
        return records;
    }
}
