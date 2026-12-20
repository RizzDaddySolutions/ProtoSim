using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using ProtoSim.Protocols.ModbusTcp;

namespace ProtoSim.Protocols.Modicon.Plc;

/// <summary>A variable of the project's data block, with where it lives.</summary>
public sealed record GlobalVar(string Name, PlcType Type, Loc Loc, string? Address, string Comment);

/// <summary>One elementary piece of a variable (a whole INT, one array element, one structure member...).</summary>
public sealed record VarLeaf(string Path, ElementaryType Type, Loc Loc, GlobalVar Root);

/// <summary>A section after compilation.</summary>
public sealed record SectionState(SectionSource Source, bool Runs, string Status);

/// <summary>
/// The compiled program and the memory of an emulated Modicon M580: the data block, the code sections, and the
/// scan of the MAST and FAST tasks. Every method must be called with the device's memory lock held.
/// </summary>
public sealed partial class PlcRuntime
{
    public const int SystemBitCount = 128;
    public const int SystemWordCount = 512;
    public const int MaxLeaves = 20_000;

    private readonly Dictionary<string, PlcType> _types = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DdtSource> _ddtSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DfbSource> _dfbSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _resolving = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, GlobalVar> _globals = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<GlobalVar> _globalList = [];
    private readonly Dictionary<string, int> _ioSlots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<Statement>> _subroutines = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(SectionSource Source, List<Statement>? Code)> _sections = [];
    private readonly List<SectionState> _sectionStates = [];
    private readonly List<string> _warnings = [];
    private ArrayByteSpace _scratch = new("scratch", 256);
    private int _ioBits;
    private int _ioBytes;

    public PlcRuntime(PlcProjectSource source, ModbusDataModel modbus)
    {
        Source = source;
        Words = new WordAreaByteSpace(modbus.HoldingRegisters);
        Bits = new CoilBitSpace(modbus.Coils);
        _warnings.AddRange(source.Warnings);

        foreach (var d in source.Ddts) _ddtSources[d.Name] = d;
        foreach (var d in source.Dfbs) _dfbSources[d.Name] = d;

        AllocateVariables();
        CompileDfbs();
        CompileSections();
    }

    public PlcProjectSource Source { get; }

    /// <summary>%MW as bytes.</summary>
    public ByteSpace Words { get; }

    /// <summary>%M bits.</summary>
    public BitSpace Bits { get; }

    /// <summary>Unlocated variables, the M580's "data block" memory.</summary>
    public ArrayByteSpace Unlocated { get; } = new("Unlocated", 0);

    public ArrayBitSpace SystemBits { get; } = new("%S", SystemBitCount);
    public ArrayByteSpace SystemWords { get; } = new("%SW", SystemWordCount * 2);
    public ArrayByteSpace ConstantWords { get; } = new("%KW", 65536 * 2);

    /// <summary>Topological I/O (%I0.1.2, %IW0.2.0...): simulated inputs and outputs.</summary>
    public ArrayBitSpace IoBits { get; } = new("%I/%Q", 65536);
    public ArrayByteSpace IoBytes { get; } = new("%IW/%QW", 0);

    public IReadOnlyList<GlobalVar> Globals => _globalList;
    public IReadOnlyList<SectionState> Sections => _sectionStates;
    public IReadOnlyList<string> Warnings => _warnings;

    public int WatchdogMs { get; set; } = 250;
    public string CurrentTask { get; private set; } = "MAST";

    public bool HasTask(string task) => _sections.Any(s => s.Code != null && s.Source.Task.Equals(task, StringComparison.OrdinalIgnoreCase));

    // ---- Types ----

