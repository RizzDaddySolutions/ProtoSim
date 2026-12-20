using System.Globalization;

namespace ProtoSim.Protocols.Modicon.Plc;

public sealed partial class PlcRuntime
{
    /// <summary>Turns a syntax tree into executable code, resolving every name against the project.</summary>
    internal sealed class Binder(PlcRuntime rt, FbType? dfb)
    {
        public List<Statement> Bind(List<St> statements)
        {
            foreach (var s in statements)
                if (s is LabelSt or JumpSt) throw new PlcCompileException("JUMP and labels aren't supported.", s.Line);
            return statements.Select(BindStatement).ToList();
        }

        private List<Statement> Block(List<St> body) => body.Select(BindStatement).ToList();

        private Statement BindStatement(St s)
        {
            Statement result = s switch
            {
                AssignSt a => BindAssign(a),
                CallSt c => BindCall(c.Call),
                IfSt i => new IfStmt(i.Branches.Select(b => (Condition(b.Cond), Block(b.Body))).ToList(), i.Else == null ? null : Block(i.Else)),
                CaseSt c => BindCase(c),
                ForSt f => new ForStmt(Integer(BindLValue(f.Var), f.Line), BindExpr(f.From), BindExpr(f.To), f.By == null ? null : BindExpr(f.By), Block(f.Body)),
                WhileSt w => new WhileStmt(Condition(w.Cond), Block(w.Body)),
                RepeatSt r => new RepeatStmt(Block(r.Body), Condition(r.Until)),
                ExitSt => new ExitStmt(),
                ReturnSt => new ReturnStmt(),
                _ => throw new PlcCompileException("JUMP and labels aren't supported.", s.Line),
            };
            return SetLine(result, s.Line);
        }

        private static Statement SetLine(Statement st, int line)
        {
            st.Line = line;
            return st;
        }

        private static BLValue Integer(BLValue v, int line) =>
            v.Type is ElementaryType { IsInteger: true } ? v : throw new PlcCompileException("A FOR loop variable must be an integer.", line);

        private BExpr Condition(Ex e) => BindExpr(e);

        private Statement BindAssign(AssignSt a)
        {
            var target = BindLValue(a.Target);
            var value = BindExpr(a.Value);
            if (target.Type is not ElementaryType)
            {
                if (value is not BLValue src || src.Type?.Name != target.Type?.Name || src.Type!.Size != target.Type!.Size)
                    throw new PlcCompileException($"Can't assign {Describe(value.Type)} to a {target.Type?.Name}.", a.Line);
            }
            else if (value.Type is { } vt and not ElementaryType)
            {
                throw new PlcCompileException($"Can't assign a {vt.Name} to a {target.Type.Name}.", a.Line);
            }
            return new AssignStmt(target, value);
        }

        private static string Describe(PlcType? t) => t == null ? "a value" : $"a {t.Name}";

        private Statement BindCase(CaseSt c)
        {
            var sel = BindExpr(c.Selector);
            var branches = new List<(List<(long, long)>, List<Statement>)>();
            foreach (var (labels, body) in c.Branches)
            {
                var ranges = labels.Select(l =>
                {
                    long from = Constant(l.From);
                    long to = l.To == null ? from : Constant(l.To);
                    return (from, to);
                }).ToList();
                branches.Add((ranges, Block(body)));
            }
            return new CaseStmt(sel, branches, c.Else == null ? null : Block(c.Else));
        }

        private long Constant(Ex e)
        {
            var b = BindExpr(e);
            if (b is LitExpr lit) return lit.Value.AsLong;
            throw new PlcCompileException("CASE labels must be constant numbers.", e.Line);
        }

        // ---- Calls ----

        private Statement BindCall(CallEx call)
        {
            if (call.Target is NameEx n)
            {
                if (dfb?.Field(n.Name) == null && !rt.TryGlobal(n.Name, out _))
                {
                    if (rt.IsSubroutine(n.Name)) return new SrCallStmt(rt, n.Name);
                    if (n.Name.Equals("SET", StringComparison.OrdinalIgnoreCase) || n.Name.Equals("RESET", StringComparison.OrdinalIgnoreCase))
                    {
                        if (call.Args.Count != 1) throw new PlcCompileException($"{n.Name} takes one variable.", call.Line);
                        var target = BindLValue(call.Args[0].Value);
                        return new AssignStmt(target, new LitExpr(Val.B(n.Name.Equals("SET", StringComparison.OrdinalIgnoreCase)), ElementaryType.Of(ElemKind.Bool)));
                    }
                    return new ExprStmt(BindFunction(n.Name, call));
                }
            }
            var inst = BindLValue(call.Target);
            if (inst.Type is not FbType fb) throw new PlcCompileException($"'{Text(call.Target)}' is a {inst.Type?.Name}, not a function block instance.", call.Line);
            return BindFbCall(inst, fb, call);
        }

