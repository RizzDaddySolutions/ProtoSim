using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using ProtoSim.App.Platform;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using ProtoSim.App.Mvvm;
using ProtoSim.Core;
using ProtoSim.Core.Data;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;
using ProtoSim.App.Services;
using ProtoSim.Remote.Contracts;

namespace ProtoSim.App.ViewModels;

/// <summary>
/// Every tag in the project as "Device/Tag" (and "Device/Address", and the bare tag name when only one device has it). Rebuilt on the UI thread; read from the scan thread.
/// </summary>
public sealed class ProjectTagDirectory : ITagDirectory
{
    private volatile Dictionary<string, SimTag> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly ClientLogicTags _clients = new();
    private string _signature = string.Empty;
    private List<object> _tagIdentities = [];
    private Dictionary<string, string> _referenceByLabel = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<SimTag, string> _labels = [];
    private Dictionary<SimTag, (DeviceViewModel Device, TagViewModel Tag)> _localTags = [];
    private Dictionary<SimTag, (ClientSession Client, ClientTag Tag)> _remoteTags = [];

    public static string Reference(DeviceViewModel device, SimTag tag) => $"{device.Name}/{tag.Name}";

    public string StoredReference(string label) => _referenceByLabel.GetValueOrDefault(label, label);

    public string DisplayReference(string reference) => Find(reference) is { } tag
        ? _labels.GetValueOrDefault(tag, reference) : reference;

    public SimTag? Find(string reference)
    {
        reference = StoredReference(reference.Trim());
        return _clients.Find(reference) ?? _map.GetValueOrDefault(reference);
    }

    public string EditableValue(string reference)
    {
        var tag = Find(reference) ?? throw new InvalidOperationException("The tag is unavailable.");
        if (_remoteTags.TryGetValue(tag, out var remote))
        {
            if (!remote.Tag.CanWrite) throw new InvalidOperationException(remote.Tag.Error ?? "The remote tag is read-only.");
            return remote.Tag.ValueText;
        }
        if (!tag.Writable || !tag.CanEditValue)
            throw new InvalidOperationException(tag.SourceError ?? "The tag is read-only.");
        return ValueConverter.Format((tag.Binding ?? throw new InvalidOperationException("The tag address is invalid.")).Read());
    }

    public async Task WriteValueAsync(string reference, string value)
    {
        if (RemoteSession.Current is { } session) await session.FlushAsync();
        EditableValue(reference);
        var tag = Find(reference)!;
        var converted = ValueConverter.Coerce(value, tag.DataType);
        if (_remoteTags.TryGetValue(tag, out var remote))
        {
            if (RemoteSession.Current is { } server)
                await server.Client.WriteClientTagAsync(remote.Client.Id, remote.Tag.Id, ValueConverter.Format(converted));
            else
            {
                remote.Tag.RequestWrite(converted);
                await remote.Client.ReadAsync();
                if (remote.Tag.HasError) throw new InvalidOperationException(remote.Tag.Error);
            }
        }
        else if (_localTags.TryGetValue(tag, out var local))
        {
            if (RemoteSession.Current is { } server)
                await server.Client.WriteValueAsync(local.Device.Name, tag.Name, ValueConverter.Format(converted));
            else tag.Binding!.Write(converted);
            local.Tag.Refresh();
        }
        else throw new InvalidOperationException("The tag is unavailable.");
    }

    /// <summary>What a dashboard control shows for a tag: its value, and whether the user can change it.</summary>
    /// <param name="Writeable">The tag's Writeable setting (external clients may write it); a remote tag's when it accepts writes.</param>
    public sealed record TagProbe(string Display, TagDataType DataType, string Value, bool CanEdit, string? Problem, bool Writeable = true);

    /// <summary>
    /// The tag's live value and whether it can be set by hand, by the same rules as the tag grids: a local tag can be
    /// unless it takes its value from a read-only remote tag; a remote endpoint's tag when the remote side accepts writes.
    /// Null when there is no such tag.
    /// </summary>
    public TagProbe? Probe(string reference)
    {
        var tag = Find(reference);
        if (tag == null) return null;
        var display = DisplayReference(reference);
        if (_remoteTags.TryGetValue(tag, out var remote))
            return new(display, remote.Tag.DataType, remote.Tag.ValueText, remote.Tag.CanWrite,
                remote.Tag.Error ?? (remote.Tag.CanWrite ? null : "The remote tag is read-only."), remote.Tag.CanWrite);
        if (!_localTags.TryGetValue(tag, out var local)) return null;
        string value;
        try { value = tag.Binding is { } b ? ValueConverter.Format(b.Read()) : string.Empty; }
        catch (Exception) { value = string.Empty; }
        bool canEdit = tag.CanEditValue && tag.Binding != null;
        return new(display, tag.DataType, value, canEdit,
            tag.SourceError ?? (tag.Binding == null ? local.Tag.Error ?? "The tag address is invalid." : canEdit ? null : "The remote source tag is read-only."),
            tag.Writable);
    }

    /// <summary>Sets a tag's value as typing it into the tag grid does (on the server too while connected to one).</summary>
    public async Task SetValueAsync(string reference, string value)
    {
        var tag = Find(reference) ?? throw new InvalidOperationException("The tag is unavailable.");
        var converted = ValueConverter.Coerce(value, tag.DataType);
        if (_remoteTags.TryGetValue(tag, out var remote))
        {
            if (!remote.Tag.CanWrite) throw new InvalidOperationException(remote.Tag.Error ?? "The remote tag is read-only.");
            if (RemoteSession.Current is { } server)
            {
                await server.FlushAsync();
                await server.Client.WriteClientTagAsync(remote.Client.Id, remote.Tag.Id, ValueConverter.Format(converted));
            }
            else
            {
                remote.Tag.RequestWrite(converted);
                await remote.Client.ReadAsync();
                if (remote.Tag.HasError) throw new InvalidOperationException(remote.Tag.Error);
            }
        }
        else if (_localTags.TryGetValue(tag, out var local))
        {
            if (!tag.CanEditValue) throw new InvalidOperationException(tag.SourceError ?? "The remote source tag is read-only.");
            local.Tag.ValueText = ValueConverter.Format(converted);
            if (local.Tag.Error is { } error) throw new InvalidOperationException(error);
        }
        else throw new InvalidOperationException("The tag is unavailable.");
    }

    /// <summary>Tag references for pickers, by device or client then tag name.</summary>
    public IReadOnlyList<string> References { get; private set; } = [];
    public int Revision { get; private set; }

    /// <summary>Rebuilds the map when devices, clients or tags changed. Returns true when it did.</summary>
    public bool Refresh(IEnumerable<DeviceViewModel> devices, IEnumerable<ClientSession>? clients = null)
    {
        var list = devices.ToList();
        var clientList = (clients ?? []).ToList();
        var identities = list.SelectMany(d => new object[] { d }.Concat(d.Tags.Cast<object>()))
            .Concat(clientList.SelectMany(c => new object[] { c }.Concat(c.Tags.Cast<object>()))).ToList();
        var signature = System.Text.Json.JsonSerializer.Serialize(new
        {
            Devices = list.Select(d => new { d.Name, Tags = d.Tags.Select(t => new { t.Tag.Name, t.Tag.Address }) }),
            Clients = clientList.Select(c => new { c.Id, c.Name, Tags = c.Tags.Select(t => new { t.Id, t.Name, t.Address, t.DataType }) }),
        });
        if (signature == _signature && identities.SequenceEqual(_tagIdentities)) return false;
        _signature = signature;
        _tagIdentities = identities;

        var map = new Dictionary<string, SimTag>(StringComparer.OrdinalIgnoreCase);
        var refs = new List<string>();
        foreach (var d in list)
        {
            foreach (var t in d.Tags.Select(t => t.Tag))
            {
                var r = Reference(d, t);
                if (map.TryAdd(r, t)) refs.Add(r);
            }
            foreach (var t in d.Tags.Select(t => t.Tag)) map.TryAdd($"{d.Name}/{t.Address}", t);
        }
        TagNames.AddUnique(map, list.SelectMany(d => d.Tags.Select(t => t.Tag)));
        _clients.Refresh(clientList);
        var referenceByLabel = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var labels = new Dictionary<SimTag, string>();
        var remoteTags = new Dictionary<SimTag, (ClientSession Client, ClientTag Tag)>();
        var used = map.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var client in clientList)
        foreach (var tag in client.Tags)
        {
            var reference = ClientLogicTags.Reference(client, tag);
            if (_clients.Find(reference) is not { } facade) continue;
            var label = $"{client.Name}/{tag.Name}";
            var unique = label;
            for (int n = 2; !used.Add(unique); n++) unique = $"{label} ({n})";
            referenceByLabel.Add(unique, reference);
            labels[facade] = unique;
            remoteTags[facade] = (client, tag);
            refs.Add(unique);
        }
        _referenceByLabel = referenceByLabel;
        _labels = labels;
        _remoteTags = remoteTags;
        _localTags = list.SelectMany(d => d.Tags.Select(t => (Device: d, Tag: t)))
            .ToDictionary(t => t.Tag.Tag);
        _map = map;
        References = refs;
        Revision++;
        return true;
    }
}

