namespace Jyuno.Tests;

// bigint (크기 제한 없는 정수): 네 방식이 같은지
public class BigIntTests
{
    [Fact]
    public void Arithmetic()
    {
        J.Lines("""
            using Jyuno
            a = 123456789012345678901234567890n
            b = a * a
            Console.WriteLine b
            Console.WriteLine (b / 7)
            Console.WriteLine (b % 1000)
            Console.WriteLine (-a / 7)
            Console.WriteLine (-a % 7)
            Console.WriteLine (-a >> 10)
            Console.WriteLine (a << 3)
            Console.WriteLine (a & 0xFFFF)
            Console.WriteLine (-a | 255)
            Console.WriteLine (a ^ -1)
            Console.WriteLine (~a)
            Console.WriteLine (a > b)
            Console.WriteLine (a == 123456789012345678901234567890n)
            Console.WriteLine 0x1FFFFFFFFFFFFFFFFFFFFn
            """ ,
            "15241578753238836750495351562536198787501905199875019052100",
            "2177368393319833821499335937505171255357415028553574150300",
            "100",
            "-17636684144620811271604938270",
            "0",
            "-120563270519868827051986883",
            "987654312098765431209876543120",
            "2770",
            "-123456789012345678901234567681",
            "-123456789012345678901234567891",
            "-123456789012345678901234567891",
            "false",
            "true",
            "2417851639229258349412351");
    }

    [Fact]
    public void ConversionsAndMixing()
    {
        J.Lines("""
            using Jyuno
            bigint f = 1
            for i in Array.Range 1 25 { f *= i }
            Console.WriteLine f
            int x = 5
            long y = -7
            Console.WriteLine (f + x)
            Console.WriteLine (f * y)
            Console.WriteLine ((long)(f / 1000000000000n))
            Console.WriteLine ((int)(f % 1000))
            Console.WriteLine ((double)f)
            Console.WriteLine ((float)f)
            Console.WriteLine ((bigint)1.5e20)
            Console.WriteLine ((bigint)(-2.9))
            bigint z = 42
            Console.WriteLine (z + 1)
            object o = f
            Console.WriteLine o
            Console.WriteLine (o == (object)f)
            Console.WriteLine (Math.Abs (-f))
            Console.WriteLine (Math.Max 3n 9n)
            Console.WriteLine [1n, 2n, 3n].Sum
            Console.WriteLine [5n, 1n, 3n].Max
            l = [3n, 1n, 2n]
            l.Sort
            Console.WriteLine l
            d = [1n: "one"]
            Console.WriteLine d[1n]
            bigint? n = null
            Console.WriteLine (n ?? 7n)
            """ ,
            "15511210043330985984000000", "15511210043330985984000005", "-108578470303316901888000000", "15511210043330",
            "0", "1.5511210043330986E+25", "1.551121E+25", "150000000000000000000", "-2", "43",
            "15511210043330985984000000", "true", "15511210043330985984000000", "9", "6", "5", "[1, 2, 3]", "one", "7");
    }

    [Fact]
    public void LongRangeEdgesAsConstants()
    {
        // 상수로 접힌 bigint가 long의 끝 값이어도 AOT(Native C#)가 올바른 C# 리터럴을 만듦
        J.Lines("""
            using Jyuno
            const MIN = -9223372036854775808n
            const MAX = 9223372036854775807n
            Console.WriteLine MIN
            Console.WriteLine MAX
            Console.WriteLine (MIN - 1n)
            Console.WriteLine ((long)MIN)
            """ , "-9223372036854775808" , "9223372036854775807" , "-9223372036854775809" , "-9223372036854775808");
    }

    [Fact]
    public void Functions()
    {
        J.Lines("""
            using Jyuno
            Console.WriteLine (BigInt.Pow 2n 100)
            Console.WriteLine ((3n).Pow 0)
            Console.WriteLine (BigInt.Parse " -98765432109876543210 ")
            Console.WriteLine (BigInt.Parse "+0007")
            Console.WriteLine ((BigInt.TryParse "12a") == null)
            Console.WriteLine ((255n).ToString 16)
            Console.WriteLine ((-255n).ToString 2)
            Console.WriteLine ((BigInt.Pow 36n 20).ToString 36)
            Console.WriteLine (BigInt.Sqrt (BigInt.Pow 10n 41))
            Console.WriteLine (BigInt.Gcd (-12n) 18n)
            Console.WriteLine (BigInt.ModPow 3n 200n 1000007n)
            Console.WriteLine (BigInt.ModPow (-3n) 3n 5n)
            Console.WriteLine (BigInt.BitLength (BigInt.Pow 2n 70))
            Console.WriteLine (Math.Sign (-5n))
            """ ,
            "1267650600228229401496703205376", "1", "-98765432109876543210", "7", "true", "ff", "-11111111",
            "100000000000000000000", "316227766016837933199", "6", "959082", "-2", "71", "-1");
    }

