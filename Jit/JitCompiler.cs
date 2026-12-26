using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Jyuno.Execution;
using Jyuno.Interpret;
using Jyuno.Semantics;
using Jyuno.Syntax;
using E = System.Linq.Expressions.Expression;

namespace Jyuno.Jit;

/// <summary>
/// JIT 엔진: 파일과 함수를 Expression 트리로 바꾸고 .NET JIT로 컴파일합니다.
/// 함수는 처음 불릴 때 컴파일합니다. 결과(값, 오류, 줄 번호)는 Interpret 엔진과 같습니다.
/// </summary>
sealed class JitCompiler : Backend
{
    readonly ScriptProgram program;
    readonly Dictionary<FunctionInstance , object> boxes = new();
    readonly Dictionary<UnitInfo , Func<ExecContext , object?>> units = new();
    readonly Dictionary<MethodInfo , Delegate> methods = new();

    public JitCompiler(ScriptProgram program) => this.program = program;

    // ================= 실행 =================

    public override object? RunUnit(ExecContext ctx , UnitInfo unit)
    {
        Func<ExecContext , object?> run;
        lock (units)
        {
            if (!units.TryGetValue(unit , out run!))
            {
                run = compileUnit(unit);
                units[unit] = run;
            }
        }
        ctx.Position = unit.Base;
        return run(ctx);
    }

    /// <summary>import: 한번만 실행 (여러 스레드가 함께 import하면 한쪽이 다 실행할 때까지 기다림)</summary>
    public void RunImport(ExecContext ctx , UnitInfo unit)
    {
        var gate = ctx.EnterLock(ctx.Main.ImportLock);
        try
        {
            if (!ctx.Executed.Add(unit))
                return;
            int position = ctx.Position;
            RunUnit(ctx , unit);
            ctx.Position = position;
        }
        finally
        {
            ctx.ExitLock(gate);
        }
    }

    public void RunImportPath(ExecContext ctx , string path , UnitInfo importer) => RunImport(ctx , program.ImportAtRunTime(path , importer));

    /// <summary>함수 값과 호스트에 주는 델리게이트 (실행 문맥을 스스로 찾음)</summary>
    public override Delegate GetDelegate(FunctionInstance inst , object home)
    {
        var ps = inst.ParamTypes.Select(p => p.Clr).ToArray();
        var type = inst.FuncType.Clr;
        if (ps.Length <= ContextBound.MaxParams)
        {
            var d = ContextBound.Bind(compileValue(inst) , ps , inst.ReturnType.Clr , home);
            return d.GetType() == type ? d : Delegate.CreateDelegate(type , d.Target , d.Method);
        }
        var args = ps.Select((p , i) => E.Parameter(p , "a" + i)).ToList();
        return E.Lambda(type , E.Invoke(E.Constant(compileValue(inst)) , args.Prepend<E>(E.Call(ofMethod , E.Constant(home , typeof(object))))) , inst.Symbol.FullName , args).Compile();
    }

    public override Delegate GetMethod(FunctionInstance inst) => Compile(inst);

    // 함수마다 델리게이트를 담는 상자 (처음 부를 때 채움)
    static object box(Dictionary<FunctionInstance , object> all , FunctionInstance inst , Type type)
    {
        lock (all)
        {
            if (!all.TryGetValue(inst , out var b))
                all[inst] = b = Activator.CreateInstance(typeof(StrongBox<>).MakeGenericType(type))!;
            return b;
        }
    }

    readonly Dictionary<FunctionInstance , object> values = new();

    /// <summary>바로 부르는 델리게이트의 타입: 첫 매개변수로 실행 문맥을 받음</summary>
    static Type directType(FunctionInstance inst) =>
        E.GetDelegateType(inst.ParamTypes.Select(p => p.Clr).Prepend(typeof(ExecContext)).Append(inst.ReturnType.Clr).ToArray());

    /// <summary>함수 인스턴스를 컴파일 (이미 했으면 그 델리게이트)</summary>
    public Delegate Compile(FunctionInstance inst)
    {
        var type = directType(inst);
        var b = (IStrongBox)box(boxes , inst , type);
        lock (b)
        {
            if (b.Value is Delegate done)
                return done;
            program.EnsureFinalized(inst);
            var body = new Body(this , inst.Symbol.Unit , inst.ReturnType.Clr);
            var ps = inst.Params.Select(p => body.Declare(p)).Prepend(body.Ctx).ToList();
            var lambda = E.Lambda(type , function(body , inst) , inst.Symbol.FullName , ps);
            var d = lambda.Compile();
            b.Value = d;
            return d;
        }
    }

    /// <summary>함수 값의 코드 (인스턴스들이 함께 씀): 부르는 쪽(라이브러리, 호스트)이 오류를 잡아도 호출 깊이가 맞게 되돌림</summary>
    Delegate compileValue(FunctionInstance inst)
    {
        var type = directType(inst);
        var b = (IStrongBox)box(values , inst , type);
        lock (b)
        {
            if (b.Value is Delegate done)
                return done;
            var direct = Compile(inst);
            var summary = inst.Summary;
            // 되돌릴 것도 복사할 것도 없으면 그대로
            if (summary.Leaf && !summary.Throws && inst.CopyParams?.Contains(true) != true)
            {
                b.Value = direct;
                return direct;
            }
            var ctx = E.Parameter(typeof(ExecContext) , "ctx");
            var ps = inst.ParamTypes.Select((p , i) => E.Parameter(p.Clr , "a" + i)).ToList();
            E call = E.Invoke(E.Constant(direct) , ps.Select((p , i) => inst.CopyParams?[i] == true ? E.Call(copyOf , p) : (E)p).Prepend(ctx));
            var list = new List<E>();
            var vars = new List<ParameterExpression>();
            if (summary.Leaf && !summary.Throws)
                list.Add(call);
            else
            {
                var position = E.Variable(typeof(int) , "position");
                var depth = E.Variable(typeof(int) , "depth");
                var result = call.Type == typeof(void) ? null : E.Variable(call.Type , "result");
                vars.Add(position);
                vars.Add(depth);
                list.Add(E.Assign(position , E.Field(ctx , positionField)));
                if (result is not null)
                {
                    vars.Add(result);
                    call = E.Assign(result , call);
                }
                if (summary.Leaf)
                    list.Add(call);
                else
                {
                    list.Add(E.Assign(depth , E.Property(ctx , depthProperty)));
                    list.Add(E.TryFinally(call.Type == typeof(void) ? call : E.Block(typeof(void) , call) , E.Assign(E.Property(ctx , depthProperty) , depth)));
                }
                list.Add(E.Assign(E.Field(ctx , positionField) , position));
                list.Add(result ?? (E)E.Empty());
            }
            var d = E.Lambda(type , E.Block(inst.ReturnType.Clr , vars , list) , inst.Symbol.FullName , ps.Prepend(ctx)).Compile();
            b.Value = d;
            return d;
        }
    }

