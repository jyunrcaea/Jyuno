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
    readonly Dictionary<UnitInfo , Func<object?>> units = new();
    readonly Dictionary<MethodInfo , Delegate> methods = new();

    public JitCompiler(ScriptProgram program , ExecContext ctx)
    {
        this.program = program;
    }

    // ================= 실행 =================

    public override object? RunUnit(UnitInfo unit)
    {
        Func<object?> run;
        lock (units)
        {
            if (!units.TryGetValue(unit , out run!))
            {
                run = compileUnit(unit);
                units[unit] = run;
            }
        }
        ExecContext.Of(program).Unit = unit;
        return run();
    }

    /// <summary>import: 한번만 실행 (여러 스레드가 함께 import하면 한쪽이 다 실행할 때까지 기다림)</summary>
    public void RunImport(UnitInfo unit)
    {
        var ctx = ExecContext.Of(program);
        var gate = ctx.EnterLock(program.ImportLock);
        try
        {
            if (!ctx.Executed.Add(unit))
                return;
            int line = ctx.Line;
            var saved = ctx.Unit;
            RunUnit(unit);
            ctx.Line = line;
            ctx.Unit = saved;
        }
        finally
        {
            ctx.ExitLock(gate);
        }
    }

    public void RunImportPath(string path , UnitInfo importer) => RunImport(program.ImportAtRunTime(path , importer));

    public override Delegate GetDelegate(FunctionInstance inst) => Compile(inst);

    // 함수마다 델리게이트를 담는 상자 (처음 부를 때 채움)
    object box(FunctionInstance inst)
    {
        lock (boxes)
        {
            if (!boxes.TryGetValue(inst , out var b))
            {
                b = Activator.CreateInstance(typeof(StrongBox<>).MakeGenericType(inst.FuncType.Clr))!;
                boxes[inst] = b;
            }
            return b;
        }
    }

    /// <summary>함수 인스턴스를 컴파일 (이미 했으면 그 델리게이트)</summary>
    public Delegate Compile(FunctionInstance inst)
    {
        var b = (IStrongBox)box(inst);
        lock (b)
        {
            if (b.Value is Delegate done)
                return done;
            program.EnsureFinalized(inst);
            var body = new Body(this , inst.Symbol.Unit , inst.ReturnType.Clr);
            var ps = inst.Params.Select(p => body.Declare(p)).ToList();
            var lambda = E.Lambda(inst.FuncType.Clr , function(body , inst.Body , inst.Block) , inst.Symbol.FullName , ps);
            var d = lambda.Compile();
            b.Value = d;
            return d;
        }
    }

    Func<object?> compileUnit(UnitInfo unit)
    {
        var body = new Body(this , unit , typeof(object));
        foreach (var v in unit.TopLevel.Locals)
            if (!v.BlockScoped)
                body.Locals.Add(body.Declare(v));
        var code = block(unit.Block , body);
        var all = E.Block(typeof(object) , body.Locals.Append(body.Result!).Append(body.Ctx) ,
            loadCtx(body) ,
            code ,
            E.Label(body.ReturnLabel) ,
            body.Result!);
        return E.Lambda<Func<object?>>(all , unit.ToString() , Array.Empty<ParameterExpression>()).Compile();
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

    static readonly FieldInfo lineField = typeof(ExecContext).GetField("Line" , BindingFlags.Public | BindingFlags.Instance)!;
    static readonly FieldInfo unitField = typeof(ExecContext).GetField("Unit" , BindingFlags.Public | BindingFlags.Instance)!;

    static E lineOf(Body b) => E.Field(b.Ctx , lineField);
    static E unitOf(Body b) => E.Field(b.Ctx , unitField);
    static E setLine(int l , Body b) => E.Assign(lineOf(b) , E.Constant(l));

    static readonly MethodInfo ofMethod = typeof(ExecContext).GetMethod(nameof(ExecContext.Of))!;
    E loadCtx(Body b) => E.Assign(b.Ctx , E.Call(ofMethod , E.Constant(program , typeof(object))));

    /// <summary>함수/람다 본문: 호출 깊이 확인, 줄과 파일 되돌리기, return 라벨</summary>
    E function(Body body , BodyInfo info , BBlock block)
    {
        foreach (var v in info.Locals)
            if (!v.BlockScoped && !body.Vars.ContainsKey(v))
                body.Locals.Add(body.Declare(v));
        var savedLine = E.Variable(typeof(int) , "savedLine");
        var savedUnit = E.Variable(typeof(UnitInfo) , "savedUnit");
        var code = this.block(block , body);
        bool hasValue = body.Ret != typeof(void);
        var result = body.Result;
        var inner = E.Block(typeof(void) ,
            E.Assign(unitOf(body) , E.Constant(body.Unit , typeof(UnitInfo))) ,
            code ,
            E.Label(body.ReturnLabel));
        var vars = new List<ParameterExpression>(body.Locals) { savedLine , savedUnit , body.Ctx };
        if (result is not null)
            vars.Add(result);
        var list = new List<E> {
            loadCtx(body),
            E.Assign(savedLine , lineOf(body)),
            E.Assign(savedUnit , unitOf(body)),
            E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.Enter))!),
            E.TryFinally(inner , E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.Exit))!)),
            E.Assign(lineOf(body) , savedLine),
            E.Assign(unitOf(body) , savedUnit),
        };
        if (result is not null)
            list.Add(result);
        return E.Block(hasValue ? body.Ret : typeof(void) , vars , list);
    }

    // ================= 문장 =================

    E block(BBlock b , Body body)
    {
        var list = new List<E>(b.Statements.Count * 2 + 1);
        foreach (var s in b.Statements)
        {
            list.Add(setLine(s.Line , body));
            if (body.Yield > 0)
                list.Add(tick(body));
            list.Add(stmt(s , body));
        }
        if (list.Count == 0)
            list.Add(E.Empty());
        return E.Block(typeof(void) , list);
    }

    E stmt(BStmt s , Body body)
    {
        switch (s)
        {
            case BBlock b:
                return block(b , body);
            case BExprStmt e:
            {
                var x = expr(e.Expr , body);
                return x.Type == typeof(void) ? x : E.Block(typeof(void) , x);
            }
            case BAssign a:
                return assign(a , body);
            case BIf i:
                return i.Else is null
                    ? E.IfThen(expr(i.Condition , body) , block(i.Then , body))
                    : E.IfThenElse(expr(i.Condition , body) , block(i.Then , body) , stmt(i.Else , body));
            case BWhile w:
            {
                var brk = E.Label("break");
                var cont = E.Label("continue");
                body.Loops.Push((brk, cont));
                var inner = block(w.Body , body);
                body.Loops.Pop();
                return E.Loop(E.Block(
                    setLine(w.Line , body) ,
                    E.IfThen(E.Not(expr(w.Condition , body)) , E.Break(brk)) ,
                    tick(body) ,
                    inner) , brk , cont);
            }
            case BRepeat r:
            {
                var n = E.Variable(typeof(long) , "n");
                var i = E.Variable(typeof(long) , "i");
                return counted(body , n , i , expr(r.Count , body) , (brk , cont) => block(r.Body , body) , null);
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
                return E.Block(E.Assign(body.Result , expr(ret.Value , body)) , E.Return(body.ReturnLabel));
            case BThrow th:
                if (th.Rethrow)
                    return E.Throw(E.Call(typeof(ExecContext).GetMethod(nameof(ExecContext.Rethrow))! , expr(th.Value! , body)));
                return E.Throw(E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.Throw))! , expr(th.Value! , body)));
            case BTry t:
                return tryStmt(t , body);
            case BTtl t:
            {
                var frame = E.Variable(typeof(object) , "ttl");
                var ex = E.Variable(typeof(Exception) , "e");
                var push = E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.PushTtl))! , expr(t.Seconds , body));
                var pop = E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.PopTtl))! , frame);
                var isTtl = E.Call(typeof(ExecContext).GetMethod(nameof(ExecContext.IsTtlOf))! , ex , frame);
                return E.Block(new[] { frame } ,
                    E.Assign(frame , push) ,
                    E.IfThen(E.NotEqual(frame , E.Constant(null)) ,
                        E.TryCatchFinally(block(t.Body , body) , pop , E.Catch(ex , E.Empty() , isTtl))));
            }
            case BYield y:
            {
                body.Yield++;
                var inner = block(y.Body , body);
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
                    : E.Convert(expr(l.Target , body) , typeof(object));
                return E.Block(new[] { o } ,
                    E.Assign(o , E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.EnterLock))! , target)) ,
                    E.TryFinally(block(l.Body , body) , E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.ExitLock))! , o)));
            }
            case BImport imp:
                if (imp.Unit is not null)
                    return E.Call(E.Constant(this) , typeof(JitCompiler).GetMethod(nameof(RunImport))! , E.Constant(imp.Unit));
                return E.Call(E.Constant(this) , typeof(JitCompiler).GetMethod(nameof(RunImportPath))! , expr(imp.Path! , body) , E.Constant(imp.Importer));
            default:
                throw new InvalidOperationException("알수 없는 문장: " + s.GetType().Name);
        }
    }

    static E tick(Body body) => E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.Tick))!);

    // 0부터 n-1까지 도는 반복 (repeat, for)
    E counted(Body body , ParameterExpression n , ParameterExpression i , E count , Func<LabelTarget , LabelTarget , E> makeBody , E? setup)
    {
        var brk = E.Label("break");
        var cont = E.Label("continue");
        body.Loops.Push((brk, cont));
        var inner = makeBody(brk , cont);
        body.Loops.Pop();
        var one = i.Type == typeof(int) ? E.Constant(1) : E.Constant(1L);
        var loop = E.Loop(E.Block(
            E.IfThen(E.GreaterThanOrEqual(i , n) , E.Break(brk)) ,
            tick(body) ,
            inner ,
            E.Label(cont) ,
            E.Assign(i , E.Add(i , one))) , brk);
        var init = i.Type == typeof(int) ? (E)E.Constant(0) : E.Constant(0L);
        return E.Block(new[] { n , i } , E.Assign(n , count) , E.Assign(i , init) , setup ?? E.Empty() , loop);
    }

    E forLoop(BFor f , Body body)
    {
        var source = E.Variable(f.Source.Clr , "source");
        var i = E.Variable(typeof(int) , "i");
        var n = E.Variable(typeof(int) , "n");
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
        var inner = block(f.Body , body);
        body.Loops.Pop();
        var loop = E.Loop(E.Block(
            E.IfThen(E.GreaterThanOrEqual(i , count) , E.Break(brk)) ,
            tick(body) ,
            E.Block(new[] { variable } , E.Assign(variable , f.CopyElement ? E.Call(copyOf , element) : element) , inner) ,
            E.Label(cont) ,
            E.Assign(i , E.Add(i , E.Constant(1)))) , brk);
        return E.Block(new[] { source , i } , E.Assign(source , expr(f.Source , body)) , E.Assign(i , E.Constant(0)) , loop);
    }

    E tryStmt(BTry t , Body body)
    {
        var tryBody = block(t.Body , body);
        var setUnit = E.Assign(unitOf(body) , E.Constant(body.Unit , typeof(UnitInfo)));
        CatchBlock? handler = null;
        if (t.Catch is not null)
        {
            var ex = E.Variable(typeof(Exception) , "e");
            var errVar = body.Declare(t.CatchVariable!);
            var filter = E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.CatchFilter))! , ex);
            var handlerBody = E.Block(typeof(void) , new[] { errVar } ,
                setUnit ,
                E.Assign(errVar , E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.ToError))! , ex)) ,
                block(t.Catch , body));
            handler = E.Catch(ex , handlerBody , filter);
        }
        E? fin = t.Finally is null ? null : E.Block(typeof(void) , setUnit , block(t.Finally , body));
        if (handler is not null && fin is not null)
            return E.TryCatchFinally(tryBody , fin , handler);
        if (handler is not null)
            return E.TryCatch(tryBody , handler);
        return E.TryFinally(tryBody , fin!);
    }

    E assign(BAssign a , Body body)
    {
        switch (a.Target)
        {
            case BVar v:
                return E.Block(typeof(void) , E.Assign(variable(v.Symbol , body) , expr(a.Value , body)));
            case BProperty p:
            {
                var value = E.Variable(p.Clr , "value");
                return E.Block(typeof(void) , new[] { value } ,
                    E.Assign(value , expr(a.Value , body)) ,
                    hostGuard(E.Invoke(E.Constant(p.Symbol.Setter) , value)));
            }
            case BIndex ix:
            {
                var target = E.Variable(ix.Target.Clr , "target");
                var index = E.Variable(typeof(int) , "index");
                var value = E.Variable(ix.Clr , "value");
                var vars = new[] { target , index , value };
                var setTarget = E.Assign(target , expr(ix.Target , body));
                var setIndex = E.Assign(index , expr(ix.Index , body));
                if (a.Compound)
                {
                    body.Subst[ix.Target] = target;
                    body.Subst[ix.Index] = index;
                }
                var setValue = E.Assign(value , expr(a.Value , body));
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
                var setTarget = E.Assign(target , expr(fl.Target , body));
                if (a.Compound)
                    body.Subst[fl.Target] = target;
                var setValue = E.Assign(value , expr(a.Value , body));
                body.Subst.Remove(fl.Target);
                var store = E.Call(fieldSet.MakeGenericMethod(fl.Clr) , target , E.Constant(fl.Field.Index) , value);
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
    static readonly MethodInfo sliceOf = typeof(ScriptObject).GetMethod(nameof(ScriptObject.SliceOf))!;
    static readonly MethodInfo asClass = typeof(ScriptObject).GetMethod(nameof(ScriptObject.As))!;
    static readonly MethodInfo notNull = typeof(ScriptObject).GetMethod(nameof(ScriptObject.NotNull))!;
    static readonly MethodInfo newMethod = typeof(ScriptClass).GetMethod(nameof(ScriptClass.New))!;
    static readonly MethodInfo virtualMethod = typeof(ScriptClass).GetMethod(nameof(ScriptClass.Method))!;
    static readonly MethodInfo interfaceMethod = typeof(ScriptClass).GetMethod(nameof(ScriptClass.InterfaceMethod))!;

    E classOf(TypeSymbol t) => E.Constant(program.RuntimeClass(t));

    // 새 객체: 만들고 생성자를 부름
    E newObject(BNew n , Body body)
    {
        var create = E.Call(classOf(n.Class) , newMethod);
        if (n.Ctor is null)
            return create;
        var o = E.Variable(typeof(ScriptObject) , "o");
        var args = new List<E> { o };
        args.AddRange(n.Args.Select(a => expr(a , body)));
        return E.Block(typeof(ScriptObject) , new[] { o } ,
            E.Assign(o , create) ,
            E.Invoke(functionValue(n.Ctor) , args) ,
            o);
    }

    // 가상 함수와 인터페이스 메서드: 받는 객체 → null 확인 → 실제 타입의 메서드 → 인자
    E virtualCall(BCall c , Body body)
    {
        var o = E.Variable(typeof(ScriptObject) , "o");
        var type = c.Function!.FuncType.Clr;
        E method = c.Kind == CallKind.Virtual
            ? E.Call(E.Property(o , nameof(ScriptObject.Class)) , virtualMethod , E.Constant(c.Slot))
            : E.Call(E.Property(o , nameof(ScriptObject.Class)) , interfaceMethod , classOf(c.Interface!) , E.Constant(c.Slot));
        var args = new List<E> { o };
        args.AddRange(c.Args.Skip(1).Select(a => expr(a , body)));
        return E.Block(c.Clr == typeof(void) ? typeof(void) : c.Clr , new[] { o } ,
            E.Assign(o , E.Call(notNull , expr(c.Args[0] , body))) ,
            E.Invoke(E.Convert(method , type) , args));
    }

    E variable(VariableSymbol v , Body body)
    {
        if (v.Scope == VarScope.Global)
        {
            Cell cell;
            lock (v)
                cell = v.Cell ??= Cell.Create(v.Type.Find().Clr);
            return E.Field(E.Constant(cell) , "Value");
        }
        return body.Find(v);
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
        if (body.Subst.Count > 0 && body.Subst.TryGetValue(e , out var sub))
            return sub;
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
                    UnaryOp.Negate => E.Negate(x),
                    UnaryOp.Plus => E.UnaryPlus(x),
                    _ => E.OnesComplement(x)
                };
            }
            case BBinary b:
                return binary(b , body);
            case BConditional c:
                return E.Condition(expr(c.Condition , body) , expr(c.WhenTrue , body) , expr(c.WhenFalse , body) , c.Clr);
            case BConstList cl:
                return E.Constant(cl.Value.Shared(cl.Clr) , cl.Clr);
            case BThrowValue th:
                return E.Throw(E.Call(body.Ctx , typeof(ExecContext).GetMethod(nameof(ExecContext.Throw))! , expr(th.Value , body)) , th.Clr);
            case BLet l:
                return E.Block(l.Clr , E.Assign(variable(l.Symbol , body) , expr(l.Value , body)) , expr(l.Body , body));
            case BConvert cv:
                return convert(cv , body);
            case BCall call:
                return this.call(call , body);
            case BFuncValue fv:
                if (fv.Function is not null)
                    return functionValue(fv.Function);
                return E.Constant(libraryValue(fv , fv.Clr) , fv.Clr);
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
                var items = list.Items.Select(i => expr(i , body)).ToList();
                if (t.IsArray)
                    return items.Count == 0 ? E.NewArrayBounds(t.GetElementType()! , E.Constant(0)) : E.NewArrayInit(t.GetElementType()! , items);
                var ctor = t.GetConstructor(new[] { typeof(int) })!;
                if (items.Count == 0)
                    return E.New(ctor , E.Constant(0));
                return E.ListInit(E.New(ctor , E.Constant(items.Count)) , items);
            }
            case BNew n:
                return newObject(n , body);
            case BField fl:
                return E.Call((fl.NullConditional ? fieldGetOrDefault : fieldGet).MakeGenericMethod(fl.Clr) , expr(fl.Target , body) , E.Constant(fl.Field.Index));
            case BCopy cp:
                return E.Call(copyOf , expr(cp.Operand , body));
            case BTrack tr:
            {
                var x = expr(tr.Operand , body);
                return E.Call(trackOf.MakeGenericMethod(x.Type) , x , E.Constant(tr.Shape) , E.Constant(tr.Unit));
            }
            case BSlice sl:
                return E.Call(sliceOf , expr(sl.Operand , body) , classOf(sl.Target));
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
        var l = expr(b.Left , body);
        var r = expr(b.Right , body);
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
            case BinaryOp.Add: return E.Add(l , r);
            case BinaryOp.Sub: return E.Subtract(l , r);
            case BinaryOp.Mul: return E.Multiply(l , r);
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

    E convert(BConvert cv , Body body)
    {
        var x = expr(cv.Operand , body);
        var s = cv.Operand.Clr;
        var t = cv.Clr;
        if (s == t)
            return x;
        switch (cv.Kind)
        {
            case ConvKind.Unwrap:
                return E.Call(unwrap.MakeGenericMethod(t) , x);
            case ConvKind.ToInt32Checked:
            {
                var index = typeof(Values).GetMethod(nameof(Values.Index) , new[] { s });
                return index is not null ? E.Call(index , x) : E.Convert(x , typeof(int));
            }
            default:
                // bigint → 실수는 .NET 버전과 관계없이 가장 가까운 값
                if (s == typeof(System.Numerics.BigInteger) && (t == typeof(double) || t == typeof(float)))
                    return E.Call(typeof(Library.BigOps).GetMethod(t == typeof(double) ? nameof(Library.BigOps.ToDouble) : nameof(Library.BigOps.ToSingle))! , x);
                return E.Convert(x , t);
        }
    }

    E call(BCall c , Body body)
    {
        switch (c.Kind)
        {
            case CallKind.Script:
                return E.Invoke(functionValue(c.Function!) , c.Args.Select((a , i) => i == 0 && c.NullCheck ? E.Call(notNull , expr(a , body)) : expr(a , body)));
            case CallKind.Virtual:
            case CallKind.Interface:
                return virtualCall(c , body);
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

    /// <summary>스크립트 함수의 델리게이트 (처음이면 컴파일)</summary>
    E functionValue(FunctionInstance inst)
    {
        var b = box(inst);
        var type = inst.FuncType.Clr;
        var field = E.Field(E.Constant(b) , "Value");
        return E.Coalesce(field , E.Convert(E.Call(E.Constant(this) , compileMethod , E.Constant(inst)) , type));
    }

    Delegate libraryValue(BFuncValue fv , Type delegateType)
    {
        var o = fv.Overload!;
        var m = fv.Method!;
        if (o.Target is not null)
        {
            if (o.NeedsContext)
                throw new NotSupportedException("실행 문맥을 받는 호스트 함수는 함수 값으로 쓸수 없습니다.");
            return o.Target.GetType() == delegateType ? o.Target : Delegate.CreateDelegate(delegateType , o.Target.Target , o.Target.Method);
        }
        return o.NeedsContext ? ContextBound.Create(m , delegateType , program) : m.CreateDelegate(delegateType);
    }

    E lambda(BLambda l , Body outer)
    {
        var body = new Body(this , outer.Unit , l.Return.Find().Clr) { Parent = outer };
        var ps = l.Params.Select(p => body.Declare(p)).ToList();
        return E.Lambda(l.Clr , function(body , l.Body , l.Block) , "람다" , ps);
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
