using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Jyuno.Execution;

namespace Jyuno.Library;

/// <summary>
/// String.Format과 숫자 서식. .NET의 ToString(format)을 쓰지 않고 정확한 십진수로 직접 계산해서
/// Native JS 런타임과 결과가 같습니다. 서식: D, X, F, N, E, P, G (뒤에 자릿수), 0 # , . % 로 만든 사용자 지정 서식, 날짜는 날짜 서식.
/// </summary>
internal static class TextFormat
{
    /// <summary>|값| = Digits × 10^Exp</summary>
    struct Num
    {
        public bool Negative;
        public BigInteger Digits;
        public int Exp;
        public bool Integral;
        /// <summary>X 서식의 2의 보수 비트 수 (부호 있는 정수만, 그 외는 0)</summary>
        public int Bits;
        public string? Special;
    }

    static JyunoException badFormat() => new(JyunoErrorCode.InvalidFormat , "서식 문자열이 올바르지 않습니다.");

    static bool number(object? v , out Num n)
    {
        n = default;
        switch (v)
        {
            case sbyte x: n = integer(x , 8); return true;
            case short x: n = integer(x , 16); return true;
            case int x: n = integer(x , 32); return true;
            case long x: n = integer(x , 64); return true;
            case byte x: n = integer(x , 0); return true;
            case ushort x: n = integer(x , 0); return true;
            case uint x: n = integer(x , 0); return true;
            case ulong x: n = integer(x , 0); return true;
            case BigInteger x: n = integer(x , 0); return true;
            case float x: n = real(x); return true;
            case double x: n = real(x); return true;
            case decimal x:
            {
                int[] parts = decimal.GetBits(x);
                var digits = ((BigInteger)(uint)parts[2] << 64) | ((BigInteger)(uint)parts[1] << 32) | (uint)parts[0];
                n = new Num { Negative = parts[3] < 0 , Digits = digits , Exp = -((parts[3] >> 16) & 0xFF) };
                return true;
            }
        }
        return false;
    }

    static Num integer(BigInteger v , int bits) => new() { Negative = v.Sign < 0 , Digits = BigInteger.Abs(v) , Integral = true , Bits = bits };

    static Num real(double d)
    {
        if (double.IsNaN(d))
            return new Num { Special = "NaN" };
        if (double.IsInfinity(d))
            return new Num { Special = d > 0 ? "Infinity" : "-Infinity" };
        long bits = BitConverter.DoubleToInt64Bits(d);
        int e = (int)((bits >> 52) & 0x7FF);
        long m = bits & 0xFFFFFFFFFFFFFL;
        if (e == 0)
            e = 1;
        else
            m |= 1L << 52;
        e -= 1075;
        var n = new Num { Negative = bits < 0 };
        if (e >= 0)
            n.Digits = (BigInteger)m << e;
        else
        {
            n.Digits = m * BigInteger.Pow(5 , -e);
            n.Exp = e;
        }
        return n;
    }

    static readonly BigInteger ten = 10;

    /// <summary>값 × 10^frac을 반올림한 정수 (0.5는 0에서 먼 쪽)</summary>
    static BigInteger scaled(Num n , int frac)
    {
        int shift = n.Exp + frac;
        if (shift >= 0)
            return n.Digits * BigInteger.Pow(ten , shift);
        var div = BigInteger.Pow(ten , -shift);
        var q = BigInteger.DivRem(n.Digits , div , out var r);
        return r * 2 >= div ? q + 1 : q;
    }

    /// <summary>정수 q를 소수 frac자리로 ("123", 2 → "1.23")</summary>
    static (string intPart, string fracPart) split(BigInteger q , int frac)
    {
        string s = q.ToString(CultureInfo.InvariantCulture);
        if (s.Length <= frac)
            s = new string('0' , frac + 1 - s.Length) + s;
        return (s.Substring(0 , s.Length - frac), s.Substring(s.Length - frac));
    }

    static string group(string digits)
    {
        if (digits.Length <= 3)
            return digits;
        var sb = new StringBuilder();
        int first = digits.Length % 3;
        if (first > 0)
            sb.Append(digits , 0 , first);
        for (int i = first ; i < digits.Length ; i += 3)
        {
            if (sb.Length > 0)
                sb.Append(',');
            sb.Append(digits , i , 3);
        }
        return sb.ToString();
    }

