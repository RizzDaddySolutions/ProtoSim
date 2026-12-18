using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ProtoSim.Core.Logic;

/// <summary>Programs and instances read from or written to a file. Instances name their program.</summary>
public sealed class LogicPackage
{
    public const string FormatName = "protosim-logic";

    public string Format { get; set; } = FormatName;
    public int Version { get; set; } = 1;
    public List<LogicProgram> Programs { get; set; } = [];
    public List<LogicPackageInstance> Instances { get; set; } = [];
}

/// <summary>An instance in a file: it refers to its program by name, so files can be written by hand or by other tools.</summary>
public sealed class LogicPackageInstance
{
    public string Name { get; set; } = string.Empty;

    /// <summary>Program name (or id).</summary>
    public string Program { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;
    public Dictionary<string, string> Arguments { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>What an import changed.</summary>
public sealed record LogicImportResult(int ProgramsAdded, int ProgramsReplaced, int InstancesAdded, int InstancesUpdated, IReadOnlyList<string> Warnings)
{
    public string Summary()
    {
        var parts = new List<string>();
        if (ProgramsAdded > 0) parts.Add($"{ProgramsAdded} program{S(ProgramsAdded)} added");
        if (ProgramsReplaced > 0) parts.Add($"{ProgramsReplaced} program{S(ProgramsReplaced)} replaced");
        if (InstancesAdded > 0) parts.Add($"{InstancesAdded} instance{S(InstancesAdded)} added");
        if (InstancesUpdated > 0) parts.Add($"{InstancesUpdated} instance{S(InstancesUpdated)} updated");
        var text = parts.Count == 0 ? "Nothing was imported." : string.Join(", ", parts) + ".";
        return Warnings.Count == 0 ? text : text + "\n\n" + string.Join("\n", Warnings);
    }

    private static string S(int n) => n == 1 ? "" : "s";
}

/// <summary>
/// Logic programs and instances as files, so they can be developed outside ProtoSim and shared between projects.
/// <list type="bullet">
/// <item>JSON: a <see cref="LogicPackage"/>; reading also accepts a single program object or an array of programs.</item>
/// <item>Program CSV: one row per program, parameter, block, block setting and wire (header starts with <c>Record</c>).</item>
/// <item>Instance CSV: one row per instance, one column per parameter (header starts with <c>Instance</c>).</item>
/// </list>
/// </summary>
public static class LogicExchange
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static readonly string[] ProgramColumns = ["Record", "Program", "Item", "Type", "Value", "X", "Y", "Width", "Height", "Description"];
    public static readonly string[] InstanceColumns = ["Instance", "Program", "Enabled"];

    // ---- Building a package from the project ----

    /// <summary>The given programs, and the instances of them when <paramref name="instances"/> is given.</summary>
    public static LogicPackage Package(IEnumerable<LogicProgram> programs, IEnumerable<LogicInstance>? instances = null)
    {
        var list = programs.Select(p => p.Clone()).ToList();
        var names = list.ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
        return new LogicPackage
        {
            Programs = list,
            Instances = (instances ?? []).Where(i => names.ContainsKey(i.ProgramId)).Select(i => new LogicPackageInstance
            {
                Name = i.Name,
                Program = names[i.ProgramId],
                Enabled = i.Enabled,
                Arguments = new Dictionary<string, string>(i.Arguments, StringComparer.OrdinalIgnoreCase),
            }).ToList(),
        };
    }

    // ---- JSON ----

    public static string ToJson(LogicPackage package) => JsonSerializer.Serialize(package, JsonOptions);

    public static LogicPackage FromJson(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = doc.RootElement;
        LogicPackage package;
        if (root.ValueKind == JsonValueKind.Array)
            package = new LogicPackage { Programs = root.Deserialize<List<LogicProgram>>(JsonOptions) ?? [] };
        else if (root.ValueKind == JsonValueKind.Object && HasProperty(root, "blocks"))
            package = new LogicPackage { Programs = [root.Deserialize<LogicProgram>(JsonOptions)!] };
        else if (root.ValueKind == JsonValueKind.Object)
            package = root.Deserialize<LogicPackage>(JsonOptions) ?? new LogicPackage();
        else
            throw new InvalidDataException("Expected a JSON object or array of logic programs.");
        package.Programs ??= [];
        package.Instances ??= [];
        foreach (var p in package.Programs) Normalize(p);
        foreach (var i in package.Instances)
            i.Arguments = new Dictionary<string, string>(i.Arguments ?? [], StringComparer.OrdinalIgnoreCase);
        return package;
    }

    private static bool HasProperty(JsonElement e, string name) =>
        e.EnumerateObject().Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Fills what hand-written files may leave out, and copies dictionaries into the comparers the model expects.</summary>
    private static void Normalize(LogicProgram p)
    {
        p.Name = string.IsNullOrWhiteSpace(p.Name) ? "Program" : p.Name.Trim();
        p.Description ??= string.Empty;
        p.Parameters ??= [];
        p.Blocks ??= [];
        p.Wires ??= [];
        if (string.IsNullOrWhiteSpace(p.Id)) p.Id = LogicBlock.NewId();
        foreach (var b in p.Blocks)
        {
            if (string.IsNullOrWhiteSpace(b.Id)) b.Id = LogicBlock.NewId();
            b.Label ??= string.Empty;
            b.Params = new Dictionary<string, string>(b.Params ?? [], StringComparer.Ordinal);
        }
        foreach (var prm in p.Parameters)
        {
            prm.Name = LogicBinding.CleanName(prm.Name ?? string.Empty);
            prm.Default ??= string.Empty;
            prm.Description ??= string.Empty;
        }
        p.Parameters.RemoveAll(prm => prm.Name.Length == 0);
    }

    // ---- CSV ----

    /// <summary>Programs as CSV records. Instances are written separately (<see cref="ToInstanceCsv"/>).</summary>
    public static string ToProgramCsv(IEnumerable<LogicProgram> programs)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        Row(sb, ProgramColumns);
        foreach (var p in programs)
        {
            Row(sb, "Program", p.Name, "", "", p.Enabled ? "true" : "false", "", "", "", "", p.Description);
            foreach (var prm in p.Parameters)
                Row(sb, "Parameter", p.Name, prm.Name, prm.Kind.ToString(), prm.Default, "", "", "", "", prm.Description);
            foreach (var b in p.Blocks)
            {
                Row(sb, "Block", p.Name, b.Id, b.Type, b.Label, b.X.ToString(inv), b.Y.ToString(inv), b.Width.ToString(inv), b.Height.ToString(inv), "");
                foreach (var (k, v) in b.Params) Row(sb, "Setting", p.Name, b.Id, k, v, "", "", "", "", "");
            }
            foreach (var w in p.Wires)
                Row(sb, "Wire", p.Name, $"{w.FromBlock}.{w.FromPort}", "", $"{w.ToBlock}.{w.ToPort}", "", "", "", "", "");
        }
        return sb.ToString();
    }

    /// <summary>Instances as CSV: Instance, Program, Enabled, then one column per parameter of the programs involved.</summary>
    public static string ToInstanceCsv(IEnumerable<LogicProgram> programs, IEnumerable<LogicInstance> instances)
    {
        var byId = programs.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var list = instances.Where(i => byId.ContainsKey(i.ProgramId)).ToList();
        var columns = new List<string>();
        foreach (var p in list.Select(i => byId[i.ProgramId]).Distinct())
            foreach (var prm in p.Parameters)
                if (!columns.Contains(prm.Name, StringComparer.OrdinalIgnoreCase)) columns.Add(prm.Name);
        var sb = new StringBuilder();
        Row(sb, [.. InstanceColumns, .. columns]);
        foreach (var i in list)
        {
            var program = byId[i.ProgramId];
            Row(sb, [i.Name, program.Name, i.Enabled ? "true" : "false",
                .. columns.Select(c => program.FindParameter(c) != null ? i.Argument(c) : "")]);
        }
        return sb.ToString();
    }

    /// <summary>Reads either CSV layout, told apart by the first header column.</summary>
    public static LogicPackage FromCsv(string text)
    {
        var rows = ReadCsv(text).Where(r => r.Any(f => f.Length > 0) && !r[0].StartsWith('#')).ToList();
        if (rows.Count == 0) return new LogicPackage();
        var first = rows[0][0];
        if (first.Equals("Record", StringComparison.OrdinalIgnoreCase)) return ProgramsFromCsv(rows);
        if (first.Equals("Instance", StringComparison.OrdinalIgnoreCase)) return InstancesFromCsv(rows);
        throw new InvalidDataException("Unrecognized CSV: the first column header must be 'Record' (programs) or 'Instance' (instances).");
    }

    private static LogicPackage ProgramsFromCsv(List<List<string>> rows)
    {
        var header = rows[0].Select(h => h.Trim()).ToList();
        int Col(string name) => header.FindIndex(h => h.Equals(name, StringComparison.OrdinalIgnoreCase));
        int cRecord = Col("Record"), cProgram = Col("Program"), cItem = Col("Item"), cType = Col("Type"), cValue = Col("Value"),
            cX = Col("X"), cY = Col("Y"), cWidth = Col("Width"), cHeight = Col("Height"), cDesc = Col("Description");
        if (cProgram < 0) throw new InvalidDataException("The program CSV needs a 'Program' column.");

        var package = new LogicPackage();
        var programs = new Dictionary<string, LogicProgram>(StringComparer.OrdinalIgnoreCase);
        LogicProgram Program(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("A row has no program name.");
            if (!programs.TryGetValue(name, out var p))
            {
                p = new LogicProgram { Name = name.Trim() };
                programs[name] = p;
                package.Programs.Add(p);
            }
            return p;
        }

        for (int r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            string F(int c) => c >= 0 && c < row.Count ? row[c] : string.Empty;
            var record = F(cRecord).Trim();
            var p = Program(F(cProgram));
            try
            {
                switch (record.ToLowerInvariant())
                {
                    case "program":
                        if (F(cValue).Trim().Length > 0) p.Enabled = LogicBinding.ParseBool(F(cValue)) ?? true;
                        p.Description = F(cDesc);
                        break;
                    case "parameter":
                        p.Parameters.Add(new LogicParameter
                        {
                            Name = F(cItem).Trim(),
                            Kind = Enum.TryParse<LogicParameterKind>(F(cType).Trim(), true, out var kind) ? kind
                                : F(cType).Trim().Length == 0 ? LogicParameterKind.Tag
                                : throw new InvalidDataException($"unknown parameter type '{F(cType)}' (use Tag, Number, Bool or Text)"),
                            Default = F(cValue),
                            Description = F(cDesc),
                        });
                        break;
                    case "block":
                        var block = p.Blocks.FirstOrDefault(b => b.Id == F(cItem).Trim());
                        if (block == null) p.Blocks.Add(block = new LogicBlock { Id = F(cItem).Trim() });
                        block.Type = F(cType).Trim();
                        block.Label = F(cValue);
                        block.X = Number(F(cX));
                        block.Y = Number(F(cY));
                        block.Width = Number(F(cWidth));
                        block.Height = Number(F(cHeight));
                        break;
                    case "setting":
                        var owner = p.Blocks.FirstOrDefault(b => b.Id == F(cItem).Trim());
                        if (owner == null) p.Blocks.Add(owner = new LogicBlock { Id = F(cItem).Trim() });
                        owner.Params[F(cType).Trim()] = F(cValue);
                        break;
                    case "wire":
                        var (fromBlock, fromPort) = SplitPort(F(cItem));
                        var (toBlock, toPort) = SplitPort(F(cValue));
                        p.Wires.Add(new LogicWire { FromBlock = fromBlock, FromPort = fromPort, ToBlock = toBlock, ToPort = toPort });
                        break;
                    default:
                        throw new InvalidDataException($"unknown record '{record}' (use Program, Parameter, Block, Setting or Wire)");
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or FormatException)
            {
                throw new InvalidDataException($"Row {r + 1}: {ex.Message}");
            }
        }
        foreach (var p in package.Programs) Normalize(p);
        return package;
    }

    private static LogicPackage InstancesFromCsv(List<List<string>> rows)
    {
        var header = rows[0].Select(h => h.Trim()).ToList();
        int cProgram = header.FindIndex(h => h.Equals("Program", StringComparison.OrdinalIgnoreCase));
        int cEnabled = header.FindIndex(h => h.Equals("Enabled", StringComparison.OrdinalIgnoreCase));
        if (cProgram < 0) throw new InvalidDataException("The instance CSV needs a 'Program' column.");
        var package = new LogicPackage();
        for (int r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            string F(int c) => c >= 0 && c < row.Count ? row[c] : string.Empty;
            var inst = new LogicPackageInstance
            {
                Name = F(0).Trim(),
                Program = F(cProgram).Trim(),
                Enabled = F(cEnabled).Trim().Length == 0 || (LogicBinding.ParseBool(F(cEnabled)) ?? true),
            };
            if (inst.Name.Length == 0) throw new InvalidDataException($"Row {r + 1}: the instance has no name.");
            for (int c = 1; c < header.Count; c++)
            {
                if (c == cProgram || c == cEnabled || header[c].Length == 0) continue;
                // An empty cell means "use the default", and is also what programs without that parameter have.
                if (F(c).Trim().Length > 0) inst.Arguments[header[c]] = F(c).Trim();
            }
            package.Instances.Add(inst);
        }
        return package;
    }

    private static double Number(string text) =>
        text.Trim().Length == 0 ? 0 : double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static (string Block, string Port) SplitPort(string text)
    {
        text = text.Trim();
        int dot = text.LastIndexOf('.');
        if (dot <= 0 || dot == text.Length - 1) throw new InvalidDataException($"'{text}' should be block.port");
        return (text[..dot], text[(dot + 1)..]);
    }

    private static void Row(StringBuilder sb, params string[] fields) => sb.Append(string.Join(",", fields.Select(Quote))).Append("\r\n");

    private static string Quote(string field) =>
        field.IndexOfAny([',', '"', '\r', '\n']) >= 0 || field != field.Trim() ? "\"" + field.Replace("\"", "\"\"") + "\"" : field;

    /// <summary>RFC 4180 CSV: quoted fields may contain commas, quotes ("") and line breaks.</summary>
    public static List<List<string>> ReadCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool quoted = false, any = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (i == 0 && c == '\uFEFF') continue;
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else field.Append(c);
                continue;
            }
            switch (c)
            {
                case '"': quoted = true; any = true; break;
                case ',': row.Add(field.ToString()); field.Clear(); any = true; break;
                case '\r': break;
                case '\n':
                    row.Add(field.ToString());
                    rows.Add(row);
                    row = [];
                    field.Clear();
                    any = false;
                    break;
                default: field.Append(c); any = true; break;
            }
        }
        if (any || field.Length > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }

