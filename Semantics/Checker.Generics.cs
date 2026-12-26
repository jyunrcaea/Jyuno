using Jyuno.Library;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

// 사용자 제네릭: 'T Max<INumber T> { T a, T b => ... }', 'class Box<T> { ... }'.
// 타입 인자마다 따로 검사함 (auto 함수처럼): 함수는 타입 인자마다 인스턴스, 타입은 타입 인자마다 닫힌 타입 'Box<int>'.
// 타입 인자는 부를 때 인자에서 추론하고, 못 하면 'Max<int> a b'처럼 적음
sealed partial class Checker
{
    /// <summary>지금 타입 이름을 찾을 때 쓰는 타입 매개변수의 값 (제네릭 함수와 타입을 검사하는 중)</summary>
    Dictionary<string , JType>? typeEnv;
    /// <summary>추론 중: 타입 인자가 아직 정해지지 않은 제네릭 타입은 닫지 않고 빈 타입 변수로</summary>
    bool openTemplates;

    T withEnv<T>(Dictionary<string , JType>? env , Func<T> f)
    {
        var saved = typeEnv;
        typeEnv = env;
        try
        {
            return f();
        }
        finally
        {
            typeEnv = saved;
        }
    }

    static Dictionary<string , JType> makeEnv(Dictionary<string , JType>? outer , IReadOnlyList<TypeParamDecl> tps , IReadOnlyList<JType> args)
    {
        var env = outer is null ? new Dictionary<string , JType>() : new Dictionary<string , JType>(outer);
        for (int i = 0 ; i < tps.Count ; i++)
            env[tps[i].Name] = args[i];
        return env;
    }

    static string showArgs(IEnumerable<JType> args) => string.Join(", " , args.Select(a => a.Find().Show()));

    /// <summary>타입 인자로 쓸수 없는 타입 (void, 아직 정해지지 않은 타입)</summary>
    bool validTypeArg(JType t , UnitInfo unit , SourcePos pos)
    {
        if (Unifier.IsVoid(t))
        {
            error(unit , pos , "void는 타입 인자로 쓸수 없습니다.");
            return false;
        }
        return true;
    }

    static bool hasVar(JType t) => t.Find() switch {
        TypeVar => true,
        NullableType n => hasVar(n.Inner),
        ListType l => hasVar(l.Element),
        ArrayType a => hasVar(a.Element),
        FuncType f => f.Params.Any(hasVar) || hasVar(f.Return),
        ClrType c => c.Args.Any(hasVar),
        _ => false
    };

    // ================= 선언 =================

    /// <summary>타입 매개변수의 제약 이름 확인 (스크립트 인터페이스, generic math, .NET 인터페이스)</summary>
    void checkTypeParams(IReadOnlyList<TypeParamDecl> tps , UnitInfo unit , NamespaceSymbol ns)
    {
        foreach (var tp in tps)
        {
            if (PrimType.FromName(tp.Name) is not null || tp.Name is "List" or "Func" or "Action" or "Error")
                error(unit , tp.Pos , $"'{tp.Name}'은(는) 타입 매개변수의 이름으로 쓸수 없습니다.");
            foreach (var c in tp.Constraints)
                if (mentionsVoid(c))
                    error(unit , c.Pos , $"제약 '{c}'의 타입 인자로 void를 쓸수 없습니다.");
                else if (!knownConstraint(c , unit , ns , tps))
                    error(unit , c.Pos , $"제약 '{c}'을(를) 알수 없습니다. (스크립트의 인터페이스, {string.Join(", " , GenericMath.Names.Take(3))} 같은 generic math 인터페이스, IEnumerable 같은 .NET 인터페이스, struct, class를 쓸수 있습니다)");
        }
    }

    /// <summary>선언을 모두 모은 뒤에 제약을 확인할 타입 매개변수 목록</summary>
    readonly List<(UnitInfo unit, IReadOnlyList<TypeParamDecl> tps, NamespaceSymbol ns)> pendingConstraints = new();

    void checkPendingConstraints(UnitInfo unit)
    {
        foreach (var (u, tps, ns) in pendingConstraints.Where(p => p.unit == unit).ToList())
            checkTypeParams(tps , u , ns);
        pendingConstraints.RemoveAll(p => p.unit == unit);
    }

    static bool mentionsVoid(TypeSyntax t) => t.Name == "void" || t.Args.Any(mentionsVoid);

