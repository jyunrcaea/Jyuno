using System.Reflection;
using Jyuno.Library;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

sealed partial class Checker
{
    static bool deferred(Expr e) => e is LambdaExpr or FuncRefExpr;

    BExpr bindCall(CallExpr call , Ctx c , JType? expected)
    {
        if (call.Callee is MemberExpr { Target: BaseExpr } bm)
            return bindBaseMember(bm.Name , call.Args , c , bm.Pos , bm.TypeArgs);
        Symbol? sym = call.Callee is NameExpr or MemberExpr ? tryResolveSymbol(call.Callee , c) : null;
        if (resolveFailed)
        {
            resolveFailed = false;
            foreach (var a in call.Args)
                bindExpr(a , c);
            return bad(call);
        }
        var typeArgs = typeArgsOf(call.Callee);
        // 값의 메서드 (sym이 null)는 메서드를 찾은 뒤에 확인
        if (typeArgs is not null && sym is not null && sym is not (FunctionSymbol { TypeParams: not null } or TypeSymbol { IsTemplate: true }))
        {
            string name = call.Callee is NameExpr ne ? ne.Name : ((MemberExpr)call.Callee).Name;
            noTypeArgs(typeArgs , name , c , call.Callee.Pos);
            return bindAll(call.Args , c , call.Pos , name);
        }
        switch (sym)
        {
            case FunctionSymbol { Owner: not null } method:
            {
                var self = thisRead(c , call.Pos);
                if (self is null || !checkAccess(method , c , call.Callee.Pos))
                {
                    foreach (var a in call.Args)
                        bindExpr(a , c);
                    return bad(call);
                }
                return callMethod(self , method , call.Args , c , call.Pos , typeArgs: typeArgs);
            }
            case TypeSymbol { IsTemplate: true } gt:
                return bindGenericNew(gt , typeArgs , call.Args , c , call.Pos , expected);
            case TypeSymbol t:
                return bindNew(t , call.Args , c , call.Pos);
            case FieldSymbol fs:
            {
                var self = thisRead(c , call.Pos);
                if (self is null || !checkAccess(fs , c , call.Callee.Pos))
                {
                    foreach (var a in call.Args)
                        bindExpr(a , c);
                    return bad(call);
                }
                return invokeDelegate(narrowMember(field(self , fs , false , call.Callee.Pos) , call.Callee , c) , call.Args , c , call.Pos);
            }
            case ScriptPropertySymbol prop:
            {
                // 프로퍼티에 담긴 함수 값을 부름
                var self = thisRead(c , call.Pos);
                var read = self is null ? bad(call) : readProperty(self , prop , Array.Empty<Expr>() , c , call.Callee.Pos);
                if (read is BError)
                {
                    foreach (var a in call.Args)
                        bindExpr(a , c);
                    return read;
                }
                return invokeDelegate(narrowMember(read , call.Callee , c) , call.Args , c , call.Pos);
            }
            case FunctionSymbol { TypeParams: not null } gf:
                return callGeneric(gf , call.Args , typeArgs , c , call.Pos);
            case FunctionSymbol f:
                return callScript(f , call.Args , c , call.Pos , expected);
            case LibraryFunctionSymbol lf:
                return callLibrary(lf , call.Args , c , call.Pos , expected);
            case NamespaceSymbol ns:
                error(c , call.Pos , ns.Enum is not null
                    ? $"'{ns.FullName}'은(는) enum이라서 호출할수 없습니다. 값은 '{ns.FullName}.이름'으로 쓰세요."
                    : $"'{ns.FullName}'은(는) 네임스페이스라서 호출할수 없습니다." , JyunoErrorCode.TypeMismatch);
                return bad(call);
            case VariableSymbol or PropertySymbol:
            {
                var callee = rawValue(sym , call.Callee , c);
                return invokeDelegate(callee , call.Args , c , call.Pos);
            }
            case null when call.Callee is MemberExpr { NullConditional: false } m:
            {
                // 멤버 호출: x.F a b는 값의 타입에 묶인 네임스페이스의 F x a b
                var target = bindExpr(m.Target , c);
                if (target is BError)
                {
                    foreach (var a in call.Args)
                        bindExpr(a , c);
                    return target;
                }
                settle(target.Type);
                if (Unifier.UserOf(target.Type) is TypeSymbol ut)
                    return callUserMember(target , ut , m , call.Args , c , call.Pos);
                if (!noTypeArgs(m.TypeArgs , m.Name , c , m.Pos))
                    return bindAll(call.Args , c , call.Pos , m.Name);
                // 프로퍼티에 담긴 함수 값을 부름
                if (hostMember(target.Type , m.Name)?.Get is LibraryFunctionSymbol get)
                    return invokeDelegate(callLibrary(get , withReceiver(target , Array.Empty<Expr>()) , c , m.Pos , null) , call.Args , c , call.Pos);
                if (extension(target , m.Name) is LibraryFunctionSymbol ext)
                    return callLibrary(ext , withReceiver(target , call.Args) , c , call.Pos , expected);
                var callee = bindMember(target , m.Name , false , c , m.Pos);
                return invokeDelegate(callee , call.Args , c , call.Pos);
            }
            default:
            {
                var callee = bindExpr(call.Callee , c);
                return invokeDelegate(callee , call.Args , c , call.Pos);
            }
        }
    }

    // x.M a b: 클래스, 구조체, 인터페이스의 메서드 (필드에 담긴 함수 값도)
    BExpr callUserMember(BExpr target , TypeSymbol t , MemberExpr m , IReadOnlyList<Expr> args , Ctx c , SourcePos pos)
    {
        ensureResolved(t);
        if (target.Type.Find() is NullableType)
        {
            error(c , m.Pos , $"null일수 있는 값('{target.Type.Find().Show()}')의 메서드는 부를수 없습니다. null을 먼저 확인하세요." , JyunoErrorCode.NullableValue);
            foreach (var a in args)
                bindExpr(a , c);
            return bad(m);
        }
        if (t.Methods.TryGetValue(m.Name , out var method))
        {
            if (checkAccess(method , c , m.Pos))
                return callMethod(target , method , args , c , pos , typeArgs: m.TypeArgs);
        }
        else if ((t.FieldMap.ContainsKey(m.Name) || t.Properties.ContainsKey(m.Name)) && !noTypeArgs(m.TypeArgs , m.Name , c , m.Pos))
            return bindAll(args , c , pos , m.Name);
        else if (t.FieldMap.TryGetValue(m.Name , out var fs))
        {
            if (checkAccess(fs , c , m.Pos))
                return invokeDelegate(narrowMember(field(target , fs , false , m.Pos) , m , c) , args , c , pos);
        }
        else if (t.Properties.TryGetValue(m.Name , out var prop))
        {
            // 프로퍼티에 담긴 함수 값을 부름
            var read = readProperty(target , prop , Array.Empty<Expr>() , c , m.Pos);
            if (read is not BError)
                return invokeDelegate(narrowMember(read , m , c) , args , c , pos);
        }
        else
            error(c , m.Pos , $"'{t.FullName}'에는 '{m.Name}'이(가) 없습니다." , JyunoErrorCode.UndefinedName);
        foreach (var a in args)
            bindExpr(a , c);
        return bad(m);
    }

