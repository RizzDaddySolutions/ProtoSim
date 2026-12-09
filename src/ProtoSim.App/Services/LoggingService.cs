using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using ProtoSim.App.Mvvm;
using ProtoSim.Core.Diagnostics;

namespace ProtoSim.App.Services;

public enum LogLevel
{
    Trace,
    Information,
    Warning,
    Error,
}

public enum LogRolloverRule
{
    Daily,
    FileSize,
    DailyOrFileSize,
}

public sealed class LoggingOptions
{
    public bool Enabled { get; set; } = true;
    public bool WriteToFile { get; set; } = true;
    public LogLevel MinimumLevel { get; set; } = LogLevel.Trace;
    public LogRolloverRule RolloverRule { get; set; } = LogRolloverRule.DailyOrFileSize;
    public int MaxFileSizeMB { get; set; } = 20;
    public int RetentionDays { get; set; } = 30;
    public int MaxFiles { get; set; } = 30;
    public string LogDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProtoSim", "Logs");

    public LoggingOptions Copy() => (LoggingOptions)MemberwiseClone();
}

/// <summary>Collects application traffic logs, feeds the global viewer, and maintains rolling JSONL files.</summary>
public sealed class LoggingService : IAsyncDisposable
{
    private sealed record QueuedEntry(string Source, TrafficEntry Entry);
    private sealed record PersistedEntry(DateTime Timestamp, string Level, TrafficDirection Direction, string Source, string Remote, string Summary, byte[]? Data);

    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProtoSim", "logging.json");
    private readonly object _optionsGate = new();
    private readonly Channel<QueuedEntry> _queue = Channel.CreateBounded<QueuedEntry>(new BoundedChannelOptions(20_000)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = false,
    });
    private readonly Task _worker;
    private LoggingOptions _options;
    private string? _lastError;
    private long _droppedEntries;
    private StreamWriter? _writer;
    private string? _activePath;
    private DateOnly? _activeDate;
    private long _activeLength;

    public LoggingService()
    {
        _options = LoadOptions();
        ViewerLog.MaxPending = 100_000;
        LoadHistory(_options);
        _worker = Task.Run(ProcessQueueAsync);
    }

    public TrafficLog ViewerLog { get; } = new();
    public LoggingOptions Options { get { lock (_optionsGate) return _options.Copy(); } }
    public string? LastError => Volatile.Read(ref _lastError);
    public long DroppedEntries => Interlocked.Read(ref _droppedEntries);

    public IDisposable Attach(TrafficLog source, Func<string> sourceName)
    {
        void OnEntry(TrafficEntry entry) => Submit(sourceName(), entry);
        source.EntryAdded += OnEntry;
        return new Registration(() => source.EntryAdded -= OnEntry);
    }

    public bool UpdateOptions(Action<LoggingOptions> update, out string? error)
    {
        lock (_optionsGate)
        {
            var next = _options.Copy();
            update(next);
            if (next.MaxFileSizeMB is < 1 or > 10240 || next.RetentionDays is < 1 or > 3650 || next.MaxFiles is < 1 or > 1000 ||
                string.IsNullOrWhiteSpace(next.LogDirectory))
            {
                error = "Choose a log directory, a file size from 1 to 10240 MB, retention from 1 to 3650 days, and 1 to 1000 files.";
                SetError(error);
                return false;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
                var temporary = SettingsPath + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(next, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temporary, SettingsPath, true);
                _options = next;
                error = null;
                SetError(null);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                error = $"Couldn't save logging settings: {ex.Message}";
                SetError(error);
                return false;
            }
        }
    }

    private LoggingOptions LoadOptions()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new LoggingOptions();
            var options = JsonSerializer.Deserialize<LoggingOptions>(File.ReadAllText(SettingsPath)) ?? new LoggingOptions();
            if (options.MaxFileSizeMB is < 1 or > 10240 || options.RetentionDays is < 1 or > 3650 || options.MaxFiles is < 1 or > 1000 ||
                string.IsNullOrWhiteSpace(options.LogDirectory))
                throw new InvalidDataException("Logging settings contain invalid limits or an empty log directory.");
            return options;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            SetError($"Couldn't load logging settings: {ex.Message}");
            return new LoggingOptions();
        }
    }

    private void Submit(string source, TrafficEntry entry)
    {
        var options = Options;
        if (!options.Enabled || LevelFor(entry.Direction) < options.MinimumLevel) return;
        if (!_queue.Writer.TryWrite(new QueuedEntry(source, entry))) Interlocked.Increment(ref _droppedEntries);
    }

    private async Task ProcessQueueAsync()
    {
        await foreach (var queued in _queue.Reader.ReadAllAsync())
        {
            string summary = $"[{queued.Source}] {queued.Entry.Summary}";
            ViewerLog.Add(queued.Entry with { Summary = summary });
            var options = Options;
            if (!options.WriteToFile)
            {
                await CloseWriterAsync().ConfigureAwait(false);
                continue;
            }
            try
            {
                await WriteEntryAsync(options, queued).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                SetError($"Log file write failed: {ex.Message}");
                await CloseWriterAsync().ConfigureAwait(false);
            }
        }
        await CloseWriterAsync().ConfigureAwait(false);
    }

    private async Task WriteEntryAsync(LoggingOptions options, QueuedEntry queued)
    {
        var timestamp = queued.Entry.Timestamp;
        var date = DateOnly.FromDateTime(timestamp);
        long maxBytes = (long)options.MaxFileSizeMB * 1024 * 1024;
        bool sizeRollover = options.RolloverRule is LogRolloverRule.FileSize or LogRolloverRule.DailyOrFileSize;
        bool dailyRollover = options.RolloverRule is LogRolloverRule.Daily or LogRolloverRule.DailyOrFileSize;
        string directory = Path.GetFullPath(options.LogDirectory);
        if (_writer == null || !string.Equals(Path.GetDirectoryName(_activePath), directory, StringComparison.OrdinalIgnoreCase) ||
            (dailyRollover && _activeDate != date) || (sizeRollover && _activeLength >= maxBytes))
        {
            await OpenWriterAsync(directory, date, options).ConfigureAwait(false);
        }

        var persisted = new PersistedEntry(timestamp, LevelFor(queued.Entry.Direction).ToString(), queued.Entry.Direction, queued.Source,
            queued.Entry.Remote, queued.Entry.Summary, queued.Entry.Data);
        string line = JsonSerializer.Serialize(persisted);
        await _writer!.WriteLineAsync(line).ConfigureAwait(false);
        await _writer.FlushAsync().ConfigureAwait(false);
        _activeLength += Encoding.UTF8.GetByteCount(line) + 1;
    }

    private async Task OpenWriterAsync(string directory, DateOnly date, LoggingOptions options)
    {
        await CloseWriterAsync().ConfigureAwait(false);
        Directory.CreateDirectory(directory);
        string prefix = $"protosim-{date:yyyyMMdd}-";
        var existing = Directory.GetFiles(directory, prefix + "*.jsonl")
            .Select(path => (Path: path, Sequence: ParseSequence(path, prefix)))
            .OrderBy(x => x.Sequence).ToList();
        bool sizeRollover = options.RolloverRule is LogRolloverRule.FileSize or LogRolloverRule.DailyOrFileSize;
        long maxBytes = (long)options.MaxFileSizeMB * 1024 * 1024;
        if (existing.Count > 0)
        {
            var latest = existing[^1];
            long length = new FileInfo(latest.Path).Length;
            if (!sizeRollover || length < maxBytes)
            {
                _activePath = latest.Path;
                _activeDate = date;
                _activeLength = length;
                _writer = new StreamWriter(new FileStream(_activePath, FileMode.Append, FileAccess.Write, FileShare.Read), new UTF8Encoding(false));
                Cleanup(options);
                return;
            }
        }

        int sequence = existing.Count == 0 ? 1 : existing[^1].Sequence + 1;
        _activePath = Path.Combine(directory, $"{prefix}{sequence:000}.jsonl");
        _activeDate = date;
        var stream = new FileStream(_activePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        _writer = new StreamWriter(stream, new UTF8Encoding(false));
        _activeLength = 0;
        Cleanup(options);
    }

    private void LoadHistory(LoggingOptions options)
    {
        string directory;
        try
        {
            directory = Path.GetFullPath(options.LogDirectory);
            if (!Directory.Exists(directory)) return;
            Cleanup(options);
            var expiry = DateTime.UtcNow.AddDays(-options.RetentionDays);
            var recent = new Queue<PersistedEntry>();
            foreach (var file in Directory.GetFiles(directory, "protosim-*.jsonl")
                         .Select(path => new FileInfo(path)).OrderBy(file => file.LastWriteTimeUtc))
            {
                if (file.LastWriteTimeUtc < expiry) continue;
                foreach (string line in File.ReadLines(file.FullName))
                {
                    PersistedEntry? entry;
                    try { entry = JsonSerializer.Deserialize<PersistedEntry>(line); }
                    catch (JsonException ex)
                    {
                        SetError($"Couldn't read a log entry from {file.Name}: {ex.Message}");
                        continue;
                    }
                    if (entry == null) continue;
                    if (recent.Count == 5000) recent.Dequeue();
                    recent.Enqueue(entry);
                }
            }
            foreach (var entry in recent)
                ViewerLog.Add(new TrafficEntry(entry.Timestamp, entry.Direction, entry.Remote,
                    $"[{entry.Source}] {entry.Summary}", entry.Data));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            SetError($"Couldn't load retained logs: {ex.Message}");
        }
    }

    private void Cleanup(LoggingOptions options)
    {
        string directory = Path.GetFullPath(options.LogDirectory);
        if (!Directory.Exists(directory)) return;
        var files = Directory.GetFiles(directory, "protosim-*.jsonl")
            .Select(path => new FileInfo(path)).OrderByDescending(file => file.LastWriteTimeUtc).ToList();
        var expiry = DateTime.UtcNow.AddDays(-options.RetentionDays);
        foreach (var file in files.Where(file => file.LastWriteTimeUtc < expiry && file.FullName != _activePath))
            file.Delete();
        files = Directory.GetFiles(directory, "protosim-*.jsonl")
            .Select(path => new FileInfo(path)).OrderByDescending(file => file.LastWriteTimeUtc).ToList();
        foreach (var file in files.Skip(options.MaxFiles).Where(file => file.FullName != _activePath))
            file.Delete();
    }

    private static int ParseSequence(string path, string prefix) =>
        int.TryParse(Path.GetFileNameWithoutExtension(path)[prefix.Length..], out int sequence) ? sequence : 0;

    private static LogLevel LevelFor(TrafficDirection direction) => direction switch
    {
        TrafficDirection.Error => LogLevel.Error,
        TrafficDirection.Warning => LogLevel.Warning,
        TrafficDirection.Info => LogLevel.Information,
        _ => LogLevel.Trace,
    };

    private async Task CloseWriterAsync()
    {
        var writer = _writer;
        _writer = null;
        _activePath = null;
        _activeDate = null;
        _activeLength = 0;
        if (writer != null) await writer.DisposeAsync().ConfigureAwait(false);
    }

    private void SetError(string? error) => Volatile.Write(ref _lastError, error);

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        await _worker.ConfigureAwait(false);
    }

    private sealed class Registration(Action dispose) : IDisposable
    {
        private Action? _dispose = dispose;
        public void Dispose() => Interlocked.Exchange(ref _dispose, null)?.Invoke();
    }
}
