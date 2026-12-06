using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows.Input;
using Avalonia.Threading;
using ProtoSim.Remote.Contracts;
using ProtoSim.Remote.Services;

namespace ProtoSim.Remote.ViewModels;

/// <summary>What the view model needs from the window: file pickers and confirmations.</summary>
public interface IDialogs
{
    Task<(string Name, byte[] Content)?> OpenProjectAsync();
    Task<bool> SaveProjectAsync(string suggestedName, byte[] content);
    Task<bool> ConfirmAsync(string title, string message);
}

public sealed class MainViewModel : ObservableObject
{
    private static readonly JsonSerializerOptions PrettyJson = new(RemoteJson.Options) { WriteIndented = true };

    private readonly IDialogs _dialogs;
    private readonly ConnectionStore _store = new();
    private readonly DispatcherTimer _timer;
    private RemoteClient? _client;
    private bool _refreshing;

    // Connection form
    private string _address = "scada-simulator.attlocal.net";
    private string _token = string.Empty;
    private string? _pendingFingerprint;
    private string _connectMessage = string.Empty;
    private bool _isConnecting;
    private bool _isConnected;

    // Dashboard
    private ServerInfoDto _info = new();
    private string _status = string.Empty;
    private string? _error;
    private DeviceItem? _selectedDevice;
    private PluginDto? _newDevicePlugin;
    private TagRow? _selectedTag;
    private long _logSeq;

    // Settings of the selected device
    private bool _autoStart;
    private string _settingsJson = string.Empty;
    private FaultsDto _faults = new();
    private string _scenario = string.Empty;
    private double _scenarioSpeed = 1;
    private string _addressHelp = string.Empty;