    // ---------- 멤버 호출 (x.F) ----------

    static IReadOnlyList<Expr> withReceiver(BExpr receiver , IReadOnlyList<Expr> args)
    {
        var list = new List<Expr>(args.Count + 1) { new PreboundExpr { Bound = receiver , Pos = receiver.Pos } };
        list.AddRange(args);
        return list;
    }

    /// <summary>
    /// 값의 타입에 묶인 네임스페이스(<see cref="Library.JyunoExtendsAttribute"/>)에서 첫 매개변수로 이 값을 받는 함수 <paramref name="name"/>.
    /// 여러 네임스페이스에 있으면 오버로드를 합침 (먼저 넣은 라이브러리가 앞). 없으면 null
    /// </summary>
    LibraryFunctionSymbol? extension(BExpr receiver , string name)
    {
        var t = receiver.Type.Find();
        if (receiver is BError || t is TypeVar or NullableType or FuncType || Unifier.IsVoid(t))
            return null;
        var extensions = program.Runtime.Extensions;
        LibraryFunctionSymbol? result = null;
        // 호스트 객체의 메서드가 먼저
        if (hostMember(t , name)?.Call is LibraryFunctionSymbol own)
        {
            result = new LibraryFunctionSymbol { Name = own.Name , FullName = own.FullName };
            result.Overloads.AddRange(own.Overloads);
        }
        if (extensions.Count == 0)
            return result;
        foreach (var key in extensionKeys(t))
        {
            if (!extensions.TryGetValue(key , out var namespaces))
                continue;
            foreach (var nsName in namespaces)
            {
                if (findNamespace(nsName)?.Members.TryGetValue(name , out var sym) != true || sym is not LibraryFunctionSymbol lf)
                    continue;
                foreach (var o in lf.Overloads)
                {
                    if (o.Variadic || o.Parameters.Length == 0 || match(o.Parameters[0].ParameterType , t , new()) < 0)
                        continue;
                    result ??= new LibraryFunctionSymbol { Name = lf.Name , FullName = lf.FullName };
                    result.Overloads.Add(o);
                }
            }
        }
        return result;
    }

    // 값의 타입과 그 부모 타입 (호스트의 .NET 클래스)
    static IEnumerable<Type> extensionKeys(JType t)
    {
        switch (t)
        {
            case ListType:
                yield return typeof(List<>);
                break;
            case ArrayType:
                yield return typeof(Array);
                break;
            case ClrType ct:
                for (var x = ct.Definition ; x is not null && x != typeof(object) ; x = x.BaseType)
                    yield return Library.LibraryLoader.ExtensionKey(x);
                foreach (var i in ct.Definition.GetInterfaces())
                    yield return Library.LibraryLoader.ExtensionKey(i);
                break;
            default:
                yield return t.Clr;
                break;
        }
    }

    NamespaceSymbol? findNamespace(string fullName)
    {
        NamespaceSymbol? ns = program.Root;
        foreach (var part in fullName.Split('.'))
        {
            ns = ns.Members.TryGetValue(part , out var s) ? s as NamespaceSymbol : null;
            if (ns is null)
                return null;
        }
        return ns;
    }

    // 변수의 값 그대로 (함수가 담겨 있어도 호출하지 않음)
    BExpr rawValue(Symbol sym , Expr e , Ctx c)
    {
        if (sym is PropertySymbol p)
            return new BProperty { Symbol = p , Type = p.Type , Pos = e.Pos };
        var v = (VariableSymbol)sym;
        if (c.Constexpr && v.Scope == VarScope.Global && !v.Const)
            error(c , e.Pos , $"{constantPlace(c)}에서는 전역 변수를 쓸수 없습니다." , JyunoErrorCode.NotConstant);
        checkLambdaHoist(v , c , e.Pos);
        BExpr read = v.Const ? readConst(v , c , e.Pos) : new BVar { Symbol = v , Type = v.Type , Pos = e.Pos };
        if (c.Narrowed is not null && c.Narrowed.TryGetValue(new Place(v) , out var narrowed))
            read = new BConvert { Operand = read , Type = narrowed , Explicit = true , Narrowed = true , Pos = e.Pos };
        return read;
    }

