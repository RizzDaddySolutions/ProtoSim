using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Xml.Linq;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Protocols;

namespace ProtoSim.Protocols.Iec61499;

/// <summary>Thrown when the runtime answers a command with a Reason.</summary>
internal sealed class Iec61499CommandException(string reason, string command) : Exception($"{command}: {reason}")
{
    public string Reason { get; } = reason;
}

/// <summary>
/// IEC 61499 management client: writes and watches FB pins on a runtime over its management port.
/// One TCP connection carries the requests one at a time; a runtime that closes it after each reply is reconnected.
/// </summary>
public sealed class Iec61499Client(Iec61499ClientSettings settings, ClientContext context) : IProtocolClient
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly HashSet<string> _watched = new(StringComparer.OrdinalIgnoreCase);
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private int _nextId;

    private ITrafficLog Log => context.Log;
    private string Remote => $"{settings.Host}:{settings.Port}";

    public bool IsConnected => _tcp?.Connected == true;

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try { await OpenAsync(cancellationToken); }
        finally { _lock.Release(); }
    }

    private async Task OpenAsync(CancellationToken ct)
    {
        Close();
        var tcp = new TcpClient { NoDelay = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.TimeoutMs);
        try
        {
            await tcp.ConnectAsync(settings.Host.Trim(), settings.Port, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            tcp.Dispose();
            throw new TimeoutException($"No connection to {Remote} within {settings.TimeoutMs} ms.");
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
        _tcp = tcp;
        _stream = tcp.GetStream();
        Log.Info(Remote, "Connected");
    }

    private void Close()
    {
        _stream?.Dispose();
        _tcp?.Dispose();
        _stream = null;
        _tcp = null;
    }

    public async Task DisconnectAsync()
    {
        await _lock.WaitAsync();
        try
        {
            if (_tcp != null) Log.Info(Remote, "Disconnected");
            Close();
        }
        finally { _lock.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync();
        _lock.Dispose();
    }

    /// <summary>Sends one command and returns the response element. Throws <see cref="Iec61499CommandException"/> on a Reason.</summary>
    private async Task<XElement> SendAsync(string destination, XElement request, CancellationToken ct)
    {
        var id = (++_nextId).ToString(CultureInfo.InvariantCulture);
        request.SetAttributeValue("ID", id);
        var xml = Iec61499Wire.ToXml(request);
        var frame = Iec61499Wire.EncodeRequest(destination, xml);

        for (int attempt = 0; ; attempt++)
        {
            bool reused = _stream != null;
            if (_stream == null) await OpenAsync(ct);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(settings.TimeoutMs);
            try
            {
                Log.Frame(TrafficDirection.Tx, Remote, frame, () => Iec61499Wire.Describe(frame, true));
                await _stream!.WriteAsync(frame, timeout.Token);
                string? reply;
                while (true)
                {
                    reply = await Iec61499Wire.ReadStringAsync(_stream, timeout.Token) ?? throw new EndOfStreamException();
                    var bytes = Iec61499Wire.EncodeString(reply);
                    Log.Frame(TrafficDirection.Rx, Remote, bytes, () => Iec61499Wire.Describe(bytes, false));
                    var response = Iec61499Wire.ParseXml(reply);
                    // Skip a late reply to an earlier request that timed out.
                    if (Iec61499Wire.Attr(response, "ID") is { } rid && rid != id) continue;
                    if (Iec61499Wire.Attr(response, "Reason") is { Length: > 0 } reason)
                        throw new Iec61499CommandException(reason, $"{Iec61499Wire.Attr(request, "Action")} {(destination.Length == 0 ? "device" : destination)}");
                    return response;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Close();
                throw new TimeoutException($"No response within {settings.TimeoutMs} ms.");
            }
            catch (Exception ex) when (ex is IOException or SocketException or EndOfStreamException or ObjectDisposedException)
            {
                Close();
                // The runtime may close the management connection after each reply: reconnect once and resend.
                if (!reused || attempt > 0) throw;
            }
            catch (FormatException)
            {
                Close();
                throw;
            }
        }
    }

    public async Task<ClientResult> ExecuteAsync(object request, CancellationToken cancellationToken = default)
    {
        var r = (Iec61499Request)request;
        var sw = Stopwatch.StartNew();
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return r.Operation switch
            {
                Iec61499Operation.Write => await WriteAsync(r, false, sw, cancellationToken),
                Iec61499Operation.TriggerEvent => await WriteAsync(r, true, sw, cancellationToken),
                Iec61499Operation.QueryFbs => await QueryAsync(r, sw, cancellationToken),
                Iec61499Operation.Raw => await RawAsync(r, sw, cancellationToken),
                _ => await ReadAsync(r, sw, cancellationToken),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error(Remote, $"{r.Operation} failed: {ex.Message}");
            return ClientResult.Fail(ex is SocketException ? $"Can't reach {Remote}: {ex.Message}" : ex.Message, sw.Elapsed);
        }
        finally
        {
            _lock.Release();
        }
    }

    private static List<Iec61499Address> Pins(Iec61499Request r)
    {
        var pins = ClientValue.SplitList(r.Pins).Select(Iec61499Address.Parse).ToList();
        if (pins.Count == 0) throw new FormatException("Enter at least one Resource.FB.Pin.");
        return pins;
    }

    private async Task<ClientResult> WriteAsync(Iec61499Request r, bool trigger, Stopwatch sw, CancellationToken ct)
    {
        var pins = Pins(r);
        var rows = new List<ClientResultRow>();
        foreach (var pin in pins)
        {
            var connection = new XElement("Connection",
                new XAttribute("Source", trigger ? "$e" : r.Value.Trim()),
                new XAttribute("Destination", pin.FbPin));
            if (!trigger && r.Force) connection.Add(new XAttribute("force", "true"));
            else if (!trigger && r.Unforce) connection.Add(new XAttribute("force", "false"));
            await SendAsync(pin.Resource, new XElement("Request", new XAttribute("Action", "WRITE"), connection), ct);
            rows.Add(new ClientResultRow(pin.Key, trigger ? "$e" : r.Value.Trim(), trigger ? "event" : r.Value.Trim()) { Typed = trigger ? null : Iec61499Literal.Parse(r.Value) });
        }
        return ClientResult.Ok(trigger ? $"Triggered {rows.Count} event(s)" : $"Wrote {rows.Count} pin(s)", rows, sw.Elapsed);
    }

    private async Task<ClientResult> ReadAsync(Iec61499Request r, Stopwatch sw, CancellationToken ct)
    {
        var pins = Pins(r);
        var problems = new List<string>();
        foreach (var pin in pins.Where(p => !_watched.Contains(p.Key)).DistinctBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                await SendAsync(pin.Resource, new XElement("Request", new XAttribute("Action", "CREATE"),
                    new XElement("Watch", new XAttribute("Source", pin.FbPin), new XAttribute("Destination", "0"))), ct);
                _watched.Add(pin.Key);
            }
            catch (Iec61499CommandException ex)
            {
                problems.Add($"{pin.Key}: {ex.Reason}");
            }
        }

        var values = new Dictionary<string, (string Value, bool Forced)>(StringComparer.OrdinalIgnoreCase);
        if (pins.Any(p => _watched.Contains(p.Key)))
        {
            var response = await SendAsync(string.Empty, new XElement("Request", new XAttribute("Action", "READ"), new XElement("Watches")), ct);
            foreach (var watches in Iec61499Wire.Children(response, "Watches"))
            foreach (var res in Iec61499Wire.Children(watches, "Resource"))
            foreach (var fb in Iec61499Wire.Children(res, "FB"))
            foreach (var port in Iec61499Wire.Children(fb, "Port"))
            {
                var data = Iec61499Wire.Children(port, "Data").LastOrDefault();
                if (data == null) continue;
                var key = $"{Iec61499Wire.Attr(res, "name")}.{Iec61499Wire.Attr(fb, "name")}.{Iec61499Wire.Attr(port, "name")}";
                values[key] = (Iec61499Wire.Attr(data, "value") ?? string.Empty, string.Equals(Iec61499Wire.Attr(data, "forced"), "true", StringComparison.OrdinalIgnoreCase));
            }
        }

        var rows = new List<ClientResultRow>();
        foreach (var pin in pins)
        {
            if (values.TryGetValue(pin.Key, out var v))
            {
                var typed = Iec61499Literal.Parse(v.Value);
                rows.Add(new ClientResultRow(pin.Key, v.Value, (Convert.ToString(typed, CultureInfo.InvariantCulture) ?? v.Value) + (v.Forced ? " (forced)" : "")) { Typed = typed });
            }
            else if (_watched.Remove(pin.Key))
            {
                // The runtime lost the watch (restart or redeploy): create it again next time.
                problems.Add($"{pin.Key}: no value");
            }
        }

        if (rows.Count == 0) return ClientResult.Fail(problems.Count > 0 ? string.Join("; ", problems) : "No values returned.", sw.Elapsed);
        var message = $"Read {rows.Count} of {pins.Count} pin(s)";
        if (problems.Count > 0) message += $" ({string.Join("; ", problems)})";
        return ClientResult.Ok(message, rows, sw.Elapsed);
    }

    private async Task<ClientResult> QueryAsync(Iec61499Request r, Stopwatch sw, CancellationToken ct)
    {
        var resource = r.Resource.Trim();
        var response = await SendAsync(resource, new XElement("Request", new XAttribute("Action", "QUERY"),
            new XElement("FB", new XAttribute("Name", "*"), new XAttribute("Type", "*"))), ct);
        var rows = response.Descendants()
            .Where(e => e.Name.LocalName.Equals("FB", StringComparison.OrdinalIgnoreCase))
            .Select(e => (Name: Iec61499Wire.Attr(e, "name") ?? string.Empty, Type: Iec61499Wire.Attr(e, "type") ?? string.Empty))
            .Select(x => new ClientResultRow(resource.Length == 0 ? x.Name : $"{resource}.{x.Name}", x.Type, x.Type) { Typed = x.Type })
            .ToList();
        return ClientResult.Ok($"{rows.Count} {(resource.Length == 0 ? "resource(s)" : "FB instance(s)")}", rows, sw.Elapsed);
    }

    private async Task<ClientResult> RawAsync(Iec61499Request r, Stopwatch sw, CancellationToken ct)
    {
        var request = Iec61499Wire.ParseXml(r.Xml);
        try
        {
            var response = await SendAsync(r.Resource.Trim(), request, ct);
            var text = Iec61499Wire.ToXml(response);
            return ClientResult.Ok("OK", [new ClientResultRow("Response", text, text) { Typed = text }], sw.Elapsed);
        }
        catch (Iec61499CommandException ex)
        {
            return ClientResult.Fail(ex.Message, sw.Elapsed);
        }
    }
}