    HashSet<VariableSymbol>? privateGlobals;

    /// <summary>파일의 최상위 코드만 쓰는 전역 변수: 지역 변수로 두고 끝날 때 전역 변수에 넣음 (<see cref="Script.GetGlobal"/>이 봄)</summary>
    List<VariableSymbol> localGlobals(UnitInfo unit)
    {
        if (program.Interactive)
            return new();
        lock (program.CompileLock)
        {
            foreach (var inst in program.Instances.ToList())
                program.EnsureFinalized(inst);
            CopyElision.Apply(program , program.Globals.Where(g => g.Unit is not null).Select(g => g.Unit!).Append(unit).Distinct().ToList());
            privateGlobals = BoundTree.PrivateGlobals(program , program.Globals.Where(g => g.Unit is not null).Select(g => g.Unit!).Append(unit).Distinct().ToList() , visible: true);
            return program.Globals.Where(g => g.Unit == unit && privateGlobals.Contains(g)).ToList();
        }
    }

    Func<ExecContext , object?> compileUnit(UnitInfo unit)
    {
        var body = new Body(this , unit , typeof(object));
        foreach (var v in unit.TopLevel.Locals)
            if (!v.BlockScoped)
                body.Locals.Add(body.Declare(v));
        var promoted = localGlobals(unit);
        var before = new List<E>();
        var after = new List<E>();
        foreach (var g in promoted)
        {
            var p = body.Declare(g);
            body.Locals.Add(p);
            before.Add(E.Assign(p , global(g , body)));
            after.Add(E.Assign(global(g , body) , p));
        }
        body.Depth = E.Variable(typeof(int) , "depth");
        E code = E.Block(typeof(void) , block(unit.Block , body) , E.Label(body.ReturnLabel));
        if (after.Count > 0)
            code = E.TryFinally(code , E.Block(typeof(void) , after));
        var all = E.Block(typeof(object) , body.Locals.Append(body.Result!).Append(body.Depth).Concat(body.Hoisted.Select(h => h.variable)) ,
            before.Concat(body.Hoisted.Select(h => (E)E.Assign(h.variable , h.value)))
                .Append(E.Assign(body.Depth , E.Property(body.Ctx , depthProperty)))
                .Append(code)
                .Append(body.Result!));
        return E.Lambda<Func<ExecContext , object?>>(all , unit.ToString() , new[] { body.Ctx }).Compile();
    }

    // ================= 본문 =================

    sealed class Body
    {
        public Body(JitCompiler owner , UnitInfo unit , Type ret)
        {
            Unit = unit;
            Ret = ret;
            ReturnLabel = E.Label("return");
            Result = ret == typeof(void) ? null : E.Variable(ret , "result");
        }
        public readonly UnitInfo Unit;
        public readonly Type Ret;
        /// <summary>return이 가는 곳 (값은 <see cref="Result"/>에 넣고 감: try 밖으로는 값을 가지고 뛸수 없음)</summary>
        public readonly LabelTarget ReturnLabel;
        public readonly ParameterExpression? Result;
        public readonly Dictionary<VariableSymbol , ParameterExpression> Vars = new();
        public readonly List<ParameterExpression> Locals = new();
        public readonly Stack<(LabelTarget brk, LabelTarget cont)> Loops = new();
        public readonly Dictionary<BExpr , E> Subst = new(RefEq.Instance);
        public Body? Parent;
        /// <summary>이 본문을 실행하는 문맥 (들어올 때 지금 스레드의 문맥을 읽어 둠)</summary>
        public readonly ParameterExpression Ctx = E.Variable(typeof(ExecContext) , "ctx");
        /// <summary>yield 블록 안 (문장마다 확인 지점)</summary>
        public int Yield;
        /// <summary>호출 깊이 (오류를 잡은 뒤에 되돌림). 다른 함수를 부르지 않는 본문은 null</summary>
        public ParameterExpression? Depth;
        /// <summary>지금 문맥의 실행 위치로 알고 있는 값 (모르면 -1)</summary>
        public int Position = -1;
        /// <summary>지금 만드는 문장의 실행 위치</summary>
        public int Current;
        /// <summary>지금 만드는 식 다음에 같은 문장에서 오류가 날수 있음</summary>
        public bool After;
        /// <summary>반복 안에서 쓰는 전역 변수와 함수의 상자: 들어올 때 한번만 읽음</summary>
        public readonly List<(ParameterExpression variable, E value)> Hoisted = new();
        readonly Dictionary<object , ParameterExpression> hoisted = new(ReferenceComparer.Instance);

        public E Constant(object value)
        {
            if (Loops.Count == 0 && !hoisted.ContainsKey(value))
                return E.Constant(value);
            if (!hoisted.TryGetValue(value , out var p))
            {
                hoisted[value] = p = E.Variable(value.GetType() , "h" + hoisted.Count);
                Hoisted.Add((p, E.Constant(value)));
            }
            return p;
        }

        /// <summary>인스턴스마다 다른 값: 반복 안에서 쓰면 들어올 때 한번만 읽음</summary>
        public E PerInstance(object key , E value)
        {
            if (Loops.Count == 0 && !hoisted.ContainsKey(key))
                return value;
            if (!hoisted.TryGetValue(key , out var p))
            {
                hoisted[key] = p = E.Variable(value.Type , "h" + hoisted.Count);
                Hoisted.Add((p, value));
            }
            return p;
        }

        public ParameterExpression Declare(VariableSymbol v)
        {
            var p = E.Variable(v.Type.Find().Clr , v.Name);
            Vars[v] = p;
            return p;
        }

        public ParameterExpression Find(VariableSymbol v)
        {
            for (var b = this ; b is not null ; b = b.Parent)
                if (b.Vars.TryGetValue(v , out var p))
                    return p;
            throw new InvalidOperationException($"변수 '{v.Name}'의 자리가 없습니다.");
        }
    }

