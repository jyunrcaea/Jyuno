using System.Diagnostics;
using System.Reflection;
using Jyuno.Execution;
using Jyuno.Semantics;
using Jyuno.Syntax;

namespace Jyuno.Interpret;

/// <summary>
/// Interpret 엔진: 마무리된 트리를 타입별 노드(<see cref="Node{T}"/>)로 바꿔서 실행합니다.
/// 함수는 처음 불릴 때 바꿉니다. IL을 만들지 않으므로 JIT를 쓸수 없는 곳(iOS, IL2CPP)에서도 돕니다.
/// </summary>
sealed class Interpreter : Backend
{
    readonly ScriptProgram program;
    readonly ExecContext ctx;
    readonly Dictionary<FunctionInstance , FunctionCode> codes = new();
    readonly Dictionary<UnitInfo , FunctionCode> unitCodes = new();
    readonly Dictionary<MethodInfo , Delegate> methods = new();

    public Interpreter(ScriptProgram program , ExecContext ctx)
    {
        this.program = program;
        this.ctx = ctx;
    }

    // ================= 실행 =================

    public override object? RunUnit(ExecContext ctx , UnitInfo unit)
    {
        var code = UnitCode(unit);
        var frame = new Frame<object?>(code.SlotCount , ctx);
        code.InitLocals(frame);
        ctx.Position = unit.Base;
        code.Body.Exec(frame);
        return frame.Ret;
    }

    /// <summary>import: 한번만 실행 (여러 스레드가 함께 import하면 한쪽이 다 실행할 때까지 기다림)</summary>
    public void RunImport(ExecContext ctx , UnitInfo unit)
    {
        var gate = ctx.EnterLock(ctx.Main.ImportLock);
        try
        {
            if (!ctx.Executed.Add(unit))
                return;
            int line = ctx.Position;
            RunUnit(ctx , unit);
            ctx.Position = line;
        }
        finally
        {
            ctx.ExitLock(gate);
        }
    }

    public override Delegate GetDelegate(FunctionInstance inst , object home)
    {
        var thunk = makeThunk(inst.FuncType , Code(inst));
        thunk.Copies = inst.CopyParams;
        thunk.Home = home;
        return thunk.Make();
    }

    public override Delegate GetMethod(FunctionInstance inst) => throw new NotSupportedException();

    Thunk makeThunk(FuncType type , FunctionCode code)
    {
        var ps = type.Params.Select(p => p.Find().Clr).ToList();
        var ret = type.Return.Find();
        Type thunkType;
        if (Unifier.IsVoid(ret))
            thunkType = ps.Count == 0 ? Arity.ThunkAction[0] : Arity.ThunkAction[ps.Count].MakeGenericType(ps.ToArray());
        else
            thunkType = Arity.ThunkFunc[ps.Count].MakeGenericType(ps.Append(ret.Clr).ToArray());
        var thunk = (Thunk)Activator.CreateInstance(thunkType)!;
        thunk.Code = code;
        return thunk;
    }

    // ================= 미리 계산 (constexpr) =================

    // 계산 하나의 단계와 한번 컴파일하는 동안의 모든 계산의 단계
    const long FoldFuel = 10_000_000;
    internal const long FoldBudget = 10 * FoldFuel;
    // 한번 컴파일하는 동안의 모든 계산의 시간
    static readonly long foldTime = 10 * Stopwatch.Frequency;

    // 미리 계산을 하는 중
    bool folding;
    // 지금 계산에 준 단계 (FoldBudget에서 아직 빼지 않음)
    long granted;