        private Statement BindFbCall(BLValue inst, FbType fb, CallEx call)
        {
            var inputs = new List<(PlcField, BExpr)>();
            var outputs = new List<(PlcField, BLValue, bool)>();
            var inOuts = new List<(PlcField, BLValue)>();
            int positional = 0;
            var order = fb.Inputs.Concat(fb.InOuts).Concat(fb.Outputs).ToList();
            foreach (var arg in call.Args)
            {
                string name;
                if (arg.Name == null)
                {
                    if (positional >= order.Count) throw new PlcCompileException($"Too many arguments for {fb.Name}.", call.Line);
                    name = order[positional++];
                }
                else name = arg.Name;
                var field = fb.Field(name) ?? throw new PlcCompileException($"{fb.Name} has no parameter {name}.", call.Line);
                var kind = fb.KindOf(name);
                if (arg.IsOutput || kind == FbParameterKind.Output)
                {
                    if (kind != FbParameterKind.Output) throw new PlcCompileException($"{name} isn't an output of {fb.Name}; use := for inputs.", call.Line);
                    if (arg.Value is LitEx) continue; // "Q =>" with nothing after it
                    outputs.Add((field, BindLValue(arg.Value), arg.Negated));
                }
                else if (kind == FbParameterKind.InOut)
                {
                    inOuts.Add((field, BindLValue(arg.Value)));
                }
                else if (kind == FbParameterKind.Input)
                {
                    inputs.Add((field, BindExpr(arg.Value)));
                }
                else throw new PlcCompileException($"{name} isn't a parameter of {fb.Name}.", call.Line);
            }
            return new FbCallStmt(inst, fb, inputs, outputs, inOuts);
        }

        private static readonly Dictionary<string, string[]> FormalOrder = new(StringComparer.OrdinalIgnoreCase)
        {
            ["LIMIT"] = ["MN", "IN", "MX"],
            ["SEL"] = ["G", "IN0", "IN1"],
            ["SHL"] = ["IN", "N"],
            ["SHR"] = ["IN", "N"],
            ["ROL"] = ["IN", "N"],
            ["ROR"] = ["IN", "N"],
            ["LEFT"] = ["IN", "L"],
            ["RIGHT"] = ["IN", "L"],
            ["MID"] = ["IN", "L", "P"],
            ["DELETE"] = ["IN", "L", "P"],
            ["INSERT"] = ["IN1", "IN2", "P"],
            ["FIND"] = ["IN1", "IN2"],
        };

        private FuncExpr BindFunction(string name, CallEx call)
        {
            var args = call.Args.Where(a => !a.IsOutput).ToList();
            if (args.Any(a => a.Name != null))
            {
                // Formal call: put the arguments in the function's order.
                if (FormalOrder.TryGetValue(name, out var order))
                    args = args.OrderBy(a => a.Name == null ? -1 : Array.FindIndex(order, o => o.Equals(a.Name, StringComparison.OrdinalIgnoreCase))).ToList();
                else
                    args = args.OrderBy(a => SortKey(a.Name)).ToList();
            }
            var bound = args.Select(a => BindExpr(a.Value)).ToArray();
            var types = bound.Select(b => b.Type).ToList();
            var f = PlcLibrary.Find(name, types);
            if (f == null)
            {
                if (PlcLibrary.IsBlock(name) || rt._dfbSources.ContainsKey(name))
                    throw new PlcCompileException($"{name} is a function block: declare an instance variable of type {name} and call that instance.", call.Line);
                throw new PlcCompileException($"Unknown function or variable '{name}'.", call.Line);
            }
            if (bound.Length < f.MinArgs || bound.Length > f.MaxArgs)
                throw new PlcCompileException($"{name} takes {(f.MinArgs == f.MaxArgs ? f.MinArgs.ToString(CultureInfo.InvariantCulture) : $"{f.MinArgs} to {f.MaxArgs}")} arguments, not {bound.Length}.", call.Line);
            return new FuncExpr(f, bound, f.ResultType(types));
        }