    // ---------- 스크립트 함수 ----------
    BExpr callScript(FunctionSymbol f , IReadOnlyList<Expr> args , Ctx c , SourcePos pos , JType? expected)
    {
        if (f.TypeParams is not null)
            return callGeneric(f , args , null , c , pos);
        ensureSignature(f);
        if (c.Constexpr && !f.Constexpr)
            error(c , pos , $"{constantPlace(c)}에서는 constexpr이 아닌 함수 '{f.Name}'을(를) 부를수 없습니다." , JyunoErrorCode.NotConstant);
        int n = f.DeclaredParams.Length;
        if (withDefaults(f , args , c , pos) is not IReadOnlyList<Expr> all)
        {
            error(c , pos , $"'{f.Name}'은(는) 인자 {arity(f.Decl.Params)}개를 받는데 {args.Count}개를 넣었습니다."
                + (args.Count == 0 && n > 0 ? " (함수 값은 :" + f.Name + ")" : "") , JyunoErrorCode.ArgumentCount);
            foreach (var a in args)
                bindExpr(a , c);
            return bad(new NameExpr { Name = f.Name , Pos = pos });
        }
        args = all;
        var bound = new BExpr[n];
        for (int i = 0 ; i < n ; i++)
            if (!deferred(args[i]))
                bound[i] = bindExpr(args[i] , c , expected: f.DeclaredParams[i]);
        for (int i = 0 ; i < n ; i++)
            if (deferred(args[i]))
                bound[i] = bindExpr(args[i] , c , expected: f.DeclaredParams[i]);
        for (int i = 0 ; i < n ; i++)
        {
            if (f.DeclaredParams[i] is JType declared)
                bound[i] = coerce(bound[i] , declared , c , args[i].Pos , $"'{f.Name}'의 {i + 1}번째 인자");
            else if (Unifier.IsVoid(bound[i].Type))
                error(c , args[i].Pos , "반환값이 없는 함수의 결과는 인자로 넘길수 없습니다." , JyunoErrorCode.TypeMismatch);
            else if (!f.Decl.Params[i].Constexpr)
                settle(bound[i].Type); // 타입을 적지 않은 매개변수에 넘긴 [1, 2]는 배열
        }
        ConstArg?[]? consts = null;
        if (f.ConstParams && (consts = constArgs(f , bound , args , c)) is null)
            return bad(new NameExpr { Name = f.Name , Pos = pos });
        var inst = getInstance(f , bound.Select(b => b.Type).ToList() , c , pos , consts);
        for (int i = 0 ; i < n ; i++)
            if (f.DeclaredParams[i] is null && consts?[i] is null)
                bound[i] = coerce(bound[i] , inst.AllParamTypes[i] , c , args[i].Pos , $"'{f.Name}'의 {i + 1}번째 인자");
        return new BCall {
            Kind = CallKind.Script , Function = inst , Args = (consts is null ? bound : runtimeOnly(bound , consts , 0)).ToList() , Type = inst.ReturnType , Pos = pos
        };
    }

    // ---------- 델리게이트 (함수가 담긴 값) ----------
    BExpr invokeDelegate(BExpr callee , IReadOnlyList<Expr> args , Ctx c , SourcePos pos)
    {
        if (c.Constexpr)
            error(c , pos , $"{constantPlace(c)}에서는 함수 값을 부를수 없습니다." , JyunoErrorCode.NotConstant);
        var t = callee.Type.Find();
        var bound = new BExpr[args.Count];
        if (t is FuncType ft)
        {
            if (ft.Params.Count != args.Count)
            {
                error(c , pos , $"이 함수 값은 인자 {ft.Params.Count}개를 받는데 {args.Count}개를 넣었습니다." , JyunoErrorCode.ArgumentCount);
                return bad(new NameExpr { Name = "" , Pos = pos });
            }
            for (int i = 0 ; i < args.Count ; i++)
                if (!deferred(args[i]))
                    bound[i] = coerce(bindExpr(args[i] , c , expected: ft.Params[i]) , ft.Params[i] , c , args[i].Pos , $"{i + 1}번째 인자");
            for (int i = 0 ; i < args.Count ; i++)
                if (deferred(args[i]))
                    bound[i] = coerce(bindExpr(args[i] , c , expected: ft.Params[i]) , ft.Params[i] , c , args[i].Pos , $"{i + 1}번째 인자");
            return new BCall { Kind = CallKind.Delegate , Target = callee , Args = bound.ToList() , Type = ft.Return , Pos = pos };
        }
        if (t is TypeVar v)
        {
            for (int i = 0 ; i < args.Count ; i++)
                bound[i] = bindExpr(args[i] , c);
            var ret = new TypeVar();
            var fnType = new FuncType(bound.Select(b => b.Type).ToList() , ret);
            if (!Unifier.Unify(v , fnType))
            {
                error(c , pos , "함수가 아닌 값은 호출할수 없습니다." , JyunoErrorCode.TypeMismatch);
                return bad(new NameExpr { Name = "" , Pos = pos });
            }
            return new BCall { Kind = CallKind.Delegate , Target = callee , Args = bound.ToList() , Type = ret , Pos = pos };
        }
        if (callee is not BError)
            error(c , pos , $"'{t.Show()}' 값은 호출할수 없습니다." + (args.Count > 0 ? " (인자 사이의 연산자는 인자 안에 들어갑니다. 호출 결과에 연산하려면 (F x) + 1 처럼 괄호로 감싸세요)" : "") , JyunoErrorCode.TypeMismatch);
        foreach (var a in args)
            bindExpr(a , c);
        return bad(new NameExpr { Name = "" , Pos = pos });
    }