    static string sign(Num n , BigInteger rounded , string text) => n.Negative && !rounded.IsZero ? "-" + text : text;

    static string fixedPoint(Num n , int frac , bool grouping)
    {
        var q = scaled(n , frac);
        var (i, f) = split(q , frac);
        if (grouping)
            i = group(i);
        return sign(n , q , frac > 0 ? i + "." + f : i);
    }

    static string exponent(Num n , int precision , char e)
    {
        BigInteger q;
        int exp;
        if (n.Digits.IsZero)
        {
            q = 0;
            exp = 0;
        }
        else
        {
            int length = n.Digits.ToString(CultureInfo.InvariantCulture).Length;
            exp = length - 1 + n.Exp;
            int shift = length - (precision + 1);
            if (shift > 0)
            {
                var div = BigInteger.Pow(ten , shift);
                q = BigInteger.DivRem(n.Digits , div , out var r);
                if (r * 2 >= div)
                    q += 1;
            }
            else
                q = n.Digits * BigInteger.Pow(ten , -shift);
            if (q >= BigInteger.Pow(ten , precision + 1))
            {
                q /= 10;
                exp++;
            }
        }
        string m = q.ToString(CultureInfo.InvariantCulture).PadLeft(precision + 1 , '0');
        string text = m.Substring(0 , 1) + (precision > 0 ? "." + m.Substring(1) : "") + e + (exp < 0 ? "-" : "+")
            + System.Math.Abs(exp).ToString("D3" , CultureInfo.InvariantCulture);
        return sign(n , q , text);
    }

    /// <summary>값 하나의 서식 (비어 있으면 출력과 같은 모양)</summary>
    public static string FormatValue(object? value , string? spec)
    {
        if (string.IsNullOrEmpty(spec))
            return Values.Show(value);
        if (value is DateTime d)
            return TimeOps.Format(d , spec!);
        if (!number(value , out var n))
            return Values.Show(value);
        if (n.Special is string special)
            return special;
        string s = spec!;
        char kind = s[0];
        bool standard = "DdXxFfNnEePpGg".IndexOf(kind) >= 0 && s.Length <= 3 && s.Skip(1).All(c => c is >= '0' and <= '9');
        if (!standard)
            return custom(n , s);
        int? precision = s.Length > 1 ? int.Parse(s.Substring(1) , CultureInfo.InvariantCulture) : null;
        switch (kind)
        {
            case 'D' or 'd':
                if (!n.Integral)
                    throw badFormat();
                return sign(n , n.Digits , n.Digits.ToString(CultureInfo.InvariantCulture).PadLeft(precision ?? 0 , '0'));
            case 'X' or 'x':
            {
                if (!n.Integral)
                    throw badFormat();
                var v = n.Negative && n.Bits > 0 ? (BigInteger.One << n.Bits) - n.Digits : n.Digits;
                string hex = hexOf(v , kind == 'X').PadLeft(precision ?? 0 , '0');
                return n.Negative && n.Bits == 0 ? "-" + hex : hex;
            }
            case 'F' or 'f': return fixedPoint(n , precision ?? 2 , false);
            case 'N' or 'n': return fixedPoint(n , precision ?? 2 , true);
            case 'E' or 'e': return exponent(n , precision ?? 6 , kind);
            case 'P' or 'p':
                n.Exp += 2;
                return fixedPoint(n , precision ?? 2 , true) + " %";
            default:
                return Values.Show(value);
        }
    }

    static string hexOf(BigInteger v , bool upper)
    {
        if (v.IsZero)
            return "0";
        var sb = new StringBuilder();
        string chars = upper ? "0123456789ABCDEF" : "0123456789abcdef";
        while (!v.IsZero)
        {
            sb.Insert(0 , chars[(int)(v & 15)]);
            v >>= 4;
        }
        return sb.ToString();
    }

