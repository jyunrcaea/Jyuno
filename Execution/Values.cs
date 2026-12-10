using System.Collections;
using System.Globalization;
using System.Text;

namespace Jyuno.Execution;

/// <summary>값을 문자열로 바꾸기와 연산 도우미. 두 실행 엔진(Interpret, JIT)이 똑같이 부릅니다.</summary>
public static class Values
{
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
                        return Show(type.GetProperty("Key")!.GetValue(value)) + ": " + Show(type.GetProperty("Value")!.GetValue(value));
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

    public static string Concat(object? left , object? right) => string.Concat(Show(left) , Show(right));

    public static string ConcatStrings(string? left , string? right) => string.Concat(left ?? "null" , right ?? "null");

    /// <summary>T?의 값 (null이면 오류)</summary>
    public static T Unwrap<T>(T? value) where T : struct =>
        value.HasValue ? value.GetValueOrDefault() : throw new JyunoException("null인 값을 썼습니다.");

    /// <summary>값 없이 선언한 변수의 처음 값: string은 "", 리스트는 빈 리스트, 배열은 빈 배열, 그 외는 default</summary>
    public static T Default<T>() => DefaultOf<T>.Make();

    public static object? DefaultBoxed(Type t) =>
        typeof(Values).GetMethod(nameof(Default))!.MakeGenericMethod(t).Invoke(null , null);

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
                var empty = (T)(object)System.Array.CreateInstance(t.GetElementType()! , 0);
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

/// <summary>필드의 처음 값을 만드는 함수 (타입마다)</summary>
static class DefaultFactory
{
    public static Func<object?> For(Type t) =>
        (Func<object?>)typeof(DefaultFactory).GetMethod(nameof(make) , System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(t).Invoke(null , null)!;

    static Func<object?> make<T>() => () => Values.Default<T>();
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
        var cell = (Cell)Activator.CreateInstance(typeof(Cell<>).MakeGenericType(type))!;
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