/// <summary>A palette entry: a block type, or a project tag that becomes a Tag In/out block.</summary>
public sealed class PaletteItemViewModel(string title, string description, BlockDef def, string? tagReference = null)
{
    public string Title { get; } = title;
    public string Description { get; } = description;
    public BlockDef Def { get; } = def;
    public string? TagReference { get; } = tagReference;
}

public sealed class PaletteGroupViewModel(string name, IReadOnlyList<PaletteItemViewModel> items)
{
    public string Name { get; } = name;
    public IReadOnlyList<PaletteItemViewModel> Items { get; } = items;
}

/// <summary>The Logic page: programs (templates), their instances, the palette, and the engine that runs them.</summary>
public sealed class LogicViewModel : ObservableObject
{
    private readonly ProjectTagDirectory _directory;
    private readonly LogicEngine _engine;
    private readonly DispatcherTimer _reload;
    private ProgramViewModel? _selectedProgram;
    private string _status = "Stopped";
    private bool _autoRun;
    private int _scanMs = LogicSetup.DefaultScanMs;
    private string _tagFilter = string.Empty;
    private IReadOnlyList<PaletteItemViewModel> _tagItems = [];
    private int _tagRevision;
    private readonly Dictionary<string, (LogicProgram Program, List<LogicInstance> Instances, string Signature)> _savedPrograms = [];

    public Func<Task<bool>>? SaveProjectAsync { get; set; }

    public LogicViewModel(ProjectTagDirectory directory)
    {
        _directory = directory;
        _engine = new LogicEngine(directory) { ScanMs = _scanMs };
        _reload = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => ReloadEngine());

        Palette = BlockLibrary.Categories
            .Select(c => new PaletteGroupViewModel(c, BlockLibrary.All.Where(d => d.Category == c)
                .Select(d => new PaletteItemViewModel(d.DisplayName, d.Description, d)).ToList()))
            .ToList();