    /// <summary>
    /// 미리 계산 하나. 계산하다가 아직 마무리하지 않은 함수를 부르면 그 함수의 상수를 먼저 계산하므로 (<see cref="ScriptProgram.EnsureFinalized"/>)
    /// 계산 안에서 다른 계산이 시작될수 있음. 안쪽 계산은 단계를 따로 받고, 끝나면 바깥 계산의 남은 단계와 메모리 사용량으로 되돌림:
    /// 바깥의 한도가 꺼지지 않고, 함수를 어떤 순서로 선언했는지에 따라 바깥의 결과가 달라지지도 않음.
    /// 모든 계산의 단계(<see cref="FoldBudget"/>)와 시간은 겹친 것까지 한번씩만 셈
    /// </summary>
    static object? fold(ScriptProgram program , Func<Interpreter , object?> work)
    {
        var interp = program.FoldInterpreter ??= new Interpreter(program , new ExecContext(program.Runtime) { Program = program , Mode = ExecutionMode.Interpret });
        var ctx = interp.ctx;
        bool nested = interp.folding;
        long started = Stopwatch.GetTimestamp() , left = ctx.Fuel;
        int position = ctx.Position;
        var meter = ctx.Meter;
        if (nested)
            program.FoldBudget -= interp.granted - Math.Max(0 , left);
        ctx.Fuel = interp.granted = Math.Clamp(program.FoldBudget , 0 , FoldFuel);
        if (nested)
            // 시간의 한도는 바깥 계산의 것을 그대로 씀. 메모리는 바깥이 쓴 만큼에서 이어서 셈 (겹칠 때마다 한도만큼 더 쓰지 못하게)
            ctx.Meter = meter?.Fork();
        else
        {
            interp.folding = true;
            ctx.FoldDeadline = started + foldTime - program.FoldTime;
            ctx.Begin(default);
            ctx.Out = TextWriter.Null;
            ctx.In = TextReader.Null;
        }
        // 라이브러리 함수가 계산 단계와 메모리 한도를 이 문맥에서 셈
        var outer = ExecContext.Current;
        ExecContext.Current = ctx;
        try
        {
            return work(interp);
        }
        finally
        {
            ExecContext.Current = outer;
            program.FoldBudget -= interp.granted - Math.Max(0 , ctx.Fuel);
            if (nested)
            {
                ctx.Fuel = interp.granted = Math.Clamp(left , 0 , Math.Max(0 , program.FoldBudget));
                ctx.Meter = meter;
                ctx.Position = position;
            }
            else
            {
                program.FoldTime += Stopwatch.GetTimestamp() - started;
                ctx.Fuel = -1;
                ctx.End();
                interp.folding = false;
            }
        }
    }

    /// <summary>constexpr 함수를 상수 인자로 실행</summary>
    public static object? Fold(ScriptProgram program , FunctionInstance inst , object?[] args) => fold(program , interp => {
        var argInits = new ArgInit[args.Length];
        for (int i = 0 ; i < args.Length ; i++)
        {
            var t = inst.ParamTypes[i].Clr;
            var value = make(typeof(Const<>) , new[] { t } , args[i]);
            argInits[i] = (ArgInit)Activator.CreateInstance(typeof(ArgInit<>).MakeGenericType(t) , value)!;
        }
        var node = make(typeof(CallScript<>) , new[] { nodeType(inst.ReturnType.Clr) } , interp , inst , argInits);
        return node.Box(new Frame(0 , interp.ctx));
    });

    /// <summary>상수만으로 된 식을 계산</summary>
    public static object? Evaluate(ScriptProgram program , BExpr e) => fold(program , interp => {
        var body = new Body { Unit = null! , Ret = typeof(object) };
        var node = interp.expr(e , body);
        return node.Box(new Frame(body.Count , interp.ctx));
    });

    // ================= 컴파일 =================

    /// <summary>본문 하나를 컴파일하는 동안의 상태 (변수의 자리)</summary>
    sealed class Body
    {
        public readonly Dictionary<VariableSymbol , int> Slots = new();
        public int Count;
        public UnitInfo Unit = null!;
        /// <summary>이 파일의 위치가 시작하는 값 (<see cref="UnitInfo.Base"/>)</summary>
        public int Base => Unit?.Base ?? 0;
        public Type Ret = typeof(object);
        public readonly Dictionary<BExpr , Node> Subst = new(RefEq.Instance);
        /// <summary>yield 블록 안 (문장마다 확인 지점)</summary>
        public int Yield;
        public int Add(VariableSymbol v)
        {
            Slots[v] = Count;
            return Count++;
        }
        public int Temp() => Count++;
    }

    public FunctionCode Code(FunctionInstance inst)
    {
        lock (codes)
        {
            if (codes.TryGetValue(inst , out var code))
                return code;
            program.EnsureFinalized(inst);
            code = new FunctionCode { Name = inst.Symbol.FullName , Unit = inst.Symbol.Unit };
            codes[inst] = code;
            compileBody(code , inst.Body , inst.Block , inst.Params , Array.Empty<VariableSymbol>() , inst.ReturnType.Clr);
            return code;
        }
    }