    // 0 # , . % 와 '글자' (그 밖의 글자는 그대로, 숫자 앞의 글자는 앞에, 뒤의 글자는 뒤에)
    static string custom(Num n , string pattern)
    {
        var prefix = new StringBuilder();
        var suffix = new StringBuilder();
        bool seen = false, point = false, grouping = false;
        int intZeros = 0, fracZeros = 0, fracHashes = 0;
        void literal(string text) => (seen ? suffix : prefix).Append(text);
        for (int i = 0 ; i < pattern.Length ; i++)
        {
            char c = pattern[i];
            switch (c)
            {
                case '\'':
                case '"':
                {
                    int end = pattern.IndexOf(c , i + 1);
                    if (end < 0)
                        throw badFormat();
                    literal(pattern.Substring(i + 1 , end - i - 1));
                    i = end;
                    break;
                }
                case '\\':
                    if (i + 1 >= pattern.Length)
                        throw badFormat();
                    literal(pattern[++i].ToString());
                    break;
                case '0':
                case '#':
                    seen = true;
                    if (point)
                    {
                        // 소수부의 마지막 0까지는 모두 반드시 쓰는 자리 (앞의 #도 0이 됨). 그 뒤의 #만 남김
                        if (c == '0')
                        {
                            fracZeros = fracZeros + fracHashes + 1;
                            fracHashes = 0;
                        }
                        else
                            fracHashes++;
                    }
                    else if (c == '0')
                        intZeros++;
                    break;
                case '.':
                    if (!point)
                    {
                        point = true;
                        seen = true;
                    }
                    break;
                case ',':
                    if (seen && !point)
                        grouping = true;
                    else
                        literal(",");
                    break;
                case '%':
                    n.Exp += 2;
                    literal("%");
                    break;
                default:
                    literal(c.ToString());
                    break;
            }
        }
        int fracMax = fracZeros + fracHashes;
        fracHashes = fracMax - fracZeros;
        var q = scaled(n , fracMax);
        var (ip, fp) = split(q , fracMax);
        int keep = fp.Length;
        while (keep > fracZeros && fp[keep - 1] == '0')
            keep--;
        fp = fp.Substring(0 , keep);
        ip = ip.TrimStart('0');
        if (ip.Length < intZeros)
            ip = new string('0' , intZeros - ip.Length) + ip;
        if (grouping)
            ip = group(ip);
        string body = fp.Length > 0 ? ip + "." + fp : ip;
        string text = prefix + body + suffix;
        return n.Negative && !q.IsZero ? "-" + text : text;
    }

    /// <summary>"{0}, {1:F2}, {2,5}" 모양 ({{와 }}는 괄호 하나)</summary>
    public static string Format(string format , object?[] args)
    {
        if (format is null)
            throw new NullReferenceException();
        var sb = new StringBuilder();
        int i = 0;
        while (i < format.Length)
        {
            char c = format[i];
            if (c == '}')
            {
                if (i + 1 < format.Length && format[i + 1] == '}')
                {
                    sb.Append('}');
                    i += 2;
                    continue;
                }
                throw badFormat();
            }
            if (c != '{')
            {
                sb.Append(c);
                i++;
                continue;
            }
            if (i + 1 < format.Length && format[i + 1] == '{')
            {
                sb.Append('{');
                i += 2;
                continue;
            }
            int j = i + 1;
            int index = digits(format , ref j);
            if (index < 0)
                throw badFormat();
            int align = 0;
            if (j < format.Length && format[j] == ',')
            {
                j++;
                bool left = j < format.Length && format[j] == '-';
                if (left)
                    j++;
                align = digits(format , ref j);
                if (align < 0)
                    throw badFormat();
                if (left)
                    align = -align;
            }
            string? spec = null;
            if (j < format.Length && format[j] == ':')
            {
                int end = format.IndexOf('}' , j + 1);
                if (end < 0)
                    throw badFormat();
                spec = format.Substring(j + 1 , end - j - 1);
                j = end;
            }
            if (j >= format.Length || format[j] != '}')
                throw badFormat();
            if (index >= args.Length)
                throw new JyunoException(JyunoErrorCode.IndexOutOfRange , $"서식의 인자 번호 {index}이(가) 범위를 벗어났습니다.");
            string text = FormatValue(args[index] , spec);
            int width = System.Math.Abs(align);
            Limits.Length(sb.Length + (long)System.Math.Max(width , text.Length));
            if (text.Length < width)
                text = align > 0 ? text.PadLeft(width) : text.PadRight(width);
            sb.Append(text);
            i = j + 1;
        }
        return sb.ToString();
    }