        AddProgramCommand = new RelayCommand(AddNewProgram);
        RemoveProgramCommand = new RelayCommand(RemoveProgram, () => SelectedProgram != null);
        RenameProgramCommand = new RelayCommand(RenameProgram, () => SelectedProgram != null);
        EditInstanceCommand = new RelayCommand(p => (p as InstanceViewModel)?.EditValues(), p => p is InstanceViewModel);
        DuplicateProgramCommand = new RelayCommand(DuplicateProgram, () => SelectedProgram != null);
        RunCommand = new RelayCommand(Run, () => !IsRunning);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsRunning);
        DeleteSelectionCommand = new RelayCommand(() => SelectedProgram?.DeleteSelection(), () => SelectedProgram?.Selected != null);
        AddParameterCommand = new RelayCommand(() => SelectedProgram?.AddParameter(), () => SelectedProgram != null);
        RemoveParameterCommand = new RelayCommand(p => SelectedProgram?.RemoveParameter(p as ParameterViewModel), p => p is ParameterViewModel);
        AddInstanceCommand = new RelayCommand(() => SelectedProgram?.AddInstance(), () => SelectedProgram != null);
        RemoveInstanceCommand = new RelayCommand(p => SelectedProgram?.RemoveInstance(p as InstanceViewModel), p => p is InstanceViewModel);
        ImportCommand = new RelayCommand(Import);
        ExportProgramCommand = new RelayCommand(p => ExportProgram(p as string), _ => SelectedProgram != null);
        ExportAllCommand = new RelayCommand(ExportAll, () => Programs.Count > 0);
        ExportInstancesCommand = new RelayCommand(p => ExportInstances(p as string ?? "program"), _ => Programs.Count > 0);
    }

    public ObservableCollection<ProgramViewModel> Programs { get; } = [];
    public IReadOnlyList<PaletteGroupViewModel> Palette { get; }

    public ICommand AddProgramCommand { get; }
    public ICommand RemoveProgramCommand { get; }
    public ICommand RenameProgramCommand { get; }
    public ICommand EditInstanceCommand { get; }
    public ICommand DuplicateProgramCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand DeleteSelectionCommand { get; }
    public ICommand AddParameterCommand { get; }
    public ICommand RemoveParameterCommand { get; }
    public ICommand AddInstanceCommand { get; }
    public ICommand RemoveInstanceCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand ExportProgramCommand { get; }
    public ICommand ExportAllCommand { get; }
    public ICommand ExportInstancesCommand { get; }

    public IReadOnlyList<LogicParameterKind> ParameterKinds { get; } = Enum.GetValues<LogicParameterKind>();

    private bool _isUndocked;

    /// <summary>Moves the designer between the main window and its own window (set by the main window).</summary>
    public ICommand? ToggleDockCommand { get; set; }

    /// <summary>True when the designer lives in its own window.</summary>
    public bool IsUndocked
    {
        get => _isUndocked;
        set
        {
            if (!SetProperty(ref _isUndocked, value)) return;
            OnPropertyChanged(nameof(DockLabel));
            OnPropertyChanged(nameof(DockIcon));
        }
    }

    public string DockLabel => IsUndocked ? "Dock in main window" : "Undock";
    public string DockIcon => IsUndocked ? "" : "";

    public ProgramViewModel? SelectedProgram
    {
        get => _selectedProgram;
        set
        {
            if (SetProperty(ref _selectedProgram, value)) CommandManager.InvalidateRequerySuggested();
        }
    }

    public int InstanceCount => Programs.Sum(p => p.Instances.Count);

    private static string ProgramSignature(LogicProgram program, List<LogicInstance> instances) =>
        System.Text.Json.JsonSerializer.Serialize(new { Program = program, Instances = instances });

    public void MarkProgramsSaved() => MarkProgramsSaved(ToModels(), InstanceModels());

    public void MarkProgramsSaved(IEnumerable<LogicProgram> programs, IEnumerable<LogicInstance> instances)
    {
        _savedPrograms.Clear();
        var byProgram = instances.ToLookup(i => i.ProgramId, StringComparer.Ordinal);
        foreach (var program in programs)
        {
            var model = program.Clone();
            var savedInstances = byProgram[program.Id].Select(i => i.Clone()).ToList();
            _savedPrograms[program.Id] = (model, savedInstances, ProgramSignature(model, savedInstances));
        }
    }

    public void ForgetSavedPrograms() => _savedPrograms.Clear();

    public bool ConfirmProgramChange()
    {
        var program = SelectedProgram;
        if (program == null) return true;
        if (RemoteSession.Current is { } remote)
        {
            try { Modal.Wait(FlushRemoteAsync(remote)); return true; }
            catch (Exception ex)
            {
                Views.MessageDialog.Show(RemoteSession.Describe(ex), "Couldn't Send Changes to Server", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }
        if (_savedPrograms.TryGetValue(program.Id, out var saved) &&
            saved.Signature == ProgramSignature(program.ToModel(), program.ToInstanceModels())) return true;
        var answer = Views.MessageDialog.Show($"The program '{program.Name}' has unsaved changes. Save the project before continuing?",
            "Unsaved Logic Changes", MessageBoxButton.SaveDiscardCancel, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Cancel || answer == MessageBoxResult.None) return false;
        if (answer == MessageBoxResult.Yes)
        {
            try { return SaveProjectAsync != null && Modal.Wait(SaveProjectAsync()); }
            catch (Exception ex)
            {
                Views.MessageDialog.Show(RemoteSession.Describe(ex), "Couldn't Save Project", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }
        int index = Programs.IndexOf(program);
        if (index < 0) return true;
        program.Changed -= OnProgramChanged;
        if (_savedPrograms.TryGetValue(program.Id, out saved))
        {
            var restored = new ProgramViewModel(saved.Program.Clone(), saved.Instances.Select(i => i.Clone()), this);
            restored.Changed += OnProgramChanged;
            Programs[index] = restored;
            SelectedProgram = restored;
        }
        else
        {
            Programs.RemoveAt(index);
            SelectedProgram = null;
        }
        OnProgramChanged();
        return true;
    }

    private static async Task<bool> FlushRemoteAsync(RemoteSession remote)
    {
        await remote.FlushAsync();
        return true;
    }

    /// <summary>The engine's fixed scan interval in milliseconds; every instance runs once per scan.</summary>
    public int ScanMs
    {
        get => _scanMs;
        set
        {
            int v = LogicSetup.ClampScanMs(value);
            if (!SetProperty(ref _scanMs, v)) return;
            _engine.ScanMs = v;
        }
    }

    public bool IsRunning => RemoteSession.Current != null ? _remoteRunning : _engine.IsRunning;

    // While connected to a server, the programs run there; these mirror its state.
    private bool _remoteRunning;
    private Dictionary<string, ProgramSnapshot> _remoteSnapshots = [];
    private LogicStatsDto? _remoteStats;

    private ProgramSnapshot? Snapshot(string instanceId) =>
        RemoteSession.Current != null ? _remoteSnapshots.GetValueOrDefault(instanceId) : _engine.Snapshot(instanceId);

    /// <summary>Shows whether logic runs on the server, and its live values.</summary>
    public void ApplyRemote(bool running, Dictionary<string, ProgramStateDto> instances, LogicStatsDto? stats)
    {
        _remoteSnapshots = instances.ToDictionary(p => p.Key, p => new ProgramSnapshot(p.Value.Scans, p.Value.LastScanMs,
            p.Value.Blocks.ToDictionary(b => b.Key, b => new BlockSnapshot(b.Value.Inputs, b.Value.Outputs, b.Value.Error)), p.Value.Problems));
        _remoteStats = stats;
        if (running == _remoteRunning) return;
        _remoteRunning = running;
        OnPropertyChanged(nameof(IsRunning));
        if (!running)
        {
            foreach (var p in Programs) p.ApplyLive(null);
            Status = "Stopped";
        }
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Back to running programs here after disconnecting from a server.</summary>
    public void ClearRemote()
    {
        _remoteSnapshots = [];
        _remoteStats = null;
        _remoteRunning = false;
        OnPropertyChanged(nameof(IsRunning));
        Status = "Stopped";
    }

    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    /// <summary>Start the logic automatically when the project opens.</summary>
    public bool AutoRun { get => _autoRun; set => SetProperty(ref _autoRun, value); }

    public IReadOnlyList<string> TagReferences => _directory.References;

    /// <summary>Finds tags for binding checks.</summary>
    internal ITagDirectory Directory => _directory;
    internal ProjectTagDirectory ProjectTags => _directory;

    /// <summary>Project tags in the palette, filtered by <see cref="TagFilter"/>.</summary>
    public IReadOnlyList<PaletteItemViewModel> TagItems { get => _tagItems; private set => SetProperty(ref _tagItems, value); }

    public string TagFilter
    {
        get => _tagFilter;
        set { if (SetProperty(ref _tagFilter, value ?? string.Empty)) RebuildTagItems(); }
    }

    private void RebuildTagItems()
    {
        var tagIn = BlockLibrary.Find("TAG_IN")!;
        TagItems = _directory.References
            .Where(r => _tagFilter.Length == 0 || r.Contains(_tagFilter, StringComparison.OrdinalIgnoreCase))
            .Select(r => new PaletteItemViewModel(r, "Drag onto the canvas: a Tag In block. Hold Ctrl while dropping for a Tag Out block.", tagIn, _directory.StoredReference(r)))
            .ToList();
    }

    private string UniqueName(string baseName = "Program")
    {
        var used = Programs.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; ; i++) if (!used.Contains($"{baseName} {i}")) return $"{baseName} {i}";
    }

    /// <summary>A name for a program, asked for until it is unique; null when the user cancels.</summary>
    private string? AskProgramName(string title, string initial, ProgramViewModel? renaming)
    {
        string message = "";
        while (true)
        {
            var name = Views.TextPromptDialog.Ask(title, message, initial);
            if (name == null) return null;
            if (name.Length == 0) message = "A program needs a name.";
            else if (Programs.Any(p => !ReferenceEquals(p, renaming) && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
                message = $"There is already a program named '{name}'.";
            else return name;
            initial = name;
        }
    }

    private void RenameProgram()
    {
        if (SelectedProgram is not { } p) return;
        if (AskProgramName("Rename Program", p.Name, p) is { } name) p.Name = name;
    }

    private void AddNewProgram()
    {
        if (!ConfirmProgramChange()) return;
        if (AskProgramName("New Program", UniqueName(), null) is not { } name) return;
        var program = new LogicProgram { Name = name };
        // A new program runs straight away through one instance; add parameters and more instances to reuse it.
        SelectedProgram = AddProgram(program, [new LogicInstance { Name = program.Name, ProgramId = program.Id }]);
    }

    /// <summary>Asks for a name and adds an empty program with no instances (the Equipment page attaches one to a node).</summary>
    public ProgramViewModel? NewProgram()
    {
        if (AskProgramName("New Program", UniqueName(), null) is not { } name) return null;
        return AddProgram(new LogicProgram { Name = name }, []);
    }

    public InstanceViewModel? FindInstance(string id) =>
        Programs.SelectMany(p => p.Instances).FirstOrDefault(i => i.Id == id);

    private void DuplicateProgram()
    {
        if (SelectedProgram == null || !ConfirmProgramChange() || SelectedProgram is not { } source) return;
        var copy = source.ToModel().Clone();
        copy.Id = LogicBlock.NewId();
        copy.Name = UniqueName(source.Name);
        SelectedProgram = AddProgram(copy, []);
    }

    public ProgramViewModel AddProgram(LogicProgram model, IEnumerable<LogicInstance> instances)
    {
        var p = new ProgramViewModel(model, instances, this);
        p.Changed += OnProgramChanged;
        Programs.Add(p);
        SelectedProgram ??= p;
        OnProgramChanged();
        return p;
    }

    private void OnProgramChanged()
    {
        OnPropertyChanged(nameof(InstanceCount));
        if (!IsRunning) return;
        _reload.Stop();
        _reload.Start();
    }

    private void RemoveProgram()
    {
        if (SelectedProgram is not { } p) return;
        if ((p.Blocks.Count > 0 || p.Instances.Count > 1) &&
            !Views.MessageDialog.Confirm($"Delete program '{p.Name}', its {p.Blocks.Count} blocks and its {p.Instances.Count} instance(s)?")) return;
        p.Changed -= OnProgramChanged;
        Programs.Remove(p);
        SelectedProgram = Programs.FirstOrDefault();
        OnProgramChanged();
    }

    private void ReloadEngine()
    {
        _reload.Stop();
        if (RemoteSession.Current != null) return; // the server reloads its own engine when the project is sent
        _engine.Load(ToModels(), InstanceModels());
    }

    public void Run()
    {
        if (IsRunning) return;
        if (RemoteSession.Current is { } remote)
        {
            remote.Fire(c => c.RunLogicAsync());
            return;
        }
        ReloadEngine();
        _engine.Start();
        OnPropertyChanged(nameof(IsRunning));
        CommandManager.InvalidateRequerySuggested();
    }

    public async Task StopAsync()
    {
        if (!IsRunning) return;
        if (RemoteSession.Current is { } remote)
        {
            try { await remote.Client.StopLogicAsync(); }
            catch (Exception ex) { Status = RemoteSession.Describe(ex); }
            return;
        }
        await _engine.StopAsync();
        OnPropertyChanged(nameof(IsRunning));
        foreach (var p in Programs) p.ApplyLive(null);
        Status = "Stopped";
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Called by the UI timer.</summary>
    public void Refresh(IEnumerable<DeviceViewModel> devices, bool isSelected, IEnumerable<ClientSession>? clients = null)
    {
        _directory.Refresh(devices, clients);
        if (_tagRevision != _directory.Revision)
        {
            _tagRevision = _directory.Revision;
            OnPropertyChanged(nameof(TagReferences));
            RebuildTagItems();
            foreach (var p in Programs) p.OnTagReferencesChanged();
        }
        if (!IsRunning) return;

        var running = Programs.Where(p => p.Enabled).SelectMany(p => p.Instances).Where(i => i.Enabled).ToList();
        var snaps = running.Select(i => Snapshot(i.Id)).OfType<ProgramSnapshot>().ToList();
        int errors = snaps.Sum(s => s.Blocks.Values.Count(b => b.Error != null) + s.Problems.Count);
        long cycles;
        long overruns;
        double cycleMs;
        if (RemoteSession.Current != null)
        {
            cycles = _remoteStats?.Cycles ?? snaps.Select(s => s.Scans).DefaultIfEmpty().Max();
            overruns = _remoteStats?.Overruns ?? 0;
            cycleMs = _remoteStats?.LastCycleMs ?? snaps.Sum(s => s.LastScanMs);
        }
        else
        {
            var stats = _engine.Statistics;
            (cycles, overruns, cycleMs) = (stats.Cycles, stats.Overruns, stats.LastCycleMs);
        }
        Status = $"Running · {running.Count} instance{(running.Count == 1 ? "" : "s")} every {ScanMs} ms · {cycles:N0} scans · {cycleMs:0.00} ms/scan" +
                 (overruns > 0 ? $" · {overruns:N0} overrun{(overruns == 1 ? "" : "s")}" : "") +
                 (errors > 0 ? $" · {errors} problem{(errors == 1 ? "" : "s")}" : "");
        if (isSelected && SelectedProgram is { } sel) sel.ApplyLive(sel.LiveInstance is { } li ? Snapshot(li.Id) : null);
    }

    // ---- Import and export ----

    private const string LogicFilter = "Logic files (*.json, *.csv)|*.json;*.csv|JSON (*.json)|*.json|CSV (*.csv)|*.csv|All files (*.*)|*.*";

    private static string FileSafe(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    /// <summary>Imports programs (JSON or program CSV) and/or instances (JSON or instance CSV).</summary>
    private void Import()
    {
        var dlg = new OpenFileDialog { Title = "Import Logic Programs or Instances", Filter = LogicFilter };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var package = LogicExchange.Read(dlg.FileName);
            if (package.Programs.Count == 0 && package.Instances.Count == 0)
            {
                Views.MessageDialog.Show("The file contains no programs or instances.", "Import Logic", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!ConfirmProgramChange()) return;
            var programs = ToModels();
            var instances = InstanceModels();
            var result = LogicExchange.Merge(programs, instances, package);
            var selected = SelectedProgram?.Id;
            Rebuild(programs, instances);
            SelectedProgram = Programs.FirstOrDefault(p => p.Id == selected) ?? Programs.FirstOrDefault();
            var firstImported = package.Programs.FirstOrDefault()?.Name;
            if (firstImported != null) SelectedProgram = Programs.FirstOrDefault(p => string.Equals(p.Name, firstImported, StringComparison.OrdinalIgnoreCase)) ?? SelectedProgram;
            Views.MessageDialog.Show(result.Summary(), "Import Logic", MessageBoxButton.OK,
                result.Warnings.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            Views.MessageDialog.Show(ex.Message, "Import Logic", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Exports the selected program as JSON (including its instances) or program CSV.</summary>
    private void ExportProgram(string? format)
    {
        if (SelectedProgram is not { } p) return;
        bool csv = format == "csv";
        var dlg = csv
            ? new SaveFileDialog { Title = "Export Program as CSV", Filter = "CSV (*.csv)|*.csv", FileName = $"{FileSafe(p.Name)}.csv" }
            : new SaveFileDialog { Title = "Export Program as JSON", Filter = "JSON (*.json)|*.json", FileName = $"{FileSafe(p.Name)}.json" };
        if (dlg.ShowDialog() != true) return;
        var model = p.ToModel().Clone();
        Write(dlg.FileName, csv ? LogicExchange.ToProgramCsv([model]) : LogicExchange.ToJson(LogicExchange.Package([model], p.ToInstanceModels())), "Export program");
    }

    private void ExportAll()
    {
        var dlg = new SaveFileDialog { Title = "Export All Programs as CSV", Filter = "CSV (*.csv)|*.csv", FileName = "logic-programs.csv" };
        if (dlg.ShowDialog() != true) return;
        Write(dlg.FileName, LogicExchange.ToProgramCsv(ToModels()), "Export programs");
    }

    /// <summary>Exports instances in CSV or as a JSON package, for the selected program or all programs.</summary>
    private void ExportInstances(string format)
    {
        bool all = format.StartsWith("all", StringComparison.Ordinal);
        bool json = format.EndsWith("json", StringComparison.Ordinal);
        if (!all && SelectedProgram == null) return;
        var programs = all ? ToModels() : [SelectedProgram!.ToModel().Clone()];
        var instances = all ? InstanceModels() : SelectedProgram!.ToInstanceModels();
        string name = all ? "logic-instances" : $"{FileSafe(SelectedProgram!.Name)}-instances";
        var dlg = json
            ? new SaveFileDialog { Title = "Export Instances and Programs as JSON", Filter = "JSON (*.json)|*.json", FileName = name + ".json" }
            : new SaveFileDialog { Title = "Export Instances as CSV", Filter = "CSV (*.csv)|*.csv", FileName = name + ".csv" };
        if (dlg.ShowDialog() != true) return;
        var text = json
            ? LogicExchange.ToJson(LogicExchange.Package(programs, instances))
            : LogicExchange.ToInstanceCsv(programs, instances);
        Write(dlg.FileName, text, "Export instances");
    }

    private static void Write(string path, string text, string title)
    {
        try { File.WriteAllText(path, text, new System.Text.UTF8Encoding(false)); }
        catch (Exception ex) { Views.MessageDialog.Show(ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    // ---- Project persistence ----

    public List<LogicProgram> ToModels() => Programs.Select(p => p.ToModel().Clone()).ToList();

    public List<LogicInstance> InstanceModels() => Programs.SelectMany(p => p.ToInstanceModels()).ToList();

    public void Load(IEnumerable<LogicProgram> programs, IEnumerable<LogicInstance> instances, int scanMs, bool autoRun)
    {
        Rebuild(programs, instances);
        SelectedProgram = Programs.FirstOrDefault();
        ScanMs = scanMs;
        AutoRun = autoRun;
        MarkProgramsSaved();
    }

    private void Rebuild(IEnumerable<LogicProgram> programs, IEnumerable<LogicInstance> instances)
    {
        foreach (var p in Programs) p.Changed -= OnProgramChanged;
        Programs.Clear();
        SelectedProgram = null;
        var byProgram = instances.ToLookup(i => i.ProgramId, StringComparer.Ordinal);
        foreach (var p in programs) AddProgram(p, byProgram[p.Id].Select(i => i.Clone()));
        OnPropertyChanged(nameof(InstanceCount));
        if (IsRunning) ReloadEngine();
    }

    public void Clear()
    {
        foreach (var p in Programs) p.Changed -= OnProgramChanged;
        Programs.Clear();
        SelectedProgram = null;
        _savedPrograms.Clear();
        AutoRun = false;
        ScanMs = LogicSetup.DefaultScanMs;
        OnPropertyChanged(nameof(InstanceCount));
    }

    public async Task ShutdownAsync()
    {
        await StopAsync();
        _engine.Dispose();
    }
}

/// <summary>One program on the canvas, with its parameters and instances.</summary>
public sealed class ProgramViewModel : ObservableObject
{
    private readonly LogicProgram _model;
    private object? _selected;
    private InstanceViewModel? _liveInstance;

    public ProgramViewModel(LogicProgram model, IEnumerable<LogicInstance> instances, LogicViewModel owner)
    {
        _model = model;
        Owner = owner;
        foreach (var b in model.Blocks)
        {
            var def = BlockLibrary.Find(b.Type);
            if (def != null) Blocks.Add(new BlockViewModel(b, def, this));
        }
        foreach (var w in model.Wires)
        {
            var from = FindPort(w.FromBlock, w.FromPort, input: false);
            var to = FindPort(w.ToBlock, w.ToPort, input: true);
            if (from != null && to != null) Wires.Add(new WireViewModel(from, to, this));
        }
        foreach (var p in model.Parameters) Parameters.Add(new ParameterViewModel(p, this));
        foreach (var i in instances) Instances.Add(new InstanceViewModel(i, this));
        _liveInstance = Instances.FirstOrDefault();
    }

    public LogicViewModel Owner { get; }
    public string Id => _model.Id;
    public ObservableCollection<BlockViewModel> Blocks { get; } = [];
    public ObservableCollection<WireViewModel> Wires { get; } = [];
    public ObservableCollection<ParameterViewModel> Parameters { get; } = [];
    public ObservableCollection<InstanceViewModel> Instances { get; } = [];

    /// <summary>Raised when anything the engine cares about changes.</summary>
    public event Action? Changed;

    internal void OnChanged()
    {
        foreach (var i in Instances) i.Recheck();
        Changed?.Invoke();
    }

    public string Name
    {
        get => _model.Name;
        set
        {
            var name = string.IsNullOrWhiteSpace(value) ? "Program" : value.Trim();
            if (_model.Name == name) return;
            _model.Name = name;
            OnPropertyChanged();
            OnChanged();
        }
    }

    public bool Enabled
    {
        get => _model.Enabled;
        set { if (_model.Enabled != value) { _model.Enabled = value; OnPropertyChanged(); OnChanged(); } }
    }

    public string Description
    {
        get => _model.Description;
        set { if (_model.Description != value) { _model.Description = value ?? string.Empty; OnPropertyChanged(); } }
    }

    /// <summary>The instance whose live values the canvas shows while running.</summary>
    public InstanceViewModel? LiveInstance
    {
        get => _liveInstance;
        set
        {
            if (!SetProperty(ref _liveInstance, value)) return;
            foreach (var block in Blocks) block.OnLiveInstanceChanged();
        }
    }

    public bool HasNoInstances => Instances.Count == 0;
    public bool HasParameters => Parameters.Count > 0;

    /// <summary>What a Tag setting can be: the program's Tag parameters, then every project tag.</summary>
    public IReadOnlyList<string> TagChoices =>
        [.. Parameters.Where(p => p.Kind == LogicParameterKind.Tag).Select(p => LogicBinding.Placeholder(p.Name)), .. Owner.TagReferences];

    internal void OnTagReferencesChanged()
    {
        OnPropertyChanged(nameof(TagChoices));
        foreach (var parameter in Parameters) parameter.RefreshTagName();
        foreach (var block in Blocks) block.OnParamsReplaced();
        foreach (var i in Instances) i.Recheck();
    }

    /// <summary>The selected block or wire.</summary>
    public object? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value)) return;
            if (_selected is BlockViewModel ob) ob.IsSelected = false;
            if (_selected is WireViewModel ow) ow.IsSelected = false;
            _selected = value;
            if (value is BlockViewModel nb) nb.IsSelected = true;
            if (value is WireViewModel nw) nw.IsSelected = true;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedBlock));
            OnPropertyChanged(nameof(SelectedWire));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public BlockViewModel? SelectedBlock => _selected as BlockViewModel;
    public WireViewModel? SelectedWire => _selected as WireViewModel;

    public LogicProgram ToModel()
    {
        _model.Parameters = Parameters.Select(p => p.Model).ToList();
        _model.Blocks = Blocks.Select(b => b.Model).ToList();
        _model.Wires = Wires.Select(w => new LogicWire { FromBlock = w.From.Block.Model.Id, FromPort = w.From.Name, ToBlock = w.To.Block.Model.Id, ToPort = w.To.Name }).ToList();
        return _model;
    }

    public List<LogicInstance> ToInstanceModels() => Instances.Select(i => i.ToModel(_model.Id)).ToList();

    // ---- Parameters ----

    public void AddParameter()
    {
        var used = Parameters.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int n = 1;
        while (used.Contains($"Tag{n}")) n++;
        var p = new ParameterViewModel(new LogicParameter { Name = $"Tag{n}" }, this);
        Parameters.Add(p);
        OnParametersChanged();
    }

    public void RemoveParameter(ParameterViewModel? p)
    {
        if (p == null) return;
        int uses = Blocks.Count(b => !b.IsComment && b.Model.Params.Values.Any(v => LogicBinding.References(v).Any(r => string.Equals(r, p.Name, StringComparison.OrdinalIgnoreCase))));
        if (uses > 0 && !Views.MessageDialog.Confirm($"{uses} block(s) use {{{p.Name}}}. Delete the parameter anyway?")) return;
        Parameters.Remove(p);
        OnParametersChanged();
    }

    /// <summary>Renames a parameter in block settings and instance values too. Returns false when the name is taken.</summary>
    internal bool RenameParameter(ParameterViewModel p, string newName)
    {
        if (newName.Length == 0 || Parameters.Any(o => !ReferenceEquals(o, p) && string.Equals(o.Name, newName, StringComparison.OrdinalIgnoreCase))) return false;
        var oldName = p.Name;
        var model = ToModel();
        LogicBinding.RenameReferences(model, oldName, newName);
        foreach (var b in Blocks) b.OnParamsReplaced();
        foreach (var i in Instances) i.RenameArgument(oldName, newName);
        p.Model.Name = newName;
        OnParametersChanged();
        return true;
    }

    internal void OnParametersChanged()
    {
        foreach (var i in Instances) i.SyncArguments();
        OnPropertyChanged(nameof(HasParameters));
        OnPropertyChanged(nameof(TagChoices));
        OnChanged();
    }

    // ---- Instances ----

    public void AddInstance()
    {
        var used = Instances.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int n = Instances.Count + 1;
        while (used.Contains($"{Name} {n}")) n++;
        var vm = new InstanceViewModel(new LogicInstance { Name = $"{Name} {n}", ProgramId = Id }, this);
        Instances.Add(vm);
        LiveInstance ??= vm;
        OnPropertyChanged(nameof(HasNoInstances));
        OnChanged();
    }

    /// <summary>Adds an instance named <paramref name="name"/> (numbered when the name is taken) and returns it.</summary>
    public InstanceViewModel AddInstance(string name)
    {
        var used = Instances.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unique = name;
        for (int n = 2; used.Contains(unique); n++) unique = $"{name} {n}";
        var vm = new InstanceViewModel(new LogicInstance { Name = unique, ProgramId = Id }, this);
        Instances.Add(vm);
        LiveInstance ??= vm;
        OnPropertyChanged(nameof(HasNoInstances));
        OnChanged();
        return vm;
    }

    public void RemoveInstance(InstanceViewModel? i)
    {
        if (i == null) return;
        Instances.Remove(i);
        if (ReferenceEquals(LiveInstance, i)) LiveInstance = Instances.FirstOrDefault();
        OnPropertyChanged(nameof(HasNoInstances));
        OnChanged();
    }

    // ---- Canvas ----

    private PortViewModel? FindPort(string blockId, string port, bool input) =>
        Blocks.FirstOrDefault(b => b.Model.Id == blockId) is { } b
            ? (input ? b.Inputs : b.Outputs).FirstOrDefault(p => string.Equals(p.Name, port, StringComparison.OrdinalIgnoreCase))
            : null;

    public BlockViewModel AddBlock(BlockDef def, Point at, string? tagReference = null)
    {
        var model = new LogicBlock { Type = def.Type, X = Snap(at.X), Y = Snap(at.Y) };
        foreach (var p in def.Parameters) model.Params[p.Name] = p.Default;
        if (tagReference != null && model.Params.ContainsKey("Tag")) model.Params["Tag"] = tagReference;
        var vm = new BlockViewModel(model, def, this);
        Blocks.Add(vm);
        Selected = vm;
        OnChanged();
        return vm;
    }

    public static double Snap(double v) => Math.Max(0, Math.Round(v / 10) * 10);

    /// <summary>Connects two ports (in either order). An input takes one wire; an existing one is replaced.</summary>
    public WireViewModel? Connect(PortViewModel a, PortViewModel b)
    {
        if (a.IsInput == b.IsInput || ReferenceEquals(a.Block, b.Block)) return null;
        var from = a.IsInput ? b : a;
        var to = a.IsInput ? a : b;
        foreach (var old in Wires.Where(w => ReferenceEquals(w.To, to)).ToList()) RemoveWire(old);
        var wire = new WireViewModel(from, to, this);
        Wires.Add(wire);
        Selected = null;
        OnChanged();
        return wire;
    }

    private void RemoveWire(WireViewModel w)
    {
        w.Detach();
        Wires.Remove(w);
    }

    public void DeleteSelection()
    {
        switch (_selected)
        {
            case WireViewModel w:
                RemoveWire(w);
                break;
            case BlockViewModel b:
                foreach (var w in Wires.Where(w => ReferenceEquals(w.From.Block, b) || ReferenceEquals(w.To.Block, b)).ToList()) RemoveWire(w);
                Blocks.Remove(b);
                break;
            default:
                return;
        }
        Selected = null;
        OnChanged();
    }

    public void ApplyLive(ProgramSnapshot? snapshot)
    {
        foreach (var b in Blocks) b.ApplyLive(snapshot?.Blocks.GetValueOrDefault(b.Model.Id));
        foreach (var w in Wires) w.Refresh();
        Problems = snapshot?.Problems.Count > 0 ? string.Join("; ", snapshot.Problems.Distinct()) : null;
    }

    private string? _problems;
    public string? Problems { get => _problems; private set => SetProperty(ref _problems, value); }
}

/// <summary>A parameter of a program: a row in the Parameters table.</summary>
public sealed class ParameterViewModel : ObservableObject
{
    private readonly ProgramViewModel _program;
    private string? _error;

    public ParameterViewModel(LogicParameter model, ProgramViewModel program)
    {
        Model = model;
        _program = program;
    }

    public LogicParameter Model { get; }

    internal void RefreshTagName() => OnPropertyChanged(nameof(Default));

    public string Name
    {
        get => Model.Name;
        set
        {
            var name = LogicBinding.CleanName(value ?? string.Empty);
            if (name == Model.Name) { Error = null; return; }
            if (!_program.RenameParameter(this, name))
            {
                Error = name.Length == 0 ? "A parameter needs a name" : $"'{name}' is already a parameter";
                OnPropertyChanged();
                return;
            }
            Error = null;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Placeholder));
        }
    }

    /// <summary>How block settings refer to the parameter.</summary>
    public string Placeholder => LogicBinding.Placeholder(Model.Name);

    public LogicParameterKind Kind
    {
        get => Model.Kind;
        set
        {
            if (Model.Kind == value) return;
            Model.Kind = value;
            OnPropertyChanged();
            _program.OnParametersChanged();
        }
    }

    public string Default
    {
        get => Kind == LogicParameterKind.Tag ? _program.Owner.ProjectTags.DisplayReference(Model.Default) : Model.Default;
        set
        {
            value = (value ?? string.Empty).Trim();
            if (Kind == LogicParameterKind.Tag) value = _program.Owner.ProjectTags.StoredReference(value);
            if (Model.Default == value) return;
            Model.Default = value;
            OnPropertyChanged();
            _program.OnParametersChanged();
        }
    }

    public string Description
    {
        get => Model.Description;
        set { if (Model.Description != value) { Model.Description = value ?? string.Empty; OnPropertyChanged(); } }
    }

    public string? Error { get => _error; private set => SetProperty(ref _error, value); }
}

/// <summary>One instance of a program: a row in the Instances table. Its values are edited in a popup table.</summary>
public sealed class InstanceViewModel : ObservableObject
{
    private readonly LogicInstance _model;
    private InstanceCheck? _check;

    public InstanceViewModel(LogicInstance model, ProgramViewModel program)
    {
        _model = model;
        Program = program;
        SyncArguments();
    }

    public ProgramViewModel Program { get; }
    public string Id => _model.Id;

    /// <summary>One row per program parameter, in parameter order.</summary>
    public ObservableCollection<ArgumentViewModel> Arguments { get; } = [];

    public string Name
    {
        get => _model.Name;
        set
        {
            var name = string.IsNullOrWhiteSpace(value) ? "Instance" : value.Trim();
            if (_model.Name == name) return;
            _model.Name = name;
            OnPropertyChanged();
            Program.OnChanged();
        }
    }

    public bool Enabled
    {
        get => _model.Enabled;
        set { if (_model.Enabled != value) { _model.Enabled = value; OnPropertyChanged(); Program.OnChanged(); } }
    }

    /// <summary>True when every value is valid and every tag it uses exists.</summary>
    public bool IsOk => _check?.IsOk ?? true;
    public bool HasProblems => !IsOk;

    /// <summary>The problems, one per line, for the status tooltip.</summary>
    public string StatusText => _check is { IsOk: false } c ? c.Describe() : "All values are valid and every tag is found";

    /// <summary>A short summary of the values the instance sets itself.</summary>
    public string Summary
    {
        get
        {
            int total = Arguments.Count;
            if (total == 0) return "No parameters";
            var set = Arguments.Where(a => a.Value.Length > 0).ToList();
            var shown = string.Join(" · ", set.Take(3).Select(a => $"{a.Name} = {a.Value}"));
            int problems = Arguments.Count(a => a.HasProblem);
            var text = set.Count == 0 ? "All defaults" : shown + (set.Count > 3 ? $" · +{set.Count - 3} more" : "");
            return $"{text}   ({set.Count} of {total} set{(problems > 0 ? $", {problems} problem{(problems == 1 ? "" : "s")}" : "")})";
        }
    }

    internal string Argument(string name) => _model.Argument(name);

    internal void SetArgument(string name, string value)
    {
        if (value.Length == 0) _model.Arguments.Remove(name);
        else _model.Arguments[name] = value;
        Program.OnChanged(); // rechecks every instance, this one included
    }

    internal void RenameArgument(string oldName, string newName)
    {
        if (_model.Arguments.Remove(oldName, out var v)) _model.Arguments[newName] = v;
    }

    /// <summary>Matches the rows to the program's parameters after they were added, removed, renamed or changed.</summary>
    internal void SyncArguments()
    {
        Arguments.Clear();
        foreach (var p in Program.Parameters) Arguments.Add(new ArgumentViewModel(this, p.Model));
        Recheck();
    }

    /// <summary>Resolves every value and tag again (values, parameters, blocks or project tags changed).</summary>
    internal void Recheck()
    {
        _check = LogicBinding.Check(Program.ToModel(), _model, Program.Owner.Directory);
        var byName = _check.Parameters.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var a in Arguments) a.Apply(byName.GetValueOrDefault(a.Name));
        OnPropertyChanged(nameof(IsOk));
        OnPropertyChanged(nameof(HasProblems));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(BlockProblems));
    }

    /// <summary>Block tag settings that don't resolve, e.g. TANK{Tank Number}.LEVEL when there is no TANK14.LEVEL.</summary>
    public string BlockProblems => _check is { Problems.Count: > 0 } c ? string.Join("\n", c.Problems) : string.Empty;

    /// <summary>Opens the values table for this instance.</summary>
    public void EditValues() => Views.InstanceValuesWindow.Show(this);

    public LogicInstance ToModel(string programId)
    {
        var copy = _model.Clone();
        copy.ProgramId = programId;
        // Values of parameters that no longer exist aren't kept.
        foreach (var key in copy.Arguments.Keys.Where(k => Program.Parameters.All(p => !string.Equals(p.Name, k, StringComparison.OrdinalIgnoreCase))).ToList())
            copy.Arguments.Remove(key);
        return copy;
    }
}

/// <summary>An instance's value for one parameter: a row in the values table.</summary>
public sealed class ArgumentViewModel : ObservableObject
{
    private readonly InstanceViewModel _instance;
    private string? _error;
    private ParameterCheck? _check;

    public ArgumentViewModel(InstanceViewModel instance, LogicParameter parameter)
    {
        _instance = instance;
        Parameter = parameter;
    }

    public InstanceViewModel Instance => _instance;
    public LogicParameter Parameter { get; }
    public string Name => Parameter.Name;
    public string KindText => Parameter.Kind.ToString();
    public string Description => Parameter.Description;
    public bool IsTag => Parameter.Kind == LogicParameterKind.Tag;
    public string Placeholder => Parameter.Default.Length > 0
        ? (IsTag ? _instance.Program.Owner.ProjectTags.DisplayReference(Parameter.Default) : Parameter.Default) : "(no default)";

    public string Value
    {
        get => IsTag ? _instance.Program.Owner.ProjectTags.DisplayReference(_instance.Argument(Parameter.Name)) : _instance.Argument(Parameter.Name);
        set
        {
            value = (value ?? string.Empty).Trim();
            if (IsTag) value = _instance.Program.Owner.ProjectTags.StoredReference(value);
            if (_instance.Argument(Parameter.Name) == value) return;
            _instance.SetArgument(Parameter.Name, value);
            OnPropertyChanged();
        }
    }

    /// <summary>What the value resolves to with other parameters filled in, e.g. TANK14.LEVEL.</summary>
    public string Resolved => IsTag ? _instance.Program.Owner.ProjectTags.DisplayReference(_check?.Value ?? string.Empty) : _check?.Value ?? string.Empty;

    /// <summary>True when the resolved value differs from what was typed, so it's worth showing.</summary>
    public bool ShowsResolved => _check is { } c && c.Value.Length > 0 && c.Value != c.Text;

    public string? Problem => _check?.Problem;
    public bool HasProblem => Problem != null;
    public bool IsOk => _check != null && Problem == null && Resolved.Length > 0;

    public string StatusToolTip => Problem ?? (IsTag && IsOk ? $"Bound to {Resolved}" : IsOk ? "OK" : "Not used");

    internal void Apply(ParameterCheck? check)
    {
        _check = check;
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(Resolved));
        OnPropertyChanged(nameof(ShowsResolved));
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(IsOk));
        OnPropertyChanged(nameof(StatusToolTip));
    }

    /// <summary>Opens the tag list and puts the chosen tag in <see cref="Value"/>.</summary>
    public void PickTag()
    {
        if (Views.TagPickerWindow.Pick($"Tag for {Name}", _instance.Program.Owner.TagReferences, Resolved.Length > 0 ? Resolved : Value) is { } tag)
            Value = tag;
    }
}

/// <summary>A block on the canvas. Layout constants are shared with the XAML template.</summary>
public sealed class BlockViewModel : ObservableObject
{
    public const double Width = 176;
    public const double HeaderHeight = 44;
    public const double RowHeight = 22;

    // A comment starts as a 220 × 90 note and can be made as small as 120 × 40 (logic.js uses the same sizes).
    public const double CommentWidth = 220;
    public const double CommentHeight = 90;
    public const double CommentMinWidth = 120;
    public const double CommentMinHeight = 40;

    private bool _isSelected;
    private string? _error;

    public BlockViewModel(LogicBlock model, BlockDef def, ProgramViewModel program)
    {
        Model = model;
        Def = def;
        Program = program;
        Inputs = def.Inputs.Select((p, i) => new PortViewModel(this, p, i, true)).ToList();
        Outputs = def.Outputs.Select((p, i) => new PortViewModel(this, p, i, false)).ToList();
        Params = def.Parameters.Select(p => new ParamViewModel(this, p)).ToList();
    }

    public LogicBlock Model { get; }
    public BlockDef Def { get; }
    public ProgramViewModel Program { get; }
    public IReadOnlyList<PortViewModel> Inputs { get; }
    public IReadOnlyList<PortViewModel> Outputs { get; }
    public IReadOnlyList<ParamViewModel> Params { get; }
    public double BlockWidth => Model.Width > 0 ? Math.Max(MinimumWidth, Model.Width) : DefaultWidth;
    public double Height => Model.Height > 0 ? Math.Max(MinimumHeight, Model.Height) : DefaultHeight;
    public double MinimumWidth => IsComment ? CommentMinWidth : Width;
    public double MinimumHeight => IsComment ? CommentMinHeight : HeaderHeight + Math.Max(1, Math.Max(Inputs.Count, Outputs.Count)) * RowHeight + 8;
    private double DefaultWidth => IsComment ? CommentWidth : Width;
    private double DefaultHeight => IsComment ? CommentHeight : MinimumHeight;

    /// <summary>A note on the canvas: drawn as a sticky note with its text, never run.</summary>
    public bool IsComment => Def.IsComment;
    public bool IsNotComment => !IsComment;

    /// <summary>The comment's text, or a hint while it is empty.</summary>
    public string CommentText => Model.Param("Text") is { Length: > 0 } text ? text : "Double-click to write a comment";
    public bool IsCommentEmpty => Model.Param("Text").Length == 0;

    public void Resize(double width, double height)
    {
        var newWidth = Math.Clamp(width, MinimumWidth, 800);
        var newHeight = Math.Max(MinimumHeight, height);
        if (Model.Width == newWidth && Model.Height == newHeight) return;
        Model.Width = newWidth;
        Model.Height = newHeight;
        OnPropertyChanged(nameof(BlockWidth));
        OnPropertyChanged(nameof(Height));
        MovePorts();
        Program.OnChanged();
    }

    public double X
    {
        get => Model.X;
        set { if (Model.X != value) { Model.X = value; OnPropertyChanged(); MovePorts(); } }
    }

    public double Y
    {
        get => Model.Y;
        set { if (Model.Y != value) { Model.Y = value; OnPropertyChanged(); MovePorts(); } }
    }

    private void MovePorts()
    {
        foreach (var p in Inputs) p.OnMoved();
        foreach (var p in Outputs) p.OnMoved();
    }

    public string Title => string.IsNullOrWhiteSpace(Model.Label) ? Def.DisplayName : Model.Label;
    public bool HasLabel => !string.IsNullOrWhiteSpace(Model.Label);

    public string ResolvedTagReference
    {
        get
        {
            if (Def.Type is not ("TAG_IN" or "TAG_OUT")) return string.Empty;
            var values = LogicBinding.Values(Program.ToModel(), Program.LiveInstance?.ToModel(Program.Id));
            return LogicBinding.Substitute(Model.Param("Tag", ""), values);
        }
    }

    public string EditableTagValue() => Program.Owner.ProjectTags.EditableValue(ResolvedTagReference);
    public Task WriteTagValueAsync(string value) => Program.Owner.ProjectTags.WriteValueAsync(ResolvedTagReference, value);

    public string Label
    {
        get => Model.Label;
        set { Model.Label = value?.Trim() ?? string.Empty; OnPropertyChanged(); OnPropertyChanged(nameof(Title)); OnPropertyChanged(nameof(HasLabel)); }
    }

    /// <summary>A one-line summary of the parameters, shown under the title.</summary>
    public string Subtitle
    {
        get
        {
            var values = LogicBinding.Values(Program.ToModel(), Program.LiveInstance?.ToModel(Program.Id));
            string Display(string value) => Program.Owner.IsRunning ? LogicBinding.Substitute(value, values) : value;
            if (Model.Params.TryGetValue("Tag", out var tag)) return string.IsNullOrWhiteSpace(tag) ? "(choose a tag)" : Program.Owner.ProjectTags.DisplayReference(Display(tag));
            var shown = Def.Parameters.Where(p => p.Kind is ParamKind.Number or ParamKind.Choice)
                .Select(p => $"{p.Name} {Display(Model.Param(p.Name, p.Default))}").Take(3);
            return string.Join(" · ", shown);
        }
    }

    public string HoverToolTip
    {
        get
        {
            if (IsComment) return "Double-click to edit the comment";
            if (!Model.Params.TryGetValue("Tag", out var tag) || string.IsNullOrWhiteSpace(tag)) return Error ?? Def.Description;
            var values = LogicBinding.Values(Program.ToModel(), Program.LiveInstance?.ToModel(Program.Id));
            var resolved = Program.Owner.ProjectTags.DisplayReference(LogicBinding.Substitute(tag, values));
            return Error is { Length: > 0 } error ? $"{resolved}\n{error}" : resolved;
        }
    }

    public string Category => Def.Category;
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
    public string? Error
    {
        get => _error;
        private set
        {
            if (!SetProperty(ref _error, value)) return;
            OnPropertyChanged(nameof(HasError));
            OnPropertyChanged(nameof(HoverToolTip));
        }
    }
    public bool HasError => _error != null;

    /// <summary>Settings were changed from outside (a parameter was renamed).</summary>
    internal void OnParamsReplaced()
    {
        foreach (var p in Params) p.OnReplaced();
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(HoverToolTip));
        OnCommentChanged();
    }

    internal void OnParamChanged()
    {
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(HoverToolTip));
        OnCommentChanged();
        Program.OnChanged();
    }

    private void OnCommentChanged()
    {
        if (!IsComment) return;
        OnPropertyChanged(nameof(CommentText));
        OnPropertyChanged(nameof(IsCommentEmpty));
    }

    internal void OnLiveInstanceChanged()
    {
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(HoverToolTip));
    }

    public void ApplyLive(BlockSnapshot? s)
    {
        Error = s?.Error;
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(HoverToolTip));
        for (int i = 0; i < Inputs.Count; i++) Inputs[i].SetLive(s == null ? null : s.Inputs[i]);
        for (int i = 0; i < Outputs.Count; i++) Outputs[i].SetLive(s == null ? null : s.Outputs[i]);
    }
}

