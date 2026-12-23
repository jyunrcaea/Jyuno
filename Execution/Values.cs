using System.Collections;
using System.Globalization;
using System.Text;

namespace Jyuno.Execution;

/// <summary>값을 문자열로 바꾸기와 연산 도우미. 두 실행 엔진(Interpret, JIT)이 똑같이 부릅니다.</summary>
public static class Values
{
    /// <summary>
    /// JIT: 타입을 이미 아는 델리게이트 (확인하지 않음)
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static T AsDelegate<T>(Delegate value) where T : class =>
#if NETSTANDARD2_1
        (T)(object)value;
#else
        System.Runtime.CompilerServices.Unsafe.As<T>(value);
#endif

    /// <summary><see cref="Show"/>와 같음 (타입을 아는 값: 숫자를 상자에 담지 않음)</summary>
    public static string ShowOf<T>(T value)
    {
        if (typeof(T) == typeof(int))
            return ((int)(object)value!).ToString(CultureInfo.InvariantCulture);
        if (typeof(T) == typeof(long))
            return ((long)(object)value!).ToString(CultureInfo.InvariantCulture);
        if (typeof(T) == typeof(double))
            return ((double)(object)value!).ToString("R" , CultureInfo.InvariantCulture);
        if (typeof(T) == typeof(char))
            return ((char)(object)value!).ToString();
        return Show(value);
    }

    /// <summary>
    /// 출력과 문자열 이어붙이기에 쓰는 모양. 문화권과 관계없이 같습니다.
    /// bool은 <c>true</c>/<c>false</c>, null은 <c>null</c>, 리스트와 배열은 <c>[1, 2, 3]</c>.
    /// </summary>
    public static string Show(object? value)
    {
        switch (value)
        {
            case null: return "null";
            case string s: return s;
            case bool b: return b ? "true" : "false";
            case char c: return c.ToString();
            case double d: return d.ToString("R" , CultureInfo.InvariantCulture);
            case float f: return f.ToString("R" , CultureInfo.InvariantCulture);
            case DateTime dt: return Library.TimeOps.Show(dt);
            case TimeSpan ts: return Library.TimeOps.Show(ts);
            case System.Diagnostics.Stopwatch sw: return Library.TimeOps.Show(sw.Elapsed);
            case IFormattable fmt: return fmt.ToString(null , CultureInfo.InvariantCulture);
            case Delegate: return "function";
            case JyunoError e: return e.Message;
            case IList list:
            {
                if (!enter(list))
                    return "[...]";
                try
                {
                    var sb = new StringBuilder("[");
                    for (int i = 0 ; i < list.Count ; i++)
                    {
                        if (i > 0)
                            sb.Append(", ");
                        sb.Append(Show(list[i]));
                    }
                    return sb.Append(']').ToString();
                }
                finally
                {
                    leave(list);
                }
            }
            case IDictionary dict:
            {
                if (dict.Count == 0)
                    return "[:]";
                if (!enter(dict))
                    return "[...]";
                try
                {
                    var sb = new StringBuilder("[");
                    bool first = true;
                    foreach (DictionaryEntry e in dict)
                    {
                        if (!first)
                            sb.Append(", ");
                        first = false;
                        sb.Append(Show(e.Key)).Append(": ").Append(Show(e.Value));
                    }
                    return sb.Append(']').ToString();
                }
                finally
                {
                    leave(dict);
                }
            }
            case Library.IShowable showable:
            {
                if (!enter(showable))
                    return "[...]";
                try
                {
                    return showable.Show();
                }
                finally
                {
                    leave(showable);
                }
            }
            default:
                var type = value.GetType();
                if (type.IsGenericType)
                {
                    var def = type.GetGenericTypeDefinition();
                    if (def == typeof(KeyValuePair<,>))
                    {
                        var (key , item) = KeyValue(value);
                        return Show(key) + ": " + Show(item);
                    }
                    // Tuple (ValueTuple): (1, a)
                    if (value is System.Runtime.CompilerServices.ITuple tuple)
                    {
                        var sb = new StringBuilder("(");
                        for (int i = 0 ; i < tuple.Length ; i++)
                            sb.Append(i > 0 ? ", " : "").Append(Show(tuple[i]));
                        return sb.Append(')').ToString();
                    }
                    if (def == typeof(HashSet<>) || def == typeof(Queue<>) || def == typeof(Stack<>))
                    {
                        if (!enter(value))
                            return "[...]";
                        try
                        {
                            return ShowItems((IEnumerable)value);
                        }
                        finally
                        {
                            leave(value);
                        }
                    }
                }
                return value.ToString() ?? "";
        }
    }

