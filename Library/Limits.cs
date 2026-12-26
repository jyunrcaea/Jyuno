using System.Numerics;
using Jyuno.Execution;

namespace Jyuno.Library;

/// <summary>
/// 라이브러리 함수가 만드는 값의 크기 상한 (<see cref="Runtime.MaxStringLength"/> 등). 넘으면 잡을수 없는 <see cref="JyunoLimitException"/>.
/// 실행 중이 아니면 (컴파일할 때 상수 계산) 기본값을 씁니다. Native JS 런타임도 같은 상한과 메시지를 씁니다.
/// </summary>
internal static class Limits
{
    public const int DefaultMaxStringLength = 1 << 26;
    public const int DefaultMaxCollectionCount = 1 << 26;
    public const int DefaultMaxBigIntegerBits = 1 << 18;
    public const int DefaultMaxJsonDepth = 64;

    static Runtime? runtime => ExecContext.Current?.Runtime;

    public static int MaxStringLength => runtime?.MaxStringLength ?? DefaultMaxStringLength;
    public static int MaxCollectionCount => runtime?.MaxCollectionCount ?? DefaultMaxCollectionCount;
    public static int MaxBigIntegerBits => runtime?.MaxBigIntegerBits ?? DefaultMaxBigIntegerBits;
    public static int MaxJsonDepth => runtime?.MaxJsonDepth ?? DefaultMaxJsonDepth;

    /// <summary>만들 문자열의 길이 확인</summary>
    public static void Length(long length)
    {
        int max = MaxStringLength;
        if (length > max)
            throw new JyunoLimitException(JyunoErrorCode.StringLength , $"문자열이 너무 깁니다. (최대 {max}자)");
    }

    // 지금까지 정한 MaxStringLength 중 가장 작은 값: 이보다 짧으면 실행 문맥을 찾지 않아도 됨
    static int shortest = DefaultMaxStringLength;
    internal static void Shorten(int max)
    {
        if (max < Volatile.Read(ref shortest))
            Volatile.Write(ref shortest , max);
    }

    /// <summary><see cref="Length"/>와 같음 (이어붙이기처럼 자주 부르는 곳)</summary>
    internal static void Text(long length)
    {
        if (length > shortest)
            Length(length);
    }

    /// <summary>만든 문자열 확인 (그대로 돌려줌)</summary>
    public static string Checked(string s)
    {
        Length(s.Length);
        return s;
    }

    /// <summary>만들 리스트, 배열, 컬렉션의 원소 수 확인 (List.Add처럼 자주 부르므로 작게: 던지는 곳은 따로)</summary>
    public static void Count(long count)
    {
        int max = MaxCollectionCount;
        if (count > max)
            tooMany(max);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void tooMany(int max) => throw new JyunoLimitException(JyunoErrorCode.ItemCount , $"원소가 너무 많습니다. (최대 {max}개)");

    /// <summary>BigInteger의 크기 확인 (부호를 뺀 비트 수)</summary>
    public static BigInteger Bits(BigInteger value)
    {
        int max = MaxBigIntegerBits;
        if (BitLength(value) > max)
            throw new JyunoLimitException(JyunoErrorCode.BigIntSize , $"bigint가 너무 큽니다. (최대 {max}비트)");
        return value;
    }

    /// <summary>절댓값의 비트 수 (0은 0)</summary>
    public static long BitLength(BigInteger value)
    {
        if (value.IsZero)
            return 0;
        var abs = BigInteger.Abs(value);
#if NET5_0_OR_GREATER
        return (long)abs.GetBitLength();
#else
        var bytes = abs.ToByteArray();
        int last = bytes.Length - 1;
        while (last > 0 && bytes[last] == 0)
            last--;
        int top = bytes[last];
        int bits = 0;
        while (top != 0)
        {
            bits++;
            top >>= 1;
        }
        return (long)last * 8 + bits;
#endif
    }

    /// <summary>오래 걸리는 라이브러리 함수 안에서 가끔 부름: 취소와 ttl의 시간만 확인 (스레드의 일시정지, 중지는 받지 않음)</summary>
    /// <param name="cost">그 사이에 한 일 (컴파일할 때의 계산이면 단계로 셈. 한 단계는 반복 한번쯤)</param>
    public static void Poll(long cost = 0) => ExecContext.Current?.Poll(cost);
}