    bool knownConstraint(TypeSyntax c , UnitInfo unit , NamespaceSymbol ns , IReadOnlyList<TypeParamDecl> tps)
    {
        if (c.Nullable || c.ArrayRank > 0)
            return false;
        if (GenericMath.IsName(c.Name))
            return c.Args.Count == 0 || c.Args.Count == 1 && c.Args[0].Args.Count == 0;
        if (findType(c.Name.Split('.') , unit , ns) is { IsInterface: true } itf)
            return (itf.TypeParams?.Count ?? 0) == c.Args.Count;
        return clrInterface(c.Name , c.Args.Count) is not null;
    }

    static readonly Type[] knownInterfaces = {
        typeof(System.Collections.IEnumerable), typeof(System.Collections.ICollection), typeof(System.Collections.IList),
        typeof(IEnumerable<>), typeof(ICollection<>), typeof(IList<>), typeof(IReadOnlyCollection<>), typeof(IReadOnlyList<>),
        typeof(IComparable), typeof(IComparable<>), typeof(IEquatable<>), typeof(IFormattable), typeof(IConvertible), typeof(IDisposable),
    };

    /// <summary>제약에 쓰는 .NET 인터페이스 (이름과 타입 인자 개수로)</summary>
    Type? clrInterface(string name , int arity)
    {
        foreach (var t in knownInterfaces)
        {
            int n = t.IsGenericTypeDefinition ? t.GetGenericArguments().Length : 0;
            string simple = n == 0 ? t.Name : t.Name.Substring(0 , t.Name.IndexOf('`'));
            if (simple == name && n == arity)
                return t;
        }
        if (program.Runtime.Registry.Names.TryGetValue(name , out var lib) && lib.IsInterface
            && (lib.IsGenericTypeDefinition ? lib.GetGenericArguments().Length : 0) == arity)
            return lib;
        return null;
    }

    /// <summary>타입 인자가 제약을 만족하는지 (아니면 오류)</summary>
    bool satisfies(IReadOnlyList<TypeParamDecl> tps , IReadOnlyList<JType> args , UnitInfo declUnit , NamespaceSymbol declNs ,
        Dictionary<string , JType>? outer , string what , UnitInfo unit , SourcePos pos)
    {
        var env = makeEnv(outer , tps , args);
        for (int i = 0 ; i < tps.Count ; i++)
        {
            var tp = tps[i];
            var arg = args[i].Find();
            if (!validTypeArg(arg , unit , pos))
                return false;
            string? failed = null;
            if (tp.Struct && !isValueType(arg))
                failed = "struct";
            else if (tp.Class && isValueType(arg is NullableType n ? n.Inner : arg))
                failed = "class";
            else
                foreach (var c in tp.Constraints)
                    if (!meets(arg , c , declUnit , declNs , env))
                    {
                        failed = c.ToString();
                        break;
                    }
            if (failed is not null)
            {
                error(unit , pos , $"{what}의 타입 매개변수 '{tp.Name}'에 '{arg.Show()}'을(를) 쓸수 없습니다. (제약 '{failed}'을(를) 만족하지 않음)" , JyunoErrorCode.TypeMismatch);
                return false;
            }
        }
        return true;
    }

    /// <summary>값 타입 (숫자, char, bool, .NET 구조체, 스크립트의 구조체). T?는 아님</summary>
    static bool isValueType(JType t) => Unifier.IsValueType(t) || t.Find() is UserType { Symbol.IsStruct: true };

    bool meets(JType arg , TypeSyntax c , UnitInfo unit , NamespaceSymbol ns , Dictionary<string , JType> env)
    {
        if (GenericMath.IsName(c.Name))
            return arg is PrimType p && GenericMath.Satisfies(p.Clr , c.Name);
        if (findType(c.Name.Split('.') , unit , ns) is { IsInterface: true } itf)
        {
            if (arg is not UserType u)
                return false;
            // 제네릭 인터페이스 (IBox<T>, 자기 참조 IComparer<T> T): 타입 매개변수에 타입 인자를 넣어 닫은 인터페이스
            if (itf.IsTemplate)
            {
                if (withEnv(env , () => resolveType(c , unit , ns)) is not UserType { Symbol: var closed })
                    return false;
                itf = closed;
            }
            return u.Symbol.IsA(itf);
        }
        var clr = clrInterface(c.Name , c.Args.Count);
        if (clr is null || arg is UserType or TypeVar)
            return false;
        if (clr.IsGenericTypeDefinition)
        {
            var targs = withEnv(env , () => c.Args.Select(a => resolveType(a , unit , ns)).ToArray());
            if (targs.Any(a => hasVar(a) || Unifier.IsVoid(a)))
                return false;
            clr = clr.MakeGenericType(targs.Select(a => a.Clr).ToArray());
        }
        return clr.IsAssignableFrom(arg.Clr);
    }