    public FunctionCode UnitCode(UnitInfo unit)
    {
        lock (codes)
        {
            if (unitCodes.TryGetValue(unit , out var code))
                return code;
            code = new FunctionCode { Name = unit.ToString() , Unit = unit };
            unitCodes[unit] = code;
            compileBody(code , unit.TopLevel , unit.Block , Array.Empty<VariableSymbol>() , Array.Empty<VariableSymbol>() , typeof(object));
            return code;
        }
    }

    void compileBody(FunctionCode code , BodyInfo info , BBlock block , IReadOnlyList<VariableSymbol> parameters ,
        IReadOnlyList<VariableSymbol> captures , Type ret)
    {
        var body = new Body { Unit = info.Unit , Ret = ret };
        foreach (var c in captures)
            body.Add(c);
        code.FirstParam = body.Count;
        foreach (var p in parameters)
            body.Add(p);
        var localSlots = new List<int>();
        var makers = new List<CellMaker>();
        foreach (var v in info.Locals)
        {
            if (body.Slots.ContainsKey(v))
                continue;
            int slot = body.Add(v);
            if (!v.BlockScoped)
            {
                localSlots.Add(slot);
                makers.Add(CellMaker.For(v.Type.Find().Clr));
            }
        }
        code.LocalSlots = localSlots.ToArray();
        code.LocalMakers = makers.ToArray();
        code.Body = this.block(block , body);
        code.SlotCount = body.Count;
    }

    static Node make(Type def , Type[] args , params object?[] ctorArgs) =>
        (Node)Activator.CreateInstance(def.MakeGenericType(args) , ctorArgs)!;

    static SNode makeS(Type def , Type[] args , params object?[] ctorArgs) =>
        (SNode)Activator.CreateInstance(def.MakeGenericType(args) , ctorArgs)!;

    static Type nodeType(Type clr) => clr == typeof(void) ? typeof(object) : clr;

    static Type? inner(Type t) => Nullable.GetUnderlyingType(t);

    // ---------- 문장 ----------
    SNode block(BBlock b , Body body)
    {
        var list = new SNode[b.Statements.Count];
        for (int i = 0 ; i < list.Length ; i++)
        {
            list[i] = stmt(b.Statements[i] , body);
            list[i].Line = b.Statements[i].Line + body.Base;
        }
        SNode result = body.Yield > 0 ? new SafeBlock(list) { Line = b.Line + body.Base } : new Block(list) { Line = b.Line + body.Base };
        return result;
    }

    SNode stmt(BStmt s , Body body)
    {
        ExecContext.EnsureStack();
        switch (s)
        {
            case BBlock b:
                return block(b , body);
            case BExprStmt e:
                return new ExprStmt(expr(e.Expr , body));
            case BAssign a:
                return assign(a , body);
            case BIf i:
                return new If(expr(i.Condition , body) , block(i.Then , body) , i.Else is null ? null! : stmt(i.Else , body));
            case BWhile w:
                return new While(expr(w.Condition , body) , block(w.Body , body)) { Line = w.Line + body.Base };
            case BRepeat r:
                return new Repeat(expr(r.Count , body) , block(r.Body , body));
            case BFor f:
            {
                int slot = body.Slots[f.Variable];
                var source = expr(f.Source , body);
                var inner = block(f.Body , body);
                var clr = f.Source.Clr;
                return f.Kind switch {
                    ForKind.String => new ForString(source , slot , inner),
                    ForKind.Array => makeS(typeof(ForArray<>) , new[] { clr.GetElementType()! } , source , slot , inner , f.CopyElement),
                    _ => makeS(typeof(ForList<>) , new[] { clr.GetGenericArguments()[0] } , source , slot , inner , f.CopyElement)
                };
            }
            case BBreak:
                return new Break();
            case BContinue:
                return new Continue();
            case BReturn ret:
                if (ret.Value is null)
                    return new ReturnVoid();
                return makeS(typeof(ReturnValue<>) , new[] { body.Ret } , expr(ret.Value , body));
            case BThrow th:
                return th.Rethrow ? new Rethrow(expr(th.Value! , body)) : new Throw(expr(th.Value! , body));
            case BTry t:
            {
                var tryBody = block(t.Body , body);
                SNode? handler = t.Catch is null ? null : block(t.Catch , body);
                int slot = t.CatchVariable is null ? -1 : body.Slots[t.CatchVariable];
                SNode? fin = t.Finally is null ? null : block(t.Finally , body);
                return new Try(tryBody , handler! , slot , fin! , body.Unit);
            }
            case BTtl t:
                return new Ttl(expr(t.Seconds , body) , block(t.Body , body));
            case BYield y:
            {
                body.Yield++;
                var inner = block(y.Body , body);
                body.Yield--;
                return new YieldBlock(inner);
            }
            case BLock l:
                return new LockBlock(l.Target is null ? null : expr(l.Target , body) , block(l.Body , body));
            case BImport imp:
                return imp.Unit is not null ? new Import(this , imp.Unit) : new ImportPath(this , expr(imp.Path! , body) , imp.Importer);
            default:
                throw new InvalidOperationException("알수 없는 문장: " + s.GetType().Name);
        }
    }

