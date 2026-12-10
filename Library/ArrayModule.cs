using Jyuno.Execution;

namespace Jyuno.Library;

// F#의 Array 모듈 (이름은 파스칼 표기). 배열은 첫 인자라서 arr.Map f 처럼 멤버로도 부릅니다.
// 새 배열을 돌려주는 함수는 인자를 바꾸지 않고, InPlace가 붙은 함수와 Set, Fill, Blit, Sort, Reverse는 그 배열을 바꿉니다.
// T?를 돌려주는 함수(TryHead 등)는 값 타입(where T : struct)과 참조 타입(ArrayRefLibrary, where T : class)으로 나눕니다.
public static partial class ArrayLibrary
{
    // ---------- 공통 ----------

    internal static JyunoException EmptyArray() => new("빈 배열입니다.");
    internal static JyunoException NotFound() => new("조건에 맞는 원소가 없습니다.");
    static JyunoException negative() => new("개수는 0 이상이어야 합니다.");

    static T[] alloc<T>(long count)
    {
        if (count < 0)
            throw negative();
        Limits.Count(count);
        return new T[count];
    }

    static void sameLength(int a , int b)
    {
        if (a != b)
            throw new JyunoException("배열의 길이가 다릅니다.");
    }

    static void checkIndex(int index , int length)
    {
        if ((uint)index >= (uint)length)
            throw new IndexOutOfRangeException();
    }

    static T[] arr<T>(T[] a) => a ?? throw new NullReferenceException();

    // ---------- 만들기 ----------

    /// <summary>count개를 모두 value로</summary>
    [Pure]
    public static T[] Create<T>(int count , T value)
    {
        var r = alloc<T>(count);
        System.Array.Fill(r , value);
        return r;
    }
    /// <summary>count개를 모두 value로 (Create와 같음)</summary>
    [Pure]
    public static T[] Replicate<T>(int count , T value) => Create(count , value);
    /// <summary>count개를 .NET의 기본값(0, false, null)으로</summary>
    [Pure]
    public static T[] ZeroCreate<T>(int count) => alloc<T>(count);
    /// <summary>i번째를 f i로</summary>
    public static T[] Init<T>(int count , Func<int , T> f)
    {
        var r = alloc<T>(count);
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = f(i);
        return r;
    }
    [Pure]
    public static T[] Empty<T>() => System.Array.Empty<T>();
    [Pure]
    public static T[] Singleton<T>(T value) => new[] { value };
    [Pure]
    public static T[] OfList<T>(List<T> list) => list.ToArray();
    /// <summary>state에서 시작해 generator가 null을 돌려줄 때까지 (Tuple.Create 값 다음상태)</summary>
    public static T[] Unfold<T, S>(S state , Func<S , (T, S)?> generator)
    {
        var r = new List<T>();
        while (generator(state) is (T, S) next)
        {
            Limits.Count(r.Count + 1);
            r.Add(next.Item1);
            state = next.Item2;
        }
        return r.ToArray();
    }

    // ---------- 원소 ----------

    [Pure]
    public static int Length<T>(T[] array) => arr(array).Length;
    [Pure]
    public static bool IsEmpty<T>(T[] array) => arr(array).Length == 0;
    public static T Get<T>(T[] array , int index) => arr(array)[index];
    public static T Item<T>(T[] array , int index) => arr(array)[index];
    public static void Set<T>(T[] array , int index , T value) => arr(array)[index] = value;
    public static T Head<T>(T[] array) => arr(array).Length > 0 ? array[0] : throw EmptyArray();
    public static T Last<T>(T[] array) => arr(array).Length > 0 ? array[^1] : throw EmptyArray();
    /// <summary>원소가 꼭 하나면 그 원소</summary>
    public static T ExactlyOne<T>(T[] array) => arr(array).Length == 1 ? array[0] : throw new JyunoException("배열의 원소가 하나가 아닙니다.");
    public static T? TryItem<T>(T[] array , int index) where T : struct => (uint)index < (uint)arr(array).Length ? array[index] : null;
    public static T? TryHead<T>(T[] array) where T : struct => arr(array).Length > 0 ? array[0] : null;
    public static T? TryLast<T>(T[] array) where T : struct => arr(array).Length > 0 ? array[^1] : null;
    public static T? TryExactlyOne<T>(T[] array) where T : struct => arr(array).Length == 1 ? array[0] : null;

    // ---------- 잘라내고 붙이기 ----------

