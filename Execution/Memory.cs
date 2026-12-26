using System.Diagnostics.CodeAnalysis;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Jyuno.Execution;

/// <summary>
/// 메모리 한도 (<see cref="Runtime.MemoryLimit"/>): 실행 한 번이 만든 문자열, 배열, 컬렉션, 객체의 크기를 어림해서 더하고,
/// 상한을 넘으면 잡을수 없는 <see cref="JyunoLimitException"/>.
/// 크기는 64비트 .NET의 배치를 따라 어림하며 (객체 머리, 배열 길이, 8바이트 정렬), Native JS 런타임도 같은 계산을 씁니다.
/// 만든 크기의 합계이므로 쓰레기 수집으로 돌려받은 메모리는 빼지 않습니다.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[Experimental("JYUNO002")]
public static class Memory
{
    /// <summary>값의 모양 (크기 계산법). AOT로 만든 코드와 Native JS 런타임이 같은 번호를 씀</summary>
    public const int String = 0, Array = 1, List = 2, Dictionary = 3, HashSet = 4, Queue = 5, PriorityQueue = 6, Fixed = 7, StringBuilder = 8;

    static int metered;

    /// <summary>
    /// 한도를 켜고 실행하는 (또는 constexpr를 계산하는) 중인 문맥이 있음 (없으면 라이브러리 함수가 실행 문맥을 찾지도 않음).
    /// 실행이 끝나면 빠지므로 (<see cref="ExecContext.End"/>), 한도를 켠 실행이 한번 있었다고 계속 켜져 있지 않음
    /// </summary>
    internal static bool Active => Volatile.Read(ref metered) > 0;

    /// <summary>실행 문맥이 한도를 켬(true)/끔(false)</summary>
    internal static void Metering(bool on) => Interlocked.Add(ref metered , on ? 1 : -1);

    /// <summary>만든 값의 크기를 셈 (그대로 돌려줌). <paramref name="unit"/>: 원소 하나의 크기, <see cref="Fixed"/>면 전체 크기</summary>
    public static T Track<T>(T value , int shape , long unit)
    {
        if (Active && value is not null && ExecContext.Current?.Meter is MemoryMeter m)
            m.Add(SizeOf(shape , countOf(value , shape) , unit));
        return value;
    }

    /// <summary>바이트 수를 더함 (실행 중이 아니거나 한도가 꺼져 있으면 아무것도 하지 않음)</summary>
    public static void Charge(long bytes)
    {
        if (Active && ExecContext.Current?.Meter is MemoryMeter m)
            m.Add(bytes);
    }

    /// <summary>컬렉션에 원소 <paramref name="count"/>개를 넣음 (원소 하나의 크기는 <typeparamref name="T"/>의 크기)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Grow<T>(long count)
    {
        if (Active)
            Charge(count * Size<T>.Value);
    }

    /// <summary>Dictionary에 항목 하나를 넣음 (버킷 칸 + 항목)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void GrowDictionary<K, V>()
    {
        if (Active)
            Charge(4 + Entries<K , V>.Dictionary);
    }

    /// <summary>HashSet에 원소 <paramref name="count"/>개를 넣음 (버킷 칸 + 항목)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void GrowSet<T>(long count)
    {
        if (Active)
            Charge(count * (4 + Entries<T , T>.Set));
    }

    /// <summary>PriorityQueue에 원소 하나를 넣음</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void GrowPriorityQueue<T, P>()
    {
        if (Active)
            Charge(Entries<T , P>.Queue);
    }

    /// <summary>원소 하나에 더 붙는 바이트 수를 지정해서 넣음 (Dictionary의 항목처럼)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void GrowBytes(long bytes)
    {
        if (Active)
            Charge(bytes);
    }

    /// <summary>문자열 이어붙이기 결과 (문자열 크기로 셈)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static string Str(string s)
    {
        if (Active)
            Charge(StringBytes(s.Length));
        return s;
    }

    static long countOf(object value , int shape)
    {
        switch (shape)
        {
            case String:
                return ((string)value).Length;
            case Array:
                return ((System.Array)value).Length;
            case StringBuilder:
                return ((StringBuilder)value).Length;
            case Fixed:
                return 0;
        }
        if (value is System.Collections.ICollection c)
            return c.Count;
        if (value is Library.IItemList items)
            return items.ItemList().Count;
        // HashSet: 만들 때 이미 원소마다 돌았으므로 한번 더 셈
        long n = 0;
        if (value is System.Collections.IEnumerable e)
            foreach (var _ in e)
                n++;
        return n;
    }

    // ---------- 크기 계산 (Native JS 런타임의 sizeOf와 같음) ----------

    static long align(long n) => (n + 7) & ~7L;
    static long array(long n , long unit) => align(24 + n * unit);

    /// <summary>문자열 하나의 크기</summary>
    public static long StringBytes(long length) => align(22 + 2 * length);

    /// <summary>남은 바이트에 들어가는 문자열의 최대 길이 (<see cref="StringBytes"/>의 반대, 안 들어가면 음수)</summary>
    internal static long StringRoom(long bytes) => ((bytes & ~7L) - 22) / 2;

    /// <summary>모양과 원소 수로 크기 계산</summary>
    public static long SizeOf(int shape , long count , long unit) => shape switch {
        String => StringBytes(count),
        Array => array(count , unit),
        List or Queue => 32 + array(count , unit),
        Dictionary => 80 + array(count , 4) + array(count , unit),
        HashSet => 64 + array(count , 4) + array(count , unit),
        PriorityQueue => 48 + array(count , unit),
        StringBuilder => 48 + array(count , 2),
        _ => unit
    };