    // ---------- 라이브러리와 호스트 함수 ----------
    BExpr callLibrary(LibraryFunctionSymbol lf , IReadOnlyList<Expr> args , Ctx c , SourcePos pos , JType? expected)
    {
        var bound = new BExpr?[args.Count];
        for (int i = 0 ; i < args.Count ; i++)
            if (!deferred(args[i]))
                bound[i] = bindExpr(args[i] , c);
        // 기본값으로 채워야 하는 것은 뒤에 (똑같이 맞으면 C#처럼 채우지 않는 것)
        var candidates = lf.Overloads.Where(o => o.Variadic || o.Accepts(args.Count)).OrderBy(o => !o.Variadic && o.Parameters.Length > args.Count).ToList();
        if (candidates.Count == 0)
        {
            var counts = string.Join(", " , lf.Overloads.Select(o => (from: o.Required, to: o.Parameters.Length)).Distinct().OrderBy(x => x)
                .Select(x => x.from == x.to ? $"{x.to}" : $"{x.from}~{x.to}"));
            error(c , pos , $"'{lf.FullName}'은(는) 인자 {counts}개를 받는데 {args.Count}개를 넣었습니다." , JyunoErrorCode.ArgumentCount);
            foreach (var (a, i) in args.Select((a , i) => (a, i)))
                if (deferred(a))
                    bindExpr(a , c);
            return bad(new NameExpr { Name = lf.Name , Pos = pos });
        }
        LibraryOverload? best = null;
        int bestScore = -1;
        foreach (var o in candidates)
        {
            int score = applicable(o , bound , args);
            if (score > bestScore)
            {
                best = o;
                bestScore = score;
            }
        }
        // 맞는 오버로드가 없으면 null일수 있는 인자를 null이 아닌 것으로 보고 받을수 있는 것 (기본, 관대),
        // 그 다음은 C 계열의 넓은 숫자 변환(long → int, int → bool 등)으로 받을수 있는 것 (관대)
        List<int>? assumed = null;
        for (int pass = 0 ; best is null && pass < (strict ? 0 : lenient ? 3 : 1) ; pass++)
            foreach (var o in candidates)
            {
                var some = pass == 1 ? null : new List<int>();
                int score = applicable(o , bound , args , loose: pass > 0 , assumed: some);
                if (score > bestScore)
                {
                    best = o;
                    bestScore = score;
                    assumed = some;
                }
            }
        if (assumed is not null)
            foreach (int i in assumed)
                bound[i] = assumeNonNull(bound[i]! , null , c , args[i].Pos , $"'{lf.FullName}'의 {i + 1}번째 인자") ?? bound[i];
        if (best is null)
        {
            var shown = string.Join(", " , bound.Select((b , i) => b is null ? "(함수)" : b.Type.Find().Show()));
            string hint = strict && candidates.Exists(o => applicable(o , bound , args , assumed: new List<int>()) >= 0) ? $" null일수 있는 값입니다. {nullHint}{strictHint}" : "";
            error(c , pos , $"'{lf.FullName}'에 ({shown})를 받는 오버로드가 없습니다.{hint}" , JyunoErrorCode.TypeMismatch);
            foreach (var a in args)
                if (deferred(a))
                    bindExpr(a , c);
            return bad(new NameExpr { Name = lf.Name , Pos = pos });
        }
        if (c.Constexpr && !best.Pure)
            error(c , pos , $"{constantPlace(c)}에서는 '{lf.FullName}'을(를) 부를수 없습니다. (순수 함수가 아님)" , JyunoErrorCode.NotConstant);
        if (changedArg(lf , best) is int changed && changed < bound.Length && bound[changed] is BExpr changedTarget && constantTarget(changedTarget) is VariableSymbol constant)
            error(c , pos , $"constexpr 컬렉션 '{constant.Name}'은(는) 바꿀수 없습니다. ('{lf.FullName}') 변수에 넣으면 복사본이 됩니다. (xs = {constant.Name})" , JyunoErrorCode.ReadOnly);
        var call = new BCall { Kind = CallKind.Library , Library = lf , Overload = best , Method = best.Method , Pos = pos };
        if (best.Variadic)
        {
            for (int i = 0 ; i < args.Count ; i++)
                call.Args.Add(coerce(bound[i] ?? bindExpr(args[i] , c) , PrimType.Object , c , args[i].Pos , $"{i + 1}번째 인자"));
            call.Type = new NullableType(PrimType.Object);
            return call;
        }
        var map = genericMap(best.Method);
        call.TypeArgs = map.Values.ToArray();
        var ps = best.Parameters;
        var paramTypes = ps.Select(p => paramType(p , map)).ToArray();
        var final = new BExpr[ps.Length];
        for (int i = args.Count ; i < ps.Length ; i++)
            final[i] = hostDefault(ps[i] , paramTypes[i] , pos);
        for (int i = 0 ; i < args.Count ; i++)
            if (bound[i] is BExpr b)
                final[i] = coerce(b , paramTypes[i] , c , args[i].Pos , $"'{lf.FullName}'의 {i + 1}번째 인자");
        for (int i = 0 ; i < args.Count ; i++)
            if (bound[i] is null)
                final[i] = coerce(bindExpr(args[i] , c , expected: paramTypes[i]) , paramTypes[i] , c , args[i].Pos , $"'{lf.FullName}'의 {i + 1}번째 인자");
        call.Args = final.ToList();
        call.Type = returnType(best.Method , map);
        return call;
    }

    /// <summary>라이브러리 함수의 반환 타입 (where T : class인 T?는 null 가능 타입)</summary>
    static JType returnType(MethodInfo m , IReadOnlyDictionary<Type , JType>? map)
    {
        var t = Unifier.FromClr(m.ReturnType , map);
        return LibraryLoader.ReturnsNullable(m) ? new NullableType(t) : t;
    }

    /// <summary>라이브러리 매개변수의 타입 (string? 처럼 null을 받는 참조 타입은 null 가능 타입)</summary>
    static JType paramType(ParameterInfo p , IReadOnlyDictionary<Type , JType>? map)
    {
        var t = Unifier.FromClr(p.ParameterType , map);
        if (t is FuncType ft && LibraryLoader.FuncReturnsNullable(p))
            return new FuncType(ft.Params , new NullableType(ft.Return));
        return LibraryLoader.AcceptsNull(p) && t is not NullableType ? new NullableType(t) : t;
    }

    static Dictionary<Type , JType> genericMap(MethodInfo method)
    {
        var map = new Dictionary<Type , JType>();
        if (method.IsGenericMethodDefinition)
        {
            foreach (var g in method.GetGenericArguments())
            {
                var kind = g.GetCustomAttributes(typeof(IntegralAttribute) , false).Length > 0 ? VarKind.Integral
                    : g.GetCustomAttributes(typeof(NumericAttribute) , false).Length > 0 ? VarKind.Numeric
                    : VarKind.Any;
                map[g] = new TypeVar(kind);
            }
        }
        return map;
    }

    // 오버로드가 이 인자들을 받을수 있는지 (점수가 높을수록 잘 맞음, -1이면 안 됨)
    // assumed가 있으면 T를 받는 자리의 T?도 받고 그 번호를 넣음 (null이 아닌 것으로 봄)
    int applicable(LibraryOverload o , BExpr?[] bound , IReadOnlyList<Expr> args , bool loose = false , List<int>? assumed = null)
    {
        if (o.Variadic)
            return 0;
        var ps = o.Parameters;
        var local = new Dictionary<Type , JType>();
        int total = 1;
        for (int i = 0 ; i < bound.Length ; i++)
        {
            var p = ps[i].ParameterType;
            int s;
            if (bound[i] is null)
            {
                // 람다/함수 값: 델리게이트 매개변수에만, 람다는 매개변수 개수도 맞아야 함
                bool del = DelegateTypes.IsFunc(p) || DelegateTypes.IsAction(p);
                if (!del)
                {
                    // 제네릭 매개변수(List.Add의 T)나 object에는 함수 값을 그대로 넣을수 있음
                    if (p.IsGenericParameter && (!local.TryGetValue(p , out var bt) || bt.Find() is TypeVar or FuncType) || p == typeof(object))
                    {
                        total += 1;
                        continue;
                    }
                    return -1;
                }
                int count = DelegateTypes.IsFunc(p) ? p.GetGenericArguments().Length - 1 : (p == typeof(Action) ? 0 : p.GetGenericArguments().Length);
                if (args[i] is LambdaExpr l && l.Params.Count != count)
                    return -1;
                s = 2;
            }
            else
            {
                var a = bound[i]!.Type.Find();
                // string? 매개변수: null 가능 인자는 안쪽 타입으로 맞춤
                bool nullable = LibraryLoader.AcceptsNull(ps[i]);
                if (nullable && a is NullableType na)
                    a = na.Inner.Find();
                s = nullable && a is TypeVar { Nullable: true } ? 1 : match(p , a , local);
                if (s < 0 && loose && looseMatch(p , a , local))
                    s = 0;
                if (s < 0 && assumed is not null && withoutNull(a) is JType some && (match(p , some , local) >= 0 || loose && looseMatch(p , some , local)))
                {
                    s = 0;
                    assumed.Add(i);
                }
            }
            if (s < 0)
                return -1;
            total += s;
        }
        return total;
    }

