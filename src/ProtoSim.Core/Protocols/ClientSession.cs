using System.Collections.ObjectModel;
using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Project;

namespace ProtoSim.Core.Protocols;

public sealed class ClientTagDocument
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Tag";
    public string Address { get; set; } = string.Empty;
    public TagDataType DataType { get; set; } = TagDataType.Float32;
    public WordOrder WordOrder { get; set; }
    public bool Writable { get; set; }
}

public sealed class ClientTag : ObservableObject
{
    private string _name;
    private string _address;
    private TagDataType _dataType;
    private WordOrder _wordOrder;
    private bool _writable;
    private bool? _remoteWritable;
    private object? _value;
    private string? _error = "Not read yet";
    private readonly object _writeGate = new();
    private object? _pending;
    private long _writeVersion;
    private long _completedVersion;

    public ClientTag(ClientTagDocument doc)
    {
        Id = doc.Id;
        _name = doc.Name;
        _address = doc.Address;
        _dataType = doc.DataType;
        _wordOrder = doc.WordOrder;
        _writable = doc.Writable;
    }

    public string Id { get; }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string Address { get => _address; set { if (SetProperty(ref _address, value.Trim())) Invalidate(); } }
    public TagDataType DataType { get => _dataType; set { if (SetProperty(ref _dataType, value)) Invalidate(); } }
    public WordOrder WordOrder { get => _wordOrder; set { if (SetProperty(ref _wordOrder, value)) Invalidate(); } }
    public bool Writable => (_remoteWritable ?? _writable) && (!CanConfigureWriteAccess || _writable);
    public bool DeclaredWritable
    {
        get => _writable;
        set { if (SetProperty(ref _writable, value)) { OnPropertyChanged(nameof(Writable)); OnPropertyChanged(nameof(CanWrite)); } }
    }
    public bool CanConfigureWriteAccess { get; internal set; } = true;
    public object? Value => _value;
    public string ValueText => _value == null ? string.Empty : ValueConverter.Format(_value);
    public string? Error { get => _error; private set { if (SetProperty(ref _error, value)) { OnPropertyChanged(nameof(HasError)); OnPropertyChanged(nameof(CanWrite)); } } }
    public bool HasError => Error != null;
    public bool CanWrite => Writable && !HasError;
    public bool WritePending { get { lock (_writeGate) return _writeVersion != _completedVersion; } }
    public LinkPoint Point => new(Address, DataType, WordOrder);

    internal void Invalidate()
    {
        _value = null;
        _remoteWritable = null;
        lock (_writeGate) _completedVersion = _writeVersion;
        Error = "Not read yet";
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(ValueText));
        OnPropertyChanged(nameof(Writable));
        OnPropertyChanged(nameof(CanWrite));
    }

    public void RequestWrite(object value)
    {
        if (!CanWrite) throw new InvalidOperationException(Error ?? "The remote tag is read-only.");
        var converted = ValueConverter.Coerce(value, DataType);
        lock (_writeGate) { _pending = converted; _writeVersion++; }
    }

    internal (long Version, object? Value) PendingWrite { get { lock (_writeGate) return (_writeVersion, _pending); } }
    internal void CompleteWrite(long version) { lock (_writeGate) _completedVersion = version; }
    public void SetState(object? value, string? error, bool writable)
    {
        _value = value;
        _remoteWritable = writable;
        OnPropertyChanged(nameof(Writable));
        Error = error;
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(ValueText));
        OnPropertyChanged(nameof(CanWrite));
    }
    internal void Fail(string error) => SetState(_value, error, Writable);
    public ClientTagDocument ToDocument() => new() { Id = Id, Name = Name, Address = Address, DataType = DataType, WordOrder = WordOrder, Writable = DeclaredWritable };
}

