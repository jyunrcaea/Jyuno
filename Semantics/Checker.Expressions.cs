using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using Jyuno.Execution;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

sealed partial class Checker
{
    /// <summary>식 검사</summary>
    /// <param name="expected">값이 들어갈 곳의 타입 (람다와 함수 값의 타입을 정함)</param>
    /// <param name="statement">문장 자리 (이름만 쓴 함수는 호출)</param>
    BExpr bindExpr(Expr e , Ctx c , JType? expected = null , bool statement = false)
    {
        ensureStack(c , e.Pos);
        var result = bindExprCore(e , c , expected);
        if (result.Pos == default)
            result.Pos = e.Pos;
        if (result is BCall or BNew && tooBig(result.Type))
        {
            error(c , e.Pos , $"결과의 타입이 너무 큽니다. (타입 안의 타입을 모두 세어 최대 {MaxValueTypeSize}개. 클래스나 구조체로 나누세요)");
            return bad(e);
        }
        return result;
    }

    /// <summary>스택이 모자라면 (작은 스택에서 깊은 코드를 컴파일) 프로그램이 죽기 전에 그 자리의 컴파일 오류로</summary>
    void ensureStack(Ctx c , SourcePos pos)
    {
        if (RuntimeHelpers.TryEnsureSufficientExecutionStack())
            return;
        if (constChain > LongChain)
            error(chained!.Unit! , chained.Pos , tooDeep(chained.Name));
        else
            error(c , pos , Parser.NoStack);
        throw ExecContext.TooDeep();
    }

    BExpr bad(Expr e) => new BError { Type = new TypeVar() , Pos = e.Pos };

    BExpr bindExprCore(Expr e , Ctx c , JType? expected)
    {
        // 먼저 확인: 왼쪽도 'F -5' 모양이면(((c.Me -1).Me -1)) 겹칠 때마다 두번씩 검사하지 않도록
        if (probed.Count > 0 && probed.Remove(e , out var known))
            return known;
        if (e.AsCall is MinusCall minus)
            return bindMinusCall(e , minus , c , expected);
        return bindOperators(e , c , expected);
    }

    BExpr bindOperators(Expr e , Ctx c , JType? expected)
    {
        switch (e)
        {
            case LiteralExpr lit:
                return bindLiteral(lit , c);
            case InterpolatedExpr text:
                return bindInterpolated(text , c);
            case NameExpr n:
            {
                var sym = lookup(n.Name , c , n.Global , n.Pos);
                if (sym is null)
                {
                    error(c , n.Pos , $"'{(n.Global ? "::" : "")}{n.Name}'이(가) 정의되지 않았습니다." + missingHint(n.Name , n.Global , c) , JyunoErrorCode.UndefinedName);
                    return bad(e);
                }
                return useSymbol(sym , e , c , n.Name , expected);
            }
            case ThisExpr:
                return thisRead(c , e.Pos) ?? bad(e);
            case BaseExpr:
                error(c , e.Pos , "base는 'base.이름'처럼 부모의 멤버를 쓸 때만 씁니다.");
                return bad(e);
            case AsExpr a:
                return bindAs(a , c);
            case NonNullExpr nn:
                return bindNonNull(nn , c);
            case MemberExpr { Target: BaseExpr } bm:
                return bindBaseMember(bm.Name , null , c , bm.Pos , bm.TypeArgs);
            case MemberExpr m:
            {
                var sym = tryResolveSymbol(m , c);
                if (sym is not null)
                    return useSymbol(sym , e , c , m.Name , expected);
                if (resolveFailed)
                    return bad(e);
                var target = bindExpr(m.Target , c);
                if (m.NullConditional)
                    target = unnarrow(target);
                settle(target.Type);
                // 클래스, 구조체, 인터페이스의 필드와 메서드
                if (target is not BError && Unifier.UserOf(target.Type) is TypeSymbol ut)
                {
                    if (!m.NullConditional && target.Type.Find() is NullableType)
                    {
                        error(c , m.Pos , $"null일수 있는 값('{target.Type.Find().Show()}')의 멤버는 '?.{m.Name}'로 쓰거나 null을 먼저 확인하세요." , JyunoErrorCode.NullableValue);
                        return bad(e);
                    }
                    var member = bindUserMember(target , ut , m.Name , m.NullConditional , c , m.Pos , m.TypeArgs);
                    var narrow = narrowMember(member , m , c);
                    return narrow != member && narrow.Type.Find() is FuncType ? invokeDelegate(narrow , new List<Expr>() , c , m.Pos) : narrow;
                }
                if (target is not BError && !noTypeArgs(m.TypeArgs , m.Name , c , m.Pos))
                    return bad(e);
                if (!m.NullConditional && hostMember(target.Type , m.Name)?.Get is LibraryFunctionSymbol get)
                    return callLibrary(get , withReceiver(target , Array.Empty<Expr>()) , c , m.Pos , expected);
                // 값의 멤버가 먼저, 없으면 멤버 호출 (x.F는 F x)
                if (!m.NullConditional && memberType(target.Type.Find() , m.Name) is null && extension(target , m.Name) is LibraryFunctionSymbol ext)
                    return callLibrary(ext , withReceiver(target , Array.Empty<Expr>()) , c , m.Pos , expected);
                return bindMember(target , m.Name , m.NullConditional , c , m.Pos);
            }
            case PreboundExpr pre:
                return pre.Bound;
            case IndexExpr ix:
                return bindIndex(ix , c , expected);
            case ArrayCreationExpr ac:
                return bindArrayCreation(resolveType(ac.Element , c.Unit , c.Namespace) , ac.Items , c , ac.Pos);
            case SpreadExpr:
                error(c , e.Pos , "'...'는 컬렉션 식([1, ...xs])의 원소 자리에만 씁니다.");
                return bad(e);
            case RangeExpr:
                error(c , e.Pos , "범위(a..b)는 인덱스 자리(xs[1..^2])에만 씁니다.");
                return bad(e);
            case FromEndExpr:
                error(c , e.Pos , "'^'는 인덱스 자리(xs[^1])에만 씁니다. (비트 XOR은 'a ^ b')");
                return bad(e);
            case CallExpr call:
            {
                int before = errors.Count;
                var result = bindCall(call , c , expected);
                if (call.Loose is not null && errors.Count > before)
                    hintLoose(call , before);
                if (errors.Count > before)
                    hintArguments(call , before);
                return result;
            }
            case FuncRefExpr fr:
                return bindFuncRef(fr , c , expected);
            case UnaryExpr u:
                return bindUnary(u , c);
            case BinaryExpr b:
                return bindBinary(b , c , expected);
            case ConditionalExpr cond:
            {
                var test = condition(cond.Condition , c);
                var (wt, wf) = nullChecks(cond.Condition , c);
                var a = bindExpr(cond.WhenTrue , narrowExpr(c , wt) , expected);
                var b = bindExpr(cond.WhenFalse , narrowExpr(c , wf) , expected);
                var type = commonType(a , b , c , cond.Pos , out a , out b , expected: expected);
                return new BConditional { Condition = test , WhenTrue = a , WhenFalse = b , Type = type };
            }
            case CastExpr cast:
            {
                var target = resolveType(cast.Type , c.Unit , c.Namespace);
                var operand = bindExpr(cast.Operand , c);
                return new BConvert { Operand = operand , Type = target , Explicit = true };
            }
            case ListExpr list:
                return bindCollection(list.Items , c , expected , list.Pos);
            case DictExpr dict:
                return bindDict(dict , c , expected);
            case LambdaExpr lambda:
                return bindLambda(lambda , c , expected);
            case SwitchExpr s:
                return bindSwitchValue(s , c , expected , out _ , statement: false);
            default:
                error(c , e.Pos , "알수 없는 식입니다.");
                return bad(e);
        }
    }