    /// <summary>null일수 있는 타입에서 null을 뺀 모양 (고르기만 하고 타입은 정하지 않음). null일수 없거나 null뿐이면 null</summary>
    static JType? withoutNull(JType t) => t switch {
        NullableType n => n.Inner,
        TypeVar { Nullable: true , Kind: not VarKind.Any } v => new TypeVar(v.Kind) { Min = v.Min , Max = v.Max },
        _ => null
    };

    /// <summary>C 계열의 넓은 숫자 변환으로만 받을수 있는 인자 (<see cref="Unifier.Arithmetic"/>)</summary>
    static bool looseMatch(Type p , JType a , Dictionary<Type , JType> local)
    {
        // 제네릭 매개변수는 앞 인자로 정해진 타입 (List<int>.Add의 T는 int)
        JType? pj = p.IsGenericParameter ? (local.TryGetValue(p , out var bound) ? bound.Find() : null)
            : p.ContainsGenericParameters ? null : Unifier.FromClr(p , null);
        if (pj is null or TypeVar)
            return false;
        a = a.Find();
        return a is TypeVar v ? Unifier.NumericVar(v) && Unifier.Arithmetic(Unifier.Default(v) , pj) : Unifier.Arithmetic(a , pj);
    }

    int match(Type p , JType a , Dictionary<Type , JType> local)
    {
        a = a.Find();
        if (p.IsGenericParameter)
        {
            bool integral = p.GetCustomAttributes(typeof(IntegralAttribute) , false).Length > 0;
            bool numeric = p.GetCustomAttributes(typeof(NumericAttribute) , false).Length > 0;
            // 숫자만 받는 T에는 null일수 있는 숫자를 넣을수 없음 (앞 인자가 아직 정해지지 않은 상수여도)
            if ((integral || numeric) && a is NullableType or TypeVar { Nullable: true })
                return -1;
            if (local.TryGetValue(p , out var bound))
                return Unifier.SameType(bound , a) || a is TypeVar || bound is TypeVar ? 3
                    : implicitConversion(a , bound) ? 1
                    : structurallyCompatible(a , bound) ? 2 : -1;
            if (integral && !(a is TypeVar tv1 ? Unifier.KindAccepts(tv1 , PrimType.Long) && tv1.Kind != VarKind.RealLit : Unifier.IsIntegral(a)))
                return -1;
            if (numeric && !(a is TypeVar tv2 ? Unifier.KindAccepts(tv2 , PrimType.Double) || Unifier.KindAccepts(tv2 , PrimType.Long) : Unifier.IsNumeric(a)))
                return -1;
            local[p] = a;
            return 3;
        }
        if (p == typeof(object))
            return Unifier.IsVoid(a) ? -1 : 1;
        if (p.ContainsGenericParameters)
        {
            if (p.IsArray)
                return a is ArrayType at ? match(p.GetElementType()! , at.Element , local) : a is TypeVar ? 1 : -1;
            var def = p.GetGenericTypeDefinition();
            var gargs = p.GetGenericArguments();
            if (def == typeof(List<>))
                return a is ListType lt ? match(gargs[0] , lt.Element , local) : a is TypeVar ? 1 : -1;
            if (def == typeof(Nullable<>))
                return a is NullableType nt ? match(gargs[0] , nt.Inner , local) : match(gargs[0] , a , local) >= 0 ? 1 : -1;
            if (DelegateTypes.IsFunc(p) || DelegateTypes.IsAction(p))
            {
                if (a is TypeVar)
                    return 1;
                if (a is not FuncType ft)
                    return -1;
                int expectedCount = DelegateTypes.IsFunc(p) ? gargs.Length - 1 : gargs.Length;
                if (ft.Params.Count != expectedCount)
                    return -1;
                for (int i = 0 ; i < ft.Params.Count ; i++)
                    if (match(gargs[i] , ft.Params[i] , local) < 0)
                        return -1;
                if (DelegateTypes.IsFunc(p) && match(gargs[^1] , ft.Return , local) < 0)
                    return -1;
                return 3;
            }
            // 라이브러리의 제네릭 타입 (Dictionary<K, V> 등)
            if (a is TypeVar)
                return 1;
            if (a is ClrType ct && ct.Definition == def && ct.Args.Count == gargs.Length)
            {
                for (int i = 0 ; i < gargs.Length ; i++)
                    if (match(gargs[i] , ct.Args[i] , local) < 0)
                        return -1;
                return 3;
            }
            return -1;
        }
        var pj = Unifier.FromClr(p , null);
        if (a is TypeVar v)
        {
            if (!Unifier.KindAccepts(v , pj) && !(v.OnFunc is not null && pj is FuncType))
                return -1;
            // 정해지지 않은 상수는 기본 타입(long/double)을 받는 오버로드를 고름
            return Unifier.SameType(Unifier.Default(v) , pj) ? 2 : 1;
        }
        if (Unifier.SameType(a , pj))
            return 3;
        if (implicitConversion(a , pj))
            return 1;
        // List<var> 처럼 안에 변수가 있는 구조
        if (structurallyCompatible(a , pj))
            return 2;
        return -1;
    }

    static bool structurallyCompatible(JType a , JType b)
    {
        a = a.Find();
        b = b.Find();
        if (a is TypeVar || b is TypeVar)
            return true;
        return (a, b) switch {
            (ListType x, ListType y) => structurallyCompatible(x.Element , y.Element),
            (ArrayType x, ArrayType y) => structurallyCompatible(x.Element , y.Element),
            (NullableType x, NullableType y) => structurallyCompatible(x.Inner , y.Inner),
            (FuncType x, FuncType y) => x.Params.Count == y.Params.Count
                && x.Params.Zip(y.Params , structurallyCompatible).All(s => s) && structurallyCompatible(x.Return , y.Return),
            (ClrType x, ClrType y) => x.Definition == y.Definition && x.Args.Count == y.Args.Count && x.Args.Zip(y.Args , structurallyCompatible).All(s => s),
            _ => Unifier.SameType(a , b)
        };
    }