public sealed class PortViewModel : ObservableObject
{
    private string _valueText = string.Empty;
    private bool _isOn;
    private bool _hasLive;

    public PortViewModel(BlockViewModel block, PortDef def, int index, bool isInput)
    {
        Block = block;
        Def = def;
        Index = index;
        IsInput = isInput;
    }

    public BlockViewModel Block { get; }
    public PortDef Def { get; }
    public int Index { get; }
    public bool IsInput { get; }
    public string Name => Def.Name;
    public bool IsBool => Def.Kind == PortKind.Bool;
    public string ToolTip => $"{Def.Name} ({(IsBool ? "Bool" : "Number")}){(Def.FallbackParam != null ? $" · uses the {Def.FallbackParam} parameter when not wired" : "")}";

    /// <summary>Where wires attach, in canvas coordinates.</summary>
    public Point Anchor => new(
        Block.X + (IsInput ? 0 : Block.BlockWidth),
        Block.Y + BlockViewModel.HeaderHeight + Index * BlockViewModel.RowHeight + BlockViewModel.RowHeight / 2);

    internal void OnMoved() => OnPropertyChanged(nameof(Anchor));

    public string ValueText { get => _valueText; private set => SetProperty(ref _valueText, value); }
    public bool IsOn { get => _isOn; private set => SetProperty(ref _isOn, value); }
    public bool HasLive { get => _hasLive; private set => SetProperty(ref _hasLive, value); }
    public double LiveValue { get; private set; }