    // ["a": 1, "b": 2]: 키 리스트와 값 리스트로 Dictionary.FromLists
    BExpr bindDict(DictExpr dict , Ctx c , JType? expected)
    {
        var exp = expected?.Find() as ClrType;
        bool known = exp is not null && exp.Definition == typeof(Dictionary<,>);
        BList list(IReadOnlyList<Expr> items , JType element , string what)
        {
            var bound = new List<BExpr>();
            foreach (var item in items)
            {
                var x = bindExpr(item , c , expected: element.Find() is TypeVar ? null : element);
                bound.Add(coerce(x , element , c , item.Pos , what));
            }
            return new BList { Element = element , Items = bound , Type = new ListType(element) , Pos = dict.Pos };
        }
        var keys = list(dict.Keys , known ? exp!.Args[0] : new TypeVar() , "Dictionary의 키");
        var values = list(dict.Values , known ? exp!.Args[1] : new TypeVar() , "Dictionary의 값");
        if (findNamespace("Jyuno.Dictionary")?.Members.TryGetValue("FromLists" , out var sym) != true || sym is not LibraryFunctionSymbol from)
        {
            error(c , dict.Pos , "Dictionary 상수를 쓸수 없습니다.");
            return bad(dict);
        }
        return callLibrary(from , new Expr[] { new PreboundExpr { Bound = keys , Pos = dict.Pos } , new PreboundExpr { Bound = values , Pos = dict.Pos } } , c , dict.Pos , expected);
    }

    /// <summary><c>x!</c>: null이면 실행 오류, 아니면 <c>?</c>가 빠진 타입의 값 (이미 null일수 없으면 그대로)</summary>
    BExpr bindNonNull(NonNullExpr e , Ctx c)
    {
        var operand = bindExpr(e.Operand , withoutNarrowing(e.Operand , c));
        if (operand is BError)
            return operand;
        if (e.Operand is LiteralExpr { Kind: LiteralKind.Null })
        {
            error(c , e.Pos , "null에는 '!'를 쓸수 없습니다.");
            return bad(e);
        }
        if (Unifier.IsVoid(operand.Type))
        {
            error(c , e.Pos , "반환값이 없는 함수의 결과에는 '!'를 쓸수 없습니다." , JyunoErrorCode.TypeMismatch);
            return bad(e);
        }
        return new BConvert { Operand = operand , Type = nonNull(operand.Type) ?? operand.Type , Kind = ConvKind.NonNull , Pos = e.Pos };
    }

    /// <summary>
    /// 보간 문자열: 글과 값을 문자열로 이은 것 (<c>"가" + x + "나"</c>와 같고, 스크립트의 연산자 오버로드는 쓰지 않음).
    /// 자리와 서식을 적은 값은 String.Format으로
    /// </summary>
    BExpr bindInterpolated(InterpolatedExpr s , Ctx c)
    {
        BExpr result = text(s.Holes[0].Before , s.Pos);
        for (int i = 0 ; i < s.Holes.Count ; i++)
        {
            var hole = s.Holes[i];
            var value = bindExpr(hole.Value , c);
            if (Unifier.IsVoid(value.Type))
            {
                error(c , hole.Value.Pos , "반환값이 없는 함수의 결과는 문자열에 넣을수 없습니다." , JyunoErrorCode.TypeMismatch);
                value = bad(hole.Value);
            }
            else if (hole.Format.Length > 0 && value is not BError)
            {
                if (findNamespace("Jyuno.String")?.Members.TryGetValue("Format" , out var sym) != true || sym is not LibraryFunctionSymbol format)
                {
                    error(c , hole.Pos , "보간 문자열의 서식을 쓸수 없습니다.");
                    return bad(s);
                }
                value = callLibrary(format , new Expr[] { pre(text("{0" + hole.Format + "}" , hole.Pos)) , pre(value) } , c , hole.Pos , null);
            }
            append(value);
            string after = i + 1 < s.Holes.Count ? s.Holes[i + 1].Before : s.Tail;
            if (after.Length > 0)
                append(text(after , s.Pos));
        }
        return result;

        static Expr pre(BExpr e) => new PreboundExpr { Bound = e , Pos = e.Pos };
        static BExpr text(string value , SourcePos pos) => new BLiteral { Value = value , Kind = LiteralKind.String , Type = PrimType.String , Pos = pos };
        void append(BExpr value) => result = new BBinary { Op = BinaryOp.Add , Left = result , Right = value , Type = PrimType.String , Pos = value.Pos };
    }

    // ---------- 상수 ----------
    BExpr bindLiteral(LiteralExpr lit , Ctx c)
    {
        switch (lit.Kind)
        {
            case LiteralKind.Integer:
            {
                var value = BigInteger.Parse(lit.Text , CultureInfo.InvariantCulture);
                JType type = lit.Suffix switch {
                    "u" => value <= uint.MaxValue ? PrimType.UInt : PrimType.ULong,
                    "l" => value <= long.MaxValue ? PrimType.Long : PrimType.ULong,
                    "ul" => PrimType.ULong,
                    "n" => PrimType.BigInt,
                    _ => new TypeVar(VarKind.IntLit) { Min = value , Max = value }
                };
                if (lit.Suffix == "n" ? Library.Limits.BitLength(value) > program.Runtime.MaxBigIntegerBits : value > ulong.MaxValue || value < long.MinValue)
                    error(c , lit.Pos , Lexer.TooBig(lit.Text , lit.Suffix == "n" ? program.Runtime.MaxBigIntegerBits : null) , JyunoErrorCode.ConstantOutOfRange);
                return new BLiteral { Value = value , Kind = lit.Kind , Type = type , Suffix = lit.Suffix };
            }
            case LiteralKind.Real:
            {
                JType type = lit.Suffix switch {
                    "f" => PrimType.Float,
                    "d" => PrimType.Double,
                    "m" => PrimType.Decimal,
                    _ => new TypeVar(VarKind.RealLit)
                };
                return new BLiteral { Value = lit.Text , Kind = lit.Kind , Type = type , Suffix = lit.Suffix };
            }
            case LiteralKind.String:
                return new BLiteral { Value = lit.Text , Kind = lit.Kind , Type = PrimType.String };
            case LiteralKind.Char:
                return new BLiteral { Value = lit.Text[0] , Kind = lit.Kind , Type = PrimType.Char };
            case LiteralKind.Bool:
                return new BLiteral { Value = lit.Text == "true" , Kind = lit.Kind , Type = PrimType.Bool };
            default:
                return new BLiteral { Value = null , Kind = LiteralKind.Null , Type = new TypeVar { Nullable = true } };
        }
    }

