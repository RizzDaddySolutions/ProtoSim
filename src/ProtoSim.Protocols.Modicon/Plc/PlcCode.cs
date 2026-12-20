using System.Diagnostics;

namespace ProtoSim.Protocols.Modicon.Plc;

/// <summary>Thrown when the program must stop (watchdog, unrecoverable error). The PLC goes to HALT.</summary>
public sealed class PlcHaltException(string message) : Exception(message);

/// <summary>Execution state of one task cycle.</summary>
internal sealed class Ctx(PlcRuntime runtime)
{
    public PlcRuntime Rt { get; } = runtime;

    /// <summary>The DFB instance whose body runs now; its variables are relative to this.</summary>
    public Loc Instance;

    /// <summary>Milliseconds since the PLC started (monotonic).</summary>
    public long NowMs;

    public long Deadline;
    private long _steps;

    /// <summary>Called in loops and calls so a runaway program trips the watchdog instead of hanging the device.</summary>
    public void Tick()
    {
        if ((++_steps & 1023) == 0 && Stopwatch.GetTimestamp() > Deadline)
            throw new PlcHaltException($"Watchdog: the {Rt.CurrentTask} task ran longer than {Rt.WatchdogMs} ms (endless loop?).");
    }
}

// ---- Expressions ----

internal abstract class BExpr
{
    /// <summary>Static type, or null for untyped literals (an integer literal adapts to the other operand).</summary>
    public PlcType? Type { get; protected init; }

    public ElementaryType? Elem => Type as ElementaryType;

    public abstract Val Eval(Ctx c);
}

internal abstract class BLValue : BExpr
{
    public abstract Loc GetLoc(Ctx c);

    public override Val Eval(Ctx c) => Type is ElementaryType et
        ? Mem.Read(GetLoc(c), et)
        : throw new PlcHaltException($"A {Type?.Name} can't be used as a value.");

    public void Store(Ctx c, Val v)
    {
        if (Type is ElementaryType et) Mem.Write(GetLoc(c), et, Mem.Coerce(v, et));
    }
}

internal sealed class LitExpr : BExpr
{
    private readonly Val _v;

    public LitExpr(Val v, PlcType? type)
    {
        _v = type is ElementaryType et ? Mem.Coerce(v, et) : v;
        Type = type;
    }

    public Val Value => _v;
    public override Val Eval(Ctx c) => _v;
}

/// <summary>A variable at a fixed location: a global, a located variable or a direct address.</summary>
internal sealed class FixedRef : BLValue
{
    private readonly Loc _loc;

    public FixedRef(Loc loc, PlcType type)
    {
        _loc = loc;
        Type = type;
    }

    public override Loc GetLoc(Ctx c) => _loc;
}

/// <summary>A variable of the DFB whose body is running.</summary>
internal sealed class LocalRef : BLValue
{
    private readonly int _offset;

    public LocalRef(PlcField field)
    {
        _offset = field.Offset;
        Type = field.Type;
    }

    public override Loc GetLoc(Ctx c) => c.Instance.Offset(_offset);
}

internal sealed class MemberRef : BLValue
{
    private readonly BLValue _target;
    private readonly int _offset;

    public MemberRef(BLValue target, PlcField field)
    {
        _target = target;
        _offset = field.Offset;
        Type = field.Type;
    }

    public override Loc GetLoc(Ctx c) => _target.GetLoc(c).Offset(_offset);
}

internal sealed class ElementRef : BLValue
{
    private readonly BLValue _array;
    private readonly ArrayType _t;
    private readonly BExpr _index;

    public ElementRef(BLValue array, ArrayType t, BExpr index)
    {
        _array = array;
        _t = t;
        _index = index;
        Type = t.Element;
    }

    public override Loc GetLoc(Ctx c)
    {
        long i = _index.Eval(c).AsLong;
        if (i < _t.Low || i > _t.High)
        {
            // Index out of bounds: the PLC sets %S20 and the access goes nowhere.
            c.Rt.SetSystemBit(20, true);
            return c.Rt.Scratch(Type!);
        }
        return Mem.Element(_array.GetLoc(c), _t, (int)(i - _t.Low));
    }
}

/// <summary>One bit of an integer variable: MyWord.3 or %MW10.3.</summary>
internal sealed class BitRef : BLValue
{
    private readonly BLValue _target;
    private readonly int _bit;

    public BitRef(BLValue target, int bit)
    {
        _target = target;
        _bit = bit;
        Type = ElementaryType.Of(ElemKind.Bool);
    }

