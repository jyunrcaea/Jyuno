using Jyuno.Syntax;

namespace Jyuno.Semantics;

sealed partial class Checker
{
    void bindStatements(IReadOnlyList<Stmt> statements , BBlock block , Ctx c , bool topLevel)
    {
        // null 좁히기는 이 문장들 안에서만 (c는 이 블록의 것)
        var narrowed = c.Narrowed;
        var reassigned = c.Reassigned;
        for (int i = 0 ; i < statements.Count ; i++)
        {
            var stmt = statements[i];
            if (lambdaDefinitions.Remove(stmt , out var defined))
                lambdaPending.Remove(defined);
            forgetAssigned(stmt , c , after: false);
            if (topLevel && c.Body.IsTopLevel && stmt is NamespaceDecl ns)
            {
                bindNamespaceVariables(ns , c.Namespace , block , c);
                continue;
            }
            var b = bindStatement(stmt , c , topLevel);
            if (b is not null)
            {
                b.Line = stmt.Pos.Line;
                block.Statements.Add(b);
            }
            forgetAssigned(stmt , c , after: true);
            if (i + 1 < statements.Count)
                narrowRest(stmt , c , statements , i + 1);
        }
        c.Narrowed = narrowed;
        c.Reassigned = reassigned;
    }

    /// <summary>
    /// 네임스페이스 안의 변수 선언과 대입: 파일의 최상위 코드에서 그 네임스페이스 블록의 자리에 위에서부터 실행함.
    /// 이름은 그 네임스페이스 기준으로 찾음 (함수 안에서처럼 지금 네임스페이스 → 바깥 네임스페이스 → 파일의 전역 이름 ...)
    /// </summary>
    void bindNamespaceVariables(NamespaceDecl decl , NamespaceSymbol outer , BBlock block , Ctx c)
    {
        NamespaceSymbol? ns = outer;
        foreach (var part in decl.Name)
            ns = ns is not null && ns.Members.TryGetValue(part , out var m) ? m as NamespaceSymbol : null;
        if (ns is null || ns.Enum is not null)
            return; // 선언할 때 이미 오류
        var inner = c.Copy();
        inner.Namespace = ns;
        inner.Interactive = false;
        foreach (var stmt in decl.Body.Statements)
        {
            if (stmt is NamespaceDecl n)
            {
                bindNamespaceVariables(n , ns , block , c);
                continue;
            }
            // 선언할 때 오류였던 이름 (함수나 타입과 겹침)은 다시 알리지 않음
            string? name = stmt switch {
                VarDeclStmt { Const: false } d => d.Name,
                AssignStmt { Target: NameExpr { Global: false } t , Op: null } => t.Name,
                _ => null
            };
            if (name is null || !ns.Members.TryGetValue(name , out var sym) || sym is not VariableSymbol { Const: false })
                continue;
            var b = stmt is VarDeclStmt vd ? bindVarDecl(vd , inner , topLevel: true) : bindAssign((AssignStmt)stmt , inner);
            if (b is null)
                continue;
            b.Line = stmt.Pos.Line;
            block.Statements.Add(b);
        }
    }

    BBlock bindBlock(BlockStmt block , Ctx c , Action<Ctx>? prepare = null)
    {
        var inner = c.Copy();
        inner.Scope = new Scope(c.Scope , c.Body);
        inner.Unchecked |= block.Unchecked;
        if (c.Body.IsTopLevel)
            collectLater(block.Statements , inner.Scope , nested: false);
        prepare?.Invoke(inner);
        var b = new BBlock { Line = block.Pos.Line };
        bindStatements(block.Statements , b , inner , topLevel: false);
        c.HasValueReturn |= inner.HasValueReturn;
        return b;
    }

