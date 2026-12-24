using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using ProtoSim.App.Mvvm;
using ProtoSim.App.Platform;
using ProtoSim.App.Services;
using ProtoSim.Core;
using ProtoSim.Core.Project;
using ProtoSim.Core.Protocols;

namespace ProtoSim.App.ViewModels;

/// <summary>
/// One tab in the strip above the content area: a page the user has visited (an endpoint, a remote endpoint, the logic
/// designer, equipment and dashboards, lookup tables). The web UI's tab strip (Web/tabs.js) works the same way.
/// </summary>
public sealed class PageTabViewModel : ObservableObject
{
    private string _title = string.Empty;
    private bool _isSelected;
    private bool _isUnsaved;

    public PageTabViewModel(object page, Action<PageTabViewModel> show, Action<PageTabViewModel> close)
    {
        Page = page;
        ShowCommand = new RelayCommand(() => show(this));
        CloseCommand = new RelayCommand(() => close(this));
    }

    /// <summary>The page's view model (DeviceViewModel, ClientViewModel, LogicViewModel, EquipmentViewModel, LookupsViewModel or LogViewModel).</summary>
    public object Page { get; }
    public ICommand ShowCommand { get; }
    public ICommand CloseCommand { get; }

    public string Title { get => _title; set { if (SetProperty(ref _title, value)) OnPropertyChanged(nameof(ToolTip)); } }
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }

    /// <summary>The page has changes that aren't saved in the project file yet.</summary>
    public bool IsUnsaved { get => _isUnsaved; set { if (SetProperty(ref _isUnsaved, value)) OnPropertyChanged(nameof(ToolTip)); } }

    public string ToolTip => IsUnsaved ? $"{Title} (unsaved changes)" : Title;
}

public sealed partial class MainViewModel
{
    /// <summary>Pages visited, in the order they were first shown.</summary>
    public ObservableCollection<PageTabViewModel> Tabs { get; } = [];
    public bool HasTabs => Tabs.Count > 0;

    /// <summary>Each page's configuration as last opened or saved, by page key (see <see cref="PageKey"/>).</summary>
    private Dictionary<string, string> _savedPages = PageSignatures(new ProjectDocument());

    /// <summary>The server's copy the saved state was last taken from, so it's only worked out again when it changes.</summary>
    private ProjectDocument? _savedPagesSource;

    private int _tabTicks;

    /// <summary>Each device's name in the saved project, so a renamed device can still be put back as it was saved.</summary>
    private readonly Dictionary<DeviceViewModel, string> _savedDeviceNames = new(ReferenceEqualityComparer.Instance);

    private void RememberSavedDeviceNames()
    {
        _savedDeviceNames.Clear();
        var saved = (_savedPagesSource?.Devices ?? []).Select(d => d.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Devices) if (saved.Contains(d.Name)) _savedDeviceNames[d] = d.Name;
    }

