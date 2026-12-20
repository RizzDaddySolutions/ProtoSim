using System.Diagnostics;
using System.Globalization;
using ProtoSim.Core.Data;
using ProtoSim.Core.Protocols;
using ProtoSim.Core.Simulation;
using ProtoSim.Protocols.Modicon.Plc;
using ProtoSim.Protocols.Modicon.Umas;
using ProtoSim.Protocols.ModbusTcp;

namespace ProtoSim.Protocols.Modicon;

/// <summary>
/// The memory and program of an emulated M580. %MW are the Modbus holding registers and %M the coils (function codes 2
/// and 4 read the same tables, as on the PLC); unlocated variables live in the program's own memory and are reached
/// through tags or UMAS. The program scans while the device runs.
/// </summary>
public sealed class M580DataModel : IDeviceDataModel, IPlcProgramHost, IDisposable
{
    private readonly M580Settings _settings;
    private readonly List<string> _loadWarnings = [];
    private PlcRuntime _runtime;
    private long _programVersion;
    private bool _hasProgram;

    // Run state, guarded by Sync.
    private bool _online;
    private bool _run;
    private bool _halted;
    private string? _error;
    private long _cycles;
    private double _lastScanMs, _maxScanMs, _minScanMs = double.MaxValue;
    private bool _pendingStart;
    private bool _pendingCold;

    private Thread? _thread;
    private CancellationTokenSource? _cts;

    public M580DataModel(M580Settings settings)
    {
        _settings = settings;
        Modbus = new ModbusDataModel(settings, aliasInputs: true);
        Areas = [new PlcArea(Modbus.HoldingRegisters, "%MW (words)", "MW", "%MW"), new PlcArea(Modbus.Coils, "%M (bits)", "M", "%M")];
        Umas = new UmasServer(this);
        Modbus.CustomFunction = pdu => _settings.UmasEnabled && pdu.Length > 0 && pdu[0] == ModbusFrameFormatter.UmasFunctionCode ? Umas.Process(pdu) : null;

        _runtime = new PlcRuntime(new PlcProjectSource(), Modbus);
        var xml = string.Empty;
        try { xml = settings.ReadProgramXml(); }
        catch (Exception ex) when (ex is FormatException or InvalidDataException) { _loadWarnings.Add($"The saved program couldn't be read: {ex.Message}"); }
        if (xml.Length > 0)
        {
            try
            {
                var source = XefImporter.Parse(xml);
                lock (Sync)
                {
                    _runtime = new PlcRuntime(source, Modbus);
                    _runtime.ApplyInitialValues();
                    _runtime.MarkStart(cold: true);
                }
                _hasProgram = true;
                _programVersion = 1;
            }
            catch (FormatException ex)
            {
                _loadWarnings.Add($"The saved program couldn't be loaded: {ex.Message}");
            }
        }
    }

    internal ModbusDataModel Modbus { get; }
    internal object Sync => Modbus.Sync;
    internal M580Settings Settings => _settings;
    internal UmasServer Umas { get; }

    /// <summary>The compiled program. Read under <see cref="Sync"/>; replaced by an import.</summary>
    internal PlcRuntime Runtime => _runtime;

    internal long ProgramVersion => Volatile.Read(ref _programVersion);

    public IReadOnlyList<IDataArea> Areas { get; }

    // ---- Tags ----

    public ITagBinding Bind(string address, TagDataType type, WordOrder order)
    {
        var path = Normalize(address);
        lock (Sync)
        {
            if (!_runtime.TryResolve(path, out _, out var t))
                throw new FormatException($"'{address}' isn't a variable of the program or an address. Use a variable name (Pump1.Speed, Levels[3]) or %MW100, %M10, %MD20, %MF30, %MW5.3.");
            if (t is not ElementaryType)
                throw new FormatException($"'{address}' is a {t.Name}; choose one of its members or elements.");
        }
        return new M580TagBinding(this, path, type);
    }

    /// <summary>Accepts Modbus-style addresses too (HR:100, 400101, CO:5) and turns them into %MW/%M.</summary>
    internal static string Normalize(string address)
    {
        var a = address.Trim();
        if (a.StartsWith('%') || a.Length == 0) return a;
        if (ModbusStyle.IsMatch(a) && ModbusAddress.TryParse(a, out var m, out _))
        {
            return m.Area switch
            {
                ModbusAreaKind.Coils or ModbusAreaKind.DiscreteInputs => $"%M{m.Index}",
                _ => m.Bit >= 0 ? $"%MW{m.Index}.{m.Bit}" : $"%MW{m.Index}",
            };
        }
        return a;
    }