    // ---------- 이름 ----------
    bool resolveFailed;

    /// <summary>이름이나 점으로 이은 이름이 가리키는 것 (네임스페이스, 함수, 변수, 프로퍼티). 값의 멤버면 null</summary>
    Symbol? tryResolveSymbol(Expr e , Ctx c)
    {
        resolveFailed = false;
        switch (e)
        {
            case NameExpr n:
            {
                var sym = lookup(n.Name , c , n.Global , n.Pos);
                if (sym is null)
                {
                    error(c , n.Pos , $"'{(n.Global ? "::" : "")}{n.Name}'이(가) 정의되지 않았습니다." + missingHint(n.Name , n.Global , c) , JyunoErrorCode.UndefinedName);
                    resolveFailed = true;
                }
                return sym;
            }
            case MemberExpr m:
            {
                var left = tryResolveSymbol(m.Target , c);
                if (resolveFailed)
                    return null;
                // C#처럼: 점 왼쪽의 타입 이름은 값이 아님 (2.0에는 정적 멤버가 없음, 'P.X'가 새 객체를 만들지 않도록)
                if (left is TypeSymbol t)
                {
                    string dot = m.NullConditional ? "?." : ".";
                    error(c , m.Pos , $"'{t.Name}'은(는) 타입이라서 '{t.Name}{dot}{m.Name}'처럼 멤버를 쓸수 없습니다. (정적 멤버는 없습니다. 객체를 변수에 넣은 뒤 그 변수의 멤버를 쓰세요)");
                    resolveFailed = true;
                    return null;
                }
                if (m.NullConditional)
                    return null;
                if (left is NamespaceSymbol ns)
                {
                    if (ns.Members.TryGetValue(m.Name , out var member))
                        return member;
                    error(c , m.Pos , $"{ns.FullName}에 '{m.Name}'이(가) 없습니다." , JyunoErrorCode.UndefinedName);
                    resolveFailed = true;
                }
                return null;
            }
            default:
                return null;
        }
    }

    /// <summary>이름을 값 자리에 씀: 변수는 값, 함수는 인자 없는 호출 (함수가 담긴 변수도 호출)</summary>
    BExpr useSymbol(Symbol sym , Expr e , Ctx c , string name , JType? expected = null)
    {
        if (sym is not FunctionSymbol { Owner: not null } and not FunctionSymbol { TypeParams: not null } and not TypeSymbol { IsTemplate: true }
            && !noTypeArgs(typeArgsOf(e) , name , c , e.Pos))
            return bad(e);
        switch (sym)
        {
            case VariableSymbol v:
            {
                if (c.Constexpr && v.Scope == VarScope.Global && !v.Const)
                    error(c , e.Pos , $"{constantPlace(c)}에서는 전역 변수를 쓸수 없습니다." , JyunoErrorCode.NotConstant);
                checkLambdaHoist(v , c , e.Pos);
                if (v.Const)
                    return readConst(v , c , e.Pos);
                BExpr read = new BVar { Symbol = v , Type = v.Type , Pos = e.Pos };
                if (c.Narrowed is not null && c.Narrowed.TryGetValue(new Place(v) , out var narrowed))
                    read = new BConvert { Operand = read , Type = narrowed , Explicit = true , Narrowed = true , Pos = e.Pos };
                if (read.Type.Find() is FuncType ft)
                    return invokeDelegate(read , new List<Expr>() , c , e.Pos);
                if (read.Type.Find() is TypeVar)
                    program.PlainReads.Add((read, c.Unit));
                return read;
            }
            case PropertySymbol p:
                if (c.Constexpr && !p.IsConstant)
                    error(c , e.Pos , $"{constantPlace(c)}에서는 '{p.FullName}'을(를) 쓸수 없습니다." , JyunoErrorCode.NotConstant);
                return new BProperty { Symbol = p , Type = p.Type , Pos = e.Pos };
            case FieldSymbol fs:
            {
                var self = thisRead(c , e.Pos);
                if (self is null || !checkAccess(fs , c , e.Pos))
                    return bad(e);
                var read = narrowMember(field(self , fs , false , e.Pos) , e , c);
                return read.Type.Find() is FuncType ? invokeDelegate(read , new List<Expr>() , c , e.Pos) : read;
            }
            case FunctionSymbol { Owner: not null } method:
            {
                var self = thisRead(c , e.Pos);
                return self is null || !checkAccess(method , c , e.Pos) ? bad(e) : callMethod(self , method , Array.Empty<Expr>() , c , e.Pos , typeArgs: typeArgsOf(e));
            }
            case ScriptPropertySymbol prop:
            {
                var self = thisRead(c , e.Pos);
                if (self is null)
                    return bad(e);
                var read = narrowMember(readProperty(self , prop , Array.Empty<Expr>() , c , e.Pos) , e , c);
                return read.Type.Find() is FuncType ? invokeDelegate(read , new List<Expr>() , c , e.Pos) : read;
            }
            case TypeSymbol { IsTemplate: true } gt:
                return bindGenericNew(gt , typeArgsOf(e) , Array.Empty<Expr>() , c , e.Pos , expected);
            case TypeSymbol t:
                return bindNew(t , Array.Empty<Expr>() , c , e.Pos);
            case FunctionSymbol { TypeParams: not null } gf:
                return callGeneric(gf , new List<Expr>() , typeArgsOf(e) , c , e.Pos);
            case FunctionSymbol f:
                return callScript(f , new List<Expr>() , c , e.Pos , null);
            case LibraryFunctionSymbol lf:
                return callLibrary(lf , new List<Expr>() , c , e.Pos , null);
            case NamespaceSymbol ns:
                error(c , e.Pos , ns.Enum is not null
                    ? $"'{ns.FullName}'은(는) enum이라서 값으로 쓸수 없습니다. '{ns.FullName}.이름'으로 쓰세요."
                    : $"'{ns.FullName}'은(는) 네임스페이스라서 값으로 쓸수 없습니다.");
                return bad(e);
            default:
                error(c , e.Pos , $"'{name}'을(를) 쓸수 없습니다.");
                return bad(e);
        }
    }

