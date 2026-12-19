using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Runtime;

/// <summary>A simulated device (server) without a user interface: the headless counterpart of the desktop app's device page.</summary>
public sealed class RuntimeDevice : IAsyncDisposable
{
    private readonly SimulationEngine _engine;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _tagsGate = new();
    private readonly Dictionary<SimTag, string?> _tagErrors = [];
    private List<SimTag> _tags = [];
    private IProtocolServer? _server;
    private ScenarioRunner? _scenario;
    private long _lastRequests;
    private DateTime _lastSample = DateTime.UtcNow;

    public RuntimeDevice(IProtocolPlugin plugin, string name, object settings, SimulationEngine engine, FaultSettings? faults = null)
    {
        Plugin = plugin;
        Name = name;
        Settings = settings;
        _engine = engine;
        Faults = faults ?? new FaultSettings();
        DataModel = plugin.CreateDataModel(settings);
    }

    public IProtocolPlugin Plugin { get; }
    public string Name { get; set; }

    /// <summary>The plugin's settings object. Replaced (with a new data model) only while the device is stopped.</summary>
    public object Settings { get; private set; }

    public IDeviceDataModel DataModel { get; private set; }
    public FaultSettings Faults { get; private set; }
    public bool AutoStart { get; set; }

    /// <summary>Group the desktop app lists the device in (kept so it survives a round trip through the server).</summary>
    public string? Group { get; set; }

    public string? ScenarioText { get; set; }
    public ServerStatistics Statistics { get; } = new();
    public TrafficLog TrafficLog { get; } = new();
    public LogBuffer Log { get; } = new();
    public ServerState State { get; private set; } = ServerState.Stopped;
    public string? LastError { get; private set; }
    public bool IsRunning => State == ServerState.Running;
    public string Endpoint => Plugin.DescribeServer(Settings);
    public double RequestsPerSecond { get; private set; }

    public IReadOnlyList<SimTag> Tags { get { lock (_tagsGate) return _tags.ToList(); } }

    public string? TagError(SimTag tag) { lock (_tagsGate) return _tagErrors.GetValueOrDefault(tag); }

    public SimTag? FindTag(string nameOrAddress)
    {
        var tags = Tags;
        return tags.FirstOrDefault(t => string.Equals(t.Name, nameOrAddress, StringComparison.OrdinalIgnoreCase))
               ?? tags.FirstOrDefault(t => string.Equals(t.Address, nameOrAddress, StringComparison.OrdinalIgnoreCase));
    }

    // ---- Server lifecycle ----

