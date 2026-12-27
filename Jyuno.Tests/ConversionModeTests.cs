namespace Jyuno.Tests;

/// <summary>형변환 옵션 (Runtime.Conversion): 엄격, 기본(넓어지는 것만), 관대. 네 실행 방식 모두</summary>
public class ConversionModeTests
{
    [Fact]
    public void DefaultIsWidening() => Assert.Equal(ConversionMode.Widening , new Runtime().Conversion);

    [Fact]
    public void WideningConversionsAreImplicit()
    {
        // C#처럼 넓어지는 변환은 자동: int → long, int → double, char → int, float → double, 정수 → bigint, T → T?
        J.Lines("""
            using Jyuno
            int i = 7
            long l = i
            double d = i
            char c = 'a'
            int code = c
            float f = 1.5
            double fd = f
            bigint g = l
            long? maybe = i
            Console.WriteLine [l, code]
            Console.WriteLine (d / 2)
            Console.WriteLine fd
            Console.WriteLine (g * 3)
            Console.WriteLine maybe
            Console.WriteLine (i + l)
            Console.WriteLine (i / 2.0)
            Console.WriteLine (c + 1)
            Console.WriteLine (c - 'a')
            Console.WriteLine (i == 7.0)
            b = i > 3 ? i : 2.5
            Console.WriteLine b
            Console.WriteLine (Math.Sqrt i)
            List<long> xs = []
            xs.Add i
            Console.WriteLine xs
            """ , "[7, 97]" , "3.5" , "1.5" , "21" , "7" , "14" , "3.5" , "98" , "0" , "true" , "7" , "2.6457513110645907" , "[7]");
    }

    [Fact]
    public void WideningArgumentsAndReturns()
    {
        J.Lines("""
            using Jyuno
            long Twice { long x => x * 2 }
            double Half { int x => x / 2.0 }
            long Widen { int x => x }
            int n = 21
            Console.WriteLine (Twice n)
            Console.WriteLine (Half n)
            Console.WriteLine (Widen n)
            byte b = 240
            b += 10
            Console.WriteLine b
            """ , "42" , "10.5" , "21" , "250");
    }

    [Theory]
    [InlineData("long a = 1\nint b = a" , "'long'을(를) 'int'(으)로 바꿀수 없습니다. (int)x 처럼 형변환하세요.")]
    [InlineData("int t = 3.9" , "실수를 'int'에 넣을수 없습니다")]
    [InlineData("double d = 1\nint i = d" , "(int)x 처럼 형변환하세요")]
    [InlineData("char c = 66" , "'char'에 넣을수 없습니다")]
    [InlineData("bool b = 1" , "'bool'에 넣을수 없습니다")]
    [InlineData("int n = 3\nwhile n { n -= 1 }" , "'x != 0'처럼 비교하세요")]
    [InlineData("int one = true" , "'bool'을(를) 'int'(으)로 바꿀수 없습니다")]
    [InlineData("x = true + 1" , "'+'를 쓸수 없습니다")]
    [InlineData("ulong u = 1\nlong s = 2\nx = u + s" , "ulong과 부호 있는 정수는 섞을수 없습니다")]
    [InlineData("decimal d = 1.5\ndouble r = 2.5\nx = d + r" , "한쪽을 형변환하세요")]
    [InlineData("bigint g = 1\ndouble r = 2.5\nx = g * r" , "한쪽을 형변환하세요")]
    [InlineData("ulong u = 1\nlong s = 2\nx = u == s" , "비교할수 없습니다")]
    [InlineData("c = true\nulong u = 1\nlong s = 2\nx = c ? u : s" , "조건 연산자의 두 값의 타입")]
    [InlineData("void Show { int n => }\nlong v = 3\nShow v" , "(int)x 처럼 형변환하세요")]
    [InlineData("text = \"abc\"\nlong one = 1\nx = text.Substring one" , "오버로드가 없습니다")]
    [InlineData("x = !5" , "'bool'")]
    public void WideningRejectsNarrowing(string code , string message) => J.CompileErrorContains(code , message);

    [Fact]
    public void ExplicitCastsWorkInEveryMode()
    {
        const string code = """
            using Jyuno
            long big = 5000000000
            int i = (int)big
            int t = (int)3.9
            char c = (char)66
            long l = (long)i
            double d = (double)i
            Console.WriteLine [i, t]
            Console.WriteLine c
            Console.WriteLine (l + (long)t)
            Console.WriteLine (d / 2.0)
            Console.WriteLine (i != 0)
            """;
        string[] lines = { "[705032704, 3]" , "B" , "705032707" , "352516352" , "true" };
        J.Lines(code , lines);
        J.LinesWith(J.Strict , code , lines);
        J.LinesWith(J.Lenient , code , lines);
    }

    [Fact]
    public void StrictAcceptsSameTypesAndLiterals()
    {
        // 엄격: 타입이 정해지지 않은 상수는 상대 타입을 따름 (형변환이 아님), 같은 타입끼리의 연산은 C#의 결과 타입
        J.LinesWith(J.Strict , """
            using Jyuno
            int i = 7
            long l = 10
            double d = 1
            byte a = 200
            byte b = 100
            int sum = a + b
            float f = 2
            long? maybe = l
            object o = i
            Console.WriteLine (i * 2 + 1)
            Console.WriteLine (l / 3)
            Console.WriteLine (d + 0.5)
            Console.WriteLine sum
            Console.WriteLine (f * 1.5)
            Console.WriteLine maybe
            Console.WriteLine o
            Console.WriteLine (l + (long)i)
            Console.WriteLine ((double)i / 2)
            Console.WriteLine ('a' == 'a')
            List<long> xs = [1, 2]
            xs.Add l
            Console.WriteLine xs
            """ , "15" , "3" , "1.5" , "300" , "3" , "10" , "7" , "17" , "3.5" , "true" , "[1, 2, 10]");
    }