    BStmt? bindStatement(Stmt stmt , Ctx c , bool topLevel)
    {
        ensureStack(c , stmt.Pos);
        switch (stmt)
        {
            case UsingStmt:
                if (!topLevel)
                    error(c , stmt.Pos , "using은 파일 맨 위에만 쓸수 있습니다.");
                return null; // 선언 단계에서 처리
            case FuncDecl:
            case NamespaceDecl:
                if (!topLevel)
                    error(c , stmt.Pos , stmt is FuncDecl ? "함수 안이나 블록 안에는 함수를 선언할수 없습니다. 람다({ x => ... })를 쓰세요." : "네임스페이스는 파일 최상위에만 선언할수 있습니다.");
                return null;
            case TypeDecl:
                if (!topLevel)
                    error(c , stmt.Pos , "클래스, 구조체, 인터페이스는 파일 최상위나 네임스페이스에만 선언할수 있습니다.");
                return null;
            case EnumDecl e:
                if (!topLevel)
                    error(c , stmt.Pos , "enum은 파일 최상위나 네임스페이스에만 선언할수 있습니다.");
                else if (c.Unit.Root.TryGetValue(e.Name , out var es) && es is NamespaceSymbol { Enum: EnumDecl decl } sym && decl == e)
                    bindEnum(sym , c.Unit);
                return null;
            case PropertyDecl:
                error(c , stmt.Pos , "프로퍼티와 인덱서는 클래스와 구조체 본문에만 선언할수 있습니다.");
                return null;
            case BaseStmt b:
                if (c.InCtor && c.Scope == c.BodyScope)
                    return c.Owner!.BaseDecl == b ? bindBaseCall(b , c) : null; // 다른 base = 는 타입을 정할 때 오류
                error(c , stmt.Pos , "base = 는 클래스와 구조체 본문의 첫 문장에만 쓸수 있습니다.");
                return null;
            case ImplementsStmt:
                error(c , stmt.Pos , "'this 인터페이스'는 클래스 본문과 인터페이스에만 쓸수 있습니다.");
                return null;
            case ImportStmt imp:
                return bindImport(imp , c);
            case VarDeclStmt d:
                return bindVarDecl(d , c , topLevel);
            case AssignStmt a:
                return bindAssign(a , c);
            case ExprStmt { Expr: SwitchExpr s }:
            {
                // 대화형: 케이스가 모두 값이면 그 값을 보여줌
                if (!c.Interactive || !valueShaped(s))
                    return bindSwitch(s , c);
                var value = bindSwitchValue(s , c , null , out var chain);
                return chain ?? new BExprStmt { Expr = value };
            }
            case ExprStmt e:
            {
                int before = errors.Count;
                var x = bindExpr(e.Expr , c , statement: true);
                if (x is not (BCall or BNew or BError) && !c.Interactive && errors.Count == before)
                    error(c , e.Pos , "값만 있는 문장은 쓸수 없습니다. (함수 호출이나 대입만 문장이 됩니다)");
                return new BExprStmt { Expr = x };
            }
            case IfStmt i:
                return bindIf(i , c);
            case WhileStmt w:
            {
                var cond = condition(w.Condition , c);
                var loop = narrow(insideCheck(c , w.Condition) , nullChecks(w.Condition , c).whenTrue , w.Body);
                if (ReferenceEquals(loop , c))
                    loop = c.Copy();
                loop.Loops++;
                var body = bindBlock(w.Body , loop);
                c.HasValueReturn |= loop.HasValueReturn;
                return new BWhile { Condition = cond , Body = body };
            }
            case RepeatStmt r:
            {
                var count = bindExpr(r.Count , c);
                count = integral(count , c , r.Count.Pos , "repeat의 횟수");
                var loop = c.Copy();
                loop.Loops++;
                var body = bindBlock(r.Body , loop);
                c.HasValueReturn |= loop.HasValueReturn;
                return new BRepeat { Count = count , Body = body };
            }
            case ForStmt f:
                return bindFor(f , c);
            case TtlStmt t:
            {
                if (c.Constexpr)
                    error(c , t.Pos , $"{constantPlace(c)}에서는 ttl을 쓸수 없습니다." , JyunoErrorCode.NotConstant);
                var secs = coerce(bindExpr(t.Seconds , c) , PrimType.Double , c , t.Seconds.Pos , "ttl의 시간(초)");
                return new BTtl { Seconds = secs , Body = bindBlock(t.Body , c) };
            }
            case YieldStmt y:
                if (c.Constexpr)
                    error(c , y.Pos , $"{constantPlace(c)}에서는 yield를 쓸수 없습니다." , JyunoErrorCode.NotConstant);
                return new BYield { Body = bindBlock(y.Body , c) };
            case LockStmt l:
            {
                if (c.Constexpr)
                    error(c , l.Pos , $"{constantPlace(c)}에서는 lock을 쓸수 없습니다." , JyunoErrorCode.NotConstant);
                BExpr? target = null;
                if (l.Target is not null)
                {
                    target = bindExpr(l.Target , c);
                    settle(target.Type);
                    var tt = target.Type.Find();
                    if (tt is TypeVar || Unifier.IsValueType(Unifier.Underlying(tt)) || Unifier.StructOf(tt) is not null)
                        error(c , l.Target.Pos , $"lock의 대상은 참조 타입(리스트, 배열, 문자열, object 등)이어야 합니다. ('{tt.Show()}')" , JyunoErrorCode.TypeMismatch);
                }
                return new BLock { Target = target , Body = bindBlock(l.Body , c) };
            }
            case TryStmt t:
                return bindTry(t , c);
            case BreakStmt:
                if (c.Loops == 0)
                    error(c , stmt.Pos , "break는 반복문 안에서만 쓸수 있습니다.");
                else if (c.InFinally)
                    error(c , stmt.Pos , "finally 블록에서는 break를 쓸수 없습니다.");
                return new BBreak();
            case ContinueStmt:
                if (c.Loops == 0)
                    error(c , stmt.Pos , "continue는 반복문 안에서만 쓸수 있습니다.");
                else if (c.InFinally)
                    error(c , stmt.Pos , "finally 블록에서는 continue를 쓸수 없습니다.");
                return new BContinue();
            case ReturnStmt ret:
                return bindReturn(ret , c);
            case ThrowStmt th:
            {
                if (th.Value is null)
                {
                    if (c.CatchVariable is null)
                    {
                        error(c , th.Pos , "값 없는 throw는 catch 블록 안에서만 쓸수 있습니다.");
                        return new BThrow();
                    }
                    return new BThrow { Value = new BVar { Symbol = c.CatchVariable , Type = ErrorType.Instance , Pos = th.Pos } , Rethrow = true };
                }
                var v = bindExpr(th.Value , c);
                return new BThrow { Value = coerce(v , PrimType.Object , c , th.Value.Pos , "던질 값") };
            }
            case BlockStmt b:
                return bindBlock(b , c);
            default:
                error(c , stmt.Pos , "알수 없는 문장입니다.");
                return null;
        }
    }

    BExpr condition(Expr e , Ctx c)
    {
        var x = bindExpr(e , c);
        return coerce(x , PrimType.Bool , c , e.Pos , "조건");
    }

    BExpr integral(BExpr x , Ctx c , SourcePos pos , string what)
    {
        if (withoutNull(x.Type.Find()) is JType some && (Unifier.IsIntegral(some) || some is TypeVar { Kind: VarKind.IntLit or VarKind.Integral }))
            x = assumeNonNull(x , null , c , pos , what) ?? x;
        var t = x.Type.Find();
        if (t is TypeVar v)
        {
            if (!Unifier.Unify(v , new TypeVar(VarKind.Integral)))
                error(c , pos , $"{what}는 정수여야 합니다." , JyunoErrorCode.TypeMismatch);
            return x;
        }
        if (!Unifier.IsIntegral(t))
            error(c , pos , $"{what}는 정수여야 합니다. ('{t.Show()}')" , JyunoErrorCode.TypeMismatch);
        return x;
    }

