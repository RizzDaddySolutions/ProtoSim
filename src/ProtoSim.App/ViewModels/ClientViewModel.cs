using System.Collections.ObjectModel;
using System.Windows.Input;
using ProtoSim.App.Mvvm;
using ProtoSim.App.Platform;
using ProtoSim.App.Services;
using ProtoSim.Core;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Data;
using ProtoSim.Core.Protocols;
using ProtoSim.Remote.Contracts;

namespace ProtoSim.App.ViewModels;

public sealed class ClientViewModel : ObservableObject
{
    private ClientTag? _selectedTag;
    private BrowsedTag? _selectedBrowseTag;
    private string? _error;
    private bool _busy;
    public ClientViewModel(ClientSession session)
    {
        Session = session;
        Log = new LogViewModel(session.TrafficLog);
        StartCommand = new RelayCommand(Start, () => !Session.IsRunning && !IsBusy);
        StopCommand = new AsyncRelayCommand(StopAsync, () => Session.IsRunning && !IsBusy);
        ReadCommand = new AsyncRelayCommand(ReadAsync, () => !IsBusy);
        BrowseCommand = new AsyncRelayCommand(BrowseAsync, () => SupportsBrowsing && !IsBusy);
        AddTagCommand = new RelayCommand(() => SelectedTag = Session.AddTag(new ClientTagDocument { Name = $"Tag {Session.Tags.Count + 1}" }));
        RemoveTagCommand = new RelayCommand(() => { if (SelectedTag is { } tag) Session.Tags.Remove(tag); }, () => SelectedTag != null);
        AddBrowsedTagCommand = new AsyncRelayCommand(AddBrowsedTagAsync, () => SelectedBrowseTag != null && !IsBusy);
        WriteCommand = new AsyncRelayCommand(WriteAsync, () => SelectedTag?.CanWrite == true && !IsBusy);
        session.PropertyChanged += (_, _) => Refresh();
    }

