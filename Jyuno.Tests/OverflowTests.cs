namespace Jyuno.Tests;

/// <summary>정수 넘침: 오류가 나고, unchecked { } 안에서는 순환. 네 모드가 같은 값과 같은 오류를 냄</summary>
public class OverflowTests
{
    const string Message = "값이 타입의 범위를 벗어났습니다.";

    /// <summary>타입마다 끝 값의 계산: (식, unchecked에서의 값)</summary>
    [Fact]
    public void EveryIntegerOperationIsChecked()
    {
        var cases = new (string Type , string Value , string Expr , string Wrapped)[] {
            ("int", "2147483647", "x + 1", "-2147483648"),
            ("int", "-2147483648", "x - 1", "2147483647"),
            ("int", "65536", "x * x", "0"),
            ("int", "-46341", "x * x", "-2147479015"),
            ("int", "-2147483648", "-x", "-2147483648"),
            ("uint", "4294967295", "x + 1", "0"),
            ("uint", "0", "x - 1", "4294967295"),
            ("uint", "65536", "x * x", "0"),
            ("long", "9223372036854775807", "x + 1", "-9223372036854775808"),
            ("long", "-9223372036854775808", "x - 1", "9223372036854775807"),
            ("long", "3037000500", "x * x", "-9223372036709301616"),
            ("long", "-9223372036854775808", "-x", "-9223372036854775808"),
            ("long", "9007199254740993", "x * 1025", "9232379236109517825" /* 아래에서 다시 계산 */),
            ("ulong", "18446744073709551615", "x + 2", "1"),
            ("ulong", "0", "x - 1", "18446744073709551615"),
            ("ulong", "4294967296", "x * x", "0"),
        };
        var code = new System.Text.StringBuilder("using Jyuno\n");
        var lines = new List<string>();
        int n = 0;
        foreach (var (type, value, expr, wrapped) in cases)
        {
            string f = "F" + n++;
            code.Append($"{type} {f} {{ {type} x => return {expr} }}\n");
            code.Append($"{type} {f}w {{ {type} x => unchecked {{ return {expr} }} }}\n");
            code.Append($"try {{ Console.WriteLine ({f} ({value})) }} catch e {{ Console.WriteLine e.Message }}\n");
            code.Append($"Console.WriteLine ({f}w ({value}))\n");
            lines.Add(Message);
            lines.Add(type == "long" && expr == "x * 1025" ? unchecked(9007199254740993 * 1025).ToString() : wrapped);
        }
        J.Lines(code.ToString() , lines.ToArray());
    }

    [Fact]
    public void ValuesAtTheEdgeAreExact()
    {
        J.Lines("""
            using Jyuno
            int Add { int a, int b => return a + b }
            int Sub { int a, int b => return a - b }
            int Mul { int a, int b => return a * b }
            long Mull { long a, long b => return a * b }
            uint Subu { uint a, uint b => return a - b }
            ulong Subul { ulong a, ulong b => return a - b }
            Console.WriteLine (Add 2147483646 1)
            Console.WriteLine (Sub (-2147483647) 1)
            Console.WriteLine (Mul 46340 46340)
            Console.WriteLine (Mul 0 (-5))
            Console.WriteLine (Mul (-65536) 32768)
            Console.WriteLine (Mull 3037000499 3037000499)
            Console.WriteLine (Mull (-4611686018427387904) 2)
            Console.WriteLine (Subu 7 7)
            Console.WriteLine (Subul 18446744073709551615 18446744073709551614)
            int zero = 0
            Console.WriteLine (-zero)
            """ , "2147483647" , "-2147483648" , "2147395600" , "0" , "-2147483648" , "9223372030926249001" , "-9223372036854775808" , "0" , "1" , "0");
    }

    [Fact]
    public void CompoundAssignmentKeepsTheRangeOfTheTarget()
    {
        string attempt(string type , string value , string change) =>
            $"try {{\n    {type} v = {value}\n    v {change}\n    Console.WriteLine v\n}} catch e {{\n    Console.WriteLine e.Message\n}}\n";
        J.Lines("using Jyuno\n"
            + attempt("byte" , "255" , "+= 1") + attempt("byte" , "0" , "-= 1") + attempt("byte" , "254" , "+= 1") + attempt("byte" , "16" , "*= 16")
            + attempt("sbyte" , "127" , "+= 1") + attempt("short" , "-32768" , "-= 1") + attempt("ushort" , "65535" , "+= 1")
            + attempt("int" , "2147483647" , "+= 1") + attempt("long" , "9223372036854775807" , "+= 1")
            // 비트 이동은 넘친 비트를 버림
            + attempt("byte" , "129" , "<<= 1") + attempt("int" , "1073741825" , "<<= 2")
            , Message , Message , "255" , Message , Message , Message , Message , Message , Message , "2" , "4");
        J.Lines("""
            using Jyuno
            class Box { byte Value = 250 }
            b = Box
            byte? n = 200
            byte[] xs = [255, 1]
            unchecked {
                b.Value += 10
                n += 100
                xs[0] += 2
            }
            Console.WriteLine "{b.Value} {n} {xs[0]}"
            try { b.Value += 255 } catch e { Console.WriteLine e.Message }
            try { n += 255 } catch e { Console.WriteLine e.Message }
            try { xs[0] += 255 } catch e { Console.WriteLine e.Message }
            n = null
            n += 1
            Console.WriteLine "{b.Value} {n is_null} {xs[0]}"
            """.Replace("\"{b.Value} {n} {xs[0]}\"" , "$\"{b.Value} {n} {xs[0]}\"").Replace("\"{b.Value} {n is_null} {xs[0]}\"" , "$\"{b.Value} {n == null} {xs[0]}\"")
            , "4 44 1" , Message , Message , Message , "4 true 1");
    }

