using System.Windows.Input;
using ProtoSim.App.Services;
using ProtoSim.Remote.Contracts;

namespace ProtoSim.App.ViewModels;

/// <summary>The startup pane's quick connect: a button when no servers are saved, otherwise a list of saved servers.</summary>
public sealed partial class MainViewModel
{
    /// <summary>The last entry of <see cref="SavedServers"/>, which opens the connect window for a server not in the list.</summary>
    public const string NewServerChoice = "New server…";

    private IReadOnlyList<string> _savedServers = [];
    private string? _startupServer;

    public ICommand ConnectStartupServerCommand { get; }

    /// <summary>Saved server addresses, most recent first, followed by <see cref="NewServerChoice"/>.</summary>
    public IReadOnlyList<string> SavedServers
    {
        get => _savedServers;
        private set => SetProperty(ref _savedServers, value);
    }

    public string? StartupServer
    {
        get => _startupServer;
        set => SetProperty(ref _startupServer, value);
    }

    public bool HasSavedServers => SavedServers.Count > 1;
    public bool ShowStartupConnectButton => IsLocal && !HasSavedServers;
    public bool ShowStartupServerList => IsLocal && HasSavedServers;

    private void RefreshSavedServers()
    {
        List<string> addresses;
        try { addresses = new ConnectionStore().ByRecent.Select(c => c.Address).ToList(); }
        catch (Exception) { addresses = []; }
        var keep = StartupServer;
        addresses.Add(NewServerChoice);
        SavedServers = addresses;
        StartupServer = keep != null && addresses.Contains(keep) ? keep : addresses[0];
        OnPropertyChanged(nameof(HasSavedServers));
        OnPropertyChanged(nameof(ShowStartupConnectButton));
        OnPropertyChanged(nameof(ShowStartupServerList));
    }

    /// <summary>
    /// Connects straight to the chosen saved server with its remembered token and certificate. When that can't be done
    /// without asking (new server, missing token, untrusted certificate, refused token, unreachable), opens the connect window.
    /// </summary>
    private async Task ConnectStartupServerAsync()
    {
        var address = StartupServer;
        if (address == null || address == NewServerChoice) { await ShowConnectDialogAsync(null, null); return; }

        var store = new ConnectionStore();
        if (store.Find(address) is not { Fingerprint: not null } saved || store.TokenFor(saved) is not { } token)
        {
            await ShowConnectDialogAsync(address, null);
            return;
        }

        StatusText = $"Connecting to {address}…";
        var client = new RemoteClient(new Uri(address), token, saved.Fingerprint, TimeSpan.FromSeconds(10));
        ServerInfoDto info;
        try { info = await client.GetInfoAsync(); }
        catch (Exception ex)
        {
            client.Dispose();
            StatusText = string.Empty;
            await ShowConnectDialogAsync(address, RemoteSession.Describe(ex));
            return;
        }
        store.Remember(address, token, saved.Fingerprint); // moves it to the top of the list
        await ConnectServerAsync(client, info);
    }
}