    // ---------- 함수 값 :F ----------
    BExpr bindFuncRef(FuncRefExpr fr , Ctx c , JType? expected)
    {
        if (fr.Target is not (NameExpr or MemberExpr))
        {
            error(c , fr.Pos , "':' 뒤에는 함수 이름이 필요합니다.");
            return bad(fr);
        }
        var eft = expectedFunc(expected);
        // :p.Move — 값의 메서드 (왼쪽이 네임스페이스나 타입이 아니면)
        if (fr.Target is MemberExpr { NullConditional: false } member)
        {
            var targetSym = tryResolveSymbol(member.Target , c);
            // 왼쪽 이름이 없으면 오류는 이미 넣었음 (아래에서 다시 찾으면 같은 오류가 두번)
            if (resolveFailed)
            {
                resolveFailed = false;
                return bad(fr);
            }
            if (targetSym is not (NamespaceSymbol or TypeSymbol))
                return boundMethodValue(member.Target , member.Name , c , eft , fr.Pos , member.TypeArgs);
        }
        var sym = tryResolveSymbol(fr.Target , c);
        if (resolveFailed)
            return bad(fr);
        if (sym is null)
        {
            error(c , fr.Pos , "':' 뒤에는 함수 이름이나 함수가 담긴 변수가 필요합니다.");
            return bad(fr);
        }
        if (sym is not FunctionSymbol { Owner: not null } and not FunctionSymbol { TypeParams: not null } and not TypeSymbol
            && !noTypeArgs(typeArgsOf(fr.Target) , sym.Name , c , fr.Pos))
            return bad(fr);
        switch (sym)
        {
            case FunctionSymbol { Owner: not null } method:
            {
                // 메서드 안의 :Move 는 :this.Move
                var self = thisRead(c , fr.Pos);
                return self is null ? bad(fr) : methodValue(self , method , c , eft , fr.Pos , typeArgsOf(fr.Target));
            }
            case TypeSymbol t:
                error(c , fr.Pos , $"'{t.FullName}'은(는) 타입이라서 함수 값으로 쓸수 없습니다. 람다를 쓰세요.");
                return bad(fr);
            case FieldSymbol fs:
            {
                var self = thisRead(c , fr.Pos);
                return self is null || !checkAccess(fs , c , fr.Pos) ? bad(fr) : field(self , fs , false , fr.Pos);
            }
            case ScriptPropertySymbol prop:
            {
                var self = thisRead(c , fr.Pos);
                return self is null ? bad(fr) : readProperty(self , prop , Array.Empty<Expr>() , c , fr.Pos);
            }
            case FunctionSymbol { TypeParams: not null } gf:
                return genericFuncValue(gf , typeArgsOf(fr.Target) , eft , c , fr.Pos);
            case FunctionSymbol f:
            {
                ensureSignature(f);
                if (c.Constexpr)
                    error(c , fr.Pos , $"{constantPlace(c)}에서는 함수 값을 쓸수 없습니다." , JyunoErrorCode.NotConstant);
                if (constParamValue(f , c , fr.Pos))
                    return bad(fr);
                int n = f.DeclaredParams.Length;
                if (!f.Generic)
                {
                    var inst = getInstance(f , Array.Empty<JType>() , c , fr.Pos);
                    return new BFuncValue { Function = inst , Type = inst.FuncType , Pos = fr.Pos };
                }
                if (eft is not null && eft.Params.Count == n)
                {
                    var inst = getInstance(f , eft.Params , c , fr.Pos);
                    return new BFuncValue { Function = inst , Type = inst.FuncType , Pos = fr.Pos };
                }
                // 타입은 넘기는 자리(나중에 호출하는 곳)에서 정해짐
                var v = new TypeVar();
                var node = new BFuncValue { Type = v , Pos = fr.Pos };
                var unit = c.Unit;
                v.OnFunc = new() { ft => {
                    if (ft.Params.Count != n)
                    {
                        error(unit , fr.Pos , $"'{f.Name}'은(는) 인자 {n}개를 받는데 함수 값은 {ft.Params.Count}개로 쓰였습니다." , JyunoErrorCode.ArgumentCount);
                        return;
                    }
                    var inst = getInstance(f , ft.Params , c , fr.Pos);
                    node.Function = inst;
                    for (int i = 0 ; i < n ; i++)
                        if (!Unifier.Unify(ft.Params[i] , inst.ParamTypes[i]))
                            error(unit , fr.Pos , $"'{f.Name}'의 {i + 1}번째 매개변수 타입이 맞지 않습니다." , JyunoErrorCode.TypeMismatch);
                    if (!Unifier.Unify(ft.Return , inst.ReturnType))
                        error(unit , fr.Pos , $"'{f.Name}'의 반환 타입이 맞지 않습니다." , JyunoErrorCode.TypeMismatch);
                } };
                return node;
            }
            case LibraryFunctionSymbol lf:
                return libraryFuncValue(lf , eft , c , fr.Pos);
            case VariableSymbol or PropertySymbol:
                return rawValue(sym , fr.Target , c);
            default:
                error(c , fr.Pos , "':' 뒤에는 함수 이름이 필요합니다.");
                return bad(fr);
        }
    }

