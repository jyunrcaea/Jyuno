using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Jyuno.Execution;

namespace Jyuno.Library;

// Jyuno 네임스페이스의 기본 라이브러리. 이름은 .NET을 따릅니다.
// 메서드의 첫 매개변수가 ExecContext면 스크립트는 그 매개변수를 보지 않고, 실행 문맥이 자동으로 들어갑니다.
// AOT로 만든 C# 코드가 직접 부르므로 public입니다.

[JyunoNamespace("Jyuno.Console")]
public static class ConsoleLibrary
{
    public static void Write(ExecContext ctx , object? value) => ctx.Out.Write(Values.Show(value));
    public static void WriteLine(ExecContext ctx , object? value) => ctx.Out.WriteLine(Values.Show(value));
    public static void WriteLine(ExecContext ctx) => ctx.Out.WriteLine();
    /// <summary>한 줄을 읽음 (입력이 끝났으면 빈 문자열)</summary>
    public static string ReadLine(ExecContext ctx) => ctx.In.ReadLine() ?? "";
}

[JyunoNamespace("Jyuno")]
public static class TimeLibrary
{
    /// <summary>
    /// 밀리초 동안 기다림. 실행이 취소되거나(Run의 토큰) 바깥 ttl의 시간이 되면 끝까지 기다리지 않고 바로 깨어나서 그 처리를 함
    /// </summary>
    public static void Wait(ExecContext ctx , long milliseconds) => ctx.Wait(milliseconds);
}

[JyunoNamespace("Jyuno.Math")]
[Pure]
public static class MathLibrary
{
    public const double PI = System.Math.PI;
    public const double E = System.Math.E;
    public const double Tau = System.Math.PI * 2;

    public static T Abs<[Numeric] T>(T value) => NumOps<T>.Abs(value);
    public static T Max<[Numeric] T>(T a , T b) => NumOps<T>.Max(a , b);
    public static T Min<[Numeric] T>(T a , T b) => NumOps<T>.Min(a , b);
    public static int Sign<[Numeric] T>(T value) => NumOps<T>.Sign(value);
    public static T Clamp<[Numeric] T>(T value , T min , T max) => NumOps<T>.Min(NumOps<T>.Max(value , min) , max);

    public static double Sqrt(double x) => System.Math.Sqrt(x);
    public static double Pow(double x , double y) => System.Math.Pow(x , y);
    public static double Sin(double x) => System.Math.Sin(x);
    public static double Cos(double x) => System.Math.Cos(x);
    public static double Tan(double x) => System.Math.Tan(x);
    public static double Asin(double x) => System.Math.Asin(x);
    public static double Acos(double x) => System.Math.Acos(x);
    public static double Atan(double x) => System.Math.Atan(x);
    public static double Atan2(double y , double x) => System.Math.Atan2(y , x);
    public static double Log(double x) => System.Math.Log(x);
    public static double Log(double x , double newBase) => System.Math.Log(x , newBase);
    public static double Log10(double x) => System.Math.Log10(x);
    public static double Exp(double x) => System.Math.Exp(x);
    public static double Floor(double x) => System.Math.Floor(x);
    public static double Ceiling(double x) => System.Math.Ceiling(x);
    /// <summary>반올림 (0.5는 0에서 먼 쪽으로)</summary>
    public static double Round(double x) => System.Math.Round(x , MidpointRounding.AwayFromZero);
    public static double Round(double x , int digits) => System.Math.Round(x , digits , MidpointRounding.AwayFromZero);
    public static double Truncate(double x) => System.Math.Truncate(x);
}

[JyunoNamespace("Jyuno.Random")]
public static class RandomLibrary
{
    public static int Next(ExecContext ctx) => ctx.Rng.Next();
    public static int Next(ExecContext ctx , int max) => ctx.Rng.Next(max);
    public static int Next(ExecContext ctx , int min , int max) => ctx.Rng.Next(min , max);
    public static double NextDouble(ExecContext ctx) => ctx.Rng.NextDouble();
    /// <summary>암호학적으로 안전한 난수 (예측할수 없음)</summary>
    public static int Secure(int max) => RandomNumberGenerator.GetInt32(max);
    public static int Secure(int min , int max) => RandomNumberGenerator.GetInt32(min , max);
}