        private static int SortKey(string? name)
        {
            if (name == null) return -1;
            var digits = new string(name.Where(char.IsDigit).ToArray());
            return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0;
        }

        // ---- Expressions ----

        public BExpr BindExpr(Ex e)
        {
            switch (e)
            {
                case LitEx lit:
                    return new LitExpr(lit.Value, lit.Type is { } k ? ElementaryType.Of(k) : lit.Value.K switch
                    {
                        VK.Real => ElementaryType.Of(ElemKind.Real),
                        VK.Bool => ElementaryType.Of(ElemKind.Bool),
                        VK.Str => ElementaryType.Of(ElemKind.String),
                        _ => null,
                    });
                case UnaryEx u:
                {
                    var x = BindExpr(u.Operand);
                    if (x is LitExpr l && u.Op == Tk.Ident && l.Value.K == VK.Bool) return new LitExpr(Val.B(!l.Value.AsBool), l.Type);
                    return new UnaryExpr(u.Op == Tk.Ident, x);
                }
                case BinaryEx b:
                {
                    var l = BindExpr(b.Left);
                    var r = BindExpr(b.Right);
                    var be = new BinaryExpr(b.Op, l, r);
                    // Fold constant arithmetic so CASE labels such as 2*5 work.
                    if (l is LitExpr && r is LitExpr && b.Op is "+" or "-" or "*" or "/" or "MOD" or "AND" or "OR" or "XOR")
                        return new LitExpr(be.Eval(new Ctx(rt)), be.Type);
                    return be;
                }
                case CallEx c:
                {
                    if (c.Target is NameEx n && dfb?.Field(n.Name) == null && !rt.TryGlobal(n.Name, out _)) return BindFunction(n.Name, c);
                    throw new PlcCompileException($"A function block call can't be used inside an expression; call '{Text(c.Target)}' on its own line and read its outputs.", c.Line);
                }
                default:
                    return BindLValue(e);
            }
        }

        public BLValue BindLValue(Ex e)
        {
            switch (e)
            {
                case NameEx n:
                {
                    if (dfb?.Field(n.Name) is { } field) return new LocalRef(field);
                    if (rt.TryGlobal(n.Name, out var g)) return new FixedRef(g.Loc, g.Type);
                    throw new PlcCompileException($"Unknown variable '{n.Name}'.", n.Line);
                }
                case DirectEx d:
                {
                    var loc = rt.ResolveDirect(d.Address, out var type);
                    return new FixedRef(loc, type);
                }
                case MemberEx m:
                {
                    var target = BindLValue(m.Target);
                    if (target.Type is StructType st)
                    {
                        var f = st.Field(m.Member) ?? throw new PlcCompileException($"{st.Name} has no member '{m.Member}'.", m.Line);
                        return new MemberRef(target, f);
                    }
                    if (target.Type is ElementaryType { IsInteger: true } it && int.TryParse(m.Member, NumberStyles.None, CultureInfo.InvariantCulture, out int bit))
                    {
                        if (bit >= it.Bits) throw new PlcCompileException($"A {it.Name} has no bit {bit}.", m.Line);
                        if (target is FixedRef fr && fr.GetLoc(null!).Space is BitSpace)
                            throw new PlcCompileException("Bit access isn't possible on a bit address.", m.Line);
                        return new BitRef(target, bit);
                    }
                    throw new PlcCompileException($"'{Text(m.Target)}' has no member '{m.Member}'.", m.Line);
                }
                case IndexEx ix:
                {
                    var target = BindLValue(ix.Target);
                    foreach (var index in ix.Indexes)
                    {
                        if (target.Type is not ArrayType at) throw new PlcCompileException($"'{Text(ix.Target)}' isn't an array (or has fewer dimensions).", ix.Line);
                        target = new ElementRef(target, at, BindExpr(index));
                    }
                    return target;
                }
            }
            throw new PlcCompileException("Expected a variable.", e.Line);
        }

        private static string Text(Ex e) => e switch
        {
            NameEx n => n.Name,
            DirectEx d => d.Address,
            MemberEx m => Text(m.Target) + "." + m.Member,
            IndexEx i => Text(i.Target) + "[...]",
            _ => "expression",
        };
    }
}