    internal void SetLive(double? v)
    {
        HasLive = v.HasValue;
        LiveValue = v ?? 0;
        IsOn = v is { } x && IsBool && x != 0;
        ValueText = v is { } y ? Format(y, Def.Kind) : string.Empty;
    }

    public static string Format(double v, PortKind kind) =>
        kind == PortKind.Bool ? (v != 0 ? "1" : "0")
        : Math.Abs(v) >= 1e6 || (v != 0 && Math.Abs(v) < 1e-3) ? v.ToString("0.###E0", CultureInfo.InvariantCulture)
        : v.ToString("0.###", CultureInfo.InvariantCulture);
}

public sealed class WireViewModel : ObservableObject
{
    private bool _isSelected;
    private bool _isActive;

    public WireViewModel(PortViewModel from, PortViewModel to, ProgramViewModel program)
    {
        From = from;
        To = to;
        Program = program;
        From.PropertyChanged += OnPortChanged;
        To.PropertyChanged += OnPortChanged;
    }

    public PortViewModel From { get; }
    public PortViewModel To { get; }
    public ProgramViewModel Program { get; }

    public string Description => $"{From.Block.Title}.{From.Name} → {To.Block.Title}.{To.Name}";

    public Geometry Geometry => Curve(From.Anchor, To.Anchor);

