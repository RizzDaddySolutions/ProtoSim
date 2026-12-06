using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;

namespace ProtoSim.Runtime;

/// <summary>A client session that polls an external server or device and copies mapped rows into project tags.</summary>
public sealed class RuntimeClient(IProtocolPlugin plugin, string name, object settings, object request, ITagDirectory tags) : IAsyncDisposable
{
    private readonly HashSet<SimTag> _held = [];
    private IProtocolClient? _client;
    private CancellationTokenSource? _pollCts;
    private Task? _pollTask;

    public IProtocolPlugin Plugin { get; } = plugin;
    public string Name { get; set; } = name;
    public object Settings { get; } = settings;
    public object Request { get; } = request;
    public int PollIntervalMs { get; set; } = 1000;
    public bool AutoPoll { get; set; }
    public List<ClientTagMapping> Mappings { get; } = [];
    public TrafficLog TrafficLog { get; } = new();
    public LogBuffer Log { get; } = new();
    public string Endpoint => Plugin.DescribeClient(Settings);
    public bool IsPolling => _pollTask is { IsCompleted: false };
    public long Successes { get; private set; }
    public long Failures { get; private set; }
    public bool LastSuccess { get; private set; } = true;
    public string LastMessage { get; private set; } = "Not connected";
    public TimeSpan LastElapsed { get; private set; }

    /// <summary>Rows of the last successful request.</summary>
    public IReadOnlyList<ClientResultRow> LastRows { get; private set; } = [];

    /// <summary>Runs the request once (when not polling) and copies mapped rows into tags.</summary>
    public async Task<ClientResult> ExecuteOnceAsync(CancellationToken ct = default)
    {
        if (IsPolling) throw new InvalidOperationException("The client is polling; stop it to send a single request.");
        ClientResult result;
        try
        {
            _client ??= Plugin.CreateClient(Settings, new ClientContext(TrafficLog));
            result = await _client.ExecuteAsync(Request, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { result = ClientResult.Fail(ex.Message, TimeSpan.Zero); }
        Apply(result, hold: false);
        return result;
    }

    public void StartPolling()
    {
        if (IsPolling) return;
        _pollCts = new CancellationTokenSource();
        _pollTask = PollAsync(_pollCts.Token);
    }

    public async Task StopPollingAsync()
    {
        var cts = _pollCts;
        var task = _pollTask;
        _pollCts = null;
        if (cts == null) return;
        cts.Cancel();
        if (task != null) { try { await task; } catch (OperationCanceledException) { } }
        cts.Dispose();
    }

    private async Task PollAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var started = DateTime.UtcNow;
                ClientResult result;
                try
                {
                    _client ??= Plugin.CreateClient(Settings, new ClientContext(TrafficLog));
                    result = await _client.ExecuteAsync(Request, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) { result = ClientResult.Fail(ex.Message, TimeSpan.Zero); }
                Apply(result, hold: true);
                var wait = TimeSpan.FromMilliseconds(PollIntervalMs) - (DateTime.UtcNow - started);
                if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
                else await Task.Yield();
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            foreach (var t in _held) t.Release();
            _held.Clear();
            if (_client is { } c)
            {
                _client = null;
                try { await c.DisposeAsync(); } catch (Exception ex) { TrafficLog.Warn("", $"Disconnect: {ex.Message}"); }
            }
        }
    }

    private void Apply(ClientResult result, bool hold)
    {
        LastSuccess = result.Success;
        LastMessage = result.Message;
        LastElapsed = result.Elapsed;
        if (result.Success) { Successes++; LastRows = result.Rows; } else Failures++;
        if (!result.Success || Mappings.Count == 0) return;

        var byAddress = new Dictionary<string, ClientResultRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in result.Rows) byAddress.TryAdd(r.Address, r);
        var targets = new HashSet<SimTag>();
        foreach (var m in Mappings)
        {
            if (tags.Find(m.Target) is not { } tag) continue;
            targets.Add(tag);
            if (!byAddress.TryGetValue(m.Source, out var row) || tag.Binding is not { } binding) continue;
            try { binding.Write(row.Typed ?? row.Value); }
            catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or InvalidOperationException)
            {
                TrafficLog.Warn("", $"{m.Source} → {m.Target}: {ex.Message}");
            }
        }
        // While polling, mapped tags are held so their own simulation doesn't fight the polled values.
        if (!hold) return;
        foreach (var t in _held.Where(t => !targets.Contains(t)).ToList()) { t.Release(); _held.Remove(t); }
        foreach (var t in targets) if (_held.Add(t)) t.Hold();
    }

    internal void Tick() => Log.DrainFrom(TrafficLog);

    public async ValueTask DisposeAsync()
    {
        await StopPollingAsync();
        if (_client is { } c)
        {
            _client = null;
            try { await c.DisposeAsync(); } catch (Exception) { }
        }
    }
}