    SNode assign(BAssign a , Body body)
    {
        switch (a.Target)
        {
            case BVar v:
            {
                var t = v.Clr;
                var value = expr(a.Value , body);
                if (v.Symbol.Scope == VarScope.Global)
                    return makeS(typeof(AssignGlobal<>) , new[] { t } , program.SlotOf(v.Symbol) , value);
                return makeS(typeof(AssignLocal<>) , new[] { t } , body.Slots[v.Symbol] , value);
            }
            case BProperty p:
                return makeS(typeof(AssignProperty<>) , new[] { p.Clr } , p.Symbol.Setter , expr(a.Value , body));
            case BIndex ix:
            {
                var container = ix.Target.Clr;
                var target = expr(ix.Target , body);
                var index = expr(ix.Index , body);
                Type def = container.IsArray ? typeof(AssignArray<>) : typeof(AssignList<>);
                var element = container.IsArray ? container.GetElementType()! : container.GetGenericArguments()[0];
                if (!a.Compound)
                    return makeS(def , new[] { element } , target , index , expr(a.Value , body));
                // 복합 대입: 대상과 인덱스를 한번만 계산
                int ts = body.Temp(), xs = body.Temp();
                var setTarget = makeS(typeof(SetTemp<>) , new[] { container } , ts , target);
                var setIndex = makeS(typeof(SetTemp<>) , new[] { typeof(int) } , xs , index);
                var readTarget = make(typeof(Local<>) , new[] { container } , ts);
                var readIndex = make(typeof(Local<>) , new[] { typeof(int) } , xs);
                body.Subst[ix.Target] = readTarget;
                body.Subst[ix.Index] = readIndex;
                var value = expr(a.Value , body);
                body.Subst.Remove(ix.Target);
                body.Subst.Remove(ix.Index);
                var store = makeS(def , new[] { element } , readTarget , readIndex , value);
                setTarget.Line = setIndex.Line = store.Line = a.Line + body.Base;
                return new Block(new[] { setTarget , setIndex , store });
            }
            case BField fl:
            {
                var target = expr(fl.Target , body);
                if (!a.Compound)
                    return makeS(typeof(AssignField<>) , new[] { fl.Clr } , target , fl.Field.Index , expr(a.Value , body));
                // 복합 대입: 객체를 한번만 계산
                int ts = body.Temp();
                var setTarget = makeS(typeof(SetTemp<>) , new[] { typeof(ScriptObject) } , ts , target);
                var readTarget = make(typeof(Local<>) , new[] { typeof(ScriptObject) } , ts);
                body.Subst[fl.Target] = readTarget;
                var value = expr(a.Value , body);
                body.Subst.Remove(fl.Target);
                var store = makeS(typeof(AssignField<>) , new[] { fl.Clr } , readTarget , fl.Field.Index , value);
                setTarget.Line = store.Line = a.Line + body.Base;
                return new Block(new[] { setTarget , store });
            }
            default:
                throw new InvalidOperationException("대입할수 없는 대상");
        }
    }

