using System.Diagnostics;

namespace ProtoSim.Core.Logic;

/// <summary>Live values of one block after a scan.</summary>
public sealed record BlockSnapshot(double[] Inputs, double[] Outputs, string? Error);

/// <summary>Live state of one program instance, read by the designer.</summary>
public sealed record ProgramSnapshot(long Scans, double LastScanMs, IReadOnlyDictionary<string, BlockSnapshot> Blocks, IReadOnlyList<string> Problems);

/// <summary>
/// A program compiled for execution for one instance: parameter references filled in, blocks in evaluation order,
/// wiring resolved.
/// </summary>
public sealed class CompiledProgram : IDisposable
{
    private readonly struct Source(int block, int port)
    {
        public readonly int Block = block;
        public readonly int Port = port;
    }

    private readonly BlockRuntime[] _order;
    private readonly Source?[][] _inputs;
    private readonly object _snapLock = new();
    private ProgramSnapshot _snapshot;
    private long _scans;
    private readonly Stopwatch _clock = new();
    private double _lastTime;

    private CompiledProgram(LogicProgram program, LogicInstance? instance, BlockRuntime[] order, Source?[][] inputs, IReadOnlyList<string> problems)
    {
        Program = program;
        Instance = instance;
        _order = order;
        _inputs = inputs;
        Problems = problems;
        _snapshot = new ProgramSnapshot(0, 0, new Dictionary<string, BlockSnapshot>(), problems);
    }

    /// <summary>The program as written, before its parameters were filled in.</summary>
    public LogicProgram Program { get; }

    /// <summary>The instance this was compiled for; null when compiled with parameter defaults.</summary>
    public LogicInstance? Instance { get; }

    /// <summary>Structural problems found while compiling (unknown block types, dangling wires, missing parameter values...).</summary>
    public IReadOnlyList<string> Problems { get; }

    public ProgramSnapshot Snapshot { get { lock (_snapLock) return _snapshot; } }

    /// <summary>
    /// Compiles a program for <paramref name="instance"/> (null: with parameter defaults). Blocks that also exist
    /// (same id and type) in <paramref name="previous"/> keep their state, so a running program can be edited without
    /// resetting timers and counters. Blocks are evaluated in data-flow order; blocks in a feedback loop see the
    /// previous scan's values.
    /// </summary>
    public static CompiledProgram Compile(LogicProgram program, CompiledProgram? previous = null, LogicInstance? instance = null)
    {
        var problems = new List<string>();
        var bound = LogicBinding.Bind(program, instance, problems);
        var old = previous?._order.ToDictionary(r => r.Block.Id, StringComparer.Ordinal) ?? [];
        var runtimes = new List<BlockRuntime>();
        foreach (var block in bound.Blocks)
        {
            var def = BlockLibrary.Find(block.Type);
            if (def == null)
            {
                problems.Add($"Unknown block type '{block.Type}'");
                continue;
            }
            runtimes.Add(BlockLibrary.Instantiate(def, block, old.GetValueOrDefault(block.Id)));
            old.Remove(block.Id);
        }
        foreach (var removed in old.Values) removed.Dispose();

        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < runtimes.Count; i++) index[runtimes[i].Block.Id] = i;

        // Resolve wires: each input has at most one source.
        var sources = runtimes.Select(r => new Source?[r.Def.Inputs.Count]).ToArray();
        foreach (var w in bound.Wires)
        {
            if (!index.TryGetValue(w.FromBlock, out var from) || !index.TryGetValue(w.ToBlock, out var to))
            {
                problems.Add("A wire connects to a block that no longer exists");
                continue;
            }
            int outPort = runtimes[from].Def.OutputIndex(w.FromPort);
            int inPort = runtimes[to].Def.InputIndex(w.ToPort);
            if (outPort < 0 || inPort < 0)
            {
                problems.Add($"Wire {w.FromPort} → {w.ToPort} uses a port that doesn't exist");
                continue;
            }
            sources[to][inPort] = new Source(from, outPort);
        }

        // Topological order (Kahn); whatever remains is part of a loop and runs in canvas order.
        var dependents = runtimes.Select(_ => new List<int>()).ToArray();
        var pending = new int[runtimes.Count];
        for (int to = 0; to < runtimes.Count; to++)
        {
            foreach (var s in sources[to].Where(s => s.HasValue).Select(s => s!.Value.Block).Distinct())
            {
                if (s == to) continue;
                dependents[s].Add(to);
                pending[to]++;
            }
        }
        var ready = new Queue<int>(Enumerable.Range(0, runtimes.Count).Where(i => pending[i] == 0));
        var order = new List<int>(runtimes.Count);
        while (ready.Count > 0)
        {
            int i = ready.Dequeue();
            order.Add(i);
            foreach (var d in dependents[i])
                if (--pending[d] == 0) ready.Enqueue(d);
        }
        order.AddRange(Enumerable.Range(0, runtimes.Count).Where(i => !order.Contains(i)));