    // ================= 제네릭 타입 =================

    /// <summary>닫는 타입 인자의 크기(타입 이름의 개수)와 틀 하나를 닫은 타입 수의 한도: 끝나지 않는 닫기를 오류로 알림</summary>
    const int MaxTypeSize = 64, MaxClosedTypes = 1000;
    /// <summary>한도를 넘은 틀 (오류는 한 번만)</summary>
    readonly HashSet<TypeSymbol> runaway = new();

    /// <summary>실패한 컴파일(REPL 조각)이 되돌린 닫힌 타입이 아닌지</summary>
    bool isLive(TypeSymbol closed) => closed.Index < program.Types.Count && program.Types[closed.Index] == closed;

    /// <summary>타입에 들어 있는 타입 이름의 개수 (<paramref name="limit"/>을 넘으면 더 세지 않음)</summary>
    static int typeSize(JType t , int limit)
    {
        int size = 1;
        void add(IEnumerable<JType> parts)
        {
            foreach (var p in parts)
                if (size <= limit)
                    size += typeSize(p , limit - size);
        }
        switch (t.Find())
        {
            case NullableType n: add(new[] { n.Inner }); break;
            case ListType l: add(new[] { l.Element }); break;
            case ArrayType a: add(new[] { a.Element }); break;
            case FuncType f: add(f.Params.Append(f.Return)); break;
            case ClrType c: add(c.Args); break;
            case UserType { Symbol.TypeArgs: JType[] args }: add(args); break;
            case TypeVar { Kind: VarKind.Collection , Element: JType e }: add(new[] { e }); break;
        }
        return size;
    }

    /// <summary>값의 타입 하나에 들어갈수 있는 타입의 개수</summary>
    const int MaxValueTypeSize = 200;

    /// <summary>
    /// 추론한 타입이 너무 큰지. <c>b = Tuple.Create a a</c>, <c>c = Tuple.Create b b</c>처럼 이으면 한 줄마다 두배가 되어서,
    /// 막지 않으면 짧은 코드로 컴파일이 끝나지 않음
    /// </summary>
    static bool tooBig(JType t) => typeSize(t , MaxValueTypeSize) > MaxValueTypeSize;

    /// <summary>제네릭 타입의 틀에 타입 인자를 넣은 닫힌 타입 <c>Box&lt;int&gt;</c> (타입 인자마다 하나)</summary>
    JType close(TypeSymbol template , IReadOnlyList<JType> args , UnitInfo unit , SourcePos pos)
    {
        var tps = template.TypeParams!;
        if (args.Count != tps.Count)
        {
            error(unit , pos , $"'{template.Name}'에는 타입 인자 {tps.Count}개가 필요합니다." , JyunoErrorCode.ArgumentCount);
            return PrimType.Object;
        }
        if (args.Any(hasVar))
        {
            if (openTemplates)
                return new TypeVar();
            foreach (var a in args)
                Unifier.Resolve(a);
        }
        string key = showArgs(args);
        if (template.Closed!.TryGetValue(key , out var closed) && isLive(closed))
            return closed.Type;
        // 멤버가 닫을 때마다 더 큰 타입 인자로 자기 틀을 다시 닫으면 (class V<T> { V<List<T>> Wrap { ... } }) 끝나지 않음
        if (runaway.Contains(template))
            return PrimType.Object;
        if (args.Sum(a => typeSize(a , MaxTypeSize)) > MaxTypeSize || template.Closed.Count >= MaxClosedTypes && template.Closed.Values.Count(isLive) >= MaxClosedTypes)
        {
            runaway.Add(template);
            error(template.Unit , template.Decl.Pos , $"'{template.Name}'을(를) 닫을 때마다 새로운 타입 인자로 다시 닫아서 끝나지 않습니다. (멤버의 타입에 '{template.Name}<List<T>>'처럼 더 큰 타입 인자를 쓰는 곳을 확인하세요)");
            return PrimType.Object;
        }
        if (!satisfies(tps , args , template.Unit , template.Namespace , null , $"'{template.Name}'" , unit , pos))
            return PrimType.Object;
        var arr = args.Select(a => a.Find()).ToArray();
        closed = new TypeSymbol {
            Name = $"{template.Name}<{key}>" , Decl = template.Decl , Kind = template.Kind , Namespace = template.Namespace , Unit = template.Unit ,
            Index = program.Types.Count , Resolve = ensureResolved , Template = template , TypeArgs = arr , TypeEnv = makeEnv(null , tps , arr)
        };
        closed.Type = new UserType(closed);
        template.Closed[key] = closed;
        program.Types.Add(closed);
        // 타입 안의 연산자 오버로드: 닫힌 타입마다 그 타입 인자로 등록 (선언할 때 모양은 확인함)
        var ops = template.Decl.Body.Statements.OfType<FuncDecl>().Where(f => f.Operator is not null && f.Params.Any(p => p.Type is TypeSyntax pt && isSelfType(pt , template.Decl))).ToList();
        if (ops.Count > 0)
            withEnv(closed.TypeEnv , () => {
                foreach (var op in ops)
                    declareOperator(template.Unit , op , template.Namespace , closed);
                return 0;
            });
        return closed.Type;
    }