    /// <summary><c>:p.Move</c>: p를 지금 계산해서 붙잡은 함수 값</summary>
    BExpr boundMethodValue(Expr target , string name , Ctx c , FuncType? eft , SourcePos pos , IReadOnlyList<TypeSyntax>? typeArgs = null)
    {
        var receiver = bindExpr(target , c);
        if (receiver is BError)
            return receiver;
        if (Unifier.UserOf(receiver.Type) is not TypeSymbol t || receiver.Type.Find() is NullableType)
        {
            error(c , pos , receiver.Type.Find() is NullableType
                ? $"null일수 있는 값의 메서드는 함수 값으로 쓸수 없습니다. null을 먼저 확인하세요."
                : $"':' 뒤의 '{name}'은(는) 클래스, 구조체, 인터페이스 값의 메서드여야 합니다. ('{receiver.Type.Find().Show()}'의 멤버는 람다로 감싸세요)" , JyunoErrorCode.NullableValue);
            return bad(new NameExpr { Name = name , Pos = pos });
        }
        ensureResolved(t);
        if (t.FieldMap.ContainsKey(name) && !noTypeArgs(typeArgs , name , c , pos))
            return bad(new NameExpr { Name = name , Pos = pos });
        if (t.FieldMap.TryGetValue(name , out var f))
        {
            // 함수가 담긴 필드는 그 값
            if (!checkAccess(f , c , pos))
                return bad(new NameExpr { Name = name , Pos = pos });
            return field(receiver , f , false , pos);
        }
        if (t.Properties.ContainsKey(name))
        {
            error(c , pos , $"'{name}'은(는) 프로퍼티라서 함수 값으로 쓸수 없습니다. 람다 {{ => x.{name} }}를 쓰세요.");
            return bad(new NameExpr { Name = name , Pos = pos });
        }
        if (!t.Methods.TryGetValue(name , out var m) || m.Property is not null)
        {
            error(c , pos , $"'{t.FullName}'에 메서드 '{name}'이(가) 없습니다." , JyunoErrorCode.UndefinedName);
            return bad(new NameExpr { Name = name , Pos = pos });
        }
        return checkAccess(m , c , pos) ? methodValue(receiver , m , c , eft , pos , typeArgs) : bad(new NameExpr { Name = name , Pos = pos });
    }

    /// <summary>제네릭이 아닌 이름(필드, 변수, 라이브러리 함수 등)에 타입 인자를 적었으면 오류 (적지 않았으면 true)</summary>
    bool noTypeArgs(IReadOnlyList<TypeSyntax>? typeArgs , string name , Ctx c , SourcePos pos)
    {
        if (typeArgs is null)
            return true;
        error(c , pos , $"'{name}'은(는) 제네릭 함수나 타입이 아니라서 타입 인자를 쓸수 없습니다.");
        return false;
    }

    /// <summary>이름 뒤에 적은 타입 인자 <c>Max&lt;int&gt;</c>, <c>b.Map&lt;string&gt;</c> (없으면 null)</summary>
    static IReadOnlyList<TypeSyntax>? typeArgsOf(Expr e) => e switch {
        NameExpr n => n.TypeArgs,
        MemberExpr m => m.TypeArgs,
        _ => null
    };

    /// <summary>
    /// 메서드를 함수 값으로: <c>({ $self => { a, b => $self.M a b } }) receiver</c>.
    /// 받는 값은 만든 순간의 것이고 (인자로 넘기므로 구조체는 복사본), 클래스와 인터페이스는 가상 함수로 부름
    /// </summary>
    BExpr methodValue(BExpr receiver , FunctionSymbol m , Ctx c , FuncType? eft , SourcePos pos , IReadOnlyList<TypeSyntax>? typeArgs = null)
    {
        if (c.Constexpr)
            error(c , pos , $"{constantPlace(c)}에서는 함수 값을 쓸수 없습니다." , JyunoErrorCode.NotConstant);
        if (constParamValue(m , c , pos))
            return bad(new NameExpr { Name = m.Name , Pos = pos });
        int n = m.DeclaredParams.Length - 1;
        FuncType inner;
        if (typeArgs is not null && m.TypeParams is null)
        {
            error(c , pos , $"'{m.Name}'은(는) 제네릭 메서드가 아니라서 타입 인자를 쓸수 없습니다.");
            return bad(new NameExpr { Name = m.Name , Pos = pos });
        }
        if (typeArgs is not null)
        {
            // :b.Map<string>: 타입 인자를 넣은 인스턴스의 타입
            if (typeArgs.Count != m.TypeParams!.Count)
            {
                error(c , pos , $"'{m.Name}'에는 타입 인자 {m.TypeParams.Count}개가 필요합니다." , JyunoErrorCode.ArgumentCount);
                return bad(new NameExpr { Name = m.Name , Pos = pos });
            }
            if (genericInstance(m , typeArgs.Select(a => resolveType(a , c.Unit , c.Namespace)).ToArray() , c , pos) is not FunctionInstance gi)
                return bad(new NameExpr { Name = m.Name , Pos = pos });
            inner = new FuncType(gi.ParamTypes.Skip(1).ToList() , gi.ReturnType);
        }
        else if (eft is not null && eft.Params.Count == n)
            inner = eft;
        else if (m.DeclaredParams.Skip(1).All(p => p is not null))
            inner = new FuncType(m.DeclaredParams.Skip(1).Select(p => p!).ToList() , m.DeclaredReturn ?? new TypeVar());
        else
        {
            error(c , pos , eft is not null
                ? $"'{m.Name}'은(는) 인자 {n}개를 받는데 함수 값은 {eft.Params.Count}개로 쓰였습니다."
                : m.TypeParams is not null
                ? $"제네릭 메서드 '{m.Name}'의 함수 값은 타입 인자를 적거나 (:x.{m.Name}<int>) 넘기는 자리에 함수 타입이 있어야 합니다."
                : $"'{m.Name}'의 매개변수에 타입이 없어서 함수 값의 타입을 정할수 없습니다. 넘기는 자리에 타입을 적거나 람다를 쓰세요." , JyunoErrorCode.CannotInfer);
            return bad(new NameExpr { Name = m.Name , Pos = pos });
        }
        const string self = "$self";
        var names = Enumerable.Range(0 , n).Select(i => "$arg" + i).ToList();
        var call = new CallExpr {
            Callee = new MemberExpr { Target = new NameExpr { Name = self , Pos = pos } , Name = m.Name , TypeArgs = typeArgs , Pos = pos } ,
            Args = names.Select(a => (Expr)new NameExpr { Name = a , Pos = pos }).ToList() , Pos = pos
        };
        var innerLambda = new LambdaExpr {
            Params = names.Select(a => new Param { Name = a , Pos = pos }).ToList() ,
            Body = new BlockStmt { Statements = new Stmt[] { new ExprStmt { Expr = n == 0 ? call.Callee : call , Pos = pos } } , Pos = pos , End = pos } ,
            Pos = pos
        };
        var outerLambda = new LambdaExpr {
            Params = new[] { new Param { Name = self , Pos = pos } } ,
            Body = new BlockStmt { Statements = new Stmt[] { new ExprStmt { Expr = innerLambda , Pos = pos } } , Pos = pos , End = pos } ,
            Pos = pos
        };
        var outerType = new FuncType(new List<JType> { receiver.Type } , inner);
        var outer = bindLambda(outerLambda , c , outerType);
        if (!Unifier.Unify(outer.Type , outerType))
            error(c , pos , $"'{m.Name}'을(를) 함수 값으로 만들수 없습니다.");
        return new BCall { Kind = CallKind.Delegate , Target = outer , Args = new List<BExpr> { receiver } , Type = inner , Pos = pos };
    }

