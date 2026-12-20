using System.Text.Json;
using ProtoSim.Core.Project;
using ProtoSim.Remote.Contracts;

namespace ProtoSim.App.Services;

/// <summary>
/// The app's connection to a headless ProtoSim server (protosim-server). While connected, the project shown is the
/// server's: edits are sent there (the whole project, applied by the server without disturbing what didn't change),
/// commands such as Start run there, and the values and states shown are polled from it.
/// </summary>
public sealed class RemoteSession : IDisposable
{
    private readonly Func<ProjectDocument> _buildDocument;
    private readonly SemaphoreSlim _pushGate = new(1, 1);
    private string? _pushedSignature;
    private string? _pendingSignature;
    private DateTime _pendingSince;

    public RemoteSession(RemoteClient client, ServerInfoDto info, Func<ProjectDocument> buildDocument)
    {
        Client = client;
        Info = info;
        _buildDocument = buildDocument;
    }

    /// <summary>The session the app is connected to, or null when it runs its own project.</summary>
    public static RemoteSession? Current { get; set; }

    public RemoteClient Client { get; }
    public ServerInfoDto Info { get; set; }
    public string ServerName => Info.Name;
    public string Address => Client.BaseAddress.GetLeftPart(UriPartial.Authority);

    /// <summary>The server's configuration revision as of our last load or push; another value means someone else changed it.</summary>
    public long KnownRevision { get; set; }

    private string? _lastError;

    /// <summary>The last problem talking to the server, for the status bar; null when all is well.</summary>
    public string? LastError
    {
        get => _lastError;
        set { _lastError = value; if (value != null) LastErrorAt = DateTime.UtcNow; }
    }

    public DateTime LastErrorAt { get; private set; }

    /// <summary>Set by the UI to show errors from fire-and-forget calls (value writes and the like).</summary>
    public Action<string>? ReportError { get; set; }

    /// <summary>The project's configuration without live values, to notice edits.</summary>
    public static string Signature(ProjectDocument doc)
    {
        foreach (var d in doc.Devices)
        {
            d.Data = [];
            foreach (var t in d.Tags) t.Value = null;
        }
        return JsonSerializer.Serialize(doc, ProjectSerializer.Options);
    }

    private static byte[] Serialize(ProjectDocument doc) => JsonSerializer.SerializeToUtf8Bytes(doc, ProjectSerializer.Options);

    /// <summary>Remembers the current project as what the server has (after loading it from there).</summary>
    public void MarkInSync()
    {
        var doc = _buildDocument();
        SyncedDocument = doc;
        _pushedSignature = Signature(doc);
        _pendingSignature = null;
    }

    public bool HasPendingChanges => _pendingSignature != null;

    /// <summary>The project as the server has it (as of our last load or push), without tag values and register memory.</summary>
    public ProjectDocument? SyncedDocument { get; private set; }

    /// <summary>
    /// Sends the project when it changed and then stayed unchanged for a moment (so typing isn't sent letter by letter).
    /// <paramref name="force"/> sends a change right away, e.g. before a command that depends on it.
    /// </summary>
    public async Task PushChangesAsync(bool force = false)
    {
        await _pushGate.WaitAsync();
        try
        {
            var doc = _buildDocument();
            var bytes = Serialize(doc);
            var signature = Signature(doc);
            if (signature == _pushedSignature) { _pendingSignature = null; return; }
            if (!force && (signature != _pendingSignature || DateTime.UtcNow - _pendingSince < TimeSpan.FromMilliseconds(700)))
            {
                if (signature != _pendingSignature) { _pendingSignature = signature; _pendingSince = DateTime.UtcNow; }
                return;
            }
            // Our own change bumps the revision; remember it so it isn't mistaken for someone else's.
            KnownRevision = await Client.ApplyProjectAsync(bytes);
            _pushedSignature = signature;
            _pendingSignature = null;
            SyncedDocument = doc;
            LastError = null;
        }
        finally { _pushGate.Release(); }
    }

    /// <summary>Sends pending edits now; call before a command that needs the server to have them (e.g. Start).</summary>
    public Task FlushAsync() => PushChangesAsync(force: true);

    /// <summary>Runs a server call in the background and reports a failure in the status bar.</summary>
    public async void Fire(Func<RemoteClient, Task> action)
    {
        try
        {
            await FlushAsync();
            await action(Client);
        }
        catch (Exception ex) { ReportError?.Invoke(Describe(ex)); }
    }

    public static string Describe(Exception ex) => ex switch
    {
        RemoteApiException api => api.Message,
        UntrustedCertificateException cert => cert.Message,
        TaskCanceledException => "The server didn't answer in time.",
        HttpRequestException { InnerException: System.Net.Sockets.SocketException s } => $"Couldn't reach the server: {s.Message}",
        HttpRequestException http => $"Couldn't reach the server: {http.Message}",
        _ => ex.Message,
    };

    public void Dispose() => Client.Dispose();
}