[JyunoNamespace("Jyuno.String")]
[JyunoExtends(typeof(string))]
[Pure]
public static class StringLibrary
{
    public static string Trim(string s) => s.Trim();
    public static string TrimStart(string s) => s.TrimStart();
    public static string TrimEnd(string s) => s.TrimEnd();
    public static string[] Split(string s , string separator) => separator.Length == 1
        ? s.Split(separator[0])
        : s.Split(new[] { separator } , StringSplitOptions.None);
    public static string Join<T>(string separator , List<T> items) => string.Join(separator , items.Select(i => Values.Show(i)));
    public static string Join<T>(string separator , T[] items) => string.Join(separator , items.Select(i => Values.Show(i)));
    public static string Repeat(string s , int count)
    {
        if (count < 0)
            throw new JyunoException("반복 횟수는 0 이상이어야 합니다.");
        Limits.Length((long)s.Length * count);
        var sb = new StringBuilder(s.Length * count);
        for (int i = 0 ; i < count ; i++)
            sb.Append(s);
        return sb.ToString();
    }
    public static bool Contains(string s , string value) => s.IndexOf(value , StringComparison.Ordinal) >= 0;
    public static bool StartsWith(string s , string value) => s.StartsWith(value , StringComparison.Ordinal);
    public static bool EndsWith(string s , string value) => s.EndsWith(value , StringComparison.Ordinal);
    public static int IndexOf(string s , string value) => s.IndexOf(value , StringComparison.Ordinal);
    public static int LastIndexOf(string s , string value) => s.LastIndexOf(value , StringComparison.Ordinal);
    public static string Replace(string s , string oldValue , string newValue) => oldValue.Length == 0
        ? throw new JyunoException("바꿀 문자열이 비어 있습니다.")
        : s.Replace(oldValue , newValue);
    public static string Substring(string s , int start) => s.Substring(start);
    public static string Substring(string s , int start , int length) => s.Substring(start , length);
    public static string ToUpper(string s) => s.ToUpperInvariant();
    public static string ToLower(string s) => s.ToLowerInvariant();
    public static bool IsNullOrEmpty(string? s) => string.IsNullOrEmpty(s);
    public static string Reverse(string s)
    {
        var chars = s.ToCharArray();
        System.Array.Reverse(chars);
        return new string(chars);
    }
    public static int Compare(string a , string b) => string.CompareOrdinal(a , b);
    public static string Concat(string a , string b) => a + b;
    public static string PadLeft(string s , int width)
    {
        Limits.Length(width);
        return s.PadLeft(width);
    }
    public static string PadRight(string s , int width)
    {
        Limits.Length(width);
        return s.PadRight(width);
    }
    public static char[] ToCharArray(string s) => s.ToCharArray();
    public static string FromChars(char[] chars) => new(chars);
}

[JyunoNamespace("Jyuno.Char")]
[JyunoExtends(typeof(char))]
[Pure]
public static class CharLibrary
{
    public static bool IsDigit(char c) => char.IsDigit(c);
    public static bool IsLetter(char c) => char.IsLetter(c);
    public static bool IsLetterOrDigit(char c) => char.IsLetterOrDigit(c);
    public static bool IsWhiteSpace(char c) => char.IsWhiteSpace(c);
    public static bool IsUpper(char c) => char.IsUpper(c);
    public static bool IsLower(char c) => char.IsLower(c);
    public static char ToUpper(char c) => char.ToUpperInvariant(c);
    public static char ToLower(char c) => char.ToLowerInvariant(c);
}

[JyunoNamespace("Jyuno.Convert")]
[Pure]
public static class ConvertLibrary
{
    const NumberStyles integer = NumberStyles.Integer;
    const NumberStyles real = NumberStyles.Float | NumberStyles.AllowThousands;
    public static int ToInt32(string s) => int.Parse(s.Trim() , integer , CultureInfo.InvariantCulture);
    public static long ToInt64(string s) => long.Parse(s.Trim() , integer , CultureInfo.InvariantCulture);
    public static double ToDouble(string s) => double.Parse(s.Trim() , real , CultureInfo.InvariantCulture);
    public static decimal ToDecimal(string s) => decimal.Parse(s.Trim() , real , CultureInfo.InvariantCulture);
    public static bool ToBoolean(string s) => s.Trim() switch {
        "true" or "True" => true,
        "false" or "False" => false,
        _ => throw new FormatException()
    };
    public static string ToString<T>(T value) => Values.Show(value);
}

