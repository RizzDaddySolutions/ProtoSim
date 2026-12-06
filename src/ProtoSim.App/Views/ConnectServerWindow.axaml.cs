using Avalonia.Controls;
using ProtoSim.App.Services;
using ProtoSim.Remote.Contracts;

namespace ProtoSim.App.Views;

/// <summary>Asks for a server's address and token, checks its certificate fingerprint on first use, and connects.</summary>
public partial class ConnectServerWindow : Window
{
    private readonly ConnectionStore _store = new();
    private string? _presentedFingerprint;

    public ConnectServerWindow()
    {
        InitializeComponent();
        if (_store.MostRecent is { } recent)
        {
            AddressBox.Text = recent.Address;
            TokenBox.Text = _store.TokenFor(recent);
        }
        ConnectButton.Click += async (_, _) => await ConnectAsync(trust: false);
        TrustButton.Click += async (_, _) => await ConnectAsync(trust: true);
        CancelButton.Click += (_, _) => Close(false);
        Opened += (_, _) => (string.IsNullOrEmpty(AddressBox.Text) ? AddressBox : TokenBox).Focus();
    }

    /// <summary>The connected client and the server's details, once the window closes with true.</summary>
    public RemoteClient? Client { get; private set; }
    public ServerInfoDto? Info { get; private set; }

    private void Show(string message, bool error = true)
    {
        MessageText.Text = message;
        MessageText.Classes.Set("error", error);
        MessageText.IsVisible = message.Length > 0;
    }

    private async Task ConnectAsync(bool trust)
    {
        Uri uri;
        try { uri = RemoteClient.ParseAddress(AddressBox.Text ?? string.Empty); }
        catch (FormatException ex) { Show(ex.Message); return; }
        var token = (TokenBox.Text ?? string.Empty).Trim();
        if (token.Length == 0) { Show("Enter the access token ('protosim-server info' on the server shows it)."); return; }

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