/// <summary>A protocol client with an independently configured, polled table of remote tags.</summary>
public sealed class ClientSession : ObservableObject, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IProtocolClient? _client;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string _name;
    private string _group = string.Empty;
    private bool _running;
    private string? _error;
    private int _pollIntervalMs = 1000;

    public ClientSession(IProtocolPlugin plugin, string id, string name, object settings)
    {
        if (!plugin.SupportsClient) throw new NotSupportedException($"{plugin.DisplayName} has no client.");
        Plugin = plugin;
        Id = id;
        _name = name;
        Settings = settings;
    }

    public IProtocolPlugin Plugin { get; }
    public string Id { get; }
    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string Group { get => _group; set => SetProperty(ref _group, value ?? string.Empty); }
    public object Settings { get; }
    public string Endpoint => Plugin.DescribeClient(Settings);
    public ObservableCollection<ClientTag> Tags { get; } = [];
    public TrafficLog TrafficLog { get; } = new();
    public bool AutoStart { get; set; }
    public int PollIntervalMs { get => _pollIntervalMs; set => _pollIntervalMs = Math.Clamp(value, 50, 3_600_000); }
    public bool IsRunning { get => _running; private set => SetProperty(ref _running, value); }
    public string? Error { get => _error; private set => SetProperty(ref _error, value); }
    private IProtocolClient Client => _client ??= Plugin.CreateClient(Settings, new ClientContext(TrafficLog));
    public bool SupportsBrowsing => Client is IProtocolTagBrowser;

    public void ApplyRemote(bool running, string? error)
    {
        IsRunning = running;
        Error = error;
    }

    public ClientTag AddTag(ClientTagDocument doc)
    {
        if (Tags.Any(t => t.Id == doc.Id)) throw new ArgumentException("Duplicate client tag ID.");
        var tag = new ClientTag(doc) { CanConfigureWriteAccess = Client is not IProtocolTagAccess };
        Tags.Add(tag);
        return tag;
    }

    public async Task<IReadOnlyList<BrowsedTag>> BrowseAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (Client is not IProtocolTagBrowser browser) throw new NotSupportedException("This protocol does not support browsing. Enter a remote address and read it to validate it.");
            var tags = await browser.BrowseTagsAsync(ct);
            Error = null;
            return tags;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error = ex.Message;
            TrafficLog.Error(Endpoint, $"Browse: {ex.Message}");
            throw;
        }
        finally { _gate.Release(); }
    }

    public void Start()
    {
        if (_loop != null) return;
        _cts = new CancellationTokenSource();
        IsRunning = true;
        _loop = RunAsync(_cts.Token);
    }

    private async Task RunAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await ReadAsync(ct);
                await Task.Delay(PollIntervalMs, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { Error = ex.Message; TrafficLog.Error(Endpoint, ex.Message); }
        finally { IsRunning = false; }
    }

    public void QueueWrite(ClientTag tag, object value)
    {
        if (!Tags.Contains(tag)) throw new ArgumentException("The tag does not belong to this client.");
        tag.RequestWrite(value);
        if (!IsRunning) FlushWrite();
    }

    private async void FlushWrite()
    {
        try { await ReadAsync(); }
        catch (Exception ex) { Error = ex.Message; TrafficLog.Error(Endpoint, $"Write: {ex.Message}"); }
    }

    public async Task ReadAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            foreach (var tag in Tags.ToArray())
            {
                var point = tag.Point;
                try
                {
                    if (!Plugin.SupportsLinks) throw new NotSupportedException($"{Plugin.DisplayName} does not support individual tag reads.");
                    if (tag.Address.Length == 0) throw new FormatException("Enter a remote tag address.");
                    if (tag.WritePending)
                    {
                        var pending = tag.PendingWrite;
                        try
                        {
                            if (!tag.Writable || (Client is IProtocolTagAccess writeAccess && !await writeAccess.IsTagWritableAsync(point, ct)))
                                throw new InvalidOperationException("The remote tag is read-only.");
                            if (tag.Point != point || !Tags.Contains(tag)) continue;
                            var result = await Client.ExecuteAsync(Plugin.CreateLinkWrite(point, pending.Value!), ct);
                            if (!result.Success) throw new InvalidOperationException(result.Message);
                        }
                        finally { tag.CompleteWrite(pending.Version); }
                    }
                    object? value = null;
                    bool found = false;
                    foreach (var read in Plugin.CreateLinkReads([point]))
                    {
                        var result = await Client.ExecuteAsync(read.Request, ct);
                        if (!result.Success) throw new InvalidOperationException(result.Message);
                        for (int k = 0; k < read.Points.Count; k++)
                        {
                            var row = read.Row != null ? read.Row(result.Rows, k)
                                : read.RowAddresses != null ? result.Rows.FirstOrDefault(r => string.Equals(r.Address, read.RowAddresses[k], StringComparison.OrdinalIgnoreCase))
                                : k < result.Rows.Count ? result.Rows[k] : null;
                            if (row == null) throw new InvalidOperationException("No value returned for the remote address.");
                            value = read.Value != null ? read.Value(k, row) : row.Typed ?? ClientValue.Parse(row.Value);
                            if (value == null) throw new InvalidOperationException($"{row.Raw}: {row.Value}");
                            value = ValueConverter.Coerce(value, point.DataType);
                            found = true;
                        }
                    }
                    if (!found) throw new InvalidOperationException("No read request was generated for the remote address.");
                    bool writable = LinkPoints.CanWrite(Plugin, point);
                    if (writable && Client is IProtocolTagAccess access) writable = await access.IsTagWritableAsync(point, ct);
                    else writable &= tag.DeclaredWritable;
                    if (tag.Point != point || !Tags.Contains(tag)) continue;
                    tag.SetState(value, null, writable);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    if (tag.Point == point && Tags.Contains(tag)) tag.Fail(ex.Message);
                    TrafficLog.Warn(Endpoint, $"{point.Address}: {ex.Message}");
                }
            }
            Error = Tags.FirstOrDefault(t => t.HasError)?.Error;
        }
        finally { _gate.Release(); }
    }

    public async Task StopAsync()
    {
        var cts = _cts;
        if (cts != null)
        {
            cts.Cancel();
            if (_loop != null) await _loop;
            _loop = null;
            _cts = null;
            cts.Dispose();
        }
        await _gate.WaitAsync();
        try
        {
            if (_client != null) { await _client.DisposeAsync(); _client = null; }
            IsRunning = false;
        }
        finally { _gate.Release(); }
    }

    public async Task ResetConnectionAsync()
    {
        await StopAsync();
        foreach (var tag in Tags) tag.Invalidate();
        Error = null;
    }

    public ClientDocument ToDocument() => new()
    {
        Id = Id, PluginId = Plugin.Id, Name = Name, Group = Group, Settings = ProjectSerializer.ToElement(Settings),
        PollIntervalMs = PollIntervalMs, AutoPoll = AutoStart, Tags = Tags.Select(t => t.ToDocument()).ToList(),
    };

    public async ValueTask DisposeAsync() => await StopAsync();
}