[JyunoNamespace("Jyuno.List")]
[JyunoExtends(typeof(List<>))]
public static class ListLibrary
{
    [Pure] public static List<T> New<T>() => new();
    public static void Add<T>(List<T> list , T item) => list.Add(item);
    public static void AddRange<T>(List<T> list , List<T> items)
    {
        Limits.Count((long)list.Count + items.Count);
        list.AddRange(items);
    }
    public static void Insert<T>(List<T> list , int index , T item) => list.Insert(index , item);
    public static void RemoveAt<T>(List<T> list , int index) => list.RemoveAt(index);
    public static bool Remove<T>(List<T> list , T item) => list.Remove(item);
    public static void Clear<T>(List<T> list) => list.Clear();
    public static bool Contains<T>(List<T> list , T item) => list.Contains(item);
    public static int IndexOf<T>(List<T> list , T item) => list.IndexOf(item);
    public static void Reverse<T>(List<T> list) => list.Reverse();
    public static List<T> Copy<T>(List<T> list) => new(list);
    public static List<T> Concat<T>(List<T> a , List<T> b)
    {
        Limits.Count((long)a.Count + b.Count);
        var result = new List<T>(a.Count + b.Count);
        result.AddRange(a);
        result.AddRange(b);
        return result;
    }
    public static List<T> Except<T>(List<T> a , List<T> b)
    {
        var remove = new HashSet<T>(b);
        return a.Where(x => !remove.Contains(x)).ToList();
    }
    public static void ForEach<T>(List<T> list , Action<T> action)
    {
        for (int i = 0 ; i < list.Count ; i++)
            action(list[i]);
    }
    public static bool Any<T>(List<T> list , Func<T , bool> predicate)
    {
        for (int i = 0 ; i < list.Count ; i++)
            if (predicate(list[i]))
                return true;
        return false;
    }
    public static bool All<T>(List<T> list , Func<T , bool> predicate)
    {
        for (int i = 0 ; i < list.Count ; i++)
            if (!predicate(list[i]))
                return false;
        return true;
    }
    public static int Count<T>(List<T> list , Func<T , bool> predicate)
    {
        int n = 0;
        for (int i = 0 ; i < list.Count ; i++)
            if (predicate(list[i]))
                n++;
        return n;
    }
    public static List<T> Where<T>(List<T> list , Func<T , bool> predicate)
    {
        var result = new List<T>();
        for (int i = 0 ; i < list.Count ; i++)
            if (predicate(list[i]))
                result.Add(list[i]);
        return result;
    }
    public static List<R> Select<T, R>(List<T> list , Func<T , R> selector)
    {
        var result = new List<R>(list.Count);
        for (int i = 0 ; i < list.Count ; i++)
            result.Add(selector(list[i]));
        return result;
    }
    public static T Aggregate<T>(List<T> list , Func<T , T , T> func)
    {
        if (list.Count == 0)
            throw new JyunoException("빈 리스트입니다.");
        T acc = list[0];
        for (int i = 1 ; i < list.Count ; i++)
            acc = func(acc , list[i]);
        return acc;
    }
    public static A Aggregate<T, A>(List<T> list , A seed , Func<A , T , A> func)
    {
        A acc = seed;
        for (int i = 0 ; i < list.Count ; i++)
            acc = func(acc , list[i]);
        return acc;
    }
    /// <summary>조건에 맞는 첫 원소의 인덱스 (없으면 -1)</summary>
    public static int FindIndex<T>(List<T> list , Func<T , bool> predicate)
    {
        for (int i = 0 ; i < list.Count ; i++)
            if (predicate(list[i]))
                return i;
        return -1;
    }
    public static T First<T>(List<T> list) => list.Count > 0 ? list[0] : throw new JyunoException("빈 리스트입니다.");
    public static T Last<T>(List<T> list) => list.Count > 0 ? list[list.Count - 1] : throw new JyunoException("빈 리스트입니다.");
    public static T Sum<[Numeric] T>(List<T> list)
    {
        T acc = NumOps<T>.FromLong(0);
        for (int i = 0 ; i < list.Count ; i++)
            acc = NumOps<T>.Add(acc , list[i]);
        return acc;
    }
    public static T Max<[Numeric] T>(List<T> list) => list.Count == 0 ? throw new JyunoException("빈 리스트입니다.") : list.Aggregate(NumOps<T>.Max);
    public static T Min<[Numeric] T>(List<T> list) => list.Count == 0 ? throw new JyunoException("빈 리스트입니다.") : list.Aggregate(NumOps<T>.Min);
    public static void Sort<T>(List<T> list) => ArrayLibrary.Sort(list);
    public static void Sort<T>(List<T> list , Func<T , T , bool> less) => ArrayLibrary.Sort(list , less);
    public static T[] ToArray<T>(List<T> list) => list.ToArray();

