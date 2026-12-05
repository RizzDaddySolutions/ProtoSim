using ProtoSim.Core.Data;
using ProtoSim.Core.Project;

namespace ProtoSim.Core.Tests;

public sealed class TagValueCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "protosim-tests", Guid.NewGuid().ToString("N"));
    private readonly string _project;

    public TagValueCacheTests()
    {
        Directory.CreateDirectory(_dir);
        _project = Path.Combine(_dir, "Plant.psim");
        File.WriteAllText(_project, "{}");
        File.SetLastWriteTimeUtc(_project, DateTime.UtcNow.AddMinutes(-5));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string CacheDir => Path.Combine(_dir, "cache");

    private TagValueSnapshot Snapshot(params TagValueEntry[] tags) =>
        new() { ProjectPath = _project, SavedUtc = DateTime.UtcNow, Tags = [.. tags] };

    private static TagValueEntry Entry(string tag, string value, string address = "40001", TagDataType type = TagDataType.UInt16) =>
        new() { Device = "PLC", Tag = tag, Address = address, DataType = type, Value = value };

    [Fact]
    public void SavedValues_ComeBack()
    {
        Assert.True(TagValueCache.Save(Snapshot(Entry("Setpoint", "42"), Entry("Speed", "12.5", "40010", TagDataType.Float32)), CacheDir));

        var loaded = TagValueCache.Load(_project, CacheDir);

        Assert.NotNull(loaded);
        var used = new HashSet<TagValueEntry>();
        Assert.Equal("42", loaded.Find("PLC", "Setpoint", "40001", TagDataType.UInt16, used));
        Assert.Equal("12.5", loaded.Find("PLC", "Speed", "40010", TagDataType.Float32, used));
    }

    [Fact]
    public void NothingSaved_ReturnsNull() => Assert.Null(TagValueCache.Load(_project, CacheDir));

    [Fact]
    public void ProjectSavedAfterSnapshot_UsesProjectValues()
    {
        var snapshot = Snapshot(Entry("Setpoint", "42"));
        snapshot.SavedUtc = DateTime.UtcNow.AddMinutes(-10);
        TagValueCache.Save(snapshot, CacheDir);

        Assert.Null(TagValueCache.Load(_project, CacheDir));
    }

    [Fact]
    public void ChangedAddressOrType_IsNotRestored()
    {
        TagValueCache.Save(Snapshot(Entry("Setpoint", "42")), CacheDir);
        var loaded = TagValueCache.Load(_project, CacheDir)!;

        Assert.Null(loaded.Find("PLC", "Setpoint", "40002", TagDataType.UInt16, []));
        Assert.Null(loaded.Find("PLC", "Setpoint", "40001", TagDataType.Int32, []));
        Assert.Null(loaded.Find("Other device", "Setpoint", "40001", TagDataType.UInt16, []));
    }

    [Fact]
    public void DuplicateTags_EachGetTheirOwnValue()
    {
        TagValueCache.Save(Snapshot(Entry("Tag", "1", "x"), Entry("Tag", "2", "x")), CacheDir);
        var loaded = TagValueCache.Load(_project, CacheDir)!;
        var used = new HashSet<TagValueEntry>();

        Assert.Equal("1", loaded.Find("PLC", "Tag", "x", TagDataType.UInt16, used));
        Assert.Equal("2", loaded.Find("PLC", "Tag", "x", TagDataType.UInt16, used));
        Assert.Null(loaded.Find("PLC", "Tag", "x", TagDataType.UInt16, used));
    }

    [Fact]
    public void OtherProjects_HaveTheirOwnValues()
    {
        var other = Path.Combine(_dir, "Other.psim");
        File.WriteAllText(other, "{}");
        File.SetLastWriteTimeUtc(other, DateTime.UtcNow.AddMinutes(-5));
        TagValueCache.Save(Snapshot(Entry("Setpoint", "42")), CacheDir);

        Assert.NotEqual(TagValueCache.FileFor(_project, CacheDir), TagValueCache.FileFor(other, CacheDir));
        Assert.Null(TagValueCache.Load(other, CacheDir));
    }

    [Fact]
    public void CorruptCache_ReturnsNull()
    {
        Directory.CreateDirectory(CacheDir);
        File.WriteAllText(TagValueCache.FileFor(_project, CacheDir), "not json");

        Assert.Null(TagValueCache.Load(_project, CacheDir));
    }
}
