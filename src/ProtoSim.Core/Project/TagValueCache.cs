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
}

/// <summary>Values of a project's tags at the moment the app closed (or last flushed them).</summary>
public sealed class TagValueSnapshot
{
    /// <summary>Full path of the project file the values belong to.</summary>
    public string ProjectPath { get; set; } = string.Empty;

    /// <summary>When the snapshot was taken. Ignored if the project file was written after this.</summary>
    public DateTime SavedUtc { get; set; }

    public List<TagValueEntry> Tags { get; set; } = [];

    /// <summary>Creates a keyed lookup for restoring values without rescanning the full snapshot for each tag.</summary>
    public TagValueLookup CreateLookup() => new(Tags);
}

/// <summary>Indexed, sequential lookup of held tag values for one project load.</summary>
public sealed class TagValueLookup
{
    private readonly Dictionary<Key, ValueBucket> _values = new(new KeyComparer());

    internal TagValueLookup(IEnumerable<TagValueEntry> entries)
    {
        foreach (var entry in entries)
        {
            var key = new Key(entry.Device, entry.Tag, entry.Address, entry.DataType);
            if (_values.TryGetValue(key, out var bucket)) bucket.Add(entry.Value);
            else _values.Add(key, new ValueBucket(entry.Value));
        }
    }

    public string? Find(string device, string tag, string address, TagDataType type) =>
        _values.TryGetValue(new Key(device, tag, address, type), out var bucket) ? bucket.TakeNext() : null;

    private sealed class ValueBucket(string? firstValue)
    {
        private string? _additionalValue;
        private List<string>? _remainingValues;
        private int _additionalCount;
        private int _nextIndex;

        public void Add(string value)
        {
            if (_additionalCount++ == 0) _additionalValue = value;
            else (_remainingValues ??= []).Add(value);
        }

        public string? TakeNext()
        {
            int index = _nextIndex++;
            if (index == 0) return firstValue;
            if (index == 1) return _additionalValue;
            return _remainingValues != null && index - 2 < _remainingValues.Count ? _remainingValues[index - 2] : null;
        }
    }

    private readonly record struct Key(string Device, string Tag, string Address, TagDataType Type);

    private sealed class KeyComparer : IEqualityComparer<Key>
    {
        public bool Equals(Key x, Key y) =>
            x.Type == y.Type
            && StringComparer.Ordinal.Equals(x.Device, y.Device)
            && StringComparer.Ordinal.Equals(x.Tag, y.Tag)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Address, y.Address);

        public int GetHashCode(Key key) => HashCode.Combine(
            StringComparer.Ordinal.GetHashCode(key.Device),
            StringComparer.Ordinal.GetHashCode(key.Tag),
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.Address),
            key.Type);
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
            using var stream = File.OpenRead(file);
            var snapshot = JsonSerializer.Deserialize<TagValueSnapshot>(stream, Options);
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