    /// <summary>첫 원소를 뺀 나머지</summary>
    [Pure]
    public static T[] Tail<T>(T[] array) => arr(array).Length > 0 ? array[1..] : throw EmptyArray();
    [Pure]
    public static T[] Append<T>(T[] first , T[] second)
    {
        var r = alloc<T>((long)arr(first).Length + arr(second).Length);
        first.CopyTo(r , 0);
        second.CopyTo(r , first.Length);
        return r;
    }
    [Pure]
    public static T[] Concat<T>(T[][] arrays)
    {
        long n = 0;
        foreach (var a in arr(arrays))
            n += arr(a).Length;
        var r = alloc<T>(n);
        int k = 0;
        foreach (var a in arrays)
        {
            a.CopyTo(r , k);
            k += a.Length;
        }
        return r;
    }
    /// <summary>start부터 count개 (Slice와 같음)</summary>
    [Pure]
    public static T[] Sub<T>(T[] array , int start , int count) => Slice(array , start , count);
    /// <summary>source의 sourceIndex부터 count개를 target의 targetIndex부터 복사</summary>
    public static void Blit<T>(T[] source , int sourceIndex , T[] target , int targetIndex , int count)
    {
        if (sourceIndex < 0 || targetIndex < 0 || count < 0 || sourceIndex > arr(source).Length - count || targetIndex > arr(target).Length - count)
            throw new IndexOutOfRangeException();
        System.Array.Copy(source , sourceIndex , target , targetIndex , count);
    }
    /// <summary>start부터 count개를 value로</summary>
    public static void Fill<T>(T[] array , int start , int count , T value)
    {
        if (start < 0 || count < 0 || start > arr(array).Length - count)
            throw new IndexOutOfRangeException();
        System.Array.Fill(array , value , start , count);
    }
    /// <summary>거꾸로 (새 배열)</summary>
    [Pure]
    public static T[] Rev<T>(T[] array)
    {
        var r = (T[])arr(array).Clone();
        System.Array.Reverse(r);
        return r;
    }
    /// <summary>앞에서 count개 (count가 길이보다 크면 오류)</summary>
    [Pure]
    public static T[] Take<T>(T[] array , int count)
    {
        if (count < 0)
            throw negative();
        if (count > arr(array).Length)
            throw new IndexOutOfRangeException();
        return array[..count];
    }
    /// <summary>앞에서 count개를 뺀 나머지 (count가 길이보다 크면 오류)</summary>
    [Pure]
    public static T[] Skip<T>(T[] array , int count)
    {
        if (count > arr(array).Length)
            throw new IndexOutOfRangeException();
        return array[Math.Max(count , 0)..];
    }
    /// <summary>앞에서 많아야 count개</summary>
    [Pure]
    public static T[] Truncate<T>(T[] array , int count) => arr(array)[..Math.Clamp(count , 0 , array.Length)];
    public static T[] TakeWhile<T>(T[] array , Func<T , bool> predicate)
    {
        int i = 0;
        while (i < arr(array).Length && predicate(array[i]))
            i++;
        return array[..i];
    }
    public static T[] SkipWhile<T>(T[] array , Func<T , bool> predicate)
    {
        int i = 0;
        while (i < arr(array).Length && predicate(array[i]))
            i++;
        return array[i..];
    }
    /// <summary>index 앞과 뒤 (Tuple)</summary>
    [Pure]
    public static (T[], T[]) SplitAt<T>(T[] array , int index)
    {
        if (index < 0)
            throw negative();
        if (index > arr(array).Length)
            throw new IndexOutOfRangeException();
        return (array[..index], array[index..]);
    }
    /// <summary>size개씩 (마지막은 더 적을수 있음)</summary>
    [Pure]
    public static T[][] ChunkBySize<T>(T[] array , int size)
    {
        if (size <= 0)
            throw new JyunoException("크기는 1 이상이어야 합니다.");
        int n = arr(array).Length;
        var r = new T[(n + size - 1) / size][];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = array[(i * size)..Math.Min(n , (i + 1) * size)];
        return r;
    }
    /// <summary>많아야 count개로 고르게 나눔 (앞의 것이 하나 더 많을수 있음)</summary>
    [Pure]
    public static T[][] SplitInto<T>(T[] array , int count)
    {
        if (count <= 0)
            throw new JyunoException("개수는 1 이상이어야 합니다.");
        int n = arr(array).Length;
        int parts = Math.Min(count , n);
        var r = new T[parts][];
        if (parts == 0)
            return r;
        int size = n / parts, extra = n % parts, k = 0;
        for (int i = 0 ; i < parts ; i++)
        {
            int len = size + (i < extra ? 1 : 0);
            r[i] = array[k..(k + len)];
            k += len;
        }
        return r;
    }
    /// <summary>길이 size의 이어진 창들</summary>
    [Pure]
    public static T[][] Windowed<T>(T[] array , int size)
    {
        if (size <= 0)
            throw new JyunoException("크기는 1 이상이어야 합니다.");
        int n = arr(array).Length;
        if (size > n)
            return System.Array.Empty<T[]>();
        Limits.Count((long)(n - size + 1) * size);
        var r = new T[n - size + 1][];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = array[i..(i + size)];
        return r;
    }
    /// <summary>index에 value를 끼운 새 배열</summary>
    [Pure]
    public static T[] InsertAt<T>(T[] array , int index , T value) => InsertManyAt(array , index , new[] { value });
    [Pure]
    public static T[] InsertManyAt<T>(T[] array , int index , T[] values)
    {
        if ((uint)index > (uint)arr(array).Length)
            throw new IndexOutOfRangeException();
        var r = alloc<T>((long)array.Length + arr(values).Length);
        System.Array.Copy(array , 0 , r , 0 , index);
        values.CopyTo(r , index);
        System.Array.Copy(array , index , r , index + values.Length , array.Length - index);
        return r;
    }
    [Pure]
    public static T[] RemoveAt<T>(T[] array , int index)
    {
        checkIndex(index , arr(array).Length);
        return RemoveManyAt(array , index , 1);
    }
    [Pure]
    public static T[] RemoveManyAt<T>(T[] array , int index , int count)
    {
        if (index < 0 || count < 0 || index > arr(array).Length - count)
            throw new IndexOutOfRangeException();
        var r = new T[array.Length - count];
        System.Array.Copy(array , 0 , r , 0 , index);
        System.Array.Copy(array , index + count , r , index , array.Length - index - count);
        return r;
    }
    /// <summary>index를 value로 바꾼 새 배열</summary>
    [Pure]
    public static T[] UpdateAt<T>(T[] array , int index , T value)
    {
        checkIndex(index , arr(array).Length);
        var r = (T[])array.Clone();
        r[index] = value;
        return r;
    }

