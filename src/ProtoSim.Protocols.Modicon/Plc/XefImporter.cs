using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ProtoSim.Protocols.Modicon.Plc;

/// <summary>A variable declaration as written in the project.</summary>
public sealed record VarSource(string Name, string TypeName, string? Address, string Comment, string? InitialValue)
{
    /// <summary>Initial values of single elements or members, e.g. ("[3]", "5") or (".Speed", "10.0").</summary>
    public List<(string Path, string Value)> ElementInits { get; init; } = [];
}

public sealed record DdtSource(string Name, List<VarSource> Fields, string? AliasOf);

public sealed record DfbSource(string Name, List<(VarSource Var, FbParameterKind Kind)> Variables, List<SectionSource> Sections);

/// <summary>A code section: its language is ST, IL, LD, FBD or SFC; only ST runs for now.</summary>
public sealed record SectionSource(string Name, string Task, string Language, string Source, bool IsSubroutine);

/// <summary>Everything ProtoSim reads out of a Control Expert project export.</summary>
public sealed class PlcProjectSource
{
    public string ProjectName { get; set; } = "Project";
    public string Product { get; set; } = string.Empty;
    public List<DdtSource> Ddts { get; } = [];
    public List<DfbSource> Dfbs { get; } = [];
    public List<VarSource> Variables { get; } = [];
    public List<SectionSource> Sections { get; } = [];
    public List<string> Warnings { get; } = [];
}

/// <summary>
/// Reads Control Expert (Unity Pro) project exports: .XEF (XML exchange file) and .ZEF (the same, zipped).
/// .STU and .STA are closed binary formats; export the project to .XEF or .ZEF from Control Expert instead
/// (File > Export project).
/// </summary>
public static class XefImporter
{
    public static readonly string[] FileTypes = [".xef", ".zef"];

    public static PlcProjectSource Load(string fileName, byte[] content) => Load(fileName, content, out _);