    // ---------- if와 null 좁히기 ----------
    BStmt bindIf(IfStmt i , Ctx c)
    {
        var cond = condition(i.Condition , c);
        var (whenTrue, whenFalse) = nullChecks(i.Condition , c);
        var branch = insideCheck(c , i.Condition);
        var thenCtx = narrow(branch , whenTrue , i.Then);
        var then = bindBlock(i.Then , thenCtx);
        c.HasValueReturn |= thenCtx.HasValueReturn;
        BStmt? otherwise = null;
        if (i.Else is not null)
        {
            var elseCtx = narrow(branch , whenFalse , i.Else);
            otherwise = i.Else is IfStmt ei ? bindIf(ei , elseCtx) : bindBlock((BlockStmt)i.Else , elseCtx);
            if (otherwise is not null)
                otherwise.Line = i.Else.Pos.Line;
            c.HasValueReturn |= elseCtx.HasValueReturn;
        }
        return new BIf { Condition = cond , Then = then , Else = otherwise };
    }

    // 'a.b.c'의 맨 앞 이름 (a). 맨 앞이 이름이 아니면 null
    static NameExpr? leftmostName(MemberExpr m)
    {
        Expr e = m;
        while (e is MemberExpr inner)
            e = inner.Target;
        return e as NameExpr;
    }

    // 'a.b.c'를 쓴 그대로 (오류 메시지)
    static string dottedText(Expr e) => e switch {
        NameExpr n => n.Name,
        MemberExpr m => dottedText(m.Target) + (m.NullConditional ? "?." : ".") + m.Name,
        _ => "..."
    };

    // 블록이 그 이름에 대입하는지 (안의 람다가 대입하는 것도: 블록 안에서 부르면 바뀜)
    // path: name에서 시작하는 필드의 경로 ("a.Next.Next"면 'a.Next = ...'과 'a.Next.Next = ...'도)
    static bool assigns(Stmt s , string name , string? path = null) => s switch {
        AssignStmt a => a.Target is NameExpr n && n.Name == name || path is not null && pathOf(a.Target) is string to && (path == to || path.StartsWith(to + "." , StringComparison.Ordinal)) || lambdaAssigns(a.Target , name , path) || lambdaAssigns(a.Value , name , path),
        VarDeclStmt d => d.Name == name || lambdaAssigns(d.Init , name , path),
        ExprStmt e => lambdaAssigns(e.Expr , name , path),
        ReturnStmt r => lambdaAssigns(r.Value , name , path),
        ThrowStmt t => lambdaAssigns(t.Value , name , path),
        BlockStmt b => b.Statements.Any(x => assigns(x , name , path)),
        IfStmt i => lambdaAssigns(i.Condition , name , path) || assigns(i.Then , name , path) || (i.Else is not null && assigns(i.Else , name , path)),
        WhileStmt w => lambdaAssigns(w.Condition , name , path) || assigns(w.Body , name , path),
        RepeatStmt r => lambdaAssigns(r.Count , name , path) || assigns(r.Body , name , path),
        ForStmt f => f.Variable == name || lambdaAssigns(f.Source , name , path) || assigns(f.Body , name , path),
        TtlStmt t => lambdaAssigns(t.Seconds , name , path) || assigns(t.Body , name , path),
        YieldStmt y => assigns(y.Body , name , path),
        LockStmt l => lambdaAssigns(l.Target , name , path) || assigns(l.Body , name , path),
        TryStmt t => assigns(t.Body , name , path) || (t.Catch is not null && assigns(t.Catch , name , path)) || (t.Finally is not null && assigns(t.Finally , name , path)),
        _ => false
    };

    // 식 안의 람다가 그 이름(람다의 매개변수가 가리지 않은 것)에 대입하는지
    static bool lambdaAssigns(Expr? e , string name , string? path = null) => e switch {
        null => false,
        { AsCall: MinusCall { Call: var call } } => lambdaAssigns(call , name , path),
        LambdaExpr l => !l.Params.Any(p => p.Name == name) && assigns(l.Body , name , path),
        InterpolatedExpr s => s.Holes.Any(h => lambdaAssigns(h.Value , name , path)),
        MemberExpr m => lambdaAssigns(m.Target , name , path),
        IndexExpr ix => lambdaAssigns(ix.Target , name , path) || ix.Items.Any(x => lambdaAssigns(x , name , path)),
        ArrayCreationExpr ac => ac.Items.Any(x => lambdaAssigns(x , name , path)),
        SpreadExpr sp => lambdaAssigns(sp.Operand , name , path),
        RangeExpr r => lambdaAssigns(r.Start , name , path) || lambdaAssigns(r.End , name , path),
        FromEndExpr fe => lambdaAssigns(fe.Operand , name , path),
        CallExpr call => lambdaAssigns(call.Callee , name , path) || call.Args.Any(a => lambdaAssigns(a , name , path)),
        FuncRefExpr fr => lambdaAssigns(fr.Target , name , path),
        UnaryExpr u => lambdaAssigns(u.Operand , name , path),
        BinaryExpr b => lambdaAssigns(b.Left , name , path) || lambdaAssigns(b.Right , name , path),
        ConditionalExpr ce => lambdaAssigns(ce.Condition , name , path) || lambdaAssigns(ce.WhenTrue , name , path) || lambdaAssigns(ce.WhenFalse , name , path),
        CastExpr ce => lambdaAssigns(ce.Operand , name , path),
        AsExpr ae => lambdaAssigns(ae.Operand , name , path),
        NonNullExpr nn => lambdaAssigns(nn.Operand , name , path),
        ListExpr le => le.Items.Any(x => lambdaAssigns(x , name , path)),
        DictExpr de => de.Keys.Any(x => lambdaAssigns(x , name , path)) || de.Values.Any(x => lambdaAssigns(x , name , path)),
        SwitchExpr sw => lambdaAssigns(sw.Value , name , path) || sw.Cases.Any(k => lambdaAssigns(k.Constant , name , path) || k.Body is not null && assigns(k.Body , name , path)),
        _ => false
    };

