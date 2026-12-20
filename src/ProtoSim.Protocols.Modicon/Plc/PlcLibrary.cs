using System.Globalization;

namespace ProtoSim.Protocols.Modicon.Plc;

/// <summary>A standard function (ABS, LIMIT, INT_TO_REAL...).</summary>
internal sealed class PlcFunction(string name, int minArgs, int maxArgs, Func<IReadOnlyList<PlcType?>, PlcType?> resultType, Func<Ctx, Val[], Val> impl)
{
    public string Name { get; } = name;
    public int MinArgs { get; } = minArgs;
    public int MaxArgs { get; } = maxArgs;
    public PlcType? ResultType(IReadOnlyList<PlcType?> args) => resultType(args);
    public Val Invoke(Ctx c, Val[] args) => impl(c, args);
}

/// <summary>The standard functions and function blocks of Control Expert's base library that ProtoSim implements.</summary>
internal static class PlcLibrary
{
    private static readonly Dictionary<string, PlcFunction> Functions = new(StringComparer.OrdinalIgnoreCase);

    private static ElementaryType E(ElemKind k) => ElementaryType.Of(k);
    private static readonly ElementaryType RealT = E(ElemKind.Real);
    private static readonly ElementaryType BoolT = E(ElemKind.Bool);

    private static PlcType? First(IReadOnlyList<PlcType?> a) => a.FirstOrDefault(t => t != null);
    private static PlcType? RealOrFirst(IReadOnlyList<PlcType?> a) => First(a) is ElementaryType { IsReal: true } t ? t : RealT;