    // 지금 보이는 중인 컬렉션 (자기 자신을 안에 담은 컬렉션은 다시 만나면 [...]로, 끝없이 돌지 않게)
    [ThreadStatic] static HashSet<object>? showing;

    static bool enter(object collection) => (showing ??= new HashSet<object>(Semantics.RefEq.Instance)).Add(collection);

    static void leave(object collection) => showing!.Remove(collection);

    /// <summary>원소들을 [a, b, c]로</summary>
    public static string ShowItems(IEnumerable items)
    {
        var sb = new StringBuilder("[");
        bool first = true;
        foreach (var x in items)
        {
            if (!first)
                sb.Append(", ");
            first = false;
            sb.Append(Show(x));
        }
        return sb.Append(']').ToString();
    }

    /// <summary>박싱된 KeyValuePair&lt;K, V&gt;의 키와 값</summary>
    [System.Diagnostics.CodeAnalysis.DynamicDependency(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties , typeof(KeyValuePair<,>))]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming" , "IL2075" , Justification = "KeyValuePair<,>의 Key, Value는 [DynamicDependency]로 보존됨")]
    internal static (object? Key, object? Value) KeyValue(object pair)
    {
        var type = pair.GetType();
        return (type.GetProperty("Key")!.GetValue(pair) , type.GetProperty("Value")!.GetValue(pair));
    }

    public static string Concat(object? left , object? right) => string.Concat(Show(left) , Show(right));

    public static string ConcatStrings(string? left , string? right) => string.Concat(left ?? "null" , right ?? "null");

    /// <summary>변수에 넣은 뒤 계산한 값 (<c>Let(tmp = 값, 식)</c>. C#으로 만든 코드의 값으로 쓰는 switch)</summary>
    public static T Let<V, T>(V _ , T body) => body;

    /// <summary>C#의 컴파일러가 상수로 보지 않는 값 (상수 0으로 나누는 코드는 C#의 컴파일 오류이므로)</summary>
    public static T Opaque<T>(T value) => value;

    /// <summary>값 자리의 throw (C#으로 만든 코드)</summary>
    public static T Throw<T>(Exception error) => throw error;

    /// <summary>T?의 값 (null이면 오류)</summary>
    public static T Unwrap<T>(T? value) where T : struct =>
        value.HasValue ? value.GetValueOrDefault() : throw new JyunoException("null인 값을 썼습니다.");

    /// <summary>값 없이 선언한 변수의 처음 값: string은 "", 리스트는 빈 리스트, 배열은 빈 배열, 그 외는 default</summary>
    public static T Default<T>() => DefaultOf<T>.Make();

    /// <summary><see cref="Default{T}"/>와 같은 값 (타입을 실행 중에 알 때, 실행 중 제네릭 생성 없음)</summary>
    public static object? DefaultBoxed(Type t) => DefaultFactory.For(t)();

    static readonly System.Collections.Concurrent.ConcurrentDictionary<Type , System.Array> emptyArrays = new();

    /// <summary>1차원 배열 타입의 빈 배열 (타입마다 하나: Default&lt;T&gt;와 DefaultFactory가 같은 배열을 씀)</summary>
    internal static System.Array EmptyArray(Type arrayType) =>
        emptyArrays.GetOrAdd(arrayType , t =>
#if NET9_0_OR_GREATER
            // 배열 타입을 그대로 쓰므로 NativeAOT에서도 됨
            System.Array.CreateInstanceFromArrayType(t , 0));
#else
            System.Array.CreateInstance(t.GetElementType()! , 0));