    public ClientSession Session { get; }
    public LogViewModel Log { get; }
    public string Name { get => Session.Name; set { Session.Name = value; OnPropertyChanged(); } }
    public string Group
    {
        get => Session.Group ?? string.Empty;
        set
        {
            var group = value?.Trim() ?? string.Empty;
            if (Group == group) return;
            Session.Group = group;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsInGroup));
        }
    }
    public bool IsInGroup => Group.Length > 0;
    public object Settings => Session.Settings;
    public bool SupportsWordOrder => Session.Plugin.SupportsWordOrder;
    public bool SupportsWrites => Session.Plugin.SupportsLinkWrites;
    public bool ShowAllowWrites => SupportsWrites && Session.Tags.Any(t => t.CanConfigureWriteAccess);
    public string ProtocolName => Session.Plugin.DisplayName;
    public string Endpoint => Session.Endpoint;
    public bool CanEditSettings => !Session.IsRunning && !IsBusy;
    public bool SupportsBrowsing => Session.SupportsBrowsing;
    public string AddressHelp => Session.Plugin.AddressHelp;
    public string Summary => $"{Session.Tags.Count} tags - {(Session.IsRunning ? "running" : "stopped")}";
    public ServerState State => Session.Error != null ? ServerState.Faulted : Session.IsRunning ? ServerState.Running : ServerState.Stopped;
    public bool IsBusy { get => _busy; private set { SetProperty(ref _busy, value); OnPropertyChanged(nameof(CanEditSettings)); CommandManager.InvalidateRequerySuggested(); } }
    public string? Error { get => _error ?? Session.Error; private set => SetProperty(ref _error, value); }
    public ClientTag? SelectedTag { get => _selectedTag; set { SetProperty(ref _selectedTag, value); WriteValue = value?.ValueText ?? string.Empty; OnPropertyChanged(nameof(WriteValue)); CommandManager.InvalidateRequerySuggested(); } }
    public string WriteValue { get; set; } = string.Empty;
    public ObservableCollection<BrowsedTag> BrowseTags { get; } = [];
    public BrowsedTag? SelectedBrowseTag { get => _selectedBrowseTag; set { SetProperty(ref _selectedBrowseTag, value); CommandManager.InvalidateRequerySuggested(); } }
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand ReadCommand { get; }
    public ICommand BrowseCommand { get; }
    public ICommand AddTagCommand { get; }
    public ICommand RemoveTagCommand { get; }
    public ICommand AddBrowsedTagCommand { get; }
    public ICommand WriteCommand { get; }

    public void Start()
    {
        if (RemoteSession.Current is { } remote) remote.Fire(c => c.StartClientAsync(Session.Id));
        else Session.Start();
    }

    public Task StopAsync() => ExecuteAsync(async () =>
    {
        if (RemoteSession.Current is { } remote) await remote.Client.StopClientAsync(Session.Id);
        else await Session.StopAsync();
    });

    public Task ResetConnectionAsync() => ExecuteAsync(async () =>
    {
        BrowseTags.Clear();
        SelectedBrowseTag = null;
        if (RemoteSession.Current == null) await Session.ResetConnectionAsync();
    });

    private Task ReadAsync() => ExecuteAsync(async () =>
    {
        if (RemoteSession.Current is { } remote) await remote.Client.ReadClientAsync(Session.Id);
        else await Session.ReadAsync();
    });

    private Task BrowseAsync() => ExecuteAsync(async () =>
    {
        IReadOnlyList<BrowsedTag> tags;
        if (RemoteSession.Current is { } remote)
            tags = (await remote.Client.BrowseClientAsync(Session.Id)).Select(t => new BrowsedTag(t.Name, t.Address, Enum.Parse<TagDataType>(t.DataType), t.Writable)).ToList();
        else tags = await Session.BrowseAsync();
        BrowseTags.Clear();
        foreach (var tag in tags) BrowseTags.Add(tag);
        if (tags.Count == 0) Error = "No remote tags were found.";
    });

    private async Task AddBrowsedTagAsync()
    {
        if (SelectedBrowseTag is not { } found) return;
        SelectedTag = Session.Tags.FirstOrDefault(t => t.Address == found.Address)
            ?? Session.AddTag(new ClientTagDocument { Name = found.Name, Address = found.Address, DataType = found.DataType, Writable = found.Writable });
        if (RemoteSession.Current == null) await ReadAsync();
    }

    private Task WriteAsync() => ExecuteAsync(async () =>
    {
        if (SelectedTag is not { } tag) return;
        if (RemoteSession.Current is { } remote) await remote.Client.WriteClientTagAsync(Session.Id, tag.Id, WriteValue);
        else { tag.RequestWrite(WriteValue); await Session.ReadAsync(); }
    });

    private async Task ExecuteAsync(Func<Task> action)
    {
        IsBusy = true;
        Error = null;
        try
        {
            if (RemoteSession.Current is { } remote) await remote.FlushAsync();
            await action();
        }
        catch (Exception ex) { Error = RemoteSession.Describe(ex); Session.TrafficLog.Error(Endpoint, Error); }
        finally { IsBusy = false; Refresh(); }
    }

    public void ApplyRemote(ClientStateDto state)
    {
        foreach (var tagState in state.Tags)
        {
            var tag = Session.Tags.FirstOrDefault(t => t.Id == tagState.Id);
            if (tag != null) tag.SetState(tagState.Value == null ? null : ValueConverter.Coerce(tagState.Value, tag.DataType), tagState.Error, tagState.Writable);
        }
        Session.ApplyRemote(state.Running, state.Error);
        Refresh();
    }

    public void Refresh()
    {
        Log.Drain();
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Endpoint));
        OnPropertyChanged(nameof(CanEditSettings));
        OnPropertyChanged(nameof(ShowAllowWrites));
        OnPropertyChanged(nameof(Error));
    }
}