    BExpr libraryFuncValue(LibraryFunctionSymbol lf , FuncType? eft , Ctx c , SourcePos pos)
    {
        // 실행 문맥을 받는 호스트 함수(델리게이트)는 함수 값으로 만들지 못함 (실행 엔진이 문맥을 묶을수 없음)
        var usable = lf.Overloads.Where(o => !o.Variadic && !o.Shape && !(o.Target is not null && o.NeedsContext)).ToList();
        if (c.Constexpr)
            error(c , pos , $"{constantPlace(c)}에서는 함수 값을 쓸수 없습니다." , JyunoErrorCode.NotConstant);
        LibraryOverload? chosen = null;
        if (eft is not null)
        {
            int best = -1;
            foreach (var o in usable.Where(o => o.Parameters.Length == eft.Params.Count))
            {
                var local = new Dictionary<Type , JType>();
                int score = 0;
                for (int i = 0 ; i < eft.Params.Count && score >= 0 ; i++)
                {
                    int s = match(o.Parameters[i].ParameterType , eft.Params[i] , local);
                    score = s < 0 ? -1 : score + s;
                }
                if (score > best)
                {
                    best = score;
                    chosen = o;
                }
            }
        }
        else if (usable.Count == 1)
            chosen = usable[0];
        if (chosen is null)
        {
            error(c , pos , usable.Count == 0
                ? lf.Overloads.Any(o => o.Target is not null && o.NeedsContext)
                    ? $"'{lf.FullName}'은(는) 실행 문맥(ExecContext)을 받는 호스트 함수라서 함수 값으로 쓸수 없습니다. 람다로 감싸서 넘기세요."
                    : $"'{lf.FullName}'은(는) 함수 값으로 쓸수 없습니다."
                : $"'{lf.FullName}'은(는) 오버로드가 여럿이라 함수 값의 타입을 정할수 없습니다. 넘기는 자리에 타입이 있어야 합니다." , JyunoErrorCode.CannotInfer);
            return new BError { Type = new TypeVar() , Pos = pos };
        }
        var map = genericMap(chosen.Method);
        var ps = chosen.Parameters.Select(p => paramType(p , map)).ToList();
        var ret = returnType(chosen.Method , map);
        return new BFuncValue { Library = lf , Overload = chosen , Method = chosen.Method , TypeArgs = map.Values.ToArray() , Type = new FuncType(ps , ret) , Pos = pos };
    }

    /// <summary>받는 자리의 함수 타입 (<c>Func&lt;int, int&gt;?</c>면 안쪽)</summary>
    static FuncType? expectedFunc(JType? expected) => expected is null ? null : Unifier.Underlying(expected) as FuncType;

    // ---------- 람다 ----------
    BExpr bindLambda(LambdaExpr l , Ctx c , JType? expected)
    {
        if (c.Constexpr)
            error(c , l.Pos , $"{constantPlace(c)}에서는 람다를 쓸수 없습니다." , JyunoErrorCode.NotConstant);
        rejectConstParams(c.Unit , l.Params , "람다");
        var eft = expectedFunc(expected);
        if (eft is not null && eft.Params.Count != l.Params.Count)
            eft = null;
        var ret = eft?.Return ?? new TypeVar();
        var body = new BodyInfo { IsLambda = true , Parent = c.Body , Unit = c.Unit , Return = ret , Name = "람다" };
        var scope = new Scope(c.Scope , body);
        var lc = c.Copy();
        lc.Body = body;
        lc.Scope = scope;
        lc.BodyScope = scope;
        lc.Loops = 0;
        lc.InFinally = false;
        lc.HasValueReturn = false;
        lc.CatchVariable = null;
        lc.InCtor = false;
        if (c.Reassigned is not null && c.Narrowed is not null)
            lc.Narrowed = c.Narrowed.Where(p => !p.Key.IsVariable || !c.Reassigned.Contains(p.Key)).ToDictionary(p => p.Key , p => p.Value);
        var node = new BLambda { Body = body , Return = ret , Pos = l.Pos };
        var types = new List<JType>();
        for (int i = 0 ; i < l.Params.Count ; i++)
        {
            var p = l.Params[i];
            JType t;
            if (p.Type is not null)
            {
                t = resolveType(p.Type , c.Unit , c.Namespace);
                if (eft is not null && !Unifier.Unify(t , eft.Params[i]))
                    error(c , p.Pos , $"람다의 매개변수 '{p.Name}'의 타입이 넘기는 자리의 타입 '{eft.Params[i].Find().Show()}'와(과) 맞지 않습니다." , JyunoErrorCode.TypeMismatch);
            }
            else
                t = eft?.Params[i] ?? new TypeVar();
            if (scope.Vars.ContainsKey(p.Name))
                error(c , p.Pos , $"매개변수 '{p.Name}'이(가) 두번 있습니다." , JyunoErrorCode.DuplicateName);
            var v = new VariableSymbol { Name = p.Name , Scope = VarScope.Param , Type = t , Owner = body , Pos = p.Pos , Unit = c.Unit };
            scope.Vars[p.Name] = v;
            body.Locals.Add(v);
            node.Params.Add(v);
            types.Add(t);
        }
        var block = new BBlock { Line = l.Pos.Line };
        // 식 하나면 그 값이 반환값
        if (expressionBody(l.Body) is ExprStmt es)
            bindExpressionBody(es , block , lc , "람다");
        else
        {
            collectLater(l.Body.Statements , scope , nested: true);
            bindStatements(l.Body.Statements , block , lc , topLevel: false);
            finishReturns(lc , l.Body , auto: ret.Find() is TypeVar , l.Pos , "람다");
        }
        node.Block = block;
        node.Type = new FuncType(types , ret);
        return node;
    }
}

/// <summary>이미 검사한 식 (멤버 호출의 받는 값을 인자 자리에 넣을 때)</summary>
sealed class PreboundExpr : Expr
{
    public required BExpr Bound { get; init; }
}