    // ---------- 바꾸기 ----------

    public static U[] Map<T, U>(T[] array , Func<T , U> f)
    {
        var r = new U[arr(array).Length];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = f(array[i]);
        return r;
    }
    /// <summary>f 인덱스 원소</summary>
    public static U[] Mapi<T, U>(T[] array , Func<int , T , U> f)
    {
        var r = new U[arr(array).Length];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = f(i , array[i]);
        return r;
    }
    public static U[] Map2<T1, T2, U>(T1[] a , T2[] b , Func<T1 , T2 , U> f)
    {
        sameLength(arr(a).Length , arr(b).Length);
        var r = new U[a.Length];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = f(a[i] , b[i]);
        return r;
    }
    public static U[] Mapi2<T1, T2, U>(T1[] a , T2[] b , Func<int , T1 , T2 , U> f)
    {
        sameLength(arr(a).Length , arr(b).Length);
        var r = new U[a.Length];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = f(i , a[i] , b[i]);
        return r;
    }
    public static U[] Map3<T1, T2, T3, U>(T1[] a , T2[] b , T3[] c , Func<T1 , T2 , T3 , U> f)
    {
        sameLength(arr(a).Length , arr(b).Length);
        sameLength(a.Length , arr(c).Length);
        var r = new U[a.Length];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = f(a[i] , b[i] , c[i]);
        return r;
    }
    /// <summary>원소마다 f가 돌려준 배열을 이어붙임</summary>
    public static U[] Collect<T, U>(T[] array , Func<T , U[]> f)
    {
        var r = new List<U>();
        foreach (var x in arr(array))
        {
            var part = arr(f(x));
            Limits.Count((long)r.Count + part.Length);
            r.AddRange(part);
        }
        return r.ToArray();
    }
    /// <summary>원소마다 (원소의 인덱스, 원소)</summary>
    [Pure]
    public static (int, T)[] Indexed<T>(T[] array)
    {
        var r = new (int, T)[arr(array).Length];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = (i, array[i]);
        return r;
    }
    /// <summary>r[f i] = array[i] (f가 순열이 아니면 오류)</summary>
    public static T[] Permute<T>(T[] array , Func<int , int> f)
    {
        int n = arr(array).Length;
        var r = new T[n];
        var seen = new bool[n];
        for (int i = 0 ; i < n ; i++)
        {
            int j = f(i);
            if ((uint)j >= (uint)n || seen[j])
                throw new JyunoException("순열이 아닙니다.");
            seen[j] = true;
            r[j] = array[i];
        }
        return r;
    }
    /// <summary>원소마다 f 상태 원소 → (결과, 다음 상태). (결과 배열, 마지막 상태)</summary>
    public static (U[], S) MapFold<T, S, U>(T[] array , S state , Func<S , T , (U, S)> f)
    {
        var r = new U[arr(array).Length];
        for (int i = 0 ; i < r.Length ; i++)
            (r[i], state) = f(state , array[i]);
        return (r, state);
    }
    /// <summary>뒤에서부터 f 원소 상태 → (결과, 다음 상태). (결과 배열, 마지막 상태)</summary>
    public static (U[], S) MapFoldBack<T, S, U>(T[] array , S state , Func<T , S , (U, S)> f)
    {
        var r = new U[arr(array).Length];
        for (int i = r.Length - 1 ; i >= 0 ; i--)
            (r[i], state) = f(array[i] , state);
        return (r, state);
    }

    // ---------- 돌기 ----------

    public static void Iter<T>(T[] array , Action<T> f)
    {
        for (int i = 0 ; i < arr(array).Length ; i++)
            f(array[i]);
    }
    public static void Iteri<T>(T[] array , Action<int , T> f)
    {
        for (int i = 0 ; i < arr(array).Length ; i++)
            f(i , array[i]);
    }
    public static void Iter2<T1, T2>(T1[] a , T2[] b , Action<T1 , T2> f)
    {
        sameLength(arr(a).Length , arr(b).Length);
        for (int i = 0 ; i < a.Length ; i++)
            f(a[i] , b[i]);
    }
    public static void Iteri2<T1, T2>(T1[] a , T2[] b , Action<int , T1 , T2> f)
    {
        sameLength(arr(a).Length , arr(b).Length);
        for (int i = 0 ; i < a.Length ; i++)
            f(i , a[i] , b[i]);
    }