    private static readonly Regex ArrayRx = new(@"^ARRAY\s*\[(?<dims>[^\]]+)\]\s*OF\s+(?<elem>.+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public PlcType ResolveType(string name)
    {
        name = name.Trim();
        if (ElementaryType.TryParse(name, out var et)) return et;
        if (_types.TryGetValue(name, out var known)) return known;

        var m = ArrayRx.Match(name);
        if (m.Success)
        {
            var elem = ResolveType(m.Groups["elem"].Value);
            var dims = m.Groups["dims"].Value.Split(',');
            PlcType t = elem;
            for (int i = dims.Length - 1; i >= 0; i--)
            {
                var b = dims[i].Split("..", StringSplitOptions.TrimEntries);
                if (b.Length != 2 || !int.TryParse(b[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int lo) ||
                    !int.TryParse(b[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hi) || hi < lo)
                    throw new PlcCompileException($"Array bounds '{dims[i]}' in '{name}' aren't constant numbers (ARRAY[0..9] OF ...).");
                if ((long)(hi - lo + 1) * Math.Max(1, t.Size) > 64 * 1024 * 1024) throw new PlcCompileException($"'{name}' is too large.");
                t = new ArrayType(t, lo, hi);
            }
            return t;
        }

        if (_ddtSources.TryGetValue(name, out var ddt))
        {
            if (!_resolving.Add(name)) throw new PlcCompileException($"DDT {name} contains itself.");
            try
            {
                PlcType t;
                if (ddt.AliasOf != null)
                {
                    var inner = ResolveType(ddt.AliasOf);
                    t = inner is ArrayType at ? new ArrayType(at.Element, at.Low, at.High, ddt.Name) : inner;
                }
                else
                {
                    var st = new StructType(ddt.Name);
                    foreach (var f in ddt.Fields) st.AddField(f.Name, ResolveType(f.TypeName), f.Comment, f.InitialValue);
                    t = st;
                }
                _types[name] = t;
                return t;
            }
            finally { _resolving.Remove(name); }
        }

        if (_dfbSources.TryGetValue(name, out var dfb))
        {
            if (!_resolving.Add(name)) throw new PlcCompileException($"DFB {name} contains an instance of itself.");
            try
            {
                var fb = new FbType(dfb.Name);
                foreach (var (v, kind) in dfb.Variables)
                {
                    // IN_OUT parameters are copied in and out around the call, so they need room for the value.
                    fb.AddParameter(v.Name, ResolveType(v.TypeName), kind, v.Comment, v.InitialValue);
                }
                foreach (var s in dfb.Sections) fb.Sections.Add((s.Name, s.Language, s.Source));
                _types[name] = fb;
                return fb;
            }
            finally { _resolving.Remove(name); }
        }

        if (PlcLibrary.CreateBlock(name) is { } block)
        {
            _types[name] = block;
            return block;
        }
        throw new PlcCompileException($"Unknown data type '{name}'.");
    }

    // ---- Variables ----

    private void AllocateVariables()
    {
        int cursor = 0;
        foreach (var v in Source.Variables)
        {
            try
            {
                if (_globals.ContainsKey(v.Name)) { _warnings.Add($"Variable {v.Name} is declared twice; the second one was skipped."); continue; }
                var type = ResolveType(v.TypeName);
                Loc loc;
                if (v.Address != null)
                {
                    loc = LocateDeclared(v.Address, type);
                }
                else
                {
                    cursor = ArrayType.AlignUp(cursor, type.Align);
                    loc = new Loc(Unlocated, cursor);
                    cursor += Math.Max(1, type.Size);
                }
                var g = new GlobalVar(v.Name, type, loc, v.Address, v.Comment);
                _globals[v.Name] = g;
                _globalList.Add(g);
            }
            catch (PlcCompileException ex)
            {
                _warnings.Add($"Variable {v.Name}: {ex.Message}");
            }
        }
        Unlocated.Resize(ArrayType.AlignUp(cursor, 8) + 8);
    }

    private Loc LocateDeclared(string address, PlcType type)
    {
        var loc = ResolveDirect(address, out var natural);
        bool bitType = type is ElementaryType { IsBit: true } || type is ArrayType { Element: ElementaryType { IsBit: true } };
        if (loc.Space is BitSpace && !bitType)
            throw new PlcCompileException($"{address} holds bits; a {type.Name} can't be located there.");
        if (loc.Space is ByteSpace && loc.Bit < 0 && type is ElementaryType { IsBit: true } && natural is not { IsBit: true })
            throw new PlcCompileException($"A {type.Name} can't be located at {address}; use a bit address such as %M10 or %MW10.3.");
        if (loc.Space == IoBytes)
        {
            // Make sure the slot is large enough for the declared type.
            int need = loc.Addr + Math.Max(type.Size, 2);
            if (need > IoBytes.Length) IoBytes.Resize(need + 64);
        }
        if (loc.Space is ByteSpace bs && loc.Addr + type.Size > bs.Length)
            throw new PlcCompileException($"A {type.Name} at {address} runs past the end of memory.");
        return loc;
    }

    private static readonly Regex DirectRx = new(@"^%(?<area>MW|MD|MF|ML|MB|M|SW|SD|S|KW|KD|KF|IW|QW|ID|QD|IF|QF|I|Q|X)(?<rest>[0-9.\\]+)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The location of a direct address (%MW10, %M5, %MW10.3, %S6, %I0.1.2...), and its natural type.</summary>
    public Loc ResolveDirect(string address, out ElementaryType type)
    {
        var a = address.Trim().ToUpperInvariant();
        var m = DirectRx.Match(a);
        if (!m.Success) throw new PlcCompileException($"'{address}' isn't an address ProtoSim knows (%MW, %M, %MD, %MF, %S, %SW, %KW, %I, %Q, %IW, %QW).");
        string area = m.Groups["area"].Value, rest = m.Groups["rest"].Value;

        int Number(string s)
        {
            if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 0 || n >= ModbusLimits.AddressSpace)
                throw new PlcCompileException($"'{address}': the index must be 0-65535.");
            return n;
        }

        switch (area)
        {
            case "M":
                type = ElementaryType.Of(ElemKind.EBool);
                return new Loc(Bits, Number(rest));
            case "MW":
            case "MD":
            case "MF":
            case "ML":
            case "SW":
            case "SD":
            case "KW":
            case "KD":
            case "KF":
            {
                var parts = rest.Split('.');
                int n = Number(parts[0]);
                ByteSpace space = area[0] == 'M' ? Words : area[0] == 'S' ? SystemWords : ConstantWords;
                if (area[0] == 'S' && n >= SystemWordCount) throw new PlcCompileException($"'{address}': system words go up to %SW{SystemWordCount - 1}.");
                if (parts.Length > 1)
                {
                    int bit = Number(parts[1]);
                    if (area is not ("MW" or "SW" or "KW") || bit > 15) throw new PlcCompileException($"'{address}': bit number must be 0-15 on a word.");
                    type = ElementaryType.Of(ElemKind.Bool);
                    return new Loc(space, n * 2 + bit / 8, bit % 8);
                }
                type = ElementaryType.Of(area[1] switch { 'D' => ElemKind.DInt, 'F' => ElemKind.Real, 'L' => ElemKind.LInt, _ => ElemKind.Int });
                return new Loc(space, n * 2);
            }
            case "S":
            {
                int n = Number(rest);
                if (n >= SystemBitCount) throw new PlcCompileException($"'{address}': system bits go up to %S{SystemBitCount - 1}.");
                type = ElementaryType.Of(ElemKind.Bool);
                return new Loc(SystemBits, n);
            }
            case "I":
            case "Q":
            case "X":
            {
                type = ElementaryType.Of(ElemKind.EBool);
                var key = "%" + area + rest;
                if (!_ioSlots.TryGetValue(key, out int slot))
                {
                    slot = _ioBits++;
                    if (slot >= IoBits.Length) throw new PlcCompileException("Too many discrete I/O addresses.");
                    _ioSlots[key] = slot;
                }
                return new Loc(IoBits, slot);
            }
            default:
            {
                // %IW, %QW, %ID, %QD, %IF, %QF
                type = ElementaryType.Of(area[1] switch { 'D' => ElemKind.DInt, 'F' => ElemKind.Real, _ => ElemKind.Int });
                var key = "%" + area[0] + "W" + rest;
                if (!_ioSlots.TryGetValue(key, out int slot))
                {
                    slot = _ioBytes;
                    _ioBytes += 8;
                    _ioSlots[key] = slot;
                    if (_ioBytes > IoBytes.Length) IoBytes.Resize(_ioBytes + 256);
                }
                return new Loc(IoBytes, slot);
            }
        }
    }

    // ---- Compilation ----

    private void CompileDfbs()
    {
        foreach (var dfb in Source.Dfbs)
        {
            if (!_types.TryGetValue(dfb.Name, out var t) || t is not FbType fb)
            {
                try { fb = (FbType)ResolveType(dfb.Name); }
                catch (PlcCompileException ex) { _warnings.Add($"DFB {dfb.Name}: {ex.Message}"); continue; }
            }
            var body = new List<Statement>();
            foreach (var s in dfb.Sections)
            {
                if (s.Language != "ST")
                {
                    fb.BodyError = $"its {s.Language} section {s.Name} can't run yet (only ST is supported)";
                    _warnings.Add($"DFB {dfb.Name}: {fb.BodyError}, so calls to it do nothing.");
                    body = null;
                    break;
                }
                try { body.AddRange(new Binder(this, fb).Bind(StParser.ParseStatements(s.Source))); }
                catch (PlcCompileException ex)
                {
                    fb.BodyError = ex.Message;
                    _warnings.Add($"DFB {dfb.Name}, section {s.Name}: {ex.Message}");
                    body = null;
                    break;
                }
            }
            fb.Body = body;
        }
    }

    private void CompileSections()
    {
        // Subroutines first so sections can call them.
        foreach (var s in Source.Sections.Where(s => s.IsSubroutine)) _subroutines[s.Name] = [];
        foreach (var s in Source.Sections)
        {
            if (s.Language != "ST")
            {
                string status = $"Not run: {LanguageName(s.Language)} isn't supported yet";
                _sections.Add((s, null));
                _sectionStates.Add(new SectionState(s, false, status));
                continue;
            }
            try
            {
                var code = new Binder(this, null).Bind(StParser.ParseStatements(s.Source));
                if (s.IsSubroutine) _subroutines[s.Name] = code;
                _sections.Add((s, s.IsSubroutine ? null : code));
                _sectionStates.Add(new SectionState(s, true, s.IsSubroutine ? "Subroutine" : "Runs"));
            }
            catch (PlcCompileException ex)
            {
                _sections.Add((s, null));
                _sectionStates.Add(new SectionState(s, false, "Error: " + ex.Message));
                _warnings.Add($"Section {s.Name}: {ex.Message}");
            }
        }
    }

    private static string LanguageName(string lang) => lang switch
    {
        "LD" => "Ladder (LD)",
        "FBD" => "FBD",
        "IL" => "IL",
        "SFC" => "SFC",
        _ => lang,
    };

    public bool IsSubroutine(string name) => _subroutines.ContainsKey(name);

    internal void RunSubroutine(string name, Ctx c)
    {
        if (_subroutines.TryGetValue(name, out var code)) Statement.Run(code, c);
    }

    internal bool TryGlobal(string name, out GlobalVar g) => _globals.TryGetValue(name, out g!);

    // ---- Initial values ----

    /// <summary>Clears the data block and I/O, then applies every declared initial value (a cold start).</summary>
    public void ApplyInitialValues()
    {
        Unlocated.Clear();
        IoBits.Clear();
        IoBytes.Clear();
        foreach (var g in _globalList)
        {
            try
            {
                var src = Source.Variables.First(v => v.Name.Equals(g.Name, StringComparison.OrdinalIgnoreCase));
                if (g.Loc.Space != Unlocated && g.Loc.Space != IoBits && g.Loc.Space != IoBytes) Mem.Clear(g.Loc, g.Type);
                InitType(g.Loc, g.Type);
                if (src.InitialValue != null && g.Type is ElementaryType et) Mem.Write(g.Loc, et, ParseValue(src.InitialValue, et));
                foreach (var (path, value) in src.ElementInits)
                {
                    if (TryResolve(g.Name + path, out var loc, out var t) && t is ElementaryType pt) Mem.Write(loc, pt, ParseValue(value, pt));
                }
            }
            catch (Exception ex) when (ex is PlcCompileException or FormatException)
            {
                _warnings.Add($"Initial value of {g.Name}: {ex.Message}");
            }
        }
    }

    /// <summary>Applies the default values declared inside DDTs and DFBs.</summary>
    private void InitType(Loc loc, PlcType type)
    {
        switch (type)
        {
            case StructType st:
                foreach (var f in st.Fields)
                {
                    var fl = loc.Offset(f.Offset);
                    InitType(fl, f.Type);
                    if (f.InitialValue != null && f.Type is ElementaryType et) Mem.Write(fl, et, ParseValue(f.InitialValue, et));
                }
                break;
            case ArrayType at when at.Element is StructType:
                for (int i = 0; i < at.Count; i++) InitType(Mem.Element(loc, at, i), at.Element);
                break;
        }
    }

    public static Val ParseValue(string text, ElementaryType type)
    {
        var t = text.Trim();
        if (type.IsString && !(t.StartsWith('\'') || t.StartsWith('"'))) return Val.Str(t);
        try
        {
            var e = StParser.ParseExpression(t);
            if (e is LitEx lit) return Mem.Coerce(lit.Value, type);
        }
        catch (PlcCompileException) { }
        if (type.IsBit && (t == "1" || t == "0")) return Val.B(t == "1");
        throw new FormatException($"'{text}' isn't a valid {type.Name} value.");
    }

    // ---- Paths (tags, UMAS symbols) ----

    /// <summary>Finds a variable path such as Pump1.Speed, Levels[3], MyWord.2 or %MW100.</summary>
    public bool TryResolve(string path, out Loc loc, out PlcType type)
    {
        loc = default;
        type = null!;
        try
        {
            var lv = new Binder(this, null).BindLValue(StParser.ParseExpression(path));
            loc = lv.GetLoc(new Ctx(this));
            type = lv.Type!;
            return true;
        }
        catch (Exception ex) when (ex is PlcCompileException or PlcHaltException or InvalidCastException)
        {
            return false;
        }
    }

    /// <summary>Every elementary piece of every variable, structures and arrays expanded, at most <see cref="MaxLeaves"/>.</summary>
    public IReadOnlyList<VarLeaf> EnumerateLeaves(out bool truncated)
    {
        var list = new List<VarLeaf>();
        truncated = false;
        foreach (var g in _globalList)
        {
            if (!Expand(g.Name, g.Type, g.Loc, g, list)) { truncated = true; break; }
        }
        return list;
    }

    private static bool Expand(string path, PlcType type, Loc loc, GlobalVar root, List<VarLeaf> into)
    {
        if (into.Count >= MaxLeaves) return false;
        switch (type)
        {
            case ElementaryType et:
                into.Add(new VarLeaf(path, et, loc, root));
                return true;
            case ArrayType at:
                for (int i = 0; i < at.Count; i++)
                    if (!Expand($"{path}[{at.Low + i}]", at.Element, Mem.Element(loc, at, i), root, into)) return false;
                return true;
            case FbType fb:
                foreach (var f in fb.Fields)
                {
                    if (f.Name.StartsWith("__", StringComparison.Ordinal) || !fb.IsVisible(f.Name)) continue;
                    if (!Expand($"{path}.{f.Name}", f.Type, loc.Offset(f.Offset), root, into)) return false;
                }
                return true;
            case StructType st:
                foreach (var f in st.Fields)
                    if (!Expand($"{path}.{f.Name}", f.Type, loc.Offset(f.Offset), root, into)) return false;
                return true;
        }
        return true;
    }

    // ---- System bits and words ----

    internal void SetSystemBit(int n, bool v) => SystemBits.Set(n, v);
    internal bool GetSystemBit(int n) => SystemBits.Get(n);

    internal void SetSystemWord(int n, long v)
    {
        SystemWords.Set(n * 2, (byte)v);
        SystemWords.Set(n * 2 + 1, (byte)(v >> 8));
    }

    internal Loc Scratch(PlcType type)
    {
        if (type.Size > _scratch.Length) _scratch = new ArrayByteSpace("scratch", type.Size + 16);
        _scratch.Clear();
        return new Loc(_scratch, 0);
    }

    // ---- Scan ----

    private long _clockOrigin = Stopwatch.GetTimestamp();

    public long NowMs => (long)Stopwatch.GetElapsedTime(_clockOrigin).TotalMilliseconds;

    /// <summary>Runs one cycle of a task: its sections in order. Throws <see cref="PlcHaltException"/> to halt.</summary>
    public void RunTask(string task, int periodMs)
    {
        CurrentTask = task;
        var c = new Ctx(this)
        {
            NowMs = NowMs,
            Deadline = Stopwatch.GetTimestamp() + (long)(WatchdogMs / 1000.0 * Stopwatch.Frequency),
        };
        if (task == "MAST") UpdateSystemBeforeMast(c.NowMs, periodMs);
        foreach (var (src, code) in _sections)
        {
            if (code == null || !src.Task.Equals(task, StringComparison.OrdinalIgnoreCase)) continue;
            try { Statement.Run(code, c); }
            catch (PlcHaltException ex) { throw new PlcHaltException($"{src.Name}: {ex.Message}"); }
            catch (Exception ex) when (ex is InvalidCastException or IndexOutOfRangeException or ArgumentException or OverflowException)
            {
                throw new PlcHaltException($"{src.Name}: {ex.Message}");
            }
        }
    }

    private void UpdateSystemBeforeMast(long nowMs, int periodMs)
    {
        SetSystemBit(4, nowMs % 10 >= 5);
        SetSystemBit(5, nowMs % 100 >= 50);
        SetSystemBit(6, nowMs % 1000 >= 500);
        SetSystemBit(7, nowMs % 60_000 >= 30_000);
        SetSystemWord(0, periodMs);
        var now = DateTime.Now;
        static int Bcd(int v) => (v / 1000 % 10) << 12 | (v / 100 % 10) << 8 | (v / 10 % 10) << 4 | (v % 10);
        SetSystemWord(49, now.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)now.DayOfWeek);
        SetSystemWord(50, Bcd(now.Second) << 8);
        SetSystemWord(51, Bcd(now.Hour) << 8 | Bcd(now.Minute));
        SetSystemWord(52, Bcd(now.Month) << 8 | Bcd(now.Day));
        SetSystemWord(53, Bcd(now.Year));
    }

    /// <summary>Called after a MAST cycle: cycle-time words and the one-cycle bits.</summary>
    public void AfterMast(double cycleMs, double maxMs, double minMs)
    {
        SetSystemWord(30, (long)Math.Round(cycleMs));
        SetSystemWord(31, (long)Math.Round(maxMs));
        SetSystemWord(32, (long)Math.Round(minMs));
        SetSystemBit(0, false);
        SetSystemBit(1, false);
        SetSystemBit(13, false);
    }

    /// <summary>Marks the first cycle after a cold start (%S0) or after going to RUN (%S13).</summary>
    public void MarkStart(bool cold)
    {
        if (cold)
        {
            SetSystemBit(0, true);
            _clockOrigin = Stopwatch.GetTimestamp();
        }
        SetSystemBit(13, true);
        // %S1 (warm restart) is never set: ProtoSim's memory is either kept or cold-started.
    }
}