    // ---------- for ----------
    BStmt bindFor(ForStmt f , Ctx c)
    {
        var source = bindExpr(f.Source , c);
        settle(source.Type);
        var t = source.Type.Find();
        JType element;
        ForKind kind;
        switch (t)
        {
            case ListType l:
                element = l.Element;
                kind = ForKind.List;
                break;
            case ArrayType a:
                element = a.Element;
                kind = ForKind.Array;
                break;
            case PrimType { Kind: Prim.String }:
                element = PrimType.Char;
                kind = ForKind.String;
                break;
            case TypeVar v:
                element = new TypeVar();
                kind = ForKind.List;
                if (!Unifier.Unify(v , new ListType(element)))
                    error(c , f.Source.Pos , "for의 대상은 리스트, 배열, 문자열이어야 합니다.");
                break;
            // 라이브러리 타입 (Dictionary 등): 원소를 리스트나 배열로 꺼내는 함수 (그때의 복사본을 돎)
            case ClrType when registered(t , program.Runtime.Registry.ForEach) is LibraryFunctionSymbol each:
                source = callLibrary(each , new Expr[] { new PreboundExpr { Bound = source , Pos = source.Pos } } , c , f.Source.Pos , null);
                switch (source.Type.Find())
                {
                    case ListType el:
                        element = el.Element;
                        kind = ForKind.List;
                        break;
                    case ArrayType ea:
                        element = ea.Element;
                        kind = ForKind.Array;
                        break;
                    default:
                        element = PrimType.Object;
                        kind = ForKind.List;
                        break;
                }
                break;
            default:
                error(c , f.Source.Pos , $"for의 대상은 리스트, 배열, 문자열이어야 합니다. ('{t.Show()}')" , JyunoErrorCode.TypeMismatch);
                element = PrimType.Object;
                kind = ForKind.List;
                break;
        }
        if (lookupLocal(f.Variable , c) is not null)
            error(c , f.Pos , $"'{f.Variable}'은(는) 이미 있는 변수입니다. for 변수는 새 이름이어야 합니다." , JyunoErrorCode.DuplicateName);
        VariableSymbol variable = null!;
        var loop = c.Copy();
        loop.Loops++;
        var body = bindBlock(f.Body , loop , inner => {
            variable = declareLocal(f.Variable , element , inner , f.Pos , blockScoped: true);
        });
        c.HasValueReturn |= loop.HasValueReturn;
        return new BFor { Variable = variable , Source = source , Kind = kind , Body = body };
    }

    VariableSymbol? lookupLocal(string name , Ctx c)
    {
        for (var s = c.Scope ; s is not null ; s = s.Parent)
            if (s.Vars.TryGetValue(name , out var v))
                return v;
        return null;
    }

    // ---------- try ----------
    BStmt bindTry(TryStmt t , Ctx c)
    {
        var body = bindBlock(t.Body , c);
        VariableSymbol? catchVar = null;
        BBlock? handler = null;
        if (t.Catch is not null)
        {
            var cc = c.Copy();
            handler = bindBlock(t.Catch , cc , inner => {
                string name = t.CatchVariable ?? "$error";
                if (t.CatchVariable is not null && lookupLocal(name , c) is not null)
                    error(c , t.Catch.Pos , $"'{name}'은(는) 이미 있는 변수입니다." , JyunoErrorCode.DuplicateName);
                catchVar = declareLocal(name , ErrorType.Instance , inner , t.Catch.Pos , blockScoped: true);
                inner.CatchVariable = catchVar;
            });
            c.HasValueReturn |= cc.HasValueReturn;
        }
        BBlock? fin = null;
        if (t.Finally is not null)
        {
            var fc = c.Copy();
            fc.InFinally = true;
            fin = bindBlock(t.Finally , fc);
            if (fc.HasValueReturn)
                c.HasValueReturn = true;
        }
        return new BTry { Body = body , CatchVariable = catchVar , Catch = handler , Finally = fin };
    }

    // ---------- return ----------
    BStmt bindReturn(ReturnStmt ret , Ctx c)
    {
        if (c.InFinally)
            error(c , ret.Pos , "finally 블록에서는 return을 쓸수 없습니다.");
        if (ret.Value is null)
        {
            if (c.Body.IsTopLevel)
                return new BReturn();
            if (!Unifier.Unify(c.Body.Return , PrimType.Void) && !Unifier.IsVoid(c.Body.Return))
                error(c , ret.Pos , $"값을 반환해야 합니다. (반환 타입 {c.Body.Return.Find().Show()})" , JyunoErrorCode.MissingReturn);
            return new BReturn();
        }
        var expected = c.Body.Return.Find();
        var value = bindExpr(ret.Value , c , expected: expected is TypeVar ? null : expected);
        if (Unifier.IsVoid(value.Type))
        {
            error(c , ret.Value.Pos , "반환값이 없는 함수의 결과는 반환할수 없습니다." , JyunoErrorCode.TypeMismatch);
            return new BReturn();
        }
        c.HasValueReturn = true;
        if (Unifier.IsVoid(c.Body.Return))
        {
            error(c , ret.Pos , "void 함수는 값을 반환할수 없습니다." , JyunoErrorCode.TypeMismatch);
            return new BReturn();
        }
        return new BReturn { Value = coerce(value , c.Body.Return , c , ret.Value.Pos , "반환값") };
    }

    // ---------- import ----------
    BStmt? bindImport(ImportStmt imp , Ctx c)
    {
        if (c.Constexpr)
        {
            error(c , imp.Pos , $"{constantPlace(c)}에서는 import를 쓸수 없습니다." , JyunoErrorCode.NotConstant);
            return null;
        }
        bindingPath = true;
        var path = coerce(bindExpr(imp.Path , c) , PrimType.String , c , imp.Path.Pos , "import의 경로");
        bindingPath = false;
        string? constant = program.TryConstantString(path);
        if (constant is null)
            return new BImport { Path = path , Importer = c.Unit };
        UnitInfo? unit;
        try
        {
            unit = program.ImportAtCompileTime(constant , c.Unit , imp.Pos);
        }
        catch (JyunoException e)
        {
            error(c , imp.Pos , e.Message , JyunoErrorCode.ImportFailed);
            return null;
        }
        if (unit is null)
            return null;
        // 불러온 파일의 최상위 이름을 이 파일에서 쓸수 있게 함 (import 줄 이후)
        foreach (var (name, sym) in unit.Exports)
        {
            if (c.Unit.Root.TryGetValue(name , out var existing) && existing != sym)
            {
                if (existing is VariableSymbol { Unit: var u } && u == c.Unit && !c.Unit.Globals.Contains((VariableSymbol)existing))
                    continue;
                error(c , imp.Pos , $"불러온 '{name}'이(가) 이 파일의 이름과 겹칩니다." , JyunoErrorCode.DuplicateName);
                continue;
            }
            c.Unit.Root[name] = sym;
        }
        return new BImport { Unit = unit , Importer = c.Unit };
    }

