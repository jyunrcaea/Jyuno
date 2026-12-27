using System.Runtime.CompilerServices;
using Jyuno.Execution;

namespace Jyuno.Library;

/// <summary>뒤에 있던 값이 앞에 있던 값보다 먼저 와야 하는지 (같으면 false: 원래 순서를 지킴)</summary>
interface IBefore<T>
{
    bool Before(T later , T earlier);
}

/// <summary>
/// 안정 정렬 (병합 정렬). .NET의 정렬은 비교 중에 난 예외를 다른 예외로 감싸서 스크립트가 던진 값, 메시지, 한도 오류가 사라지므로 쓰지 않습니다.
/// Native JS 런타임의 mergeSort와 비교하는 순서까지 같습니다.
/// </summary>
static class Sorting
{
    const int Small = 8;

    /// <summary>정렬한 새 배열 (비교하다 오류가 나면 원래 값은 그대로)</summary>
    public static T[] Sorted<T, B>(IList<T> items , B before) where B : struct, IBefore<T>
    {
        var a = new T[items.Count];
        items.CopyTo(a , 0);
        if (a.Length > 1)
            sort(a , a.Length > Small ? new T[a.Length] : a , 0 , a.Length , ref before);
        return a;
    }

    /// <summary>기본 순서로 정렬한 새 배열</summary>
    public static T[] Sorted<T>(IList<T> items)
    {
        if (!Plain<T>.Value)
            return Sorted(items , new ByComparer<T>(Comparers.For<T>()));
        // 같은 값끼리 구별되지 않고 비교가 실패하지 않는 타입
        var a = new T[items.Count];
        items.CopyTo(a , 0);
        System.Array.Sort(a , Comparers.For<T>());
        return a;
    }

    static class Plain<T>
    {
        public static readonly bool Value = typeof(T) == typeof(int) || typeof(T) == typeof(long) || typeof(T) == typeof(string) || typeof(T) == typeof(char)
            || typeof(T) == typeof(byte) || typeof(T) == typeof(sbyte) || typeof(T) == typeof(short) || typeof(T) == typeof(ushort)
            || typeof(T) == typeof(uint) || typeof(T) == typeof(ulong) || typeof(T) == typeof(bool);
    }

    public static void InPlace<T>(IList<T> items) => write(items , Sorted(items));
    public static void InPlace<T, B>(IList<T> items , B before) where B : struct, IBefore<T> => write(items , Sorted(items , before));

    static void write<T>(IList<T> items , T[] sorted)
    {
        for (int i = 0 ; i < sorted.Length ; i++)
            items[i] = sorted[i];
    }

    static void sort<T, B>(T[] a , T[] left , int lo , int hi , ref B before) where B : struct, IBefore<T>
    {
        if (hi - lo <= Small)
        {
            for (int n = lo + 1 ; n < hi ; n++)
            {
                T x = a[n];
                int p = n;
                while (p > lo && before.Before(x , a[p - 1]))
                {
                    a[p] = a[p - 1];
                    p--;
                }
                a[p] = x;
            }
            return;
        }
        int mid = lo + ((hi - lo) >> 1);
        sort(a , left , lo , mid , ref before);
        sort(a , left , mid , hi , ref before);
        if (!before.Before(a[mid] , a[mid - 1]))
            return;
        System.Array.Copy(a , lo , left , lo , mid - lo);
        int i = lo, j = mid, k = lo;
        while (i < mid && j < hi)
            a[k++] = before.Before(a[j] , left[i]) ? a[j++] : left[i++];
        while (i < mid)
            a[k++] = left[i++];
    }
}

/// <summary>비교로 정렬</summary>
readonly struct ByComparer<T> : IBefore<T>
{
    readonly IComparer<T> comparer;
    public ByComparer(IComparer<T> comparer) => this.comparer = comparer;
    public bool Before(T later , T earlier) => comparer.Compare(later , earlier) < 0;
}

/// <summary>less a b가 참이면 a가 앞</summary>
readonly struct ByLess<T> : IBefore<T>
{
    readonly Func<T , T , bool> less;
    public ByLess(Func<T , T , bool> less) => this.less = less;
    public bool Before(T later , T earlier) => less(later , earlier);
}

/// <summary>compare a b가 음수면 a가 앞</summary>
readonly struct ByFunction<T> : IBefore<T>
{
    readonly Func<T , T , int> compare;
    public ByFunction(Func<T , T , int> compare) => this.compare = compare;
    public bool Before(T later , T earlier) => compare(later , earlier) < 0;
}

/// <summary>자리 번호를 그 자리의 key로 비교</summary>
readonly struct ByKey<K> : IBefore<int>
{
    readonly K[] keys;
    readonly IComparer<K> comparer;
    readonly bool descending;

    ByKey(K[] keys , bool descending)
    {
        this.keys = keys;
        this.descending = descending;
        comparer = Comparers.For<K>();
    }

    public bool Before(int later , int earlier)
    {
        int c = comparer.Compare(keys[later] , keys[earlier]);
        return descending ? c > 0 : c < 0;
    }

    /// <summary>key 순서로 늘어놓은 자리 번호</summary>
    public static int[] Order<T>(IList<T> items , Func<T , K> key , bool descending)
    {
        var keys = new K[items.Count];
        var order = new int[keys.Length];
        for (int i = 0 ; i < keys.Length ; i++)
        {
            keys[i] = key(items[i]);
            order[i] = i;
        }
        return Sorting.Sorted(order , new ByKey<K>(keys , descending));
    }
}

static class Comparers
{
    /// <summary>정렬과 비교에 쓰는 비교 (문자열은 서수, 튜플은 앞의 원소부터, 비교할수 없는 값은 <see cref="JyunoException"/>)</summary>
    public static IComparer<T> For<T>() => Cache<T>.Value;

    static class Cache<T>
    {
        public static readonly IComparer<T> Value =
            typeof(T) == typeof(string) ? (IComparer<T>)(object)StringComparer.Ordinal
            : typeof(T).IsValueType && !typeof(ITuple).IsAssignableFrom(typeof(T)) && typeof(IComparable<T>).IsAssignableFrom(typeof(T)) ? Comparer<T>.Default
            : new AnyComparer<T>();
    }

    sealed class AnyComparer<T> : IComparer<T>
    {
        public int Compare(T? x , T? y) => Comparers.Compare(x , y);
    }

    /// <summary>타입을 모르는 값의 비교 (null이 가장 작음)</summary>
    static int Compare(object? a , object? b)
    {
        if (ReferenceEquals(a , b))
            return 0;
        if (a is null)
            return -1;
        if (b is null)
            return 1;
        if (a is string s && b is string t)
            return string.CompareOrdinal(s , t);
        if (a.GetType() == b.GetType())
        {
            if (a is ITuple p && b is ITuple q)
            {
                for (int i = 0 ; i < p.Length ; i++)
                {
                    int c = Compare(p[i] , q[i]);
                    if (c != 0)
                        return c;
                }
                return 0;
            }
            if (a is IComparable x)
                return x.CompareTo(b);
        }
        // 스크립트가 선언한 <
        if (a is ScriptObject l && b is ScriptObject r)
        {
            if (ScriptClass.LessOf(l , r) is { } less)
                return less(l , r) ? -1 : less(r , l) ? 1 : 0;
            throw new JyunoException(JyunoErrorCode.InvalidArgument , $"크기를 비교할수 없는 값입니다. ('{l.Class.Name}'에 'bool operator<'를 정의하면 비교할수 있습니다)");
        }
        throw new JyunoException(JyunoErrorCode.InvalidArgument , "크기를 비교할수 없는 값입니다.");
    }
}
