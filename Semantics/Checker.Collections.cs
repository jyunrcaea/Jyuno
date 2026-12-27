using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using Jyuno.Library;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

// 컬렉션 식 [1, ...xs], 배열 만들기 T[n] / T[a, b], 인덱스의 범위 xs[1..^2]와 끝에서 센 인덱스 xs[^1]
sealed partial class Checker
{
    /// <summary>아직 리스트인지 배열인지 정해지지 않은 컬렉션 식이면 배열로 정함 (멤버, 인덱스, for처럼 종류가 필요한 곳)</summary>
    static void settle(JType t)
    {
        if (t.Find() is TypeVar { Kind: VarKind.Collection } v)
            Unifier.Unify(v , new ArrayType(v.Element!));
    }

    // ---------- 컬렉션 식 ----------

    /// <summary>
    /// <c>[1, 2, ...xs]</c>: 받는 자리의 타입이 리스트면 리스트, 배열이면 배열, HashSet이면 HashSet.
    /// 정해주는 곳이 없으면 리스트와 배열 모두 될수 있는 타입이고, 끝까지 정해지지 않으면 배열
    /// </summary>
    /// <param name="fixedElement">배열 만들기 <c>char[26, 'b']</c>의 원소 타입 (원소를 그 타입으로 바꿈)</param>
    BExpr bindCollection(IReadOnlyList<Expr> items , Ctx c , JType? expected , SourcePos pos , JType? fixedElement = null)
    {
        var exp = expected?.Find();
        if (exp is NullableType en)
            exp = en.Inner.Find();
        if (fixedElement is null && exp is ClrType ct)
        {
            // Dictionary<K, V> d = [] (빈 Dictionary), HashSet<T> s = [1, 2]
            if (ct.Definition == typeof(Dictionary<,>) && items.Count == 0)
                return bindDict(new DictExpr { Keys = Array.Empty<Expr>() , Values = Array.Empty<Expr>() , Pos = pos } , c , exp);
            if (ct.Definition == typeof(HashSet<>))
            {
                var list = bindCollection(items , c , new ListType(ct.Args[0]) , pos);
                return callNamed("Jyuno.List" , "ToHashSet" , new[] { list } , c , pos , exp);
            }
        }
        JType element, type;
        if (fixedElement is not null)
        {
            element = fixedElement;
            type = new ArrayType(element);
        }
        else if (exp is ListType l)
        {
            element = l.Element;
            type = new ListType(element);
        }
        else if (exp is ArrayType a)
        {
            element = a.Element;
            type = new ArrayType(element);
        }
        else
        {
            element = new TypeVar();
            type = new TypeVar(VarKind.Collection) { Element = element };
        }
        var node = new BList { Element = element , Type = type , Pos = pos };
        var spread = new bool[items.Count];
        bool any = false;
        for (int i = 0 ; i < items.Count ; i++)
        {
            var item = items[i];
            if (item is SpreadExpr sp)
            {
                node.Items.Add(bindSpread(sp , element , c));
                spread[i] = any = true;
                continue;
            }
            var known = element.Find();
            var x = bindExpr(item , c , expected: known is TypeVar ? null : known);
            node.Items.Add(fixedElement is not null ? convertElement(x , element , c , item.Pos) : coerce(x , element , c , item.Pos , "컬렉션의 원소"));
        }
        if (any)
            node.Spread = spread;
        return node;
    }

    /// <summary><c>...xs</c>: 리스트, 배열, 문자열과 for로 도는 라이브러리 컬렉션 (HashSet 등은 리스트로 꺼냄)</summary>
    BExpr bindSpread(SpreadExpr sp , JType element , Ctx c)
    {
        var x = bindExpr(sp.Operand , c);
        if (x is BError)
            return x;
        settle(x.Type);
        var t = x.Type.Find();
        if (t is ClrType && registered(t , program.Runtime.Registry.ForEach) is LibraryFunctionSymbol each)
        {
            x = callLibrary(each , new Expr[] { new PreboundExpr { Bound = x , Pos = x.Pos } } , c , sp.Pos , null);
            t = x.Type.Find();
        }
        JType? inner = t switch {
            ListType l => l.Element,
            ArrayType a => a.Element,
            PrimType { Kind: Prim.String } => PrimType.Char,
            _ => null
        };
        if (inner is null)
        {
            error(c , sp.Pos , t is TypeVar
                ? "타입을 모르는 값은 펼칠수 없습니다. 타입을 적어 주세요."
                : $"'{t.Show()}'은(는) 펼칠수 없습니다. ('...' 뒤에는 리스트, 배열, 문자열, 컬렉션)" , JyunoErrorCode.CannotInfer);
            return new BError { Type = new TypeVar() , Pos = sp.Pos };
        }
        if (!Unifier.Unify(element , inner))
            error(c , sp.Pos , $"펼친 값의 원소 타입 '{inner.Find().Show()}'이(가) 컬렉션의 원소 타입 '{element.Find().Show()}'와(과) 맞지 않습니다." , JyunoErrorCode.TypeMismatch);
        return x;
    }