    public MainViewModel(IDialogs dialogs)
    {
        _dialogs = dialogs;
        if (_store.MostRecent is { } recent)
        {
            _address = recent.Address;
            _token = _store.TokenFor(recent) ?? string.Empty;
        }

        ConnectCommand = new RelayCommand(() => _ = ConnectAsync(trustPresented: false));
        TrustCommand = new RelayCommand(() => _ = ConnectAsync(trustPresented: true));
        DisconnectCommand = new RelayCommand(Disconnect);
        StartAllCommand = new RelayCommand(() => Do(c => c.StartAllAsync(), "Started all devices"));
        StopAllCommand = new RelayCommand(() => Do(c => c.StopAllAsync(), "Stopped all devices"));
        StartDeviceCommand = new RelayCommand(p => { if (DeviceOf(p) is { } d) Do(c => c.StartDeviceAsync(d.Name), $"Started {d.Name}"); });
        StopDeviceCommand = new RelayCommand(p => { if (DeviceOf(p) is { } d) Do(c => c.StopDeviceAsync(d.Name), $"Stopped {d.Name}"); });
        AddDeviceCommand = new RelayCommand(() => _ = AddDeviceAsync());
        RemoveDeviceCommand = new RelayCommand(() => _ = RemoveDeviceAsync());
        AddTagCommand = new RelayCommand(() => _ = AddTagAsync());
        RemoveTagCommand = new RelayCommand(() => _ = RemoveTagAsync());
        ApplyTagsCommand = new RelayCommand(() => _ = ApplyTagsAsync());
        DiscardTagsCommand = new RelayCommand(() => _ = ReloadTagsAsync(force: true));
        SaveSettingsCommand = new RelayCommand(() => _ = SaveSettingsAsync());
        ReloadSettingsCommand = new RelayCommand(() => _ = LoadDeviceDetailAsync());
        RunScenarioCommand = new RelayCommand(() => _ = RunScenarioAsync());
        StopScenarioCommand = new RelayCommand(() => { if (SelectedDevice is { } d) Do(c => c.StopScenarioAsync(d.Name), "Scenario stopped"); });
        UploadProjectCommand = new RelayCommand(() => _ = UploadProjectAsync());
        DownloadProjectCommand = new RelayCommand(() => _ = DownloadProjectAsync());
        SaveProjectCommand = new RelayCommand(() => Do(c => c.SaveProjectAsync(), "Project saved on the server"));
        RunLogicCommand = new RelayCommand(() => Do(c => c.RunLogicAsync(), "Logic running"));
        StopLogicCommand = new RelayCommand(() => Do(c => c.StopLogicAsync(), "Logic stopped"));
        StartClientCommand = new RelayCommand(p => { if (p is ClientDto x) Do(c => c.StartClientAsync(x.Name), $"Polling {x.Name}"); });
        StopClientCommand = new RelayCommand(p => { if (p is ClientDto x) Do(c => c.StopClientAsync(x.Name), $"Stopped {x.Name}"); });
        StartLinkCommand = new RelayCommand(p => { if (p is LinkDto x) Do(c => c.StartLinkAsync(x.Name), $"Started {x.Name}"); });
        StopLinkCommand = new RelayCommand(p => { if (p is LinkDto x) Do(c => c.StopLinkAsync(x.Name), $"Stopped {x.Name}"); });
        ClearLogCommand = new RelayCommand(() => Log.Clear());
        DismissErrorCommand = new RelayCommand(() => Error = null);

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, async (_, _) => await RefreshAsync());
    }

    // ---- Connection ----

    public string Address { get => _address; set => SetProperty(ref _address, value); }
    public string Token { get => _token; set => SetProperty(ref _token, value); }
    public string ConnectMessage { get => _connectMessage; private set => SetProperty(ref _connectMessage, value); }
    public bool IsConnecting { get => _isConnecting; private set => SetProperty(ref _isConnecting, value); }

    /// <summary>Set when the server presented a certificate the user hasn't trusted yet.</summary>
    public string? PendingFingerprint
    {
        get => _pendingFingerprint;
        private set { if (SetProperty(ref _pendingFingerprint, value)) OnPropertyChanged(nameof(HasPendingFingerprint)); }
    }

    public bool HasPendingFingerprint => _pendingFingerprint != null;

    public bool IsConnected
    {
        get => _isConnected;
        private set { if (SetProperty(ref _isConnected, value)) OnPropertyChanged(nameof(IsDisconnected)); }
    }

    public bool IsDisconnected => !_isConnected;
    public ICommand ConnectCommand { get; }
    public ICommand TrustCommand { get; }
    public ICommand DisconnectCommand { get; }

    private async Task ConnectAsync(bool trustPresented)
    {
        if (IsConnecting) return;
        Uri uri;
        try { uri = RemoteClient.ParseAddress(Address); }
        catch (FormatException ex) { ConnectMessage = ex.Message; return; }
        if (string.IsNullOrWhiteSpace(Token)) { ConnectMessage = "Enter the access token ('protosim-server info' on the server shows it)."; return; }

        var key = uri.GetLeftPart(UriPartial.Authority);
        var pin = trustPresented ? PendingFingerprint : _store.Find(key)?.Fingerprint;
        IsConnecting = true;
        ConnectMessage = $"Connecting to {key}…";
        var client = new RemoteClient(uri, Token.Trim(), pin, TimeSpan.FromSeconds(15));
        try
        {
            var info = await client.GetInfoAsync();
            _store.Remember(key, Token.Trim(), pin);
            _client?.Dispose();
            _client = client;
            PendingFingerprint = null;
            ConnectMessage = string.Empty;
            Info = info;
            Plugins.Clear();
            foreach (var p in (await client.GetPluginsAsync()).OrderBy(p => p.DisplayName)) Plugins.Add(p);
            NewDevicePlugin = Plugins.FirstOrDefault(p => p.Id == "modbus-tcp") ?? Plugins.FirstOrDefault();
            IsConnected = true;
            Status = $"Connected to {info.Name}";
            await RefreshAsync();
            _timer.Start();
        }
        catch (UntrustedCertificateException ex)
        {
            client.Dispose();
            PendingFingerprint = ex.Fingerprint;
            ConnectMessage = ex.Message;
        }
        catch (Exception ex)
        {
            client.Dispose();
            ConnectMessage = Describe(ex);
        }
        finally { IsConnecting = false; }
    }

    private void Disconnect()
    {
        _timer.Stop();
        _client?.Dispose();
        _client = null;
        IsConnected = false;
        Devices.Clear();
        Tags.Clear();
        Log.Clear();
        Clients.Clear();
        Links.Clear();
        SelectedDevice = null;
        ConnectMessage = "Disconnected.";
    }

    private static string Describe(Exception ex) => ex switch
    {
        RemoteApiException api => api.Message,
        TaskCanceledException => "The server didn't answer in time. Is protosim-server running, and is its port open in the firewall?",
        HttpRequestException http when http.InnerException is System.Net.Sockets.SocketException s => $"Couldn't reach the server: {s.Message}",
        HttpRequestException http => $"Couldn't reach the server: {http.Message}",
        _ => ex.Message,
    };

    // ---- Server ----

    public ServerInfoDto Info
    {
        get => _info;
        private set
        {
            _info = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(SimulationEnabled));
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(ServerSummary));
        }
    }

    public string Title => IsConnected ? $"{_info.Name} · {_info.ProjectName} – ProtoSim Remote" : "ProtoSim Remote";

    public string ServerSummary =>
        $"{_info.DevicesRunning}/{_info.Devices} devices running" +
        (_info.Clients > 0 ? $" · {_info.ClientsPolling}/{_info.Clients} clients polling" : "") +
        (_info.Links > 0 ? $" · {_info.LinksRunning}/{_info.Links} links" : "") +
        (_info.LogicPrograms > 0 ? $" · logic {(_info.LogicRunning ? "running" : "stopped")}" : "") +
        $" · server {_info.Version}";

    public bool SimulationEnabled
    {
        get => _info.SimulationEnabled;
        set
        {
            if (value == _info.SimulationEnabled) return;
            _info.SimulationEnabled = value;
            Do(c => c.SetSimulationAsync(value), value ? "Simulation enabled" : "Simulation disabled");
        }
    }

    public string Status { get => _status; private set => SetProperty(ref _status, value); }

    public string? Error
    {
        get => _error;
        private set { if (SetProperty(ref _error, value)) OnPropertyChanged(nameof(HasError)); }
    }

    public bool HasError => _error != null;
    public ICommand DismissErrorCommand { get; }

    public ObservableCollection<PluginDto> Plugins { get; } = [];
    public ObservableCollection<DeviceItem> Devices { get; } = [];
    public ObservableCollection<TagRow> Tags { get; } = [];
    public ObservableCollection<LogLine> Log { get; } = [];
    public ObservableCollection<ClientDto> Clients { get; } = [];
    public ObservableCollection<LinkDto> Links { get; } = [];

    public ICommand StartAllCommand { get; }
    public ICommand StopAllCommand { get; }
    public ICommand UploadProjectCommand { get; }
    public ICommand DownloadProjectCommand { get; }
    public ICommand SaveProjectCommand { get; }
    public ICommand RunLogicCommand { get; }
    public ICommand StopLogicCommand { get; }
    public ICommand StartClientCommand { get; }
    public ICommand StopClientCommand { get; }
    public ICommand StartLinkCommand { get; }
    public ICommand StopLinkCommand { get; }
    public ICommand ClearLogCommand { get; }

    /// <summary>Runs a call, shows its outcome, then refreshes.</summary>
    private async void Do(Func<RemoteClient, Task> action, string done)
    {
        if (_client is not { } client) return;
        try
        {
            await action(client);
            Error = null;
            Status = done;
        }
        catch (Exception ex) { Error = Describe(ex); }
        await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        if (_client is not { } client || _refreshing) return;
        _refreshing = true;
        try
        {
            Info = await client.GetInfoAsync();
            var devices = await client.GetDevicesAsync();
            Sync(Devices, devices, d => d.Name, d => new DeviceItem(d), (item, d) => item.Dto = d);
            if (_selectedDevice != null && !Devices.Contains(_selectedDevice)) SelectedDevice = Devices.FirstOrDefault(d => d.Name == _selectedDevice.Name);
            SelectedDevice ??= Devices.FirstOrDefault();
            OnPropertyChanged(nameof(SelectedDeviceInfo));

            if (_selectedDevice is { } sel)
            {
                await ReloadTagsAsync(force: false);
                foreach (var e in await client.GetLogAsync(sel.Name, _logSeq))
                {
                    Log.Add(new LogLine(e));
                    _logSeq = e.Seq;
                }
                while (Log.Count > 1000) Log.RemoveAt(0);
            }

            ReplaceAll(Clients, await client.GetClientsAsync());
            ReplaceAll(Links, await client.GetLinksAsync());
        }
        catch (Exception ex)
        {
            Status = $"Lost contact: {Describe(ex)}";
        }
        finally { _refreshing = false; }
    }

    private static void ReplaceAll<T>(ObservableCollection<T> target, List<T> items)
    {
        var json = JsonSerializer.Serialize(target.ToList(), RemoteJson.Options);
        if (json == JsonSerializer.Serialize(items, RemoteJson.Options)) return;
        target.Clear();
        foreach (var i in items) target.Add(i);
    }

    /// <summary>Updates a list in place (keeps selection and rows being edited), adding and removing by key.</summary>
    private static void Sync<TItem, TDto>(ObservableCollection<TItem> target, List<TDto> source, Func<TDto, string> key,
        Func<TDto, TItem> create, Action<TItem, TDto> update) where TItem : class
    {
        var keys = source.Select(key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var existing = new Dictionary<string, TItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in target.ToList())
        {
            var k = item switch { DeviceItem d => d.Name, TagRow t => t.OriginalName, _ => "" };
            if (!keys.Contains(k) || !existing.TryAdd(k, item)) target.Remove(item);
        }
        for (int i = 0; i < source.Count; i++)
        {
            var k = key(source[i]);
            if (existing.TryGetValue(k, out var item))
            {
                update(item, source[i]);
                int at = target.IndexOf(item);
                if (at != i && i < target.Count) target.Move(at, i);
            }
            else target.Insert(Math.Min(i, target.Count), create(source[i]));
        }
    }

    // ---- Devices ----

    public DeviceItem? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!SetProperty(ref _selectedDevice, value)) return;
            OnPropertyChanged(nameof(HasSelectedDevice));
            OnPropertyChanged(nameof(SelectedDeviceInfo));
            Tags.Clear();
            Log.Clear();
            _logSeq = 0;
            if (value != null)
            {
                _ = LoadDeviceDetailAsync();
                _ = ReloadTagsAsync(force: true);
            }
        }
    }

    public bool HasSelectedDevice => _selectedDevice != null;
    public string SelectedDeviceInfo => _selectedDevice?.Summary ?? string.Empty;
    public PluginDto? NewDevicePlugin { get => _newDevicePlugin; set => SetProperty(ref _newDevicePlugin, value); }

    public ICommand StartDeviceCommand { get; }
    public ICommand StopDeviceCommand { get; }
    public ICommand AddDeviceCommand { get; }
    public ICommand RemoveDeviceCommand { get; }

    private DeviceItem? DeviceOf(object? parameter) => parameter as DeviceItem ?? _selectedDevice;

    private async Task AddDeviceAsync()
    {
        if (_client is not { } client || NewDevicePlugin is not { } plugin) return;
        try
        {
            var d = await client.AddDeviceAsync(new NewDeviceDto { PluginId = plugin.Id, SampleTags = true });
            Status = $"Added {d.Device.Name}. Check its port on the Settings tab, then start it.";
            Error = null;
            await RefreshAsync();
            SelectedDevice = Devices.FirstOrDefault(x => x.Name == d.Device.Name);
        }
        catch (Exception ex) { Error = Describe(ex); }
    }

    private async Task RemoveDeviceAsync()
    {
        if (SelectedDevice is not { } d) return;
        if (!await _dialogs.ConfirmAsync("Remove device", $"Remove '{d.Name}' and its tags from the server's project?")) return;
        Do(c => c.RemoveDeviceAsync(d.Name), $"Removed {d.Name}");
    }

    // ---- Tags ----

    public TagRow? SelectedTag { get => _selectedTag; set => SetProperty(ref _selectedTag, value); }
    public string AddressHelp { get => _addressHelp; private set => SetProperty(ref _addressHelp, value); }
    public ICommand AddTagCommand { get; }
    public ICommand RemoveTagCommand { get; }
    public ICommand ApplyTagsCommand { get; }
    public ICommand DiscardTagsCommand { get; }

    private async Task ReloadTagsAsync(bool force)
    {
        if (_client is not { } client || _selectedDevice is not { } device) return;
        var tags = await client.GetTagsAsync(device.Name);
        if (!ReferenceEquals(device, _selectedDevice)) return;
        Sync(Tags, tags, t => t.Name, t => new TagRow(t, WriteValueAsync), (row, t) => row.Load(t, force));
    }

    private async Task WriteValueAsync(TagRow row, string value)
    {
        if (_client is not { } client || _selectedDevice is not { } device) return;
        try
        {
            row.Load(await client.WriteValueAsync(device.Name, row.OriginalName, value));
            Status = $"{row.OriginalName} = {value}";
            Error = null;
        }
        catch (Exception ex) { Error = $"{row.OriginalName}: {Describe(ex)}"; }
    }

    private async Task AddTagAsync()
    {
        if (_client is not { } client || _selectedDevice is not { } device) return;
        var used = Tags.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int n = Tags.Count + 1;
        while (used.Contains($"Tag {n}")) n++;
        try
        {
            var tag = await client.AddTagAsync(device.Name, new TagDto { Name = $"Tag {n}", DataType = "UInt16", Simulation = new SimulationDto { Kind = "None" } });
            await ReloadTagsAsync(force: false);
            SelectedTag = Tags.FirstOrDefault(t => t.OriginalName == tag.Name);
            Status = $"Added {tag.Name} at {tag.Address}";
            Error = null;
        }
        catch (Exception ex) { Error = Describe(ex); }
    }

    private async Task RemoveTagAsync()
    {
        if (_selectedDevice is not { } device || SelectedTag is not { } row) return;
        if (!await _dialogs.ConfirmAsync("Remove tag", $"Remove '{row.OriginalName}' from {device.Name}?")) return;
        Do(c => c.RemoveTagAsync(device.Name, row.OriginalName), $"Removed {row.OriginalName}");
    }

    /// <summary>Sends every changed row's definition to the server.</summary>
    private async Task ApplyTagsAsync()
    {
        if (_client is not { } client || _selectedDevice is not { } device) return;
        var errors = new List<string>();
        int applied = 0;
        foreach (var row in Tags.Where(t => t.IsDirty).ToList())
        {
            try
            {
                row.Load(await client.UpdateTagAsync(device.Name, row.OriginalName, row.ToDto()), force: true);
                applied++;
            }
            catch (Exception ex) { errors.Add($"{row.OriginalName}: {Describe(ex)}"); }
        }
        Error = errors.Count > 0 ? string.Join("\n", errors) : null;
        Status = applied > 0 ? $"Applied {applied} tag change{(applied == 1 ? "" : "s")}" : "No tag changes to apply";
        await ReloadTagsAsync(force: false);
    }

    // ---- Device settings ----

    public bool AutoStart { get => _autoStart; set => SetProperty(ref _autoStart, value); }
    public string SettingsJson { get => _settingsJson; set => SetProperty(ref _settingsJson, value); }
    public FaultsDto Faults { get => _faults; private set => SetProperty(ref _faults, value); }
    public string Scenario { get => _scenario; set => SetProperty(ref _scenario, value); }
    public double ScenarioSpeed { get => _scenarioSpeed; set => SetProperty(ref _scenarioSpeed, Math.Clamp(value, 0.1, 100)); }
    public ICommand SaveSettingsCommand { get; }
    public ICommand ReloadSettingsCommand { get; }
    public ICommand RunScenarioCommand { get; }
    public ICommand StopScenarioCommand { get; }

    private async Task LoadDeviceDetailAsync()
    {
        if (_client is not { } client || _selectedDevice is not { } device) return;
        try
        {
            var detail = await client.GetDeviceAsync(device.Name);
            if (!ReferenceEquals(device, _selectedDevice)) return;
            AutoStart = detail.Device.AutoStart;
            SettingsJson = detail.Settings is { } s ? JsonSerializer.Serialize(s, PrettyJson) : "{}";
            Faults = detail.Faults;
            Scenario = detail.Scenario ?? string.Empty;
            AddressHelp = detail.AddressHelp;
        }
        catch (Exception ex) { Error = Describe(ex); }
    }

    private async Task SaveSettingsAsync()
    {
        if (_client is not { } client || _selectedDevice is not { } device) return;
        JsonElement settings;
        try { settings = JsonDocument.Parse(SettingsJson).RootElement.Clone(); }
        catch (JsonException ex) { Error = $"The settings aren't valid JSON: {ex.Message}"; return; }
        try
        {
            // Settings can only change while the device is stopped; send them only when they changed.
            var current = await client.GetDeviceAsync(device.Name);
            bool settingsChanged = current.Settings is not { } cur || cur.GetRawText() != JsonSerializer.Serialize(settings, RemoteJson.Options);
            await client.UpdateDeviceAsync(device.Name, new DeviceUpdateDto
            {
                AutoStart = AutoStart,
                Settings = settingsChanged ? settings : null,
                Faults = Faults,
                Scenario = Scenario,
            });
            Status = $"Saved settings of {device.Name}";
            Error = null;
            await LoadDeviceDetailAsync();
            await RefreshAsync();
        }
        catch (Exception ex) { Error = Describe(ex); }
    }

    private async Task RunScenarioAsync()
    {
        if (_client is not { } client || _selectedDevice is not { } device) return;
        try
        {
            await client.UpdateDeviceAsync(device.Name, new DeviceUpdateDto { Scenario = Scenario });
            await client.RunScenarioAsync(device.Name, ScenarioSpeed);
            Status = "Scenario running";
            Error = null;
        }
        catch (Exception ex) { Error = Describe(ex); }
        await RefreshAsync();
    }

    // ---- Project file ----

    private async Task UploadProjectAsync()
    {
        if (_client is not { } client) return;
        var file = await _dialogs.OpenProjectAsync();
        if (file is not { } f) return;
        if (!await _dialogs.ConfirmAsync("Upload project",
                $"Replace the project running on {_info.Name} with '{f.Name}'? Its devices restart with the new configuration.")) return;
        try
        {
            await client.UploadProjectAsync(f.Content);
            SelectedDevice = null;
            Status = $"Uploaded {f.Name}";
            Error = null;
        }
        catch (Exception ex) { Error = Describe(ex); }
        await RefreshAsync();
    }

    private async Task DownloadProjectAsync()
    {
        if (_client is not { } client) return;
        try
        {
            var bytes = await client.DownloadProjectAsync();
            if (await _dialogs.SaveProjectAsync($"{_info.ProjectName}.psim", bytes)) Status = "Project downloaded";
        }
        catch (Exception ex) { Error = Describe(ex); }
    }
}