    /// <summary>원소 하나가 차지하는 바이트 수 (참조는 8, 값 타입은 필드 합을 정렬)</summary>
    public static long ElementSize(Type t) => sizes.GetOrAdd(t , elementSize);

    static readonly ConcurrentDictionary<Type , long> sizes = new();

    static long elementSize(Type t)
    {
        if (!t.IsValueType)
            return 8;
        if (t == typeof(bool) || t == typeof(byte) || t == typeof(sbyte))
            return 1;
        if (t == typeof(short) || t == typeof(ushort) || t == typeof(char))
            return 2;
        if (t == typeof(int) || t == typeof(uint) || t == typeof(float))
            return 4;
        if (t.IsEnum)
            return ElementSize(Enum.GetUnderlyingType(t));
        if (t == typeof(long) || t == typeof(ulong) || t == typeof(double) || t == typeof(DateTime) || t == typeof(TimeSpan))
            return 8;
        if (t == typeof(decimal) || t == typeof(BigInteger))
            return 16;
        if (Nullable.GetUnderlyingType(t) is Type inner)
        {
            long s = ElementSize(inner);
            long a = Math.Min(s , 8);
            return (s + a + a - 1) / a * a;
        }
        // 튜플, KeyValuePair 같은 구조체: 타입 인자의 크기 합을 8바이트로 정렬 (그 밖의 구조체는 8)
        if (t.IsGenericType)
        {
            long sum = 0;
            foreach (var a in t.GetGenericArguments())
                sum += ElementSize(a);
            return Math.Max(8 , align(sum));
        }
        return 8;
    }

    /// <summary>값 타입을 object 칸에 넣을 때 붙는 상자의 크기 (참조는 0)</summary>
    public static long BoxSize(Type t) => t.IsValueType ? align(16 + Math.Max(8 , ElementSize(t))) : 0;

    /// <summary>스크립트 객체 하나의 크기 (객체 + 필드 배열 + 값 필드의 상자)</summary>
    public static long ObjectSize(IEnumerable<Type> fields)
    {
        long size = 32;
        int n = 0;
        foreach (var f in fields)
        {
            n++;
            size += BoxSize(f);
        }
        return size + array(n , 8);
    }

    /// <summary>컬렉션 타입의 모양과 원소 크기 (세지 않는 타입이면 false)</summary>
    public static bool ShapeOf(Type t , out int shape , out long unit)
    {
        shape = 0;
        unit = 0;
        if (t == typeof(string))
        {
            shape = String;
            return true;
        }
        if (t == typeof(StringBuilder))
        {
            shape = StringBuilder;
            return true;
        }
        if (t.IsArray)
        {
            shape = Array;
            unit = ElementSize(t.GetElementType()!);
            return true;
        }
        if (!t.IsGenericType)
            return false;
        var d = t.GetGenericTypeDefinition();
        var a = t.GetGenericArguments();
        if (d == typeof(List<>))
            (shape, unit) = (List, ElementSize(a[0]));
        else if (d == typeof(Queue<>) || d == typeof(Stack<>))
            (shape, unit) = (Queue, ElementSize(a[0]));
        else if (d == typeof(Dictionary<,>))
            (shape, unit) = (Dictionary, DictionaryEntry(a[0] , a[1]));
        else if (d == typeof(HashSet<>))
            (shape, unit) = (HashSet, SetEntry(a[0]));
        else if (d == typeof(Library.PriorityQueue<,>))
            (shape, unit) = (PriorityQueue, QueueNode(a[0] , a[1]));
        else
            return false;
        return true;
    }

    /// <summary>Dictionary 항목 하나 (해시, 다음 칸, 키, 값)</summary>
    public static long DictionaryEntry(Type key , Type value) => align(8 + ElementSize(key) + ElementSize(value));
    /// <summary>HashSet 항목 하나 (해시, 다음 칸, 값)</summary>
    public static long SetEntry(Type item) => align(8 + ElementSize(item));
    /// <summary>PriorityQueue 칸 하나 (값, 우선순위, 순서)</summary>
    public static long QueueNode(Type item , Type priority) => align(8 + ElementSize(item) + ElementSize(priority));

    static class Size<T>
    {
        public static readonly long Value = ElementSize(typeof(T));
    }

    static class Entries<A, B>
    {
        public static readonly long Dictionary = DictionaryEntry(typeof(A) , typeof(B));
        public static readonly long Set = SetEntry(typeof(A));
        public static readonly long Queue = QueueNode(typeof(A) , typeof(B));
    }

}

/// <summary>실행 한 번(과 그 실행이 만든 스레드)이 함께 쓰는 메모리 계량기</summary>
internal sealed class MemoryMeter
{
    public MemoryMeter(long limit) => Limit = limit;

    public readonly long Limit;
    long used;

    public long Used => Volatile.Read(ref used);

    /// <summary>지금까지 센 것에서 이어서 따로 세는 계량기</summary>
    public MemoryMeter Fork() => new(Limit) { used = Used };

    public void Add(long bytes)
    {
        if (Interlocked.Add(ref used , bytes) > Limit)
            TooMuch();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal void TooMuch() => throw new JyunoLimitException(JyunoErrorCode.Memory , $"메모리 한도를 넘었습니다. (한도 {Limit}바이트)") { NoFinally = true };
}