    /// <summary>
    /// 타입을 적은 배열 <c>char[26, 'b', 'c']</c>의 원소: 암시적 변환이 되면 그대로, 정수 상수는 범위 안이면 원소 타입(char 포함)으로 바꿈
    /// </summary>
    BExpr convertElement(BExpr x , JType element , Ctx c , SourcePos pos)
    {
        var t = element.Find();
        var s = x.Type.Find();
        if (x is BLiteral { Kind: LiteralKind.Integer , Value: BigInteger value } && t is PrimType { Kind: Prim.Char }
            && (s is TypeVar { Kind: VarKind.IntLit } || s is PrimType { IsIntegral: true }))
        {
            if (value < char.MinValue || value > char.MaxValue)
            {
                error(c , pos , $"정수 상수 {value}은(는) char의 범위(0~65535)를 벗어납니다.");
                return x;
            }
            if (s is TypeVar)
                Unifier.Unify(s , PrimType.Int);
            return new BConvert { Operand = x , Type = PrimType.Char , Explicit = true , Pos = pos };
        }
        return coerce(x , element , c , pos , "배열의 원소");
    }

    // ---------- 배열 만들기 ----------

    /// <summary>
    /// <c>T[n]</c> (원소 하나이고 스프레드가 아니면 길이)와 <c>T[a, b, ...xs]</c> (원소를 T로 바꾼 배열)
    /// </summary>
    BExpr bindArrayCreation(JType element , IReadOnlyList<Expr> items , Ctx c , SourcePos pos)
    {
        if (Unifier.IsVoid(element))
        {
            error(c , pos , "void의 배열은 만들수 없습니다.");
            return new BError { Type = new TypeVar() , Pos = pos };
        }
        if (items.Count == 1 && items[0] is not (SpreadExpr or RangeExpr))
        {
            var length = bindIndexValue(items[0] , c , "배열의 길이");
            var arrayType = new ArrayType(element);
            BExpr call;
            if (zeroDefault(element))
                call = callHidden(typeof(ArrayLibrary) , nameof(ArrayLibrary.ZeroCreate) , new[] { length } , c , pos , arrayType);
            else
            {
                // 원소마다 처음 값 (빈 문자열, 새 리스트, 필드가 처음 값인 새 구조체)
                var fill = new LambdaExpr {
                    Params = new[] { new Param { Name = "$i" , Pos = pos } } ,
                    Body = new BlockStmt { Statements = new Stmt[] { new ExprStmt { Expr = new PreboundExpr { Bound = new BDefault { Type = element , Pos = pos } , Pos = pos } , Pos = pos } } , Pos = pos , End = pos } ,
                    Pos = pos
                };
                var lambda = bindLambda(fill , c , new FuncType(new JType[] { PrimType.Int } , element));
                call = callHidden(typeof(ArrayLibrary) , nameof(ArrayLibrary.Init) , new[] { length , lambda } , c , pos , arrayType);
            }
            if (!Unifier.Unify(call.Type , arrayType))
                error(c , pos , $"'{element.Find().Show()}[]'을(를) 만들수 없습니다.");
            return call;
        }
        foreach (var item in items)
            if (item is RangeExpr)
            {
                error(c , item.Pos , "범위(a..b)는 인덱스 자리에만 씁니다.");
                return new BError { Type = new TypeVar() , Pos = pos };
            }
        return bindCollection(items , c , null , pos , fixedElement: element);
    }

    /// <summary>.NET의 default가 Jyuno의 처음 값과 같은 타입 (숫자, char, bool, null 가능, 클래스, 함수 등)</summary>
    static bool zeroDefault(JType t) => t.Find() switch {
        PrimType p => p.Kind != Prim.String,
        NullableType or FuncType or ErrorType => true,
        UserType u => !u.Symbol.IsStruct,
        ClrType ct => ct.Definition == typeof(DateTime) || ct.Definition == typeof(TimeSpan),
        _ => false
    };