    // ---------- 선언과 대입 ----------

    /// <summary>문장 자리의 <c>Tok k</c>는 변수 선언: 이미 있는 이름이면 생성자를 부르려던 것일수 있음</summary>
    static string constructorHint(VarDeclStmt d) => d.Init is null && !d.Const && d.Type is { Nullable: false , ArrayRank: 0 } t && !Parser.IsTypeKeyword(t.Name)
        ? $" ('{t} {d.Name}'은(는) 변수 선언입니다. 생성자를 부르려면 '({t} {d.Name})'처럼 괄호로 감싸세요)"
        : "";

    BStmt? bindVarDecl(VarDeclStmt d , Ctx c , bool topLevel)
    {
        VariableSymbol v;
        if (c.Body.IsTopLevel && c.Scope == c.BodyScope)
        {
            // 최상위의 선언은 미리 만든 전역 변수 (네임스페이스 안이면 그 네임스페이스의 변수)
            var declared = c.Namespace == program.Root ? c.Unit.Root : c.Namespace.Members;
            if (declared.TryGetValue(d.Name , out var existing) && existing is VariableSymbol gv
                && gv.Scope == VarScope.Global && gv.Unit == c.Unit && gv.Pos == d.Pos)
                v = gv;
            else
            {
                error(c , d.Pos , $"'{d.Name}'은(는) 이미 있는 이름입니다." + constructorHint(d) , JyunoErrorCode.DuplicateName);
                return null;
            }
            // 타입 이름이 import로 받을 타입이라 아직 정하지 못했으면 지금 정함
            if (d.Type is not null && v.Type.Find() is TypeVar pending && !Unifier.Unify(pending , resolveType(d.Type , c.Unit , c.Namespace)))
                error(c , d.Pos , $"'{d.Name}'의 타입 '{d.Type}'이(가) 앞에서 쓰인 타입 '{pending.Show()}'와(과) 맞지 않습니다." , JyunoErrorCode.TypeMismatch);
        }
        else if (c.InCtor && !d.Const && c.Owner!.FieldMap.TryGetValue(d.Name , out var fs) && fs.Decl == d)
        {
            // 생성자 본문의 선언은 필드
            var target = field(thisRead(c , d.Pos)! , fs , false , d.Pos);
            if (d.Init is null)
                return new BAssign { Target = target , Value = new BDefault { Type = fs.Type , Pos = d.Pos } };
            var init = bindExpr(d.Init , c , expected: d.Type is null ? null : fs.Type);
            if (Unifier.IsVoid(init.Type))
            {
                error(c , d.Init.Pos , "반환값이 없는 함수의 결과는 대입할수 없습니다." , JyunoErrorCode.TypeMismatch);
                return null;
            }
            if (d.Auto)
                Unifier.Resolve(init.Type);
            return new BAssign { Target = target , Value = coerce(init , fs.Type , c , d.Init.Pos , $"필드 '{d.Name}'의 값") };
        }
        else
        {
            // 언제나 새 지역 변수: 함수와 람다 안이면 그 본문 전체의 것, 최상위의 블록 안이면 그 블록의 것
            if (lookupLocal(d.Name , c) is VariableSymbol taken)
            {
                string hint = constructorHint(d);
                if (hint == "" && taken.Scope == VarScope.Local && outerHint(d.Name , c) is { Length: > 0 } outer)
                    hint = $" ({taken.Pos.Line}번째 줄에서 이미 지역 변수로 만들었습니다.{outer})";
                error(c , d.Pos , $"'{d.Name}'은(는) 이미 있는 변수입니다." + hint , JyunoErrorCode.DuplicateName);
                return null;
            }
            v = declareLocal(d.Name , d.Type is null ? new TypeVar() : resolveType(d.Type , c.Unit , c.Namespace) , c , d.Pos , ownScope: c.Body.IsTopLevel);
            v.Const = d.Const;
        }
        if (d.Const)
        {
            // 상수는 쓰이는 곳에 값이 들어감
            pendingConsts.Remove(v);
            if (d.Init is null)
                error(c , d.Pos , $"{(d.Constexpr ? "constexpr" : "const")} '{d.Name}'에는 값이 필요합니다.");
            else
                bindConst(v , d , c);
            return null;
        }
        if (d.Init is null)
            return new BAssign { Target = new BVar { Symbol = v , Type = v.Type , Pos = d.Pos } , Value = new BDefault { Type = v.Type , Pos = d.Pos } };
        var expected = d.Type is null ? null : v.Type;
        var around = initializing;
        initializing = v.Scope == VarScope.Local ? v : null;
        var value = bindExpr(d.Init , c , expected: expected);
        initializing = around;
        if (Unifier.IsVoid(value.Type))
        {
            error(c , d.Init.Pos , "반환값이 없는 함수의 결과는 대입할수 없습니다." , JyunoErrorCode.TypeMismatch);
            return null;
        }
        if (d.Auto)
            value = keepNullable(value , v.Type , d);
        if (d.Auto)
        {
            // auto는 오른쪽 값의 타입으로 바로 정함
            Unifier.Resolve(value.Type);
        }
        value = coerce(value , v.Type , c , d.Init.Pos , $"'{d.Name}'의 값");
        return new BAssign { Target = new BVar { Symbol = v , Type = v.Type , Pos = d.Pos } , Value = value };
    }