    static PlcLibrary()
    {
        void Add(string name, int min, int max, Func<IReadOnlyList<PlcType?>, PlcType?> type, Func<Ctx, Val[], Val> impl) =>
            Functions[name] = new PlcFunction(name, min, max, type, impl);
        void Math1(string name, Func<double, double> f) => Add(name, 1, 1, RealOrFirst, (_, a) => Val.Real(f(a[0].AsDouble)));

        Add("ABS", 1, 1, First, (_, a) => a[0].K == VK.Real ? Val.Real(Math.Abs(a[0].R)) : Val.Int(Math.Abs(a[0].AsLong)));
        Math1("SQRT", Math.Sqrt);
        Math1("LN", Math.Log);
        Math1("LOG", Math.Log10);
        Math1("EXP", Math.Exp);
        Math1("SIN", Math.Sin);
        Math1("COS", Math.Cos);
        Math1("TAN", Math.Tan);
        Math1("ASIN", Math.Asin);
        Math1("ACOS", Math.Acos);
        Math1("ATAN", Math.Atan);
        Add("EXPT", 2, 2, RealOrFirst, (_, a) => Val.Real(Math.Pow(a[0].AsDouble, a[1].AsDouble)));
        Add("TRUNC", 1, 1, _ => E(ElemKind.DInt), (_, a) => Val.Int((long)Math.Truncate(a[0].AsDouble)));
        Add("ROUND", 1, 1, First, (_, a) => Val.Real(Math.Round(a[0].AsDouble, MidpointRounding.AwayFromZero)));
        Add("MOVE", 1, 1, First, (_, a) => a[0]);
        Add("ADD", 2, 32, First, (_, a) => Fold(a, (x, y) => x + y, (x, y) => x + y));
        Add("MUL", 2, 32, First, (_, a) => Fold(a, (x, y) => x * y, (x, y) => x * y));
        Add("SUB", 2, 2, First, (_, a) => Fold(a, (x, y) => x - y, (x, y) => x - y));
        Add("DIV", 2, 2, First, (c, a) =>
        {
            if (a[1].AsDouble == 0) { c.Rt.SetSystemBit(18, true); return Val.Zero; }
            return a[0].K == VK.Real || a[1].K == VK.Real ? Val.Real(a[0].AsDouble / a[1].AsDouble) : Val.Int(a[0].AsLong / a[1].AsLong);
        });
        Add("MOD", 2, 2, First, (c, a) =>
        {
            if (a[1].AsLong == 0) { c.Rt.SetSystemBit(18, true); return Val.Zero; }
            return Val.Int(a[0].AsLong % a[1].AsLong);
        });
        Add("MIN", 2, 32, First, (_, a) => a.Aggregate((x, y) => Cmp(y, x) < 0 ? y : x));
        Add("MAX", 2, 32, First, (_, a) => a.Aggregate((x, y) => Cmp(y, x) > 0 ? y : x));
        Add("LIMIT", 3, 3, a => a.Skip(1).FirstOrDefault(t => t != null) ?? First(a), (_, a) => Cmp(a[1], a[0]) < 0 ? a[0] : Cmp(a[1], a[2]) > 0 ? a[2] : a[1]);
        Add("SEL", 3, 3, a => a[1] ?? a[2], (_, a) => a[0].AsBool ? a[2] : a[1]);
        Add("MUX", 2, 33, a => a.Skip(1).FirstOrDefault(t => t != null), (_, a) =>
        {
            long k = a[0].AsLong;
            return k >= 0 && k < a.Length - 1 ? a[k + 1] : a[^1];
        });
        Add("SHL", 2, 2, First, (_, a) => Val.Int(a[0].AsLong << (int)a[1].AsLong));
        Add("SHR", 2, 2, First, (_, a) => Val.Int((long)((ulong)a[0].AsLong >> (int)a[1].AsLong)));
        Add("ROL", 2, 2, First, (_, a) => a[0]); // replaced below with width-aware versions
        Add("ROR", 2, 2, First, (_, a) => a[0]);
        Add("NOT", 1, 1, First, (_, a) => a[0].K == VK.Bool ? Val.B(!a[0].AsBool) : Val.Int(~a[0].AsLong));
        Add("AND", 2, 32, First, (_, a) => a.All(v => v.K == VK.Bool) ? Val.B(a.All(v => v.AsBool)) : Val.Int(a.Aggregate(-1L, (x, v) => x & v.AsLong)));
        Add("OR", 2, 32, First, (_, a) => a.All(v => v.K == VK.Bool) ? Val.B(a.Any(v => v.AsBool)) : Val.Int(a.Aggregate(0L, (x, v) => x | v.AsLong)));
        Add("XOR", 2, 32, First, (_, a) => a.All(v => v.K == VK.Bool) ? Val.B(a.Count(v => v.AsBool) % 2 == 1) : Val.Int(a.Aggregate(0L, (x, v) => x ^ v.AsLong)));
        Add("GT", 2, 2, _ => BoolT, (_, a) => Val.B(Cmp(a[0], a[1]) > 0));
        Add("GE", 2, 2, _ => BoolT, (_, a) => Val.B(Cmp(a[0], a[1]) >= 0));
        Add("LT", 2, 2, _ => BoolT, (_, a) => Val.B(Cmp(a[0], a[1]) < 0));
        Add("LE", 2, 2, _ => BoolT, (_, a) => Val.B(Cmp(a[0], a[1]) <= 0));
        Add("EQ", 2, 2, _ => BoolT, (_, a) => Val.B(Cmp(a[0], a[1]) == 0));
        Add("NE", 2, 2, _ => BoolT, (_, a) => Val.B(Cmp(a[0], a[1]) != 0));

        var str = ElementaryType.Of(ElemKind.String);
        Add("LEN", 1, 1, _ => E(ElemKind.Int), (_, a) => Val.Int(a[0].AsString.Length));
        Add("CONCAT", 2, 32, _ => str, (_, a) => Val.Str(string.Concat(a.Select(v => v.AsString))));
        Add("LEFT", 2, 2, _ => str, (_, a) => Val.Str(Sub(a[0].AsString, 0, a[1].AsLong)));
        Add("RIGHT", 2, 2, _ => str, (_, a) =>
        {
            var s = a[0].AsString;
            long n = Math.Clamp(a[1].AsLong, 0, s.Length);
            return Val.Str(s[(int)(s.Length - n)..]);
        });
        Add("MID", 3, 3, _ => str, (_, a) => Val.Str(Sub(a[0].AsString, a[2].AsLong - 1, a[1].AsLong)));
        Add("FIND", 2, 2, _ => E(ElemKind.Int), (_, a) => Val.Int(a[0].AsString.IndexOf(a[1].AsString, StringComparison.Ordinal) + 1));
        Add("DELETE", 3, 3, _ => str, (_, a) =>
        {
            var s = a[0].AsString;
            int p = (int)Math.Clamp(a[2].AsLong - 1, 0, s.Length);
            int n = (int)Math.Clamp(a[1].AsLong, 0, s.Length - p);
            return Val.Str(s.Remove(p, n));
        });
        Add("INSERT", 3, 3, _ => str, (_, a) =>
        {
            var s = a[0].AsString;
            int p = (int)Math.Clamp(a[2].AsLong, 0, s.Length);
            return Val.Str(s.Insert(p, a[1].AsString));
        });
    }