    [Fact]
    public void NullableAndSharedReadsAreChecked()
    {
        J.Lines("""
            using Jyuno
            int? Add { int? a, int? b => return a + b }
            long? Neg { long? a => return -a }
            Console.WriteLine (Add 1 null) == null
            Console.WriteLine (Add 1 2)
            try { Console.WriteLine (Add 2147483647 1) } catch e { Console.WriteLine e.Message }
            try { Console.WriteLine (Neg (-9223372036854775808)) } catch e { Console.WriteLine e.Message }
            Console.WriteLine (Neg null) == null
            """ , "true" , "3" , Message , Message , "true");
    }

    [Fact]
    public void ErrorHasTheLineOfTheCalculation()
    {
        var e = J.Throws<JyunoException>("int x = 2147483000\nint n = 0\nwhile n < 1000 {\n    n += 1\n    x += n\n}\nreturn x");
        Assert.Equal(Message , e.Message);
        Assert.Equal(5 , e.Line);
    }

    [Fact]
    public void CastsAndLargerTypesDoNotOverflow()
    {
        J.Lines("""
            using Jyuno
            int a = 2147483647
            Console.WriteLine ((long)a + 1)
            Console.WriteLine (byte)(a)
            Console.WriteLine (int)4294967297L
            byte b = 255
            Console.WriteLine (b + b)
            uint u = 5
            Console.WriteLine (-u)
            bigint g = a
            Console.WriteLine (g * g * g)
            """.Replace("4294967297L" , "(4294967297)") , "2147483648" , "255" , "1" , "510" , "-5" , "9903520300447984150353281023");
    }

    [Theory]
    [InlineData("int x = 2147483647 + 1" , "'int'")]
    [InlineData("int x = -2147483648 - 1" , "'int'")]
    [InlineData("byte b = 200\nint n = b + 1\nconst int Big = 1000000 * 1000000" , "'int'")]
    [InlineData("ulong x = 18446744073709551615 + 1" , "")]
    [InlineData("long Year { int days => return days }\nreturn Year (100000 * 100000)" , "'int'")]
    public void ConstantOverflowIsCompileError(string code , string type) =>
        J.CompileErrorContains("using Jyuno\n" + code , type == "" ? "범위" : $"상수 계산의 결과가 {type}의 범위를 넘습니다.");

    [Fact]
    public void ConstantsWrapInUnchecked()
    {
        J.Lines("""
            using Jyuno
            unchecked {
                int x = 2147483647 + 1
                Console.WriteLine x
                const int Big = 1000000 * 1000000
                Console.WriteLine Big
            }
            """ , "-2147483648" , "-727379968");
    }

    [Fact]
    public void UncheckedCoversLambdasButNotCalledFunctions()
    {
        J.Lines("""
            using Jyuno
            int Inc { int x => return x + 1 }
            int Hash { string s =>
                int h = 17
                for c in s {
                    unchecked { h = h * 31 + (int)c }
                }
                return h
            }
            int F { int x =>
                unchecked {
                    next = { int v => v + 1 }
                    if x > 0 { return next x }
                    return x - 1
                }
            }
            Console.WriteLine (Hash "넘치는 해시 계산")
            Console.WriteLine (F 2147483647)
            Console.WriteLine (F (-2147483648))
            try {
                unchecked { Console.WriteLine (Inc 2147483647) }
            } catch e {
                Console.WriteLine e.Message
            }
            """ , hash("넘치는 해시 계산").ToString() , "-2147483648" , "2147483647" , Message);

        static int hash(string s)
        {
            int h = 17;
            foreach (char c in s)
                h = unchecked(h * 31 + c);
            return h;
        }
    }

    [Fact]
    public void ConstexprFunctionReportsOverflowAtCompileTime()
    {
        J.CompileErrorContains("constexpr int Pow { int x, int n =>\n    int r = 1\n    repeat n { r *= x }\n    return r\n}\nreturn Pow 10 20" , "범위를 벗어났습니다");
        Assert.Equal(1661992960 , J.Result("constexpr int Pow { int x, int n =>\n    int r = 1\n    unchecked { repeat n { r *= x } }\n    return r\n}\nreturn Pow 10 20"));
    }

    [Fact]
    public void LibrarySumsAreChecked()
    {
        J.Lines("""
            using Jyuno
            int[] xs = [2147483647, 1]
            try { Console.WriteLine (xs.Sum) } catch e { Console.WriteLine e.Message }
            List<long> ys = [9223372036854775807, 1]
            try { Console.WriteLine (ys.Sum) } catch e { Console.WriteLine e.Message }
            byte start = 250
            byte count = 10
            try { Console.WriteLine (Array.Range start count) } catch e { Console.WriteLine e.Message }
            Console.WriteLine (Array.Range start (byte)6)
            """ , Message , Message , Message , "[250, 251, 252, 253, 254, 255]");
    }

    [Fact]
    public void LenientMixOfUlongAndSignedWrapsLikeC()
    {
        J.LinesWith(J.Lenient , """
            using Jyuno
            ulong a = 10
            long b = -3
            Console.WriteLine (a + b)
            byte n = 250
            int more = 10
            try { n += more } catch e { Console.WriteLine e.Message }
            Console.WriteLine n
            byte cut = 260 + more
            Console.WriteLine cut
            """ , "7" , Message , "250" , "14");
    }

    [Theory]
    [InlineData("unchecked x = 1" , "unchecked 뒤에는 블록이 필요합니다.")]
    [InlineData("int unchecked = 1" , "키워드")]
    public void UncheckedSyntaxErrors(string code , string message) => J.CompileErrorContains(code , message);
}