    // ---------- 식 ----------
    Node expr(BExpr e , Body body)
    {
        ExecContext.EnsureStack();
        if (body.Subst.Count > 0 && body.Subst.TryGetValue(e , out var sub))
            return sub;
        var t = nodeType(e.Clr);
        switch (e)
        {
            case BLiteral lit:
                return make(typeof(Const<>) , new[] { t } , lit.Value);
            case BDefault:
                return make(typeof(DefaultValue<>) , new[] { t });
            case BShape sh:
                return new Const<Library.TypeShape>(Library.TypeShape.From(sh.Of , program.RuntimeClass));
            case BVar v:
                if (v.Symbol.ConstList is ConstantList constants)
                    return make(typeof(ConstCopy<>) , new[] { t } , constants);
                if (v.Symbol.Const && v.Symbol.ConstReady)
                    return make(typeof(Const<>) , new[] { t } , v.Symbol.ConstValue);
                // 검사 중의 미리 계산: 아직 검사하지 않은 const (아래에 선언)를 빈 전역 변수(null)로 읽지 않음
                if (v.Symbol.Const && program.FoldInterpreter == this)
                    throw new JyunoException($"const '{v.Symbol.Name}'의 값을 아직 모릅니다. 쓰는 곳보다 위에 선언하세요.");
                if (v.Symbol.Scope == VarScope.Global)
                    return make(typeof(Global<>) , new[] { t } , program.SlotOf(v.Symbol));
                return make(typeof(Local<>) , new[] { t } , body.Slots[v.Symbol]);
            case BProperty p:
                if (p.Symbol.IsConstant)
                    return make(typeof(Const<>) , new[] { t } , p.Symbol.Constant);
                return make(typeof(PropertyGet<>) , new[] { t } , p.Symbol.Getter);
            case BUnary u:
            {
                var x = expr(u.Operand , body);
                if (u.Op == UnaryOp.Not)
                    return new Not(x);
                if (inner(t) is Type it)
                    return make(typeof(LiftedUnary<>) , new[] { it } , x , OpTable.Unary(u.Op , it , Effects.Overflows(u)));
                return make(typeof(Unary<>) , new[] { t } , x , OpTable.Unary(u.Op , t , Effects.Overflows(u)));
            }
            case BBinary b:
                return binary(b , body);
            case BConditional c:
                return make(typeof(Conditional<>) , new[] { t } , expr(c.Condition , body) , expr(c.WhenTrue , body) , expr(c.WhenFalse , body));
            case BConstList cl:
                return make(typeof(Const<>) , new[] { t } , cl.Value.Shared(cl.Clr));
            case BSwitchValue sv:
                return expr(sv.Operand , body);
            case BThrowValue th:
                return make(typeof(ThrowValue<>) , new[] { t } , expr(th.Value , body));
            case BLet l:
                return make(typeof(Let<,>) , new[] { l.Value.Clr , t } , body.Slots[l.Symbol] , expr(l.Value , body) , expr(l.Body , body));
            case BConvert cv:
                return convert(cv , body);
            case BCall call:
                return this.call(call , body);
            case BFuncValue fv:
            {
                Func<ExecContext , Delegate>? create = fv.Function is { } function ? home => GetDelegate(function , home)
                    : fv.Overload!.NeedsContext ? home => LibraryValue(fv , home) : null;
                return create is null
                    ? make(typeof(Const<>) , new[] { t } , LibraryValue(fv , program))
                    : make(typeof(FunctionValueNode<>) , new[] { t } , fv.Function , create);
            }
            case BLambda l:
                return lambda(l , body);
            case BMember m:
                return member(m , body);
            case BIndex ix:
            {
                var target = expr(ix.Target , body);
                var index = expr(ix.Index , body);
                var ct = ix.Target.Clr;
                if (ct == typeof(string))
                    return new StringGet(target , index);
                if (ct.IsArray)
                    return make(typeof(ArrayGet<>) , new[] { ct.GetElementType()! } , target , index);
                return make(typeof(ListGet<>) , new[] { ct.GetGenericArguments()[0] } , target , index);
            }
            case BList list:
                return make(list.IsArray ? typeof(ArrayLiteral<>) : typeof(ListLiteral<>) , new[] { list.Element.Find().Clr } , (object)list.Items.Select(i => expr(i , body)).ToArray());
            case BNew n:
            {
                var cls = new ClassRef(program , n.Class);
                if (n.Ctor is null)
                    return new NewObject(cls , -1 , null);
                int slot = body.Temp();
                var args = new ArgInit[n.Args.Count + 1];
                args[0] = new ArgInit<ScriptObject>(new Local<ScriptObject>(slot));
                for (int i = 0 ; i < n.Args.Count ; i++)
                    args[i + 1] = argInit(n.Args[i] , body);
                return new NewObject(cls , slot , make(typeof(CallScript<>) , new[] { nodeType(n.Ctor.ReturnType.Clr) } , this , n.Ctor , args));
            }
            case BField fl:
                return make(typeof(FieldGet<>) , new[] { t } , expr(fl.Target , body) , fl.Field.Index , fl.NullConditional);
            case BCopy cp:
                return new CopyNode(expr(cp.Operand , body));
            case BTrack tr:
                return make(typeof(TrackNode<>) , new[] { t } , expr(tr.Operand , body) , tr.Shape , tr.Unit);
            case BSlice sl:
                return new SliceNode(expr(sl.Operand , body) , new ClassRef(program , sl.Target));
            case BAs a:
                return new AsNode(expr(a.Operand , body) , new ClassRef(program , a.Target));
            default:
                throw new InvalidOperationException("알수 없는 식: " + e.GetType().Name);
        }
    }