    public async Task StartAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (_server != null) return;
            var server = Plugin.CreateServer(Settings, DataModel, new ServerContext(TrafficLog, Faults, Statistics));
            server.StateChanged += OnServerStateChanged;
            _server = server;
            State = ServerState.Starting;
            try
            {
                await server.StartAsync();
                LastError = null;
                State = ServerState.Running;
                TrafficLog.Info("", $"Started on {Endpoint}");
            }
            catch (Exception ex)
            {
                server.StateChanged -= OnServerStateChanged;
                _server = null;
                await server.DisposeAsync();
                LastError = ex.Message;
                State = ServerState.Faulted;
                TrafficLog.Error("", $"Couldn't start: {ex.Message}");
            }
        }
        finally { _lifecycle.Release(); }
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            var server = _server;
            if (server == null) return;
            State = ServerState.Stopping;
            try { await server.StopAsync(); }
            finally
            {
                server.StateChanged -= OnServerStateChanged;
                await server.DisposeAsync();
                _server = null;
                State = ServerState.Stopped;
                TrafficLog.Info("", "Stopped");
            }
        }
        finally { _lifecycle.Release(); }
    }

    private void OnServerStateChanged(object? sender, EventArgs e)
    {
        var server = (IProtocolServer)sender!;
        if (!ReferenceEquals(server, _server)) return;
        if (server.State == ServerState.Faulted) LastError = server.LastError;
        State = server.State;
    }

    public IReadOnlyList<ConnectionInfo> Connections => _server?.GetConnections() ?? [];

    public void DropConnection(long id) => _server?.DropConnection(id);

    /// <summary>Replaces the plugin settings and fault settings. Settings can only change while the device is stopped.</summary>
    public void UpdateSettings(object? settings, FaultSettings? faults)
    {
        if (faults != null) Faults = faults;
        if (settings == null) return;
        if (_server != null) throw new InvalidOperationException("Stop the device before changing its settings.");

        // Rebuild the data model for the new settings and move the tags (and register values) over.
        var oldModel = DataModel;
        var newModel = Plugin.CreateDataModel(settings);
        for (int a = 0; a < oldModel.Areas.Count && a < newModel.Areas.Count; a++)
        {
            var src = oldModel.Areas[a];
            var dst = newModel.Areas[a];
            for (int i = 0; i < Math.Min(src.Count, dst.Count); i++) dst.Write(i, src.Read(i));
        }
        var values = Tags.Select(t => (Tag: t, Value: ReadText(t))).ToList();
        foreach (var t in values) Unbind(t.Tag);
        Settings = settings;
        DataModel = newModel;
        foreach (var (tag, value) in values)
        {
            Bind(tag);
            if (value != null && !tag.Simulation.IsActive) RestoreValue(tag, value);
        }
    }

    // ---- Tags ----

    public SimTag AddTag(SimTag tag)
    {
        Bind(tag);
        lock (_tagsGate) _tags.Add(tag);
        _engine.Add(tag);
        return tag;
    }

    public void RemoveTag(SimTag tag)
    {
        _engine.Remove(tag);
        lock (_tagsGate)
        {
            _tags = _tags.Where(t => !ReferenceEquals(t, tag)).ToList();
            _tagErrors.Remove(tag);
        }
        Unbind(tag);
    }

    public void RemoveAllTags()
    {
        foreach (var t in Tags) RemoveTag(t);
    }

    /// <summary>Applies a new definition to a tag; rebinds it when the address, type or word order changed.</summary>
    public void UpdateTag(SimTag tag, string name, string address, TagDataType type, WordOrder order, string description,
        bool writable, SimulationSettings simulation)
    {
        bool rebind = !string.Equals(tag.Address, address.Trim(), StringComparison.Ordinal) || tag.DataType != type || tag.WordOrder != order;
        tag.Name = name;
        tag.Description = description;
        tag.Simulation = simulation;
        tag.Writable = writable; // after the simulation: a writeable tag's simulation becomes None
        if (!rebind) return;
        Unbind(tag);
        tag.Address = address;
        tag.DataType = type;
        tag.WordOrder = order;
        Bind(tag);
    }

    /// <summary>
    /// Makes the tags match <paramref name="docs"/> by name: changed definitions are applied in place, new tags are added
    /// (with their saved value) and tags that aren't listed are removed. Values of tags that stay are left alone.
    /// </summary>
    public void ReconcileTags(IReadOnlyList<Core.Project.TagDocument> docs)
    {
        var existing = Tags.GroupBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var keep = new List<SimTag>();
        foreach (var td in docs)
        {
            if (existing.Remove(td.Name, out var tag))
            {
                UpdateTag(tag, td.Name, td.Address, td.DataType, td.WordOrder, td.Description, td.Writable, td.Simulation.Clone());
                tag.ClientId = td.ClientId;
                tag.ClientTagId = td.ClientTagId;
                keep.Add(tag);
            }
            else
            {
                var added = AddTag(td.ToTag());
                if (td.Value != null && !added.Simulation.IsActive) RestoreValue(added, td.Value);
                keep.Add(added);
            }
        }
        foreach (var gone in existing.Values) RemoveTag(gone);
        // Duplicate names (only possible in hand-edited files) and the order come from the document.
        foreach (var t in Tags.Where(t => !keep.Contains(t))) RemoveTag(t);
        lock (_tagsGate) _tags = keep.Where(t => _tags.Contains(t)).ToList();
    }

    private void Bind(SimTag tag)
    {
        try
        {
            tag.Binding = DataModel.Bind(tag.Address, tag.DataType, tag.WordOrder);
            lock (_tagsGate) _tagErrors.Remove(tag);
        }
        catch (Exception ex)
        {
            tag.Binding = null;
            lock (_tagsGate) _tagErrors[tag] = ex.Message;
        }
    }

    private static void Unbind(SimTag tag)
    {
        var b = tag.Binding;
        tag.Binding = null;
        b?.Dispose();
    }

    public static string? ReadText(SimTag tag)
    {
        try { return tag.Binding is { } b ? ValueConverter.Format(b.Read()) : null; }
        catch (Exception) { return null; }
    }

    internal static void RestoreValue(SimTag tag, string value)
    {
        try { tag.Binding?.Write(value); }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or InvalidOperationException) { }
    }

    public static bool TryWrite(SimTag tag, string value, out string? error)
    {
        error = null;
        if (!tag.CanEditValue)
        {
            error = tag.SourceError ?? "The source tag is read-only or unavailable.";
            return false;
        }
        if (tag.Binding is not { } b)
        {
            error = "The tag's address is invalid.";
            return false;
        }
        try
        {
            b.Write(value);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or InvalidOperationException)
        {
            error = ex.Message;
            return false;
        }
    }

    // ---- Scenario ----

    public bool IsScenarioRunning => _scenario != null;
    public ScenarioRunner? Scenario => _scenario;

    public string ScenarioStatus => _scenario is { } s
        ? $"{s.ElapsedSeconds:0}s / {s.DurationSeconds:0}s" + (s.CurrentStep.Length > 0 ? $" · {s.CurrentStep}" : "") + (s.Errors > 0 ? $" · {s.Errors} problem(s)" : "")
        : string.Empty;

    /// <summary>Starts the device's scenario script. Throws <see cref="FormatException"/> when it can't run.</summary>
    public void RunScenario(double speed = 1)
    {
        if (_scenario != null) return;
        var script = ScenarioScript.Parse(ScenarioText);
        if (script.Steps.Count == 0) throw new FormatException("The scenario has no steps.");
        var runner = new ScenarioRunner(script, new ScenarioHost(this), speed);
        if (runner.MissingTags.Count > 0)
            throw new FormatException($"No tag named {string.Join(", ", runner.MissingTags.Select(t => $"'{t}'"))} on this device.");
        runner.Completed += (r, error) =>
        {
            if (!ReferenceEquals(r, _scenario)) return;
            _scenario = null;
            r.Dispose();
            if (error != null) TrafficLog.Error("", $"Scenario: {error.Message}");
        };
        _scenario = runner;
        runner.Start();
    }

    public async Task StopScenarioAsync()
    {
        var runner = _scenario;
        if (runner == null) return;
        _scenario = null;
        await runner.StopAsync();
        runner.Dispose();
        TrafficLog.Info("", "Scenario stopped");
    }

    // ---- Replay ----

    private TagReplayer? _replayer;

    /// <summary>The recording being played back into the tags, or null.</summary>
    public TagReplayer? Replayer => _replayer;

    /// <summary>File name of the recording being played back.</summary>
    public string ReplayName { get; private set; } = string.Empty;

    /// <summary>
    /// Plays a recording back into the device's tags (matched by name, then address); their simulation pauses meanwhile.
    /// Returns the recorded tags that aren't on the device. Throws <see cref="FormatException"/> when none are.
    /// </summary>
    public IReadOnlyList<string> StartReplay(TagRecording recording, string name, double speed, bool loop)
    {
        if (_replayer != null) throw new InvalidOperationException("A recording is already being replayed; stop it first.");
        if (recording.Samples.Count == 0) throw new FormatException("The recording contains no values.");
        var tags = Tags;
        var byName = new Dictionary<string, SimTag>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tags) byName.TryAdd(t.Name, t);
        foreach (var t in tags) byName.TryAdd(t.Address, t);
        var replayer = new TagReplayer(recording, n => byName.GetValueOrDefault(n), speed, loop);
        if (replayer.MissingTags.Count == recording.TagNames.Count)
        {
            replayer.Dispose();
            throw new FormatException("None of the recorded tags exist on this device. Tags are matched by name or address.");
        }
        replayer.Completed += r =>
        {
            if (Interlocked.CompareExchange(ref _replayer, null, r) != r) return;
            r.Dispose();
            TrafficLog.Info("", $"Replay of {ReplayName} finished");
        };
        ReplayName = name;
        _replayer = replayer;
        replayer.Start();
        TrafficLog.Info("", $"Replaying {name} at {replayer.Speed:0.##}×{(loop ? ", looping" : "")}");
        return replayer.MissingTags;
    }

    public async Task StopReplayAsync()
    {
        var replayer = Interlocked.Exchange(ref _replayer, null);
        if (replayer == null) return;
        await replayer.StopAsync();
        replayer.Dispose();
        TrafficLog.Info("", "Replay stopped");
    }

    private sealed class ScenarioHost(RuntimeDevice device) : IScenarioHost
    {
        public SimTag? FindTag(string nameOrAddress) => device.FindTag(nameOrAddress);
        public FaultSettings Faults => device.Faults;
        public Task SetDeviceRunningAsync(bool running) => running ? device.StartAsync() : device.StopAsync();
        public void Log(string message) => device.TrafficLog.Info("", message);
    }

    /// <summary>Called periodically by the runtime: drains the traffic log and samples the request rate.</summary>
    internal void Tick()
    {
        Log.DrainFrom(TrafficLog);
        var now = DateTime.UtcNow;
        double secs = (now - _lastSample).TotalSeconds;
        if (secs < 1) return;
        long requests = Statistics.Requests;
        RequestsPerSecond = Math.Round(Math.Max(0, requests - _lastRequests) / secs, 1);
        _lastRequests = requests;
        _lastSample = now;
    }

    public async ValueTask DisposeAsync()
    {
        await StopScenarioAsync();
        await StopReplayAsync();
        await StopAsync();
        RemoveAllTags();
    }
}