    BStmt? bindAssign(AssignStmt a , Ctx c)
    {
        nonNullAssigns.Remove(a);
        BExpr target;
        BBlock? prefix = null;
        if (a.Target is NameExpr n)
        {
            var sym = lookup(n.Name , c , n.Global , n.Pos , quiet: true);
            if (sym is null && a.Op is null && !n.Global)
            {
                // 첫 대입: 새 변수 (함수 안이면 함수 전체의 지역 변수)
                var value0 = bindExpr(a.Value , c);
                if (Unifier.IsVoid(value0.Type))
                {
                    error(c , a.Value.Pos , "반환값이 없는 함수의 결과는 대입할수 없습니다." , JyunoErrorCode.TypeMismatch);
                    return null;
                }
                if (c.Constexpr && c.Body.IsTopLevel)
                    error(c , a.Pos , "constexpr에서는 전역 변수를 쓸수 없습니다.");
                var type = new TypeVar();
                value0 = keepNullable(value0 , type , a);
                var v = declareLocal(n.Name , value0.Type , c , n.Pos);
                if (!c.Body.IsTopLevel)
                    created.Add((v, c));
                return new BAssign { Target = new BVar { Symbol = v , Type = v.Type , Pos = n.Pos } , Value = value0 };
            }
            switch (sym)
            {
                case VariableSymbol v:
                    if (v.Const)
                    {
                        error(c , a.Pos , $"상수 '{n.Name}'에는 대입할수 없습니다." , JyunoErrorCode.ReadOnly);
                        return null;
                    }
                    if (c.Constexpr && v.Scope == VarScope.Global)
                        error(c , a.Pos , $"{constantPlace(c)}에서는 전역 변수를 쓸수 없습니다." , JyunoErrorCode.NotConstant);
                    target = new BVar { Symbol = v , Type = v.Type , Pos = n.Pos };
                    break;
                case PropertySymbol p:
                    if (p.Setter is null)
                    {
                        error(c , a.Pos , $"'{p.FullName}'은(는) 읽기 전용입니다." , JyunoErrorCode.ReadOnly);
                        return null;
                    }
                    target = new BProperty { Symbol = p , Type = p.Type , Pos = n.Pos };
                    break;
                case FieldSymbol fs:
                    // 'private x = 1'인데 x가 부모의 필드면 필드를 모을 때 이미 오류
                    if (a.Private && fs.Owner != c.Owner || !checkAccess(fs , c , n.Pos))
                        return null;
                    target = field(thisRead(c , n.Pos)! , fs , false , n.Pos);
                    break;
                case ScriptPropertySymbol prop:
                {
                    var self = thisRead(c , n.Pos);
                    return self is null ? null : assignProperty(a , self , prop , Array.Empty<Expr>() , c , n.Pos);
                }
                case null:
                    error(c , n.Pos , $"'{n.Name}'이(가) 없습니다." + missingHint(n.Name , n.Global , c) , JyunoErrorCode.UndefinedName);
                    return null;
                default:
                    error(c , n.Pos , $"'{n.Name}'은(는) 변수가 아니라서 대입할수 없습니다." , JyunoErrorCode.ReadOnly);
                    return null;
            }
        }
        else if (a.Target is MemberExpr m)
        {
            // 1.x처럼 점이 들어간 이름에 처음 대입 ('me.name = 1'): 맨 앞 이름이 없으면 변수를 만들지 않는다고 알려줌
            if (leftmostName(m) is NameExpr { Global: false } head && lookup(head.Name , c , false , head.Pos , quiet: true) is null)
            {
                error(c , head.Pos , missingHint(head.Name , false , c) is { Length: > 0 } hint
                    ? $"'{head.Name}'이(가) 정의되지 않았습니다." + hint
                    : $"'{head.Name}'이(가) 정의되지 않았습니다. (2.0에서 점은 멤버 접근이라 '{dottedText(m)} = ...'은 변수 '{dottedText(m)}'을(를) 만들지 않습니다)" , JyunoErrorCode.UndefinedName);
                return null;
            }
            var sym = m.Target is BaseExpr ? null : tryResolveSymbol(m , c);
            if (resolveFailed)
            {
                resolveFailed = false;
                return null;
            }
            BExpr? obj = sym is null && !m.NullConditional ? (m.Target is BaseExpr ? thisRead(c , m.Pos) : bindExpr(m.Target , c)) : null;
            if (obj is not null && Unifier.UserOf(obj.Type) is TypeSymbol ut)
            {
                // 필드나 프로퍼티에 대입
                ensureResolved(ut);
                var owner = m.Target is BaseExpr ? c.Owner?.Base : ut;
                var fields = owner?.FieldMap;
                if (obj.Type.Find() is NullableType)
                {
                    error(c , m.Pos , $"null일수 있는 값('{obj.Type.Find().Show()}')의 필드에는 대입할수 없습니다. null을 먼저 확인하세요." , JyunoErrorCode.NullableValue);
                    return null;
                }
                if (owner is not null && owner.Properties.TryGetValue(m.Name , out var prop))
                    return assignProperty(a , obj , prop , Array.Empty<Expr>() , c , m.Pos , direct: m.Target is BaseExpr);
                if (fields is null || !fields.TryGetValue(m.Name , out var fs))
                {
                    error(c , m.Pos , ut.Methods.ContainsKey(m.Name) ? $"메서드 '{m.Name}'에는 대입할수 없습니다." : $"'{ut.FullName}'에는 필드 '{m.Name}'이(가) 없습니다." , ut.Methods.ContainsKey(m.Name) ? JyunoErrorCode.ReadOnly : JyunoErrorCode.UndefinedName);
                    return null;
                }
                if (!checkAccess(fs , c , m.Pos))
                    return null;
                var bf = (BField)field(obj , fs , false , m.Pos);
                if (!checkFieldTarget(bf , c , a.Pos))
                    return null;
                target = bf;
            }
            else if (obj is BError)
                return null;
            else if (obj is not null && hostMember(Unifier.Underlying(obj.Type.Find()) , m.Name) is Library.HostMember host)
            {
                if (obj.Type.Find() is not NullableType)
                    return assignHostMember(a , m , obj , host , c);
                error(c , m.Pos , $"null일수 있는 값('{obj.Type.Find().Show()}')의 멤버에는 대입할수 없습니다. null을 먼저 확인하세요." , JyunoErrorCode.NullableValue);
                return null;
            }
            else if (sym is PropertySymbol p)
            {
                if (p.Setter is null)
                {
                    error(c , a.Pos , $"'{p.FullName}'은(는) 읽기 전용입니다." , JyunoErrorCode.ReadOnly);
                    return null;
                }
                target = new BProperty { Symbol = p , Type = p.Type , Pos = m.Pos };
            }
            else if (sym is VariableSymbol v && !v.Const)
                target = new BVar { Symbol = v , Type = v.Type , Pos = m.Pos };
            else if (sym is VariableSymbol)
            {
                error(c , m.Pos , $"상수 '{dottedText(m)}'에는 대입할수 없습니다." , JyunoErrorCode.ReadOnly);
                return null;
            }
            else
            {
                error(c , m.Pos , obj?.Type.Find() is ClrType ct && hiddenHint(ct , m.Name) is { Length: > 0 } hidden
                    ? $"'{ct.Show()}'에는 '{m.Name}'이(가) 없습니다." + hidden
                    : sym is null
                    ? $"'.{m.Name}'에는 대입할수 없습니다. (2.0에서 점은 멤버 접근이라 'a.b = 3'은 변수 'a.b'를 만들지 않습니다)"
                    : $"'{m.Name}'에는 대입할수 없습니다." , JyunoErrorCode.ReadOnly);
                return null;
            }
        }
        else if (a.Target is IndexExpr ix)
        {
            var obj = bindExpr(ix.Target , c);
            if (obj is not BError)
            {
                settle(obj.Type);
                if (constantTarget(obj) is VariableSymbol constant)
                {
                    error(c , ix.Pos , $"constexpr 컬렉션 '{constant.Name}'의 원소는 바꿀수 없습니다. 변수에 넣으면 복사본이 됩니다. (xs = {constant.Name})" , JyunoErrorCode.ReadOnly);
                    return null;
                }
                // 클래스와 구조체의 인덱서: set 메서드
                if (Unifier.UserOf(obj.Type) is TypeSymbol ut)
                {
                    ensureResolved(ut);
                    if (!userIndexItems(obj , ut , ix , c))
                    {
                        bindExpr(a.Value , c);
                        return null;
                    }
                    return assignProperty(a , obj , ut.Indexer! , ix.Items , c , ix.Pos);
                }
            }
            if (!singleIndex(ix , c) || obj is BError)
                return null;
            settle(obj.Type);
            if (obj.Type.Find() is ClrType && indexer(obj , set: true) is LibraryFunctionSymbol setter)
            {
                if (ix.Index is RangeExpr or FromEndExpr)
                {
                    error(c , ix.Index.Pos , $"'{obj.Type.Find().Show()}'에는 범위나 끝에서 센 인덱스(^)를 쓸수 없습니다.");
                    return null;
                }
                return assignIndexer(a , ix , obj , setter , c);
            }
            if (ix.Index is RangeExpr)
            {
                error(c , ix.Index.Pos , "범위(a..b)에는 대입할수 없습니다. 범위는 새 배열을 만듭니다." , JyunoErrorCode.ReadOnly);
                return null;
            }
            BExpr idx;
            if (ix.Index is FromEndExpr fe)
            {
                // xs[^k] = v: xs[xs.Length - k] (xs가 변수가 아니면 임시 변수에 한번만 계산)
                var k = bindIndexValue(fe.Operand , c);
                if (!rereadable(obj))
                {
                    var v = new VariableSymbol { Name = "tmp" , Type = obj.Type , Scope = VarScope.Local , Owner = c.Body , Pos = obj.Pos , Unit = c.Unit };
                    c.Body.Locals.Add(v);
                    prefix = new BBlock { Line = a.Pos.Line };
                    prefix.Statements.Add(new BAssign { Target = new BVar { Symbol = v , Type = v.Type , Pos = obj.Pos } , Value = obj , Line = a.Pos.Line });
                    obj = new BVar { Symbol = v , Type = v.Type , Pos = obj.Pos };
                }
                idx = fromEnd(obj , k , fe.Pos);
            }
            else
                idx = bindIndexValue(ix.Index , c);
            var t = obj.Type.Find();
            JType element;
            if (t is ListType l)
                element = l.Element;
            else if (t is ArrayType arr)
                element = arr.Element;
            else
            {
                error(c , ix.Pos , t is PrimType { Kind: Prim.String } ? "문자열의 글자는 바꿀수 없습니다." : $"'{t.Show()}'에는 인덱스로 대입할수 없습니다." , t is PrimType { Kind: Prim.String } ? JyunoErrorCode.ReadOnly : JyunoErrorCode.TypeMismatch);
                return null;
            }
            target = new BIndex { Target = obj , Index = idx , Type = element , Pos = ix.Pos };
        }
        else
        {
            error(c , a.Pos , "대입할수 없는 대상입니다.");
            return null;
        }

        BExpr value;
        if (a.Op is BinaryOp op)
        {
            var right = bindExpr(a.Value , c);
            var current = readAgain(target);
            if (op == BinaryOp.Coalesce)
            {
                value = bindCoalesce(current , right , c , a.Pos);
                if (neverNull(right))
                    nonNullAssigns.Add(a);
            }
            else
            {
                // null이 아닌 것을 확인한 자리면 좁힌 값으로 계산 (결과도 null이 아님)
                if (c.Narrowed is not null && current.Type.Find() is NullableType && placeOf(a.Target , c) is Place at && c.Narrowed.TryGetValue(at , out var inner))
                    current = new BConvert { Operand = current , Type = inner , Explicit = true , Kind = at.IsVariable ? default : ConvKind.NonNull , Narrowed = true , Pos = a.Pos };
                value = binaryOp(op , current , right , c , a.Pos);
                if (neverNull(value))
                    nonNullAssigns.Add(a);
            }
            value = compoundResult(op , value , right , target.Type , c , a.Pos);
        }
        else
        {
            var expected = target.Type.Find();
            value = bindExpr(a.Value , c , expected: expected is TypeVar ? null : expected);
            if (neverNull(value))
                nonNullAssigns.Add(a);
            value = keepNullable(value , target.Type , a);
        }
        if (Unifier.IsVoid(value.Type))
        {
            error(c , a.Value.Pos , "반환값이 없는 함수의 결과는 대입할수 없습니다." , JyunoErrorCode.TypeMismatch);
            return null;
        }
        value = coerce(value , target.Type , c , a.Value.Pos , "대입할 값");
        var assign = new BAssign { Target = target , Value = value , Compound = a.Op is not null };
        if (prefix is null)
            return assign;
        assign.Line = a.Pos.Line;
        prefix.Statements.Add(assign);
        return prefix;
    }