    [Theory]
    [InlineData("int i = 1\nlong l = i" , "'int'을(를) 'long'(으)로 바꿀수 없습니다. (long)x 처럼 형변환하세요. (형변환 옵션이 엄격")]
    [InlineData("int i = 1\ndouble d = i" , "(double)x 처럼 형변환하세요")]
    [InlineData("char c = 'a'\nint n = c" , "(int)x 처럼 형변환하세요")]
    [InlineData("int i = 1\nlong l = 2\nx = i + l" , "두 값의 타입이 같아야 합니다")]
    [InlineData("int i = 1\nx = i / 2.0" , "상수를 int 타입으로 쓰거나 형변환하세요")]
    [InlineData("char c = 'a'\nx = c + 1" , "형변환")]
    [InlineData("int i = 1\nlong l = 2\nx = i < l" , "두 값의 타입이 같아야 합니다")]
    [InlineData("int i = 1\nlong l = 2\nx = i == l" , "비교할수 없습니다")]
    [InlineData("c = true\nint i = 1\nlong l = 2\nx = c ? i : l" , "조건 연산자의 두 값의 타입")]
    [InlineData("long Twice { long x => x * 2 }\nint n = 1\nx = Twice n" , "(long)x 처럼 형변환하세요")]
    [InlineData("using Jyuno\nint n = 4\nx = Math.Sqrt n" , "오버로드가 없습니다")]
    [InlineData("List<long> xs = []\nint i = 1\nxs.Add i" , "오버로드가 없습니다")]
    [InlineData("int i = 1\nlong? l = i" , "(long?)x 처럼 형변환하세요")]
    public void StrictRequiresCasts(string code , string message) => J.CompileErrorContains(J.Strict , code , message);

    [Fact]
    public void GeneratorsUseTheRuntimeOption()
    {
        // AOT와 Native JS 코드를 만들 때도 런타임의 옵션을 쓰고, 만드는 설정으로 따로 정할 수도 있음
        const string code = "long a = 5000000000\nint b = a\nreturn b";
        var rt = new Runtime();
        Assert.Throws<JyunoCompileException>(() => rt.GenerateCSharp(code));
        Assert.Throws<JyunoCompileException>(() => rt.GenerateJavaScript(code));
        Assert.Contains("JyunoScript" , rt.GenerateCSharp(code , null , new CSharpOptions { Conversion = ConversionMode.Lenient }));
        Assert.Contains("JyunoProgram" , rt.GenerateJavaScript(code , null , new JavaScriptOptions { Conversion = ConversionMode.Lenient }));
        rt.Conversion = ConversionMode.Lenient;
        Assert.Equal(705032704 , J.Result(code , J.Lenient));
        Assert.Throws<JyunoCompileException>(() => rt.GenerateCSharp(code , null , new CSharpOptions { Conversion = ConversionMode.Widening }));
        Assert.Throws<JyunoCompileException>(() => rt.GenerateJavaScript("int i = 1\nlong l = i" , null , new JavaScriptOptions { Conversion = ConversionMode.Strict }));
    }

    [Fact]
    public void OptionAppliesAtCompileTime()
    {
        // 컴파일한 뒤에 옵션을 바꿔도 이미 컴파일한 스크립트는 그대로
        var rt = new Runtime { Conversion = ConversionMode.Lenient };
        var script = rt.Compile("long a = 3\nint b = a\nreturn b");
        rt.Conversion = ConversionMode.Strict;
        Assert.Equal(3 , script.Run());
        Assert.Throws<JyunoCompileException>(() => rt.Compile("long a = 3\nint b = a\nreturn b"));
    }

    [Fact]
    public void StrictHintsForUndecidedNumbers()
    {
        // 아직 타입이 정해지지 않은 숫자 변수에 다른 숫자 타입: 정해질 타입(long)으로 형변환 안내
        J.CompileErrorContains(J.Strict , "x = 1\nx = 'a'\nreturn x" , "(long)x 처럼 형변환하세요.");
        J.Lines("using Jyuno\nx = 1\nx = 'a'\nConsole.WriteLine x" , "97");
    }

    [Fact]
    public void StrictCompoundAssignment()
    {
        // 복합 대입도 같은 규칙: 엄격이면 타입이 다른 숫자는 형변환
        J.CompileErrorContains(J.Strict , "long l = 1\nint i = 2\nl += i\nreturn l" , "형변환");
        J.LinesWith(J.Strict , "using Jyuno\nlong l = 1\nint i = 2\nl += (long)i\nbyte b = 240\nb += 10\nConsole.WriteLine l\nConsole.WriteLine b" , "3" , "250");
    }

    [Fact]
    public void ReplUsesTheOption()
    {
        var rt = new Runtime { Conversion = ConversionMode.Strict };
        var repl = rt.CreateRepl();
        repl.Execute("int x = 2");
        Assert.Equal(4L , repl.Execute("(long)x * 2"));
        Assert.Throws<JyunoCompileException>(() => repl.Execute("long y = x"));
    }
}