    /// <summary><c>Vec2[3]</c>처럼 대괄호 앞의 이름이 타입이면 그 타입 (변수 등이면 null)</summary>
    JType? typeTarget(Expr e , Ctx c)
    {
        var parts = nameParts(e);
        if (parts is null)
            return null;
        if (parts.Count == 1)
        {
            var sym = lookup(parts[0] , c , e is NameExpr { Global: true } , e.Pos , quiet: true);
            if (sym is TypeSymbol ts)
                return ts.Type;
            if (sym is NamespaceSymbol { Enum: not null })
                return resolveType(new TypeSyntax { Name = parts[0] , Pos = e.Pos } , c.Unit , c.Namespace);
            if (sym is not null)
                return null;
            if (program.Runtime.Registry.Names.TryGetValue(parts[0] , out var lib) && !lib.IsGenericTypeDefinition)
                return resolveType(new TypeSyntax { Name = parts[0] , Pos = e.Pos } , c.Unit , c.Namespace);
            return null;
        }
        if (leftmostName((MemberExpr)e) is NameExpr head && lookup(head.Name , c , head.Global , head.Pos , quiet: true) is not (NamespaceSymbol or null))
            return null;
        return findSymbol(parts , c.Unit , c.Namespace) switch {
            TypeSymbol t => t.Type,
            NamespaceSymbol { Enum: not null } => resolveType(new TypeSyntax { Name = string.Join("." , parts) , Pos = e.Pos } , c.Unit , c.Namespace),
            _ => null
        };
    }

    // ---------- 인덱스 ----------

    BExpr bindIndex(IndexExpr ix , Ctx c , JType? expected)
    {
        if (typeTarget(ix.Target , c) is JType elementType)
            return bindArrayCreation(elementType , ix.Items , c , ix.Pos);
        var target = bindExpr(ix.Target , c);
        if (target is not BError)
        {
            settle(target.Type);
            // 클래스와 구조체의 인덱서: get 메서드
            if (Unifier.UserOf(target.Type) is TypeSymbol ut)
                return bindUserIndex(target , ut , ix , c);
        }
        if (!singleIndex(ix , c))
            return bad(ix);
        var item = ix.Index;
        if (target is BError)
        {
            bindIndexItem(item , c);
            return target;
        }
        settle(target.Type);
        var t = target.Type.Find();
        // 라이브러리 타입의 인덱서 (Dictionary의 d[k] 등): 읽는 함수 호출
        if (t is ClrType && indexer(target , set: false) is LibraryFunctionSymbol getter)
        {
            if (item is RangeExpr or FromEndExpr)
            {
                error(c , item.Pos , $"'{t.Show()}'에는 범위나 끝에서 센 인덱스(^)를 쓸수 없습니다.");
                return bad(ix);
            }
            return callLibrary(getter , new Expr[] { new PreboundExpr { Bound = target , Pos = target.Pos } , item } , c , ix.Pos , expected);
        }
        JType element;
        switch (t)
        {
            case ListType l: element = l.Element; break;
            case ArrayType a: element = a.Element; break;
            case PrimType { Kind: Prim.String }: element = PrimType.Char; break;
            case TypeVar:
                error(c , ix.Pos , "타입을 모르는 값에는 인덱스를 쓸수 없습니다. 타입을 적어 주세요." , JyunoErrorCode.CannotInfer);
                return bad(ix);
            default:
                error(c , ix.Pos , $"'{t.Show()}'에는 인덱스를 쓸수 없습니다." , JyunoErrorCode.TypeMismatch);
                return bad(ix);
        }
        if (item is RangeExpr r)
            return bindSlice(target , r , c , ix.Pos);
        if (item is FromEndExpr fe)
        {
            var k = bindIndexValue(fe.Operand , c);
            // 다시 읽어도 되는 변수면 xs[xs.Length - k], 아니면 한번만 계산하는 함수
            if (rereadable(target))
                return new BIndex { Target = target , Index = fromEnd(target , k , fe.Pos) , Type = element , Pos = ix.Pos };
            return callHidden(typeof(RangeLibrary) , nameof(RangeLibrary.FromEnd) , new[] { target , k } , c , ix.Pos , null);
        }
        var idx = bindIndexValue(item , c);
        return new BIndex { Target = target , Index = idx , Type = element , Pos = ix.Pos };
    }

    /// <summary>값의 인덱스는 하나 (스프레드 없음)</summary>
    bool singleIndex(IndexExpr ix , Ctx c)
    {
        if (ix.Items.Count == 1 && ix.Items[0] is not SpreadExpr)
            return true;
        error(c , ix.Pos , ix.Items.Count > 1
            ? "인덱스는 하나만 씁니다. (배열을 만드는 'T[a, b]'는 타입 이름 뒤에만)"
            : "인덱스 자리에는 '...'를 쓸수 없습니다.");
        foreach (var item in ix.Items)
            bindIndexItem(item , c);
        return false;
    }

