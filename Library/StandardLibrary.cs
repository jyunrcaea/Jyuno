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
    /// <summary>세제곱근 (FreeBSD의 cbrt를 옮김: 네 방식이 같은 값)</summary>
    public static double Cbrt(double x)
    {
        const uint B1 = 715094163, B2 = 696219795;
        const double P0 = 1.87595182427177009643, P1 = -1.88497979543377169875, P2 = 1.621429720105354466140,
            P3 = -0.758397934778766047437, P4 = 0.145996192886612446982;
        ulong bits = (ulong)BitConverter.DoubleToInt64Bits(x);
        uint hx = (uint)(bits >> 32), low = (uint)bits;
        uint sign = hx & 0x80000000u;
        hx ^= sign;
        if (hx >= 0x7ff00000u)
            return x + x;
        double t;
        if (hx < 0x00100000u)
        {
            if ((hx | low) == 0)
                return x;
            t = 18014398509481984.0 * x;
            uint high = (uint)((ulong)BitConverter.DoubleToInt64Bits(t) >> 32);
            t = BitConverter.Int64BitsToDouble((long)((ulong)(sign | ((high & 0x7fffffffu) / 3 + B2)) << 32));
        }
        else
            t = BitConverter.Int64BitsToDouble((long)((ulong)(sign | (hx / 3 + B1)) << 32));
        double r = (t * t) * (t / x);
        t = t * ((P0 + r * (P1 + r * P2)) + ((r * r) * r) * (P3 + r * P4));
        ulong u = ((ulong)BitConverter.DoubleToInt64Bits(t) + 0x80000000UL) & 0xffffffffc0000000UL;
        t = BitConverter.Int64BitsToDouble((long)u);
        double s = t * t;
        r = x / s;
        double w = t + t;
        r = (r - t) / (w + r);
        return t + t * r;
    }
    public static double Log2(double x)
    {
#if NET5_0_OR_GREATER
        return System.Math.Log2(x);
#else
        if (x > 0 && !double.IsInfinity(x))
        {
            long bits = BitConverter.DoubleToInt64Bits(x);
            if ((bits & 0xFFFFFFFFFFFFFL) == 0 && (bits >> 52) != 0)
                return (bits >> 52) - 1023;
        }
        return System.Math.Log(x) / System.Math.Log(2);
#endif
    }
    /// <summary>√(x² + y²) (넘침 없이)</summary>
    public static double Hypot(double x , double y)
    {
        if (double.IsInfinity(x) || double.IsInfinity(y))
            return double.PositiveInfinity;
        if (double.IsNaN(x) || double.IsNaN(y))
            return double.NaN;
        double a = System.Math.Abs(x), b = System.Math.Abs(y);
        double big = System.Math.Max(a , b), small = System.Math.Min(a , b);
        if (big == 0)
            return 0;
        double r = small / big;
        return big * System.Math.Sqrt(1 + r * r);
    }
    public static double Sinh(double x) => System.Math.Sinh(x);
    public static double Cosh(double x) => System.Math.Cosh(x);
    public static double Tanh(double x) => System.Math.Tanh(x);
    public static bool IsNaN(double x) => double.IsNaN(x);
    /// <summary>무한대 (양, 음)</summary>
    public static bool IsInfinity(double x) => double.IsInfinity(x);
    /// <summary>NaN도 무한대도 아님</summary>
    public static bool IsFinite(double x) => !double.IsNaN(x) && !double.IsInfinity(x);
    /// <summary>a에서 b로 t만큼 (a + (b - a) × t)</summary>
    public static double Lerp(double a , double b , double t) => a + (b - a) * t;
    /// <summary>최대공약수 (항상 0 이상)</summary>
    public static long Gcd(long a , long b)
    {
        ulong g = gcd(magnitude(a) , magnitude(b));
        return g > long.MaxValue ? throw new OverflowException() : (long)g;
    }
    /// <summary>최소공배수 (항상 0 이상, 하나가 0이면 0)</summary>
    public static long Lcm(long a , long b)
    {
        if (a == 0 || b == 0)
            return 0;
        ulong x = magnitude(a), y = magnitude(b);
        ulong r = checked(x / gcd(x , y) * y);
        return r > long.MaxValue ? throw new OverflowException() : (long)r;
    }
    static ulong magnitude(long v) => v < 0 ? (ulong)(-(v + 1)) + 1 : (ulong)v;
    static ulong gcd(ulong a , ulong b)
    {
        while (b != 0)
            (a, b) = (b, a % b);
        return a;
    }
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