    // ---------- 고르기 ----------

    public static T[] Filter<T>(T[] array , Func<T , bool> predicate)
    {
        var r = new List<T>();
        foreach (var x in arr(array))
            if (predicate(x))
                r.Add(x);
        return r.ToArray();
    }
    /// <summary>Filter와 같음</summary>
    public static T[] Where<T>(T[] array , Func<T , bool> predicate) => Filter(array , predicate);
    /// <summary>f가 null이 아닌 값을 돌려준 것만</summary>
    public static U[] Choose<T, U>(T[] array , Func<T , U?> f) where U : struct
    {
        var r = new List<U>();
        foreach (var x in arr(array))
            if (f(x) is U u)
                r.Add(u);
        return r.ToArray();
    }
    /// <summary>조건에 맞는 것과 아닌 것 (Tuple)</summary>
    public static (T[], T[]) Partition<T>(T[] array , Func<T , bool> predicate)
    {
        List<T> yes = new(), no = new();
        foreach (var x in arr(array))
            (predicate(x) ? yes : no).Add(x);
        return (yes.ToArray(), no.ToArray());
    }
    /// <summary>같은 값은 처음 것만</summary>
    [Pure]
    public static T[] Distinct<T>(T[] array)
    {
        var seen = new HashSet<T>();
        var r = new List<T>();
        foreach (var x in arr(array))
            if (seen.Add(x))
                r.Add(x);
        return r.ToArray();
    }
    /// <summary>key가 같은 것은 처음 것만</summary>
    public static T[] DistinctBy<T, K>(T[] array , Func<T , K> key)
    {
        var seen = new HashSet<K>();
        var r = new List<T>();
        foreach (var x in arr(array))
            if (seen.Add(key(x)))
                r.Add(x);
        return r.ToArray();
    }
    /// <summary>items에 없는 것만 (같은 값은 처음 것만)</summary>
    [Pure]
    public static T[] Except<T>(T[] array , T[] items)
    {
        var seen = new HashSet<T>(arr(items));
        var r = new List<T>();
        foreach (var x in arr(array))
            if (seen.Add(x))
                r.Add(x);
        return r.ToArray();
    }

    // ---------- 찾기 ----------

    public static bool Exists<T>(T[] array , Func<T , bool> predicate)
    {
        foreach (var x in arr(array))
            if (predicate(x))
                return true;
        return false;
    }
    public static bool Exists2<T1, T2>(T1[] a , T2[] b , Func<T1 , T2 , bool> predicate)
    {
        sameLength(arr(a).Length , arr(b).Length);
        for (int i = 0 ; i < a.Length ; i++)
            if (predicate(a[i] , b[i]))
                return true;
        return false;
    }
    public static bool ForAll<T>(T[] array , Func<T , bool> predicate)
    {
        foreach (var x in arr(array))
            if (!predicate(x))
                return false;
        return true;
    }
    public static bool ForAll2<T1, T2>(T1[] a , T2[] b , Func<T1 , T2 , bool> predicate)
    {
        sameLength(arr(a).Length , arr(b).Length);
        for (int i = 0 ; i < a.Length ; i++)
            if (!predicate(a[i] , b[i]))
                return false;
        return true;
    }
    /// <summary>조건에 맞는 첫 원소 (없으면 오류)</summary>
    public static T Find<T>(T[] array , Func<T , bool> predicate)
    {
        int i = FindIndexOrNot(array , predicate);
        return i >= 0 ? array[i] : throw NotFound();
    }
    /// <summary>조건에 맞는 마지막 원소 (없으면 오류)</summary>
    public static T FindBack<T>(T[] array , Func<T , bool> predicate)
    {
        int i = FindIndexBackOrNot(array , predicate);
        return i >= 0 ? array[i] : throw NotFound();
    }
    /// <summary>조건에 맞는 첫 원소의 인덱스 (없으면 오류)</summary>
    public static int FindIndex<T>(T[] array , Func<T , bool> predicate)
    {
        int i = FindIndexOrNot(array , predicate);
        return i >= 0 ? i : throw NotFound();
    }
    public static int FindIndexBack<T>(T[] array , Func<T , bool> predicate)
    {
        int i = FindIndexBackOrNot(array , predicate);
        return i >= 0 ? i : throw NotFound();
    }
    public static int? TryFindIndex<T>(T[] array , Func<T , bool> predicate)
    {
        int i = FindIndexOrNot(array , predicate);
        return i >= 0 ? i : null;
    }
    public static int? TryFindIndexBack<T>(T[] array , Func<T , bool> predicate)
    {
        int i = FindIndexBackOrNot(array , predicate);
        return i >= 0 ? i : null;
    }
    public static T? TryFind<T>(T[] array , Func<T , bool> predicate) where T : struct
    {
        int i = FindIndexOrNot(array , predicate);
        return i >= 0 ? array[i] : null;
    }
    public static T? TryFindBack<T>(T[] array , Func<T , bool> predicate) where T : struct
    {
        int i = FindIndexBackOrNot(array , predicate);
        return i >= 0 ? array[i] : null;
    }
    /// <summary>f가 처음으로 null이 아닌 값을 돌려준 그 값 (없으면 오류)</summary>
    public static U Pick<T, U>(T[] array , Func<T , U?> f) where U : struct
    {
        foreach (var x in arr(array))
            if (f(x) is U u)
                return u;
        throw NotFound();
    }
    public static U? TryPick<T, U>(T[] array , Func<T , U?> f) where U : struct
    {
        foreach (var x in arr(array))
            if (f(x) is U u)
                return u;
        return null;
    }