    public static Geometry Curve(Point a, Point b)
    {
        double dx = Math.Max(40, Math.Abs(b.X - a.X) / 2);
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            c.BeginFigure(a, false);
            c.CubicBezierTo(new Point(a.X + dx, a.Y), new Point(b.X - dx, b.Y), b);
            c.EndFigure(false);
        }
        return g;
    }

    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }

    /// <summary>A Bool signal that is currently true (drawn highlighted).</summary>
    public bool IsActive { get => _isActive; private set => SetProperty(ref _isActive, value); }

    public string ValueText => From.HasLive ? From.ValueText : string.Empty;

    private void OnPortChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PortViewModel.Anchor)) OnPropertyChanged(nameof(Geometry));
    }

    internal void Refresh()
    {
        IsActive = From.IsOn;
        OnPropertyChanged(nameof(ValueText));
    }

    internal void Detach()
    {
        From.PropertyChanged -= OnPortChanged;
        To.PropertyChanged -= OnPortChanged;
    }
}

public sealed class ParamViewModel : ObservableObject
{
    private readonly BlockViewModel _block;
    private string? _error;

    public ParamViewModel(BlockViewModel block, ParamDef def)
    {
        _block = block;
        Def = def;
    }

    public ParamDef Def { get; }
    public string Name => Def.Name;
    public string Help => Def.Help;
    public bool IsNumber => Def.Kind == ParamKind.Number;
    public bool IsText => Def.Kind is ParamKind.Number or ParamKind.Text && !IsMultiline;