    [Fact]
    public void Errors()
    {
        Assert.Equal("0으로 나눌수 없습니다." , J.Throws<JyunoException>("using Jyuno\na = 5n\nb = 0n\nreturn a / b").Message);
        Assert.Equal("값이 타입의 범위를 벗어났습니다." , J.Throws<JyunoException>("using Jyuno\na = 5000000000n\nreturn (int)a").Message);
        Assert.Equal("문자열의 형식이 올바르지 않습니다." , J.Throws<JyunoException>("using Jyuno\ns = \"1.5\"\nreturn BigInt.Parse s").Message);
        Assert.Equal("지수는 0 이상이어야 합니다." , J.Throws<JyunoException>("using Jyuno\na = 2n\nreturn BigInt.Pow a (-1)").Message);
        Assert.Equal("진법은 2부터 36까지입니다." , J.Throws<JyunoException>("using Jyuno\na = 5n\nreturn a.ToString 1").Message);
    }

    [Fact]
    public void SizeLimit()
    {
        var e = J.Throws<JyunoLimitException>("using Jyuno\na = 2n\nfor i in Array.Range 20 { a = a * a }\nreturn a");
        Assert.Equal("bigint가 너무 큽니다. (최대 262144비트)" , e.Message);
        J.Throws<JyunoLimitException>("using Jyuno\nreturn 1n << 300000");
        J.Throws<JyunoLimitException>("using Jyuno\nreturn BigInt.Pow 3n 200000");
        // 상한은 catch로 잡을수 없음
        J.Throws<JyunoLimitException>("using Jyuno\ntry { x = BigInt.Pow 3n 200000 } catch e { }\nreturn 1");
        // 상한 바로 아래는 됨
        Assert.Equal(262144L , J.Result("using Jyuno\nreturn BigInt.BitLength (1n << 262143)"));
    }

    [Fact]
    public void ToStringFollowsMaxStringLength()
    {
        Action<Runtime> setup = rt => rt.MaxStringLength = 100;
        string text(string value , int radix) => $"using Jyuno\nn = 1n\nreturn ({value}).ToString {radix}";
        // 딱 100자까지 됨 (음수의 부호도 셈)
        Assert.Equal("1" + new string('0' , 99) , J.Result(text("n << 99" , 2) , setup));
        Assert.Equal("-1" + new string('0' , 98) , J.Result(text("-(n << 98)" , 2) , setup));
        Assert.Equal(new string('9' , 100) , J.Result(text("(BigInt.Pow 10n 100) - n" , 10) , setup));
        Assert.Equal(new string('z' , 100) , J.Result(text("(BigInt.Pow 36n 100) - n" , 36) , setup));
        foreach (var (value, radix) in new[] { ("n << 100", 2) , ("-(n << 99)", 2) , ("n << 200", 4) , ("BigInt.Pow (n * 10n) 100", 10) , ("BigInt.Pow (n * 3n) 100", 3) , ("BigInt.Pow (n * 36n) 100", 36) , ("n << 200000", 7) })
            Assert.Equal("문자열이 너무 깁니다. (최대 100자)" , J.Throws<JyunoLimitException>(text(value , radix) , setup).Message);
    }

    [Fact]
    public void RandomOperationsMatch()
    {
        // 여러 크기의 값과 연산 (Native JS의 BigInt와 .NET의 BigInteger가 같은지)
        var rng = new Random(1234);
        var sb = new System.Text.StringBuilder("using Jyuno\n");
        string num()
        {
            int digits = rng.Next(1 , 60);
            var s = new string(Enumerable.Range(0 , digits).Select(_ => (char)('0' + rng.Next(10))).ToArray()).TrimStart('0');
            return (rng.Next(2) == 0 ? "-" : "") + (s.Length == 0 ? "0" : s) + "n";
        }
        string[] ops = { "+" , "-" , "*" , "/" , "%" , "&" , "|" , "^" };
        for (int i = 0 ; i < 150 ; i++)
        {
            string a = num(), b = num(), op = ops[rng.Next(ops.Length)];
            if (op is "/" or "%" && b is "0n" or "-0n")
                b = "7n";
            sb.Append($"Console.WriteLine (({a}) {op} ({b}))\n");
            sb.Append($"Console.WriteLine (({a}) >> {rng.Next(0 , 80)})\n");
            sb.Append($"Console.WriteLine ((double)({a} * {b}))\n");
        }
        J.Output(sb.ToString());
    }
}