    internal static int FindIndexOrNot<T>(T[] array , Func<T , bool> predicate)
    {
        for (int i = 0 ; i < arr(array).Length ; i++)
            if (predicate(array[i]))
                return i;
        return -1;
    }
    internal static int FindIndexBackOrNot<T>(T[] array , Func<T , bool> predicate)
    {
        for (int i = arr(array).Length - 1 ; i >= 0 ; i--)
            if (predicate(array[i]))
                return i;
        return -1;
    }

    // ---------- 접기 ----------

    /// <summary>앞에서부터 f 상태 원소</summary>
    public static S Fold<T, S>(T[] array , S state , Func<S , T , S> f)
    {
        foreach (var x in arr(array))
            state = f(state , x);
        return state;
    }
    /// <summary>뒤에서부터 f 원소 상태</summary>
    public static S FoldBack<T, S>(T[] array , S state , Func<T , S , S> f)
    {
        for (int i = arr(array).Length - 1 ; i >= 0 ; i--)
            state = f(array[i] , state);
        return state;
    }
    public static S Fold2<T1, T2, S>(T1[] a , T2[] b , S state , Func<S , T1 , T2 , S> f)
    {
        sameLength(arr(a).Length , arr(b).Length);
        for (int i = 0 ; i < a.Length ; i++)
            state = f(state , a[i] , b[i]);
        return state;
    }
    public static S FoldBack2<T1, T2, S>(T1[] a , T2[] b , S state , Func<T1 , T2 , S , S> f)
    {
        sameLength(arr(a).Length , arr(b).Length);
        for (int i = a.Length - 1 ; i >= 0 ; i--)
            state = f(a[i] , b[i] , state);
        return state;
    }
    /// <summary>첫 원소부터 f 누적 원소 (빈 배열이면 오류)</summary>
    public static T Reduce<T>(T[] array , Func<T , T , T> f)
    {
        if (arr(array).Length == 0)
            throw EmptyArray();
        T acc = array[0];
        for (int i = 1 ; i < array.Length ; i++)
            acc = f(acc , array[i]);
        return acc;
    }
    /// <summary>마지막 원소부터 f 원소 누적 (빈 배열이면 오류)</summary>
    public static T ReduceBack<T>(T[] array , Func<T , T , T> f)
    {
        if (arr(array).Length == 0)
            throw EmptyArray();
        T acc = array[^1];
        for (int i = array.Length - 2 ; i >= 0 ; i--)
            acc = f(array[i] , acc);
        return acc;
    }
    /// <summary>Fold의 중간 상태들 (처음 상태 포함, 길이 + 1개)</summary>
    public static S[] Scan<T, S>(T[] array , S state , Func<S , T , S> f)
    {
        var r = alloc<S>((long)arr(array).Length + 1);
        r[0] = state;
        for (int i = 0 ; i < array.Length ; i++)
            r[i + 1] = state = f(state , array[i]);
        return r;
    }
    /// <summary>FoldBack의 중간 상태들 (마지막이 처음 상태, 길이 + 1개)</summary>
    public static S[] ScanBack<T, S>(T[] array , S state , Func<T , S , S> f)
    {
        var r = alloc<S>((long)arr(array).Length + 1);
        r[^1] = state;
        for (int i = array.Length - 1 ; i >= 0 ; i--)
            r[i] = state = f(array[i] , state);
        return r;
    }

    // ---------- 계산 ----------

    public static T Sum<[Numeric] T>(T[] array)
    {
        T acc = NumOps<T>.FromLong(0);
        foreach (var x in arr(array))
            acc = NumOps<T>.Add(acc , x);
        return acc;
    }
    public static U SumBy<T, [Numeric] U>(T[] array , Func<T , U> f)
    {
        U acc = NumOps<U>.FromLong(0);
        foreach (var x in arr(array))
            acc = NumOps<U>.Add(acc , f(x));
        return acc;
    }
    public static double Average<[Numeric] T>(T[] array)
    {
        if (arr(array).Length == 0)
            throw EmptyArray();
        double sum = 0;
        foreach (var x in array)
            sum += NumOps<T>.ToDouble(x);
        return sum / array.Length;
    }
    public static double AverageBy<T, [Numeric] U>(T[] array , Func<T , U> f)
    {
        if (arr(array).Length == 0)
            throw EmptyArray();
        double sum = 0;
        foreach (var x in array)
            sum += NumOps<U>.ToDouble(f(x));
        return sum / array.Length;
    }
    /// <summary>가장 큰 원소 (같으면 앞의 것, 문자열은 서수 비교)</summary>
    public static T Max<T>(T[] array) => best(array , x => x , 1);
    public static T Min<T>(T[] array) => best(array , x => x , -1);
    /// <summary>key가 가장 큰 원소 (같으면 앞의 것)</summary>
    public static T MaxBy<T, K>(T[] array , Func<T , K> key) => best(array , key , 1);
    public static T MinBy<T, K>(T[] array , Func<T , K> key) => best(array , key , -1);