/// <summary>xs.Shuffle(): 실행마다 다른 순서로 섞음 (Random 묶음)</summary>
[JyunoNamespace("Jyuno.List")]
[JyunoExtends(typeof(List<>))]
public static class ShuffleLibrary
{
    public static void Shuffle<T>(ExecContext ctx , List<T> list)
    {
        if (list is null)
            throw new NullReferenceException();
        for (int i = list.Count - 1 ; i > 0 ; i--)
        {
            int j = ctx.Rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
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
    public static string PadLeft(string s , int width , char fill)
    {
        Limits.Length(width);
        return s.PadLeft(width , fill);
    }
    public static string PadRight(string s , int width , char fill)
    {
        Limits.Length(width);
        return s.PadRight(width , fill);
    }
    /// <summary>null이거나 비었거나 공백뿐</summary>
    public static bool IsNullOrWhiteSpace(string? s) => string.IsNullOrWhiteSpace(s);
    /// <summary>start부터 찾음 (없으면 -1)</summary>
    public static int IndexOf(string s , string value , int start)
    {
        if (start < 0 || start > s.Length)
            throw new IndexOutOfRangeException();
        return s.IndexOf(value ?? throw new NullReferenceException() , start , StringComparison.Ordinal);
    }
    public static string Insert(string s , int index , string value)
    {
        if (index < 0 || index > s.Length)
            throw new IndexOutOfRangeException();
        Limits.Length((long)s.Length + (value ?? throw new NullReferenceException()).Length);
        return s.Insert(index , value);
    }
    /// <summary>start부터 끝까지 지움</summary>
    public static string Remove(string s , int start)
    {
        if (start < 0 || start > s.Length)
            throw new IndexOutOfRangeException();
        return s.Substring(0 , start);
    }
    public static string Remove(string s , int start , int count)
    {
        if (start < 0 || count < 0 || (long)start + count > s.Length)
            throw new IndexOutOfRangeException();
        return s.Remove(start , count);
    }
    /// <summary>대소문자를 무시하고 같음 (글자마다 대문자로 바꿔 비교)</summary>
    public static bool EqualsIgnoreCase(string? a , string? b)
    {
        if (a is null || b is null)
            return a is null && b is null;
        if (a.Length != b.Length)
            return false;
        for (int i = 0 ; i < a.Length ; i++)
            if (char.ToUpperInvariant(a[i]) != char.ToUpperInvariant(b[i]))
                return false;
        return true;
    }
    /// <summary>"{0}, {1:F2}, {2,5}": 번호의 값을 서식대로 (D, X, F, N, E, P, 0.00 같은 서식)</summary>
    public static string Format<T0>(string format , T0 a) => TextFormat.Format(format , new object?[] { a });
    public static string Format<T0, T1>(string format , T0 a , T1 b) => TextFormat.Format(format , new object?[] { a , b });
    public static string Format<T0, T1, T2>(string format , T0 a , T1 b , T2 c) => TextFormat.Format(format , new object?[] { a , b , c });
    public static string Format<T0, T1, T2, T3>(string format , T0 a , T1 b , T2 c , T3 d) => TextFormat.Format(format , new object?[] { a , b , c , d });
    public static string Format<T0, T1, T2, T3, T4>(string format , T0 a , T1 b , T2 c , T3 d , T4 e) => TextFormat.Format(format , new object?[] { a , b , c , d , e });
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
    /// <summary>서식대로 (String.Format의 {0:서식}과 같음)</summary>
    public static string ToString<T>(T value , string format) => TextFormat.FormatValue(value , format);
    /// <summary>2~36진법 (음수는 앞에 -, 10 넘는 자리는 소문자)</summary>
    public static string ToString(long value , int radix)
    {
        checkRadix(radix);
        if (value == 0)
            return "0";
        ulong v = value < 0 ? (ulong)(-(value + 1)) + 1 : (ulong)value;
        var chars = new char[65];
        int i = chars.Length;
        while (v != 0)
        {
            int d = (int)(v % (ulong)radix);
            chars[--i] = (char)(d < 10 ? '0' + d : 'a' + d - 10);
            v /= (ulong)radix;
        }
        if (value < 0)
            chars[--i] = '-';
        return new string(chars , i , chars.Length - i);
    }
    /// <summary>2~36진법 문자열 → long (부호 가능, 대소문자 상관없음)</summary>
    public static long ToInt64(string s , int radix)
    {
        checkRadix(radix);
        string t = s.Trim();
        int i = 0;
        bool negative = false;
        if (t.Length > 0 && (t[0] == '+' || t[0] == '-'))
        {
            negative = t[0] == '-';
            i = 1;
        }
        if (i >= t.Length)
            throw new FormatException();
        ulong limit = negative ? 9223372036854775808UL : long.MaxValue;
        ulong v = 0;
        bool over = false;
        for ( ; i < t.Length ; i++)
        {
            char c = t[i];
            int d = c is >= '0' and <= '9' ? c - '0' : c is >= 'a' and <= 'z' ? c - 'a' + 10 : c is >= 'A' and <= 'Z' ? c - 'A' + 10 : 99;
            if (d >= radix)
                throw new FormatException();
            if (!over && (v > (limit - (ulong)d) / (ulong)radix))
                over = true;
            if (!over)
                v = v * (ulong)radix + (ulong)d;
        }
        if (over)
            throw new OverflowException();
        return negative ? (long)(0 - v) : (long)v;
    }
    static void checkRadix(int radix)
    {
        if (radix < 2 || radix > 36)
            throw new JyunoException("진법은 2부터 36까지입니다.");
    }
    /// <summary>읽지 못하면 null</summary>
    public static int? TryToInt32(string? s) => s is not null && int.TryParse(s.Trim() , integer , CultureInfo.InvariantCulture , out var v) ? v : null;
    public static long? TryToInt64(string? s) => s is not null && long.TryParse(s.Trim() , integer , CultureInfo.InvariantCulture , out var v) ? v : null;
    public static double? TryToDouble(string? s) => s is not null && double.TryParse(s.Trim() , real , CultureInfo.InvariantCulture , out var v) ? v : null;
    public static bool? TryToBoolean(string? s) => s?.Trim() switch {
        "true" or "True" => true,
        "false" or "False" => false,
        _ => null
    };
}

[JyunoNamespace("Jyuno.List")]
[JyunoExtends(typeof(List<>))]
public static class ListLibrary
{
    [Pure] public static List<T> New<T>() => new();
    public static void Add<T>(List<T> list , T item)
    {
        // 자주 부르므로 상한은 자리가 모자라 늘릴 때만 봄. 늘리는 크기도 상한까지라서 상한을 넘기는 Add는 반드시 여기를 지남
        // (PriorityQueue와 같은 방식. 호스트가 넘긴 리스트처럼 처음부터 자리가 상한보다 큰 리스트는 그 자리까지)
        if (list.Count == list.Capacity)
            grow(list);
        Memory.Grow<T>(1);
        list.Add(item);
    }

    static void grow<T>(List<T> list)
    {
        int count = list.Count;
        Limits.Count(count + 1L);
        long want = count == 0 ? 4 : count * 2L;
        list.Capacity = (int)Math.Min(want , Math.Min(Limits.MaxCollectionCount , 0x7FFFFFC7));
    }
    public static void AddRange<T>(List<T> list , List<T> items)
    {
        Limits.Count((long)list.Count + items.Count);
        Memory.Grow<T>(items.Count);
        list.AddRange(items);
    }
    public static void Insert<T>(List<T> list , int index , T item)
    {
        Limits.Count(list.Count + 1L);
        Memory.Grow<T>(1);
        list.Insert(index , item);
    }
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
    /// <summary>시드를 정한 난수로 섞음 (같은 시드면 어디서나 같은 순서)</summary>
    public static void Shuffle<T>(List<T> list , SeededRandom random)
    {
        if (list is null || random is null)
            throw new NullReferenceException();
        for (int i = list.Count - 1 ; i > 0 ; i--)
        {
            int j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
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
public static partial class ArrayLibrary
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
    [NoTrack] public static string State(JyunoThread t) => t.State;
    /// <summary>시작했고 아직 끝나지 않음 (Running, Paused)</summary>
    public static bool IsAlive(JyunoThread t) => t.IsAlive;
}
