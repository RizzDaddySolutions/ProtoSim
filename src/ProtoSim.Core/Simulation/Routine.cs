using System.Text.Json;
using ProtoSim.Core.Data;
using ProtoSim.Core.Diagnostics;
using ProtoSim.Core.Logic;
using ProtoSim.Core.Project;
using ProtoSim.Core.Protocols;

namespace ProtoSim.Core.Simulation;

/// <summary>A reusable client-side routine. Addresses may contain {parameter} references.</summary>
public sealed class RoutineTemplate
{
    public string Id { get; set; } = LogicBlock.NewId();
    public string Name { get; set; } = "Routine";
    public string PluginId { get; set; } = string.Empty;
    public JsonElement? Settings { get; set; }
    public string? ProgramId { get; set; }
    public int IntervalMs { get; set; } = 500;
    public List<LogicParameter> Parameters { get; set; } = [];
    public List<RoutinePoint> Points { get; set; } = [];
}

/// <summary>A named endpoint value available to a panel and a routine's logic.</summary>
public sealed class RoutinePoint
{
    public string Name { get; set; } = string.Empty;
    public string Address { get; set; } = string.Empty;
    public TagDataType DataType { get; set; }
    public WordOrder WordOrder { get; set; }
    public bool Input { get; set; }
    public bool Output { get; set; }
}

public sealed class RoutineInstance
{
    public string Id { get; set; } = LogicBlock.NewId();
    public string Name { get; set; } = "Instance";
    public string TemplateId { get; set; } = string.Empty;
    public Dictionary<string, string> Arguments { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>An isolated client and scan state for one routine instance. It never uses project tags or links.</summary>
public sealed class RoutineRunner : IAsyncDisposable, ITagDirectory
{
    private readonly IProtocolPlugin _plugin;
    private readonly IProtocolClient _client;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, PointState> _points = new(StringComparer.OrdinalIgnoreCase);
    private readonly CompiledProgram? _program;
    private bool _disposed;

    public RoutineRunner(RoutineTemplate template, RoutineInstance instance, IProtocolPlugin plugin, LogicProgram? program)
    {
        if (instance.TemplateId != template.Id) throw new ArgumentException("The instance belongs to a different routine.");
        if (plugin.Id != template.PluginId || !plugin.SupportsLinks || plugin.ClientSettingsType == null)
            throw new NotSupportedException("This routine's protocol does not support point reads.");
        if (template.ProgramId != null && (program == null || program.Id != template.ProgramId))
            throw new InvalidOperationException("The routine's logic program no longer exists.");
        if (template.IntervalMs is < 50 or > 3_600_000) throw new ArgumentOutOfRangeException(nameof(template), "Interval must be 50–3600000 ms.");
        _plugin = plugin;
        IntervalMs = template.IntervalMs;
        var definitions = new LogicProgram { Parameters = template.Parameters };
        var arguments = new LogicInstance { Arguments = new(instance.Arguments, StringComparer.OrdinalIgnoreCase) };
        var errors = new List<string>();
        var parameterNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in template.Parameters)
            if (string.IsNullOrWhiteSpace(parameter.Name) || !parameterNames.Add(parameter.Name)) errors.Add("Parameter names must be nonempty and unique.");
        var values = LogicBinding.Values(definitions, arguments, errors);
        var raw = LogicBinding.Raw(definitions, arguments);
        var addresses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var point in template.Points)
        {
            var unknown = new List<string>();
            var address = LogicBinding.Substitute(point.Address, values, unknown).Trim();
            if (unknown.Count > 0) errors.Add($"{point.Name}: unknown parameters {string.Join(", ", unknown)}.");
            var needed = new Queue<string>(LogicBinding.References(point.Address));
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (needed.TryDequeue(out var name))
            {
                if (!visited.Add(name) || !raw.TryGetValue(name, out var expression)) continue;
                if (values.TryGetValue(name, out var value) && value.Length == 0) errors.Add($"{point.Name}: parameter '{name}' has no value.");
                foreach (var reference in LogicBinding.References(expression)) needed.Enqueue(reference);
            }
            if (string.IsNullOrWhiteSpace(point.Name) || !point.Input && !point.Output) errors.Add("Every point needs a name and a direction.");
            if (address.Length == 0) errors.Add($"{point.Name}: address is empty.");
            if (!addresses.Add(address)) errors.Add($"Duplicate address '{address}'.");
            if (_points.ContainsKey(point.Name)) { errors.Add($"Duplicate point name '{point.Name}'."); continue; }
            var linkPoint = new LinkPoint(address, point.DataType, point.WordOrder);
            try
            {
                plugin.CreateLinkReads([linkPoint]);
                if (point.Input && !LinkPoints.CanWrite(plugin, linkPoint)) errors.Add($"{point.Name}: address cannot be written by this protocol.");
            }
            catch (Exception ex) when (ex is FormatException or ArgumentException or NotSupportedException) { errors.Add($"{point.Name}: {ex.Message}"); }
            _points.Add(point.Name, new PointState(point, linkPoint));
        }
        if (_points.Count == 0) errors.Add("Add at least one point.");
        if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
        if (program != null)
        {
            if (!program.Enabled) throw new InvalidOperationException("The attached logic diagram is disabled.");
            var logicArguments = new LogicInstance { ProgramId = program.Id, Arguments = new(values, StringComparer.OrdinalIgnoreCase) };
            var bound = LogicBinding.Bind(program, logicArguments, errors);
            foreach (var block in bound.Blocks.Where(b => b.Type is "TAG_IN" or "TAG_OUT"))
            {
                var reference = block.Param("Tag").Trim();
                if (!_points.TryGetValue(reference, out var point)) continue;
                if (point.Point.DataType == TagDataType.String) errors.Add($"{reference}: logic tag blocks do not support strings.");
                if (block.Type == "TAG_OUT" && !point.Definition.Input) errors.Add($"{reference}: logic can write only input points.");
            }
            if (errors.Count > 0) throw new InvalidOperationException(string.Join("\n", errors));
            _program = CompiledProgram.Compile(program, null, logicArguments);
            if (_program.Problems.Count > 0) { _program.Dispose(); throw new InvalidOperationException(string.Join("\n", _program.Problems)); }
            var check = LogicBinding.Check(program, logicArguments, this);
            if (!check.IsOk) { _program.Dispose(); throw new InvalidOperationException(check.Describe()); }
        }
        var settings = ProjectSerializer.FromElement(template.Settings, plugin.ClientSettingsType) ?? plugin.CreateClientSettings();
        _client = plugin.CreateClient(settings, new ClientContext(new TrafficLog()));
    }