    static T best<T, K>(T[] array , Func<T , K> key , int sign)
    {
        if (arr(array).Length == 0)
            throw EmptyArray();
        var cmp = Comparers.For<K>();
        T result = array[0];
        K k = key(result);
        for (int i = 1 ; i < array.Length ; i++)
        {
            K ki = key(array[i]);
            if (Math.Sign(cmp.Compare(ki , k)) == sign)
            {
                result = array[i];
                k = ki;
            }
        }
        return result;
    }
    /// <summary>key마다 (key, 개수), 처음 나온 순서</summary>
    public static (K, int)[] CountBy<T, K>(T[] array , Func<T , K> key) where K : notnull
    {
        var index = new Dictionary<K , int>();
        var r = new List<(K, int)>();
        foreach (var x in arr(array))
        {
            var k = CollectionErrors.Key(key(x));
            if (index.TryGetValue(k , out int i))
                r[i] = (k, r[i].Item2 + 1);
            else
            {
                index.Add(k , r.Count);
                r.Add((k, 1));
            }
        }
        return r.ToArray();
    }
    /// <summary>key마다 (key, 원소들), 처음 나온 순서</summary>
    public static (K, T[])[] GroupBy<T, K>(T[] array , Func<T , K> key) where K : notnull
    {
        var index = new Dictionary<K , int>();
        var keys = new List<K>();
        var groups = new List<List<T>>();
        foreach (var x in arr(array))
        {
            var k = CollectionErrors.Key(key(x));
            if (!index.TryGetValue(k , out int i))
            {
                index.Add(k , i = keys.Count);
                keys.Add(k);
                groups.Add(new List<T>());
            }
            groups[i].Add(x);
        }
        var r = new (K, T[])[keys.Count];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = (keys[i], groups[i].ToArray());
        return r;
    }
    /// <summary>앞에서부터 비교해 처음 다른 곳의 결과 (모두 같으면 길이 비교)</summary>
    public static int CompareWith<T>(T[] a , T[] b , Func<T , T , int> comparer)
    {
        int n = Math.Min(arr(a).Length , arr(b).Length);
        for (int i = 0 ; i < n ; i++)
        {
            int c = comparer(a[i] , b[i]);
            if (c != 0)
                return c;
        }
        return a.Length.CompareTo(b.Length);
    }

    // ---------- 묶기 ----------

    /// <summary>같은 자리끼리 Tuple (길이가 다르면 오류)</summary>
    [Pure]
    public static (T1, T2)[] Zip<T1, T2>(T1[] a , T2[] b)
    {
        sameLength(arr(a).Length , arr(b).Length);
        var r = new (T1, T2)[a.Length];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = (a[i], b[i]);
        return r;
    }
    [Pure]
    public static (T1, T2, T3)[] Zip3<T1, T2, T3>(T1[] a , T2[] b , T3[] c)
    {
        sameLength(arr(a).Length , arr(b).Length);
        sameLength(a.Length , arr(c).Length);
        var r = new (T1, T2, T3)[a.Length];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = (a[i], b[i], c[i]);
        return r;
    }
    [Pure]
    public static (T1[], T2[]) Unzip<T1, T2>((T1, T2)[] array)
    {
        var a = new T1[arr(array).Length];
        var b = new T2[array.Length];
        for (int i = 0 ; i < a.Length ; i++)
            (a[i], b[i]) = array[i];
        return (a, b);
    }
    [Pure]
    public static (T1[], T2[], T3[]) Unzip3<T1, T2, T3>((T1, T2, T3)[] array)
    {
        var a = new T1[arr(array).Length];
        var b = new T2[array.Length];
        var c = new T3[array.Length];
        for (int i = 0 ; i < a.Length ; i++)
            (a[i], b[i], c[i]) = array[i];
        return (a, b, c);
    }
    /// <summary>이웃한 두 원소의 Tuple들</summary>
    [Pure]
    public static (T, T)[] Pairwise<T>(T[] array)
    {
        var r = new (T, T)[Math.Max(0 , arr(array).Length - 1)];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = (array[i], array[i + 1]);
        return r;
    }
    /// <summary>모든 (a의 원소, b의 원소)</summary>
    [Pure]
    public static (T1, T2)[] AllPairs<T1, T2>(T1[] a , T2[] b)
    {
        var r = alloc<(T1, T2)>((long)arr(a).Length * arr(b).Length);
        int k = 0;
        foreach (var x in a)
            foreach (var y in b)
                r[k++] = (x, y);
        return r;
    }
    /// <summary>행과 열을 바꿈 (길이가 다르면 오류)</summary>
    [Pure]
    public static T[][] Transpose<T>(T[][] arrays)
    {
        if (arr(arrays).Length == 0)
            return System.Array.Empty<T[]>();
        int n = arr(arrays[0]).Length;
        foreach (var a in arrays)
            sameLength(arr(a).Length , n);
        var r = new T[n][];
        for (int j = 0 ; j < n ; j++)
        {
            r[j] = new T[arrays.Length];
            for (int i = 0 ; i < arrays.Length ; i++)
                r[j][i] = arrays[i][j];
        }
        return r;
    }