    private static string Sub(string s, long start, long length)
    {
        int st = (int)Math.Clamp(start, 0, s.Length);
        int n = (int)Math.Clamp(length, 0, s.Length - st);
        return s.Substring(st, n);
    }

    private static Val Fold(Val[] a, Func<long, long, long> i, Func<double, double, double> r)
    {
        bool real = a.Any(v => v.K == VK.Real);
        if (real) return Val.Real(a.Skip(1).Aggregate(a[0].AsDouble, (x, v) => r(x, v.AsDouble)));
        return Val.Int(a.Skip(1).Aggregate(a[0].AsLong, (x, v) => i(x, v.AsLong)));
    }

    private static int Cmp(Val a, Val b)
    {
        if (a.K == VK.Str || b.K == VK.Str) return string.CompareOrdinal(a.AsString, b.AsString);
        if (a.K == VK.Real || b.K == VK.Real) return a.AsDouble.CompareTo(b.AsDouble);
        return a.AsLong.CompareTo(b.AsLong);
    }

    /// <summary>Looks up a function; also understands every X_TO_Y conversion and the typed variants (ABS_INT, ADD_REAL...).</summary>
    public static PlcFunction? Find(string name, IReadOnlyList<PlcType?> argTypes)
    {
        if (name.Equals("ROL", StringComparison.OrdinalIgnoreCase) || name.Equals("ROR", StringComparison.OrdinalIgnoreCase))
        {
            int bits = argTypes.FirstOrDefault() is ElementaryType et ? et.Bits : 16;
            bool left = name.Equals("ROL", StringComparison.OrdinalIgnoreCase);
            return new PlcFunction(name, 2, 2, First, (_, a) =>
            {
                ulong mask = bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;
                ulong v = (ulong)a[0].AsLong & mask;
                int n = (int)(a[1].AsLong % bits);
                ulong r = left ? (v << n | v >> (bits - n)) : (v >> n | v << (bits - n));
                return Val.Int((long)(r & mask));
            });
        }
        if (Functions.TryGetValue(name, out var f)) return f;

        int to = name.IndexOf("_TO_", StringComparison.OrdinalIgnoreCase);
        if (to > 0)
        {
            var fromName = name[..to];
            var toName = name[(to + 4)..];
            if (toName.Equals("STRING", StringComparison.OrdinalIgnoreCase))
                return new PlcFunction(name, 1, 1, _ => ElementaryType.Of(ElemKind.String), (_, a) => Val.Str(FormatValue(a[0], fromName)));
            if (ElementaryType.TryParse(toName, out var target) && (ElementaryType.IsName(fromName) || fromName.Equals("BIT", StringComparison.OrdinalIgnoreCase)))
            {
                bool fromString = fromName.Equals("STRING", StringComparison.OrdinalIgnoreCase);
                bool fromReal = fromName.Equals("REAL", StringComparison.OrdinalIgnoreCase) || fromName.Equals("LREAL", StringComparison.OrdinalIgnoreCase);
                return new PlcFunction(name, 1, 1, _ => target, (_, a) =>
                {
                    var v = a[0];
                    if (fromString) v = double.TryParse(v.AsString, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? Val.Real(d) : Val.Zero;
                    if (target.IsReal) return Val.Real(v.AsDouble);
                    if (target.IsBit) return Val.B(v.AsBool);
                    // REAL_TO_xxx rounds to the nearest integer (half away from zero).
                    return Val.Int(Mem.Wrap(fromReal || v.K == VK.Real ? Mem.ToInteger(Val.Real(v.AsDouble)) : v.AsLong, target));
                });
            }
        }
        // Typed variants of generic functions: ABS_INT, ADD_REAL, MAX_DINT...
        int us = name.LastIndexOf('_');
        if (us > 0 && ElementaryType.IsName(name[(us + 1)..]) && Functions.TryGetValue(name[..us], out var generic)) return generic;
        return null;
    }

    private static string FormatValue(Val v, string fromType)
    {
        if (fromType.Equals("TIME", StringComparison.OrdinalIgnoreCase)) return FormatTime(v.AsLong);
        return v.AsString;
    }

    public static string FormatTime(long ms)
    {
        if (ms == 0) return "T#0ms";
        var sb = new System.Text.StringBuilder("T#");
        if (ms < 0) { sb.Append('-'); ms = -ms; }
        long d = ms / 86_400_000; ms %= 86_400_000;
        long h = ms / 3_600_000; ms %= 3_600_000;
        long m = ms / 60_000; ms %= 60_000;
        long s = ms / 1000; ms %= 1000;
        if (d > 0) sb.Append(d).Append('d');
        if (h > 0) sb.Append(h).Append('h');
        if (m > 0) sb.Append(m).Append('m');
        if (s > 0) sb.Append(s).Append('s');
        if (ms > 0) sb.Append(ms).Append("ms");
        return sb.ToString();
    }

    // ---- Standard function blocks ----

    private static readonly Dictionary<string, Func<FbType>> Blocks = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TON"] = () => Timer("TON", TonLogic),
        ["TOF"] = () => Timer("TOF", TofLogic),
        ["TP"] = () => Timer("TP", TpLogic),
        ["CTU"] = () => Counter("CTU"),
        ["CTD"] = () => Counter("CTD"),
        ["CTUD"] = () => Counter("CTUD"),
        ["R_TRIG"] = () => Trig("R_TRIG", rising: true),
        ["F_TRIG"] = () => Trig("F_TRIG", rising: false),
        ["SR"] = () => Bistable("SR", setDominant: true),
        ["RS"] = () => Bistable("RS", setDominant: false),
    };