    /// <summary>제네릭 타입의 객체 만들기 <c>Box 3</c>, <c>Box&lt;int&gt; 3</c>: 타입 인자는 적은 것, 받는 자리의 타입, 생성자의 인자 순으로 정함</summary>
    BExpr bindGenericNew(TypeSymbol t , IReadOnlyList<TypeSyntax>? explicitArgs , IReadOnlyList<Expr> args , Ctx c , SourcePos pos , JType? expected)
    {
        var tps = t.TypeParams!;
        if (explicitArgs is not null)
        {
            var closed = close(t , explicitArgs.Select(a => resolveType(a , c.Unit , c.Namespace)).ToArray() , c.Unit , pos);
            return closed is UserType ut ? bindNew(ut.Symbol , args , c , pos) : bindAll(args , c , pos , t.Name);
        }
        var exp = expected?.Find();
        if (exp is NullableType en)
            exp = en.Inner.Find();
        if (exp is UserType { Symbol.Template: var tmpl } eu && tmpl == t)
            return bindNew(eu.Symbol , args , c , pos);
        var ps = t.Decl.Params;
        // 빠진 인자의 기본값은 타입을 닫은 뒤에 채움 (bindNew)
        if (args.Count > ps.Count || args.Count < ps.Count && ps[args.Count].Default is null)
        {
            error(c , pos , $"'{t.Name}'의 생성자는 인자 {arity(ps)}개를 받는데 {args.Count}개를 넣었습니다." , JyunoErrorCode.ArgumentCount);
            return bindAll(args , c , pos , t.Name);
        }
        var typeArgs = infer(tps , ps , args , c , pos , t.Unit , t.Namespace , null , $"'{t.Name}'" , out var bound);
        if (typeArgs is null)
            return bad(new NameExpr { Name = t.Name , Pos = pos });
        var result = close(t , typeArgs , c.Unit , pos);
        if (result is not UserType closedType)
            return bad(new NameExpr { Name = t.Name , Pos = pos });
        return bindNew(closedType.Symbol , bound.Select(b => (Expr)new PreboundExpr { Bound = b , Pos = b.Pos }).ToList() , c , pos);
    }

    BExpr bindAll(IReadOnlyList<Expr> args , Ctx c , SourcePos pos , string name)
    {
        foreach (var a in args)
            bindExpr(a , c);
        return bad(new NameExpr { Name = name , Pos = pos });
    }

    // ================= 제네릭 함수 =================

    void declareGenericFunction(FunctionSymbol sym , FuncDecl f , UnitInfo unit , NamespaceSymbol ns)
    {
        sym.TypeParams = f.TypeParams;
        sym.Generic = true;
        sym.ConstParams = f.Params.Any(p => p.Constexpr);
        sym.SignaturePending = false;
        sym.DeclaredParams = new JType?[f.Params.Count];
        foreach (var p in f.Params)
            if (p.Type is null)
                error(unit , p.Pos , $"제네릭 함수의 매개변수에는 타입을 적어야 합니다. (예: 'T {p.Name}')");
        checkTypeParams(f.TypeParams , unit , ns);
        if (f.Constexpr)
            error(unit , f.Pos , "제네릭 함수는 constexpr일수 없습니다.");
    }