        var map = new int[runtimes.Count];
        for (int k = 0; k < order.Count; k++) map[order[k]] = k;
        var ordered = order.Select(i => runtimes[i]).ToArray();
        var inputs = order.Select(i => sources[i].Select(s => s is { } v ? new Source(map[v.Block], v.Port) : (Source?)null).ToArray()).ToArray();
        return new CompiledProgram(program, instance, ordered, inputs, problems);
    }

    internal void Start()
    {
        foreach (var r in _order) r.Reset();
        _clock.Restart();
        _clockOffset = 0;
        _lastTime = 0;
    }

    /// <summary>Runs one scan. Public for testing.</summary>
    public void Scan(ITagDirectory tags, double? dtOverride = null)
    {
        var watch = Stopwatch.StartNew();
        double now = _clock.IsRunning ? _clockOffset + _clock.Elapsed.TotalSeconds : _lastTime + (dtOverride ?? 0);
        double dt = dtOverride ?? Math.Max(0, now - _lastTime);
        if (dtOverride is { } fixedDt) now = _lastTime + fixedDt;
        _lastTime = now;
        var ctx = new ScanContext { Tags = tags, Dt = dt, Time = now };

        for (int b = 0; b < _order.Length; b++)
        {
            var rt = _order[b];
            var srcs = _inputs[b];
            for (int i = 0; i < srcs.Length; i++)
            {
                if (srcs[i] is { } s) rt.In[i] = _order[s.Block].Out[s.Port];
                else
                {
                    var port = rt.Def.Inputs[i];
                    rt.In[i] = port.FallbackParam != null && double.TryParse(rt.Block.Param(port.FallbackParam, rt.Def.Parameters.First(p => p.Name == port.FallbackParam).Default),
                        System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : port.Default;
                }
            }
            try
            {
                rt.Execute(ctx);
                for (int o = 0; o < rt.Out.Length; o++)
                    if (!double.IsFinite(rt.Out[o])) rt.Out[o] = 0;
            }
            catch (Exception ex)
            {
                rt.Error = ex.Message;
            }
        }

        var blocks = new Dictionary<string, BlockSnapshot>(_order.Length, StringComparer.Ordinal);
        foreach (var rt in _order) blocks[rt.Block.Id] = new BlockSnapshot((double[])rt.In.Clone(), (double[])rt.Out.Clone(), rt.Error);
        long scans = Interlocked.Increment(ref _scans);
        lock (_snapLock) _snapshot = new ProgramSnapshot(scans, watch.Elapsed.TotalMilliseconds, blocks, Problems);
    }

    /// <summary>Continues the program clock of the version this one replaces (live edits keep time running).</summary>
    internal void AdoptClock(CompiledProgram previous)
    {
        if (previous._clock.IsRunning)
        {
            _clock.Restart();
            _clockOffset = previous._clockOffset + previous._clock.Elapsed.TotalSeconds;
        }
        _lastTime = previous._lastTime;
    }

    private double _clockOffset;

    /// <summary>Releases tag holds (Tag out blocks).</summary>
    public void Dispose()
    {
        foreach (var r in _order) r.Dispose();
    }
}

/// <summary>How the engine's scan cycle is keeping up.</summary>
/// <param name="Cycles">Scan cycles run since the engine started.</param>
/// <param name="Overruns">Cycles that took longer than the scan interval (the next cycle then started late).</param>
/// <param name="LastCycleMs">Time the last cycle took to scan every instance.</param>
/// <param name="MaxCycleMs">Longest cycle since the engine started.</param>
public sealed record EngineStatistics(long Cycles, long Overruns, double LastCycleMs, double MaxCycleMs, int ScanMs);

/// <summary>
/// Runs logic program instances on a fixed-rate scan cycle. Every cycle scans every enabled instance once, in order,
/// with the same time step (the scan interval), so timers, integrators and PID loops behave the same however busy the
/// computer is. Cycles are scheduled on an absolute timeline, so the rate doesn't drift; a cycle that runs long is
/// counted as an overrun and the next one starts straight away.
/// </summary>
public sealed class LogicEngine : IDisposable
{
    private readonly ITagDirectory _tags;
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _wake = new(false);
    private List<CompiledProgram> _units = [];
    private Thread? _thread;
    private volatile bool _stopping;
    private int _scanMs = LogicSetup.DefaultScanMs;
    private long _cycles, _overruns;
    private double _lastCycleMs, _maxCycleMs;

    public LogicEngine(ITagDirectory tags) => _tags = tags;

    public bool IsRunning => _thread != null;

    /// <summary>The fixed scan interval in milliseconds. Can be changed while running.</summary>
    public int ScanMs
    {
        get => Volatile.Read(ref _scanMs);
        set
        {
            Volatile.Write(ref _scanMs, LogicSetup.ClampScanMs(value));
            _wake.Set();
        }
    }