    Node binary(BBinary b , Body body)
    {
        var l = expr(b.Left , body);
        var r = expr(b.Right , body);
        var op = b.OpType;
        switch (b.Op)
        {
            case BinaryOp.AndAlso:
                return new AndAlso(l , r);
            case BinaryOp.OrElse:
                return new OrElse(l , r);
            case BinaryOp.Coalesce:
            {
                var lt = b.Left.Clr;
                var rt = nodeType(b.Clr);
                if (inner(lt) is Type u)
                    return rt == u ? make(typeof(CoalesceValue<>) , new[] { u } , l , r) : make(typeof(CoalesceNullable<>) , new[] { u } , l , r);
                return make(typeof(CoalesceRef<>) , new[] { rt } , l , r);
            }
            case BinaryOp.Add when b.Concat:
                return op == typeof(string) ? new ConcatStrings(l , r) : new ConcatObjects(l , r);
            case BinaryOp.Eq:
            case BinaryOp.Ne:
            {
                bool negate = b.Op == BinaryOp.Ne;
                if (op == typeof(object))
                    return new ObjectEquals(l , r , negate);
                if (op == typeof(string))
                    return new StringEquals(l , r , negate);
                if (b.Lifted)
                    return make(typeof(LiftedEquals<>) , new[] { op } , l , r , OpTable.Binary(BinaryOp.Eq , op) , negate);
                return make(typeof(Binary<,>) , new[] { op , typeof(bool) } , l , r , OpTable.Binary(b.Op , op));
            }
            case BinaryOp.Shl:
            case BinaryOp.Shr:
                if (b.Lifted)
                    return make(typeof(LiftedShift<>) , new[] { op } , l , r , OpTable.Binary(b.Op , op));
                return make(typeof(Shift<>) , new[] { op } , l , r , OpTable.Binary(b.Op , op));
            case BinaryOp.Lt:
            case BinaryOp.Gt:
            case BinaryOp.Le:
            case BinaryOp.Ge:
                if (b.Lifted)
                    return make(typeof(LiftedCompare<>) , new[] { op } , l , r , OpTable.Binary(b.Op , op));
                return make(typeof(Binary<,>) , new[] { op , typeof(bool) } , l , r , OpTable.Binary(b.Op , op));
            default:
            {
                var fn = OpTable.Binary(b.Op , op , Effects.Overflows(b));
                return make(b.Lifted ? typeof(LiftedBinary<,>) : typeof(Binary<,>) , new[] { op , op } , l , r , fn);
            }
        }
    }

    /// <summary>숫자 변환 → Func&lt;S, T&gt;. 호스트의 .NET enum은 안의 정수로 (스크립트에서는 정수 타입)</summary>
    static Delegate number(Type s , Type t) => s.IsEnum || t.IsEnum
        ? enumNumber(s , t , OpTable.Convert(plain(s) , plain(t)))
        : OpTable.Convert(s , t);

    static Type plain(Type t) => t.IsEnum ? Enum.GetUnderlyingType(t) : t;

    static Delegate enumNumber(Type s , Type t , Delegate conv) =>
        ((IEnumConv)Activator.CreateInstance(typeof(EnumConv<,,,>).MakeGenericType(s , plain(s) , plain(t) , t))!).Make(conv);