    public override Loc GetLoc(Ctx c)
    {
        var l = _target.GetLoc(c);
        return l with { Addr = l.Addr + _bit / 8, Bit = _bit % 8 };
    }
}

internal sealed class UnaryExpr : BExpr
{
    private readonly bool _not;
    private readonly BExpr _x;

    public UnaryExpr(bool not, BExpr x)
    {
        _not = not;
        _x = x;
        Type = x.Type;
    }

    public override Val Eval(Ctx c)
    {
        var v = _x.Eval(c);
        if (_not)
        {
            if (v.K == VK.Bool || (_x.Elem?.IsBit ?? false)) return Val.B(!v.AsBool);
            long r = ~v.AsLong;
            return Val.Int(_x.Elem is { } et ? Mem.Wrap(r, et) : r);
        }
        if (v.K == VK.Real) return Val.Real(-v.R);
        long n = -v.AsLong;
        return Val.Int(_x.Elem is { IsInteger: true } t ? Mem.Wrap(n, t) : n);
    }
}

internal sealed class BinaryExpr : BExpr
{
    private readonly string _op;
    private readonly BExpr _l, _r;
    private readonly ElementaryType? _wrap;
    private readonly bool _logical;

    public BinaryExpr(string op, BExpr l, BExpr r)
    {
        _op = op;
        _l = l;
        _r = r;
        var lt = l.Elem;
        var rt = r.Elem;
        switch (op)
        {
            case "=": case "<>": case "<": case "<=": case ">": case ">=":
                Type = ElementaryType.Of(ElemKind.Bool);
                break;
            case "AND": case "OR": case "XOR":
                _logical = (lt?.IsBit ?? false) || (rt?.IsBit ?? false) || (lt == null && rt == null);
                Type = _logical ? ElementaryType.Of(ElemKind.Bool) : Wider(lt, rt);
                _wrap = _logical ? null : Elem;
                break;
            case "**":
                Type = ElementaryType.Of(lt?.Kind == ElemKind.LReal || rt?.Kind == ElemKind.LReal ? ElemKind.LReal : ElemKind.Real);
                break;
            default:
                Type = Wider(lt, rt);
                _wrap = Elem is { IsInteger: true } ? Elem : null;
                break;
        }
    }

    private static ElementaryType? Wider(ElementaryType? a, ElementaryType? b)
    {
        if (a == null) return b is { IsBit: false } ? b : null;
        if (b == null) return a.IsBit ? null : a;
        if (a.IsReal || b.IsReal) return a.Kind == ElemKind.LReal || b.Kind == ElemKind.LReal ? ElementaryType.Of(ElemKind.LReal) : ElementaryType.Of(ElemKind.Real);
        if (a.Kind == ElemKind.Time || b.Kind == ElemKind.Time) return ElementaryType.Of(ElemKind.Time);
        if (a.IsString) return a;
        if (a.IsBit && b.IsBit) return a;
        return a.Size >= b.Size ? a : b;
    }

    public override Val Eval(Ctx c)
    {
        // Short-circuit is not IEC semantics, but both operands are side-effect free expressions here.
        var a = _l.Eval(c);
        var b = _r.Eval(c);
        switch (_op)
        {
            case "AND": return _logical ? Val.B(a.AsBool && b.AsBool) : W(a.AsLong & b.AsLong);
            case "OR": return _logical ? Val.B(a.AsBool || b.AsBool) : W(a.AsLong | b.AsLong);
            case "XOR": return _logical ? Val.B(a.AsBool ^ b.AsBool) : W(a.AsLong ^ b.AsLong);
            case "=": return Val.B(Compare(a, b) == 0);
            case "<>": return Val.B(Compare(a, b) != 0);
            case "<": return Val.B(Compare(a, b) < 0);
            case "<=": return Val.B(Compare(a, b) <= 0);
            case ">": return Val.B(Compare(a, b) > 0);
            case ">=": return Val.B(Compare(a, b) >= 0);
            case "**": return Val.Real(Math.Pow(a.AsDouble, b.AsDouble));
        }
        bool real = a.K == VK.Real || b.K == VK.Real || (Elem?.IsReal ?? false);
        if (_op == "+" && (a.K == VK.Str || b.K == VK.Str)) return Val.Str(a.AsString + b.AsString);
        if (real)
        {
            double x = a.AsDouble, y = b.AsDouble;
            switch (_op)
            {
                case "+": return R(x + y);
                case "-": return R(x - y);
                case "*": return R(x * y);
                case "/":
                    if (y == 0) c.Rt.SetSystemBit(18, true);
                    return R(x / y);
                case "MOD":
                    if (y == 0) { c.Rt.SetSystemBit(18, true); return R(0); }
                    return R(Math.IEEERemainder(x, y));
            }
        }
        long p = a.AsLong, q = b.AsLong;
        switch (_op)
        {
            case "+": return W(unchecked(p + q));
            case "-": return W(unchecked(p - q));
            case "*": return W(unchecked(p * q));
            case "/":
                if (q == 0) { c.Rt.SetSystemBit(18, true); return W(0); }
                return W(p / q);
            case "MOD":
                if (q == 0) { c.Rt.SetSystemBit(18, true); return W(0); }
                return W(p % q);
        }
        throw new PlcHaltException($"Unknown operator {_op}.");
    }

