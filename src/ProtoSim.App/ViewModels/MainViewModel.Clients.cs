using System.Collections.ObjectModel;
using System.Windows.Input;
using ProtoSim.App.Mvvm;
using ProtoSim.Core.Project;
using ProtoSim.Core.Protocols;

namespace ProtoSim.App.ViewModels;

public sealed record ClientSourceOption(string? ClientId, string? TagId, string DisplayName);

public sealed partial class MainViewModel
{
    private readonly ClientBindings _clientBindings = new();
    private ClientViewModel? _selectedClient;
    private IReadOnlyList<ClientSourceOption> _clientSources = [];
    public ObservableCollection<ClientViewModel> Clients { get; } = [];
    public IReadOnlyList<PluginActionViewModel> AddClientActions { get; private set; } = [];
    public ICommand StartAllClientsCommand { get; private set; } = null!;
    public ICommand StopAllClientsCommand { get; private set; } = null!;
    public ClientViewModel? SelectedClient
    {
        get => _selectedClient;
        set
        {
            if (!SetProperty(ref _selectedClient, value) || value == null) return;
            RevealClientGroup(value);
            _selectedDevice = null;
            OnPropertyChanged(nameof(SelectedDevice));
            Selected = value;
        }
    }

    private void InitClients()
    {
        InitClientGroups();
        AddClientActions = Catalog.Plugins.Where(p => p.SupportsClient)
            .Select(p => new PluginActionViewModel(p.DisplayName, p.Description, new RelayCommand(() =>
            {
                var session = new ClientSession(p, Guid.NewGuid().ToString("N"), UniqueName($"{p.DisplayName} client", Clients.Select(c => c.Name)), p.CreateClientSettings());
                var vm = new ClientViewModel(session);
                Clients.Add(vm);
                SelectedClient = vm;
            }))).ToList();
        StartAllClientsCommand = new RelayCommand(() => { foreach (var client in Clients) client.Start(); });
        StopAllClientsCommand = new AsyncRelayCommand(async () => { foreach (var client in Clients.ToArray()) await client.StopAsync(); });
        Clients.CollectionChanged += OnLogSourcesChanged;
    }

    private async Task ClearClientsAsync()
    {
        foreach (var client in Clients.ToArray()) await client.Session.DisposeAsync();
        Clients.Clear();
        _selectedClient = null;
        _clientSources = [];
        OnPropertyChanged(nameof(SelectedClient));
    }

    private void LoadClients(ProjectDocument doc, List<string> missing)
    {
        _legacyClients = [];
        foreach (var cd in doc.Clients)
        {
            var plugin = Catalog.Find(cd.PluginId);
            if (plugin is not { SupportsClient: true }) { missing.Add(cd.PluginId); _legacyClients.Add(cd); continue; }
            var settings = ProjectSerializer.FromElement(cd.Settings, plugin.ClientSettingsType!) ?? plugin.CreateClientSettings();
            var session = new ClientSession(plugin, cd.Id, cd.Name, settings) { PollIntervalMs = cd.PollIntervalMs, AutoStart = cd.AutoPoll, Group = cd.Group };
            foreach (var tag in cd.Tags) session.AddTag(tag);
            Clients.Add(new ClientViewModel(session));
        }
        RefreshClientSources();
    }

    private void RefreshClientSources()
    {
        var sources = new List<ClientSourceOption> { new(null, null, "Internal simulator") };
        foreach (var client in Clients)
        {
            if (client.Session.Tags.Count == 0) sources.Add(new(client.Session.Id, null, $"{client.Name} / (add client tags first)"));
            foreach (var tag in client.Session.Tags) sources.Add(new(client.Session.Id, tag.Id, $"{client.Name} / {tag.Name} [{tag.Address}]"));
        }
        var tags = Devices.SelectMany(d => d.Tags).ToArray();
        foreach (var row in tags.Where(t => t.Tag.IsClientBound))
            if (!sources.Any(s => s.ClientId == row.Tag.ClientId && s.TagId == row.Tag.ClientTagId))
                sources.Add(new(row.Tag.ClientId, row.Tag.ClientTagId, "(missing client or tag)"));
        if (!_clientSources.SequenceEqual(sources)) _clientSources = sources;
        foreach (var row in tags) row.SetSourceOptions(_clientSources);
    }

    private void RefreshClients()
    {
        RefreshClientSources();
        if (_remote == null) _clientBindings.Synchronize(Devices.SelectMany(d => d.Tags).Select(t => t.Tag), Clients.Select(c => c.Session).ToArray());
        foreach (var client in Clients) client.Refresh();
    }
}