    /// <summary>제네릭 함수 호출 <c>Max 1 2</c>, <c>Max&lt;long&gt; 1 2</c></summary>
    BExpr callGeneric(FunctionSymbol f , IReadOnlyList<Expr> args , IReadOnlyList<TypeSyntax>? explicitArgs , Ctx c , SourcePos pos , BExpr? receiver = null)
    {
        // 제네릭 메서드는 인스턴스의 첫 매개변수가 this
        int self = receiver is null ? 0 : 1;
        var ps = f.Decl.Params;
        var tps = f.TypeParams!;
        if (withDefaults(f , args , c , pos) is not IReadOnlyList<Expr> all)
        {
            error(c , pos , $"'{f.Name}'은(는) 인자 {arity(ps)}개를 받는데 {args.Count}개를 넣었습니다."
                + (args.Count == 0 && ps.Count > 0 ? " (함수 값은 :" + f.Name + ")" : "") , JyunoErrorCode.ArgumentCount);
            return bindAll(args , c , pos , f.Name);
        }
        args = all;
        if (ps.Any(p => p.Type is null))
            return bindAll(args , c , pos , f.Name);
        FunctionInstance? inst;
        BExpr[] bound;
        JType[]? typeArgs;
        JType[] paramTypes;
        if (explicitArgs is not null)
        {
            if (explicitArgs.Count != tps.Count)
            {
                error(c , pos , $"'{f.Name}'에는 타입 인자 {tps.Count}개가 필요합니다." , JyunoErrorCode.ArgumentCount);
                return bindAll(args , c , pos , f.Name);
            }
            typeArgs = explicitArgs.Select(a => resolveType(a , c.Unit , c.Namespace)).ToArray();
            // constexpr 매개변수가 있으면 상수를 정한 뒤에 인스턴스를 만듦
            inst = f.ConstParams ? null : genericInstance(f , typeArgs , c , pos);
            if (inst is null && !f.ConstParams)
                return bindAll(args , c , pos , f.Name);
            paramTypes = inst?.ParamTypes ?? genericParams(f , typeArgs);
            bound = new BExpr[ps.Count];
            for (int i = 0 ; i < ps.Count ; i++)
                if (!deferred(args[i]))
                    bound[i] = bindExpr(args[i] , c , expected: paramTypes[i + self]);
            for (int i = 0 ; i < ps.Count ; i++)
                if (deferred(args[i]))
                    bound[i] = bindExpr(args[i] , c , expected: paramTypes[i + self]);
        }
        else
        {
            typeArgs = infer(tps , ps , args , c , pos , f.Unit , f.Namespace , f.Env , $"'{f.Name}'" , out bound);
            if (typeArgs is null)
                return bad(new NameExpr { Name = f.Name , Pos = pos });
            inst = f.ConstParams ? null : genericInstance(f , typeArgs , c , pos);
            if (inst is null && !f.ConstParams)
                return bad(new NameExpr { Name = f.Name , Pos = pos });
            paramTypes = inst?.ParamTypes ?? genericParams(f , typeArgs);
        }
        for (int i = 0 ; i < ps.Count ; i++)
            bound[i] = coerce(bound[i] , paramTypes[i + self] , c , args[i].Pos , $"'{f.Name}'의 {i + 1}번째 인자");
        ConstArg?[]? consts = null;
        if (inst is null)
        {
            consts = constArgs(f , bound , args , c);
            inst = consts is null ? null : genericInstance(f , typeArgs , c , pos , consts);
            if (inst is null)
                return bad(new NameExpr { Name = f.Name , Pos = pos });
        }
        var given = (consts is null ? bound : runtimeOnly(bound , consts , 0)).ToList();
        if (receiver is not null)
            given.Insert(0 , receiver);
        return new BCall { Kind = CallKind.Script , Function = inst , Args = given , Receiver = receiver is not null , Type = inst.ReturnType , Pos = pos };
    }