    private static readonly System.Text.RegularExpressions.Regex ModbusStyle =
        new(@"^((HR|IR|CO|DI)\s*:\s*\d+(\.\d+)?|\d{5,6})$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static TagDataType TagTypeFor(ElementaryType t) => t.Kind switch
    {
        ElemKind.Bool or ElemKind.EBool => TagDataType.Bool,
        ElemKind.SInt or ElemKind.Int => TagDataType.Int16,
        ElemKind.Byte or ElemKind.USInt or ElemKind.UInt or ElemKind.Word => TagDataType.UInt16,
        ElemKind.DInt or ElemKind.Time => TagDataType.Int32,
        ElemKind.UDInt or ElemKind.DWord or ElemKind.Date or ElemKind.Tod => TagDataType.UInt32,
        ElemKind.LInt or ElemKind.Dt => TagDataType.Int64,
        ElemKind.ULInt or ElemKind.LWord => TagDataType.UInt64,
        ElemKind.Real => TagDataType.Float32,
        ElemKind.LReal => TagDataType.Float64,
        _ => TagDataType.String,
    };

    // ---- Program tab ----

    public IReadOnlyList<string> ProgramFileTypes => XefImporter.FileTypes;
    public string ProgramFileDescription => "Control Expert export";

    public PlcProgramStatus GetStatus()
    {
        lock (Sync)
        {
            var state = !_hasProgram ? PlcRunState.NoProgram
                : !_online ? PlcRunState.Offline
                : _halted ? PlcRunState.Halted
                : _run ? PlcRunState.Running : PlcRunState.Stopped;
            return new PlcProgramStatus
            {
                State = state,
                ProjectName = _hasProgram ? _runtime.Source.ProjectName : string.Empty,
                FileName = _settings.ProgramFileName,
                ImportedUtc = _settings.ProgramImportedUtc,
                Error = _error,
                Cycles = _cycles,
                LastScanMs = Math.Round(_lastScanMs, 3),
                MaxScanMs = Math.Round(_maxScanMs, 3),
                PeriodMs = _settings.MastPeriodMs,
                VariableCount = _runtime.Globals.Count,
                Sections = _runtime.Sections.Select(s => new PlcSectionInfo(s.Source.IsSubroutine ? "SR" : s.Source.Task, s.Source.Name, s.Source.Language, s.Runs, s.Status)).ToList(),
                Warnings = [.. _loadWarnings, .. _runtime.Warnings],
                ProgramVersion = _programVersion,
            };
        }
    }

    public string? GetSectionSource(string name)
    {
        lock (Sync)
        {
            var s = _runtime.Source.Sections.FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (s != null) return s.Source;
            var dfb = _runtime.Source.Dfbs.SelectMany(d => d.Sections).FirstOrDefault(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            return dfb?.Source;
        }
    }

    public PlcImportResult ImportProgram(string fileName, byte[] content)
    {
        var source = XefImporter.Load(fileName, content, out var xml);
        PlcRuntime runtime;
        lock (Sync)
        {
            runtime = new PlcRuntime(source, Modbus) { WatchdogMs = _settings.WatchdogMs };
            _runtime = runtime;
            _hasProgram = true;
            _halted = false;
            _error = null;
            _loadWarnings.Clear();
            ResetStatistics();
            runtime.ApplyInitialValues();
            runtime.MarkStart(cold: true);
            Interlocked.Increment(ref _programVersion);
        }
        _settings.WriteProgramXml(xml);
        _settings.ProgramFileName = Path.GetFileName(fileName);
        _settings.ProgramImportedUtc = DateTime.UtcNow;
        _settings.UserApplicationName = source.ProjectName;

        var tags = new List<SimTag>();
        IReadOnlyList<VarLeaf> leaves;
        bool truncated;
        lock (Sync) leaves = runtime.EnumerateLeaves(out truncated);
        foreach (var leaf in leaves)
        {
            bool locatedWhole = leaf.Root.Address != null && leaf.Path.Equals(leaf.Root.Name, StringComparison.OrdinalIgnoreCase);
            var description = leaf.Root.Address != null ? $"{leaf.Root.Address} · {leaf.Type.Name}" : leaf.Type.Name;
            if (leaf.Root.Comment.Length > 0) description += " · " + leaf.Root.Comment;
            tags.Add(new SimTag
            {
                Name = leaf.Path,
                // A whole located variable keeps its address (%MW100); everything else is reached by name.
                Address = locatedWhole ? leaf.Root.Address!.ToUpperInvariant() : leaf.Path,
                DataType = TagTypeFor(leaf.Type),
                Description = description,
                Simulation = new SimulationSettings { Enabled = false, Kind = SimulationKind.None },
                Writable = true,
            });
        }
        var warnings = runtime.Warnings.ToList();
        if (truncated) warnings.Add($"The program has more than {PlcRuntime.MaxLeaves:N0} variable elements; only the first {PlcRuntime.MaxLeaves:N0} became tags. All of them still run and are reachable over UMAS.");
        int runs = runtime.Sections.Count(s => s.Runs && !s.Source.IsSubroutine);
        string summary = string.Create(CultureInfo.InvariantCulture,
            $"Imported {source.ProjectName}: {runtime.Globals.Count} variables, {runtime.Sections.Count} sections ({runs} run), {tags.Count} tags.");
        return new PlcImportResult(tags, warnings, summary);
    }

    public void Run()
    {
        lock (Sync)
        {
            if (!_hasProgram) return;
            if (_halted) { _halted = false; _error = null; }
            if (!_run) _pendingStart = true;
            _run = true;
        }
    }

    public void Stop()
    {
        lock (Sync) _run = false;
    }

    public void ColdStart()
    {
        lock (Sync)
        {
            _runtime.ApplyInitialValues();
            _runtime.MarkStart(cold: true);
            _halted = false;
            _error = null;
            ResetStatistics();
            _pendingCold = true;
        }
    }

    internal bool IsRunning { get { lock (Sync) return _online && _run && !_halted; } }

    private void ResetStatistics()
    {
        _cycles = 0;
        _lastScanMs = 0;
        _maxScanMs = 0;
        _minScanMs = double.MaxValue;
    }

    // ---- Scan (while the device runs) ----

    internal void GoOnline()
    {
        lock (Sync)
        {
            if (_online) return;
            _online = true;
            _runtime.WatchdogMs = _settings.WatchdogMs;
            if (_settings.ColdStartOnStart && _hasProgram)
            {
                _runtime.ApplyInitialValues();
                ResetStatistics();
            }
            _runtime.MarkStart(cold: _settings.ColdStartOnStart);
            _run = _hasProgram && _settings.RunOnStart;
            _halted = false;
            _error = null;
        }
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _thread = new Thread(() => ScanLoop(token)) { IsBackground = true, Name = "M580 scan", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    internal void GoOffline()
    {
        _cts?.Cancel();
        _thread?.Join(2000);
        _thread = null;
        _cts?.Dispose();
        _cts = null;
        lock (Sync) _online = false;
    }

    private void ScanLoop(CancellationToken token)
    {
        var sw = Stopwatch.StartNew();
        double nextMast = 0, nextFast = 0;
        while (!token.IsCancellationRequested)
        {
            double now = sw.Elapsed.TotalMilliseconds;
            int mastPeriod = Math.Max(0, _settings.MastPeriodMs);
            int fastPeriod = Math.Max(1, _settings.FastPeriodMs);
            bool ran = false;
            if (now >= nextFast)
            {
                RunCycle("FAST", fastPeriod);
                nextFast = Math.Max(nextFast + fastPeriod, now);
            }
            if (now >= nextMast)
            {
                RunCycle("MAST", mastPeriod);
                ran = true;
                nextMast = mastPeriod == 0 ? sw.Elapsed.TotalMilliseconds + 1 : Math.Max(nextMast + mastPeriod, now);
            }
            double wait = Math.Min(nextMast, HasFast ? nextFast : double.MaxValue) - sw.Elapsed.TotalMilliseconds;
            if (wait >= 1) token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(Math.Min(wait, 100)));
            else if (!ran) Thread.Yield();
        }
    }

    private bool HasFast { get { lock (Sync) return _runtime.HasTask("FAST"); } }

    private void RunCycle(string task, int period)
    {
        lock (Sync)
        {
            if (!_run || _halted || !_hasProgram) return;
            if (task == "FAST" && !_runtime.HasTask("FAST")) return;
            if (task == "MAST" && (_pendingStart || _pendingCold))
            {
                _runtime.MarkStart(cold: _pendingCold);
                _pendingStart = _pendingCold = false;
            }
            long t0 = Stopwatch.GetTimestamp();
            try
            {
                _runtime.RunTask(task, period);
            }
            catch (PlcHaltException ex)
            {
                _halted = true;
                _error = ex.Message;
                return;
            }
            if (task != "MAST") return;
            double ms = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            _cycles++;
            _lastScanMs = ms;
            _maxScanMs = Math.Max(_maxScanMs, ms);
            _minScanMs = Math.Min(_minScanMs, ms);
            _runtime.AfterMast(ms, _maxScanMs, _minScanMs);
        }
    }

    public void Dispose() => GoOffline();

    // ---- Data tab areas ----

    private sealed class PlcArea(ModbusDataArea inner, string name, string shortName, string prefix) : IDataArea
    {
        public string Name => name;
        public string ShortName => shortName;
        public DataElementKind Kind => inner.Kind;
        public int Count => inner.Count;
        public bool IsRemoteWritable => true;
        public ushort Read(int index) => inner.Read(index);
        public void Write(int index, ushort value) => inner.Write(index, value);
        public string FormatAddress(int index) => prefix + index.ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>A tag bound to a program variable or a direct address; re-resolved when a new program is imported.</summary>
internal sealed class M580TagBinding : ITagBinding
{
    private readonly M580DataModel _model;
    private readonly string _path;
    private readonly RemoteWriteFlag _writable;
    private long _version = -1;
    private Loc _loc;
    private ElementaryType? _type;

    public M580TagBinding(M580DataModel model, string path, TagDataType type)
    {
        _model = model;
        _path = path;
        DataType = type;
        lock (model.Sync) Resolve();
        // Only %MW and %M can be protected against Modbus writes; other memory is reached through UMAS or tags.
        var loc = _loc;
        var t = _type;
        _writable = new RemoteWriteFlag(delta =>
        {
            if (t == null) return;
            if (loc.Space is CoilBitSpace) model.Modbus.Coils.ChangeProtection(loc.Addr, 1, delta);
            else if (loc.Space is WordAreaByteSpace) model.Modbus.HoldingRegisters.ChangeProtection(loc.Addr / 2, Math.Max(1, (t.Size + (loc.Addr & 1) + 1) / 2), delta);
        });
    }

    public TagDataType DataType { get; }

    public bool RemoteWritable { get => _writable.Writable; set => _writable.Writable = value; }

    public void Dispose() => _writable.Release();

    private void Resolve()
    {
        long v = _model.ProgramVersion;
        if (v == _version && _type != null) return;
        _version = v;
        if (_model.Runtime.TryResolve(_path, out var loc, out var t) && t is ElementaryType et)
        {
            _loc = loc;
            _type = et;
        }
        else
        {
            _type = null;
        }
    }

    public object Read()
    {
        Val v;
        lock (_model.Sync)
        {
            Resolve();
            if (_type == null) throw new InvalidOperationException($"'{_path}' isn't in the program any more.");
            v = Mem.Read(_loc, _type);
        }
        object raw = v.K switch { VK.Bool => v.AsBool, VK.Real => v.R, VK.Str => v.AsString, _ => v.I };
        if (DataType == TagDataType.String && v.K != VK.Str) raw = _type!.Kind == ElemKind.Time ? PlcLibrary.FormatTime(v.I) : v.AsString;
        return ValueConverter.Coerce(raw, DataType);
    }

    public void Write(object value)
    {
        var c = ValueConverter.Coerce(value, DataType);
        Val v = c switch
        {
            bool b => Val.B(b),
            float f => Val.Real(f),
            double d => Val.Real(d),
            string s => Val.Str(s),
            ulong u => Val.Int(unchecked((long)u)),
            _ => Val.Int(Convert.ToInt64(c, CultureInfo.InvariantCulture)),
        };
        lock (_model.Sync)
        {
            Resolve();
            if (_type == null) throw new InvalidOperationException($"'{_path}' isn't in the program any more.");
            if (_type.IsString || v.K != VK.Str) Mem.Write(_loc, _type, Mem.Coerce(v, _type));
            else Mem.Write(_loc, _type, PlcRuntime.ParseValue(v.AsString, _type));
        }
    }
}