    private void InitTabs()
    {
        Tabs.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasTabs));
        Devices.CollectionChanged += OnPagesRemoved;
        Clients.CollectionChanged += OnPagesRemoved;
    }

    /// <summary>Called whenever <see cref="Selected"/> changes: the page gets a tab (once) and becomes the selected tab.</summary>
    private void OnPageShown(object? page)
    {
        if (page != null && FindTab(page) == null && TabTitle(page) is { } title)
        {
            var tab = new PageTabViewModel(page, ShowTab, CloseTab) { Title = title };
            tab.IsUnsaved = IsPageUnsaved(page);
            Tabs.Add(tab);
        }
        foreach (var t in Tabs) t.IsSelected = ReferenceEquals(t.Page, page);
    }

    private PageTabViewModel? FindTab(object page) => Tabs.FirstOrDefault(t => ReferenceEquals(t.Page, page));

    private string? TabTitle(object page) => page switch
    {
        DeviceViewModel d => d.Name,
        ClientViewModel c => c.Name,
        LogicViewModel => "Logic Designer",
        EquipmentViewModel => "Equipment and Dashboards",
        LookupsViewModel => "Lookup Tables",
        // Desktop only: the web UI has no log viewer page (View > Log viewer isn't offered in a browser).
        LogViewModel => "Log viewer",
        _ => null,
    };

    private void ShowTab(PageTabViewModel tab)
    {
        switch (tab.Page)
        {
            case DeviceViewModel d: SelectedDevice = d; break;
            case ClientViewModel c: SelectedClient = c; break;
            case LogicViewModel: ShowLogic(); break;
            case EquipmentViewModel: ShowEquipment(); break;
            case LookupsViewModel: ShowLookups(); break;
            case LogViewModel: ShowLogViewer(); break;
        }
    }

    private async void CloseTab(PageTabViewModel tab)
    {
        try { await CloseTabAsync(tab); }
        catch (Exception ex) { Views.MessageDialog.Show(RemoteSession.Describe(ex), "Close Tab", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    /// <summary>
    /// Closes a tab. A page with unsaved changes asks first: Save saves the project, Discard puts the page back as it was
    /// saved (an endpoint that was never saved is removed), Cancel keeps the tab open. Without changes the page itself
    /// stays in the project. Closing the shown page shows the tab next to it. The web UI (tabs.js) asks the same way.
    /// </summary>
    private async Task CloseTabAsync(PageTabViewModel tab)
    {
        int index = Tabs.IndexOf(tab);
        if (index < 0) return;
        bool shown = ReferenceEquals(_selected, tab.Page);
        if (IsPageUnsaved(tab.Page))
        {
            // What's saved as the dialog opens: a server saves edits by itself within seconds, and Discard must still undo them.
            var savedDoc = _savedPagesSource ?? new ProjectDocument();
            var savedNames = new Dictionary<DeviceViewModel, string>(_savedDeviceNames, ReferenceEqualityComparer.Instance);
            bool isNew = SavedPage(tab.Page, savedDoc, savedNames) == null && tab.Page is DeviceViewModel or ClientViewModel;
            var message = isNew
                ? $"'{tab.Title}' isn't in the saved project yet. Save the project before closing the tab? Discard removes it from the project."
                : $"'{tab.Title}' has unsaved changes. Save the project before closing the tab? Discard puts it back as it was last saved.";
            var answer = Views.MessageDialog.Show(message, "Unsaved Changes", MessageBoxButton.SaveDiscardCancel, MessageBoxImage.Warning);
            if (answer == MessageBoxResult.Yes) { if (!await SaveAsync(false)) return; }
            else if (answer == MessageBoxResult.No) await RevertPageAsync(tab.Page, savedDoc, savedNames);
            else return;
        }
        Tabs.Remove(tab); // a reverted endpoint's tab has already gone with the endpoint
        if (!shown) return;
        if (Tabs.Count > 0) ShowTab(Tabs[Math.Min(index, Tabs.Count - 1)]);
        else ShowNothing();
    }

    // ---- Discarding a page's changes ----

    /// <summary>The saved copy of a page's part of the project, or null when it isn't in the saved project.</summary>
    private static object? SavedPage(object page, ProjectDocument doc, Dictionary<DeviceViewModel, string> savedNames)
    {
        return page switch
        {
            DeviceViewModel d => doc.Devices.FirstOrDefault(dd => string.Equals(dd.Name, savedNames.TryGetValue(d, out var name) ? name : d.Name, StringComparison.OrdinalIgnoreCase)),
            ClientViewModel c => doc.Clients.FirstOrDefault(cd => cd.Id == c.Session.Id),
            LogicViewModel or EquipmentViewModel or LookupsViewModel => doc,
            _ => null,
        };
    }

    /// <summary>Puts a page back as it was last saved. An endpoint that isn't in the saved project is removed.</summary>
    private async Task RevertPageAsync(object page, ProjectDocument savedDoc, Dictionary<DeviceViewModel, string> savedNames)
    {
        var saved = SavedPage(page, savedDoc, savedNames);
        switch (page)
        {
            case DeviceViewModel d:
            {
                int at = Devices.IndexOf(d);
                bool wasRunning = _remote == null && d.IsRunning;
                await d.StopRecordAndReplayAsync();
                if (_remote == null) await d.StopAsync();
                var replacement = saved is DeviceDocument dd ? CreateDeviceFrom(Clone(dd), d) : null;
                d.RemoveAllTags();
                Devices.Remove(d);
                if (replacement != null)
                {
                    Devices.Move(Devices.IndexOf(replacement), Math.Min(at, Devices.Count - 1));
                    _savedDeviceNames[replacement] = replacement.Name;
                    if (wasRunning) await replacement.StartAsync();
                }
                break;
            }
            case ClientViewModel c:
            {
                int at = Clients.IndexOf(c);
                await c.Session.DisposeAsync();
                Clients.Remove(c);
                if (saved is ClientDocument cd && Catalog.Find(cd.PluginId) is { SupportsClient: true } plugin)
                {
                    cd = Clone(cd);
                    var settings = ProjectSerializer.FromElement(cd.Settings, plugin.ClientSettingsType!) ?? plugin.CreateClientSettings();
                    var session = new ClientSession(plugin, cd.Id, cd.Name, settings) { PollIntervalMs = cd.PollIntervalMs, AutoStart = cd.AutoPoll, Group = cd.Group };
                    foreach (var tag in cd.Tags) session.AddTag(tag);
                    Clients.Insert(Math.Min(at, Clients.Count), new ClientViewModel(session));
                }
                RefreshClientSources();
                break;
            }
            case LogicViewModel when saved is ProjectDocument doc:
                Logic.Load(Clone(doc.Logic), Clone(doc.LogicInstances), doc.LogicScanMs, doc.LogicAutoRun);
                break;
            case EquipmentViewModel when saved is ProjectDocument doc:
                Equipment.Load(Clone(doc.Equipment), Clone(doc.Dashboards));
                break;
            case LookupsViewModel when saved is ProjectDocument doc:
                Lookups.Load(doc.LookupTables);
                break;
        }
        TagDirectory.Refresh(Devices, Clients.Select(c => c.Session));
        UpdateTabs();
    }

    /// <summary>A device made from its saved document; register memory is carried over from <paramref name="old"/>.</summary>
    private DeviceViewModel? CreateDeviceFrom(DeviceDocument dd, DeviceViewModel old)
    {
        var plugin = Catalog.Find(dd.PluginId);
        if (plugin == null) return null;
        var settings = ProjectSerializer.FromElement(dd.Settings, plugin.ServerSettingsType) ?? plugin.CreateServerSettings([]);
        DeviceWordOrder.Migrate(settings, dd.Settings, dd.Tags);
        var device = CreateDevice(plugin, dd.Name, settings, dd.Faults);
        device.AutoStart = dd.AutoStart;
        device.Group = dd.Group ?? string.Empty;
        if (dd.Scenario != null) device.ScenarioText = dd.Scenario;
        foreach (var td in dd.Tags)
        {
            var tvm = device.AddTag(td.ToTag());
            if (_remote == null && td.Value != null) tvm.RestoreValue(td.Value);
        }
        foreach (var area in device.DataModel.Areas)
        {
            var from = old.DataModel.Areas.FirstOrDefault(a => a.ShortName == area.ShortName);
            if (from == null) continue;
            for (int i = 0, n = Math.Min(area.Count, from.Count); i < n; i++) area.Write(i, from.Read(i));
        }
        return device;
    }

    private static T Clone<T>(T value) =>
        JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, ProjectSerializer.Options), ProjectSerializer.Options)!;

    private void ShowNothing()
    {
        _selectedDevice = null;
        _selectedClient = null;
        OnPropertyChanged(nameof(SelectedDevice));
        OnPropertyChanged(nameof(SelectedClient));
        Selected = null;
    }

    /// <summary>A removed endpoint loses its tab.</summary>
    private void OnPagesRemoved(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var tab in Tabs.ToList())
            if (tab.Page is DeviceViewModel d && !Devices.Contains(d) || tab.Page is ClientViewModel c && !Clients.Contains(c))
                Tabs.Remove(tab);
    }

    /// <summary>The logic designer has no tab while it's in a window of its own.</summary>
    private void RemoveLogicTab()
    {
        if (FindTab(Logic) is { } tab) Tabs.Remove(tab);
    }

    /// <summary>The open tabs and the shown one by key, to open them again after the server's project is loaded again.</summary>
    private (List<string> Keys, string? Shown) RememberTabs() =>
        (Tabs.Select(t => PageKey(t.Page)).OfType<string>().ToList(), _selected == null ? null : PageKey(_selected));

    private void RestoreTabs((List<string> Keys, string? Shown) remembered)
    {
        Tabs.Clear();
        object? shown = null;
        foreach (var key in remembered.Keys)
        {
            if (PageFor(key) is not { } page || FindTab(page) != null) continue;
            if (page is LogicViewModel && Logic.IsUndocked) continue;
            Tabs.Add(new PageTabViewModel(page, ShowTab, CloseTab) { Title = TabTitle(page)!, IsUnsaved = IsPageUnsaved(page) });
            if (key == remembered.Shown) shown = page;
        }
        if (shown != null) ShowTab(FindTab(shown)!);
        OnPageShown(_selected); // the page shown after loading gets its tab too

    }

    private object? PageFor(string key) => key switch
    {
        "logic" => Logic,
        "equipment" => Equipment,
        "lookups" => Lookups,
        "log" => GlobalLog,
        _ when key.StartsWith("device:", StringComparison.Ordinal) =>
            Devices.FirstOrDefault(d => string.Equals(d.Name, key[7..], StringComparison.OrdinalIgnoreCase)),
        _ when key.StartsWith("client:", StringComparison.Ordinal) => Clients.FirstOrDefault(c => c.Session.Id == key[7..]),
        _ => null,
    };

    /// <summary>Once a second: tab titles follow renames and unsaved markers follow edits.</summary>
    private void RefreshTabs()
    {
        if (++_tabTicks < 4 || IsLoadingProject) return;
        _tabTicks = 0;
        UpdateTabs();
    }

    private void UpdateTabs()
    {
        foreach (var tab in Tabs)
        {
            tab.Title = TabTitle(tab.Page) ?? tab.Title;
            tab.IsUnsaved = IsPageUnsaved(tab.Page);
        }
    }

    // ---- Unsaved changes, page by page ----

    /// <summary>
    /// Which part of the project a page edits: "device:{name}", "client:{id}", "logic", "equipment" or "lookups" (the same keys as the
    /// web UI). A renamed endpoint has a new key, so it counts as changed until the project is saved.
    /// </summary>
    private static string? PageKey(object page) => page switch
    {
        DeviceViewModel d => "device:" + d.Name.ToLowerInvariant(),
        ClientViewModel c => "client:" + c.Session.Id,
        LogicViewModel => "logic",
        EquipmentViewModel => "equipment",
        LookupsViewModel => "lookups",
        LogViewModel => "log",
        _ => null,
    };

    private bool IsPageUnsaved(object page)
    {
        if (PageKey(page) is not { } key) return false;
        var now = page switch
        {
            DeviceViewModel d => DeviceSignature(BuildDeviceDocument(d, withData: false)),
            ClientViewModel c => Signature(c.Session.ToDocument()),
            LogicViewModel => LogicSignature(Logic.ToModels(), Logic.InstanceModels(), Logic.ScanMs, Logic.AutoRun),
            EquipmentViewModel => Signature(new { Equipment = Equipment.ToModels(), Dashboards = Equipment.DashboardModels() }),
            LookupsViewModel => Signature(Lookups.ToModels()),
            _ => null,
        };
        if (now == null) return false;
        return !_savedPages.TryGetValue(key, out var saved) || saved != now;
    }

    /// <summary>Remembers <paramref name="doc"/> as what's saved: the project file, or the server's copy once the server has written it.</summary>
    private void MarkPagesSaved(ProjectDocument doc)
    {
        _savedPagesSource = doc;
        RememberSavedDeviceNames();
        _savedPages = PageSignatures(doc);
        UpdateTabs();
    }

    private static Dictionary<string, string> PageSignatures(ProjectDocument doc)
    {
        var pages = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["logic"] = LogicSignature(doc.Logic, doc.LogicInstances, doc.LogicScanMs, doc.LogicAutoRun),
            ["equipment"] = Signature(new { doc.Equipment, doc.Dashboards }),
            ["lookups"] = Signature(doc.LookupTables),
        };
        foreach (var d in doc.Devices) pages["device:" + d.Name.ToLowerInvariant()] = DeviceSignature(d);
        foreach (var c in doc.Clients) pages["client:" + c.Id] = Signature(c);
        return pages;
    }

    private static string Signature<T>(T value) => JsonSerializer.Serialize(value, ProjectSerializer.Options);

    private static string LogicSignature(object programs, object instances, int scanMs, bool autoRun) =>
        Signature(new { Programs = programs, Instances = instances, ScanMs = scanMs, AutoRun = autoRun });

    /// <summary>A device's configuration without tag values and register memory, which change while it runs.</summary>
    private static string DeviceSignature(DeviceDocument d)
    {
        var node = JsonSerializer.SerializeToNode(d, ProjectSerializer.Options)!.AsObject();
        RemoveKey(node, "data");
        if (FindKey(node, "tags") is JsonArray tags)
            foreach (var tag in tags.OfType<JsonObject>()) RemoveKey(tag, "value");
        return node.ToJsonString();
    }

    private static JsonNode? FindKey(JsonObject node, string name) =>
        node.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static void RemoveKey(JsonObject node, string name)
    {
        foreach (var key in node.Select(p => p.Key).Where(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase)).ToList()) node.Remove(key);
    }
}