    // ---------- 멤버 ----------
    /// <summary>배열에 리스트의 멤버(Add, Count 등)를 쓰면: 타입을 적지 않은 [1, 2]는 배열이라고 알려줌</summary>
    string listHint(JType t , string name)
    {
        if (t.Find() is not ArrayType a)
            return "";
        var asList = new BLiteral { Type = new ListType(a.Element) , Pos = default };
        if (memberType(asList.Type , name) is null && extension(asList , name) is null)
            return "";
        var e = a.Element.Find();
        string shown = (e is TypeVar v ? Unifier.Default(v) : e).Show();
        return $" ('{name}'은(는) 리스트의 멤버입니다. 타입을 적지 않은 [1, 2]는 배열이므로 리스트가 필요하면 'List<{shown}> xs = [1, 2]'처럼 타입을 적으세요)";
    }

    BExpr bindMember(BExpr target , string name , bool nullConditional , Ctx c , SourcePos pos)
    {
        var t = target.Type.Find();
        if (nullConditional)
        {
            var inner = Unifier.Underlying(t);
            if (t is TypeVar { Nullable: true })
                inner = nonNull(target.Type)?.Find() ?? inner;
            var member = memberType(inner , name);
            if (hostMember(inner , name)?.Get is LibraryFunctionSymbol get)
                return readUnlessNull(target , inner , get , c , pos);
            if (member is null)
            {
                if (extension(new BLiteral { Type = inner , Pos = pos } , name) is not null)
                {
                    error(c , pos , $"'?.{name}'처럼 null일수 있는 값에는 멤버 호출을 쓸수 없습니다. null을 먼저 확인하세요." , JyunoErrorCode.NullableValue);
                    return bad(new NameExpr { Name = name , Pos = pos });
                }
                error(c , pos , $"'{inner.Show()}'에는 '{name}'이(가) 없습니다." , JyunoErrorCode.UndefinedName);
                return bad(new NameExpr { Name = name , Pos = pos });
            }
            JType result = Unifier.IsValueType(member) ? new NullableType(member) : member;
            return new BMember { Target = target , Name = name , NullConditional = true , Type = result , Pos = pos };
        }
        if (t is TypeVar)
        {
            error(c , pos , $"타입을 모르는 값에서 '.{name}'을(를) 찾을수 없습니다. 변수나 매개변수에 타입을 적어 주세요." , JyunoErrorCode.CannotInfer);
            return bad(new NameExpr { Name = name , Pos = pos });
        }
        var mt = memberType(t , name);
        if (mt is null)
        {
            var inside = Unifier.Underlying(t);
            bool nullable = t is NullableType;
            var host = hostMember(inside , name);
            bool readable = memberType(inside , name) is not null || host?.Get is not null;
            bool callable = nullable && !readable && extension(new BLiteral { Type = inside , Pos = pos } , name) is not null;
            error(c , pos , host is { Get: null , Set: not null }
                    ? $"'{host.FullName}'은(는) 쓰기만 할수 있습니다."
                : nullable && readable
                    ? $"null일수 있는 값('{t.Show()}')의 멤버는 '?.{name}'로 쓰거나 null을 먼저 확인하세요."
                : callable
                    ? $"null일수 있는 값('{t.Show()}')에는 '.{name}'을(를) 쓸수 없습니다. null을 먼저 확인하세요."
                : $"'{t.Show()}'에는 '{name}'이(가) 없습니다." + listHint(t , name) + hiddenHint(inside , name) ,
                nullable && (readable || callable || host is not null) ? JyunoErrorCode.NullableValue : JyunoErrorCode.UndefinedName);
            return bad(new NameExpr { Name = name , Pos = pos });
        }
        return new BMember { Target = target , Name = name , Type = mt , Pos = pos };
    }

    // ---------- 호스트 객체의 멤버 (JyunoMemberAttribute) ----------

    /// <summary>호스트가 표시한 프로퍼티나 메서드 (없으면 null)</summary>
    Library.HostMember? hostMember(JType type , string name) =>
        type.Find() is ClrType { Closed: true } t ? program.Runtime.Registry.Members.Find(t.Clr , name) : null;

    // C#에는 있는데 표시하지 않은 멤버: 호스트를 만드는 사람이 이유를 알게 함
    static string hiddenHint(JType type , string name) =>
        type.Find() is ClrType t && t.Definition.Assembly != typeof(Runtime).Assembly && t.Definition.Assembly != typeof(object).Assembly
        && t.Definition.GetMember(name , System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).Length > 0
            ? " (C#의 멤버는 [JyunoMember]를 붙인 프로퍼티와 메서드만 보입니다)" : "";

    // x?.Hp: 대상을 한번만 계산하고 null이면 null
    BExpr readUnlessNull(BExpr target , JType inner , LibraryFunctionSymbol get , Ctx c , SourcePos pos)
    {
        Expr pre(BExpr e) => new PreboundExpr { Bound = e , Pos = pos };
        var v = new VariableSymbol { Name = "tmp" , Type = target.Type , Scope = VarScope.Local , Owner = c.Body , Pos = pos , Unit = c.Unit };
        c.Body.Locals.Add(v);
        BVar read() => new() { Symbol = v , Type = v.Type , Pos = pos };
        BExpr value = callLibrary(get , withReceiver(new BConvert { Operand = read() , Type = inner , Explicit = true , Narrowed = true , Pos = pos } , Array.Empty<Expr>()) , c , pos , null);
        if (value.Type.Find() is not NullableType)
            value = new BConvert { Operand = value , Type = new NullableType(value.Type) , Pos = pos };
        Expr none() => new LiteralExpr { Kind = LiteralKind.Null , Text = "null" , Pos = pos };
        var body = bindExpr(new ConditionalExpr {
            Condition = new BinaryExpr { Op = BinaryOp.Ne , Left = pre(read()) , Right = none() , Pos = pos } , WhenTrue = pre(value) , WhenFalse = none() , Pos = pos ,
        } , c);
        return new BLet { Symbol = v , Value = target , Body = body , Type = body.Type , Pos = pos };
    }