    /// <param name="xml">The exchange file's XML (extracted from the zip for .ZEF), to keep with the project.</param>
    public static PlcProjectSource Load(string fileName, byte[] content, out string xml)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext is ".stu" or ".sta")
            throw new FormatException($"{Path.GetFileName(fileName)} is a Control Expert binary file, which can't be read outside Control Expert. In Control Expert, choose File > Export project and save it as .XEF or .ZEF, then import that file.");
        xml = LooksLikeZip(content) ? ExtractXef(content, fileName) : DecodeText(content);
        return Parse(xml);
    }

    private static bool LooksLikeZip(byte[] content) => content.Length > 4 && content[0] == 'P' && content[1] == 'K' && content[2] == 3 && content[3] == 4;

    private static string DecodeText(byte[] content)
    {
        using var reader = new StreamReader(new MemoryStream(content), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string ExtractXef(byte[] content, string fileName)
    {
        using var zip = new ZipArchive(new MemoryStream(content), ZipArchiveMode.Read);
        var entries = zip.Entries.Where(e => e.Length > 0).ToList();
        var entry = entries.FirstOrDefault(e => e.FullName.EndsWith(".xef", StringComparison.OrdinalIgnoreCase))
                    ?? entries.Where(e => e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)).OrderByDescending(e => e.Length).FirstOrDefault()
                    ?? throw new FormatException($"{Path.GetFileName(fileName)} doesn't contain a Control Expert exchange file (.xef).");
        using var s = entry.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return DecodeText(ms.ToArray());
    }

    public static PlcProjectSource Parse(string xml)
    {
        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex) { throw new FormatException($"The file isn't valid XML: {ex.Message}"); }
        var root = doc.Root ?? throw new FormatException("The file is empty.");
        if (!root.Name.LocalName.Contains("Exchange", StringComparison.OrdinalIgnoreCase) && Find(root, "dataBlock").FirstOrDefault() == null && Find(root, "program").FirstOrDefault() == null)
            throw new FormatException("This isn't a Control Expert exchange file (no FEFExchangeFile, data block or program found).");

        var project = new PlcProjectSource();
        var header = Find(root, "contentHeader").FirstOrDefault();
        if (Attr(header, "name") is { Length: > 0 } projectName) project.ProjectName = projectName;
        project.Product = Attr(Find(root, "fileHeader").FirstOrDefault(), "product") ?? string.Empty;

        foreach (var ddt in Find(root, "DDTSource"))
        {
            var ddtName = Attr(ddt, "DDTName") ?? Attr(ddt, "name");
            if (string.IsNullOrWhiteSpace(ddtName)) continue;
            var structure = Child(ddt, "structure");
            if (structure != null)
            {
                project.Ddts.Add(new DdtSource(ddtName, Children(structure, "variables").Select(ReadVar).ToList(), null));
                continue;
            }
            var array = Child(ddt, "array");
            string? alias = Attr(array, "typeName") ?? Attr(ddt, "typeName");
            if (array != null)
            {
                var dim = Attr(array, "arrayDimension") ?? Attr(array, "dimension");
                var elem = Attr(array, "typeName") ?? Attr(array, "elementType");
                if (dim != null && elem != null) alias = $"ARRAY{(dim.StartsWith('[') ? dim : "[" + dim + "]")} OF {elem}";
                else if (array.Value.Contains("ARRAY", StringComparison.OrdinalIgnoreCase)) alias = array.Value.Trim();
            }
            if (alias != null) project.Ddts.Add(new DdtSource(ddtName, [], alias));
            else project.Warnings.Add($"DDT {ddtName}: its layout isn't one ProtoSim recognizes, so it was skipped.");
        }

        foreach (var fb in Find(root, "FBSource"))
        {
            var fbName = Attr(fb, "nameOfFBType") ?? Attr(fb, "name");
            if (string.IsNullOrWhiteSpace(fbName)) continue;
            var vars = new List<(VarSource, FbParameterKind)>();
            void Add(string container, FbParameterKind kind)
            {
                foreach (var c in Children(fb, container))
                    foreach (var v in Children(c, "variables")) vars.Add((ReadVar(v), kind));
            }
            Add("inputParameters", FbParameterKind.Input);
            Add("outputParameters", FbParameterKind.Output);
            Add("inOutParameters", FbParameterKind.InOut);
            Add("publicLocalVariables", FbParameterKind.Public);
            Add("privateLocalVariables", FbParameterKind.Private);
            var sections = new List<SectionSource>();
            foreach (var prog in Children(fb, "FBProgram"))
            {
                var (lang, src) = ReadSource(prog);
                sections.Add(new SectionSource(Attr(prog, "name") ?? fbName, fbName, lang, src, false));
            }
            project.Dfbs.Add(new DfbSource(fbName, vars, sections));
        }

        foreach (var block in Find(root, "dataBlock"))
            foreach (var v in Children(block, "variables")) project.Variables.Add(ReadVar(v));

        foreach (var prog in Find(root, "program"))
        {
            var ident = Child(prog, "identProgram");
            var name = Attr(ident, "name") ?? $"Section{project.Sections.Count + 1}";
            var type = Attr(ident, "type") ?? "section";
            var task = Attr(ident, "task") ?? "MAST";
            var (lang, src) = ReadSource(prog);
            project.Sections.Add(new SectionSource(name, task.ToUpperInvariant(), lang, src, type.Equals("SR", StringComparison.OrdinalIgnoreCase)));
        }

        if (project.Variables.Count == 0 && project.Sections.Count == 0)
            throw new FormatException("The file has no variables and no program sections.");
        return project;
    }

    private static (string Language, string Source) ReadSource(XElement container)
    {
        foreach (var e in container.Elements())
        {
            var n = e.Name.LocalName;
            if (!n.EndsWith("Source", StringComparison.OrdinalIgnoreCase)) continue;
            var lang = n[..^"Source".Length].ToUpperInvariant();
            // ST and IL keep their text in the element; graphical languages are XML (shown as is).
            if (lang is "ST" or "IL") return (lang, e.Value.Replace("\r\n", "\n"));
            return (lang, e.ToString());
        }
        return ("?", string.Empty);
    }

    private static VarSource ReadVar(XElement v)
    {
        var init = Attr(Child(v, "variableInit"), "value");
        var inits = new List<(string, string)>();
        CollectElementInits(v, string.Empty, inits);
        return new VarSource(
            Attr(v, "name") ?? "?",
            (Attr(v, "typeName") ?? "INT").Trim(),
            NullIfEmpty(Attr(v, "topologicalAddress")),
            Child(v, "comment")?.Value.Trim() ?? string.Empty,
            init) { ElementInits = inits };
    }

    private static void CollectElementInits(XElement parent, string prefix, List<(string, string)> into)
    {
        foreach (var e in Children(parent, "instanceElementDesc"))
        {
            var n = Attr(e, "name") ?? string.Empty;
            var path = prefix + (n.StartsWith('[') || n.StartsWith('.') ? n : "." + n);
            var value = Child(e, "value")?.Value;
            if (value != null) into.Add((path, value.Trim()));
            CollectElementInits(e, path, into);
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static IEnumerable<XElement> Find(XElement root, string localName) =>
        root.DescendantsAndSelf().Where(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<XElement> Children(XElement parent, string localName) =>
        parent.Elements().Where(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

    private static XElement? Child(XElement? parent, string localName) => parent == null ? null : Children(parent, localName).FirstOrDefault();

    private static string? Attr(XElement? e, string name) =>
        e?.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value;
}
