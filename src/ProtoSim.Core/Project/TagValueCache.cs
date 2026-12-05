using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProtoSim.Core.Data;

namespace ProtoSim.Core.Project;

/// <summary>Last known value of one tag, as saved between runs.</summary>
public sealed class TagValueEntry
{
    public string Device { get; set; } = string.Empty;
    public string Tag { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public TagDataType DataType { get; set; }
    public string Value { get; set; } = string.Empty;

    /// <summary>True when this entry was saved for the given tag (same device, name, address and data type).</summary>
    public bool Matches(string device, string tag, string address, TagDataType type) =>
        DataType == type
        && string.Equals(Device, device, StringComparison.Ordinal)
        && string.Equals(Tag, tag, StringComparison.Ordinal)
        && string.Equals(Address, address, StringComparison.OrdinalIgnoreCase);
}

/// <summary>Values of a project's tags at the moment the app closed (or last flushed them).</summary>
public sealed class TagValueSnapshot
{
    /// <summary>Full path of the project file the values belong to.</summary>
    public string ProjectPath { get; set; } = string.Empty;

    /// <summary>When the snapshot was taken. Ignored if the project file was written after this.</summary>
    public DateTime SavedUtc { get; set; }

    public List<TagValueEntry> Tags { get; set; } = [];

    /// <summary>
    /// Finds the saved value for a tag. <paramref name="used"/> tracks entries already handed out, so two tags with the
    /// same name and address each get their own value.
    /// </summary>
    public string? Find(string device, string tag, string address, TagDataType type, HashSet<TagValueEntry> used)
    {
        foreach (var e in Tags)
        {
            if (!used.Contains(e) && e.Matches(device, tag, address, type))
            {
                used.Add(e);
                return e.Value;
            }
        }
        return null;
    }
}

/// <summary>
/// Keeps the values of tags that hold still (simulation off) between runs, without touching the project file.
/// The project file only gets values when the user saves it; this cache is written when the app closes, when another
/// project is opened, and periodically while values change, so the last values come back when the project reopens.
/// Stored per project in %LocalAppData%\ProtoSim\tag-values\.
/// </summary>
public static class TagValueCache
{
    public static string DefaultDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProtoSim", "tag-values");

    private static readonly JsonSerializerOptions Options = ProjectSerializer.Options;

    /// <summary>The cache file for a project path. Paths are compared case-insensitively on Windows.</summary>
    public static string FileFor(string projectPath, string? directory = null)
    {
        var full = Path.GetFullPath(projectPath);
        if (OperatingSystem.IsWindows()) full = full.ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)), 0, 12);
        return Path.Combine(directory ?? DefaultDirectory, hash + ".json");
    }

    public static string Serialize(TagValueSnapshot snapshot) => JsonSerializer.Serialize(snapshot, Options);

    /// <summary>Writes the snapshot. Returns false (never throws) if it couldn't be written.</summary>
    public static bool Save(TagValueSnapshot snapshot, string? directory = null)
    {
        try
        {
            var file = FileFor(snapshot.ProjectPath, directory);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            File.WriteAllText(temp, Serialize(snapshot));
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Loads the values saved for a project, or null when there are none, they belong to another file, or the project
    /// file was saved after them (its own values are newer then).
    /// </summary>
    public static TagValueSnapshot? Load(string projectPath, string? directory = null)
    {
        try
        {
            var file = FileFor(projectPath, directory);
            if (!File.Exists(file)) return null;
            var snapshot = JsonSerializer.Deserialize<TagValueSnapshot>(File.ReadAllText(file), Options);
            if (snapshot == null) return null;
            if (!string.Equals(Path.GetFullPath(snapshot.ProjectPath), Path.GetFullPath(projectPath),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return null;
            if (File.Exists(projectPath) && File.GetLastWriteTimeUtc(projectPath) > snapshot.SavedUtc) return null;
            return snapshot;
        }
        catch (Exception)
        {
            return null; // a missing or corrupt cache just means the project's own values
        }
    }
}