    /// <summary>x.Hp = v: 호스트 객체의 프로퍼티에 대입 (쓰는 함수를 부름). 복합 대입은 대상을 한번만 계산</summary>
    BStmt? assignHostMember(AssignStmt a , MemberExpr m , BExpr target , Library.HostMember member , Ctx c)
    {
        Expr pre(BExpr e) => new PreboundExpr { Bound = e , Pos = e.Pos };
        string? problem = member.Call is not null ? $"메서드 '{member.FullName}'에는 대입할수 없습니다."
            : member.Set is null ? $"'{member.FullName}'은(는) 읽기 전용입니다."
            : target.Type.Find() is ClrType { Definition.IsValueType: true } ? $"'{member.FullName}'에는 대입할수 없습니다. (.NET 구조체는 값을 복사해서 받으므로 원래 값이 바뀌지 않음)"
            : a.Op is not null && member.Get is null ? $"'{member.FullName}'은(는) 쓰기만 할수 있어서 복합 대입을 쓸수 없습니다." : null;
        if (problem is not null)
        {
            error(c , a.Pos , problem , JyunoErrorCode.ReadOnly);
            bindExpr(a.Value , c);
            return null;
        }
        var type = paramType(member.Set!.Overloads[0].Parameters[1] , null);
        BStmt? write(BExpr receiver , BExpr value)
        {
            if (Unifier.IsVoid(value.Type))
            {
                error(c , a.Value.Pos , "반환값이 없는 함수의 결과는 대입할수 없습니다." , JyunoErrorCode.TypeMismatch);
                return null;
            }
            value = coerce(value , type , c , a.Value.Pos , "대입할 값");
            return new BExprStmt { Expr = callLibrary(member.Set! , new[] { pre(receiver) , pre(value) } , c , a.Pos , null) , Line = a.Pos.Line };
        }
        if (a.Op is not BinaryOp op)
            return write(target , bindExpr(a.Value , c , expected: type));
        var v = new VariableSymbol { Name = "tmp" , Type = target.Type , Scope = VarScope.Local , Owner = c.Body , Pos = target.Pos , Unit = c.Unit };
        c.Body.Locals.Add(v);
        BVar read() => new() { Symbol = v , Type = v.Type , Pos = target.Pos };
        var block = new BBlock { Line = a.Pos.Line };
        block.Statements.Add(new BAssign { Target = read() , Value = target , Line = a.Pos.Line });
        var current = callLibrary(member.Get! , new[] { pre(read()) } , c , m.Pos , null);
        var right = bindExpr(a.Value , c);
        var value = op == BinaryOp.Coalesce ? bindCoalesce(current , right , c , a.Pos) : binaryOp(op , current , right , c , a.Pos);
        if (write(read() , compoundResult(op , value , right , current.Type , c , a.Pos)) is not BStmt set)
            return null;
        block.Statements.Add(set);
        return block;
    }

    /// <summary>라이브러리 타입의 인덱서 (<see cref="Library.JyunoIndexerAttribute"/>, 없으면 null)</summary>
    LibraryFunctionSymbol? indexer(BExpr target , bool set) => registered(target.Type , set ? program.Runtime.Registry.Setters : program.Runtime.Registry.Getters);

    /// <summary>값의 타입(과 부모 타입)에 묶인 함수 (인덱서, for)</summary>
    static LibraryFunctionSymbol? registered(JType type , Dictionary<Type , LibraryFunctionSymbol> table)
    {
        var t = type.Find();
        if (table.Count == 0 || t is not ClrType)
            return null;
        LibraryFunctionSymbol? result = null;
        foreach (var key in extensionKeys(t))
        {
            if (!table.TryGetValue(key , out var sym))
                continue;
            result ??= new LibraryFunctionSymbol { Name = sym.Name , FullName = sym.FullName };
            foreach (var o in sym.Overloads)
                if (!result.Overloads.Any(e => e.Method == o.Method))
                    result.Overloads.Add(o);
        }
        return result;
    }

    // 스크립트에서 읽을수 있는 멤버 (그 밖의 .NET 멤버는 막음)
    static JType? memberType(JType t , string name) => (t.Find(), name) switch {
        (PrimType { Kind: Prim.String }, "Length") => PrimType.Int,
        (ArrayType, "Length") => PrimType.Int,
        (ListType, "Count") => PrimType.Int,
        (NullableType n, "HasValue") when Unifier.IsValueType(n.Inner) => PrimType.Bool,
        (NullableType n, "Value") when Unifier.IsValueType(n.Inner) => n.Inner,
        (ErrorType, "Message") => PrimType.String,
        (ErrorType, "Value") => new NullableType(PrimType.Object),
        (ErrorType, "Line") => PrimType.Int,
        (ErrorType, "Code") => PrimType.String,
        _ => null
    };

    BExpr bindIndexValue(Expr index , Ctx c , string what = "인덱스")
    {
        if (index is RangeExpr or FromEndExpr or SpreadExpr)
        {
            error(c , index.Pos , index is SpreadExpr ? $"{what} 자리에는 '...'를 쓸수 없습니다." : $"{what} 자리에는 범위나 '^'를 쓸수 없습니다.");
            bindIndexItem(index , c);
            return new BError { Type = PrimType.Int , Pos = index.Pos };
        }
        var idx = bindExpr(index , c);
        if (withoutNull(idx.Type.Find()) is JType some && (Unifier.IsIntegral(some) || some is TypeVar { Kind: VarKind.IntLit or VarKind.Integral }))
            idx = assumeNonNull(idx , null , c , index.Pos , what) ?? idx;
        var t = idx.Type.Find();
        if (t is TypeVar v)
        {
            if (!Unifier.Unify(v , PrimType.Int))
                error(c , index.Pos , $"{what}는 정수여야 합니다." , JyunoErrorCode.TypeMismatch);
            return idx;
        }
        if (!Unifier.IsIntegral(t))
        {
            if (idx is not BError)
                error(c , index.Pos , $"{what}는 정수여야 합니다. ('{t.Show()}')" , JyunoErrorCode.TypeMismatch);
            return idx;
        }
        return new BConvert { Operand = idx , Type = PrimType.Int , Kind = ConvKind.ToInt32Checked , Explicit = true , Pos = index.Pos };
    }

    // ---------- 변환 ----------