    /// <summary>start부터 count개 (새 리스트)</summary>
    public static List<T> Slice<T>(List<T> list , int start , int count) =>
        start < 0 || count < 0 || start > list.Count - count ? throw new IndexOutOfRangeException() : list.GetRange(start , count);
    /// <summary>앞에서 count개 (모자라면 있는 만큼)</summary>
    public static List<T> Take<T>(List<T> list , int count) => list.GetRange(0 , Math.Max(0 , Math.Min(count , list.Count)));
    /// <summary>앞에서 count개를 뺀 나머지</summary>
    public static List<T> Skip<T>(List<T> list , int count)
    {
        int s = Math.Max(0 , Math.Min(count , list.Count));
        return list.GetRange(s , list.Count - s);
    }
    /// <summary>같은 값은 처음 것만 (순서 유지)</summary>
    public static List<T> Distinct<T>(List<T> list)
    {
        var seen = new HashSet<T>();
        var result = new List<T>();
        foreach (var x in list)
            if (seen.Add(x))
                result.Add(x);
        return result;
    }
    /// <summary>key가 작은 것부터 (안정 정렬, 새 리스트)</summary>
    public static List<T> OrderBy<T, K>(List<T> list , Func<T , K> key) => sortedBy(list , key , false);
    /// <summary>key가 큰 것부터 (안정 정렬, 새 리스트)</summary>
    public static List<T> OrderByDescending<T, K>(List<T> list , Func<T , K> key) => sortedBy(list , key , true);
    static List<T> sortedBy<T, K>(List<T> list , Func<T , K> key , bool descending)
    {
        var keys = new K[list.Count];
        for (int i = 0 ; i < keys.Length ; i++)
            keys[i] = key(list[i]);
        var cmp = Comparers.For<K>();
        var order = Enumerable.Range(0 , keys.Length).ToArray();
        // 안정 정렬: 같으면 원래 순서
        System.Array.Sort(order , (a , b) => {
            int c = cmp.Compare(keys[a] , keys[b]);
            if (descending)
                c = -c;
            return c != 0 ? c : a.CompareTo(b);
        });
        var result = new List<T>(keys.Length);
        foreach (var i in order)
            result.Add(list[i]);
        return result;
    }
    /// <summary>key가 같은 것끼리 (처음 나온 순서)</summary>
    public static Dictionary<K , List<T>> GroupBy<T, K>(List<T> list , Func<T , K> key) where K : notnull
    {
        var result = new Dictionary<K , List<T>>();
        foreach (var x in list)
        {
            var k = CollectionErrors.Key(key(x));
            if (!result.TryGetValue(k , out var group))
                result.Add(k , group = new List<T>());
            group.Add(x);
        }
        return result;
    }
    /// <summary>원소마다 키와 값 (키가 같으면 오류)</summary>
    public static Dictionary<K , V> ToDictionary<T, K, V>(List<T> list , Func<T , K> key , Func<T , V> value) where K : notnull
    {
        var result = new Dictionary<K , V>();
        foreach (var x in list)
        {
            var k = CollectionErrors.Key(key(x));
            var v = value(x);
            if (result.ContainsKey(k))
                throw CollectionErrors.DuplicateKey(k);
            result.Add(k , v);
        }
        return result;
    }
    public static HashSet<T> ToHashSet<T>(List<T> list)
    {
        var result = new HashSet<T>();
        foreach (var x in list)
            result.Add(x);
        return result;
    }
    /// <summary>조건에 맞는 첫 원소 (없으면 오류)</summary>
    public static T Find<T>(List<T> list , Func<T , bool> predicate)
    {
        for (int i = 0 ; i < list.Count ; i++)
            if (predicate(list[i]))
                return list[i];
        throw new JyunoException("조건에 맞는 원소가 없습니다.");
    }
    /// <summary>조건에 맞는 원소를 모두 뺌 (뺀 개수)</summary>
    public static int RemoveAll<T>(List<T> list , Func<T , bool> predicate)
    {
        var keep = new List<T>(list.Count);
        foreach (var x in list)
            if (!predicate(x))
                keep.Add(x);
        int removed = list.Count - keep.Count;
        list.Clear();
        list.AddRange(keep);
        return removed;
    }
    /// <summary>마지막 원소를 빼서 돌려줌</summary>
    public static T Pop<T>(List<T> list)
    {
        if (list.Count == 0)
            throw new JyunoException("빈 리스트입니다.");
        var x = list[list.Count - 1];
        list.RemoveAt(list.Count - 1);
        return x;
    }
    /// <summary>두 리스트를 같은 자리끼리 (짧은 쪽 길이)</summary>
    public static List<R> Zip<A, B, R>(List<A> a , List<B> b , Func<A , B , R> f)
    {
        int n = Math.Min(a.Count , b.Count);
        var result = new List<R>(n);
        for (int i = 0 ; i < n ; i++)
            result.Add(f(a[i] , b[i]));
        return result;
    }
    public static int LastIndexOf<T>(List<T> list , T item) => list.LastIndexOf(item);
    /// <summary>정렬된 리스트에서 찾음 (없으면 들어갈 자리의 비트 반전, 음수)</summary>
    public static int BinarySearch<T>(List<T> list , T item) => ArrayLibrary.Search(list , item);
    public static double Average<[Numeric] T>(List<T> list)
    {
        if (list.Count == 0)
            throw new JyunoException("빈 리스트입니다.");
        double sum = 0;
        foreach (var x in list)
            sum += NumOps<T>.ToDouble(x);
        return sum / list.Count;
    }
}

