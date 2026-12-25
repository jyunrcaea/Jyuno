namespace Jyuno.Tests;

/// <summary>2.0-preview.5: C 계열의 넓은 암묵적 형변환 (형변환 옵션 관대, 네 실행 방식 모두)</summary>
public class ConversionTests
{
    [Fact]
    public void BitSetReturnsIntAsBool()
    {
        // 처음 제안한 그대로: int를 돌려주는 식이 bool 인덱서의 값이 됨
        J.LinesWith(J.Lenient , """
            using Jyuno
            class BitSet { size =>
                private data = int[] size
                bool this[], get { x => data[x/32] & (1 << (x % 32)) }, set { int x, bool on =>
                    if on { data[x/32] |= 1 << (x % 32) } else { data[x/32] &= ~(1 << (x % 32)) }
                }
            }
            b = BitSet 4
            b[3] = true
            b[40] = 1
            b[100] = 7
            b[100] = 0
            Console.WriteLine [b[2], b[3], b[40], b[100]]
            """ , "[false, true, true, false]");
    }

    [Fact]
    public void NumbersNarrowLikeC()
    {
        // 큰 타입에서 작은 타입으로는 잘림 (C의 unsigned/2의 보수 규칙), 실수에서 정수로는 0 쪽으로 버림
        J.LinesWith(J.Lenient , """
            using Jyuno
            long big = 5000000000
            int i = big
            byte b = i + 300
            sbyte sb = 200 + i - i
            int t = 3.9
            int u = -3.9
            float f = 1.0 / 3
            decimal d = 2.5
            int fromDecimal = d
            char c = 66
            int code = 'a'
            Console.WriteLine [i, b, sb, t, u]
            Console.WriteLine (f == (float)(1.0 / 3))
            Console.WriteLine fromDecimal
            Console.WriteLine c
            Console.WriteLine code
            """ , "[705032704, 44, -56, 3, -3]" , "true" , "2" , "B" , "97");
    }

    [Fact]
    public void NumbersAndBools()
    {
        // 숫자 → bool은 0이 아니면 true (NaN도 true), bool → 숫자는 true가 1
        J.LinesWith(J.Lenient , """
            using Jyuno
            bool a = 2
            bool z = 0.0
            double nan = 0.0 / 0.0
            bool n = nan
            int one = true
            double half = true / 2.0
            bigint g = true
            Console.WriteLine [a, z, n]
            Console.WriteLine [one, true + true, -true, ~true]
            Console.WriteLine half
            Console.WriteLine g
            Console.WriteLine [true & 3, true | 2, 6 ^ true]
            Console.WriteLine [true & false, true | false, true ^ true]
            Console.WriteLine [1 < true, true == 1, 2 == true, true != 0]
            Console.WriteLine (1 << true)
            Console.WriteLine (true << 4)
            """ , "[true, false, true]" , "[1, 2, -1, -2]" , "0.5" , "1" , "[1, 3, 7]" , "[false, true, false]" , "[false, true, false, true]" , "2" , "16");
    }

    [Fact]
    public void NumbersAsConditions()
    {
        J.LinesWith(J.Lenient , """
            using Jyuno
            n = 3
            while n {
                Console.WriteLine n
                n -= 1
            }
            if 0.5 { Console.WriteLine "half" }
            if !0 { Console.WriteLine "not zero" }
            Console.WriteLine [!5, 1 && 2, 0 || 0.0, 'a' && 1]
            x = 7
            Console.WriteLine (x % 2 ? "odd" : "even")
            """ , "3" , "2" , "1" , "half" , "not zero" , "[false, true, false, true]" , "odd");
    }

    [Fact]
    public void MixedArithmeticFollowsC()
    {
        // C#이 막던 조합: ulong과 부호 있는 정수는 ulong, decimal/bigint와 실수는 double, bigint와 decimal은 decimal
        J.LinesWith(J.Lenient , """
            using Jyuno
            ulong u = 10
            long s = -3
            int neg = -1
            decimal d = 1.5
            double r = 2.25
            bigint g = 10
            Console.WriteLine (u + s)
            Console.WriteLine (neg < u)
            Console.WriteLine (d + r)
            Console.WriteLine (g * 1.5)
            Console.WriteLine (g + d)
            Console.WriteLine (g + 'a')
            Console.WriteLine ('a' + 1)
            Console.WriteLine ('b' == 98)
            x = 7
            Console.WriteLine (x / 2.0)
            Console.WriteLine (x == 7.0)
            Console.WriteLine ((x + 0.5) * 2)
            """ , "7" , "false" , "3.75" , "15" , "11.5" , "107" , "98" , "true" , "3.5" , "true" , "15");
    }