    /// <summary>
    /// 값을 <paramref name="target"/> 타입이 필요한 곳에 넣음. 정해지지 않은 쪽은 상대 타입을 따르고(합치기),
    /// 둘 다 정해졌으면 C#의 암시적 변환과 C 계열의 넓은 숫자 변환(<see cref="arithmetic"/>)을 허용합니다.
    /// </summary>
    BExpr coerce(BExpr value , JType target , Ctx c , SourcePos pos , string what)
    {
        var t = target.Find();
        if (Unifier.AcceptsNull(t))
            value = unnarrow(value);
        var s = value.Type.Find();
        if (value is BError)
            return value;
        if (ReferenceEquals(s , t))
            return value;
        if (Unifier.IsVoid(s))
        {
            error(c , pos , $"{what}: 반환값이 없는 함수의 결과는 값으로 쓸수 없습니다." , JyunoErrorCode.TypeMismatch);
            return value;
        }
        if (t is PrimType { Kind: Prim.Object })
            return new BConvert { Operand = value , Type = t , Pos = pos };
        if (t is TypeVar tv)
        {
            if (s is not TypeVar && tv.Nullable && !Unifier.AcceptsNull(s))
            {
                // null이 들어온 변수에 null이 아닌 값: T?
                var kind = tv.Kind;
                tv.Nullable = false;
                tv.Kind = VarKind.Any;
                if (Unifier.KindAccepts(new TypeVar(kind) , s) && Unifier.Unify(tv , new NullableType(s)))
                    return new BConvert { Operand = value , Type = target , Pos = pos };
                tv.Nullable = true;
                tv.Kind = kind;
            }
            if (Unifier.Unify(tv , s))
                return value;
            // 숫자 연산에 쓰인 값 자리에 bool이나 다른 숫자: bool은 int로(관대), 그래도 안 맞으면 기본 타입으로 정하고 변환
            if (Unifier.NumericVar(tv) && s is PrimType ps && (Unifier.NumberLike(ps) || ps.Kind == Prim.Bool && lenient))
            {
                var asNumber = ps.Kind == Prim.Bool ? boolToInt(value , pos) : value;
                if (Unifier.Unify(tv , asNumber.Type))
                    return asNumber;
                if (lenient)
                {
                    if (arithmetic(asNumber , Unifier.Resolve(tv) , c , pos) is BExpr converted)
                        return converted;
                }
                else if (implicitConversion(s , Unifier.Default(tv)))
                    return new BConvert { Operand = value , Type = Unifier.Resolve(tv) , Pos = pos };
                else
                {
                    // 아직 정해지지 않은 숫자 자리 (정해지면 기본 타입): 정해진 타입으로 같은 안내 ('(long)x처럼 형변환하세요')
                    var settled = Unifier.Resolve(tv);
                    error(c , pos , $"{what}: '{s.Show()}'을(를) '{settled.Show()}'(으)로 바꿀수 없습니다." + (Unifier.Explicit(s , settled) ? $" ({settled.Show()})x 처럼 형변환하세요." + conversionHint() : "") , JyunoErrorCode.TypeMismatch);
                    return value;
                }
            }
            // 숫자 자리(auto n = 1)에 null일수 있는 숫자
            if (Unifier.NumericVar(tv) && numberish(Unifier.Underlying(s)) && assumeNonNull(value , null , c , pos , what) is BExpr number)
                return coerce(number , target , c , pos , what);
            error(c , pos , $"{what}의 타입 '{s.Show()}'이(가) '{t.Show()}'와(과) 맞지 않습니다." , JyunoErrorCode.TypeMismatch);
            return value;
        }
        if (s is TypeVar sv)
        {
            if (t is NullableType nt && !sv.Nullable)
            {
                if (!Unifier.Unify(sv , nt.Inner))
                {
                    if (numericConstant(value , sv , t , c , pos) is BExpr converted)
                        return converted;
                    error(c , pos , $"{what}: '{sv.Show()}' 값을 '{t.Show()}'에 넣을수 없습니다." , JyunoErrorCode.TypeMismatch);
                }
                return new BConvert { Operand = value , Type = t , Pos = pos };
            }
            if (t is NullableType nn && sv.Nullable && sv.Kind != VarKind.Any && nn.Inner.Find() is TypeVar)
            {
                // null과 상수가 섞인 값 (c ? 1 : null)을 아직 모르는 T?에: T는 그 상수의 종류
                var kind = sv.Kind;
                sv.Nullable = false;
                sv.Kind = VarKind.Any;
                var inner = new TypeVar(kind);
                if (Unifier.Unify(inner , nn.Inner) && Unifier.Unify(sv , new NullableType(inner)))
                    return value;
                sv.Nullable = true;
                sv.Kind = kind;
            }
            if (!Unifier.Unify(sv , t))
            {
                if (numericConstant(value , sv , t , c , pos) is BExpr converted)
                    return converted;
                if (assumeNonNull(value , t , c , pos , what) is BExpr some)
                    return coerce(some , t , c , pos , what);
                if (sv.Nullable && !Unifier.AcceptsNull(t))
                    error(c , pos , $"{what}: null을 '{t.Show()}'에 넣을수 없습니다. null을 넣으려면 '{t.Show()}?'로 선언하세요." , JyunoErrorCode.TypeMismatch);
                else if (sv.Kind == VarKind.RealLit && t is PrimType { IsIntegral: true })
                    error(c , pos , $"{what}: 실수를 '{t.Show()}'에 넣을수 없습니다. ({t.Show()})x 처럼 형변환하세요." , JyunoErrorCode.TypeMismatch);
                else
                    error(c , pos , $"{what}: '{sv.Show()}' 값을 '{t.Show()}'에 넣을수 없습니다." , JyunoErrorCode.TypeMismatch);
            }
            return value;
        }
        // 둘 다 정해진 타입
        if (Unifier.SameType(s , t))
            return value;
        if (s is FuncType && Unifier.Underlying(t) is FuncType ft)
        {
            if (!Unifier.Unify(s , ft))
                error(c , pos , $"{what}: 함수 타입 '{s.Show()}'이(가) '{t.Show()}'와(과) 맞지 않습니다." , JyunoErrorCode.TypeMismatch);
            return t is FuncType ? value : new BConvert { Operand = value , Type = t , Pos = pos };
        }
        if (implicitConversion(s , t))
            return new BConvert { Operand = value , Type = t , Pos = pos };
        // List<var> 같은 구조 안의 변수
        if (Unifier.Unify(s , t))
            return value;
        if (lenient && arithmetic(value , t , c , pos) is BExpr loose)
            return loose;
        if (assumeNonNull(value , t , c , pos , what) is BExpr assumed)
            return coerce(assumed , t , c , pos , what);
        string hint = s is NullableType { Inner: var inside } && t is not NullableType && implicitConversion(inside , t)
            ? $" null일수 있는 값입니다. {nullHint}" + strictHint
            : Unifier.UserOf(t) is TypeSymbol ut && (Unifier.UserOf(s) is { IsStruct: false } || Unifier.IsObject(Unifier.Underlying(s))) && !ut.IsStruct
                ? $" 'x -> {ut.Name}'로 바꾸세요. (실패하면 null)"
            : Unifier.Explicit(s , t) && Unifier.UserOf(t) is null ? $" ({t.Show()})x 처럼 형변환하세요." + conversionHint()
            : Unifier.Underlying(t) is PrimType { Kind: Prim.Bool } && Unifier.Arithmetic(s , t) ? " 'x != 0'처럼 비교하세요." + conversionHint()
            : Unifier.Arithmetic(s , t) ? conversionHint() : "";
        error(c , pos , $"{what}: '{s.Show()}'을(를) '{t.Show()}'(으)로 바꿀수 없습니다.{hint}" , JyunoErrorCode.TypeMismatch);
        return value;
    }

    const string nullHint = "null을 먼저 확인하거나 'x ?? 기본값', null이 아닌 것이 확실하면 'x!'로 쓰세요.";
    string strictHint => strict ? " (형변환 옵션이 엄격이라 자동으로 바뀌지 않습니다)" : "";