    /// <summary>
    /// 인자에서 타입 인자를 추론: 타입 매개변수마다 타입 변수를 두고 매개변수 타입(틀)과 인자 타입을 맞춰 봄.
    /// 숫자는 C#처럼 더 넓은 쪽 (<c>Max 1 2.5</c>는 double). 끝까지 모르는 타입 매개변수가 있으면 오류
    /// </summary>
    JType[]? infer(IReadOnlyList<TypeParamDecl> tps , IReadOnlyList<Param> ps , IReadOnlyList<Expr> args , Ctx c , SourcePos pos ,
        UnitInfo declUnit , NamespaceSymbol declNs , Dictionary<string , JType>? outer , string what , out BExpr[] bound)
    {
        var vars = new Dictionary<string , JType>();
        foreach (var tp in tps)
            vars[tp.Name] = new TypeVar();
        var env = makeEnv(outer , tps , tps.Select(tp => vars[tp.Name]).ToArray());
        bound = new BExpr[args.Count];
        JType? template(int i)
        {
            if (ps[i].Type is not TypeSyntax s)
                return null;
            var saved = openTemplates;
            openTemplates = true;
            try
            {
                var t = withEnv(env , () => resolveType(s , declUnit , declNs));
                return t.Find() is TypeVar ? null : t;
            }
            finally
            {
                openTemplates = saved;
            }
        }
        for (int pass = 0 ; pass < 2 ; pass++)
            for (int i = 0 ; i < args.Count ; i++)
            {
                if (deferred(args[i]) != (pass == 1))
                    continue;
                bound[i] = bindExpr(args[i] , c , expected: template(i));
                if (ps[i].Type is TypeSyntax s && bound[i] is not BError)
                    match(s , bound[i].Type , vars , declUnit , declNs);
            }
        var result = new JType[tps.Count];
        for (int k = 0 ; k < tps.Count ; k++)
        {
            var v = vars[tps[k].Name].Find();
            if (v is TypeVar tv && tv.Kind is not VarKind.Any)
                v = Unifier.Resolve(tv);
            if (hasVar(v))
            {
                if (bound.All(b => b is not BError))
                    error(c , pos , $"{what}의 타입 인자 '{tps[k].Name}'을(를) 추론할수 없습니다. '{what.Trim('\'')}<{string.Join(", " , tps.Select(_ => "int"))}> ...'처럼 타입 인자를 적어 주세요." , JyunoErrorCode.CannotInfer);
                return null;
            }
            result[k] = v;
        }
        return result;
    }

    /// <summary>매개변수 타입의 틀 <paramref name="s"/>과 인자 타입을 맞춰 타입 매개변수(<paramref name="vars"/>)를 정함</summary>
    void match(TypeSyntax s , JType actual , Dictionary<string , JType> vars , UnitInfo unit , NamespaceSymbol ns)
    {
        actual = actual.Find();
        if (s.ArrayRank > 0)
        {
            if (actual is ArrayType a)
                match(new TypeSyntax { Name = s.Name , Args = s.Args , Nullable = s.Nullable , ArrayRank = s.ArrayRank - 1 , Pos = s.Pos } , a.Element , vars , unit , ns);
            return;
        }
        if (s.Nullable)
        {
            var inner = new TypeSyntax { Name = s.Name , Args = s.Args , Pos = s.Pos };
            match(inner , actual is NullableType n ? n.Inner : actual , vars , unit , ns);
            return;
        }
        if (s.Args.Count == 0 && vars.TryGetValue(s.Name , out var v))
        {
            matchLeaf((TypeVar)v , actual);
            return;
        }
        if (s.Args.Count == 0 || actual is TypeVar)
            return;
        switch (s.Name)
        {
            case "List" when s.Args.Count == 1:
                if (actual is ListType l)
                    match(s.Args[0] , l.Element , vars , unit , ns);
                return;
            case "Func" or "Action":
            {
                if (actual is not FuncType f)
                    return;
                bool isFunc = s.Name == "Func";
                int n = isFunc ? s.Args.Count - 1 : s.Args.Count;
                if (f.Params.Count != n)
                    return;
                for (int i = 0 ; i < n ; i++)
                    match(s.Args[i] , f.Params[i] , vars , unit , ns);
                if (isFunc)
                    match(s.Args[^1] , f.Return , vars , unit , ns);
                return;
            }
        }
        if (findType(s.Name.Split('.') , unit , ns) is { IsTemplate: true } template)
        {
            if (actual is UserType ua && closedAs(ua.Symbol , template) is { TypeArgs: var targs } && targs!.Length == s.Args.Count)
                for (int i = 0 ; i < targs.Length ; i++)
                    match(s.Args[i] , targs[i] , vars , unit , ns);
            return;
        }
        if (actual is ClrType ct && program.Runtime.Registry.Names.TryGetValue(s.Name , out var lib) && ct.Definition == lib && ct.Args.Count == s.Args.Count)
            for (int i = 0 ; i < ct.Args.Count ; i++)
                match(s.Args[i] , ct.Args[i] , vars , unit , ns);
    }

