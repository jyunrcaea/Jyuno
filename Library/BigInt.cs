using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text;
using Jyuno.Execution;

namespace Jyuno.Library;

/// <summary>
/// bigint 연산 중 크기가 크게 늘어나는 것 (곱셈, 비트 이동): 결과가 <see cref="Runtime.MaxBigIntegerBits"/>를 넘으면 잡을수 없는 오류.
/// 세 실행 방식(Interpret, JIT, AOT)이 같이 부릅니다.
/// </summary>
[Experimental("JYUNO002")]
public static class BigOps
{
    static readonly BigInteger small = int.MaxValue;

    static bool isSmall(BigInteger v) => v <= small && v >= -small;

    public static BigInteger Mul(BigInteger a , BigInteger b)
    {
        if (isSmall(a) && isSmall(b))
            return a * b;
        int max = Limits.MaxBigIntegerBits;
        long bits = Limits.BitLength(a) + Limits.BitLength(b);
        if (bits - 1 > max)
            throw tooBig(max);
        var r = a * b;
        return bits > max ? Limits.Bits(r) : r;
    }

    public static BigInteger Shl(BigInteger a , int count)
    {
        if (count < 0)
            return count == int.MinValue ? (a.Sign < 0 ? BigInteger.MinusOne : BigInteger.Zero) : a >> -count;
        if (a.IsZero || count == 0)
            return a;
        int max = Limits.MaxBigIntegerBits;
        if (Limits.BitLength(a) + count > max)
            throw tooBig(max);
        return a << count;
    }

    public static BigInteger Shr(BigInteger a , int count) => count < 0 ? Shl(a , count == int.MinValue ? int.MaxValue : -count) : a >> count;

    /// <summary>bigint → double: 가장 가까운 값 (반이면 짝수 쪽). .NET 버전마다 다른 BigInteger의 변환 대신 (Native JS의 Number와 같음)</summary>
    public static double ToDouble(BigInteger x)
    {
        long bits = Limits.BitLength(x);
        if (bits <= 63)
            return (long)x;
        if (bits > 1024)
            return x.Sign < 0 ? double.NegativeInfinity : double.PositiveInfinity;
        var abs = BigInteger.Abs(x);
        int shift = (int)(bits - 54);
        var top = abs >> shift;
        bool sticky = !(abs - (top << shift)).IsZero;
        long m = (long)top; // 54비트
        bool half = (m & 1) != 0;
        m >>= 1;
        if (half && (sticky || (m & 1) != 0))
            m++;
        double r = m * Math.Pow(2 , shift + 1);
        return x.Sign < 0 ? -r : r;
    }

    /// <summary>bigint → float (double로 바꾼 뒤 float로, Native JS와 같음)</summary>
    public static float ToSingle(BigInteger x) => (float)ToDouble(x);

    internal static JyunoLimitException tooBig(int max) => new(JyunoErrorCode.BigIntSize , $"bigint가 너무 큽니다. (최대 {max}비트)");
}

/// <summary>bigint의 함수 (x.Pow 10 처럼 멤버로도 부름)</summary>
[JyunoNamespace("Jyuno.BigInt")]
[JyunoExtends(typeof(BigInteger))]
[Pure]
public static class BigIntLibrary
{
    /// <summary>x의 exponent 제곱 (exponent는 0 이상)</summary>
    public static BigInteger Pow(BigInteger x , int exponent)
    {
        if (exponent < 0)
            throw new JyunoException(JyunoErrorCode.InvalidArgument , "지수는 0 이상이어야 합니다.");
        if (exponent == 0)
            return BigInteger.One;
        long bits = Limits.BitLength(x);
        if (bits > 1)
        {
            int max = Limits.MaxBigIntegerBits;
            if ((bits - 1) * exponent + 1 > max)
                throw BigOps.tooBig(max);
            return Limits.Bits(BigInteger.Pow(x , exponent));
        }
        return BigInteger.Pow(x , exponent);
    }

    /// <summary>(x의 exponent 제곱) % modulus (부호는 % 처럼 x를 따름)</summary>
    public static BigInteger ModPow(BigInteger x , BigInteger exponent , BigInteger modulus)
    {
        if (exponent.Sign < 0)
            throw new JyunoException(JyunoErrorCode.InvalidArgument , "지수는 0 이상이어야 합니다.");
        long bits = Limits.BitLength(exponent) , words = Limits.BitLength(modulus) / 32 + 1;
        // 지수의 비트마다 modulus 크기의 곱셈과 나눗셈: 오래 걸리지 않으면 한번에
        long step = words * words;
        // (둘을 곱하지 않고 비교: MaxBigIntegerBits를 크게 올리면 곱이 long을 넘음)
        if (bits <= ModPowAtOnce / step || modulus.IsZero)
            return BigInteger.ModPow(x , exponent , modulus);
        // 오래 걸리면 지수의 위쪽 비트부터 직접 계산하고 비트마다 취소와 ttl을 확인.
        // (비트 하나씩 BigInteger.ModPow에 맡기면 아주 큰 수에서 수백배 느림)
        var m = BigInteger.Abs(modulus);
        var b = BigInteger.Abs(x) % m;
        var result = BigInteger.One;
        var e = exponent.ToByteArray();
        for (long at = bits - 1 ; at >= 0 ; at--)
        {
            result = result * result % m;
            if ((e[at >> 3] >> (int)(at & 7) & 1) != 0)
                result = result * b % m;
            Limits.Poll(step / 4 + 1);
        }
        return x.Sign < 0 && !exponent.IsEven ? -result : result;
    }