    Node convert(BConvert cv , Body body)
    {
        var x = expr(cv.Operand , body);
        var s = cv.Operand.Clr;
        var t = cv.Clr;
        if (cv.Kind == ConvKind.NonNull)
            return make(typeof(NonNull<>) , new[] { t } , x);
        if (s == t)
            return x;
        switch (cv.Kind)
        {
            case ConvKind.Numeric:
                return make(typeof(NumConv<,>) , new[] { s , t } , x , Effects.Overflows(cv) ? OpTable.CheckedConvert(s , t) : number(s , t));
            case ConvKind.ToInt32Checked:
                return s.IsEnum
                    ? make(typeof(ToIndex<>) , new[] { s } , x , enumNumber(s , typeof(int) , OpTable.Index(Enum.GetUnderlyingType(s))))
                    : make(typeof(ToIndex<>) , new[] { s } , x , OpTable.Index(s));
            case ConvKind.Wrap:
                return make(typeof(Wrap<>) , new[] { s } , x);
            case ConvKind.Unwrap:
                return make(typeof(Unwrap<>) , new[] { t } , x);
            case ConvKind.LiftedNumeric:
            {
                var si = inner(s)!;
                var ti = inner(t)!;
                return make(typeof(LiftedConv<,>) , new[] { si , ti } , x , Effects.Overflows(cv) ? OpTable.CheckedConvert(si , ti) : number(si , ti));
            }
            default:
                if (t == typeof(object))
                    return make(typeof(BoxNode<>) , new[] { s } , x);
                if (s == typeof(object))
                    return make(typeof(CastNode<>) , new[] { t } , x);
                return make(typeof(Upcast<,>) , new[] { s , t } , x);
        }
    }

    // ---------- 호출 ----------
    Node call(BCall c , Body body)
    {
        switch (c.Kind)
        {
            case CallKind.Script:
            {
                var inst = c.Function!;
                var args = new ArgInit[c.Args.Count];
                for (int i = 0 ; i < args.Length ; i++)
                    args[i] = i == 0 && c.NullCheck
                        ? new ArgInit<ScriptObject>(new NotNullNode(expr(c.Args[0] , body)))
                        : argInit(c.Args[i] , body);
                return make(typeof(CallScript<>) , new[] { nodeType(c.Clr) } , this , inst , args);
            }
            case CallKind.Virtual:
            case CallKind.Interface:
            {
                var args = new ArgInit[c.Args.Count - 1];
                for (int i = 0 ; i < args.Length ; i++)
                    args[i] = argInit(c.Args[i + 1] , body);
                return make(typeof(CallMethod<>) , new[] { nodeType(c.Clr) } , this , program , expr(c.Args[0] , body) , args , c.Slot , c.Interface);
            }
            case CallKind.Library:
            {
                var o = c.Overload!;
                var args = c.Args.Select(a => expr(a , body)).ToList();
                if (o.Variadic)
                    return new InvokeVariadic(o.Target! , args.ToArray());
                var m = c.Method!;
                var ps = o.AllParameters(m).Select(p => p.ParameterType).ToList();
                if (c.NullCheck)
                    args[0] = make(typeof(NotNull<>) , new[] { ps[0] } , args[0]);
                if (o.NeedsContext)
                    args.Insert(0 , new CurrentContext());
                var fn = o.Target ?? staticDelegate(m , ps);
                var target = make(typeof(Const<>) , new[] { fn.GetType() } , fn);
                return invoke(target , ps , m.ReturnType , args.ToArray() , o.Host);
            }
            default:
            {
                var target = expr(c.Target! , body);
                var invokeMethod = c.Target!.Clr.GetMethod("Invoke")!;
                var ps = invokeMethod.GetParameters().Select(p => p.ParameterType).ToList();
                return invoke(target , ps , invokeMethod.ReturnType , c.Args.Select(a => expr(a , body)).ToArray() , false);
            }
        }
    }

    ArgInit argInit(BExpr a , Body body) =>
        (ArgInit)Activator.CreateInstance(typeof(ArgInit<>).MakeGenericType(a.Clr) , expr(a , body))!;

    static Node invoke(Node target , List<Type> ps , Type ret , Node[] args , bool host)
    {
        Type type;
        if (ret == typeof(void))
            type = ps.Count == 0 ? Arity.InvokeAction[0] : Arity.InvokeAction[ps.Count].MakeGenericType(ps.ToArray());
        else
            type = Arity.InvokeFunc[ps.Count].MakeGenericType(ps.Append(ret).ToArray());
        return (Node)Activator.CreateInstance(type , target , args , host)!;
    }

    static Type delegateType(List<Type> ps , Type ret) => ret == typeof(void)
        ? (ps.Count == 0 ? typeof(Action) : DelegateTypes.Action(ps.Count).MakeGenericType(ps.ToArray()))
        : DelegateTypes.Func(ps.Count).MakeGenericType(ps.Append(ret).ToArray());

    Delegate staticDelegate(MethodInfo m , List<Type> ps)
    {
        lock (methods)
        {
            if (!methods.TryGetValue(m , out var d))
            {
                var type = delegateType(ps , m.ReturnType);
                d = m.IsStatic || !m.DeclaringType!.IsValueType ? m.CreateDelegate(type) : valueMember(m , ps , type);
                methods[m] = d;
            }
            return d;
        }
    }