    /// <summary>
    /// <paramref name="t"/>가 틀 <paramref name="template"/>을 닫은 타입이거나, 그것을 부모로 두거나 구현하면 그 닫힌 타입 (C#처럼 하나일 때만).
    /// <c>ISource&lt;T&gt;</c> 매개변수에 <c>Counter&lt;int&gt;</c>를 넘기면 T = int
    /// </summary>
    static TypeSymbol? closedAs(TypeSymbol t , TypeSymbol template)
    {
        if (t.Template == template)
            return t;
        if (!t.Resolved)
            t.Resolve?.Invoke(t);
        for (var b = t.Base ; b is not null ; b = b.Base)
            if (b.Template == template)
                return b;
        TypeSymbol? found = null;
        foreach (var itf in t.AllInterfaces)
            if (itf.Template == template)
            {
                if (found is not null)
                    return null;
                found = itf;
            }
        return found;
    }

    void matchLeaf(TypeVar v , JType actual)
    {
        var cur = v.Find();
        if (Unifier.Unify(cur , actual))
            return;
        // 정해진 숫자 타입끼리는 C#처럼 다른 쪽이 암시적으로 바뀌는 쪽으로 (int와 long이면 long)
        if (!strict && cur is PrimType cp && actual.Find() is PrimType ap && Unifier.ImplicitNumeric(cp.Kind , ap.Kind))
            v.Bound = ap;
    }

    /// <summary>타입 인자마다 하나인 제네릭 함수의 인스턴스 (없으면 만들고 검사)</summary>
    /// <param name="consts">constexpr 매개변수에 넘긴 상수 (<see cref="getInstance"/>와 같음)</param>
    FunctionInstance? genericInstance(FunctionSymbol f , JType[] typeArgs , Ctx caller , SourcePos pos , ConstArg?[]? consts = null)
    {
        var tps = f.TypeParams!;
        if (typeArgs.Any(hasVar))
            foreach (var a in typeArgs)
                Unifier.Resolve(a);
        foreach (var inst in f.Instances)
            if (inst.TypeArgs is JType[] ta && ta.Zip(typeArgs , Unifier.SameType).All(x => x)
                && (consts is null || consts.Zip(inst.ConstArgs! , (a , b) => a?.Key == b?.Key).All(x => x)))
                return inst;
        if (!satisfies(tps , typeArgs , f.Unit , f.Namespace , f.Env , $"'{f.Name}'" , caller.Unit , pos))
            return null;
        if (f.Instances.Count(i => i.Checking) >= MaxInstanceNesting)
        {
            error(caller , pos , consts is not null ? endlessConstants(f) : $"'{f.Name}'의 타입 인자가 재귀 호출마다 바뀌어서 끝나지 않습니다.");
            return null;
        }
        var env = makeEnv(f.Env , tps , typeArgs.Select(a => a.Find()).ToArray());
        var created = new FunctionInstance {
            Symbol = f , TypeArgs = typeArgs.Select(a => a.Find()).ToArray() , TypeEnv = env , Index = program.Instances.Count
        };
        created.ParamTypes = genericParams(f , typeArgs);
        if (f.ConstParams)
            checkConstParams(f , created.ParamTypes , f.Owner is null ? 0 : 1);
        setConstArgs(created , consts);
        limitInstances(f.Name , typeArgs , caller , pos);
        created.ReturnType = f.Decl.ReturnType is null ? new TypeVar() : withEnv(env , () => resolveType(f.Decl.ReturnType , f.Unit , f.Namespace));
        f.Instances.Add(created);
        program.Instances.Add(created);
        checkInstance(created);
        return created;
    }

    /// <summary>타입 인자를 넣은 제네릭 함수의 매개변수 타입 (제네릭 메서드의 첫 매개변수는 this)</summary>
    JType[] genericParams(FunctionSymbol f , JType[] typeArgs)
    {
        var env = makeEnv(f.Env , f.TypeParams! , typeArgs.Select(a => a.Find()).ToArray());
        return withEnv(env , () => {
            var ps = f.Decl.Params.Select(p => resolveType(p.Type! , f.Unit , f.Namespace));
            return (f.Owner is TypeSymbol owner ? ps.Prepend(owner.Type) : ps).ToArray();
        });
    }