    // ---------- 정렬 (안정 정렬) ----------

    public static void SortInPlace<T>(T[] array) => sortInPlace(arr(array) , comparer<T>());
    public static void SortInPlaceBy<T, K>(T[] array , Func<T , K> key) => sortedByKey(arr(array) , key , false).CopyTo(array , 0);
    /// <summary>comparer a b가 음수면 a가 앞</summary>
    public static void SortInPlaceWith<T>(T[] array , Func<T , T , int> comparer) => sortInPlace(arr(array) , Comparer<T>.Create((a , b) => comparer(a , b)));
    /// <summary>key가 작은 것부터 (새 배열)</summary>
    public static T[] SortBy<T, K>(T[] array , Func<T , K> key) => sortedByKey(arr(array) , key , false);
    public static T[] SortByDescending<T, K>(T[] array , Func<T , K> key) => sortedByKey(arr(array) , key , true);
    /// <summary>큰 것부터 (새 배열)</summary>
    public static T[] SortDescending<T>(T[] array) => sortedByKey(arr(array) , x => x , true);
    /// <summary>comparer a b가 음수면 a가 앞 (새 배열)</summary>
    public static T[] SortWith<T>(T[] array , Func<T , T , int> comparer)
    {
        var r = (T[])arr(array).Clone();
        sortInPlace(r , Comparer<T>.Create((a , b) => comparer(a , b)));
        return r;
    }

    static T[] sortedByKey<T, K>(T[] array , Func<T , K> key , bool descending)
    {
        var keys = new K[array.Length];
        for (int i = 0 ; i < keys.Length ; i++)
            keys[i] = key(array[i]);
        var cmp = Comparers.For<K>();
        var order = Enumerable.Range(0 , keys.Length).ToArray();
        System.Array.Sort(order , (a , b) => {
            int c = cmp.Compare(keys[a] , keys[b]);
            if (descending)
                c = -c;
            return c != 0 ? c : a.CompareTo(b);
        });
        var r = new T[array.Length];
        for (int i = 0 ; i < r.Length ; i++)
            r[i] = array[order[i]];
        return r;
    }

    // ---------- 난수 (By: 0 이상 1 미만의 double을 주는 함수, With: 시드를 정한 Random) ----------

    public static T RandomChoiceBy<T>(T[] array , Func<double> randomizer) => Randoms.Choice(array , Randoms.By(randomizer));
    public static T RandomChoiceWith<T>(T[] array , SeededRandom random) => Randoms.Choice(array , Randoms.With(random));
    public static T[] RandomChoicesBy<T>(T[] array , int count , Func<double> randomizer) => Randoms.Choices(array , count , Randoms.By(randomizer));
    public static T[] RandomChoicesWith<T>(T[] array , int count , SeededRandom random) => Randoms.Choices(array , count , Randoms.With(random));
    public static T[] RandomSampleBy<T>(T[] array , int count , Func<double> randomizer) => Randoms.Sample(array , count , Randoms.By(randomizer));
    public static T[] RandomSampleWith<T>(T[] array , int count , SeededRandom random) => Randoms.Sample(array , count , Randoms.With(random));
    public static T[] RandomShuffleBy<T>(T[] array , Func<double> randomizer) => Randoms.Shuffled(array , Randoms.By(randomizer));
    public static T[] RandomShuffleWith<T>(T[] array , SeededRandom random) => Randoms.Shuffled(array , Randoms.With(random));
    public static void RandomShuffleInPlaceBy<T>(T[] array , Func<double> randomizer) => Randoms.Shuffle(arr(array) , Randoms.By(randomizer));
    public static void RandomShuffleInPlaceWith<T>(T[] array , SeededRandom random) => Randoms.Shuffle(arr(array) , Randoms.With(random));
}

/// <summary>T?를 돌려주는 함수의 참조 타입 쪽 (문자열, 리스트, 클래스 등)</summary>
[JyunoNamespace("Jyuno.Array")]
[JyunoExtends(typeof(Array))]
public static class ArrayRefLibrary
{
    static T[] arr<T>(T[] a) => a ?? throw new NullReferenceException();