    /// <summary>A comment's text: edited in a box that takes several lines.</summary>
    public bool IsMultiline => _block.IsComment && Def.Kind == ParamKind.Text;
    public bool IsBool => Def.Kind == ParamKind.Bool;
    public bool IsChoice => Def.Kind == ParamKind.Choice;
    public bool IsTag => Def.Kind == ParamKind.Tag;
    public IReadOnlyList<string> Choices => Def.Choices ?? [];
    public IReadOnlyList<string> TagReferences => _block.Program.TagChoices;

    internal void OnReplaced()
    {
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(TagReferences));
    }

    /// <summary>Opens the tag list (the program's Tag parameters first) and puts the choice in <see cref="Value"/>.</summary>
    public void PickTag()
    {
        if (Views.TagPickerWindow.Pick($"Tag for {_block.Title}", _block.Program.TagChoices, Value) is { } tag) Value = tag;
    }

    public string Value
    {
        get => IsTag ? _block.Program.Owner.ProjectTags.DisplayReference(_block.Model.Param(Def.Name, Def.Default)) : _block.Model.Param(Def.Name, Def.Default);
        set
        {
            value = (value ?? string.Empty).Trim();
            if (IsMultiline) value = value.ReplaceLineEndings("\n");
            if (IsTag) value = _block.Program.Owner.ProjectTags.StoredReference(value);
            // A number setting may also be a program parameter, e.g. {HighLimit}.
            if (IsNumber && !value.Contains('{') && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                Error = $"'{value}' is not a number";
                return;
            }
            Error = null;
            if (_block.Model.Param(Def.Name, Def.Default) == value) return;
            _block.Model.Params[Def.Name] = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(BoolValue));
            _block.OnParamChanged();
        }
    }

    public bool BoolValue
    {
        get => Value.Equals("true", StringComparison.OrdinalIgnoreCase) || Value == "1";
        set => Value = value ? "true" : "false";
    }

    public string? Error { get => _error; private set => SetProperty(ref _error, value); }
}
