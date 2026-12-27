using System.Diagnostics.CodeAnalysis;
using System.Collections;
using System.Globalization;
using System.Text;

namespace Jyuno.Execution;

/// <summary>값을 문자열로 바꾸기와 연산 도우미. 두 실행 엔진(Interpret, JIT)이 똑같이 부릅니다.</summary>
[Experimental("JYUNO002")]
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

    /// <summary>호스트 객체의 메서드를 부르기 전에 받는 객체가 null인지 확인</summary>
    public static T NotNull<T>(T? value) where T : class => value ?? throw new NullReferenceException();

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
            case JyunoError e: return e.Message;
        }
        if (scalar(value) is string text)
            return text;
        var w = new ShowWriter();
        write(w , value);
        return w.ToString();
    }

    /// <summary>안에 다른 값이 없는 값의 모양 (컬렉션이나 객체면 null)</summary>
    static string? scalar(object value) => value switch {
        bool b => b ? "true" : "false",
        char c => c.ToString(),
        double d => d.ToString("R" , CultureInfo.InvariantCulture),
        float f => f.ToString("R" , CultureInfo.InvariantCulture),
        DateTime dt => Library.TimeOps.Show(dt),
        TimeSpan ts => Library.TimeOps.Show(ts),
        System.Diagnostics.Stopwatch sw => Library.TimeOps.Show(sw.Elapsed),
        IFormattable fmt => fmt.ToString(null , CultureInfo.InvariantCulture),
        Delegate => "function",
        _ => null
    };

    // 안에 든 값까지 한 곳(w)에 이어 씀: 길이, 메모리 한도, 취소를 쓰는 도중에 확인함
    static void write(ShowWriter w , object? value)
    {
        // 흔한 값은 여기서 끝냄 (배열의 원소마다 부름)
        if (value is null)
            w.Append("null");
        else if (value is string s)
            w.Append(s);
        else if (value is int i)
            w.Append(i.ToString(CultureInfo.InvariantCulture));
        else if (value is long l)
            w.Append(l.ToString(CultureInfo.InvariantCulture));
        else
            writeOther(w , value);
    }

    static void writeOther(ShowWriter w , object value)
    {
        switch (value)
        {
            // 아직 만들지 않은 메시지는 던진 값을 바로 씀 (안에서 만든 메시지는 '[...]'일수 있어서 기억하지 않음)
            case JyunoError e:
                if (e.Text is string message)
                    w.Append(message);
                else
                    write(w , e.Value);
                return;
        }
        if (scalar(value) is string text)
        {
            w.Append(text);
            return;
        }
        if (value is System.Runtime.CompilerServices.ITuple tuple)
        {
            // Tuple (ValueTuple): (1, a)
            ShowWriter.Enter();
            w.Append("(");
            for (int i = 0 ; i < tuple.Length ; i++)
            {
                if (i > 0)
                    w.Append(", ");
                write(w , tuple[i]);
            }
            w.Append(")");
            return;
        }
        var type = value.GetType();
        var def = type.IsGenericType ? type.GetGenericTypeDefinition() : null;
        if (def == typeof(KeyValuePair<,>))
        {
            var (key , item) = KeyValue(value);
            ShowWriter.Enter();
            write(w , key);
            w.Append(": ");
            write(w , item);
            return;
        }
        if (!(value is ScriptObject or IList or IDictionary or Library.IItemList or Library.IShowable
            || def == typeof(HashSet<>) || def == typeof(Queue<>) || def == typeof(Stack<>)))
        {
            w.Append(value.ToString() ?? "");
            return;
        }
        ShowWriter.Enter();
        var seen = showing ??= new HashSet<object>(Semantics.RefEq.Instance);
        if (!seen.Add(value))
        {
            w.Append(value is ScriptObject again ? again.Class.Name + " { ... }" : "[...]");
            return;
        }
        try
        {
            switch (value)
            {
                case ScriptObject o: writeObject(w , o); break;
                case IList list: writeItems(w , list); break;
                case IDictionary dict: writeDictionary(w , dict); break;
                case Library.IItemList items: writeItems(w , items.ItemList()); break;
                case Library.IShowable showable: w.Append(showable.Show()); break;
                default: writeItems(w , (IEnumerable)value); break;
            }
        }
        finally
        {
            seen.Remove(value);
        }
    }

    // 지금 보이는 중인 컬렉션과 객체 (자기 자신을 안에 담은 컬렉션은 다시 만나면 [...]로, 끝없이 돌지 않게)
    [ThreadStatic] static HashSet<object>? showing;

    /// <summary>원소들을 [a, b, c]로</summary>
    static void writeItems(ShowWriter w , IEnumerable items)
    {
        w.Append("[");
        if (items is IList list)
        {
            for (int i = 0 ; i < list.Count ; i++)
            {
                if (i > 0)
                    w.Append(", ");
                write(w , list[i]);
            }
        }
        else
        {
            bool first = true;
            foreach (var x in items)
            {
                if (!first)
                    w.Append(", ");
                first = false;
                write(w , x);
            }
        }
        w.Append("]");
    }

    static void writeDictionary(ShowWriter w , IDictionary dict)
    {
        if (dict.Count == 0)
        {
            w.Append("[:]");
            return;
        }
        w.Append("[");
        bool first = true;
        foreach (DictionaryEntry e in dict)
        {
            if (!first)
                w.Append(", ");
            first = false;
            write(w , e.Key);
            w.Append(": ");
            write(w , e.Value);
        }
        w.Append("]");
    }

    /// <summary><c>Cat { Sound = meow, Lives = 9 }</c></summary>
    static void writeObject(ShowWriter w , ScriptObject o)
    {
        // 스크립트가 정한 모양. ToString이 자기 자신을 다시 출력하면 'Cat { ... }' (writeOther의 seen)
        if (o.Class.Text is { } text)
        {
            write(w , text(o));
            return;
        }
        var names = o.Class.FieldNames;
        w.Append(o.Class.Name);
        w.Append(" {");
        for (int i = 0 ; i < names.Length ; i++)
        {
            w.Append(i == 0 ? " " : ", ");
            w.Append(names[i]);
            w.Append(" = ");
            write(w , o.GetField(i));
        }
        w.Append(names.Length == 0 ? "}" : " }");
    }

    /// <summary>원소들을 구분자로 이어 붙임 (String.Join)</summary>
    internal static string Join<T>(string? separator , IReadOnlyList<T> items)
    {
        if (items.Count == 0)
            return "";
        var w = new ShowWriter();
        for (int i = 0 ; i < items.Count ; i++)
        {
            if (i > 0 && separator is not null)
                w.Append(separator);
            w.Append(ShowOf(items[i]));
        }
        return w.ToString();
    }

    /// <summary>박싱된 KeyValuePair&lt;K, V&gt;의 키와 값</summary>
    [System.Diagnostics.CodeAnalysis.DynamicDependency(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties , typeof(KeyValuePair<,>))]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming" , "IL2075" , Justification = "KeyValuePair<,>의 Key, Value는 [DynamicDependency]로 보존됨")]
    internal static (object? Key, object? Value) KeyValue(object pair)
    {
        var type = pair.GetType();
        return (type.GetProperty("Key")!.GetValue(pair) , type.GetProperty("Value")!.GetValue(pair));
    }

    public static string Concat(object? left , object? right) => ConcatStrings(Show(left) , Show(right));

    public static string ConcatStrings(string? left , string? right)
    {
        left ??= "null";
        right ??= "null";
        Library.Limits.Text((long)left.Length + right.Length);
        return string.Concat(left , right);
    }

    /// <summary>변수에 넣은 뒤 계산한 값 (<c>Let(tmp = 값, 식)</c>. C#으로 만든 코드의 값으로 쓰는 switch)</summary>
    public static T Let<V, T>(V _ , T body) => body;

    /// <summary>값 자리의 throw (C#으로 만든 코드)</summary>
    public static T Throw<T>(Exception error) => throw error;

    /// <summary>T?의 값 (null이면 오류)</summary>
    public static T Unwrap<T>(T? value) where T : struct =>
        value.HasValue ? value.GetValueOrDefault() : throw new JyunoException(JyunoErrorCode.NullValue , "null인 값을 썼습니다.");

    /// <summary>참조 타입의 <c>x!</c> (null이면 오류)</summary>
    public static T NonNull<T>(T? value) where T : class => value ?? throw new JyunoException(JyunoErrorCode.NullValue , "null인 값을 썼습니다.");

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
internal interface IScriptFunction
{
    string Name { get; }
}

/// <summary>전역 변수 하나의 저장소</summary>
internal abstract class Cell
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

internal sealed class Cell<T> : Cell
{
    public T Value = default!;
    public override object? Get() => Value;
    public override void Set(object? value) => Value = (T)value!;
    public override void Reset() => Value = Values.Default<T>();
}