    // ---- Files ----

    /// <summary>Reads a .json or .csv file (by extension, else by content).</summary>
    public static LogicPackage Read(string path)
    {
        var text = File.ReadAllText(path);
        var ext = Path.GetExtension(path);
        bool json = ext.Equals(".json", StringComparison.OrdinalIgnoreCase)
            || (!ext.Equals(".csv", StringComparison.OrdinalIgnoreCase) && text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith('{'))
            || (!ext.Equals(".csv", StringComparison.OrdinalIgnoreCase) && text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith('['));
        return json ? FromJson(text) : FromCsv(text);
    }

    // ---- Merging into a project ----

    /// <summary>
    /// Adds an imported package to a project's programs and instances. A program with the same name as an existing one
    /// replaces it (keeping its id, so the existing instances now run the new version); others are added.
    /// An instance with the same name as an existing one is updated; others are added. Instances name their program,
    /// which can be in the package or already in the project.
    /// </summary>
    public static LogicImportResult Merge(List<LogicProgram> programs, List<LogicInstance> instances, LogicPackage package)
    {
        int added = 0, replaced = 0, instAdded = 0, instUpdated = 0;
        var warnings = new List<string>();
        foreach (var incoming in package.Programs)
        {
            var p = incoming.Clone();
            int existing = programs.FindIndex(x => string.Equals(x.Name, p.Name, StringComparison.OrdinalIgnoreCase));
            if (existing >= 0)
            {
                p.Id = programs[existing].Id;
                programs[existing] = p;
                replaced++;
            }
            else
            {
                if (programs.Any(x => x.Id == p.Id) || instances.Any(i => i.Id == p.Id)) p.Id = LogicBlock.NewId();
                programs.Add(p);
                added++;
            }
            foreach (var t in p.Blocks.Select(b => b.Type).Distinct().Where(t => BlockLibrary.Find(t) == null))
                warnings.Add($"Program '{p.Name}' uses an unknown block type '{t}'.");
        }

        foreach (var pi in package.Instances)
        {
            var program = programs.FirstOrDefault(x => string.Equals(x.Name, pi.Program, StringComparison.OrdinalIgnoreCase))
                          ?? programs.FirstOrDefault(x => x.Id == pi.Program);
            if (program == null)
            {
                warnings.Add($"Instance '{pi.Name}' was skipped: there is no program '{pi.Program}'.");
                continue;
            }
            foreach (var arg in pi.Arguments.Keys.Where(k => program.FindParameter(k) == null))
                warnings.Add($"Instance '{pi.Name}': program '{program.Name}' has no parameter '{arg}'.");
            var args = pi.Arguments
                .Where(a => program.FindParameter(a.Key) != null)
                .ToDictionary(a => program.FindParameter(a.Key)!.Name, a => a.Value, StringComparer.OrdinalIgnoreCase);
            var inst = instances.FirstOrDefault(i => string.Equals(i.Name, pi.Name, StringComparison.OrdinalIgnoreCase));
            if (inst != null)
            {
                inst.ProgramId = program.Id;
                inst.Enabled = pi.Enabled;
                inst.Arguments = args;
                instUpdated++;
            }
            else
            {
                instances.Add(new LogicInstance { Name = pi.Name, ProgramId = program.Id, Enabled = pi.Enabled, Arguments = args });
                instAdded++;
            }
        }
        return new LogicImportResult(added, replaced, instAdded, instUpdated, warnings);
    }
}
