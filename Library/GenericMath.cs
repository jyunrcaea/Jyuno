namespace Jyuno.Library;

/// <summary>
/// 제네릭 제약에 쓰는 .NET 7+ generic math 인터페이스 (<c>INumberBase</c>, <c>INumber</c>, <c>IBinaryInteger</c> 등).
/// netstandard2.1 빌드에는 System.Numerics의 그 인터페이스가 없어서 Jyuno가 대신 이름과 규칙을 가집니다 (polyfill).
/// 어느 빌드에서든 같은 타입이 같은 제약을 만족합니다 (.NET 7+의 기본 숫자 타입이 구현하는 인터페이스와 같음).
/// </summary>
internal static class GenericMath
{
    /// <summary>제약으로 쓸수 있는 이름 (<c>INumber</c>나 <c>INumber&lt;T&gt;</c>로 씀)</summary>
    public static readonly IReadOnlyList<string> Names = new[] {
        "INumberBase", "INumber", "ISignedNumber", "IUnsignedNumber", "IBinaryNumber", "IBinaryInteger",
        "IFloatingPoint", "IFloatingPointIeee754", "IMinMaxValue",
    };

    public static bool IsName(string name) => Array.IndexOf((string[])Names , name) >= 0;

    /// <summary>.NET 타입 <paramref name="type"/>이 generic math 인터페이스 <paramref name="name"/>을 구현하는지 (.NET 7+ 기준)</summary>
    public static bool Satisfies(Type type , string name)
    {
        bool integer = type == typeof(sbyte) || type == typeof(byte) || type == typeof(short) || type == typeof(ushort)
            || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) || type == typeof(char);
        bool big = type == typeof(System.Numerics.BigInteger);
        bool ieee = type == typeof(float) || type == typeof(double);
        bool dec = type == typeof(decimal);
        bool signed = type == typeof(sbyte) || type == typeof(short) || type == typeof(int) || type == typeof(long) || ieee || dec || big;
        bool number = integer || big || ieee || dec;
        return name switch {
            "INumberBase" or "INumber" => number,
            "ISignedNumber" => signed,
            "IUnsignedNumber" => number && !signed,
            "IBinaryNumber" or "IBinaryInteger" => name == "IBinaryNumber" ? integer || big || ieee : integer || big,
            "IFloatingPoint" => ieee || dec,
            "IFloatingPointIeee754" => ieee,
            "IMinMaxValue" => integer || ieee || dec,
            _ => false
        };
    }
}