    private Val W(long v) => Val.Int(_wrap != null ? Mem.Wrap(v, _wrap) : v);

    private Val R(double v) => Val.Real(Elem?.Kind == ElemKind.Real ? (float)v : v);

    private static int Compare(Val a, Val b)
    {
        if (a.K == VK.Str || b.K == VK.Str) return string.CompareOrdinal(a.AsString, b.AsString);
        if (a.K == VK.Real || b.K == VK.Real) return a.AsDouble.CompareTo(b.AsDouble);
        return a.AsLong.CompareTo(b.AsLong);
    }
}

internal sealed class FuncExpr : BExpr
{
    private readonly PlcFunction _f;
    private readonly BExpr[] _args;

    public FuncExpr(PlcFunction f, BExpr[] args, PlcType? type)
    {
        _f = f;
        _args = args;
        Type = type;
    }

    public override Val Eval(Ctx c)
    {
        // A fresh array per call keeps nested calls of the same function safe.
        var values = new Val[_args.Length];
        for (int i = 0; i < _args.Length; i++) values[i] = _args[i].Eval(c);
        var r = _f.Invoke(c, values);
        return Type is ElementaryType et ? Mem.Coerce(r, et) : r;
    }
}

// ---- Statements ----

internal enum Flow { Next, Exit, Return }

internal abstract class Statement
{
    public int Line { get; set; }
    public abstract Flow Exec(Ctx c);

    public static Flow Run(List<Statement> body, Ctx c)
    {
        for (int i = 0; i < body.Count; i++)
        {
            var f = body[i].Exec(c);
            if (f != Flow.Next) return f;
        }
        return Flow.Next;
    }
}

internal sealed class AssignStmt(BLValue target, BExpr value) : Statement
{
    public override Flow Exec(Ctx c)
    {
        if (target.Type is ElementaryType et)
        {
            Mem.Write(target.GetLoc(c), et, Mem.Coerce(value.Eval(c), et));
        }
        else if (value is BLValue src)
        {
            Mem.Copy(src.GetLoc(c), target.GetLoc(c), target.Type!);
        }
        return Flow.Next;
    }
}

internal sealed class ExprStmt(BExpr e) : Statement
{
    public override Flow Exec(Ctx c)
    {
        e.Eval(c);
        return Flow.Next;
    }
}

internal sealed class IfStmt(List<(BExpr Cond, List<Statement> Body)> branches, List<Statement>? otherwise) : Statement
{
    public override Flow Exec(Ctx c)
    {
        foreach (var (cond, body) in branches)
            if (cond.Eval(c).AsBool) return Run(body, c);
        return otherwise != null ? Run(otherwise, c) : Flow.Next;
    }
}

internal sealed class CaseStmt(BExpr selector, List<(List<(long From, long To)> Ranges, List<Statement> Body)> branches, List<Statement>? otherwise) : Statement
{
    public override Flow Exec(Ctx c)
    {
        long v = selector.Eval(c).AsLong;
        foreach (var (ranges, body) in branches)
            foreach (var (from, to) in ranges)
                if (v >= from && v <= to) return Run(body, c);
        return otherwise != null ? Run(otherwise, c) : Flow.Next;
    }
}

internal sealed class ForStmt(BLValue var, BExpr from, BExpr to, BExpr? by, List<Statement> body) : Statement
{
    public override Flow Exec(Ctx c)
    {
        long step = by?.Eval(c).AsLong ?? 1;
        if (step == 0) throw new PlcHaltException($"Line {Line}: FOR loop with a step of 0 never ends.");
        var.Store(c, from.Eval(c));
        while (true)
        {
            long i = var.Eval(c).AsLong;
            long end = to.Eval(c).AsLong;
            if (step > 0 ? i > end : i < end) break;
            c.Tick();
            var f = Run(body, c);
            if (f == Flow.Exit) break;
            if (f == Flow.Return) return f;
            var.Store(c, Val.Int(var.Eval(c).AsLong + step));
            // A loop variable that wraps at its type's limit would never pass the end value.
            if (step > 0 ? var.Eval(c).AsLong < i : var.Eval(c).AsLong > i) break;
        }
        return Flow.Next;
    }
}