    // 호스트 구조체의 멤버: .NET은 구조체를 참조로 받는 델리게이트만 만들수 있어서, 값을 받아 부르는 코드를 만듦
    static Delegate valueMember(MethodInfo m , List<Type> ps , Type type)
    {
        var args = ps.Select(p => System.Linq.Expressions.Expression.Parameter(p)).ToArray();
        return System.Linq.Expressions.Expression.Lambda(type , System.Linq.Expressions.Expression.Call(args[0] , m , args.Skip(1)) , args).Compile();
    }

    /// <summary>라이브러리와 호스트 함수를 함수 값으로 (실행 문맥을 받는 함수는 <paramref name="home"/> 인스턴스의 문맥을 씀)</summary>
    public static Delegate LibraryValue(BFuncValue fv , object home)
    {
        var o = fv.Overload!;
        var m = fv.Method!;
        var delegateType = fv.Clr;
        if (o.Target is not null)
        {
            if (o.NeedsContext)
                throw new NotSupportedException("실행 문맥을 받는 호스트 함수는 함수 값으로 쓸수 없습니다.");
            return o.Target.GetType() == delegateType ? o.Target : Delegate.CreateDelegate(delegateType , o.Target.Target , o.Target.Method);
        }
        return o.NeedsContext ? ContextBound.Create(m , delegateType , home) : m.CreateDelegate(delegateType);
    }

    Node lambda(BLambda l , Body body)
    {
        var code = new FunctionCode { Name = "람다" , Unit = body.Unit };
        compileBody(code , l.Body , l.Block , l.Params , l.Body.Captures , l.Return.Find().Clr);
        var prototype = makeThunk((FuncType)l.Type , code);
        var captures = l.Body.Captures.Select(v => body.Slots[v]).ToArray();
        return make(typeof(MakeLambda<>) , new[] { l.Clr } , prototype , captures);
    }

    // ---------- 멤버 ----------
    Node member(BMember m , Body body)
    {
        var target = expr(m.Target , body);
        var s = m.Target.Clr;
        if (m.Property is null)
            return make(typeof(Unwrap<>) , new[] { nodeType(m.Clr) } , target);
        if (m.Name == "HasValue" && inner(s) is Type u)
            return make(typeof(HasValue<>) , new[] { u } , target);
        var r = m.Property.PropertyType;
        var getter = MemberGetters.Get(s , m.Name , r);
        if (!m.NullConditional)
            return make(typeof(Getter<,>) , new[] { s , r } , target , getter);
        return r.IsValueType
            ? make(typeof(NullCondValue<,>) , new[] { s , r } , target , getter)
            : make(typeof(NullCondRef<,>) , new[] { s , r } , target , getter);
    }
}

/// <summary>스크립트가 읽을수 있는 멤버의 읽기 함수 Func&lt;S, R&gt;</summary>
static class MemberGetters
{
    public static Delegate Get(Type s , string name , Type r)
    {
        if (s == typeof(string) && name == "Length")
            return (Func<string , int>)(x => x.Length);
        if (s == typeof(JyunoError))
            return name switch {
                "Message" => (Func<JyunoError , string>)(e => e.Message),
                "Value" => (Func<JyunoError , object?>)(e => e.Value),
                "Line" => (Func<JyunoError , int>)(e => e.Line),
                "Code" => (Func<JyunoError , string>)(e => e.Code),
                _ => throw new InvalidOperationException(name)
            };
        if (s.IsArray && name == "Length")
            return generic(nameof(arrayLength) , s.GetElementType()!);
        if (s.IsGenericType && s.GetGenericTypeDefinition() == typeof(List<>) && name == "Count")
            return generic(nameof(listCount) , s.GetGenericArguments()[0]);
        var prop = s.GetProperty(name) ?? throw new InvalidOperationException(name);
        return prop.GetMethod!.CreateDelegate(typeof(Func<,>).MakeGenericType(s , r));
    }

    static Delegate generic(string method , Type element)
    {
        var m = typeof(MemberGetters).GetMethod(method , BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(element);
        return m.CreateDelegate(typeof(Func<,>).MakeGenericType(m.GetParameters()[0].ParameterType , typeof(int)));
    }

    static int arrayLength<T>(T[] a) => a.Length;
    static int listCount<T>(List<T> l) => l.Count;
}