    public int IntervalMs { get; }
    public IReadOnlyCollection<PointState> Points => _points.Values;
    public SimTag? Find(string reference) => _points.TryGetValue(reference.Trim(), out var point) ? point.Tag : null;

    /// <summary>Reads all values, scans the logic once, then sends logic writes to input points.</summary>
    public async Task ScanAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            foreach (var point in _points.Values)
            {
                try
                {
                    var reads = _plugin.CreateLinkReads([point.Point]);
                    if (reads.Count != 1 || reads[0].Points.Count != 1) throw new InvalidOperationException("Protocol returned an invalid point read plan.");
                    var read = reads[0];
                    var result = await _client.ExecuteAsync(read.Request, cancellationToken);
                    if (!result.Success) throw new InvalidOperationException(result.Message);
                    ClientResultRow? row = read.Row != null ? read.Row(result.Rows, 0)
                        : read.RowAddresses != null ? result.Rows.FirstOrDefault(r => string.Equals(r.Address, read.RowAddresses[0], StringComparison.OrdinalIgnoreCase))
                        : result.Rows.FirstOrDefault();
                    if (row == null) throw new InvalidOperationException("No value returned by endpoint.");
                    if (row.Error != null) throw new InvalidOperationException(row.Error);
                    var value = read.Value != null ? read.Value(0, row) : row.Typed ?? ClientValue.Parse(row.Value);
                    if (value == null) throw new InvalidOperationException("Endpoint returned no scalar value.");
                    point.Update(value);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException or InvalidOperationException or ArgumentException)
                {
                    point.SetError(ex.Message);
                }
            }
            if (_points.Values.Any(p => p.Error != null)) return;
            if (_program == null) return;
            _program.Scan(this, IntervalMs / 1000.0);
            var failures = _program.Snapshot.Blocks.Values.Where(b => b.Error != null).Select(b => b.Error!).ToList();
            if (failures.Count > 0) throw new InvalidOperationException(string.Join("; ", failures));
            foreach (var point in _points.Values)
                if (point.TakePending() is { } value) await WriteCoreAsync(point, value, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task WriteAsync(string name, string text, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_points.TryGetValue(name, out var point)) throw new ArgumentException($"No point named '{name}'.");
            if (!point.Definition.Input) throw new InvalidOperationException($"'{name}' is not an input.");
            await WriteCoreAsync(point, ValueConverter.Parse(text, point.Point.DataType), cancellationToken);
        }
        finally { _gate.Release(); }
    }

    private async Task WriteCoreAsync(PointState point, object value, CancellationToken ct)
    {
        try
        {
            var result = await _client.ExecuteAsync(_plugin.CreateLinkWrite(point.Point, value), ct);
            if (!result.Success) throw new InvalidOperationException(result.Message);
            point.SetWritten();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            point.SetWriteError(ex.Message);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_disposed) return;
            _program?.Dispose();
            await _client.DisposeAsync();
            _disposed = true;
        }
        finally { _gate.Release(); }
    }

    public sealed class PointState
    {
        private readonly PointBinding _binding;
        private string? _error = "Waiting for endpoint";
        private string? _writeError;
        internal PointState(RoutinePoint definition, LinkPoint point)
        {
            Definition = definition;
            Point = point;
            _binding = new PointBinding(point.DataType, definition.Input);
            Tag = new SimTag { Name = definition.Name, DataType = point.DataType, Binding = _binding };
        }
        public RoutinePoint Definition { get; }
        public LinkPoint Point { get; }
        internal SimTag Tag { get; }
        public string Value => _binding.Initialized ? ValueConverter.Format(_binding.Read()) : "—";
        public string? Error => Volatile.Read(ref _writeError) ?? Volatile.Read(ref _error);
        internal void Update(object value) { _binding.Update(value); Volatile.Write(ref _error, null); }
        internal void SetError(string error) => Volatile.Write(ref _error, error);
        internal void SetWriteError(string error) => Volatile.Write(ref _writeError, $"Write failed: {error}");
        internal void SetWritten() => Volatile.Write(ref _writeError, null);
        internal object? TakePending() => _binding.TakePending();
    }

    private sealed class PointBinding(TagDataType type, bool writable) : ITagBinding
    {
        private object _value = ValueConverter.Coerce(null, type);
        private object? _pending;
        public TagDataType DataType => type;
        public bool Initialized { get; private set; }
        public object Read() => Volatile.Read(ref _value);
        public void Write(object value)
        {
            if (!writable) throw new InvalidOperationException("Logic cannot write an output-only point.");
            _pending = ValueConverter.Coerce(value, type);
        }
        public void Update(object value) { Volatile.Write(ref _value, ValueConverter.Coerce(value, type)); Initialized = true; }
        public object? TakePending() { var pending = _pending; _pending = null; return pending; }
        public void Dispose() { }
    }
}