    public static T? TryItem<T>(T[] array , int index) where T : class => (uint)index < (uint)arr(array).Length ? array[index] : null;
    public static T? TryHead<T>(T[] array) where T : class => arr(array).Length > 0 ? array[0] : null;
    public static T? TryLast<T>(T[] array) where T : class => arr(array).Length > 0 ? array[^1] : null;
    public static T? TryExactlyOne<T>(T[] array) where T : class => arr(array).Length == 1 ? array[0] : null;
    public static T? TryFind<T>(T[] array , Func<T , bool> predicate) where T : class
    {
        int i = ArrayLibrary.FindIndexOrNot(array , predicate);
        return i >= 0 ? array[i] : null;
    }
    public static T? TryFindBack<T>(T[] array , Func<T , bool> predicate) where T : class
    {
        int i = ArrayLibrary.FindIndexBackOrNot(array , predicate);
        return i >= 0 ? array[i] : null;
    }
    public static U[] Choose<T, U>(T[] array , Func<T , U?> f) where U : class
    {
        var r = new List<U>();
        foreach (var x in arr(array))
            if (f(x) is U u)
                r.Add(u);
        return r.ToArray();
    }
    public static U Pick<T, U>(T[] array , Func<T , U?> f) where U : class
    {
        foreach (var x in arr(array))
            if (f(x) is U u)
                return u;
        throw ArrayLibrary.NotFound();
    }
    public static U? TryPick<T, U>(T[] array , Func<T , U?> f) where U : class
    {
        foreach (var x in arr(array))
            if (f(x) is U u)
                return u;
        return null;
    }
}

/// <summary>실행마다 다른 난수로 고르고 섞음 (Random 묶음)</summary>
[JyunoNamespace("Jyuno.Array")]
[JyunoExtends(typeof(Array))]
public static class ArrayRandomLibrary
{
    public static T RandomChoice<T>(ExecContext ctx , T[] array) => Randoms.Choice(array , ctx.Rng.Next);
    public static T[] RandomChoices<T>(ExecContext ctx , T[] array , int count) => Randoms.Choices(array , count , ctx.Rng.Next);
    public static T[] RandomSample<T>(ExecContext ctx , T[] array , int count) => Randoms.Sample(array , count , ctx.Rng.Next);
    public static T[] RandomShuffle<T>(ExecContext ctx , T[] array) => Randoms.Shuffled(array , ctx.Rng.Next);
    public static void RandomShuffleInPlace<T>(ExecContext ctx , T[] array) => Randoms.Shuffle(array ?? throw new NullReferenceException() , ctx.Rng.Next);
}

/// <summary>배열의 난수 함수 (next n은 0 이상 n 미만): Native JS 런타임과 같은 순서로 난수를 씀</summary>
static class Randoms
{
    public static Func<int , int> By(Func<double> randomizer) => n => {
        double r = randomizer();
        if (!(r >= 0 && r < 1))
            throw new JyunoException("난수 함수는 0 이상 1 미만의 값을 돌려줘야 합니다.");
        return (int)(r * n);
    };

    public static Func<int , int> With(SeededRandom random)
    {
        if (random is null)
            throw new NullReferenceException();
        return random.Next;
    }

    public static T Choice<T>(T[] array , Func<int , int> next)
    {
        if ((array ?? throw new NullReferenceException()).Length == 0)
            throw ArrayLibrary.EmptyArray();
        return array[next(array.Length)];
    }

    /// <summary>count번 고름 (같은 원소가 여러번 나올수 있음)</summary>
    public static T[] Choices<T>(T[] array , int count , Func<int , int> next)
    {
        if (count < 0)
            throw new JyunoException("개수는 0 이상이어야 합니다.");
        if ((array ?? throw new NullReferenceException()).Length == 0 && count > 0)
            throw ArrayLibrary.EmptyArray();
        Limits.Count(count);
        var r = new T[count];
        for (int i = 0 ; i < count ; i++)
            r[i] = array[next(array.Length)];
        return r;
    }

    /// <summary>다른 자리의 원소 count개 (앞에서부터 섞는 Fisher-Yates)</summary>
    public static T[] Sample<T>(T[] array , int count , Func<int , int> next)
    {
        if (count < 0)
            throw new JyunoException("개수는 0 이상이어야 합니다.");
        if (count > (array ?? throw new NullReferenceException()).Length)
            throw new JyunoException("개수가 배열의 길이보다 큽니다.");
        var pool = (T[])array.Clone();
        for (int i = 0 ; i < count ; i++)
        {
            int j = i + next(pool.Length - i);
            (pool[i], pool[j]) = (pool[j], pool[i]);
        }
        return pool[..count];
    }

    public static T[] Shuffled<T>(T[] array , Func<int , int> next)
    {
        var r = (T[])(array ?? throw new NullReferenceException()).Clone();
        Shuffle(r , next);
        return r;
    }

    /// <summary>뒤에서부터 섞는 Fisher-Yates (List.Shuffle과 같음)</summary>
    public static void Shuffle<T>(T[] array , Func<int , int> next)
    {
        for (int i = array.Length - 1 ; i > 0 ; i--)
        {
            int j = next(i + 1);
            (array[i], array[j]) = (array[j], array[i]);
        }
    }
}