    public static bool IsBlock(string name) => Blocks.ContainsKey(name);

    /// <summary>A new type object for a standard block (each project gets its own, they're cheap).</summary>
    public static FbType? CreateBlock(string name) => Blocks.TryGetValue(name, out var make) ? make() : null;

    private static FbType Timer(string name, Action<FbCall> logic)
    {
        var t = new FbType(name);
        t.AddParameter("IN", E(ElemKind.Bool), FbParameterKind.Input);
        t.AddParameter("PT", E(ElemKind.Time), FbParameterKind.Input);
        t.AddParameter("Q", E(ElemKind.Bool), FbParameterKind.Output);
        t.AddParameter("ET", E(ElemKind.Time), FbParameterKind.Output);
        t.AddParameter("__START", E(ElemKind.LInt), FbParameterKind.Private);
        t.AddParameter("__PREV", E(ElemKind.Bool), FbParameterKind.Private);
        t.AddParameter("__RUN", E(ElemKind.Bool), FbParameterKind.Private);
        t.Native = logic;
        return t;
    }

    private static void TonLogic(FbCall f)
    {
        bool input = f.B("IN");
        long pt = Math.Max(0, f.I("PT"));
        if (!input)
        {
            f.Set("Q", false);
            f.Set("ET", 0);
            f.Set("__RUN", false);
        }
        else
        {
            if (!f.B("__RUN")) { f.Set("__START", f.NowMs); f.Set("__RUN", true); }
            long et = Math.Min(pt, f.NowMs - f.I("__START"));
            f.Set("ET", et);
            f.Set("Q", et >= pt);
        }
        f.Set("__PREV", input);
    }

    private static void TofLogic(FbCall f)
    {
        bool input = f.B("IN");
        long pt = Math.Max(0, f.I("PT"));
        if (input)
        {
            f.Set("Q", true);
            f.Set("ET", 0);
            f.Set("__RUN", false);
        }
        else
        {
            if (f.B("__PREV")) { f.Set("__START", f.NowMs); f.Set("__RUN", true); }
            if (f.B("__RUN"))
            {
                long et = Math.Min(pt, f.NowMs - f.I("__START"));
                f.Set("ET", et);
                if (et >= pt) { f.Set("Q", false); f.Set("__RUN", false); }
            }
        }
        f.Set("__PREV", input);
    }