    // 확인하지 않고 한번에 계산하는 양 (워드 곱셈의 수, 수십 밀리초)
    const long ModPowAtOnce = 16_000_000;

    /// <summary>최대공약수 (0 이상)</summary>
    public static BigInteger Gcd(BigInteger a , BigInteger b) => BigInteger.GreatestCommonDivisor(a , b);

    /// <summary>제곱근의 정수 부분 (x는 0 이상)</summary>
    public static BigInteger Sqrt(BigInteger x)
    {
        if (x.Sign < 0)
            throw new JyunoException(JyunoErrorCode.InvalidArgument , "음수의 제곱근은 구할수 없습니다.");
        if (x < 2)
            return x;
        // 뉴턴 방법: 처음 값은 x보다 크거나 같은 2의 거듭제곱의 제곱근
        long bits = Limits.BitLength(x);
        var r = BigInteger.One << (int)((bits + 1) / 2);
        while (true)
        {
            Limits.Poll(bits / 2 + 1);
            var next = (r + x / r) >> 1;
            if (next >= r)
                return r;
            r = next;
        }
    }

    /// <summary>부호를 뺀 비트 수 (0은 0)</summary>
    public static long BitLength(BigInteger x) => Limits.BitLength(x);

    /// <summary>10진수 문자열 (앞뒤 공백, + - 부호)</summary>
    public static BigInteger Parse(string s) => TryParse(s) ?? throw new FormatException();

    /// <summary>10진수 문자열 (형식이 틀리면 null)</summary>
    public static BigInteger? TryParse(string s)
    {
        var t = s.Trim();
        int start = t.Length > 0 && (t[0] == '+' || t[0] == '-') ? 1 : 0;
        if (start == t.Length)
            return null;
        for (int i = start ; i < t.Length ; i++)
            if (t[i] is < '0' or > '9')
                return null;
        int first = start;
        while (first < t.Length - 1 && t[first] == '0')
            first++;
        // 자리 수로 미리 크기 확인 (d자리 수는 (d-1)·log2(10) 비트보다 큼)
        int max = Limits.MaxBigIntegerBits;
        if ((t.Length - first - 1) * 3.321928094887362 > max + 1)
            throw BigOps.tooBig(max);
        return Limits.Bits(BigInteger.Parse(t , NumberStyles.AllowLeadingSign , CultureInfo.InvariantCulture));
    }

    /// <summary>radix 진법 문자열 (2~36, 소문자, 음수는 앞에 -)</summary>
    public static string ToString(BigInteger x , int radix)
    {
        if (radix < 2 || radix > 36)
            throw new JyunoException(JyunoErrorCode.InvalidArgument , "진법은 2부터 36까지입니다.");
        if (x.IsZero)
            return "0";
        // 만들기 전에 이 비트 수로 가장 짧은 길이를 먼저 확인 (만든 뒤에 다시 정확하게)
        long bits = Limits.BitLength(x);
        Limits.Length((long)((bits - 1) / Math.Log(radix , 2)) + 1);
        if (radix == 10)
            return Limits.Checked(x.ToString(CultureInfo.InvariantCulture));
        var v = BigInteger.Abs(x);
        var digits = new StringBuilder();
        const string chars = "0123456789abcdefghijklmnopqrstuvwxyz";
        // radix^k (long에 들어가는 만큼)씩 나눔
        int k = 1;
        long chunk = radix;
        while (chunk <= long.MaxValue / radix / radix)
        {
            chunk *= radix;
            k++;
        }
        while (!v.IsZero)
        {
            v = BigInteger.DivRem(v , chunk , out var rem);
            long r = (long)rem;
            for (int i = 0 ; i < k && (r != 0 || !v.IsZero) ; i++)
            {
                digits.Append(chars[(int)(r % radix)]);
                r /= radix;
            }
            // 나눗셈 한번은 남은 크기에 비례함 (평균은 처음의 절반)
            Limits.Poll(bits / 256 + 1);
        }
        if (x.Sign < 0)
            digits.Append('-');
        Limits.Length(digits.Length);
        var a = digits.ToString().ToCharArray();
        System.Array.Reverse(a);
        return new string(a);
    }
}