[JyunoNamespace("Jyuno.Array")]
[JyunoExtends(typeof(Array))]
public static class ArrayLibrary
{
    /// <summary>0부터 count-1까지</summary>
    [Pure]
    public static List<T> Range<[Integral] T>(T count)
    {
        long n = NumOps<T>.ToLong(count);
        if (n < 0)
            throw new JyunoException("개수는 0 이상이어야 합니다.");
        Limits.Count(n);
        var result = new List<T>((int)Math.Min(n , 1 << 20));
        for (long i = 0 ; i < n ; i++)
            result.Add(NumOps<T>.FromLong(i));
        return result;
    }
    /// <summary>start부터 count개</summary>
    [Pure]
    public static List<T> Range<[Integral] T>(T start , T count)
    {
        long s = NumOps<T>.ToLong(start), n = NumOps<T>.ToLong(count);
        if (n < 0)
            throw new JyunoException("개수는 0 이상이어야 합니다.");
        Limits.Count(n);
        var result = new List<T>((int)Math.Min(n , 1 << 20));
        for (long i = 0 ; i < n ; i++)
            result.Add(NumOps<T>.FromLong(s + i));
        return result;
    }
    public static T[] New<T>(int length)
    {
        if (length < 0)
            throw new OverflowException();
        Limits.Count(length);
        return new T[length];
    }

    static IComparer<T> comparer<T>() => typeof(T) == typeof(string) ? (IComparer<T>)(object)StringComparer.Ordinal : Comparer<T>.Default;

