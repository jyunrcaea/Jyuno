using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Jyuno.Execution;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

/// <summary>
/// 검사가 끝난 트리의 마무리: 남은 타입 변수를 기본 타입으로 정하고, .NET 타입과 변환을 채우고,
/// const와 constexpr 호출을 미리 계산합니다. 두 실행 엔진은 이 결과를 그대로 씁니다.
/// </summary>
sealed class Finalizer
{
    readonly ScriptProgram program;
    readonly Dictionary<BExpr , BExpr> done = new(RefEq.Instance);
    readonly Dictionary<BExpr , BExpr> folded = new(RefEq.Instance);
    UnitInfo? unit;
    JType returnType = PrimType.Object;

    Finalizer(ScriptProgram program) => this.program = program;

    void error(SourcePos pos , string message , JyunoErrorCode code = JyunoErrorCode.Compile) => program.Errors.Add(new Diagnostic(unit?.File , pos , message , code));

    /// <summary>트리를 재귀로 따라가는 곳에서: 스택이 모자라면 오류로 끝냄. 아래의 상수를 길게 따라가는 중이었으면 그 까닭을 알림</summary>
    void ensureStack()
    {
        if (RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return;
        if (computing.Count > Checker.LongChain)
            error(current!.Pos , Checker.tooDeep(current.Name));
        throw ExecContext.TooDeep();
    }

    // ================= 진입점 =================

    public static void Run(ScriptProgram program , UnitInfo? interactive)
    {
        var f = new Finalizer(program);
        foreach (var (read, unit) in program.PlainReads)
        {
            if (read.Type.Find() is FuncType && read is BVar or BConvert)
            {
                f.unit = unit;
                string name = read is BVar v ? v.Symbol.Name : ((BVar)((BConvert)read).Operand).Symbol.Name;
                f.error(read.Pos , $"'{name}'에는 함수가 담겨서 이름만 쓰면 호출인데, 이 자리에서는 아직 타입을 몰라서 값으로 읽었습니다. 값은 ':{name}'로, 호출은 인자와 함께 쓰거나 괄호로 감싸세요.");
            }
        }
        program.PlainReads.Clear();
        var done = new List<UnitInfo>();
        // 1단계: 타입과 변환
        while (program.PendingInstances.Count > 0 || program.PendingUnits.Count > 0)
        {
            var instances = program.PendingInstances.ToList();
            var units = program.PendingUnits.ToList();
            program.PendingInstances.Clear();
            program.PendingUnits.Clear();
            f.fields();
            foreach (var inst in instances)
                f.instance(inst);
            foreach (var u in units)
                f.unitBody(u , u == interactive);
            foreach (var c in program.Consts)
                if (c.ConstInit is not null && !c.ConstReady)
                {
                    f.unit = c.Unit;
                    c.Type = f.rt(c.Type);
                    c.ConstInit = f.X(c.ConstInit);
                }
            // 2단계: 미리 계산 (상수가 constexpr 함수를 부르면 그 함수부터)
            program.PendingFolds.UnionWith(instances);
            foreach (var c in program.Consts.ToList())
                f.constValue(c);
            foreach (var inst in instances)
            {
                if (!program.PendingFolds.Remove(inst))
                    continue;
                f.unit = inst.Symbol.Unit;
                f.foldBlock(inst.Block);
            }
            foreach (var u in units)
            {
                f.unit = u;
                f.foldBlock(u.Block);
            }
            done.AddRange(units);
        }
        if (program.Errors.Count == 0)
            CopyElision.ProtectValues(program , done);
    }

    /// <summary>
    /// 함수 인스턴스 하나만 마무리 (검사 중에 constexpr를 미리 계산하거나, 실행 중에 처음 부를 때).
    /// <see cref="Run"/>과 같게 본문의 const와 constexpr 호출도 미리 계산함 (이 인스턴스는 Run의 목록에서 빠졌으므로)
    /// </summary>
    public static void FinalizeInstance(ScriptProgram program , FunctionInstance inst)
    {
        var f = new Finalizer(program);
        f.fields();
        f.instance(inst);
        f.unit = inst.Symbol.Unit;
        f.foldBlock(inst.Block);
    }

    /// <summary>1단계는 끝난 함수의 상수 부분을 미리 계산 (constexpr 함수를 컴파일하는 중에 부를 때)</summary>
    public static void FoldInstance(ScriptProgram program , FunctionInstance inst) =>
        new Finalizer(program) { unit = inst.Symbol.Unit }.foldBlock(inst.Block);

    /// <summary>import 경로처럼 컴파일할 때 값이 정해져야 하는 식 (정해지지 않으면 null)</summary>
    public static object? TryConstant(ScriptProgram program , BExpr expr)
    {
        if (expr is BLiteral { Value: string s })
            return s;
        var f = new Finalizer(program);
        int errors = program.Errors.Count;
        var x = f.F(f.X(expr));
        if (program.Errors.Count > errors)
            return null;
        return x is BLiteral lit ? lit.Value : null;
    }

    /// <summary>
    /// 검사 중에 상수가 필요한 식 (constexpr 매개변수에 넘긴 값, enum의 값): 계산한 <see cref="BLiteral"/>이나 <see cref="BConstList"/>.
    /// 상수가 아니면 null (계산하다 난 오류는 넣음)
    /// </summary>
    public static BExpr? Constant(ScriptProgram program , BExpr expr , UnitInfo? unit)
    {
        var f = new Finalizer(program) { unit = unit };
        int errors = program.Errors.Count;
        var x = f.constant(f.X(expr));
        return program.Errors.Count > errors ? null : x;
    }

    // ================= 1단계 =================

    JType rt(JType t)
    {
        Unifier.Resolve(t);
        return t.Find();
    }

    Type clr(JType t) => rt(t).Clr;

    // 클래스와 구조체의 필드 타입 (생성자에서 정해지지 않은 것은 기본 타입)
    void fields()
    {
        foreach (var t in program.Types)
            foreach (var fd in t.Fields)
                if (fd.Owner == t)
                    fd.Type = rt(fd.Type);
        // 구조체가 (null 가능이 아닌) 자기 자신을 필드로 가지면 처음 값을 만들수 없음 (C#과 같음)
        foreach (var t in program.Types)
        {
            if (!t.IsStruct || t.Runtime is not null || structCycleChecked.Contains(t))
                continue;
            structCycleChecked.Add(t);
            var path = new List<TypeSymbol>();
            if (structCycle(t , t , path))
            {
                unit = t.Unit;
                error(t.Decl.Pos , $"구조체 '{t.FullName}'이(가) 필드로 자기 자신을 가집니다. ({string.Join(" → " , path.Select(p => p.Name))}) 이 필드를 '{t.Name}?'로 선언하거나 클래스를 쓰세요.");
            }
        }
    }
    readonly HashSet<TypeSymbol> structCycleChecked = new();

    static bool structCycle(TypeSymbol start , TypeSymbol t , List<TypeSymbol> path)
    {
        if (path.Contains(t))
            return false;
        path.Add(t);
        foreach (var fd in t.Fields)
            if (fd.Type.Find() is UserType { Symbol.IsStruct: true } u && (u.Symbol == start || structCycle(start , u.Symbol , path)))
            {
                if (u.Symbol == start)
                    path.Add(start);
                return true;
            }
        path.RemoveAt(path.Count - 1);
        return false;
    }

    /// <summary>타입의 처음 값: 구조체는 필드가 모두 처음 값인 새 값 (생성자 없이)</summary>
    BExpr defaultValue(BDefault d)
    {
        if (d.Type is UserType { Symbol.IsStruct: true } u)
            return new BNew { Class = u.Symbol , Type = d.Type , Clr = typeof(ScriptObject) , Pos = d.Pos , Done = true };
        d.Clr = d.Type.Clr;
        return d;
    }

    void instance(FunctionInstance inst)
    {
        unit = inst.Symbol.Unit;
        for (int i = 0 ; i < inst.ParamTypes.Length ; i++)
            inst.ParamTypes[i] = rt(inst.ParamTypes[i]);
        inst.ReturnType = rt(inst.ReturnType);
        foreach (var v in inst.Body.Locals)
            v.Type = rt(v.Type);
        returnType = inst.ReturnType;
        block(inst.Block);
        if (inst.Symbol.Constexpr && inst.Symbol.DeclaredReturn is null && !Checker.Immutable(inst.ReturnType))
            error(inst.Symbol.Decl.Pos , $"constexpr 함수는 바꿀수 없는 값(숫자, char, bool, string)만 반환할수 있습니다. ('{inst.ReturnType.Show()}')");
    }

    void unitBody(UnitInfo u , bool interactive)
    {
        unit = u;
        foreach (var g in u.Globals)
            g.Type = rt(g.Type);
        foreach (var v in u.TopLevel.Locals)
            v.Type = rt(v.Type);
        returnType = PrimType.Object;
        block(u.Block);
        // REPL: 마지막 문장이 값이면 그 값을 돌려줌
        if (interactive && u.Block.Statements.Count > 0 && u.Block.Statements[^1] is BExprStmt { Expr: var last } es
            && last.Clr != typeof(void))
        {
            u.Block.Statements[^1] = new BReturn { Value = conv(last , PrimType.Object) , Line = es.Line };
        }
    }

    void block(BBlock b)
    {
        for (int i = 0 ; i < b.Statements.Count ; i++)
            stmt(b.Statements[i]);
    }

    void stmt(BStmt s)
    {
        ensureStack();
        switch (s)
        {
            case BBlock b:
                block(b);
                break;
            case BExprStmt e:
                e.Expr = X(e.Expr);
                break;
            case BAssign a:
                a.Target = X(a.Target);
                a.Value = store(a.Value , a.Target.Type);
                break;
            case BIf i:
                i.Condition = X(i.Condition);
                block(i.Then);
                if (i.Else is not null)
                    stmt(i.Else);
                break;
            case BWhile w:
                w.Condition = X(w.Condition);
                block(w.Body);
                break;
            case BRepeat r:
                r.Count = conv(X(r.Count) , PrimType.Long);
                block(r.Body);
                break;
            case BFor f:
                f.Variable.Type = rt(f.Variable.Type);
                f.Source = X(f.Source);
                f.CopyElement = Unifier.StructOf(f.Variable.Type) is not null;
                block(f.Body);
                break;
            case BReturn ret:
                if (ret.Value is not null)
                    ret.Value = store(ret.Value , returnType);
                break;
            case BThrow th:
                if (th.Value is not null)
                    th.Value = th.Rethrow ? X(th.Value) : conv(X(th.Value) , PrimType.Object);
                break;
            case BTry t:
                block(t.Body);
                if (t.CatchVariable is not null)
                    t.CatchVariable.Type = ErrorType.Instance;
                if (t.Catch is not null)
                    block(t.Catch);
                if (t.Finally is not null)
                    block(t.Finally);
                break;
            case BTtl t:
                t.Seconds = conv(X(t.Seconds) , PrimType.Double);
                block(t.Body);
                break;
            case BYield y:
                block(y.Body);
                break;
            case BLock l:
                if (l.Target is not null)
                    l.Target = X(l.Target);
                block(l.Body);
                break;
            case BImport imp:
                if (imp.Path is not null)
                    imp.Path = X(imp.Path);
                break;
        }
    }

    /// <summary>식 하나 마무리 (같은 노드가 두 곳에 있으면 한번만)</summary>
    BExpr X(BExpr e)
    {
        if (e.Done)
            return e;
        if (done.TryGetValue(e , out var r))
            return r;
        r = xcore(e);
        if (r.Clr is null)
            r.Clr = r.Type is null ? typeof(object) : clr(r.Type);
        if (r.Type is ClrType { Definition: var def } keyed && (def == typeof(HashSet<>) || def == typeof(Dictionary<,>)))
            hashKey(keyed , e.Pos);
        r.Done = true;
        done[e] = r;
        done[r] = r;
        return r;
    }

    // ==를 직접 정의한 타입을 해시 컬렉션의 키로 쓰려면 GetHashCode도 있어야 함 (없으면 ==로 같은 두 값을 찾지 못함)
    void hashKey(ClrType keyed , SourcePos pos)
    {
        if (unhashable(keyed.Args[0]) is not TypeSymbol t || !hashReported.Add(t))
            return;
        string use = keyed.Definition == typeof(HashSet<>) ? "HashSet의 원소" : "Dictionary의 키";
        error(pos , $"'{t.FullName}'에는 직접 정의한 ==가 있어서 {use}로 쓰려면 'int GetHashCode {{ => ... }}'도 정의해야 합니다. (==로 같은 두 값은 GetHashCode의 결과도 같아야 합니다)");
    }
    readonly HashSet<TypeSymbol> hashReported = new();

    // 이 타입의 값을 비교할 때 쓰는 타입 가운데 ==만 있고 GetHashCode가 없는 것
    static TypeSymbol? unhashable(JType type , int depth = 0)
    {
        switch (type.Find())
        {
            case NullableType n: return unhashable(n.Inner , depth);
            case ClrType { Definition: var d } c when typeof(System.Runtime.CompilerServices.ITuple).IsAssignableFrom(d):
                return c.Args.Select(a => unhashable(a , depth)).FirstOrDefault(t => t is not null);
            case UserType { Symbol: var s } when s.Equality is not null: return s.Hash is null ? s : null;
            case UserType { Symbol: { IsStruct: true } s } when depth < 16:
                return s.Fields.Select(f => unhashable(f.Type , depth + 1)).FirstOrDefault(t => t is not null);
            default: return null;
        }
    }

    BExpr xcore(BExpr e)
    {
        ensureStack();
        // 아래에 선언한 상수: 타입을 정하기 전에 값을 검사
        if (e is BVar { Symbol: { Const: true , ConstReady: false , ConstInit: null } late })
            program.BindConst?.Invoke(late);
        e.Type = e.Type is null ? PrimType.Object : rt(e.Type);
        switch (e)
        {
            case BLiteral lit:
                return literal(lit);
            case BDefault d:
                return defaultValue(d);
            case BVar:
            case BProperty:
                e.Clr = e.Type.Clr;
                return e;
            case BUnary u:
                return unary(u);
            case BBinary b:
                return binary(b);
            case BConditional c:
                c.Condition = X(c.Condition);
                c.WhenTrue = conv(X(c.WhenTrue) , c.Type);
                c.WhenFalse = conv(X(c.WhenFalse) , c.Type);
                c.Clr = c.Type.Clr;
                return c;
            case BConvert cv:
            {
                var operand = X(cv.Operand);
                if (cv.Kind == ConvKind.ToInt32Checked)
                {
                    if (operand.Clr == typeof(int))
                        return operand;
                    if (Unifier.FromClr(operand.Clr) is not PrimType { IsIntegral: true })
                    {
                        error(cv.Pos , $"인덱스는 정수여야 합니다. ('{operand.Type.Show()}')" , JyunoErrorCode.TypeMismatch);
                        return operand;
                    }
                    cv.Operand = operand;
                    cv.Clr = typeof(int);
                    return cv;
                }
                if (cv.Kind == ConvKind.NonNull)
                {
                    // 숫자, bool 등의 T?는 Unwrap, 참조는 확인만, null일수 없는 값은 그대로
                    if (nullableInner(operand.Clr) is not null)
                        return conv(operand , ((NullableType)operand.Type.Find()).Inner , cv.Pos);
                    if (operand.Clr.IsValueType)
                        return operand;
                    cv.Operand = operand;
                    cv.Type = operand.Type.Find() is NullableType { Inner: var shown } ? rt(shown) : operand.Type;
                    cv.Clr = operand.Clr;
                    return cv;
                }
                if (cv.Explicit && !Unifier.Explicit(operand.Type , cv.Type) && !(operand.Type is NullableType n && Unifier.SameType(n.Inner , cv.Type)))
                {
                    error(cv.Pos , $"'{operand.Type.Show()}'을(를) '{cv.Type.Show()}'(으)로 바꿀수 없습니다." , JyunoErrorCode.TypeMismatch);
                    return operand;
                }
                var converted = conv(operand , cv.Type , cv.Pos);
                // 복합 대입의 결과: 정수를 줄이는 노드가 범위를 확인
                if (cv.Checked)
                    for (var n2 = converted as BConvert ; n2 is not null && n2 != operand ; n2 = n2.Operand as BConvert)
                        n2.Checked = n2.Kind is ConvKind.Numeric or ConvKind.LiftedNumeric;
                return converted;
            }
            case BCall call:
                return this.call(call);
            case BFuncValue fv:
                return funcValue(fv);
            case BLambda l:
            {
                foreach (var p in l.Params)
                    p.Type = rt(p.Type);
                foreach (var v in l.Body.Locals)
                    v.Type = rt(v.Type);
                l.Return = rt(l.Return);
                var saved = returnType;
                returnType = l.Return;
                block(l.Block);
                returnType = saved;
                l.Clr = l.Type.Clr;
                return l;
            }
            case BMember m:
                return member(m);
            case BIndex ix:
                ix.Target = X(ix.Target);
                ix.Index = conv(X(ix.Index) , PrimType.Int);
                ix.Clr = ix.Type.Clr;
                return ix;
            case BList list:
                list.Element = rt(list.Element);
                if (list.Spread is bool[] spread)
                    return spreadList(list , spread);
                for (int i = 0 ; i < list.Items.Count ; i++)
                    list.Items[i] = store(list.Items[i] , list.Element);
                list.Clr = list.Type.Clr;
                return list;
            case BNew n:
                for (int i = 0 ; i < n.Args.Count ; i++)
                    n.Args[i] = store(n.Args[i] , n.Ctor!.ParamTypes[i + 1]);
                n.Clr = typeof(ScriptObject);
                return n;
            case BField fl:
            {
                fl.Target = X(fl.Target);
                var ft = rt(fl.Field.Type);
                fl.Type = fl.NullConditional && !Unifier.AcceptsNull(ft) ? new NullableType(ft) : ft;
                fl.Clr = fl.Type.Clr;
                return fl;
            }
            case BCopy cp:
                cp.Operand = X(cp.Operand);
                cp.Clr = typeof(ScriptObject);
                return cp;
            case BSlice sl:
                sl.Operand = X(sl.Operand);
                sl.Clr = typeof(ScriptObject);
                return sl;
            case BAs a:
                a.Operand = conv(X(a.Operand) , PrimType.Object);
                a.Clr = typeof(ScriptObject);
                return a;
            case BLet l:
                l.Symbol.Type = rt(l.Symbol.Type);
                l.Value = store(l.Value , l.Symbol.Type);
                l.Body = conv(X(l.Body) , l.Type);
                l.Clr = l.Type.Clr;
                return l;
            case BThrowValue th:
                th.Value = conv(X(th.Value) , PrimType.Object);
                th.Clr = th.Type.Clr;
                return th;
            case BSwitchValue sv:
                sv.Operand = X(sv.Operand);
                for (int i = 0 ; i < sv.Cases.Count ; i++)
                    sv.Cases[i] = X(sv.Cases[i]);
                sv.Clr = sv.Operand.Clr;
                return sv;
            default:
                e.Clr = typeof(object);
                return e;
        }
    }

    // ---------- 상수 ----------
    BExpr literal(BLiteral lit)
    {
        var t = lit.Type;
        if (lit.Kind == LiteralKind.Null)
        {
            if (t is PrimType { IsValueType: true })
                error(lit.Pos , $"null을 '{t.Show()}'에 넣을수 없습니다." , JyunoErrorCode.TypeMismatch);
            lit.Value = null;
            lit.Clr = t.Clr;
            return lit;
        }
        if (t is NullableType nt)
        {
            // 값 상수가 null 가능 타입 자리에 바로 들어감: 안쪽 타입의 상수를 감쌈
            var inner = new BLiteral { Value = lit.Value , Kind = lit.Kind , Suffix = lit.Suffix , Type = nt.Inner.Find() , Pos = lit.Pos };
            var x = literal(inner);
            x.Done = true;
            return conv(x , t , lit.Pos);
        }
        lit.Clr = t.Clr;
        switch (lit.Kind)
        {
            case LiteralKind.Integer:
            {
                var v = (BigInteger)lit.Value!;
                if (t is not PrimType p || !p.IsNumeric)
                {
                    if (t is PrimType { Kind: Prim.Object })
                    {
                        lit.Value = v <= long.MaxValue ? (object)(long)v : (ulong)v;
                        return lit;
                    }
                    error(lit.Pos , $"정수 상수를 '{t.Show()}'에 넣을수 없습니다." , JyunoErrorCode.TypeMismatch);
                    return lit;
                }
                lit.Value = integer(v , p , lit.Pos);
                return lit;
            }
            case LiteralKind.Real:
            {
                string text = (string)lit.Value!;
                switch (t)
                {
                    case PrimType { Kind: Prim.Float }:
                        lit.Value = float.Parse(text , NumberStyles.Float , CultureInfo.InvariantCulture);
                        break;
                    case PrimType { Kind: Prim.Decimal }:
                        try
                        {
                            lit.Value = decimal.Parse(text , NumberStyles.Float , CultureInfo.InvariantCulture);
                        }
                        catch (OverflowException)
                        {
                            error(lit.Pos , $"실수 상수 {text}이(가) decimal의 범위를 벗어났습니다." , JyunoErrorCode.ConstantOutOfRange);
                            lit.Value = 0m;
                        }
                        break;
                    case PrimType { Kind: Prim.Double } or PrimType { Kind: Prim.Object }:
                        lit.Value = double.Parse(text , NumberStyles.Float , CultureInfo.InvariantCulture);
                        break;
                    default:
                        error(lit.Pos , $"실수 상수를 '{t.Show()}'에 넣을수 없습니다." , JyunoErrorCode.TypeMismatch);
                        break;
                }
                return lit;
            }
            default:
                if (t is PrimType { Kind: Prim.Object })
                    return lit;
                return lit;
        }
    }

    object integer(BigInteger v , PrimType p , SourcePos pos)
    {
        if (!Checker.inRange(v , p))
        {
            error(pos , $"상수 {v}이(가) '{p.Show()}'의 범위를 벗어났습니다." , JyunoErrorCode.ConstantOutOfRange);
            v = 0;
        }
        return p.Kind switch {
            Prim.SByte => (sbyte)v,
            Prim.Byte => (byte)v,
            Prim.Short => (short)v,
            Prim.UShort => (ushort)v,
            Prim.Int => (int)v,
            Prim.UInt => (uint)v,
            Prim.Long => (long)v,
            Prim.ULong => (ulong)v,
            Prim.Float => (float)v,
            Prim.Double => (double)v,
            Prim.Decimal => (decimal)v,
            Prim.BigInt => v,
            _ => (long)v
        };
    }

    // ---------- 변환 ----------

    /// <summary>
    /// 값을 저장하는 곳 (변수, 필드, 인자, 리스트, 반환값)에 넣음: 구조체는 복사본을 넣음 (방금 만든 값은 그대로)
    /// </summary>
    BExpr store(BExpr x , JType target)
    {
        x = X(x);
        if (Unifier.StructOf(x.Type) is not null && !fresh(x) && !needsSlice(x , rt(target)))
            x = new BCopy { Operand = x , Type = x.Type , Clr = typeof(ScriptObject) , Pos = x.Pos , Done = true };
        return conv(x , target);
    }

    /// <summary>방금 만든 구조체 값 (다른 곳에서 보지 않음)</summary>
    static bool fresh(BExpr e) => e switch {
        BNew or BCopy or BSlice or BDefault => true,
        // 인터페이스나 object에서 꺼낸 구조체는 그 상자와 같은 값이라서 C#처럼 복사본을 씀
        BAs a => !a.Target.IsStruct,
        BCall { Kind: not CallKind.Library } => true,
        BLiteral { Kind: LiteralKind.Null } => true,
        BConvert cv => fresh(cv.Operand),
        BConditional cd => fresh(cd.WhenTrue) && fresh(cd.WhenFalse),
        BLet l => fresh(l.Body),
        BThrowValue => true,
        _ => false
    };

    // 자식 구조체 → 부모 구조체 (부모 필드만 복사)
    static bool needsSlice(BExpr x , JType target) =>
        Unifier.StructOf(target) is TypeSymbol to && Unifier.StructOf(x.Type) is TypeSymbol from && from != to;

    /// <summary>값을 <paramref name="target"/> 타입으로 (.NET 타입이 같으면 그대로)</summary>
    BExpr conv(BExpr x , JType target , SourcePos pos = default)
    {
        target = rt(target);
        if (needsSlice(x , target))
        {
            var sliced = new BSlice { Operand = x , Target = Unifier.StructOf(target)! , Type = target , Clr = typeof(ScriptObject) , Pos = x.Pos , Done = true };
            return sliced;
        }
        var t = target.Clr;
        if (x.Clr == t)
            return x;
        if (pos == default)
            pos = x.Pos;
        var r = convClr(x , t , pos);
        r.Type = target;
        return r;
    }

    BExpr node(BExpr operand , Type to , ConvKind kind , SourcePos pos) => new BConvert {
        Operand = operand , Clr = to , Kind = kind , Pos = pos , Type = Unifier.FromClr(to , null) , Done = true
    };

    static bool isNumeric(Type t) => Unifier.FromClr(t) is PrimType p && (p.IsNumeric || p.Kind == Prim.Char);
    static Type? nullableInner(Type t) => Nullable.GetUnderlyingType(t);

    BExpr convClr(BExpr x , Type to , SourcePos pos)
    {
        var from = x.Clr;
        if (from == to)
            return x;
        if (to == typeof(object))
            return node(x , to , from.IsValueType ? ConvKind.Box : ConvKind.Reference , pos);
        if (from == typeof(object))
            return node(x , to , to.IsValueType ? ConvKind.Unbox : ConvKind.Reference , pos);
        if (isNumeric(from) && isNumeric(to))
            return node(x , to , ConvKind.Numeric , pos);
        if (nullableInner(to) is Type toInner)
        {
            if (from == toInner)
                return node(x , to , ConvKind.Wrap , pos);
            if (nullableInner(from) is Type fromInner && isNumeric(fromInner) && isNumeric(toInner))
                return node(x , to , ConvKind.LiftedNumeric , pos);
            if (isNumeric(from) && isNumeric(toInner))
                return node(node(x , toInner , ConvKind.Numeric , pos) , to , ConvKind.Wrap , pos);
        }
        if (nullableInner(from) is Type inner)
        {
            if (inner == to)
                return node(x , to , ConvKind.Unwrap , pos);
            if (isNumeric(inner) && isNumeric(to))
                return node(node(x , inner , ConvKind.Unwrap , pos) , to , ConvKind.Numeric , pos);
        }
        if (to.IsAssignableFrom(from))
            return node(x , to , ConvKind.Reference , pos);
        error(pos , $"'{Unifier.FromClr(from , null).Show()}'을(를) '{Unifier.FromClr(to , null).Show()}'(으)로 바꿀수 없습니다." , JyunoErrorCode.TypeMismatch);
        return node(x , to , ConvKind.Reference , pos);
    }

    // ---------- 연산자 ----------
    BExpr unary(BUnary u)
    {
        u.Operand = X(u.Operand);
        if (u.Op == UnaryOp.Not)
        {
            u.Operand = conv(u.Operand , PrimType.Bool);
            u.Clr = typeof(bool);
            return u;
        }
        // 결과 타입으로 바꿔서 계산 (byte → int, -uint → long)
        u.Operand = conv(u.Operand , u.Type);
        u.Clr = u.Type.Clr;
        var p = Unifier.Underlying(u.Type) as PrimType;
        if (p is null || !(p.IsNumeric))
            error(u.Pos , $"'{u.Type.Show()}'에는 이 연산자를 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
        else if (u.Op == UnaryOp.Complement && !p.IsIntegral && !p.IsBigInt)
            error(u.Pos , $"'{u.Type.Show()}'에는 ~를 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
        else if (u.Op == UnaryOp.Negate && p.Kind == Prim.ULong)
            error(u.Pos , "ulong에는 단항 -를 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
        return u;
    }

    static bool isNullLiteral(BExpr e) => e is BLiteral { Kind: LiteralKind.Null };

    BExpr binary(BBinary b)
    {
        b.Left = X(b.Left);
        b.Right = X(b.Right);
        var lt = b.Left.Type;
        var rt_ = b.Right.Type;
        switch (b.Op)
        {
            case BinaryOp.AndAlso:
            case BinaryOp.OrElse:
                b.Left = conv(b.Left , PrimType.Bool);
                b.Right = conv(b.Right , PrimType.Bool);
                b.OpType = typeof(bool);
                b.Clr = typeof(bool);
                return b;
            case BinaryOp.Coalesce:
            {
                // 왼쪽은 T? 그대로, 오른쪽은 결과 타입
                b.Right = conv(b.Right , b.Type);
                b.OpType = b.Left.Clr;
                b.Clr = b.Type.Clr;
                return b;
            }
            case BinaryOp.Add when Unifier.IsString(lt) || Unifier.IsString(rt_) || Unifier.Underlying(lt) is PrimType { Kind: Prim.String } || Unifier.Underlying(rt_) is PrimType { Kind: Prim.String }:
                b.Concat = true;
                if (b.Left.Clr == typeof(string) && b.Right.Clr == typeof(string))
                    b.OpType = typeof(string);
                else
                {
                    b.Left = conv(b.Left , PrimType.Object);
                    b.Right = conv(b.Right , PrimType.Object);
                    b.OpType = typeof(object);
                }
                b.Clr = typeof(string);
                b.Type = PrimType.String;
                return b;
            case BinaryOp.Eq:
            case BinaryOp.Ne:
                return equality(b);
            case BinaryOp.Shl:
            case BinaryOp.Shr:
            {
                var lu = Unifier.Underlying(lt) as PrimType;
                var promoted = lu is null ? null : Unifier.PromoteUnary(lu);
                if (promoted is null || !promoted.IsIntegral && !promoted.IsBigInt)
                {
                    error(b.Pos , $"'{lt.Show()}'에는 비트 이동을 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
                    b.OpType = typeof(long);
                    b.Clr = b.Type.Clr;
                    return b;
                }
                b.Lifted = lt is NullableType;
                b.Left = conv(b.Left , b.Lifted ? new NullableType(promoted) : promoted);
                b.Right = conv(b.Right , b.Right.Type is NullableType ? new NullableType(PrimType.Int) : PrimType.Int);
                b.Lifted |= b.Right.Type is NullableType;
                b.OpType = promoted.Clr;
                b.Type = b.Lifted ? new NullableType(promoted) : promoted;
                b.Clr = b.Type.Clr;
                return b;
            }
        }
        // 숫자 (산술, 비교, 비트)
        var l = Unifier.Underlying(lt) as PrimType;
        var r = Unifier.Underlying(rt_) as PrimType;
        bool lifted = lt is NullableType || rt_ is NullableType;
        bool comparison = b.Op is BinaryOp.Lt or BinaryOp.Gt or BinaryOp.Le or BinaryOp.Ge;
        if (b.Op is BinaryOp.And or BinaryOp.Or or BinaryOp.Xor && l is { Kind: Prim.Bool } && r is { Kind: Prim.Bool })
        {
            if (lifted)
                error(b.Pos , $"bool?에는 '{opText(b.Op)}'를 쓸수 없습니다. ?? 로 bool을 만든 뒤 쓰세요." , JyunoErrorCode.InvalidOperator);
            b.OpType = typeof(bool);
            b.Clr = typeof(bool);
            b.Type = PrimType.Bool;
            return b;
        }
        var p = l is not null && r is not null ? Unifier.Promote(l , r) : null;
        if (p is null)
        {
            error(b.Pos , $"'{lt.Show()}'와(과) '{rt_.Show()}'에는 '{opText(b.Op)}'를 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
            b.OpType = typeof(long);
            b.Clr = b.Type.Clr;
            return b;
        }
        if (b.Op is BinaryOp.And or BinaryOp.Or or BinaryOp.Xor && !p.IsIntegral && !p.IsBigInt)
            error(b.Pos , $"'{p.Show()}'에는 '{opText(b.Op)}'를 쓸수 없습니다. (정수만)" , JyunoErrorCode.InvalidOperator);
        JType operand = lifted ? new NullableType(p) : p;
        b.Left = conv(b.Left , operand);
        b.Right = conv(b.Right , operand);
        b.Lifted = lifted;
        b.OpType = p.Clr;
        // 관대: ulong과 부호 있는 정수는 C처럼 순환하는 계산이어야 값이 맞음 (10 + -3은 7)
        if (p.Kind == Prim.ULong && (signed(l!) || signed(r!)))
            b.Unchecked = true;
        b.Type = comparison ? PrimType.Bool : operand;
        b.Clr = b.Type.Clr;
        return b;
    }

    static bool signed(PrimType p) => p.Kind is Prim.SByte or Prim.Short or Prim.Int or Prim.Long;

    static string opText(BinaryOp op) => op switch {
        BinaryOp.And => "&", BinaryOp.Or => "|", BinaryOp.Xor => "^", BinaryOp.Add => "+", BinaryOp.Sub => "-",
        BinaryOp.Mul => "*", BinaryOp.Div => "/", BinaryOp.Rem => "%", BinaryOp.Lt => "<", BinaryOp.Gt => ">",
        BinaryOp.Le => "<=", BinaryOp.Ge => ">=", _ => op.ToString()
    };

    BExpr equality(BBinary b)
    {
        b.Type = PrimType.Bool;
        b.Clr = typeof(bool);
        var lt = b.Left.Type;
        var rt_ = b.Right.Type;
        if (isNullLiteral(b.Left) || isNullLiteral(b.Right))
        {
            b.Left = conv(b.Left , PrimType.Object);
            b.Right = conv(b.Right , PrimType.Object);
            b.OpType = typeof(object);
            return b;
        }
        var l = Unifier.Underlying(lt) as PrimType;
        var r = Unifier.Underlying(rt_) as PrimType;
        bool lifted = lt is NullableType || rt_ is NullableType;
        if (l is not null && r is not null && Unifier.Promote(l , r) is PrimType p)
        {
            JType operand = lifted ? new NullableType(p) : p;
            b.Left = conv(b.Left , operand);
            b.Right = conv(b.Right , operand);
            b.Lifted = lifted;
            b.OpType = p.Clr;
            return b;
        }
        if (l is { Kind: Prim.Bool } && r is { Kind: Prim.Bool })
        {
            JType operand = lifted ? new NullableType(PrimType.Bool) : PrimType.Bool;
            b.Left = conv(b.Left , operand);
            b.Right = conv(b.Right , operand);
            b.Lifted = lifted;
            b.OpType = typeof(bool);
            return b;
        }
        if (l is { Kind: Prim.String } && r is { Kind: Prim.String })
        {
            b.OpType = typeof(string);
            return b;
        }
        b.Left = conv(b.Left , PrimType.Object);
        b.Right = conv(b.Right , PrimType.Object);
        b.OpType = typeof(object);
        return b;
    }

    // ---------- 호출 ----------
    BExpr call(BCall c)
    {
        switch (c.Kind)
        {
            case CallKind.Script:
            case CallKind.Virtual:
            case CallKind.Interface:
            {
                var inst = c.Function!;
                for (int i = 0 ; i < c.Args.Count ; i++)
                    c.Args[i] = c.Receiver && i == 0 ? X(c.Args[i]) : store(c.Args[i] , inst.ParamTypes[i]);
                c.NullCheck = c.Kind == CallKind.Script && c.Receiver
                    && Unifier.UserOf(c.Args[0].Type) is { IsStruct: false } && c.Args[0] is not BVar { Symbol.Name: "this" };
                c.Type = rt(inst.ReturnType);
                c.Clr = c.Type.Clr;
                return c;
            }
            case CallKind.Library:
            {
                var o = c.Overload!;
                if (o.Variadic)
                {
                    for (int i = 0 ; i < c.Args.Count ; i++)
                        c.Args[i] = store(c.Args[i] , PrimType.Object);
                    c.Method = o.Method;
                    c.Clr = typeof(object);
                    return c;
                }
                var m = o.Method;
                if (m.IsGenericMethodDefinition)
                {
                    var typeArgs = c.TypeArgs!.Select(clr).ToArray();
                    if (instantiate(c.Library! , ref o , typeArgs) is MethodInfo made)
                    {
                        m = made;
                        c.Overload = o;
                    }
                    else
                        error(c.Pos , $"'{c.Library!.FullName}'을(를) ({string.Join(", " , c.TypeArgs!.Select(t => t.Find().Show()))})(으)로 부를수 없습니다.");
                }
                c.Method = m;
                var ps = c.Overload!.AllParameters(m);
                int skip = o.Hidden;
                c.NullCheck = o.Instance && !m.DeclaringType!.IsValueType;
                for (int i = 0 ; i < c.Args.Count ; i++)
                {
                    var x = X(c.Args[i]);
                    if (Unifier.StructOf(x.Type) is not null && !fresh(x))
                        x = new BCopy { Operand = x , Type = x.Type , Clr = typeof(ScriptObject) , Pos = x.Pos , Done = true };
                    var pt = ps[i + skip].ParameterType;
                    c.Args[i] = x.Clr == pt ? x : convTo(x , pt);
                }
                if (o.Shape)
                {
                    // 첫 타입 인자의 모양 (실행 문맥 다음 자리)
                    var of = rt(c.TypeArgs![0]);
                    if (Library.TypeShape.Problem(of) is string problem)
                        error(c.Pos , problem , JyunoErrorCode.TypeMismatch);
                    c.Args.Insert(0 , new BShape { Of = of , Type = new ClrType(typeof(Library.TypeShape)) , Clr = typeof(Library.TypeShape) , Pos = c.Pos , Done = true });
                }
                c.Clr = m.ReturnType;
                if (c.Type.Clr != c.Clr && c.Clr != typeof(void))
                {
                    var r = convClr(withClr(c) , c.Type.Clr , c.Pos);
                    r.Type = c.Type;
                    return r;
                }
                return c;
            }
            default:
            {
                c.Target = X(c.Target!);
                var ft = (FuncType)Unifier.Underlying(c.Target.Type);
                for (int i = 0 ; i < c.Args.Count ; i++)
                    c.Args[i] = store(c.Args[i] , ft.Params[i]);
                c.Type = rt(ft.Return);
                c.Clr = c.Type.Clr;
                return c;
            }
        }
    }

    static BExpr withClr(BCall c)
    {
        c.Done = true;
        return c;
    }

    static readonly LibraryFunctionSymbol spreadSymbol = new() { Name = "Spread" , FullName = "Jyuno.Spread" };

    /// <summary>
    /// <c>[a, b, ...xs, c]</c>: 부분들(펼치지 않은 원소의 배열, 펼친 값)을 object 배열에 담아 이어붙이는 함수로
    /// (리스트인지 배열인지 정해진 뒤라서 여기서 바꿈)
    /// </summary>
    BExpr spreadList(BList list , bool[] spread)
    {
        var parts = new BList { Element = PrimType.Object , Type = new ArrayType(PrimType.Object) , Pos = list.Pos };
        BList? run = null;
        for (int i = 0 ; i < list.Items.Count ; i++)
        {
            var item = list.Items[i];
            if (spread[i])
            {
                run = null;
                parts.Items.Add(item);
                continue;
            }
            if (run is null)
            {
                run = new BList { Element = list.Element , Type = new ArrayType(list.Element) , Pos = item.Pos };
                parts.Items.Add(run);
            }
            run.Items.Add(item);
        }
        return spreadCall(X(parts) , list.Element , rt(list.Type) , list.Pos);
    }

    // 부분들의 object 배열을 이어붙인 새 리스트나 배열
    BCall spreadCall(BExpr parts , JType element , JType type , SourcePos pos)
    {
        bool isList = type is ListType;
        var definition = typeof(Library.RangeLibrary).GetMethod(isList ? nameof(Library.RangeLibrary.SpreadList) : nameof(Library.RangeLibrary.Spread))!;
        var overload = new LibraryOverload { Method = definition };
        var m = definition.MakeGenericMethod(clr(element));
        return new BCall {
            Kind = CallKind.Library , Library = spreadSymbol , Overload = overload , Method = m , TypeArgs = new[] { element } ,
            Args = new List<BExpr> { parts } , Type = type , Clr = m.ReturnType , Pos = pos
        };
    }

    /// <summary>
    /// 제네릭 라이브러리 함수를 타입 인자로 만듦. 제약(where T : struct 또는 class)이 맞지 않으면 모양이 같은 다른 오버로드
    /// (T?를 돌려주는 TryHead 등의 값 타입 쪽과 참조 타입 쪽)
    /// </summary>
    static MethodInfo? instantiate(LibraryFunctionSymbol lf , ref LibraryOverload o , Type[] typeArgs)
    {
        if (tryMake(o.Method , typeArgs) is MethodInfo m)
            return m;
        var shape = signatureShape(o.Method);
        foreach (var other in lf.Overloads)
        {
            if (other == o || other.Hidden != o.Hidden || !other.Method.IsGenericMethodDefinition
                || other.Method.GetGenericArguments().Length != typeArgs.Length || signatureShape(other.Method) != shape)
                continue;
            if (tryMake(other.Method , typeArgs) is MethodInfo made)
            {
                o = other;
                return made;
            }
        }
        return null;
    }

    static MethodInfo? tryMake(MethodInfo m , Type[] typeArgs)
    {
        try
        {
            return m.MakeGenericMethod(typeArgs);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    // 매개변수와 반환값의 모양 (Nullable<T>와 T는 같게 봄)
    static string signatureShape(MethodInfo m)
    {
        static string shape(Type t)
        {
            if (t.IsGenericParameter)
                return "!" + t.GenericParameterPosition;
            if (t.IsArray)
                return shape(t.GetElementType()!) + "[]";
            if (t.IsGenericType)
            {
                var def = t.GetGenericTypeDefinition();
                var args = t.GetGenericArguments();
                if (def == typeof(Nullable<>))
                    return shape(args[0]);
                return def.FullName + "<" + string.Join("," , args.Select(shape)) + ">";
            }
            return t.FullName ?? t.Name;
        }
        return string.Join(";" , m.GetParameters().Select(p => shape(p.ParameterType))) + "->" + shape(m.ReturnType);
    }

    BExpr convTo(BExpr x , Type t)
    {
        var r = convClr(x , t , x.Pos);
        if (r != x)
            r.Type = Unifier.FromClr(t , null);
        return r;
    }

    BExpr funcValue(BFuncValue fv)
    {
        fv.Clr = fv.Type.Clr;
        if (fv.Library is not null)
        {
            var o = fv.Overload!;
            var m = o.Method;
            if (m.IsGenericMethodDefinition)
            {
                if (instantiate(fv.Library , ref o , fv.TypeArgs!.Select(clr).ToArray()) is not MethodInfo made)
                {
                    error(fv.Pos , $"'{fv.Library.FullName}'을(를) ({string.Join(", " , fv.TypeArgs!.Select(t => t.Find().Show()))})(으)로 쓸수 없습니다.");
                    return fv;
                }
                m = made;
                fv.Overload = o;
            }
            fv.Method = m;
            // 델리게이트 타입과 메서드의 모양이 같아야 함
            var ft = (FuncType)fv.Type;
            var ps = m.GetParameters().Skip(o.Hidden).Select(p => p.ParameterType).ToList();
            bool same = ps.Count == ft.Params.Count && ps.Zip(ft.Params , (a , b) => a == b.Find().Clr).All(x => x)
                && (Unifier.IsVoid(ft.Return) ? m.ReturnType == typeof(void) : m.ReturnType == ft.Return.Find().Clr);
            if (!same)
                error(fv.Pos , $"'{fv.Library.FullName}'을(를) '{ft.Show()}' 함수 값으로 쓸수 없습니다.");
            return fv;
        }
        if (fv.Function is null)
        {
            error(fv.Pos , "함수 값의 타입을 정할수 없습니다. 이 값을 넘기는 자리(변수나 매개변수)에 함수 타입을 적어 주세요." , JyunoErrorCode.CannotInfer);
            return fv;
        }
        return fv;
    }

    BExpr member(BMember m)
    {
        m.Target = X(m.Target);
        var tt = m.Target.Clr;
        var objType = nullableInner(tt) is Type inner && m.NullConditional ? inner : tt;
        if (m.Name == "Value" && nullableInner(objType) is not null)
            m.Property = null; // Values.Unwrap
        else if (objType == typeof(JyunoError))
            m.Property = typeof(JyunoError).GetProperty(m.Name);
        else if (objType.IsArray && m.Name == "Length")
            m.Property = typeof(Array).GetProperty("Length");
        else
            m.Property = objType.GetProperty(m.Name);
        if (m.Property is null && m.Name != "Value")
            error(m.Pos , $"'{m.Target.Type.Show()}'에는 '{m.Name}'이(가) 없습니다." , JyunoErrorCode.UndefinedName);
        m.Clr = m.Type.Clr;
        return m;
    }

    // ================= 2단계: 미리 계산 =================

    void constValue(VariableSymbol c)
    {
        if (c.ConstReady)
            return;
        if (c.ConstInit is null)
            program.BindConst?.Invoke(c);
        if (c.ConstInit is null)
            return;
        string keyword = c.Constexpr ? "constexpr" : "const";
        if (computing.Contains(c))
        {
            unit = c.Unit;
            error(c.Pos , $"{keyword} '{c.Name}'의 값이 자기 자신을 씁니다." , JyunoErrorCode.NotConstant);
            c.ConstReady = true;
            return;
        }
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            unit = c.Unit;
            error(c.Pos , Checker.tooDeep(c.Name));
            c.ConstReady = true;
            return;
        }
        computing.Add(c);
        var outer = current;
        current = c;
        var saved = unit;
        unit = c.Unit;
        // Run의 1단계보다 먼저 쓰이는 const (검사 중에 미리 계산하는 constexpr 함수가 읽음): 여기서 타입과 변환을 채움.
        // 이미 채운 식은 그대로 돌려주므로 두번 해도 됨
        c.Type = rt(c.Type);
        c.ConstInit = X(c.ConstInit);
        int errors = program.Errors.Count;
        var x = constant(c.ConstInit);
        computing.Remove(c);
        current = outer;
        if (x is BLiteral lit)
            c.ConstValue = lit.Value;
        else if (x is BConstList list && c.Constexpr)
        {
            c.ConstList = list.Value;
            list.Value.Name ??= c.Name;
        }
        else if (x is BConstList)
            error(c.Pos , $"const '{c.Name}'에는 값 하나만 넣을수 있습니다. 컬렉션은 constexpr로 선언하세요. ('constexpr {c.Name} = [...]')");
        else if (program.Errors.Count == errors)
            error(c.Pos , c.Type.Find() is ListType or ArrayType && !Checker.constantType(c.Type)
                ? $"{keyword} '{c.Name}'의 원소는 숫자, char, bool, string이나 그 컬렉션이어야 합니다. ('{c.Type.Show()}')"
                : $"{keyword} '{c.Name}'의 값은 컴파일할 때 계산할수 있어야 합니다. (상수, 연산자, constexpr 함수만)" , c.Type.Find() is ListType or ArrayType && !Checker.constantType(c.Type) ? JyunoErrorCode.TypeMismatch : JyunoErrorCode.NotConstant);
        c.ConstReady = true;
        unit = saved;
    }

    // ---------- 상수 컬렉션 ----------

    const int MaxConstantItems = 65536;

    /// <summary>미리 계산한 값이 상수면 <see cref="BLiteral"/>이나 <see cref="BConstList"/>, 아니면 null</summary>
    BExpr? constant(BExpr e) => asConstant(Fc(e));

    BExpr? asConstant(BExpr x)
    {
        if (x is BTrack t)
            return asConstant(t.Operand);
        if (x is BLiteral or BConstList)
            return x;
        if (x.Type is not (ListType or ArrayType) || !Checker.constantType(x.Type))
            return null;
        if (x is BList list)
        {
            var items = new BExpr[list.Items.Count];
            for (int i = 0 ; i < items.Length ; i++)
            {
                if (asConstant(list.Items[i]) is not BExpr item)
                    return null;
                items[i] = item;
            }
            return constList(items , list.Element.Find() , x);
        }
        // 상수 컬렉션으로 만든 컬렉션 (펼치기 [...xs, 1], 범위 xs[1..3], 순수 함수): 계산해서 그 원소를 상수로
        if (!constantTree(x))
            return null;
        object? value;
        try
        {
            value = Interpret.Interpreter.Evaluate(program , x);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            error(x.Pos , $"상수를 컴파일할 때 계산하다 오류가 났습니다: {Errors.Describe(ex)}" , JyunoErrorCode.ConstantFailed);
            return null;
        }
        return value is System.Collections.IList made ? constList(made , x.Type , x) : null;
    }

    static BConstList constList(BExpr[] items , JType element , BExpr like) => new() {
        Value = new ConstantList { Element = element , Items = items } , Type = like.Type , Clr = like.Clr , Pos = like.Pos , Done = true
    };

    BExpr? constList(System.Collections.IList values , JType type , BExpr like)
    {
        if (values.Count > MaxConstantItems)
        {
            error(like.Pos , $"constexpr 컬렉션의 원소는 {MaxConstantItems}개까지입니다. ({values.Count}개)");
            return null;
        }
        var element = rt(type is ListType l ? l.Element : ((ArrayType)type).Element);
        var items = new BExpr[values.Count];
        for (int i = 0 ; i < items.Length ; i++)
        {
            var shape = new BLiteral { Type = element , Clr = element.Clr , Pos = like.Pos };
            if (values[i] is System.Collections.IList inner)
            {
                if (constList(inner , element , shape) is not BExpr made)
                    return null;
                items[i] = made;
            }
            else
                items[i] = lit(values[i] , shape);
        }
        return constList(items , element , new BLiteral { Type = type , Clr = type.Clr , Pos = like.Pos });
    }

    static bool constantTree(BExpr x) => x switch {
        BLiteral or BConstList or BShape => true,
        BTrack t => constantTree(t.Operand),
        BConvert cv => constantTree(cv.Operand),
        BList l => l.Items.All(constantTree),
        BIndex ix => constantTree(ix.Target) && constantTree(ix.Index),
        BCall { Kind: CallKind.Library , Overload: { Variadic: false , NeedsContext: false } o } c => (o.Pure || c.Library == spreadSymbol) && c.Args.All(constantTree),
        _ => false
    };

    /// <summary>constexpr 컬렉션을 복사하지 않고 읽는 식인지 (바뀔수 있는 곳에 넣으려면 <see cref="own"/>)</summary>
    static bool shared(BExpr e) => e switch {
        BConstList => true,
        BIndex ix => !immutable(ix.Clr) && shared(ix.Target),
        BConvert { Kind: ConvKind.Reference } cv => shared(cv.Operand),
        _ => false
    };

    /// <summary>constexpr 컬렉션을 값으로 읽음: 복사본을 만듦</summary>
    BExpr own(BExpr e)
    {
        if (!shared(e))
            return e;
        switch (e)
        {
            case BConstList list:
                return track(new BList {
                    Element = list.Value.Element , Items = list.Value.Items.Select(own).ToList() , Type = list.Type , Clr = list.Clr , Pos = list.Pos , Done = true
                });
            case BConvert cv:
                return new BConvert { Operand = own(cv.Operand) , Kind = cv.Kind , Explicit = cv.Explicit , Type = cv.Type , Clr = cv.Clr , Pos = cv.Pos , Done = true };
            default:
            {
                // 컬렉션의 컬렉션에서 실행할 때 고른 줄: 그 줄만 복사 (줄 안에 또 컬렉션이 있으면 전체를 복사한 뒤 고름)
                var ix = (BIndex)e;
                var element = rt(ix.Type is ListType l ? l.Element : ((ArrayType)ix.Type).Element);
                if (!Checker.Immutable(element))
                    return new BIndex { Target = own(ix.Target) , Index = ix.Index , Type = ix.Type , Clr = ix.Clr , Pos = ix.Pos , Done = true };
                var parts = new BList {
                    Element = PrimType.Object , Items = new List<BExpr> { node(ix , typeof(object) , ConvKind.Reference , ix.Pos) } ,
                    Type = new ArrayType(PrimType.Object) , Clr = typeof(object[]) , Pos = ix.Pos , Done = true
                };
                return track(withClr(spreadCall(parts , element , ix.Type , ix.Pos)));
            }
        }
    }

    // ---------- switch ----------

    /// <summary>switch의 케이스가 모두 서로 다른 상수인지 확인하고 값을 돌려줌</summary>
    BExpr switchValue(BSwitchValue sv)
    {
        var seen = new HashSet<object>();
        foreach (var k in sv.Cases)
        {
            int errors = program.Errors.Count;
            var x = constant(k);
            if (x is BLiteral l)
            {
                if (!seen.Add(caseKey(l.Value)))
                    error(k.Pos , $"switch에 케이스 {(l.Value is string s ? $"\"{s}\"" : l.Value is null ? "null" : Values.Show(l.Value))}이(가) 두번 있습니다." , JyunoErrorCode.DuplicateName);
            }
            else if (program.Errors.Count == errors)
                error(k.Pos , "switch의 케이스는 컴파일할 때 정해지는 상수여야 합니다. (상수, const, constexpr, enum의 멤버, 상수로 계산한 식)" , JyunoErrorCode.NotConstant);
        }
        return F(sv.Operand);
    }

    static object caseKey(object? value) => value switch {
        null => DBNull.Value,
        sbyte or byte or short or ushort or int or long => new BigInteger(Convert.ToInt64(value , CultureInfo.InvariantCulture)),
        uint or ulong => new BigInteger(Convert.ToUInt64(value , CultureInfo.InvariantCulture)),
        float f => (double)f,
        _ => value
    };

    /// <summary>값이 상수인 임시 변수 (switch의 값): 읽는 곳마다 그 상수</summary>
    static void fix(VariableSymbol v , BLiteral value)
    {
        v.Const = true;
        v.ConstReady = true;
        v.ConstInit = value;
        v.ConstValue = value.Value;
    }
    readonly HashSet<VariableSymbol> computing = new();
    /// <summary>지금 값을 구하는 상수</summary>
    VariableSymbol? current;

    void foldBlock(BBlock b)
    {
        for (int i = 0 ; i < b.Statements.Count ; i++)
            b.Statements[i] = foldStmt(b.Statements[i]);
    }

    /// <summary>문장의 식을 미리 계산. 조건이 상수인 if는 고른 쪽만 남김</summary>
    BStmt foldStmt(BStmt s)
    {
        ensureStack();
        switch (s)
        {
            case BBlock b:
                foldBlock(b);
                break;
            case BExprStmt e:
                e.Expr = F(e.Expr);
                break;
            case BAssign { Target: BVar { Symbol: var tmp } , Value: BSwitchValue sv } a:
                a.Value = switchValue(sv);
                if (a.Value is not BLiteral known)
                    break;
                fix(tmp , known);
                return new BBlock { Line = a.Line };
            case BAssign a:
                if (a.Target is BIndex ix)
                {
                    ix.Target = F(ix.Target);
                    ix.Index = F(ix.Index);
                }
                else if (a.Target is BField fl)
                    fl.Target = F(fl.Target);
                a.Value = F(a.Value);
                break;
            case BIf i:
                i.Condition = F(i.Condition);
                if (i.Condition is BLiteral { Value: bool cond })
                    return cond ? foldStmt(i.Then) : i.Else is null ? new BBlock { Line = i.Line } : foldStmt(i.Else);
                foldBlock(i.Then);
                if (i.Else is not null)
                    i.Else = foldStmt(i.Else);
                break;
            case BWhile w:
                w.Condition = F(w.Condition);
                foldBlock(w.Body);
                break;
            case BRepeat r:
                r.Count = F(r.Count);
                foldBlock(r.Body);
                break;
            case BFor f:
                // 원소가 바뀌지 않는 값이면 constexpr 컬렉션을 복사하지 않고 돎
                f.Source = Fc(f.Source);
                if (!Checker.Immutable(f.Variable.Type))
                    f.Source = own(f.Source);
                foldBlock(f.Body);
                break;
            case BReturn ret:
                if (ret.Value is not null)
                    ret.Value = F(ret.Value);
                break;
            case BThrow th:
                if (th.Value is not null && !th.Rethrow)
                    th.Value = F(th.Value);
                break;
            case BTry t:
                foldBlock(t.Body);
                if (t.Catch is not null)
                    foldBlock(t.Catch);
                if (t.Finally is not null)
                    foldBlock(t.Finally);
                break;
            case BTtl t:
                t.Seconds = F(t.Seconds);
                foldBlock(t.Body);
                break;
            case BYield y:
                foldBlock(y.Body);
                break;
            case BLock l:
                if (l.Target is not null)
                    l.Target = F(l.Target);
                foldBlock(l.Body);
                break;
            case BImport imp:
                if (imp.Path is not null)
                    imp.Path = F(imp.Path);
                break;
        }
        return s;
    }

    static bool isConst(BExpr e) => e is BLiteral;

    /// <summary>constexpr 함수에 넘기는 상수 (컬렉션은 함수가 바꿀수 있으므로 복사본)</summary>
    static object? constantValue(BExpr e) => e switch {
        BConstList list => list.Value.Copy(list.Clr),
        BConvert cv => constantValue(cv.Operand),
        _ => ((BLiteral)e).Value
    };

    BLiteral lit(object? value , BExpr like) => new() {
        Value = value , Type = like.Type , Clr = like.Clr , Pos = like.Pos , Done = true ,
        Kind = value switch {
            null => LiteralKind.Null, string => LiteralKind.String, char => LiteralKind.Char, bool => LiteralKind.Bool,
            float or double or decimal => LiteralKind.Real, _ => LiteralKind.Integer
        }
    };

    /// <summary>식의 상수 부분을 미리 계산 (계산한 노드는 상수로 바뀜). constexpr 컬렉션은 복사본</summary>
    BExpr F(BExpr e) => own(Fc(e));

    /// <summary><see cref="F"/>와 같지만 constexpr 컬렉션을 복사하지 않고 그대로 (<see cref="shared"/>). 읽기만 하는 곳에서 씀</summary>
    BExpr Fc(BExpr e)
    {
        if (folded.TryGetValue(e , out var r))
            return r;
        r = fcore(e);
        folded[e] = r;
        folded[r] = r;
        return r;
    }

    BExpr fcore(BExpr e)
    {
        ensureStack();
        switch (e)
        {
            case BVar v when v.Symbol.Const:
            {
                var c = v.Symbol;
                constValue(c);
                if (!c.ConstReady || c.ConstInit is null)
                    return e;
                if (c.ConstList is ConstantList items)
                    return new BConstList { Value = items , Type = v.Type , Clr = v.Clr , Pos = v.Pos , Done = true };
                return lit(c.ConstValue , v);
            }
            case BProperty { Symbol.IsConstant: true } p:
                return lit(p.Symbol.Constant , p);
            case BUnary u:
                u.Operand = F(u.Operand);
                return isConst(u.Operand) ? tryEval(u) : u;
            case BBinary b:
                b.Left = F(b.Left);
                // 왼쪽으로 정해지면 오른쪽은 계산하지 않음
                if (b.Op == BinaryOp.AndAlso && b.Left is BLiteral { Value: false } || b.Op == BinaryOp.OrElse && b.Left is BLiteral { Value: true })
                    return lit(b.Op == BinaryOp.OrElse , b);
                b.Right = F(b.Right);
                if (b.Op is BinaryOp.AndAlso or BinaryOp.OrElse && b.Left is BLiteral { Value: bool })
                    return b.Right;
                if (isConst(b.Left) && isConst(b.Right))
                    return track(tryEval(b) , b);
                // null 가능 타입은 왼쪽이 null이면 결과가 null이므로 오류가 아닐수 있음
                if (program.ValidConstantsOnly && b.Op is BinaryOp.Div or BinaryOp.Rem && b.Right is BLiteral { Value: { } divisor } && isZero(divisor) && Nullable.GetUnderlyingType(b.Clr) is null)
                    invalidConstant(b.Pos , Errors.Describe(new DivideByZeroException()));
                return track(b);
            case BConditional c:
                c.Condition = F(c.Condition);
                if (c.Condition is BLiteral { Value: bool cond })
                    return Fc(cond ? c.WhenTrue : c.WhenFalse);
                c.WhenTrue = F(c.WhenTrue);
                c.WhenFalse = F(c.WhenFalse);
                return c;
            case BConvert cv:
                cv.Operand = Fc(cv.Operand);
                if (cv.Kind != ConvKind.Reference)
                    cv.Operand = own(cv.Operand);
                return isConst(cv.Operand) ? tryEval(cv) : cv;
            case BLet l:
                l.Value = F(l.Value);
                if (l.Value is BLiteral known)
                {
                    fix(l.Symbol , known);
                    return Fc(l.Body);
                }
                l.Body = F(l.Body);
                return l;
            case BSwitchValue sv:
                return switchValue(sv);
            case BThrowValue th:
                th.Value = F(th.Value);
                return th;
            case BCall call:
            {
                if (call.Target is not null)
                    call.Target = F(call.Target);
                bool constexpr = call.Kind == CallKind.Script && call.Function!.Symbol.Constexpr;
                bool pure = call.Kind == CallKind.Library && call.Overload is { Pure: true , Variadic: false , NeedsContext: false } && immutable(call.Clr);
                for (int i = 0 ; i < call.Args.Count ; i++)
                    call.Args[i] = Fc(call.Args[i]);
                bool fixedArgs = call.Args.All(a => a is BLiteral or BConstList or BConvert { Kind: ConvKind.Reference , Operand: BConstList });
                // 순수 함수는 constexpr 컬렉션을 복사하지 않고 읽음
                if (!pure && !(constexpr && fixedArgs))
                    for (int i = 0 ; i < call.Args.Count ; i++)
                        call.Args[i] = own(call.Args[i]);
                if (!fixedArgs)
                    return track(call);
                if (constexpr)
                {
                    // constexpr 함수를 상수로 부름: 반드시 컴파일할 때 계산
                    try
                    {
                        var value = Interpret.Interpreter.Fold(program , call.Function! , call.Args.Select(constantValue).ToArray());
                        return lit(value , call);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        error(call.Pos , $"constexpr 함수 '{call.Function!.Symbol.Name}'을(를) 컴파일할 때 계산하다 오류가 났습니다: {Errors.Describe(ex)}" , JyunoErrorCode.ConstantFailed);
                        return call;
                    }
                }
                return pure ? track(tryEval(call) , call) : track(call);
            }
            case BMember m:
                m.Target = Fc(m.Target);
                if (m.Target is BConstList { Value: var counted } && m.Name is "Length" or "Count")
                    return lit(counted.Items.Length , m);
                if (isConst(m.Target) && m.Target.Clr == typeof(string) && m.Name == "Length" && m.Target is BLiteral { Value: string s })
                    return lit(s.Length , m);
                return m;
            case BIndex ix:
                ix.Target = Fc(ix.Target);
                ix.Index = F(ix.Index);
                if (ix.Index is BLiteral { Value: int at })
                {
                    // 상수 인덱스: 원소를 그대로 적은 것과 같음
                    if (ix.Target is BConstList { Value: var all })
                    {
                        if ((uint)at < (uint)all.Items.Length)
                            return all.Items[at] is BConstList inner
                                ? new BConstList { Value = inner.Value , Type = ix.Type , Clr = ix.Clr , Pos = ix.Pos , Done = true }
                                : lit(((BLiteral)all.Items[at]).Value , ix);
                        error(ix.Pos , $"인덱스 {at}이(가) constexpr 컬렉션{(all.Name is null ? "" : $" '{all.Name}'")}의 범위를 벗어났습니다. (원소 {all.Items.Length}개)" , JyunoErrorCode.ConstantOutOfRange);
                    }
                    else if (ix.Target is BLiteral { Value: string text })
                    {
                        if ((uint)at < (uint)text.Length)
                            return lit(text[at] , ix);
                        if (program.ValidConstantsOnly)
                            invalidConstant(ix.Pos , Errors.Describe(new IndexOutOfRangeException()));
                    }
                }
                return ix;
            case BList list:
                for (int i = 0 ; i < list.Items.Count ; i++)
                    list.Items[i] = F(list.Items[i]);
                return track(list);
            case BLambda l:
                foldBlock(l.Block);
                return l;
            case BNew n:
                for (int i = 0 ; i < n.Args.Count ; i++)
                    n.Args[i] = F(n.Args[i]);
                return track(n);
            case BField fl:
                fl.Target = F(fl.Target);
                return fl;
            case BCopy cp:
                cp.Operand = F(cp.Operand);
                return track(cp);
            case BSlice sl:
                sl.Operand = F(sl.Operand);
                return track(sl);
            case BAs a:
                a.Operand = F(a.Operand);
                return a;
            default:
                return e;
        }
    }

    // ---------- 메모리 한도 ----------

    /// <summary>값을 새로 만드는 식이면 크기를 세는 노드로 감쌈 (한도를 켜고 컴파일할 때만)</summary>
    BExpr track(BExpr e , BExpr? folded = null)
    {
        if (!program.TrackMemory || e.Clr is null)
            return e;
        // 미리 계산한 문자열: 계산하지 않았을 때처럼 실행할 때마다 셈
        if (e is BLiteral)
        {
            if (e.Clr != typeof(string) || e.Clr != folded?.Clr || track(folded) is not BTrack)
                return e;
            return new BTrack { Operand = e , Shape = Memory.String , Type = e.Type , Clr = e.Clr , Pos = e.Pos , Done = true };
        }
        int shape;
        long unit;
        switch (e)
        {
            case BNew n:
                (shape, unit) = (Memory.Fixed, objectSize(n.Class));
                break;
            case BSlice sl:
                (shape, unit) = (Memory.Fixed, objectSize(sl.Target));
                break;
            case BCopy:
                if (Unifier.StructOf(e.Type) is not TypeSymbol cls)
                    return e;
                (shape, unit) = (Memory.Fixed, objectSize(cls));
                break;
            case BBinary { Concat: true }:
            case BList:
            case BCall { Kind: CallKind.Library , Method: MethodInfo m } when createsValue(m):
                if (!Memory.ShapeOf(e.Clr , out shape , out unit))
                    return e;
                break;
            default:
                return e;
        }
        return new BTrack { Operand = e , Shape = shape , Unit = unit , Type = e.Type , Clr = e.Clr , Pos = e.Pos , Done = true };
    }

    long objectSize(TypeSymbol cls) => Memory.ObjectSize(cls.Fields.Select(f => clr(f.Type)));

    /// <summary>Jyuno 라이브러리 함수 중 새 값을 만들어 돌려주는 것 (T를 돌려주는 제네릭 함수와 호스트 함수는 세지 않음)</summary>
    static bool createsValue(MethodInfo m)
    {
        if (m.DeclaringType?.Assembly != typeof(Memory).Assembly || m.IsDefined(typeof(Library.NoTrackAttribute) , false))
            return false;
        var definition = m.IsGenericMethod ? m.GetGenericMethodDefinition() : m;
        return !definition.ReturnType.IsGenericParameter;
    }

    static bool immutableScalar(Type t) => t.IsPrimitive || t == typeof(decimal) || t == typeof(BigInteger);

    static bool immutable(Type t) => immutableScalar(t) || t == typeof(string) || Nullable.GetUnderlyingType(t) is Type u && immutableScalar(u);

    /// <summary>언제나 오류가 나는 상수 계산 (AOT). 제네릭 함수의 인스턴스마다 같은 오류를 넣지 않음</summary>
    void invalidConstant(SourcePos pos , string reason)
    {
        string message = $"상수 계산이 올바르지 않습니다: {reason} (AOT는 상수 계산이 모두 올바를 때만 빌드합니다)";
        if (!program.Errors.Exists(d => d.Pos.Equals(pos) && d.File == unit?.File && d.Message == message))
            error(pos , message , JyunoErrorCode.ConstantFailed);
    }

    /// <summary>나누면 오류가 나는 0 (실수의 0은 Infinity나 NaN이 됨)</summary>
    static bool isZero(object value) => value switch {
        float or double or bool or char or string => false,
        BigInteger b => b.IsZero,
        IConvertible c => c.ToDecimal(CultureInfo.InvariantCulture) == 0,
        _ => false
    };

    // 미리 계산 (요청하지 않은 최적화라서 오류가 나면 실행할 때로 미룸. AOT는 컴파일 오류)
    BExpr tryEval(BExpr e)
    {
        if (e.Clr == typeof(void))
            return e;
        try
        {
            return lit(Interpret.Interpreter.Evaluate(program , e) , e);
        }
        catch (OverflowException) when (e is BBinary b && Effects.Overflows(b) || e is BUnary u && Effects.Overflows(u) || e is BConvert c && Effects.Overflows(c))
        {
            // 상수끼리의 정수 계산이 넘침 (C#과 같이 컴파일 오류)
            string message = $"상수 계산의 결과가 '{Unifier.Underlying(e.Type).Show()}'의 범위를 넘습니다. (더 큰 타입의 상수를 쓰거나, 순환이 필요하면 unchecked {{ }} 안에서 계산하세요)";
            if (!program.Errors.Exists(d => d.Pos.Equals(e.Pos) && d.File == unit?.File && d.Message == message))
                error(e.Pos , message , JyunoErrorCode.ConstantOutOfRange);
            return e;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // 한도에 걸리거나 호스트 함수가 낸 오류는 계산이 틀린 것이 아니므로 실행할 때로
            if (program.ValidConstantsOnly && Errors.Catchable(ex))
                invalidConstant(e.Pos , Errors.Describe(ex));
            return e;
        }
    }
}

/// <summary>참조로 비교 (netstandard2.1에는 ReferenceEqualityComparer가 없음)</summary>
sealed class RefEq : IEqualityComparer<object>
{
    public static readonly RefEq Instance = new();
    public new bool Equals(object? x , object? y) => ReferenceEquals(x , y);
    public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
}