#endif

    static class DefaultOf<T>
    {
        public static readonly Func<T> Make = create();
        static Func<T> create()
        {
            var t = typeof(T);
            if (t == typeof(string))
                return () => (T)(object)"";
            if (t.IsArray && t.GetArrayRank() == 1)
            {
                var empty = (T)(object)EmptyArray(t);
                return () => empty;
            }
            if (CreatesDefault(t))
                return () => (T)Activator.CreateInstance(t)!;
            return () => default!;
        }
    }

    /// <summary>값 없이 선언하면 빈 것을 만드는 타입 (리스트, Dictionary, HashSet, Queue, Stack, PriorityQueue, StringBuilder, Stopwatch)</summary>
    public static bool CreatesDefault(Type t)
    {
        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            return def == typeof(List<>) || def == typeof(Dictionary<,>) || def == typeof(HashSet<>) || def == typeof(Queue<>)
                || def == typeof(Stack<>) || def == typeof(Library.PriorityQueue<,>);
        }
        return t == typeof(StringBuilder) || t == typeof(System.Diagnostics.Stopwatch);
    }

    /// <summary>object끼리의 ==: 값으로 비교 (숫자는 같은 타입일 때만 같음)</summary>
    public static bool ObjectEquals(object? left , object? right) => Equals(left , right);

    public static bool StringEquals(string? left , string? right) => string.Equals(left , right , StringComparison.Ordinal);

    /// <summary>인덱스 값을 int로 (범위를 넘으면 인덱스 오류)</summary>
    public static int Index(long value) => value is < int.MinValue or > int.MaxValue
        ? throw new IndexOutOfRangeException()
        : (int)value;
    public static int Index(ulong value) => value > int.MaxValue ? throw new IndexOutOfRangeException() : (int)value;
    public static int Index(uint value) => value > int.MaxValue ? throw new IndexOutOfRangeException() : (int)value;
}

/// <summary>필드의 처음 값을 만드는 함수 (타입마다, <see cref="Values.Default{T}"/>와 같은 값)</summary>
/// <remarks>실행 중에 제네릭 메서드를 만들지 않고 타입으로 바로 만듦 (NativeAOT에서는 값 타입의 제네릭 코드가 미리 없을수 있음)</remarks>
static class DefaultFactory
{
    public static Func<object?> For(Type t)
    {
        if (t == typeof(string))
            return () => "";
        if (t.IsArray && t.GetArrayRank() == 1)
        {
            var empty = Values.EmptyArray(t);
            return () => empty;
        }
        if (Values.CreatesDefault(t))
            return () => Activator.CreateInstance(t);
        // 참조 타입과 null 가능 타입은 null, 그 외의 값 타입은 박싱한 default
        if (!t.IsValueType || Nullable.GetUnderlyingType(t) is not null)
            return () => null;
        return () => Activator.CreateInstance(t);
    }
}

/// <summary>스크립트 함수로 만든 델리게이트의 대상</summary>
public interface IScriptFunction
{
    string Name { get; }
}

/// <summary>전역 변수 하나의 저장소</summary>
public abstract class Cell
{
    public abstract object? Get();
    public abstract void Set(object? value);
    public abstract void Reset();
    /// <summary>전역 변수의 저장소. 처음 값은 타입의 기본값 (string은 "", 리스트는 빈 리스트): 실행 중에 처음 만든 셀도 Run이 Reset한 셀과 같음</summary>
    public static Cell Create(Type type)
    {
        // 자주 쓰는 타입은 직접 만듦 (NativeAOT에서는 값 타입의 Cell<T>가 미리 컴파일되어 있어야 함)
        Cell cell = Type.GetTypeCode(type) switch {
            TypeCode.Int64 when type == typeof(long) => new Cell<long>(),
            TypeCode.Int32 when type == typeof(int) => new Cell<int>(),
            TypeCode.Double when type == typeof(double) => new Cell<double>(),
            TypeCode.Boolean when type == typeof(bool) => new Cell<bool>(),
            TypeCode.Char when type == typeof(char) => new Cell<char>(),
            TypeCode.String => new Cell<string>(),
            _ when type == typeof(object) => new Cell<object>(),
            _ => (Cell)Activator.CreateInstance(typeof(Cell<>).MakeGenericType(type))!,
        };
        cell.Reset();
        return cell;
    }
}

public sealed class Cell<T> : Cell
{
    public T Value = default!;
    public override object? Get() => Value;
    public override void Set(object? value) => Value = (T)value!;
    public override void Reset() => Value = Values.Default<T>();
}