    // 오류가 난 인덱스 안의 식도 검사 (그 안의 오류를 알림)
    void bindIndexItem(Expr item , Ctx c)
    {
        switch (item)
        {
            case RangeExpr r:
                if (r.Start is not null)
                    bindIndexItem(r.Start , c);
                if (r.End is not null)
                    bindIndexItem(r.End , c);
                break;
            case FromEndExpr fe:
                bindExpr(fe.Operand , c);
                break;
            case SpreadExpr sp:
                bindExpr(sp.Operand , c);
                break;
            default:
                bindExpr(item , c);
                break;
        }
    }

    /// <summary>다시 읽어도 결과와 부작용이 같은 값 (변수, this, 상수)</summary>
    static bool rereadable(BExpr e) => e is BVar or BLiteral;

    static BExpr reread(BExpr e) => e switch {
        BLiteral l => copyLiteral(l , l.Pos),
        BVar v => new BVar { Symbol = v.Symbol , Type = v.Type , Pos = v.Pos },
        _ => e
    };

    /// <summary>길이 - k (문자열과 배열은 Length, 리스트는 Count)</summary>
    static BExpr fromEnd(BExpr target , BExpr k , SourcePos pos)
    {
        string name = target.Type.Find() is ListType ? "Count" : "Length";
        var length = new BMember { Target = reread(target) , Name = name , Type = PrimType.Int , Pos = pos };
        // 넘쳐도 범위를 벗어난 인덱스의 오류
        return new BBinary { Op = BinaryOp.Sub , Left = length , Right = k , Type = PrimType.Int , Pos = pos , Unchecked = true };
    }

    /// <summary><c>xs[a..b]</c>: 새 리스트, 배열, 문자열 (C#처럼 범위를 벗어나면 오류)</summary>
    BExpr bindSlice(BExpr target , RangeExpr r , Ctx c , SourcePos pos)
    {
        (BExpr value, BExpr end) bound(Expr? e , bool fromEndByDefault)
        {
            bool fromEnd = fromEndByDefault;
            BExpr v;
            if (e is null)
                v = new BLiteral { Value = BigInteger.Zero , Kind = LiteralKind.Integer , Type = PrimType.Int , Pos = pos };
            else if (e is FromEndExpr fe)
            {
                v = bindIndexValue(fe.Operand , c);
                fromEnd = true;
            }
            else
            {
                v = bindIndexValue(e , c);
                fromEnd = false;
            }
            return (v, new BLiteral { Value = fromEnd , Kind = LiteralKind.Bool , Type = PrimType.Bool , Pos = pos });
        }
        var (start, startEnd) = bound(r.Start , false);
        var (stop, stopEnd) = bound(r.End , true);
        return callHidden(typeof(RangeLibrary) , nameof(RangeLibrary.Slice) , new[] { target , start , startEnd , stop , stopEnd } , c , pos , null);
    }

    // ---------- 라이브러리 함수를 이름으로 부름 ----------

    /// <summary>네임스페이스의 라이브러리 함수를 검사한 인자로 부름</summary>
    BExpr callNamed(string ns , string name , IReadOnlyList<BExpr> args , Ctx c , SourcePos pos , JType? expected)
    {
        if (findNamespace(ns)?.Members.TryGetValue(name , out var sym) != true || sym is not LibraryFunctionSymbol lf)
        {
            error(c , pos , $"'{ns}.{name}'을(를) 쓸수 없습니다.");
            return new BError { Type = new TypeVar() , Pos = pos };
        }
        return callLibrary(lf , args.Select(a => (Expr)new PreboundExpr { Bound = a , Pos = a.Pos }).ToList() , c , pos , expected);
    }

    static readonly ConcurrentDictionary<(Type, string) , LibraryFunctionSymbol> hiddenFunctions = new();

    /// <summary>스크립트에 이름이 보이지 않는 라이브러리 함수 (범위, 배열 만들기 등 문법이 부르는 것)</summary>
    BExpr callHidden(Type cls , string name , IReadOnlyList<BExpr> args , Ctx c , SourcePos pos , JType? expected)
    {
        var lf = hiddenFunctions.GetOrAdd((cls, name) , key => {
            var f = new LibraryFunctionSymbol { Name = key.Item2 , FullName = "Jyuno." + (cls == typeof(ArrayLibrary) ? "Array." : "") + key.Item2 };
            foreach (var m in key.Item1.GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == key.Item2))
                f.Overloads.Add(new LibraryOverload { Method = m , Pure = m.GetCustomAttribute<PureAttribute>() is not null });
            return f;
        });
        return callLibrary(lf , args.Select(a => (Expr)new PreboundExpr { Bound = a , Pos = a.Pos }).ToList() , c , pos , expected);
    }
}