    private static void TpLogic(FbCall f)
    {
        bool input = f.B("IN");
        long pt = Math.Max(0, f.I("PT"));
        if (f.B("__RUN"))
        {
            long et = Math.Min(pt, f.NowMs - f.I("__START"));
            f.Set("ET", et);
            if (et >= pt) { f.Set("Q", false); f.Set("__RUN", false); }
        }
        else if (input && !f.B("__PREV"))
        {
            f.Set("__START", f.NowMs);
            f.Set("__RUN", pt > 0);
            f.Set("Q", pt > 0);
            f.Set("ET", 0);
        }
        else if (!input)
        {
            f.Set("ET", 0);
        }
        f.Set("__PREV", input);
    }

    private static FbType Counter(string name)
    {
        var t = new FbType(name);
        bool up = name != "CTD", down = name != "CTU";
        if (up) t.AddParameter("CU", E(ElemKind.Bool), FbParameterKind.Input);
        if (down) t.AddParameter("CD", E(ElemKind.Bool), FbParameterKind.Input);
        if (up) t.AddParameter("R", E(ElemKind.Bool), FbParameterKind.Input);
        if (down) t.AddParameter("LD", E(ElemKind.Bool), FbParameterKind.Input);
        t.AddParameter("PV", E(ElemKind.Int), FbParameterKind.Input);
        if (name == "CTUD")
        {
            t.AddParameter("QU", E(ElemKind.Bool), FbParameterKind.Output);
            t.AddParameter("QD", E(ElemKind.Bool), FbParameterKind.Output);
        }
        else t.AddParameter("Q", E(ElemKind.Bool), FbParameterKind.Output);
        t.AddParameter("CV", E(ElemKind.Int), FbParameterKind.Output);
        t.AddParameter("__PU", E(ElemKind.Bool), FbParameterKind.Private);
        t.AddParameter("__PD", E(ElemKind.Bool), FbParameterKind.Private);
        t.Native = f =>
        {
            long cv = f.I("CV"), pv = f.I("PV");
            bool cu = up && f.B("CU"), cd = down && f.B("CD");
            bool cuEdge = cu && !f.B("__PU"), cdEdge = cd && !f.B("__PD");
            if (up && f.B("R")) cv = 0;
            else if (down && f.B("LD")) cv = pv;
            else
            {
                if (cuEdge && cv < short.MaxValue) cv++;
                if (cdEdge && cv > short.MinValue) cv--;
            }
            f.Set("CV", cv);
            if (name == "CTUD") { f.Set("QU", cv >= pv); f.Set("QD", cv <= 0); }
            else f.Set("Q", up ? cv >= pv : cv <= 0);
            f.Set("__PU", cu);
            f.Set("__PD", cd);
        };
        return t;
    }

    private static FbType Trig(string name, bool rising)
    {
        var t = new FbType(name);
        t.AddParameter("CLK", E(ElemKind.Bool), FbParameterKind.Input);
        t.AddParameter("Q", E(ElemKind.Bool), FbParameterKind.Output);
        // The memory starts TRUE for F_TRIG so a FALSE input at the first call doesn't fire (as in Control Expert).
        t.AddParameter("__M", E(ElemKind.Bool), FbParameterKind.Private, init: rising ? null : "TRUE");
        t.Native = f =>
        {
            bool clk = f.B("CLK"), m = f.B("__M");
            f.Set("Q", rising ? clk && !m : !clk && m);
            f.Set("__M", clk);
        };
        return t;
    }

    private static FbType Bistable(string name, bool setDominant)
    {
        var t = new FbType(name);
        t.AddParameter(setDominant ? "S1" : "S", E(ElemKind.Bool), FbParameterKind.Input);
        t.AddParameter(setDominant ? "R" : "R1", E(ElemKind.Bool), FbParameterKind.Input);
        t.AddParameter("Q1", E(ElemKind.Bool), FbParameterKind.Output);
        t.Native = f =>
        {
            bool q = f.B("Q1");
            if (setDominant) q = f.B("S1") || (q && !f.B("R"));
            else q = !f.B("R1") && (f.B("S") || q);
            f.Set("Q1", q);
        };
        return t;
    }
}