internal sealed class WhileStmt(BExpr cond, List<Statement> body) : Statement
{
    public override Flow Exec(Ctx c)
    {
        while (cond.Eval(c).AsBool)
        {
            c.Tick();
            var f = Run(body, c);
            if (f == Flow.Exit) break;
            if (f == Flow.Return) return f;
        }
        return Flow.Next;
    }
}

internal sealed class RepeatStmt(List<Statement> body, BExpr until) : Statement
{
    public override Flow Exec(Ctx c)
    {
        do
        {
            c.Tick();
            var f = Run(body, c);
            if (f == Flow.Exit) break;
            if (f == Flow.Return) return f;
        } while (!until.Eval(c).AsBool);
        return Flow.Next;
    }
}

internal sealed class ExitStmt : Statement
{
    public override Flow Exec(Ctx c) => Flow.Exit;
}

internal sealed class ReturnStmt : Statement
{
    public override Flow Exec(Ctx c) => Flow.Return;
}

/// <summary>Calls a subroutine (SR) section.</summary>
internal sealed class SrCallStmt(PlcRuntime rt, string name) : Statement
{
    public override Flow Exec(Ctx c)
    {
        c.Tick();
        rt.RunSubroutine(name, c);
        return Flow.Next;
    }
}

/// <summary>The view a native standard block has of its instance.</summary>
internal sealed class FbCall(Ctx ctx, FbType type, Loc instance)
{
    public Ctx Ctx { get; } = ctx;
    public long NowMs => Ctx.NowMs;

    private Loc At(string name, out ElementaryType et)
    {
        var f = type.Field(name) ?? throw new PlcHaltException($"{type.Name} has no {name}.");
        et = (ElementaryType)f.Type;
        return instance.Offset(f.Offset);
    }

    public bool B(string name) => Mem.Read(At(name, out var t), t).AsBool;
    public long I(string name) => Mem.Read(At(name, out var t), t).AsLong;
    public Val V(string name) => Mem.Read(At(name, out var t), t);

    public void Set(string name, bool v) => Set(name, Val.B(v));
    public void Set(string name, long v) => Set(name, Val.Int(v));

    public void Set(string name, Val v)
    {
        var l = At(name, out var t);
        Mem.Write(l, t, Mem.Coerce(v, t));
    }

    /// <summary>True when the input field exists (CTUD and friends share code with simpler blocks).</summary>
    public bool Has(string name) => type.Field(name) != null;
}

/// <summary>Calls a function block instance: copies inputs in, runs the block, copies outputs out.</summary>
internal sealed class FbCallStmt(BLValue instance, FbType type, List<(PlcField Field, BExpr Value)> inputs,
    List<(PlcField Field, BLValue Target, bool Negate)> outputs, List<(PlcField Field, BLValue Actual)> inOuts) : Statement
{
    public override Flow Exec(Ctx c)
    {
        c.Tick();
        var inst = instance.GetLoc(c);
        foreach (var (field, value) in inputs)
        {
            var l = inst.Offset(field.Offset);
            if (field.Type is ElementaryType et) Mem.Write(l, et, Mem.Coerce(value.Eval(c), et));
            else if (value is BLValue src) Mem.Copy(src.GetLoc(c), l, field.Type);
        }
        foreach (var (field, actual) in inOuts) Mem.Copy(actual.GetLoc(c), inst.Offset(field.Offset), field.Type);

        Invoke(c, type, inst);

        foreach (var (field, actual) in inOuts) Mem.Copy(inst.Offset(field.Offset), actual.GetLoc(c), field.Type);
        foreach (var (field, target, negate) in outputs)
        {
            var l = inst.Offset(field.Offset);
            if (field.Type is ElementaryType et)
            {
                var v = Mem.Read(l, et);
                target.Store(c, negate ? Val.B(!v.AsBool) : v);
            }
            else Mem.Copy(l, target.GetLoc(c), field.Type);
        }
        return Flow.Next;
    }

    public static void Invoke(Ctx c, FbType type, Loc inst)
    {
        if (type.Native != null)
        {
            type.Native(new FbCall(c, type, inst));
            return;
        }
        if (type.Body == null) return;
        var saved = c.Instance;
        c.Instance = inst;
        try { Statement.Run(type.Body, c); }
        finally { c.Instance = saved; }
    }
}