    /// <summary>안정 정렬 (같은 값의 순서가 유지됨, 문자열은 서수 비교)</summary>
    public static void Sort<T>(List<T> list) => sortInPlace(list , comparer<T>());
    /// <summary>less a b가 참이면 a가 앞 (안정 정렬)</summary>
    public static void Sort<T>(List<T> list , Func<T , T , bool> less) => sortInPlace(list , byLess(less));
    public static void Sort<T>(T[] array) => sortInPlace(array , comparer<T>());
    public static void Sort<T>(T[] array , Func<T , T , bool> less) => sortInPlace(array , byLess(less));
    public static void Reverse<T>(T[] array) => System.Array.Reverse(array);
    public static int IndexOf<T>(T[] array , T item) => System.Array.IndexOf(array , item);
    public static List<T> ToList<T>(T[] array) => new(array);
    public static bool Contains<T>(T[] array , T item) => System.Array.IndexOf(array , item) >= 0;
    public static int LastIndexOf<T>(T[] array , T item) => System.Array.LastIndexOf(array , item);
    public static void Fill<T>(T[] array , T value)
    {
        for (int i = 0 ; i < array.Length ; i++)
            array[i] = value;
    }
    public static T[] Copy<T>(T[] array) => (T[])array.Clone();
    /// <summary>start부터 count개 (새 배열)</summary>
    public static T[] Slice<T>(T[] array , int start , int count)
    {
        if (start < 0 || count < 0 || start > array.Length - count)
            throw new IndexOutOfRangeException();
        var result = new T[count];
        System.Array.Copy(array , start , result , 0 , count);
        return result;
    }
    /// <summary>정렬된 배열에서 찾음 (없으면 들어갈 자리의 비트 반전, 음수)</summary>
    public static int BinarySearch<T>(T[] array , T item) => Search(array , item);

    internal static int Search<T>(IList<T> items , T item)
    {
        var cmp = comparer<T>();
        int lo = 0, hi = items.Count - 1;
        while (lo <= hi)
        {
            int i = lo + ((hi - lo) >> 1);
            int c = cmp.Compare(items[i] , item);
            if (c == 0)
                return i;
            if (c < 0)
                lo = i + 1;
            else
                hi = i - 1;
        }
        return ~lo;
    }

    static IComparer<T> byLess<T>(Func<T , T , bool> less) => Comparer<T>.Create((a , b) => less(a , b) ? -1 : less(b , a) ? 1 : 0);

    static void sortInPlace<T>(IList<T> items , IComparer<T> cmp)
    {
        var sorted = items.OrderBy(x => x , cmp).ToList();
        for (int i = 0 ; i < sorted.Count ; i++)
            items[i] = sorted[i];
    }
}

[JyunoNamespace("Jyuno")]
public static class ThreadLibrary
{
    /// <summary>스레드를 만듦 (t.Run으로 시작)</summary>
    public static JyunoThread Thread(ExecContext ctx , Action body) => new(ctx , body);
}

/// <summary>스레드 핸들의 함수 (t.Run, t.Pause 처럼 멤버로 부름)</summary>
[JyunoNamespace("Jyuno.Threading")]
[JyunoExtends(typeof(JyunoThread))]
public static class ThreadingLibrary
{
    /// <summary>시작 (두번 부르면 오류)</summary>
    public static void Run(JyunoThread t) => t.Run();
    /// <summary>일시정지 요청 (스레드가 yield 안의 확인 지점에 오면 멈춤, 기다리지 않음)</summary>
    public static void Pause(JyunoThread t) => t.Pause();
    /// <summary>일시정지를 풂</summary>
    public static void Resume(JyunoThread t) => t.Resume();
    /// <summary>중지 요청 (yield 안의 확인 지점에서 멈추고 finally를 돎, 기다리지 않음)</summary>
    public static void Stop(JyunoThread t) => t.Stop();
    /// <summary>끝날 때까지 기다림 (스레드가 오류로 끝났으면 그 오류를 던짐)</summary>
    public static void Join(ExecContext ctx , JyunoThread t) => t.Join(ctx , -1);
    /// <summary>밀리초까지 기다림 (끝났으면 true)</summary>
    public static bool Join(ExecContext ctx , JyunoThread t , long milliseconds) => t.Join(ctx , milliseconds);
    /// <summary>Created, Running, Paused, Stopped, Finished, Failed</summary>
    public static string State(JyunoThread t) => t.State;
    /// <summary>시작했고 아직 끝나지 않음 (Running, Paused)</summary>
    public static bool IsAlive(JyunoThread t) => t.IsAlive;
}
