using ProtoSim.Core.Data;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Network;
using ProtoSim.Core.Project;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Runtime;

/// <summary>
/// A whole ProtoSim project running without a user interface: devices, network links and logic.
/// Legacy client definitions are preserved in the project file but are not executed.
/// Every structural change goes through one lock, so the configuration API can be called from any thread.
/// Changes are written back to the project file shortly after they're made, so a restart picks them up.
/// </summary>
public sealed class SimulatorRuntime : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly LogicEngine _logic;
    private readonly CancellationTokenSource _tickCts = new();
    private readonly Task _tickLoop;
    private volatile RuntimeDevice[] _devices = [];
    private volatile NetworkLink[] _links = [];
    private List<ClientDocument> _legacyClients = [];
    private List<RoutineTemplate> _routines = [];
    private List<RoutineInstance> _routineInstances = [];
    private List<LogicProgram> _programs = [];
    private List<LogicInstance> _instances = [];
    private string? _lastSavedTagValues;
    private DateTime _dirtySinceUtc = DateTime.MaxValue;
    private int _valueFlushTicks;
    private bool _disposed;
    private long _revision;

    /// <summary>Goes up with every configuration change, so remote viewers can tell their copy is out of date.</summary>
    public long Revision => Interlocked.Read(ref _revision);

    public SimulatorRuntime(PluginCatalog catalog, string? projectPath, string dataDirectory)
    {
        Catalog = catalog;
        ProjectPath = projectPath == null ? null : Path.GetFullPath(projectPath);
        DataDirectory = dataDirectory;
        _logic = new LogicEngine(Tags);
        Engine.Start();
        _tickLoop = TickLoopAsync(_tickCts.Token);
    }

    public PluginCatalog Catalog { get; }
    public SimulationEngine Engine { get; } = new();
    public RuntimeTagDirectory Tags { get; } = new();

    /// <summary>Where the project is loaded from and saved to.</summary>
    public string? ProjectPath { get; private set; }

    /// <summary>Held tag values and other state are kept here.</summary>
    public string DataDirectory { get; }

    public string TagValueDirectory => Path.Combine(DataDirectory, "tag-values");

    public IReadOnlyList<RuntimeDevice> Devices => _devices;
    public IReadOnlyList<NetworkLink> Links => _links;
    public IReadOnlyList<LogicProgram> LogicPrograms { get { lock (_gateLogic) return _programs.ToList(); } }

    /// <summary>The running copies of the programs, each with its own tags.</summary>
    public IReadOnlyList<LogicInstance> LogicInstances { get { lock (_gateLogic) return _instances.ToList(); } }

    /// <summary>The logic engine's fixed scan interval in milliseconds.</summary>
    public int LogicScanMs
    {
        get => _logic.ScanMs;
        set => _logic.ScanMs = value;
    }

    private readonly object _gateLogic = new();
    public bool LogicAutoRun { get; set; }
    public bool LogicRunning => _logic.IsRunning;

    /// <summary>Problems from the last load, e.g. protocols that aren't installed.</summary>
    public IReadOnlyList<string> Warnings { get; private set; } = [];

    public bool SimulationEnabled
    {
        get => Engine.IsEnabled;
        set => Engine.IsEnabled = value;
    }

    /// <summary>How long after the last change the project file is written. Zero writes on the next tick.</summary>
    public TimeSpan AutoSaveDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Runs <paramref name="action"/> while holding the configuration lock.</summary>
    public async Task<T> LockedAsync<T>(Func<Task<T>> action)
    {
        await _gate.WaitAsync();
        try { return await action(); }
        finally { _gate.Release(); }
    }

    public Task LockedAsync(Func<Task> action) => LockedAsync(async () => { await action(); return true; });

    public Task<T> Locked<T>(Func<T> action) => LockedAsync(() => Task.FromResult(action()));

    /// <summary>Marks the project changed: tag references are rebuilt and the file is written after <see cref="AutoSaveDelay"/>.</summary>
    public void MarkChanged()
    {
        Interlocked.Increment(ref _revision);
        Tags.Refresh(_devices);
        if (_dirtySinceUtc == DateTime.MaxValue) _dirtySinceUtc = DateTime.UtcNow;
    }

    public RuntimeDevice? FindDevice(string name) => _devices.FirstOrDefault(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase));
    public NetworkLink? FindLink(string name) => _links.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));

    // ---- Project ----

    /// <summary>Opens <see cref="ProjectPath"/> if it exists. Call once at startup.</summary>
    public Task OpenAsync() => LockedAsync(async () =>
    {
        if (ProjectPath == null || !File.Exists(ProjectPath)) return;
        var doc = await ProjectSerializer.LoadAsync(ProjectPath);
        await LoadCoreAsync(doc, useHeldValues: true);
    });

    /// <summary>Replaces the running project with <paramref name="doc"/> and writes it to the project file.</summary>
    public Task ReplaceAsync(ProjectDocument doc) => LockedAsync(async () =>
    {
        await LoadCoreAsync(doc, useHeldValues: false);
        await SaveCoreAsync();
    });

    /// <summary>
    /// Brings the running project in line with <paramref name="doc"/> without disturbing what didn't change: devices
    /// whose protocol settings are the same keep running and keep their values, and only changed links restart.
    /// Legacy client definitions are retained but not executed. Used by the desktop app, which sends its whole project
    /// after each edit while connected.
    /// </summary>
    public Task ApplyAsync(ProjectDocument doc) => LockedAsync(async () =>
    {
        var missing = new List<string>();
        var devices = new List<RuntimeDevice>();
        var old = _devices.ToList();
        foreach (var dd in doc.Devices)
        {
            var plugin = Catalog.Find(dd.PluginId);
            if (plugin == null) { missing.Add(dd.PluginId); continue; }
            var settings = ProjectSerializer.FromElement(dd.Settings, plugin.ServerSettingsType) ?? plugin.CreateServerSettings([]);
            DeviceWordOrder.Migrate(settings, dd.Settings, dd.Tags);
            var device = old.FirstOrDefault(d => string.Equals(d.Name, dd.Name, StringComparison.OrdinalIgnoreCase) && d.Plugin == plugin);
            if (device != null)
            {
                old.Remove(device);
                bool settingsChanged = ProjectSerializer.ToElement(device.Settings).GetRawText() != ProjectSerializer.ToElement(settings).GetRawText();
                if (settingsChanged)
                {
                    bool wasRunning = device.IsRunning;
                    if (wasRunning) await device.StopAsync();
                    device.UpdateSettings(settings, dd.Faults);
                    device.ReconcileTags(dd.Tags);
                    if (wasRunning) await device.StartAsync();
                }
                else
                {
                    device.UpdateSettings(null, dd.Faults);
                    device.ReconcileTags(dd.Tags);
                }
                device.Name = dd.Name;
            }
            else
            {
                device = new RuntimeDevice(plugin, dd.Name, settings, Engine, dd.Faults);
                foreach (var td in dd.Tags)
                {
                    var tag = device.AddTag(td.ToTag());
                    if (td.Value != null) RuntimeDevice.TryWrite(tag, td.Value, out _);
                }
                foreach (var area in device.DataModel.Areas)
                {
                    if (!dd.Data.TryGetValue(area.ShortName, out var values)) continue;
                    foreach (var (index, value) in values)
                        if (index >= 0 && index < area.Count) area.Write(index, value);
                }
            }
            device.AutoStart = dd.AutoStart;
            device.Group = dd.Group;
            device.ScenarioText = dd.Scenario;
            devices.Add(device);
        }
        foreach (var gone in old) await gone.DisposeAsync();
        _devices = [.. devices];
        Tags.Refresh(_devices);

        _legacyClients = doc.Clients.Select(CloneClientDocument).ToList();
        _routines = doc.Routines.Select(CloneRoutine).ToList();
        _routineInstances = doc.RoutineInstances.Select(CloneRoutineInstance).ToList();

        // Network links use protocol client machinery to exchange data with remote endpoints.
        var links = new List<NetworkLink>();
        var oldLinks = _links.ToList();
        foreach (var ld in doc.Links)
        {
            var plugin = Catalog.Find(ld.PluginId);
            if (plugin is not { SupportsLinks: true }) { missing.Add(ld.PluginId); continue; }
            var json = ProjectSerializer.ToElement(ld).GetRawText();
            var same = oldLinks.FirstOrDefault(l => ProjectSerializer.ToElement(l.ToDocument()).GetRawText() == json);
            if (same != null) { oldLinks.Remove(same); links.Add(same); continue; }
            var previous = oldLinks.FirstOrDefault(l => string.Equals(l.Name, ld.Name, StringComparison.OrdinalIgnoreCase));
            bool wasRunning = previous?.IsRunning == true;
            if (previous != null) { oldLinks.Remove(previous); await previous.StopAsync(); }
            var settings = ProjectSerializer.FromElement(ld.Settings, plugin.ClientSettingsType!) ?? plugin.CreateClientSettings();
            var link = new NetworkLink(plugin, ld.Name, settings, Tags, ld.SourceDescription) { PollIntervalMs = ld.PollIntervalMs, AutoStart = ld.AutoStart };
            foreach (var p in ld.Points) link.AddPoint(p);
            if (wasRunning) link.Start();
            links.Add(link);
        }
        foreach (var gone in oldLinks) await gone.StopAsync();
        _links = [.. links];

        SetLogic(doc);
        if (_logic.IsRunning) LoadLogicEngine();
        UpdateWarnings(missing);
        MarkChanged();
    });

    private static ClientDocument CloneClientDocument(ClientDocument client) =>
        (ClientDocument)ProjectSerializer.FromElement(ProjectSerializer.ToElement(client), typeof(ClientDocument))!;

    private static RoutineTemplate CloneRoutine(RoutineTemplate routine) =>
        (RoutineTemplate)ProjectSerializer.FromElement(ProjectSerializer.ToElement(routine), typeof(RoutineTemplate))!;

    private static RoutineInstance CloneRoutineInstance(RoutineInstance instance) =>
        (RoutineInstance)ProjectSerializer.FromElement(ProjectSerializer.ToElement(instance), typeof(RoutineInstance))!;

    private void UpdateWarnings(List<string> missing)
    {
        var warnings = new List<string>();
        if (missing.Count > 0)
            warnings.Add($"These protocols are not installed and were skipped: {string.Join(", ", missing.Distinct())}");
        if (_legacyClients.Count > 0)
            warnings.Add($"This project contains {_legacyClients.Count} legacy client session(s). They are preserved but will not run.");
        Warnings = warnings;
    }

    /// <summary>Writes the running project to the project file now.</summary>
    public Task SaveAsync() => LockedAsync(SaveCoreAsync);

    /// <summary>The running project as it would be saved.</summary>
    public Task<ProjectDocument> ToDocumentAsync() => Locked(ToDocument);

    private async Task LoadCoreAsync(ProjectDocument doc, bool useHeldValues)
    {
        await ClearCoreAsync();
        var held = useHeldValues && ProjectPath != null ? TagValueCache.Load(ProjectPath, TagValueDirectory)?.CreateLookup() : null;
        var missing = new List<string>();
        var devices = new List<RuntimeDevice>();

        foreach (var dd in doc.Devices)
        {
            var plugin = Catalog.Find(dd.PluginId);
            if (plugin == null) { missing.Add(dd.PluginId); continue; }
            var settings = ProjectSerializer.FromElement(dd.Settings, plugin.ServerSettingsType) ?? plugin.CreateServerSettings([]);
            DeviceWordOrder.Migrate(settings, dd.Settings, dd.Tags);
            var device = new RuntimeDevice(plugin, dd.Name, settings, Engine, dd.Faults) { AutoStart = dd.AutoStart, Group = dd.Group, ScenarioText = dd.Scenario };
            var restore = new List<(SimTag Tag, string Value)>();
            foreach (var td in dd.Tags)
            {
                var tag = device.AddTag(td.ToTag());
                if (td.Value != null) restore.Add((tag, td.Value));
            }
            foreach (var area in device.DataModel.Areas)
            {
                if (!dd.Data.TryGetValue(area.ShortName, out var values)) continue;
                foreach (var (index, value) in values)
                    if (index >= 0 && index < area.Count) area.Write(index, value);
            }
            foreach (var (tag, value) in restore) RuntimeDevice.TryWrite(tag, value, out _);
            if (held != null)
            {
                foreach (var t in device.Tags)
                    if (held.Find(device.Name, t.Name, t.Address, t.DataType) is { } v) RuntimeDevice.TryWrite(t, v, out _);
            }
            devices.Add(device);
        }
        _devices = [.. devices];
        Tags.Refresh(_devices);
        _legacyClients = doc.Clients.Select(CloneClientDocument).ToList();
        _routines = doc.Routines.Select(CloneRoutine).ToList();
        _routineInstances = doc.RoutineInstances.Select(CloneRoutineInstance).ToList();

        var links = new List<NetworkLink>();
        foreach (var ld in doc.Links)
        {
            var plugin = Catalog.Find(ld.PluginId);
            if (plugin is not { SupportsLinks: true }) { missing.Add(ld.PluginId); continue; }
            var settings = ProjectSerializer.FromElement(ld.Settings, plugin.ClientSettingsType!) ?? plugin.CreateClientSettings();
            var link = new NetworkLink(plugin, ld.Name, settings, Tags, ld.SourceDescription) { PollIntervalMs = ld.PollIntervalMs, AutoStart = ld.AutoStart };
            foreach (var p in ld.Points) link.AddPoint(p);
            links.Add(link);
        }
        _links = [.. links];

        SetLogic(doc);
        UpdateWarnings(missing);

        foreach (var d in _devices.Where(d => d.AutoStart)) await d.StartAsync();
        foreach (var l in _links.Where(l => l.AutoStart)) l.Start();
        if (LogicAutoRun && LogicInstances.Count > 0) RunLogicCore();
        _dirtySinceUtc = DateTime.MaxValue;
        Interlocked.Increment(ref _revision);
    }

    private async Task ClearCoreAsync()
    {
        SaveTagValues();
        _lastSavedTagValues = null;
        await _logic.StopAsync();
        foreach (var l in _links) await l.StopAsync();
        foreach (var d in _devices) await d.DisposeAsync();
        _links = [];
        _devices = [];
        _routines = [];
        _routineInstances = [];
        lock (_gateLogic)
        {
            _programs = [];
            _instances = [];
        }
        Tags.Refresh(_devices);
    }

    private ProjectDocument ToDocument()
    {
        var doc = new ProjectDocument();
        foreach (var d in _devices)
        {
            var dd = new DeviceDocument
            {
                PluginId = d.Plugin.Id,
                Name = d.Name,
                AutoStart = d.AutoStart,
                Group = d.Group,
                Settings = ProjectSerializer.ToElement(d.Settings),
                Faults = d.Faults,
                Tags = d.Tags.Select(TagDocument.From).ToList(),
                Scenario = string.IsNullOrWhiteSpace(d.ScenarioText) || d.ScenarioText == ScenarioScript.Help ? null : d.ScenarioText,
            };
            foreach (var area in d.DataModel.Areas)
            {
                var values = new Dictionary<int, ushort>();
                for (int i = 0; i < area.Count; i++)
                {
                    var v = area.Read(i);
                    if (v != 0) values[i] = v;
                }
                if (values.Count > 0) dd.Data[area.ShortName] = values;
            }
            doc.Devices.Add(dd);
        }
        doc.Clients = _legacyClients.Select(CloneClientDocument).ToList();
        doc.Links = _links.Select(l => l.ToDocument()).ToList();
        doc.Routines = _routines.Select(CloneRoutine).ToList();
        doc.RoutineInstances = _routineInstances.Select(CloneRoutineInstance).ToList();
        doc.Logic = LogicPrograms.Select(p => p.Clone()).ToList();
        doc.LogicInstances = LogicInstances.Select(i => i.Clone()).ToList();
        doc.LogicScanMs = LogicScanMs;
        doc.LogicAutoRun = LogicAutoRun;
        return doc;
    }

    private async Task SaveCoreAsync()
    {
        _dirtySinceUtc = DateTime.MaxValue;
        if (ProjectPath == null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(ProjectPath)!);
        var temp = ProjectPath + ".tmp";
        await ProjectSerializer.SaveAsync(ToDocument(), temp);
        File.Move(temp, ProjectPath, overwrite: true);
    }

    // ---- Devices ----

    /// <summary>Adds a device of <paramref name="plugin"/> with fresh settings (no port clash with existing devices).</summary>
    public RuntimeDevice AddDevice(IProtocolPlugin plugin, string? name, bool sampleTags)
    {
        var settings = plugin.CreateServerSettings(_devices.Where(d => d.Plugin == plugin).Select(d => d.Settings));
        name = string.IsNullOrWhiteSpace(name) ? UniqueName($"{plugin.DisplayName} device", _devices.Select(d => d.Name)) : name.Trim();
        if (FindDevice(name) != null) throw new InvalidOperationException($"A device named '{name}' already exists.");
        var device = new RuntimeDevice(plugin, name, settings, Engine);
        if (sampleTags) foreach (var t in plugin.CreateSampleTags()) device.AddTag(t);
        _devices = [.. _devices, device];
        MarkChanged();
        return device;
    }

    public async Task RemoveDeviceAsync(RuntimeDevice device)
    {
        _devices = _devices.Where(d => !ReferenceEquals(d, device)).ToArray();
        await device.DisposeAsync();
        MarkChanged();
    }

    public static string UniqueName(string baseName, IEnumerable<string> existing)
    {
        var used = existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; ; i++)
            if (!used.Contains($"{baseName} {i}")) return $"{baseName} {i}";
    }

    // ---- Logic ----

    public Task RunLogicAsync() => Locked(() => { RunLogicCore(); return true; });

    private void RunLogicCore()
    {
        if (_logic.IsRunning) return;
        Tags.Refresh(_devices);
        LoadLogicEngine();
        _logic.Start();
    }

    private void SetLogic(ProjectDocument doc)
    {
        lock (_gateLogic)
        {
            _programs = doc.Logic.Select(p => p.Clone()).ToList();
            _instances = doc.LogicInstances.Select(i => i.Clone()).ToList();
        }
        LogicScanMs = doc.LogicScanMs;
        LogicAutoRun = doc.LogicAutoRun;
    }

    private void LoadLogicEngine() =>
        _logic.Load(LogicPrograms.Select(p => p.Clone()), LogicInstances.Select(i => i.Clone()));

    /// <summary>Adds imported programs and instances (see <see cref="LogicExchange.Merge"/>); a running engine picks them up.</summary>
    public Task<LogicImportResult> ImportLogicAsync(LogicPackage package) => Locked(() =>
    {
        LogicImportResult result;
        lock (_gateLogic) result = LogicExchange.Merge(_programs, _instances, package);
        if (_logic.IsRunning) LoadLogicEngine();
        MarkChanged();
        return result;
    });

    /// <summary>Changes the logic engine's fixed scan interval.</summary>
    public Task SetLogicScanMsAsync(int scanMs) => Locked(() =>
    {
        LogicScanMs = scanMs;
        MarkChanged();
        return true;
    });

    /// <summary>How the logic scan cycle is keeping up.</summary>
    public EngineStatistics LogicStatistics => _logic.Statistics;

    public Task StopLogicAsync() => LockedAsync(() => _logic.StopAsync());

    /// <summary>Live values of one program instance while logic runs.</summary>
    public ProgramSnapshot? LogicSnapshot(string instanceId) => _logic.Snapshot(instanceId);

    // ---- Held values (see TagValueCache) ----

    private void SaveTagValues()
    {
        if (ProjectPath == null) return;
        var snapshot = new TagValueSnapshot { ProjectPath = ProjectPath };
        foreach (var d in _devices)
        {
            foreach (var tag in d.Tags)
            {
                if ((SimulationEnabled && tag.Simulation.IsActive) || RuntimeDevice.ReadText(tag) is not { } value) continue;
                snapshot.Tags.Add(new TagValueEntry { Device = d.Name, Tag = tag.Name, Address = tag.Address, DataType = tag.DataType, Value = value });
            }
        }
        var content = TagValueCache.Serialize(snapshot);
        if (content == _lastSavedTagValues) return;
        snapshot.SavedUtc = DateTime.UtcNow;
        if (TagValueCache.Save(snapshot, TagValueDirectory)) _lastSavedTagValues = content;
    }

    // ---- Background housekeeping ----

    private async Task TickLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                foreach (var d in _devices) d.Tick();
                if (!await _gate.WaitAsync(0, ct)) continue; // a configuration change is in progress; try next tick
                try
                {
                    if (_dirtySinceUtc != DateTime.MaxValue && DateTime.UtcNow - _dirtySinceUtc >= AutoSaveDelay)
                    {
                        try { await SaveCoreAsync(); }
                        catch (Exception ex) { Warnings = [$"Couldn't save the project: {ex.Message}"]; }
                    }
                    if (++_valueFlushTicks >= 40) // every 10 s
                    {
                        _valueFlushTicks = 0;
                        SaveTagValues();
                    }
                }
                finally { _gate.Release(); }
            }
        }
        catch (OperationCanceledException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _tickCts.Cancel();
        try { await _tickLoop; } catch (OperationCanceledException) { }
        await _gate.WaitAsync();
        try
        {
            if (_dirtySinceUtc != DateTime.MaxValue) { try { await SaveCoreAsync(); } catch (Exception) { } }
            SaveTagValues();
            await _logic.StopAsync();
            _logic.Dispose();
            foreach (var l in _links) await l.StopAsync();
            foreach (var d in _devices) await d.DisposeAsync();
            Engine.Dispose();
        }
        finally { _gate.Release(); }
    }
}