    /// <summary>
    /// 복합 대입: 결과를 대상의 타입으로 (C#처럼 명시적 변환, 단 오른쪽 값은 대상 타입으로 암시적 변환이 되어야 함).
    /// 정수가 대상의 범위를 넘으면 오류 (<c>byte b = 255; b += 1</c>). 비트 이동은 넘친 비트를 버림
    /// </summary>
    BExpr compoundResult(BinaryOp op , BExpr value , BExpr right , JType target , Ctx c , SourcePos pos)
    {
        var tt = target.Find();
        var vt = value.Type.Find();
        if (Unifier.SameType(tt , vt) || tt is TypeVar || vt is TypeVar)
            return value;
        if (implicitConversion(vt , tt))
            return value;
        bool narrows = integer(vt) && integer(tt);
        var rt = right.Type.Find();
        // 관대는 오른쪽 값이 더 커도 되지만 결과의 범위는 확인. 비트 이동의 오른쪽은 언제나 int (칸 수)
        if (!(rt is TypeVar || implicitConversion(rt , tt) || lenient && narrows || op is BinaryOp.Shl or BinaryOp.Shr) || !Unifier.Explicit(vt , tt))
            return value;
        return new BConvert { Operand = value , Type = tt , Explicit = true , Checked = narrows && !c.Unchecked && op != BinaryOp.Shl , Pos = pos };

        static bool integer(JType t) => Unifier.Underlying(t) is PrimType p && (p.IsIntegral || p.Kind == Prim.Char);
    }