    /// <summary>Raised on the scan thread when a whole scan of an instance fails unexpectedly.</summary>
    public event Action<CompiledProgram, Exception>? ScanFailed;

    public EngineStatistics Statistics
    {
        get { lock (_gate) return new EngineStatistics(_cycles, _overruns, _lastCycleMs, _maxCycleMs, ScanMs); }
    }

    /// <summary>
    /// Sets what to run: each enabled instance of an enabled program. Pass copies (<see cref="LogicProgram.Clone"/>,
    /// <see cref="LogicInstance.Clone"/>): the engine keeps them. An instance that was already loaded with the same
    /// program keeps its block state (timers, counters, latches), so programs and instances can be edited while running.
    /// </summary>
    public void Load(IEnumerable<LogicProgram> programs, IEnumerable<LogicInstance> instances)
    {
        var byId = new Dictionary<string, LogicProgram>(StringComparer.Ordinal);
        foreach (var p in programs) byId.TryAdd(p.Id, p);
        lock (_gate)
        {
            var old = new Dictionary<string, CompiledProgram>(StringComparer.Ordinal);
            foreach (var u in _units) old.TryAdd(u.Instance?.Id ?? u.Program.Id, u);
            var next = new List<CompiledProgram>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var inst in instances)
            {
                if (!inst.Enabled || !seen.Add(inst.Id)) continue;
                if (!byId.TryGetValue(inst.ProgramId, out var program) || !program.Enabled) continue;
                var previous = old.GetValueOrDefault(inst.Id);
                if (previous != null && previous.Program.Id != program.Id) previous = null; // now runs another program: start fresh
                var compiled = CompiledProgram.Compile(program, previous, inst);
                if (previous != null)
                {
                    compiled.AdoptClock(previous);
                    old.Remove(inst.Id);
                }
                else if (IsRunning) compiled.Start();
                next.Add(compiled);
            }
            // Compile handed surviving block runtimes over; only instances that are gone get disposed.
            foreach (var gone in old.Values) gone.Dispose();
            _units = next;
        }
    }

    /// <summary>Live values of one instance, or null when it isn't loaded.</summary>
    public ProgramSnapshot? Snapshot(string instanceId)
    {
        lock (_gate) return _units.FirstOrDefault(u => (u.Instance?.Id ?? u.Program.Id) == instanceId)?.Snapshot;
    }

    public void Start()
    {
        if (_thread != null) return;
        lock (_gate)
        {
            foreach (var c in _units) c.Start();
            _cycles = _overruns = 0;
            _lastCycleMs = _maxCycleMs = 0;
        }
        _stopping = false;
        _wake.Reset();
        _thread = new Thread(Run) { IsBackground = true, Name = "ProtoSim logic", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public async Task StopAsync()
    {
        var thread = _thread;
        if (thread == null) return;
        _stopping = true;
        _wake.Set();
        await Task.Run(thread.Join).ConfigureAwait(false);
        _thread = null;
        lock (_gate)
        {
            // Fresh runtimes: Tag out holds are released and the next start begins from scratch.
            var units = _units;
            foreach (var c in units) c.Dispose();
            _units = units.Select(c => CompiledProgram.Compile(c.Program, null, c.Instance)).ToList();
        }
    }

    private void Run()
    {
        var clock = Stopwatch.StartNew();
        double next = 0; // ms on the clock when the next cycle is due
        while (!_stopping)
        {
            double wait = next - clock.Elapsed.TotalMilliseconds;
            if (wait > 0)
            {
                // Sleep most of the way, then yield for the last stretch so cycles start on time.
                if (wait > 2) _wake.Wait(TimeSpan.FromMilliseconds(wait - 1));
                else Thread.Yield();
                if (_wake.IsSet)
                {
                    _wake.Reset();
                    next = Math.Min(next, clock.Elapsed.TotalMilliseconds + ScanMs); // a shorter interval applies now
                }
                continue;
            }

            int scanMs = ScanMs;
            double started = clock.Elapsed.TotalMilliseconds;
            lock (_gate)
            {
                foreach (var c in _units)
                {
                    try { c.Scan(_tags, scanMs / 1000.0); }
                    catch (Exception ex) { ScanFailed?.Invoke(c, ex); }
                }
                double ended = clock.Elapsed.TotalMilliseconds;
                _cycles++;
                _lastCycleMs = ended - started;
                _maxCycleMs = Math.Max(_maxCycleMs, _lastCycleMs);
                next = Math.Max(next, started) + scanMs;
                if (ended > next)
                {
                    _overruns++;
                    next = ended;
                }
            }
        }
    }

    public void Dispose()
    {
        if (_thread is { } t)
        {
            _stopping = true;
            _wake.Set();
            t.Join();
            _thread = null;
        }
        lock (_gate)
        {
            foreach (var c in _units) c.Dispose();
            _units = [];
        }
        _wake.Dispose();
    }
}