    [Fact]
    public void ConditionalOperatorPromotes()
    {
        J.LinesWith(J.Lenient , """
            using Jyuno
            c = true
            int n = 1
            a = c ? n : 2.5
            b = c ? true : 5
            ulong u = 3
            long s = -1
            m = !c ? u : s
            Console.WriteLine a
            Console.WriteLine (a / 2)
            Console.WriteLine b
            Console.WriteLine (m == 18446744073709551615)
            """ , "1" , "0.5" , "1" , "true");
    }

    [Fact]
    public void ArgumentsReturnsAndCompoundAssignment()
    {
        J.LinesWith(J.Lenient , """
            using Jyuno
            void Show { int n => Console.WriteLine n }
            bool IsOdd { int n => n & 1 }
            int Half { double x => return x / 2 }
            long v = 3
            Show v
            Show 1.5
            Show true
            Console.WriteLine [IsOdd 3, IsOdd 4, IsOdd v]
            Console.WriteLine (Half 5)
            int m = 10
            m /= 4.0
            Console.WriteLine m
            m *= true
            Console.WriteLine m
            byte b = 250
            b += 10
            Console.WriteLine b
            b += 2.9
            Console.WriteLine b
            float f = 1.5
            f += 1
            Console.WriteLine f
            int? opt = v * 1000000000
            bool? yes = 3
            Console.WriteLine opt
            Console.WriteLine yes
            """ , "3" , "1" , "1" , "[true, false, true]" , "2" , "2" , "2" , "4" , "6" , "2.5" , "-1294967296" , "true");
    }

    [Fact]
    public void LibraryArgumentsAndCollections()
    {
        // 맞는 오버로드가 없을 때만 넓은 변환 (Substring은 int만 받음)
        J.LinesWith(J.Lenient , """
            using Jyuno
            long one = 1
            text = "abcdef"
            Console.WriteLine (text.Substring one (one + 1))
            List<int> xs = []
            xs.Add one
            xs.Add true
            xs.Add 2.9
            xs[0] = one * 3000000000
            Console.WriteLine xs
            Dictionary<string, int> d = [:]
            d["a"] = one
            d["b"] = 2.7
            Console.WriteLine d
            int[] arr = int[] 2
            arr[0] = one * 2
            arr[1] = true
            Console.WriteLine arr
            Console.WriteLine (Math.Abs (-2.5))
            """ , "bc" , "[-1294967296, 1, 2]" , "[a: 1, b: 2]" , "[2, 1]" , "2.5");
    }

    [Theory]
    [InlineData("int x = \"a\"" , "'string'을(를) 'int'(으)로 바꿀수 없습니다")]
    [InlineData("string s = 1" , "'string'에 넣을수 없습니다")]
    [InlineData("bool b = \"a\"" , "'string'을(를) 'bool'(으)로 바꿀수 없습니다")]
    [InlineData("if \"text\" { }" , "'string'을(를) 'bool'(으)로 바꿀수 없습니다")]
    [InlineData("string? n = \"1\"\nint m = n" , "'string?'을(를) 'int'(으)로 바꿀수 없습니다")]
    [InlineData("string? n = \"1\"\nif n { }" , "'string?'을(를) 'bool'(으)로 바꿀수 없습니다")]
    [InlineData("byte b = 300" , "상수 300이(가) 'byte'의 범위를 벗어났습니다")]
    [InlineData("x = 1.5 & 1" , "'&'를 쓸수 없습니다")]
    [InlineData("double d = 1.5\nx = d & 1" , "정수만")]
    public void CompileErrors(string code , string message) => J.CompileErrorContains(J.Lenient , code , message);
}