    sealed class ReferenceComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceComparer Instance = new();
        bool IEqualityComparer<object>.Equals(object? x , object? y) => ReferenceEquals(x , y);
        int IEqualityComparer<object>.GetHashCode(object x) => RuntimeHelpers.GetHashCode(x);
    }

    static MethodInfo method(string name , params Type[] types) => typeof(ExecContext).GetMethod(name , types)!;
    static readonly FieldInfo positionField = typeof(ExecContext).GetField(nameof(ExecContext.Position))!;
    static readonly PropertyInfo depthProperty = typeof(ExecContext).GetProperty(nameof(ExecContext.Depth))!;
    static readonly MethodInfo enterMethod = method(nameof(ExecContext.Enter));
    static readonly MethodInfo enterLeafMethod = method(nameof(ExecContext.EnterLeaf));
    static readonly MethodInfo exitMethod = method(nameof(ExecContext.Exit) , typeof(int));
    static readonly MethodInfo tickMethod = method(nameof(ExecContext.TickAt) , typeof(int));
    static readonly MethodInfo ofMethod = method(nameof(ExecContext.Of) , typeof(object));

    static readonly PropertyInfo mainProperty = typeof(ExecContext).GetProperty(nameof(ExecContext.Main) , BindingFlags.Instance | BindingFlags.NonPublic)!;
    static readonly MethodInfo globalMethod = typeof(ExecContext).GetMethod(nameof(ExecContext.Global) , BindingFlags.Instance | BindingFlags.NonPublic)!;

    // 인스턴스에서 지금 스레드의 문맥. 스레드를 만들수 없는 프로그램은 인스턴스의 문맥이 하나뿐이라서 찾지 않음
    E of(E home) => program.HasThreads ? E.Call(ofMethod , home) : home;
    static E setPosition(int position , Body b) => E.Assign(E.Field(b.Ctx , positionField) , E.Constant(position));
    static E restoreDepth(Body b) => E.Assign(E.Property(b.Ctx , depthProperty) , b.Depth!);

    void locals(Body body , BodyInfo info)
    {
        foreach (var v in info.Locals)
            if (!v.BlockScoped && !body.Vars.ContainsKey(v))
                body.Locals.Add(body.Declare(v));
    }

    /// <summary>
    /// 스크립트 함수의 본문: 실행 문맥을 매개변수로 받음. 다른 함수를 부르지 않으면 깊이를 세지 않고,
    /// 오류로 나갈 때는 오류를 잡는 쪽이 깊이를 되돌림 (함수마다 try/finally를 두지 않음)
    /// </summary>
    E function(Body body , FunctionInstance inst)
    {
        locals(body , inst.Body);
        bool leaf = inst.Summary.Leaf;
        if (!leaf)
            body.Depth = E.Variable(typeof(int) , "depth");
        var code = block(inst.Block , body);
        var list = new List<E> { leaf ? E.Call(body.Ctx , enterLeafMethod) : E.Assign(body.Depth! , E.Call(body.Ctx , enterMethod)) };
        list.AddRange(body.Hoisted.Select(h => (E)E.Assign(h.variable , h.value)));
        list.Add(code);
        list.Add(E.Label(body.ReturnLabel));
        if (!leaf)
            list.Add(E.Call(body.Ctx , exitMethod , body.Depth!));
        return finish(body , list);
    }

    static E finish(Body body , List<E> list)
    {
        var vars = new List<ParameterExpression>(body.Locals);
        vars.AddRange(body.Hoisted.Select(h => h.variable));
        if (body.Depth is not null)
            vars.Add(body.Depth);
        if (body.Result is not null)
        {
            vars.Add(body.Result);
            list.Add(body.Result);
        }
        return E.Block(body.Ret , vars , list);
    }

    /// <summary>람다의 본문: 지금 스레드의 문맥을 찾고, 호출 깊이와 실행 위치를 되돌림</summary>
    E lambdaBody(Body body , BLambda l , E home)
    {
        locals(body , l.Body);
        body.Locals.Add(body.Ctx);
        var summary = new FunctionSummary(l.Block);
        if (!summary.Leaf)
            body.Depth = E.Variable(typeof(int) , "depth");
        var position = E.Variable(typeof(int) , "position");
        var code = block(l.Block , body);
        var list = new List<E> { E.Assign(body.Ctx , of(home)) };
        if (summary.Throws)
        {
            body.Locals.Add(position);
            list.Add(E.Assign(position , E.Field(body.Ctx , positionField)));
        }
        list.Add(summary.Leaf ? E.Call(body.Ctx , enterLeafMethod) : E.Assign(body.Depth! , E.Call(body.Ctx , enterMethod)));
        list.AddRange(body.Hoisted.Select(h => (E)E.Assign(h.variable , h.value)));
        if (summary.Leaf)
        {
            list.Add(code);
            list.Add(E.Label(body.ReturnLabel));
        }
        else
            list.Add(E.TryFinally(E.Block(typeof(void) , code , E.Label(body.ReturnLabel)) , E.Call(body.Ctx , exitMethod , body.Depth!)));
        if (summary.Throws)
            list.Add(E.Assign(E.Field(body.Ctx , positionField) , position));
        return finish(body , list);
    }

    // ---------- 실행 위치 (AOT의 CSharpGenerator와 같은 규칙) ----------

    /// <summary>오류가 날수 있는 문장 앞에 쓸 실행 위치 (이미 그 위치면 null)</summary>
    static E? at(Body body , int line , bool throws)
    {
        body.Current = body.Unit.Base + line;
        if (!throws || body.Position == body.Current)
            return null;
        body.Position = body.Current;
        return setPosition(body.Current , body);
    }

    E root(BExpr e , Body body , bool after = false)
    {
        bool saved = body.After;
        body.After = after;
        var x = expr(e , body);
        body.After = saved;
        if (Effects.Moves(e))
            body.Position = -1;
        return x;
    }

    E part(BExpr e , Body body , bool after)
    {
        bool saved = body.After;
        body.After |= after;
        var x = expr(e , body);
        body.After = saved;
        return x;
    }

    /// <summary>실행 위치를 바꾸는 함수를 불렀는데 같은 문장에서 오류가 더 날수 있으면 위치를 다시 씀</summary>
    static E moved(E call , bool after , Body body)
    {
        if (!after || call.Type == typeof(void))
            return call;
        var tmp = E.Variable(call.Type , "v");
        return E.Block(call.Type , new[] { tmp } , E.Assign(tmp , call) , setPosition(body.Current , body) , tmp);
    }

    // ================= 문장 =================

    E block(BBlock b , Body body)
    {
        var list = new List<E>(b.Statements.Count * 2 + 1);
        foreach (var s in b.Statements)
        {
            if (body.Yield > 0)
                list.Add(tick(body , s.Line));
            if (at(body , s.Line , Effects.StatementThrows(s)) is E set)
                list.Add(set);
            list.Add(stmt(s , body));
        }
        if (list.Count == 0)
            list.Add(E.Empty());
        return E.Block(typeof(void) , list);
    }

    E stmt(BStmt s , Body body)
    {
        ExecContext.EnsureStack();
        switch (s)
        {
            case BBlock b:
                return block(b , body);
            case BExprStmt e:
            {
                var x = root(e.Expr , body);
                return x.Type == typeof(void) ? x : E.Block(typeof(void) , x);
            }
            case BAssign a:
                return assign(a , body);
            case BIf i:
            {
                var condition = root(i.Condition , body , Effects.ConditionsThrow(i.Else));
                // 할 일이 없는 if는 조건만 계산: 두 갈래가 같은 자리로 가는 분기가 겹친 try의 처음에 있으면 .NET 11의 JIT가 죽음 (프로세스가 끝남)
                if (nothing(i.Then) && nothing(i.Else))
                    return E.Block(typeof(void) , condition);
                int before = body.Position;
                var then = block(i.Then , body);
                int position = body.Position;
                body.Position = before;
                var otherwise = i.Else is null ? null : stmt(i.Else , body);
                if (body.Position != position)
                    body.Position = -1;
                return otherwise is null ? E.IfThen(condition , then) : E.IfThenElse(condition , then , otherwise);
            }
            case BWhile w:
            {
                var brk = E.Label("break");
                var cont = E.Label("continue");
                body.Loops.Push((brk, cont));
                body.Position = -1;
                var set = at(body , w.Line , Effects.Throws(w.Condition)) ?? E.Empty();
                var condition = root(w.Condition , body);
                var inner = block(w.Body , body);
                body.Loops.Pop();
                body.Position = -1;
                return E.Loop(E.Block(
                    set ,
                    E.IfThen(E.Not(condition) , E.Break(brk)) ,
                    tick(body , w.Line) ,
                    inner) , brk , cont);
            }
            case BRepeat r:
            {
                var n = E.Variable(typeof(long) , "n");
                var i = E.Variable(typeof(long) , "i");
                return counted(body , n , i , root(r.Count , body) , r);
            }
            case BFor f:
                return forLoop(f , body);
            case BBreak:
                return E.Break(body.Loops.Peek().brk);
            case BContinue:
                return E.Continue(body.Loops.Peek().cont);
            case BReturn ret:
                if (ret.Value is null || body.Result is null)
                    return E.Return(body.ReturnLabel);
                return E.Block(E.Assign(body.Result , root(ret.Value , body)) , E.Return(body.ReturnLabel));
            case BThrow th:
                if (th.Rethrow)
                    return E.Throw(E.Call(typeof(ExecContext).GetMethod(nameof(ExecContext.Rethrow))! , root(th.Value! , body)));
                return E.Throw(E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.Throw))! , root(th.Value! , body , true)));
            case BTry t:
                return tryStmt(t , body);
            case BTtl t:
            {
                var frame = E.Variable(typeof(object) , "ttl");
                var ex = E.Variable(typeof(Exception) , "e");
                var push = E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.PushTtl))! , root(t.Seconds , body));
                var pop = E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.PopTtl))! , frame);
                var isTtl = E.Call(typeof(ExecContext).GetMethod(nameof(ExecContext.IsTtlOf))! , ex , frame);
                var ttlBody = block(t.Body , body);
                body.Position = -1;
                return E.Block(new[] { frame } ,
                    E.Assign(frame , push) ,
                    E.IfThen(E.NotEqual(frame , E.Constant(null)) ,
                        E.TryCatchFinally(ttlBody , pop , E.Catch(ex , E.Block(typeof(void) , restoreDepth(body)) , isTtl))));
            }
            case BYield y:
            {
                body.Yield++;
                var inner = block(y.Body , body);
                body.Position = -1;
                body.Yield--;
                return E.Block(
                    E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.EnterYield))!) ,
                    E.TryFinally(inner , E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.ExitYield))!)));
            }
            case BLock l:
            {
                var o = E.Variable(typeof(object) , "lock");
                E target = l.Target is null
                    ? E.Property(body.Ctx , nameof(ExecContext.GlobalLock))
                    : E.Convert(root(l.Target , body , true) , typeof(object));
                var lockBody = block(l.Body , body);
                body.Position = -1;
                return E.Block(new[] { o } ,
                    E.Assign(o , E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.EnterLock))! , target)) ,
                    E.TryFinally(lockBody , E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.ExitLock))! , o)));
            }
            case BImport imp:
                body.Position = -1;
                if (imp.Unit is not null)
                    return E.Call(E.Constant(this) , typeof(JitCompiler).GetMethod(nameof(RunImport))! , body.Ctx , E.Constant(imp.Unit));
                return E.Call(E.Constant(this) , typeof(JitCompiler).GetMethod(nameof(RunImportPath))! , body.Ctx , expr(imp.Path! , body) , E.Constant(imp.Importer));
            default:
                throw new InvalidOperationException("알수 없는 문장: " + s.GetType().Name);
        }
    }

    static bool nothing(BStmt? s) => s is null || s is BBlock b && b.Statements.TrueForAll(nothing);

    static E tick(Body body , int line) => E.Call(body.Ctx , tickMethod , E.Constant(body.Unit.Base + line));

    // 0부터 n-1까지 도는 반복 (repeat)
    E counted(Body body , ParameterExpression n , ParameterExpression i , E count , BRepeat r)
    {
        var brk = E.Label("break");
        var cont = E.Label("continue");
        body.Loops.Push((brk, cont));
        body.Position = -1;
        var inner = block(r.Body , body);
        body.Loops.Pop();
        body.Position = -1;
        var loop = E.Loop(E.Block(
            E.IfThen(E.GreaterThanOrEqual(i , n) , E.Break(brk)) ,
            tick(body , r.Line) ,
            inner ,
            E.Label(cont) ,
            E.Assign(i , E.Add(i , E.Constant(1L)))) , brk);
        return E.Block(new[] { n , i } , E.Assign(n , count) , E.Assign(i , E.Constant(0L)) , loop);
    }

    E forLoop(BFor f , Body body)
    {
        var source = E.Variable(f.Source.Clr , "source");
        var i = E.Variable(typeof(int) , "i");
        var from = root(f.Source , body , true);
        var variable = body.Declare(f.Variable);
        E element = f.Kind switch {
            ForKind.Array => E.ArrayIndex(source , i),
            ForKind.String => E.Call(source , typeof(string).GetMethod("get_Chars")! , i),
            _ => E.Property(source , "Item" , i)
        };
        // 리스트는 반복마다 Count를 다시 읽음 (반복 중에 원소를 더해도 Interpret와 같게)
        E count = f.Kind switch {
            ForKind.Array => E.ArrayLength(source),
            ForKind.String => E.Property(source , "Length"),
            _ => E.Property(source , "Count")
        };
        var brk = E.Label("break");
        var cont = E.Label("continue");
        body.Loops.Push((brk, cont));
        body.Position = -1;
        var inner = block(f.Body , body);
        body.Loops.Pop();
        body.Position = -1;
        var loop = E.Loop(E.Block(
            E.IfThen(E.GreaterThanOrEqual(i , count) , E.Break(brk)) ,
            tick(body , f.Line) ,
            E.Block(new[] { variable } , E.Assign(variable , f.CopyElement ? copy(element , Unifier.StructOf(f.Variable.Type)!) : element) , inner) ,
            E.Label(cont) ,
            E.Assign(i , E.Add(i , E.Constant(1)))) , brk);
        return E.Block(new[] { source , i } , E.Assign(source , from) , E.Assign(i , E.Constant(0)) , loop);
    }

    E tryStmt(BTry t , Body body)
    {
        var tryBody = block(t.Body , body);
        CatchBlock? handler = null;
        if (t.Catch is not null)
        {
            var ex = E.Variable(typeof(Exception) , "e");
            var errVar = body.Declare(t.CatchVariable!);
            var filter = E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.CatchFilter))! , ex);
            body.Position = -1;
            var handlerBody = E.Block(typeof(void) , new[] { errVar } ,
                restoreDepth(body) ,
                E.Assign(errVar , E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.ToError))! , ex)) ,
                block(t.Catch , body));
            handler = E.Catch(ex , handlerBody , filter);
        }
        body.Position = -1;
        E? fin = t.Finally is null ? null : E.Block(typeof(void) , restoreDepth(body) , block(t.Finally , body));
        body.Position = -1;
        E inner = handler is null ? tryBody : E.TryCatch(tryBody , handler);
        if (fin is null)
            return inner;
        // 호출 깊이나 스택의 한도 오류로 나가면 finally를 건너뜀
        var skip = E.Variable(typeof(bool) , "skip");
        var error = E.Variable(typeof(Exception) , "e");
        return E.Block(typeof(void) , new[] { skip } ,
            E.Assign(skip , E.Constant(false)) ,
            E.TryCatchFinally(E.Block(typeof(void) , inner) , E.IfThen(E.Not(skip) , fin) ,
                E.Catch(error , E.Block(typeof(void) , E.Rethrow()) , E.Call(typeof(ExecContext).GetMethod(nameof(ExecContext.SkipFinally))! , error , skip))));
    }

    E assign(BAssign a , Body body)
    {
        switch (a.Target)
        {
            case BVar v:
                return E.Block(typeof(void) , E.Assign(variable(v.Symbol , body) , root(a.Value , body)));
            case BProperty p:
            {
                var value = E.Variable(p.Clr , "value");
                return E.Block(typeof(void) , new[] { value } ,
                    E.Assign(value , root(a.Value , body , true)) ,
                    hostGuard(E.Invoke(E.Constant(p.Symbol.Setter) , value)));
            }
            case BIndex ix:
            {
                var target = E.Variable(ix.Target.Clr , "target");
                var index = E.Variable(typeof(int) , "index");
                var value = E.Variable(ix.Clr , "value");
                var vars = new[] { target , index , value };
                var setTarget = E.Assign(target , root(ix.Target , body , true));
                var setIndex = E.Assign(index , root(ix.Index , body , true));
                if (a.Compound)
                {
                    body.Subst[ix.Target] = target;
                    body.Subst[ix.Index] = index;
                }
                var setValue = E.Assign(value , root(a.Value , body , true));
                body.Subst.Remove(ix.Target);
                body.Subst.Remove(ix.Index);
                E store = ix.Target.Clr.IsArray
                    ? E.Assign(E.ArrayAccess(target , index) , value)
                    : E.Assign(E.Property(target , "Item" , index) , value);
                return E.Block(typeof(void) , vars , setTarget , setIndex , setValue , store);
            }
            case BField fl:
            {
                var target = E.Variable(typeof(ScriptObject) , "target");
                var value = E.Variable(fl.Clr , "value");
                bool stores = Effects.StoreThrows(fl);
                var setTarget = E.Assign(target , root(fl.Target , body , stores || Effects.Throws(a.Value)));
                if (a.Compound)
                    body.Subst[fl.Target] = target;
                var setValue = E.Assign(value , root(a.Value , body , stores));
                body.Subst.Remove(fl.Target);
                var field = fieldOf(target , fl.Field);
                var store = field is null ? (E)E.Call(fieldSet.MakeGenericMethod(fl.Clr) , target , E.Constant(fl.Field.Index) , value)
                    : E.Assign(field , field.Type == value.Type ? value : E.Convert(value , field.Type));
                return E.Block(typeof(void) , new[] { target , value } , setTarget , setValue , store);
            }
            default:
                throw new InvalidOperationException("대입할수 없는 대상");
        }
    }

    static readonly MethodInfo fieldGet = typeof(ScriptObject).GetMethod(nameof(ScriptObject.Get))!;
    static readonly MethodInfo fieldGetOrDefault = typeof(ScriptObject).GetMethod(nameof(ScriptObject.GetOrDefault))!;
    static readonly MethodInfo fieldSet = typeof(ScriptObject).GetMethod(nameof(ScriptObject.Set))!;
    static readonly MethodInfo copyOf = typeof(ScriptObject).GetMethod(nameof(ScriptObject.CopyOf))!;
    static readonly MethodInfo copyValue = typeof(ScriptObject).GetMethod(nameof(ScriptObject.CopyValue))!;
    static readonly MethodInfo sliceOf = typeof(ScriptObject).GetMethod(nameof(ScriptObject.SliceOf))!;
    static readonly MethodInfo asClass = typeof(ScriptObject).GetMethod(nameof(ScriptObject.As))!;
    static readonly MethodInfo notNull = typeof(ScriptObject).GetMethod(nameof(ScriptObject.NotNull))!;
    static readonly MethodInfo to = typeof(ScriptObject).GetMethod(nameof(ScriptObject.To))!;
    static readonly MethodInfo newMethod = typeof(ScriptClass).GetMethod(nameof(ScriptClass.New))!;
    static readonly MethodInfo virtualMethod = typeof(ScriptClass).GetMethod(nameof(ScriptClass.Method))!;
    static readonly MethodInfo interfaceMethod = typeof(ScriptClass).GetMethod(nameof(ScriptClass.InterfaceMethod))!;
    static readonly MethodInfo castDelegate = typeof(Values).GetMethod(nameof(Values.AsDelegate))!;

    ObjectLayout? layoutOf(TypeSymbol t) => (ObjectLayout?)program.RuntimeClass(t).Layout;

    /// <summary>필드를 타입대로 담는 클래스의 필드 (없으면 null)</summary>
    E? fieldOf(E target , FieldSymbol f) =>
        layoutOf(f.Owner) is { } layout ? E.Field(E.Call(to.MakeGenericMethod(layout.Type) , target) , layout.Fields[f.Index]) : null;

    E readField(BField f , Body body)
    {
        var target = expr(f.Target , body);
        if (layoutOf(f.Field.Owner) is null)
            return E.Call((f.NullConditional ? fieldGetOrDefault : fieldGet).MakeGenericMethod(f.Clr) , target , E.Constant(f.Field.Index));
        E convert(E x) => x.Type == f.Clr ? x : E.Convert(x , f.Clr);
        if (!f.NullConditional)
            return convert(fieldOf(target , f.Field)!);
        var o = E.Variable(typeof(ScriptObject) , "o");
        return E.Block(f.Clr , new[] { o } , E.Assign(o , target) ,
            E.Condition(E.ReferenceEqual(o , E.Constant(null , typeof(ScriptObject))) , E.Default(f.Clr) , convert(fieldOf(o , f.Field)!)));
    }

    /// <summary>구조체 값의 복사본 (자식이면 부모의 필드만)</summary>
    E copy(E source , TypeSymbol t , TypeSymbol? target = null)
    {
        if (layoutOf(target ?? t) is not { } layout)
            return target is null ? E.Call(copyOf , source) : E.Call(sliceOf , source , classOf(target));
        target ??= t;
        var x = E.Variable(typeof(ScriptObject) , "x");
        var from = E.Variable(layout.Type , "from");
        var o = E.Variable(layout.Type , "o");
        var list = new List<E> {
            E.Assign(from , E.Call(to.MakeGenericMethod(layout.Type) , x)),
            E.Assign(o , E.New(layout.Constructor , classOf(target))),
        };
        foreach (var f in target.Fields)
        {
            E v = E.Field(from , layout.Fields[f.Index]);
            if (Unifier.StructOf(Unifier.Resolve(f.Type)) is TypeSymbol fs)
                v = copy(v , fs);
            else if (v.Type == typeof(object))
                v = E.Call(copyValue , v);
            list.Add(E.Assign(E.Field(o , layout.Fields[f.Index]) , v));
        }
        list.Add(E.Convert(o , typeof(ScriptObject)));
        return E.Block(typeof(ScriptObject) , new[] { x } , E.Assign(x , source) ,
            E.Condition(E.ReferenceEqual(x , E.Constant(null , typeof(ScriptObject))) , E.Constant(null , typeof(ScriptObject)) ,
                E.Block(typeof(ScriptObject) , new[] { from , o } , list)));
    }

    /// <summary>필드가 모두 처음 값인 새 객체</summary>
    E create(TypeSymbol t)
    {
        if (layoutOf(t) is not { } layout)
            return E.Call(classOf(t) , newMethod);
        var o = E.Variable(layout.Type , "o");
        var list = new List<E> { E.Assign(o , E.New(layout.Constructor , classOf(t))) };
        foreach (var f in t.Fields)
        {
            var ft = Unifier.Resolve(f.Type);
            var field = E.Field(o , layout.Fields[f.Index]);
            if (ft is UserType { Symbol.IsStruct: true } st)
                list.Add(E.Assign(field , create(st.Symbol)));
            else if (ft.Clr == typeof(string))
                list.Add(E.Assign(field , E.Constant("")));
            else if (ft.Clr.IsArray || Values.CreatesDefault(ft.Clr))
                list.Add(E.Assign(field , E.Call(defaultOf.MakeGenericMethod(ft.Clr))));
        }
        list.Add(E.Convert(o , typeof(ScriptObject)));
        return E.Block(typeof(ScriptObject) , new[] { o } , list);
    }

    static readonly MethodInfo defaultOf = typeof(Values).GetMethod(nameof(Values.Default))!;

    E classOf(TypeSymbol t) => E.Constant(program.RuntimeClass(t));

    // 새 객체: 만들고 생성자를 부름
    E newObject(BNew n , Body body , bool after)
    {
        var made = create(n.Class);
        if (n.Ctor is null)
            return made;
        var o = E.Variable(typeof(ScriptObject) , "o");
        var args = new List<E> { body.Ctx , o };
        args.AddRange(n.Args.Select(a => expr(a , body)));
        var list = new List<E> { E.Assign(o , made) , E.Invoke(direct(n.Ctor , body) , args) };
        if (after && n.Ctor.Summary.Throws)
            list.Add(setPosition(body.Current , body));
        list.Add(o);
        return E.Block(typeof(ScriptObject) , new[] { o } , list);
    }

    // 가상 함수와 인터페이스 메서드: 받는 객체 → null 확인 → 실제 타입의 메서드 → 인자
    E virtualCall(BCall c , Body body , bool after)
    {
        var o = E.Variable(typeof(ScriptObject) , "o");
        var type = directType(c.Function!);
        // 받는 객체가 null이면 Class를 읽을 때 .NET이 null 오류를 냄
        E method = c.Kind == CallKind.Virtual
            ? E.Call(E.Property(o , nameof(ScriptObject.Class)) , virtualMethod , E.Constant(c.Slot))
            : E.Call(E.Property(o , nameof(ScriptObject.Class)) , interfaceMethod , classOf(c.Interface!) , E.Constant(c.Slot));
        var args = new List<E> { body.Ctx , o };
        args.AddRange(c.Args.Skip(1).Select(a => expr(a , body)));
        return moved(E.Block(c.Clr == typeof(void) ? typeof(void) : c.Clr , new[] { o } ,
            E.Assign(o , expr(c.Args[0] , body)) ,
            E.Invoke(E.Call(castDelegate.MakeGenericMethod(type) , method) , args)) , after , body);
    }

    /// <summary>전역 변수 (지금 인스턴스의 것)</summary>
    E global(VariableSymbol v , Body body)
    {
        var cell = E.Call(body.Ctx , globalMethod.MakeGenericMethod(v.Type.Find().Clr) , E.Constant(program.SlotOf(v)));
        return E.Field(body.PerInstance(v , cell) , "Value");
    }

    E variable(VariableSymbol v , Body body)
    {
        if (v.Scope != VarScope.Global)
            return body.Find(v);
        // 최상위 코드만 쓰는 전역 변수는 지역 변수
        if (body.Vars.TryGetValue(v , out var local))
            return local;
        return global(v , body);
    }

    // ================= 식 =================

    static readonly MethodInfo wrapHost = typeof(Errors).GetMethod(nameof(Errors.WrapHost))!;

    /// <summary>호스트 함수가 던진 예외를 감쌈 (스크립트의 catch로 잡을수 없게)</summary>
    static E hostGuard(E call)
    {
        var ex = E.Variable(typeof(Exception) , "e");
        return E.TryCatch(call , E.Catch(ex , E.Throw(E.Call(wrapHost , ex) , call.Type)));
    }

    E expr(BExpr e , Body body)
    {
        ExecContext.EnsureStack();
        if (body.Subst.Count > 0 && body.Subst.TryGetValue(e , out var sub))
            return sub;
        bool after = body.After;
        body.After = Effects.PartsBefore(e , after);
        var x = build(e , body , after);
        body.After = after;
        return x;
    }

    E build(BExpr e , Body body , bool after)
    {
        switch (e)
        {
            case BLiteral lit:
                return E.Constant(lit.Value , lit.Clr);
            case BDefault:
                return E.Call(typeof(Values).GetMethod(nameof(Values.Default))!.MakeGenericMethod(e.Clr));
            case BShape sh:
                return E.Constant(Library.TypeShape.From(sh.Of , program.RuntimeClass) , typeof(Library.TypeShape));
            case BVar v:
                if (v.Symbol.Const && v.Symbol.ConstReady)
                    return E.Constant(v.Symbol.ConstValue , v.Clr);
                return variable(v.Symbol , body);
            case BProperty p:
                if (p.Symbol.IsConstant)
                    return E.Constant(p.Symbol.Constant , p.Clr);
                return hostGuard(E.Invoke(E.Constant(p.Symbol.Getter)));
            case BUnary u:
            {
                var x = expr(u.Operand , body);
                return u.Op switch {
                    UnaryOp.Not => E.Not(x),
                    UnaryOp.Negate => Effects.Overflows(u) ? E.NegateChecked(x) : E.Negate(x),
                    UnaryOp.Plus => E.UnaryPlus(x),
                    _ => E.OnesComplement(x)
                };
            }
            case BBinary b:
                return binary(b , body);
            case BConditional c:
                return E.Condition(part(c.Condition , body , Effects.Throws(c.WhenTrue) || Effects.Throws(c.WhenFalse)) , expr(c.WhenTrue , body) , expr(c.WhenFalse , body) , c.Clr);
            case BConstList cl:
                return E.Constant(cl.Value.Shared(cl.Clr) , cl.Clr);
            case BThrowValue th:
                return E.Throw(E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.Throw))! , expr(th.Value , body)) , th.Clr);
            case BLet l:
                return E.Block(l.Clr , E.Assign(variable(l.Symbol , body) , part(l.Value , body , Effects.Throws(l.Body))) , expr(l.Body , body));
            case BConvert cv:
                return convert(cv , body);
            case BCall call:
                return this.call(call , body , after);
            case BFuncValue fv:
                return functionValue(fv , body);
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
                    return E.Call(target , typeof(string).GetMethod("get_Chars")! , index);
                if (ct.IsArray)
                    return E.ArrayIndex(target , index);
                return E.Property(target , "Item" , index);
            }
            case BList list:
            {
                var t = list.Clr;
                var items = list.Items.Select((x , i) => part(x , body , list.Items.Skip(i + 1).Any(Effects.Throws))).ToList();
                if (t.IsArray)
                    return items.Count == 0 ? E.NewArrayBounds(t.GetElementType()! , E.Constant(0)) : E.NewArrayInit(t.GetElementType()! , items);
                var ctor = t.GetConstructor(new[] { typeof(int) })!;
                if (items.Count == 0)
                    return E.New(ctor , E.Constant(0));
                return E.ListInit(E.New(ctor , E.Constant(items.Count)) , items);
            }
            case BNew n:
                return newObject(n , body , after);
            case BField fl:
                return readField(fl , body);
            case BCopy cp:
                return copy(expr(cp.Operand , body) , Unifier.StructOf(cp.Type)!);
            case BTrack tr:
            {
                var x = expr(tr.Operand , body);
                return E.Call(trackOf.MakeGenericMethod(x.Type) , x , E.Constant(tr.Shape) , E.Constant(tr.Unit));
            }
            case BSlice sl:
                return copy(expr(sl.Operand , body) , sl.Target , sl.Target);
            case BAs a:
                return E.Call(asClass , expr(a.Operand , body) , classOf(a.Target));
            default:
                throw new InvalidOperationException("알수 없는 식: " + e.GetType().Name);
        }
    }

    static readonly MethodInfo trackOf = typeof(Memory).GetMethod(nameof(Memory.Track))!;
    static readonly MethodInfo concatStrings = typeof(Values).GetMethod(nameof(Values.ConcatStrings))!;
    static readonly MethodInfo concatObjects = typeof(Values).GetMethod(nameof(Values.Concat))!;
    static readonly MethodInfo objectEquals = typeof(Values).GetMethod(nameof(Values.ObjectEquals))!;
    static readonly MethodInfo stringEquals = typeof(Values).GetMethod(nameof(Values.StringEquals))!;

    E binary(BBinary b , Body body)
    {
        bool throws = Effects.OperatorThrows(b);
        var l = part(b.Left , body , throws || Effects.Throws(b.Right));
        var r = part(b.Right , body , throws);
        switch (b.Op)
        {
            case BinaryOp.AndAlso:
                return E.AndAlso(l , r);
            case BinaryOp.OrElse:
                return E.OrElse(l , r);
            case BinaryOp.Coalesce:
                return E.Coalesce(l , r);
            case BinaryOp.Add when b.Concat:
                return E.Call(b.OpType == typeof(string) ? concatStrings : concatObjects , l , r);
            case BinaryOp.Eq:
            case BinaryOp.Ne:
            {
                E eq;
                if (b.OpType == typeof(object))
                    eq = E.Call(objectEquals , l , r);
                else if (b.OpType == typeof(string))
                    eq = E.Call(stringEquals , l , r);
                else
                    return b.Op == BinaryOp.Eq ? E.Equal(l , r , false , null) : E.NotEqual(l , r , false , null);
                return b.Op == BinaryOp.Eq ? eq : E.Not(eq);
            }
            // bigint의 곱셈과 비트 이동은 크기 상한을 확인
            case BinaryOp.Mul when b.OpType == typeof(System.Numerics.BigInteger):
                return E.Multiply(l , r , typeof(Library.BigOps).GetMethod(nameof(Library.BigOps.Mul))!);
            case BinaryOp.Shl when b.OpType == typeof(System.Numerics.BigInteger):
                return E.LeftShift(l , r , typeof(Library.BigOps).GetMethod(nameof(Library.BigOps.Shl))!);
            case BinaryOp.Shr when b.OpType == typeof(System.Numerics.BigInteger):
                return E.RightShift(l , r , typeof(Library.BigOps).GetMethod(nameof(Library.BigOps.Shr))!);
            case BinaryOp.Lt: return E.LessThan(l , r , false , null);
            case BinaryOp.Gt: return E.GreaterThan(l , r , false , null);
            case BinaryOp.Le: return E.LessThanOrEqual(l , r , false , null);
            case BinaryOp.Ge: return E.GreaterThanOrEqual(l , r , false , null);
            case BinaryOp.Add: return Effects.Overflows(b) ? E.AddChecked(l , r) : E.Add(l , r);
            case BinaryOp.Sub: return Effects.Overflows(b) ? E.SubtractChecked(l , r) : E.Subtract(l , r);
            case BinaryOp.Mul: return Effects.Overflows(b) ? E.MultiplyChecked(l , r) : E.Multiply(l , r);
            case BinaryOp.Div: return E.Divide(l , r);
            case BinaryOp.Rem: return E.Modulo(l , r);
            case BinaryOp.And: return E.And(l , r);
            case BinaryOp.Or: return E.Or(l , r);
            case BinaryOp.Xor: return E.ExclusiveOr(l , r);
            case BinaryOp.Shl: return E.LeftShift(l , r);
            case BinaryOp.Shr: return E.RightShift(l , r);
            default:
                throw new InvalidOperationException("알수 없는 연산자: " + b.Op);
        }
    }

    static readonly MethodInfo unwrap = typeof(Values).GetMethod(nameof(Values.Unwrap))!;
    static readonly MethodInfo nonNull = typeof(Values).GetMethod(nameof(Values.NonNull))!;

    E convert(BConvert cv , Body body)
    {
        var x = expr(cv.Operand , body);
        var s = cv.Operand.Clr;
        var t = cv.Clr;
        if (cv.Kind == ConvKind.NonNull)
            return E.Call(nonNull.MakeGenericMethod(t) , x);
        if (s == t)
            return x;
        switch (cv.Kind)
        {
            case ConvKind.Unwrap:
                return E.Call(unwrap.MakeGenericMethod(t) , x);
            case ConvKind.ToInt32Checked:
            {
                // int보다 큰 정수만 범위를 확인 (byte 같은 작은 정수와 그런 호스트 enum은 그대로 int)
                var n = s.IsEnum ? Enum.GetUnderlyingType(s) : s;
                return n == typeof(long) || n == typeof(ulong) || n == typeof(uint)
                    ? E.Call(typeof(Values).GetMethod(nameof(Values.Index) , new[] { n })! , s == n ? x : E.Convert(x , n))
                    : E.Convert(x , typeof(int));
            }
            default:
                // bigint → 실수는 .NET 버전과 관계없이 가장 가까운 값
                if (s == typeof(System.Numerics.BigInteger) && (t == typeof(double) || t == typeof(float)))
                    return E.Call(typeof(Library.BigOps).GetMethod(t == typeof(double) ? nameof(Library.BigOps.ToDouble) : nameof(Library.BigOps.ToSingle))! , x);
                return Effects.Overflows(cv) ? E.ConvertChecked(x , t) : E.Convert(x , t);
        }
    }

    E call(BCall c , Body body , bool after)
    {
        switch (c.Kind)
        {
            case CallKind.Script:
                return moved(E.Invoke(direct(c.Function! , body) ,
                    c.Args.Select((a , i) => i == 0 && c.NullCheck ? E.Call(notNull , expr(a , body)) : expr(a , body)).Prepend(body.Ctx)) , after && c.Function!.Summary.Throws , body);
            case CallKind.Virtual:
            case CallKind.Interface:
                return virtualCall(c , body , after);
            case CallKind.Library:
            {
                var o = c.Overload!;
                var args = c.Args.Select(a => expr(a , body)).ToList();
                if (o.Variadic)
                    return guarded(args , xs => E.Invoke(E.Constant(o.Target) , E.NewArrayInit(typeof(object) , xs)));
                if (o.NeedsContext)
                    args.Insert(0 , body.Ctx);
                var m = c.Method!;
                if (o.Target is not null)
                    return guarded(args , xs => E.Invoke(E.Constant(o.Target) , xs));
                if (o.Host)
                    return guarded(args , xs => E.Call(m , xs));
                return E.Call(m , args);
            }
            default:
                return E.Invoke(expr(c.Target! , body) , c.Args.Select(a => expr(a , body)));
        }
    }

    // 인자는 보통처럼 계산하고 호출만 감쌈 (인자에서 난 스크립트 오류는 잡을수 있어야 함)
    static E guarded(List<E> args , Func<IEnumerable<E> , E> makeCall)
    {
        var temps = args.Select((a , i) => E.Variable(a.Type , "a" + i)).ToList();
        var list = new List<E>();
        for (int i = 0 ; i < args.Count ; i++)
            list.Add(E.Assign(temps[i] , args[i]));
        list.Add(hostGuard(makeCall(temps)));
        return E.Block(temps , list);
    }

    static readonly MethodInfo compileMethod = typeof(JitCompiler).GetMethod(nameof(Compile))!;

    /// <summary>스크립트 함수를 바로 부르는 델리게이트 (처음이면 컴파일)</summary>
    E direct(FunctionInstance inst , Body body)
    {
        program.EnsureFinalized(inst);
        var type = directType(inst);
        return E.Coalesce(E.Field(body.Constant(box(boxes , inst , type)) , "Value") , E.Convert(E.Call(E.Constant(this) , compileMethod , E.Constant(inst)) , type));
    }

    /// <summary>함수를 값으로 (스크립트 함수는 처음이면 컴파일)</summary>
    E functionValue(BFuncValue fv , Body body)
    {
        Func<ExecContext , Delegate> make;
        if (fv.Function is { } inst)
            make = home => GetDelegate(inst , home);
        else if (fv.Overload!.NeedsContext)
            make = home => Interpreter.LibraryValue(fv , home);
        else
            return E.Constant(Interpreter.LibraryValue(fv , program) , fv.Clr);
        var type = typeof(FunctionValue<>).MakeGenericType(fv.Clr);
        return E.Call(body.Constant(Activator.CreateInstance(type , fv.Function , make)!) , type.GetMethod("Get")! , body.Ctx);
    }

    E lambda(BLambda l , Body outer)
    {
        var body = new Body(this , outer.Unit , l.Return.Find().Clr) { Parent = outer };
        var ps = l.Params.Select(p => body.Declare(p)).ToList();
        // 만든 인스턴스를 함께 붙잡음 (코드는 인스턴스들이 함께 씀)
        var home = E.Variable(typeof(ExecContext) , "home");
        return E.Block(l.Clr , new[] { home } ,
            E.Assign(home , E.Property(outer.Ctx , mainProperty)) ,
            E.Lambda(l.Clr , lambdaBody(body , l , home) , "람다" , ps));
    }

    E member(BMember m , Body body)
    {
        var target = expr(m.Target , body);
        if (m.Property is null)
            return E.Call(unwrap.MakeGenericMethod(m.Clr) , target);
        E get(E t) => t.Type.IsArray && m.Name == "Length" ? E.ArrayLength(t) : E.Property(t , m.Property!);
        if (!m.NullConditional)
            return get(target);
        var tmp = E.Variable(target.Type , "t");
        return E.Block(m.Clr , new[] { tmp } ,
            E.Assign(tmp , target) ,
            E.Condition(E.Equal(tmp , E.Constant(null , target.Type)) , E.Default(m.Clr) , E.Convert(get(tmp) , m.Clr)));
    }
}