    /// <summary>인자 타입만 아는 곳 (함수 값 <c>:Max</c>, 호스트)에서 제네릭 함수의 인스턴스</summary>
    FunctionInstance? genericInstanceFor(FunctionSymbol f , IReadOnlyList<JType> argTypes , Ctx caller , SourcePos pos)
    {
        var tps = f.TypeParams!;
        var ps = f.Decl.Params;
        // 제네릭 메서드의 함수 값은 this를 뺀 인자 타입
        if (f.Owner is not null && argTypes.Count == ps.Count + 1)
            argTypes = argTypes.Skip(1).ToList();
        if (argTypes.Count != ps.Count || ps.Any(p => p.Type is null))
            return null;
        var vars = new Dictionary<string , JType>();
        foreach (var tp in tps)
            vars[tp.Name] = new TypeVar();
        for (int i = 0 ; i < ps.Count ; i++)
            match(ps[i].Type! , argTypes[i] , vars , f.Unit , f.Namespace);
        var typeArgs = new JType[tps.Count];
        for (int k = 0 ; k < tps.Count ; k++)
        {
            var v = vars[tps[k].Name].Find();
            if (v is TypeVar tv && tv.Kind is not VarKind.Any)
                v = Unifier.Resolve(tv);
            if (hasVar(v))
            {
                error(caller , pos , $"'{f.Name}'의 타입 인자 '{tps[k].Name}'을(를) 추론할수 없습니다. ':{f.Name}<int>'처럼 타입 인자를 적어 주세요." , JyunoErrorCode.CannotInfer);
                return null;
            }
            typeArgs[k] = v;
        }
        return genericInstance(f , typeArgs , caller , pos);
    }

    /// <summary>제네릭 함수의 함수 값 <c>:Max</c>, <c>:Max&lt;int&gt;</c>: 타입 인자는 적은 것이나 받는 자리의 함수 타입으로 정함</summary>
    BExpr genericFuncValue(FunctionSymbol f , IReadOnlyList<TypeSyntax>? explicitArgs , FuncType? eft , Ctx c , SourcePos pos)
    {
        if (constParamValue(f , c , pos))
            return bad(new NameExpr { Name = f.Name , Pos = pos });
        int n = f.Decl.Params.Count;
        FunctionInstance? inst = null;
        if (explicitArgs is not null)
        {
            if (explicitArgs.Count != f.TypeParams!.Count)
                error(c , pos , $"'{f.Name}'에는 타입 인자 {f.TypeParams.Count}개가 필요합니다." , JyunoErrorCode.ArgumentCount);
            else
                inst = genericInstance(f , explicitArgs.Select(a => resolveType(a , c.Unit , c.Namespace)).ToArray() , c , pos);
        }
        else if (eft is not null && eft.Params.Count == n && !eft.Params.Any(hasVar))
            inst = genericInstanceFor(f , eft.Params , c , pos);
        else
        {
            // 타입은 넘기는 자리(나중에 호출하는 곳)에서 정해짐
            var v = new TypeVar();
            var node = new BFuncValue { Type = v , Pos = pos };
            var unit = c.Unit;
            v.OnFunc = new() { ft => {
                if (ft.Params.Count != n)
                {
                    error(unit , pos , $"'{f.Name}'은(는) 인자 {n}개를 받는데 함수 값은 {ft.Params.Count}개로 쓰였습니다." , JyunoErrorCode.ArgumentCount);
                    return;
                }
                if (genericInstanceFor(f , ft.Params , c , pos) is not FunctionInstance late)
                    return;
                node.Function = late;
                for (int i = 0 ; i < n ; i++)
                    if (!Unifier.Unify(ft.Params[i] , late.ParamTypes[i]))
                        error(unit , pos , $"'{f.Name}'의 {i + 1}번째 매개변수 타입이 맞지 않습니다." , JyunoErrorCode.TypeMismatch);
                if (!Unifier.Unify(ft.Return , late.ReturnType))
                    error(unit , pos , $"'{f.Name}'의 반환 타입이 맞지 않습니다." , JyunoErrorCode.TypeMismatch);
            } };
            return node;
        }
        if (inst is null)
            return bad(new NameExpr { Name = f.Name , Pos = pos });
        return new BFuncValue { Function = inst , Type = inst.FuncType , Pos = pos };
    }
}