    // 숫자 (6자리까지), 없으면 -1
    static int digits(string s , ref int i)
    {
        int start = i, v = 0;
        while (i < s.Length && s[i] is >= '0' and <= '9' && i - start < 6)
            v = v * 10 + (s[i++] - '0');
        return i == start ? -1 : v;
    }
}

/// <summary>문자열을 이어 붙이는 버퍼</summary>
[JyunoNamespace("Jyuno.StringBuilder")]
[JyunoType(typeof(StringBuilder) , "StringBuilder")]
[JyunoExtends(typeof(StringBuilder))]
public static class StringBuilderLibrary
{
    static StringBuilder nn(StringBuilder sb) => sb ?? throw new NullReferenceException();

    static void add(StringBuilder sb , string s)
    {
        Limits.Length((long)nn(sb).Length + s.Length);
        Memory.GrowBytes(2L * s.Length);
        sb.Append(s);
    }

    public static StringBuilder New() => new();
    /// <summary>값을 출력 모양으로 붙임</summary>
    public static void Append<T>(StringBuilder sb , T value) => add(sb , Values.ShowOf(value));
    /// <summary>줄바꿈(\n)을 붙임</summary>
    public static void AppendLine(StringBuilder sb) => add(sb , "\n");
    public static void AppendLine<T>(StringBuilder sb , T value) => add(sb , Values.ShowOf(value) + "\n");
    public static void Insert<T>(StringBuilder sb , int index , T value)
    {
        string s = Values.ShowOf(value);
        if (index < 0 || index > nn(sb).Length)
            throw new IndexOutOfRangeException();
        Limits.Length((long)sb.Length + s.Length);
        Memory.GrowBytes(2L * s.Length);
        sb.Insert(index , s);
    }
    public static void Remove(StringBuilder sb , int start , int count)
    {
        if (start < 0 || count < 0 || (long)start + count > nn(sb).Length)
            throw new IndexOutOfRangeException();
        sb.Remove(start , count);
    }
    public static void Clear(StringBuilder sb) => nn(sb).Clear();
    public static int Length(StringBuilder sb) => nn(sb).Length;
    public static string ToString(StringBuilder sb) => nn(sb).ToString();
}

/// <summary>UTF-8 문자열의 Base64</summary>
[JyunoNamespace("Jyuno.Base64")]
[Pure]
public static class Base64Library
{
    static readonly UTF8Encoding strict = new(false , true);

    public static string Encode(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text ?? throw new NullReferenceException());
        Limits.Length((bytes.Length + 2L) / 3 * 4);
        return Convert.ToBase64String(bytes);
    }

    /// <summary>Base64 → UTF-8 문자열 (형식이 틀리거나 UTF-8이 아니면 오류)</summary>
    public static string Decode(string text)
    {
        if (text is null)
            throw new NullReferenceException();
        if (!valid(text))
            throw new JyunoException(JyunoErrorCode.InvalidFormat , "Base64 형식이 올바르지 않습니다.");
        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            throw new JyunoException(JyunoErrorCode.InvalidFormat , "Base64 형식이 올바르지 않습니다.");
        }
        try
        {
            return strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new JyunoException(JyunoErrorCode.InvalidFormat , "UTF-8 형식이 올바르지 않습니다.");
        }
    }

    // 길이는 4의 배수, 알파벳만, 끝에만 = 두 개까지, 남는 비트는 0 (.NET 버전마다 다르므로 직접 확인)
    static bool valid(string s)
    {
        if (s.Length % 4 != 0)
            return false;
        int pad = s.EndsWith("==") ? 2 : s.EndsWith("=") ? 1 : 0;
        for (int i = 0 ; i < s.Length - pad ; i++)
            if (digit(s[i]) < 0)
                return false;
        if (pad > 0 && (digit(s[s.Length - pad - 1]) & (pad == 2 ? 15 : 3)) != 0)
            return false;
        return true;
    }

    static int digit(char c) => c switch {
        >= 'A' and <= 'Z' => c - 'A',
        >= 'a' and <= 'z' => c - 'a' + 26,
        >= '0' and <= '9' => c - '0' + 52,
        '+' => 62,
        '/' => 63,
        _ => -1
    };
}