    /// <summary>
    /// null일수 있는 값(<c>T?</c>)을 null이 아닌 타입이 필요한 곳에 넣음: 엄격은 안 됨(null을 돌려주고 부른 쪽이 오류),
    /// 기본은 경고하고 바꿈, 관대는 그냥 바꿈. 바꾼 값은 <c>x!</c>와 같으므로 실행할 때 정말 null이면 그 자리에서 오류입니다.
    /// 안쪽 타입도 <paramref name="target"/>에 맞지 않거나 null일수 없는 값이면 null (<paramref name="target"/>이 null이면 안쪽 타입 그대로)
    /// </summary>
    BExpr? assumeNonNull(BExpr value , JType? target , Ctx c , SourcePos pos , string what)
    {
        var s = value.Type.Find();
        var t = target?.Find();
        if (strict || value is BError || t is not null && Unifier.AcceptsNull(t))
            return null;
        string shown = s.Show();
        JType inner;
        if (s is NullableType n)
        {
            inner = n.Inner;
            if (t is not null && !(inner.Find() is TypeVar v ? Unifier.KindAccepts(v , t)
                : Unifier.SameType(inner , t) || implicitConversion(inner , t) || structurallyCompatible(inner , t) || lenient && Unifier.Arithmetic(inner , t)))
                return null;
        }
        // null과 상수가 섞인 값 (c ? 1 : null). null뿐인 값은 언제나 오류이므로 바꾸지 않음
        else if (s is TypeVar { Nullable: true , Kind: not VarKind.Any } && nonNull(s) is JType number)
        {
            inner = number;
            shown = (t ?? number).Show() + "?";
        }
        else
            return null;
        if (!lenient)
            warning(c , pos , $"{what}: null일수 있는 '{shown}' 값을 '{(t ?? inner).Show()}'(으)로 바꿉니다. null이면 실행 중에 오류가 납니다. {nullHint}" , JyunoErrorCode.PossibleNull);
        return new BConvert { Operand = value , Type = inner , Kind = ConvKind.NonNull , Pos = pos };
    }

    // ---------- 형변환 옵션 (Runtime.Conversion) ----------

    /// <summary>관대: C 계열의 넓은 변환 (좁히기, 숫자와 bool)</summary>
    bool lenient => program.Conversion == ConversionMode.Lenient;
    /// <summary>엄격: 타입이 다른 숫자끼리는 형변환을 적어야 함</summary>
    bool strict => program.Conversion == ConversionMode.Strict;

    /// <summary>오류 메시지 끝에 붙이는 형변환 옵션 안내</summary>
    string conversionHint() => program.Conversion switch {
        ConversionMode.Strict => " (형변환 옵션이 엄격이라 타입이 다른 숫자는 형변환을 적어야 합니다)",
        ConversionMode.Widening => " (기본 형변환 옵션은 넓어지는 변환만 자동입니다)",
        _ => ""
    };

    /// <summary>
    /// 둘 다 정해진 타입 사이의 암묵적 변환: C#의 암시적 변환 (자식 → 부모, T → T?, 값 → object, 넓어지는 숫자 변환).
    /// 엄격이면 숫자와 char 사이의 변환은 빼고 (같은 숫자 타입의 T → T?는 됨)
    /// </summary>
    bool implicitConversion(JType from , JType to)
    {
        if (!Unifier.Implicit(from , to))
            return false;
        return !strict || !numericChange(from , to);
    }

    /// <summary>숫자(char 포함) 타입이 다른 숫자 타입으로 바뀌는지 (null 가능 타입은 안쪽으로)</summary>
    static bool numericChange(JType from , JType to) =>
        Unifier.Underlying(from) is PrimType a && Unifier.Underlying(to) is PrimType b && a != b && Unifier.NumberLike(a) && Unifier.NumberLike(b);

    /// <summary>
    /// 숫자 연산의 승격(<see cref="Unifier.Promote"/>)이 형변환 옵션에서 되는지: 관대는 모두, 기본은 두 값이 결과 타입으로 넓어질 때만 (C#),
    /// 엄격은 두 값이 같은 타입일 때만
    /// </summary>
    bool promotable(PrimType a , PrimType b , PrimType result) => program.Conversion switch {
        ConversionMode.Lenient => true,
        ConversionMode.Widening => Unifier.ImplicitNumeric(a.Kind , result.Kind) && Unifier.ImplicitNumeric(b.Kind , result.Kind),
        _ => a == b
    };

    /// <summary>승격할수 없는 두 숫자 타입의 연산 오류 메시지의 안내</summary>
    string promoteHint(PrimType a , PrimType b) =>
        strict ? " 두 값의 타입이 같아야 합니다. 한쪽을 형변환하세요." + conversionHint()
        : (a.Kind == Prim.ULong || b.Kind == Prim.ULong) && (a.Kind is Prim.SByte or Prim.Short or Prim.Int or Prim.Long || b.Kind is Prim.SByte or Prim.Short or Prim.Int or Prim.Long)
            ? " (ulong과 부호 있는 정수는 섞을수 없습니다. 형변환하세요)" + conversionHint()
        : " 한쪽을 형변환하세요." + conversionHint();

    // ---------- C 계열의 넓은 변환 ----------

    /// <summary>숫자 (char, 숫자 상수 포함. null 가능은 아님)</summary>
    static bool numberish(JType t) => t.Find() is PrimType p ? Unifier.NumberLike(p) : Unifier.NumericVar(t);

    static BLiteral intLiteral(int v , JType type , SourcePos pos) =>
        new() { Value = new BigInteger(v) , Kind = LiteralKind.Integer , Type = type , Pos = pos };

    /// <summary>bool을 int로 (true는 1, false는 0)</summary>
    static BExpr boolToInt(BExpr value , SourcePos pos) => new BConditional {
        Condition = value , WhenTrue = intLiteral(1 , PrimType.Int , pos) , WhenFalse = intLiteral(0 , PrimType.Int , pos) ,
        Type = PrimType.Int , Pos = pos
    };

    /// <summary>
    /// C 계열의 넓은 암묵적 변환 (<see cref="Unifier.Arithmetic"/>): 숫자와 char끼리는 명시적 변환처럼 (좁아지면 잘림),
    /// 숫자 → bool은 <c>x != 0</c>, bool → 숫자는 <c>x ? 1 : 0</c>. 안 되면 null
    /// </summary>
    BExpr? arithmetic(BExpr value , JType target , Ctx c , SourcePos pos)
    {
        var s = value.Type.Find();
        var t = target.Find();
        if (!Unifier.Arithmetic(s , t))
            return null;
        var si = (PrimType)Unifier.Underlying(s);
        var ti = (PrimType)Unifier.Underlying(t);
        if (Unifier.NumberLike(si) && Unifier.NumberLike(ti))
            return numberConvert(value , s , t , pos);
        BExpr r;
        if (si.Kind == Prim.Bool)
        {
            r = boolToInt(value , pos);
            if (ti.Kind != Prim.Int)
                r = numberConvert(r , PrimType.Int , ti , pos);
        }
        else
        {
            // 0이 아니면 true (실수의 NaN도 true)
            var zero = intLiteral(0 , si.IsNumeric ? si : PrimType.Int , pos);
            r = binaryOp(BinaryOp.Ne , value , zero , c , pos);
        }
        return ReferenceEquals(ti , t) ? r : new BConvert { Operand = r , Type = t , Pos = pos };
    }

