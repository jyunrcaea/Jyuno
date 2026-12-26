using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Jyuno.Execution;
using Jyuno.Semantics;

namespace Jyuno.Library;

/// <summary>.NET의 정적 클래스와 델리게이트를 스크립트의 네임스페이스에 넣음</summary>
static class LibraryLoader
{
    /// <summary>라이브러리 클래스에서 리플렉션으로 읽는 멤버 (트리밍이 지우지 않도록)</summary>
    public const DynamicallyAccessedMemberTypes Members =
        DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties;

    /// <summary>점으로 나눈 이름의 네임스페이스 (없으면 만듦)</summary>
    public static NamespaceSymbol GetNamespace(NamespaceSymbol root , IEnumerable<string> parts)
    {
        var ns = root;
        foreach (var part in parts)
        {
            if (ns.Members.TryGetValue(part , out var existing))
            {
                if (existing is not NamespaceSymbol inner)
                    throw new ArgumentException($"'{part}'은(는) 이미 네임스페이스가 아닌 이름입니다.");
                ns = inner;
                continue;
            }
            var created = new NamespaceSymbol { Name = part , Parent = ns , Reserved = ns == root && part == "Jyuno" || ns.Reserved };
            ns.Members[part] = created;
            ns = created;
        }
        return ns;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<(MemberInfo, int) , bool> nullableParams = new();

    /// <summary>참조 타입 매개변수가 null을 받는지 (C#의 string? 같은 nullable 주석)</summary>
    public static bool AcceptsNull(ParameterInfo p)
    {
        return plainReference(p.ParameterType) && nullableParams.GetOrAdd((p.Member, p.Position) , _ => annotatedNull(p));
    }

    // object는 원래 null을 받음
    static bool plainReference(Type t) => !t.IsValueType && !t.IsGenericParameter && !t.ContainsGenericParameters && t != typeof(object);

    /// <summary>C#의 string? 처럼 ?가 붙은 참조 타입의 매개변수나 반환값인지</summary>
    static bool annotatedNull(ParameterInfo p)
    {
        byte? flag = nullableFlag(p.CustomAttributes , "NullableAttribute");
        for (MemberInfo? m = p.Member ; flag is null && m is not null ; m = m.DeclaringType)
            flag = nullableFlag(m.CustomAttributes , "NullableContextAttribute");
        return flag == 2;
    }

    static readonly System.Collections.Concurrent.ConcurrentDictionary<MemberInfo , bool> nullableReturns = new();
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(MemberInfo, int) , bool> nullableFuncReturns = new();

    /// <summary>where T : class인 제네릭 매개변수 T 자리가 T? (C#의 nullable 주석)</summary>
    static bool nullableGeneric(Type t , IEnumerable<CustomAttributeData> attributes , MemberInfo member , int position)
    {
        if (!t.IsGenericParameter || (t.GenericParameterAttributes & GenericParameterAttributes.ReferenceTypeConstraint) == 0)
            return false;
        var flags = nullableFlags(attributes);
        // 바이트 하나면 모든 자리, 배열이면 타입을 앞에서부터 센 자리
        byte? flag = flags is null ? null : flags.Length == 1 ? flags[0] : position < flags.Length ? flags[position] : null;
        for (MemberInfo? m = member ; flag is null && m is not null ; m = m.DeclaringType)
            flag = nullableFlag(m.CustomAttributes , "NullableContextAttribute");
        return flag == 2;
    }

    /// <summary>
    /// 반환값이 스크립트에 T?로 보이는지: where T : class인 T? (TryHead 같은 참조 타입 쪽 오버로드), 기본 라이브러리의 string? (Console.ReadLine).
    /// 호스트가 등록한 함수의 string?는 string으로 보임 (델리게이트에는 주석이 없을 때가 많음). 표시한 멤버(<see cref="JyunoMemberAttribute"/>)의 ?는 그대로 T?
    /// </summary>
    public static bool ReturnsNullable(MethodInfo m) => nullableReturns.GetOrAdd(m , _ =>
        nullableGeneric(m.ReturnType , m.ReturnParameter.CustomAttributes , m , 0)
        || (m.Module == typeof(LibraryLoader).Module || !m.IsStatic) && plainReference(m.ReturnType) && m.ReturnType != typeof(void) && annotatedNull(m.ReturnParameter));

    /// <summary>Func&lt;..., U?&gt; 매개변수 (U는 where U : class): 함수가 U?를 돌려줌</summary>
    public static bool FuncReturnsNullable(ParameterInfo p)
    {
        var t = p.ParameterType;
        if (!DelegateTypes.IsFunc(t))
            return false;
        var args = t.GetGenericArguments();
        // 타입 인자가 모두 제네릭 매개변수면 nullable 주석은 [Func, 인자들...] 순서
        if (!args.All(a => a.IsGenericParameter))
            return false;
        return nullableFuncReturns.GetOrAdd((p.Member, p.Position) , _ => nullableGeneric(args[^1] , p.CustomAttributes , p.Member , args.Length));
    }

    static byte[]? nullableFlags(IEnumerable<CustomAttributeData> attributes)
    {
        foreach (var a in attributes)
        {
            if (a.AttributeType.Namespace != "System.Runtime.CompilerServices" || a.AttributeType.Name != "NullableAttribute" || a.ConstructorArguments.Count != 1)
                continue;
            var value = a.ConstructorArguments[0].Value;
            if (value is byte b)
                return new[] { b };
            if (value is IReadOnlyCollection<CustomAttributeTypedArgument> list)
                return list.Select(x => x.Value is byte v ? v : (byte)0).ToArray();
        }
        return null;
    }

    static byte? nullableFlag(IEnumerable<CustomAttributeData> attributes , string name)
    {
        foreach (var a in attributes)
        {
            if (a.AttributeType.Namespace != "System.Runtime.CompilerServices" || a.AttributeType.Name != name || a.ConstructorArguments.Count != 1)
                continue;
            var value = a.ConstructorArguments[0].Value;
            if (value is byte b)
                return b;
            if (value is IReadOnlyCollection<CustomAttributeTypedArgument> list && list.Count > 0 && list.First().Value is byte first)
                return first;
        }
        return null;
    }

    static (NamespaceSymbol ns, string name) split(NamespaceSymbol root , string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
            throw new ArgumentException("이름이 비었습니다.");
        var parts = fullName.Split('.');
        foreach (var p in parts)
            if (!validName(p))
                throw new ArgumentException($"'{fullName}'은(는) 쓸수 없는 이름입니다." + (Syntax.Lexer.Keywords.Contains(p) ? $" ('{p}'은(는) Jyuno의 예약어)" : ""));
        return (GetNamespace(root , parts.Take(parts.Length - 1)), parts[^1]);
    }

    static bool validName(string s) => s.Length > 0 && (char.IsLetter(s[0]) || s[0] == '_') && s.All(c => char.IsLetterOrDigit(c) || c == '_')
        && !Syntax.Lexer.Keywords.Contains(s);

    /// <summary>정적 클래스의 public static 메서드, 상수, 프로퍼티를 넣음</summary>
    /// <param name="registry">값의 타입에 묶인 것 (멤버 호출, 타입 이름, 연산자, 인덱서, for)</param>
    public static void AddType(NamespaceSymbol root , [DynamicallyAccessedMembers(Members)] Type type , bool host , TypeRegistry registry)
    {
        var attr = type.GetCustomAttribute<JyunoNamespaceAttribute>();
        string nsName = attr?.Name ?? type.Name;
        var ns = GetNamespace(root , nsName.Split('.'));
        var extensions = registry.Extensions;
        foreach (var ext in type.GetCustomAttributes<JyunoExtendsAttribute>())
        {
            var key = ExtensionKey(ext.Type);
            if (!extensions.TryGetValue(key , out var list))
                extensions[key] = list = new();
            if (!list.Contains(ns.FullName))
                list.Add(ns.FullName);
        }
        foreach (var named in type.GetCustomAttributes<JyunoTypeAttribute>())
            registry.AddName(named.Name ?? stripArity(named.Type.Name) , named.Type , host);
        bool pureClass = type.GetCustomAttribute<PureAttribute>() is not null;
        foreach (var d in describe(type , host))
        {
            var overload = new LibraryOverload {
                Method = d.Method , Host = host , Pure = pureClass || d.Pure , NeedsContext = d.NeedsContext , Shape = d.Shape ,
            };
            if (!d.Hidden)
                addOverload(ns , d.Method.Name , overload);
            if (d.Operators.Length > 0 || d.Indexer || d.ForEach)
                register(registry , ns , d , overload);
        }
        foreach (var f in type.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (Unifier.FromClr(f.FieldType) is null)
                continue;
            // 읽기/쓰기 함수는 처음 쓸 때 만듦 (MakeGetter): 시작할 때 실행 중 제네릭 생성을 하지 않음 (NativeAOT)
            var prop = new PropertySymbol { Name = f.Name , FullName = ns.FullName + "." + f.Name , Type = Unifier.FromClr(f.FieldType , null) , Member = f };
            if (f.IsLiteral || f.IsInitOnly)
            {
                prop.IsConstant = f.IsLiteral || pureClass;
                prop.Constant = f.GetValue(null);
            }
            put(ns , f.Name , prop);
        }
        foreach (var p in type.GetProperties(BindingFlags.Public | BindingFlags.Static))
        {
            if (p.GetIndexParameters().Length > 0 || p.GetMethod is null || !p.GetMethod.IsPublic)
                continue;
            put(ns , p.Name , new PropertySymbol { Name = p.Name , FullName = ns.FullName + "." + p.Name , Type = Unifier.FromClr(p.PropertyType , null) , Member = p });
        }
    }

    // 메서드의 특성을 읽은 것. 특성은 느리게 읽히므로 Jyuno의 라이브러리는 한번만 읽음 (호스트의 타입은 언로드할수 있게 붙잡지 않음)
    sealed record Described(MethodInfo Method , bool Hidden , bool Pure , bool NeedsContext , bool Shape , string[] Operators , bool Indexer , bool ForEach);

    static readonly ConcurrentDictionary<Type , Described[]> described = new();

    static Described[] describe([DynamicallyAccessedMembers(Members)] Type type , bool host)
    {
        if (described.TryGetValue(type , out var known))
            return known;
        var list = new List<Described>();
        foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.Static))
        {
            // 숨긴 함수는 이름 없이 연산자, 인덱서, for로만 쓸수 있음
            bool hidden = m.GetCustomAttribute<HiddenAttribute>() is not null;
            var operators = m.GetCustomAttributes<JyunoOperatorAttribute>().Select(o => o.Op).ToArray();
            bool indexer = m.GetCustomAttribute<JyunoIndexerAttribute>() is not null , each = m.GetCustomAttribute<JyunoForEachAttribute>() is not null;
            if (m.IsSpecialName || hidden && operators.Length == 0 && !indexer && !each || !supported(m))
                continue;
            var ps = m.GetParameters();
            bool context = ps.Length > 0 && ps[0].ParameterType == typeof(ExecContext);
            int k = context ? 1 : 0;
            bool shape = ps.Length > k && ps[k].ParameterType == typeof(TypeShape);
            if (shape && !(m.IsGenericMethodDefinition && m.GetGenericArguments().Length >= 1))
                throw new ArgumentException($"'{m.Name}'의 TypeShape 매개변수는 제네릭 메서드에서만 쓸수 있습니다. (첫 타입 인자의 모양)");
            list.Add(new(m , hidden , m.GetCustomAttribute<PureAttribute>() is not null , context , shape , operators , indexer , each));
        }
        var array = list.ToArray();
        if (!host)
            described.TryAdd(type , array);
        return array;
    }

    static string stripArity(string name)
    {
        int i = name.IndexOf('`');
        return i < 0 ? name : name.Substring(0 , i);
    }

    // 연산자, 인덱서, for로 쓰는 함수
    static void register(TypeRegistry registry , NamespaceSymbol ns , Described d , LibraryOverload overload)
    {
        var m = d.Method;
        var ps = overload.Parameters;
        string full = ns.FullName + "." + m.Name;
        foreach (string op in d.Operators)
        {
            bool unary = op.EndsWith("x");
            if (ps.Length != (unary ? 1 : 2) || m.ReturnType == typeof(void))
                throw new ArgumentException($"연산자 함수 '{full}'은(는) 매개변수가 {(unary ? 1 : 2)}개이고 값을 돌려주어야 합니다.");
            registry.AddOperator(op , ps[0].ParameterType , overload , ns.FullName);
            if (!unary && ExtensionKey(ps[1].ParameterType) != ExtensionKey(ps[0].ParameterType))
                registry.AddOperator(op , ps[1].ParameterType , overload , ns.FullName);
        }
        if (d.Indexer)
        {
            if (ps.Length == 2 && m.ReturnType != typeof(void))
                TypeRegistry.AddTo(registry.Getters , ps[0].ParameterType , overload , full);
            else if (ps.Length == 3 && m.ReturnType == typeof(void))
                TypeRegistry.AddTo(registry.Setters , ps[0].ParameterType , overload , full);
            else
                throw new ArgumentException($"인덱서 함수 '{full}'은(는) (값, 인덱스) → 원소 또는 (값, 인덱스, 원소) → void여야 합니다.");
        }
        if (d.ForEach)
        {
            var rt = m.ReturnType;
            bool list = rt.IsArray || rt.IsGenericType && rt.GetGenericTypeDefinition() == typeof(List<>);
            if (ps.Length != 1 || !list)
                throw new ArgumentException($"for 함수 '{full}'은(는) 매개변수가 하나이고 리스트나 배열을 돌려주어야 합니다.");
            TypeRegistry.AddTo(registry.ForEach , ps[0].ParameterType , overload , full);
        }
    }

    /// <summary>멤버 호출을 찾는 타입 (리스트는 List&lt;&gt;, 배열은 Array)</summary>
    public static Type ExtensionKey(Type t)
    {
        if (t.IsArray)
            return typeof(Array);
        if (t.IsGenericType)
            return t.GetGenericTypeDefinition();
        if (t.IsByRef)
            return ExtensionKey(t.GetElementType()!);
        return t;
    }

    static bool supported(MethodInfo m)
    {
        var ps = m.GetParameters();
        if (ps.Length > DelegateTypes.MaxParams)
            return false;
        foreach (var p in ps)
            if (p.ParameterType.IsByRef || p.IsOut || p.ParameterType.IsPointer)
                return false;
        return !m.ReturnType.IsByRef && !m.ReturnType.IsPointer;
    }

    static void addOverload(NamespaceSymbol ns , string name , LibraryOverload overload)
    {
        if (ns.Members.TryGetValue(name , out var existing))
        {
            if (existing is LibraryFunctionSymbol lf)
            {
                // 매개변수가 같은 오버로드는 바꿈 (나중에 넣은 것이 남음)
                lf.Overloads.RemoveAll(o => sameSignature(o , overload));
                lf.Overloads.Add(overload);
                return;
            }
        }
        var sym = new LibraryFunctionSymbol { Name = name , FullName = ns.FullName + "." + name };
        sym.Overloads.Add(overload);
        put(ns , name , sym);
    }

    static bool sameSignature(LibraryOverload a , LibraryOverload b)
    {
        if (a.Variadic || b.Variadic)
            return a.Variadic && b.Variadic;
        var pa = a.Parameters;
        var pb = b.Parameters;
        if (pa.Length != pb.Length)
            return false;
        if (a.Method.IsGenericMethodDefinition || b.Method.IsGenericMethodDefinition)
            return false;
        for (int i = 0 ; i < pa.Length ; i++)
            if (pa[i].ParameterType != pb[i].ParameterType)
                return false;
        return true;
    }

    static void put(NamespaceSymbol ns , string name , Symbol sym)
    {
        if (ns.Members.TryGetValue(name , out var existing) && existing is NamespaceSymbol)
            throw new ArgumentException($"'{ns.FullName}.{name}'은(는) 이미 네임스페이스입니다.");
        sym.Name = name;
        ns.Members[name] = sym;
    }

    /// <summary>호스트 함수 (델리게이트)</summary>
    public static void AddFunction(NamespaceSymbol root , string fullName , Delegate function , bool pure)
    {
        var (ns, name) = split(root , fullName);
        var m = function.Method;
        var ps = m.GetParameters();
        if (ps.Length > DelegateTypes.MaxParams)
            throw new ArgumentException($"매개변수는 {DelegateTypes.MaxParams}개까지입니다.");
        if (!supported(m) || m.ContainsGenericParameters)
            throw new ArgumentException("ref/out 매개변수나 열린 제네릭 메서드는 넣을수 없습니다.");
        // Func/Action이 아닌 델리게이트는 같은 모양의 Func/Action으로
        // (이미 Func/Action이면 타입을 만들지 않고 모양만 비교: NativeAOT에서 실행 중 제네릭 생성을 하지 않음)
        var types = ps.Select(p => p.ParameterType).ToList();
        if (!isStandardDelegate(function.GetType() , types , m.ReturnType))
        {
            // 델리게이트 타입을 실행 중에 만들어야 함 (NativeAOT에서는 상수 false라서 이 코드가 빠짐)
            if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
                throw new ArgumentException($"NativeAOT에서는 Func, Action 델리게이트만 넣을수 있습니다. ('{fullName}': {function.GetType().Name})");
            Type delegateType = m.ReturnType == typeof(void)
                ? (types.Count == 0 ? typeof(Action) : DelegateTypes.Action(types.Count).MakeGenericType(types.ToArray()))
                : DelegateTypes.Func(types.Count).MakeGenericType(types.Append(m.ReturnType).ToArray());
            function = Delegate.CreateDelegate(delegateType , function.Target , m);
        }
        var overload = new LibraryOverload {
            Method = m , Target = function , Host = true , Pure = pure ,
            NeedsContext = ps.Length > 0 && ps[0].ParameterType == typeof(ExecContext)
        };
        addOverload(ns , name , overload);
    }

    // 델리게이트 타입이 매개변수와 반환 타입이 같은 Func/Action인지
    static bool isStandardDelegate(Type t , List<Type> parameters , Type ret)
    {
        if (ret == typeof(void) && parameters.Count == 0)
            return t == typeof(Action);
        if (!t.IsGenericType)
            return false;
        var def = t.GetGenericTypeDefinition();
        if (ret == typeof(void))
            return def == DelegateTypes.Action(parameters.Count) && t.GetGenericArguments().SequenceEqual(parameters);
        return def == DelegateTypes.Func(parameters.Count) && t.GetGenericArguments().SequenceEqual(parameters.Append(ret));
    }

    /// <summary>인자를 object?[]로 받는 호스트 함수 (인자 개수와 타입을 검사하지 않음)</summary>
    public static void AddVariadic(NamespaceSymbol root , string fullName , Func<object?[] , object?> function)
    {
        var (ns, name) = split(root , fullName);
        addOverload(ns , name , new LibraryOverload { Method = function.Method , Target = function , Host = true , Variadic = true });
    }

    public static void AddProperty<T>(NamespaceSymbol root , string fullName , Func<T> getter , Action<T>? setter)
    {
        var (ns, name) = split(root , fullName);
        put(ns , name , new PropertySymbol { FullName = fullName , Type = Unifier.FromClr(typeof(T) , null) , Getter = getter , Setter = setter });
    }

    public static void AddConstant<T>(NamespaceSymbol root , string fullName , T value)
    {
        var (ns, name) = split(root , fullName);
        var t = Unifier.FromClr(typeof(T) , null);
        // 바꿀수 없는 값(숫자, char, bool, string과 그 null 가능 타입)은 상수: 쓰는 곳에 값이 들어감 (Native JS도 됨)
        bool immutable = Checker.Immutable(t);
        put(ns , name , new PropertySymbol {
            FullName = fullName , Type = t , IsConstant = immutable , Constant = value , Getter = (Func<T>)(() => value)
        });
    }

    /// <summary>라이브러리의 정적 필드/프로퍼티를 읽는 Func&lt;T&gt; (Interpret, JIT가 처음 쓸 때)</summary>
    internal static Delegate? MakeGetter(PropertySymbol p) => p.Member switch {
        FieldInfo f when f.IsLiteral || f.IsInitOnly => makeConstantGetter(f.FieldType , p.Constant),
        FieldInfo f => fieldGetter(f),
        PropertyInfo pi => pi.GetMethod!.CreateDelegate(typeof(Func<>).MakeGenericType(pi.PropertyType)),
        _ => null,
    };

    /// <summary>라이브러리의 정적 필드/프로퍼티에 쓰는 Action&lt;T&gt; (읽기 전용이면 null)</summary>
    internal static Delegate? MakeSetter(PropertySymbol p) => p.Member switch {
        FieldInfo f when f.IsLiteral || f.IsInitOnly => null,
        FieldInfo f => fieldSetter(f),
        PropertyInfo { SetMethod: { IsPublic: true } set } pi => set.CreateDelegate(typeof(Action<>).MakeGenericType(pi.PropertyType)),
        _ => null,
    };

    static Delegate makeConstantGetter(Type type , object? value) =>
        (Delegate)typeof(LibraryLoader).GetMethod(nameof(constantGetter) , BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(type).Invoke(null , new[] { value })!;

    static Func<T> constantGetter<T>(T value) => () => value;

    static Delegate fieldGetter(FieldInfo f) =>
        (Delegate)typeof(LibraryLoader).GetMethod(nameof(fieldGetterOf) , BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(f.FieldType).Invoke(null , new object[] { f })!;

    static Func<T> fieldGetterOf<T>(FieldInfo f) => () => (T)f.GetValue(null)!;

    static Delegate fieldSetter(FieldInfo f) =>
        (Delegate)typeof(LibraryLoader).GetMethod(nameof(fieldSetterOf) , BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(f.FieldType).Invoke(null , new object[] { f })!;

    static Action<T> fieldSetterOf<T>(FieldInfo f) => v => f.SetValue(null , v);
}