/// <summary>해시 (UTF-8 바이트의)</summary>
[JyunoNamespace("Jyuno.Hash")]
[Pure]
public static class HashLibrary
{
    /// <summary>SHA-256 (소문자 16진수 64자)</summary>
    public static string Sha256(string text)
    {
        using var sha = SHA256.Create();
        var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text ?? throw new NullReferenceException()));
        var sb = new StringBuilder(64);
        foreach (var b in hash)
            sb.Append(b.ToString("x2" , CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    static readonly uint[] table = makeTable();

    static uint[] makeTable()
    {
        var t = new uint[256];
        for (uint i = 0 ; i < 256 ; i++)
        {
            uint c = i;
            for (int k = 0 ; k < 8 ; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            t[i] = c;
        }
        return t;
    }

    /// <summary>CRC-32 (zip, png와 같은 것)</summary>
    public static uint Crc32(string text)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (var b in Encoding.UTF8.GetBytes(text ?? throw new NullReferenceException()))
            crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}

/// <summary>새 GUID 문자열</summary>
[JyunoNamespace("Jyuno.Guid")]
public static class GuidLibrary
{
    /// <summary>무작위 GUID (버전 4, 소문자, 하이픈 포함 36자)</summary>
    public static string New() => System.Guid.NewGuid().ToString("D");
}

/// <summary>
/// 시드를 정한 난수 (xoshiro128**). 같은 시드는 네 방식(Interpret, JIT, AOT, Native JS)에서 같은 수열을 만듭니다.
/// </summary>
public sealed class SeededRandom : IShowable
{
    uint a, b, c, d;

    public SeededRandom(int seed)
    {
        uint s = (uint)seed;
        a = mix(unchecked(s + 0x9E3779B9u));
        b = mix(unchecked(s + 2 * 0x9E3779B9u));
        c = mix(unchecked(s + 3 * 0x9E3779B9u));
        d = mix(unchecked(s + 4 * 0x9E3779B9u));
        if ((a | b | c | d) == 0)
            a = 1;
    }

    static uint mix(uint z)
    {
        unchecked
        {
            z ^= z >> 16;
            z *= 0x85EBCA6Bu;
            z ^= z >> 13;
            z *= 0xC2B2AE35u;
            z ^= z >> 16;
            return z;
        }
    }

    static uint rotl(uint x , int k) => (x << k) | (x >> (32 - k));

    public uint NextUInt()
    {
        unchecked
        {
            uint result = rotl(b * 5 , 7) * 9;
            uint t = b << 9;
            c ^= a;
            d ^= b;
            b ^= c;
            a ^= d;
            c ^= t;
            d = rotl(d , 11);
            return result;
        }
    }

    /// <summary>0 이상 range 미만 (range는 1 이상 2^32 이하)</summary>
    uint below(ulong range)
    {
        uint threshold = (uint)((4294967296UL - range) % range);
        while (true)
        {
            uint x = NextUInt();
            if (x >= threshold)
                return (uint)(x % range);
        }
    }

    public int Next() => Next(int.MaxValue);

    public int Next(int max)
    {
        if (max < 0)
            throw new IndexOutOfRangeException();
        return max == 0 ? 0 : (int)below((ulong)max);
    }

    public int Next(int min , int max)
    {
        if (min > max)
            throw new IndexOutOfRangeException();
        long range = (long)max - min;
        return range == 0 ? min : (int)(min + below((ulong)range));
    }

    /// <summary>0 이상 1 미만 (53비트)</summary>
    public double NextDouble()
    {
        ulong hi = NextUInt() >> 5;
        ulong lo = NextUInt() >> 6;
        return (hi * 67108864UL + lo) / 9007199254740992.0;
    }

    public string Show() => "Random";
    public override string ToString() => Show();
}

/// <summary>시드를 정한 난수: rng = Random.New 42, rng.Next 10, xs.Shuffle rng</summary>
[JyunoNamespace("Jyuno.Random")]
[JyunoType(typeof(SeededRandom) , "Random")]
[JyunoExtends(typeof(SeededRandom))]
public static class SeededRandomLibrary
{
    static SeededRandom nn(SeededRandom r) => r ?? throw new NullReferenceException();
    public static SeededRandom New(int seed) => new(seed);
    public static int Next(SeededRandom r) => nn(r).Next();
    public static int Next(SeededRandom r , int max) => nn(r).Next(max);
    public static int Next(SeededRandom r , int min , int max) => nn(r).Next(min , max);
    public static double NextDouble(SeededRandom r) => nn(r).NextDouble();
}