    /// <summary>숫자와 char 사이의 명시적 변환 (char와 bigint 사이는 int를 거침)</summary>
    static BExpr numberConvert(BExpr value , JType from , JType to , SourcePos pos)
    {
        var fp = (PrimType)Unifier.Underlying(from);
        var tp = (PrimType)Unifier.Underlying(to);
        if (fp.Kind == Prim.Char && tp.IsBigInt || fp.IsBigInt && tp.Kind == Prim.Char)
            value = new BConvert { Operand = value , Type = from is NullableType ? new NullableType(PrimType.Int) : PrimType.Int , Explicit = true , Pos = pos };
        return new BConvert { Operand = value , Type = to , Explicit = true , Pos = pos };
    }

    /// <summary>
    /// 정해지지 않은 숫자 상수나 값이 그 타입이 될수 없는 곳에 (int x = 1.5, bool b = 1, char c = 65):
    /// 기본 타입(long/double)으로 정하고 C처럼 변환. 안 되면 null
    /// </summary>
    BExpr? numericConstant(BExpr value , TypeVar v , JType target , Ctx c , SourcePos pos)
    {
        if (!Unifier.NumericVar(v))
            return null;
        if (!lenient)
        {
            // 기본: 기본 타입에서 넓어지는 변환만 (엄격은 숫자 변환 없음)
            if (!implicitConversion(Unifier.Default(v) , target))
                return null;
            Unifier.Resolve(v);
            return new BConvert { Operand = value , Type = target , Pos = pos };
        }
        if (!Unifier.Arithmetic(Unifier.Default(v) , target))
            return null;
        Unifier.Resolve(v);
        return arithmetic(value , target , c , pos);
    }

    // 조건 연산자의 두 값의 타입 (switch의 케이스들의 값도)
    /// <param name="expected">받는 자리의 타입. 두 값의 공통 타입이 없으면 둘 다 이 타입으로 바꿈 (X x = c ? A : B)</param>
    JType commonType(BExpr a , BExpr b , Ctx c , SourcePos pos , out BExpr ca , out BExpr cb , string what = "조건 연산자" , JType? expected = null)
    {
        var ta = a.Type.Find();
        var tb = b.Type.Find();
        // C처럼 숫자와 섞인 bool은 int (c ? true : 2, 관대)
        if (lenient && ta is PrimType { Kind: Prim.Bool } && numberish(tb))
            (a, ta) = (boolToInt(a , a.Pos), PrimType.Int);
        else if (lenient && tb is PrimType { Kind: Prim.Bool } && numberish(ta))
            (b, tb) = (boolToInt(b , b.Pos), PrimType.Int);
        ca = a;
        cb = b;
        if (ta is TypeVar || tb is TypeVar)
        {
            // 한쪽이 null이면 다른쪽의 null 가능 타입 (c ? null : 1 처럼 int면 int?, string이면 string?)
            if (ta is TypeVar { Nullable: true } && tb is not TypeVar)
                return withNull(b , tb , a , out cb , out ca);
            if (tb is TypeVar { Nullable: true } && ta is not TypeVar)
                return withNull(a , ta , b , out ca , out cb);
            // 상대 타입이 될수 없는 숫자 상수 (c ? n : 1.5): 기본 타입으로 정하고 아래에서 승격
            if (ta is TypeVar va && tb is PrimType pb && Unifier.NumberLike(pb) && Unifier.NumericVar(va) && !Unifier.KindAccepts(va , pb))
                ta = settle(va , pb);
            else if (tb is TypeVar vb && ta is PrimType pa && Unifier.NumberLike(pa) && Unifier.NumericVar(vb) && !Unifier.KindAccepts(vb , pa))
                tb = settle(vb , pa);
            else
            {
                cb = coerce(b , ta , c , pos , $"{what}의 값");
                return ta;
            }
        }
        if (Unifier.SameType(ta , tb))
            return ta;
        if (implicitConversion(tb , ta))
        {
            cb = coerce(b , ta , c , pos , $"{what}의 값");
            return ta;
        }
        if (implicitConversion(ta , tb))
        {
            ca = coerce(a , tb , c , pos , $"{what}의 값");
            return tb;
        }
        // 숫자끼리는 C처럼 승격 (c ? 1UL : -1L 은 ulong, 관대)
        if (lenient && Unifier.Underlying(ta) is PrimType ua && Unifier.Underlying(tb) is PrimType ub && Unifier.Promote(ua , ub) is PrimType common)
        {
            JType ct = ta is NullableType || tb is NullableType ? new NullableType(common) : common;
            ca = coerce(a , ct , c , pos , $"{what}의 값");
            cb = coerce(b , ct , c , pos , $"{what}의 값");
            return ct;
        }
        if (sharedType(ta , tb , expected) is JType shared)
        {
            ca = coerce(a , shared , c , pos , $"{what}의 값");
            cb = coerce(b , shared , c , pos , $"{what}의 값");
            return shared;
        }
        error(c , pos , $"{what}의 두 값의 타입 '{ta.Show()}'와(과) '{tb.Show()}'이(가) 맞지 않습니다."
            + (Unifier.Underlying(ta) is PrimType pa2 && Unifier.Underlying(tb) is PrimType pb2 && Unifier.Promote(pa2 , pb2) is not null ? promoteHint(pa2 , pb2) : "") , JyunoErrorCode.TypeMismatch);
        return ta;

        JType withNull(BExpr value , JType type , BExpr nul , out BExpr cvalue , out BExpr cnull)
        {
            var common = Unifier.AcceptsNull(type) ? type : new NullableType(type);
            cvalue = coerce(value , common , c , pos , $"{what}의 값");
            cnull = coerce(nul , common , c , pos , $"{what}의 값");
            return common;
        }
    }

    /// <summary>
    /// 서로 바꿀수 없는 두 타입을 함께 담는 타입: 받는 자리의 타입이 둘 다 받으면 그 타입, 아니면 두 클래스의 가장 가까운 부모 클래스,
    /// 부모가 없으면 둘 다 구현하는 인터페이스 (가장 자식인 것이 하나일 때). 없으면 null
    /// </summary>
    JType? sharedType(JType a , JType b , JType? expected)
    {
        if (expected?.Find() is JType t and not TypeVar && !Unifier.IsVoid(t) && implicitConversion(a , t) && implicitConversion(b , t))
            return t;
        if (Unifier.UserOf(a) is not { IsStruct: false } ua || Unifier.UserOf(b) is not { IsStruct: false } ub)
            return null;
        ensureResolved(ua);
        ensureResolved(ub);
        TypeSymbol? found = ua.IsClass && ub.IsClass ? ua.Base : null;
        while (found is not null && !ub.IsA(found))
            found = found.Base;
        if (found is null)
        {
            var both = ua.AllInterfaces.Where(ub.AllInterfaces.Contains).ToList();
            var nearest = both.Where(i => !both.Any(o => o != i && o.IsA(i))).ToList();
            if (nearest.Count != 1)
                return null;
            found = nearest[0];
        }
        return a is NullableType || b is NullableType ? new NullableType(found.Type) : found.Type;
    }
}