    // d[k] = v: 라이브러리 타입의 인덱서 (쓰는 함수 호출). 복합 대입은 대상과 인덱스를 임시 변수에 한번만 계산
    BStmt? assignIndexer(AssignStmt a , IndexExpr ix , BExpr obj , LibraryFunctionSymbol setter , Ctx c)
    {
        static Expr pre(BExpr e) => new PreboundExpr { Bound = e , Pos = e.Pos };
        if (a.Op is not BinaryOp op)
            return new BExprStmt { Expr = callLibrary(setter , new Expr[] { pre(obj) , ix.Index , a.Value } , c , a.Pos , null) , Line = a.Pos.Line };
        if (indexer(obj , set: false) is not LibraryFunctionSymbol getter)
        {
            error(c , ix.Pos , $"'{obj.Type.Find().Show()}'의 인덱스는 읽을수 없어서 복합 대입을 쓸수 없습니다.");
            return null;
        }
        var idx = bindExpr(ix.Index , c);
        var block = new BBlock { Line = a.Pos.Line };
        BExpr temp(BExpr value)
        {
            var v = new VariableSymbol { Name = "tmp" , Type = value.Type , Scope = VarScope.Local , Owner = c.Body , Pos = value.Pos , Unit = c.Unit };
            c.Body.Locals.Add(v);
            block.Statements.Add(new BAssign { Target = new BVar { Symbol = v , Type = v.Type , Pos = value.Pos } , Value = value , Line = a.Pos.Line });
            return new BVar { Symbol = v , Type = v.Type , Pos = value.Pos };
        }
        var to = temp(obj);
        var ti = temp(idx);
        var current = callLibrary(getter , new Expr[] { pre(to) , pre(ti) } , c , ix.Pos , null);
        var right = bindExpr(a.Value , c);
        var value = op == BinaryOp.Coalesce ? bindCoalesce(current , right , c , a.Pos) : binaryOp(op , current , right , c , a.Pos);
        value = compoundResult(op , value , right , current.Type , c , a.Pos);
        var to2 = new BVar { Symbol = ((BVar)to).Symbol , Type = to.Type , Pos = to.Pos };
        var ti2 = new BVar { Symbol = ((BVar)ti).Symbol , Type = ti.Type , Pos = ti.Pos };
        block.Statements.Add(new BExprStmt { Expr = callLibrary(setter , new Expr[] { pre(to2) , pre(ti2) , pre(value) } , c , a.Pos , null) , Line = a.Pos.Line });
        return block;
    }

    // 복합 대입의 현재 값 (대상을 한번 더 읽음)
    static BExpr readAgain(BExpr target) => target switch {
        BVar v => new BVar { Symbol = v.Symbol , Type = v.Type , Pos = v.Pos },
        BProperty p => new BProperty { Symbol = p.Symbol , Type = p.Type , Pos = p.Pos },
        BIndex i => new BIndex { Target = i.Target , Index = i.Index , Type = i.Type , Pos = i.Pos },
        BField f => new BField { Target = f.Target , Field = f.Field , Type = f.Type , Pos = f.Pos },
        _ => target
    };

    // base = Parent args: 부모의 생성자를 같은 객체로 부름
    BStmt? bindBaseCall(BaseStmt b , Ctx c)
    {
        var parent = c.Owner!.Base!;
        ensureResolved(parent);
        var ctor = parent.Ctor!;
        var given = b.Args;
        var bound = bindArgs(ctor , ref given , c , b.Pos , $"'{parent.Name}'의 생성자");
        if (bound is null)
            return null;
        var inst = getInstance(ctor , new JType[] { parent.Type }.Concat(bound.Select(x => x.Type)).ToList() , c , b.Pos);
        for (int i = 0 ; i < bound.Count ; i++)
            if (ctor.DeclaredParams[i + 1] is null)
                bound[i] = coerce(bound[i] , inst.ParamTypes[i + 1] , c , given[i].Pos , $"'{parent.Name}'의 생성자의 {i + 1}번째 인자");
        var args = new List<BExpr> { thisRead(c , b.Pos)! };
        args.AddRange(bound);
        return new BExprStmt { Expr = new BCall { Kind = CallKind.Script , Function = inst , Args = args , Receiver = true , Type = inst.ReturnType , Pos = b.Pos } };
    }
}
