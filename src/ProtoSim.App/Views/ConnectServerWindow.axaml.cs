using System.Net;
using Avalonia.Controls;
using ProtoSim.App.Platform;
using ProtoSim.App.Services;
using ProtoSim.Remote.Contracts;

namespace ProtoSim.App.Views;

/// <summary>
/// Picks a previously used server (or a new one), checks its certificate fingerprint on first use, and connects.
/// Saved servers connect with their remembered token, so only new servers (or a refused token) ask for one.
/// </summary>
public partial class ConnectServerWindow : Window
{
    /// <summary>An entry of the server list: a saved server, or null for "New server…".</summary>
    private sealed record ServerChoice(SavedConnection? Saved)
    {
        public override string ToString() => Saved?.Address ?? "New server…";
    }

    private readonly ConnectionStore _store = new();
    private string? _presentedFingerprint;

    /// <summary>Set when a saved server has no usable token (missing or refused), so the token box is shown for it.</summary>
    private bool _askToken;

    public ConnectServerWindow() : this(null) { }

    /// <param name="selectAddress">Saved server to select (default: the most recent one).</param>
    /// <param name="message">Shown under the list when the window opens, e.g. why a quick connect failed.</param>
    public ConnectServerWindow(string? selectAddress, string? message = null)
    {
        InitializeComponent();
        LoadServers(selectAddress: selectAddress ?? _store.MostRecent?.Address);
        if (!string.IsNullOrEmpty(message)) Show(message);
        ServerCombo.SelectionChanged += (_, _) =>
        {
            _askToken = false;
            ResetTrust();
            Show(string.Empty);
            UpdateMode();
        };
        ForgetButton.Click += (_, _) => ForgetSelected();
        ConnectButton.Click += async (_, _) => await ConnectAsync(trust: false);
        TrustButton.Click += async (_, _) => await ConnectAsync(trust: true);
        CancelButton.Click += (_, _) => Close(false);
        Opened += (_, _) =>
        {
            if (Selected != null) ConnectButton.Focus();
            else AddressBox.Focus();
        };
    }

    /// <summary>The connected client and the server's details, once the window closes with true.</summary>
    public RemoteClient? Client { get; private set; }
    public ServerInfoDto? Info { get; private set; }

    private SavedConnection? Selected => (ServerCombo.SelectedItem as ServerChoice)?.Saved;

    private void LoadServers(string? selectAddress)
    {
        var choices = _store.ByRecent.Select(c => new ServerChoice(c)).Append(new ServerChoice(null)).ToList();
        ServerCombo.ItemsSource = choices;
        ServerCombo.SelectedItem = choices.FirstOrDefault(c => c.Saved != null &&
            string.Equals(c.Saved.Address, selectAddress, StringComparison.OrdinalIgnoreCase)) ?? choices[0];
        UpdateMode();
    }

    /// <summary>Saved server: just the list. New server: address and token boxes.</summary>
    private void UpdateMode()
    {
        var saved = Selected;
        SavedPanel.IsVisible = _store.Connections.Count > 0;
        ForgetButton.IsEnabled = saved != null;
        NewServerPanel.IsVisible = saved == null || _askToken;
        AddressBox.IsVisible = saved == null;
        TokenLabel.IsVisible = TokenBox.IsVisible = saved == null || _askToken;
        if (saved != null && !_askToken) TokenBox.Text = string.Empty;
    }

    private void ForgetSelected()
    {
        if (Selected is not { } saved) return;
        var answer = MessageDialog.Show($"Remove {saved.Address} from the list? Its saved token and trusted certificate are forgotten too.",
            "Remove server", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes) return;
        _store.Forget(saved.Address);
        if (string.Equals(UiLayout.Current.LastServer, saved.Address, StringComparison.OrdinalIgnoreCase))
        {
            UiLayout.Current.LastServer = null;
            UiLayout.Save();
        }
        LoadServers(selectAddress: null);
    }

    private void ResetTrust()
    {
        _presentedFingerprint = null;
        TrustPanel.IsVisible = TrustButton.IsVisible = false;
        ConnectButton.IsVisible = true;
    }

    private void Show(string message, bool error = true)
    {
        MessageText.Text = message;
        MessageText.Classes.Set("error", error);
        MessageText.IsVisible = message.Length > 0;
    }

    private async Task ConnectAsync(bool trust)
    {
        var saved = Selected;
        Uri uri;
        try { uri = RemoteClient.ParseAddress(saved?.Address ?? AddressBox.Text ?? string.Empty); }
        catch (FormatException ex) { Show(ex.Message); return; }

        string token = saved != null && !_askToken ? _store.TokenFor(saved) ?? string.Empty : (TokenBox.Text ?? string.Empty).Trim();
        if (token.Length == 0)
        {
            if (saved != null && !_askToken)
            {
                _askToken = true;
                UpdateMode();
                TokenBox.Focus();
            }
            Show("Enter the access token ('protosim-server info' on the server shows it).");
            return;
        }

        var key = uri.GetLeftPart(UriPartial.Authority);
        var pin = trust ? _presentedFingerprint : _store.Find(key)?.Fingerprint;
        ConnectButton.IsEnabled = TrustButton.IsEnabled = false;
        Busy.IsVisible = true;
        Show($"Connecting to {key}…", error: false);
        var client = new RemoteClient(uri, token, pin, TimeSpan.FromSeconds(15));
        try
        {
            Info = await client.GetInfoAsync();
            _store.Remember(key, token, pin);
            Client = client;
            Close(true);
        }
        catch (UntrustedCertificateException ex)
        {
            client.Dispose();
            _presentedFingerprint = ex.Fingerprint;
            FingerprintText.Text = ex.Fingerprint;
            TrustPanel.IsVisible = TrustButton.IsVisible = true;
            ConnectButton.IsVisible = false;
            Show(ex.Changed ? ex.Message : "First connection to this server: compare the fingerprint below with the server's.", ex.Changed);
        }
        catch (RemoteApiException ex) when (ex.Status == HttpStatusCode.Unauthorized && saved != null)
        {
            // The saved token no longer works (e.g. the server's token was changed): ask for the new one.
            client.Dispose();
            _askToken = true;
            UpdateMode();
            TokenBox.Focus();
            Show(ex.Message);
        }
        catch (Exception ex)
        {
            client.Dispose();
            Show(RemoteSession.Describe(ex));
        }
        finally
        {
            ConnectButton.IsEnabled = TrustButton.IsEnabled = true;
            Busy.IsVisible = false;
        }
    }
}
