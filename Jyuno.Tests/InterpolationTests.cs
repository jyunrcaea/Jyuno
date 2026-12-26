namespace Jyuno.Tests;

/// <summary>보간 문자열 $"{값}"</summary>
public class InterpolationTests
{
    [Fact]
    public void ValuesAreShownLikeConcatenation()
    {
        J.Lines("""
            using Jyuno
            name = "지윤"
            n = 7
            string? none = null
            Console.WriteLine $"{name}님"
            Console.WriteLine $"안녕 {name}님, {n + 1}번째{n}"
            Console.WriteLine $"{none}|{true}|{'c'}|{1.5f}|{2.50m}|{0.1 + 0.2}|{[1, 2]}"
            Console.WriteLine ($"{none}|{n}" == none + "|" + n)
            Console.WriteLine $"글자만"
            Console.WriteLine $""
            Console.WriteLine $"{n}".Length
            """ , "지윤님" , "안녕 지윤님, 8번째7" , "null|true|c|1.5|2.50|0.30000000000000004|[1, 2]" , "true" , "글자만" , "" , "1");
    }

    [Fact]
    public void BracesAndEscapes()
    {
        J.Lines("""
            using Jyuno
            n = 1
            Console.WriteLine $"{{n}} {{{n}}} \{n\} \"{n}\" a\tb"
            Console.WriteLine "{n} 그대로"
            """ , "{n} {1} {n} \"1\" a\tb" , "{n} 그대로");
    }

    [Fact]
    public void AlignmentAndFormat()
    {
        J.Lines("""
            using Jyuno
            x = 3.14159
            n = 42
            Console.WriteLine $"[{x:F2}] [{n,5}] [{n,-5}] [{n, 6:D4}] [{n:X}] [{x * 100:0.0}] [{"a",3}]"
            Console.WriteLine $"{DateTime.New 2026 12 26:yyyy-MM-dd HH:mm}"
            constexpr C = $"<{255:X4}>"
            Console.WriteLine C
            """ , "[3.14] [   42] [42   ] [  0042] [2A] [314.2] [  a]" , "2026-12-26 00:00" , "<00FF>");
    }

    [Fact]
    public void ExpressionsInside()
    {
        J.Lines("""
            using Jyuno
            Dictionary<string, int> d = ["a": 1]
            List<int> xs = [1, 2, 3]
            n = 7
            long Ap { Func<long, long> f, long a => return f a }
            Console.WriteLine $"{d["a"]} {$"안{$"더{n}"}쪽"} {xs.Count -1} {Math.Abs -n}"
            Console.WriteLine $"{n == 7 ? "예" : "아니오"} {(n > 8 ? 1 : 2):D2} {Ap { v => t = v * 2; return t + 1 } 4}"
            Console.WriteLine $"{switch n [ 7 => "일곱", "?" ]} {xs[^1]} {(int)Math.Sqrt 17.0}"
            if $"{n}" == "7" { Console.WriteLine ("a" + $"{n}" + "b") }
            string F { string a, string b $"{1 + 1}" => return a + b }
            Console.WriteLine (F $"a{n}" $"b")
            Console.WriteLine (F $"{n}")
            """ , "1 안더7쪽 2 7" , "예 02 9" , "일곱 3 4" , "a7b" , "a7b" , "72");
    }

    /// <summary>문자열과의 operator+를 선언해도 보간은 값의 모양</summary>
    [Fact]
    public void ScriptOperatorsAreNotUsed()
    {
        J.Lines("""
            using Jyuno
            struct S { X = 1 }
            string operator+ { string a, S b => return a + "연산자" }
            s = S
            Console.WriteLine ("a" + s)
            Console.WriteLine ($"a{s}" == "a연산자")
            """ , "a연산자" , "false");
    }

    [Fact]
    public void CapturedInLambdas()
    {
        J.Lines("""
            using Jyuno
            string Make { int k =>
                Func<string> f = { => $"k={k}" }
                k += 1
                return f
            }
            Console.WriteLine (Make 1)
            """ , "k=2");
    }

    [Fact]
    public void Errors()
    {
        J.CompileErrorContains("x = $\"{}\"" , "안에 값이 필요합니다");
        J.CompileErrorContains("x = $\"a } b\"" , "'}}'로 적으세요");
        J.CompileErrorContains("x = $\"{1,z}\"" , "자리 수가 필요합니다");
        J.CompileErrorContains("x = $\"{nope}\"" , "'nope'이(가) 정의되지 않았습니다");
        J.CompileErrorContains("x = $\"{Jyuno.Console.WriteLine 1}\"" , "문자열에 넣을수 없습니다");
        J.CompileErrorContains("x = $\"{1 2}\"" , "닫는 중괄호");
        foreach (var open in new[] { "$\"{1\"" , "$\"{1:F2\"" , "$\"{(1}\"" , "$\"{1" , "$\"{\n1}\"" })
        {
            var e = J.CompileError("x = " + open + "\ny = 1");
            Assert.Contains("보간 문자열의 '{'가 닫히지 않았습니다" , e.Message);
        }
        var bad = J.CompileError("x = $\"abc {1 + true} {2}\"");
        Assert.Equal(1 , bad.Errors[0].Pos.Line);
        Assert.Equal(14 , bad.Errors[0].Pos.Column);
        var deep = J.CompileError("x = " + string.Concat(Enumerable.Repeat("$\"{" , 40)) + "1" + string.Concat(Enumerable.Repeat("}\"" , 40)) + "\ny = x");
        Assert.Contains("까지만 겹칠수 있습니다" , Assert.Single(deep.Errors).Message);
    }

    [Fact]
    public void BadFormatIsRuntimeError() => J.Throws<JyunoException>("x = 1.5\nreturn $\"{x:D2}\"" , aot: false);
}

/// <summary>호스트가 스크립트 함수를 찾는 API</summary>
public class ScriptFunctionTests
{
    const string Code = """
        using Jyuno
        namespace Geo { double Area { double w, double h 1 => return w * h } }
        int Add { int a, int b => return a + b }
        auto Id { x => return x }
        T Same<T> { T x => return x }
        void OnStart { Console.WriteLine "start" }
        class C { int M { return 1 } }
        C operator+ { C a, C b => return a }
        value = 3
        """;

    public static TheoryData<ExecutionMode> Modes => J.ModeData;

    [Theory , MemberData(nameof(Modes))]
    public void TryGetFunction(ExecutionMode mode)
    {
        var script = J.NewRuntime().Compile(Code , null , mode);
        script.Run();
        Assert.True(script.TryGetFunction<Func<int , int , int>>("Add" , out var add));
        Assert.Equal(5 , add(2 , 3));
        Assert.True(script.TryGetFunction<Func<double , double , double>>("Geo.Area" , out var area));
        Assert.Equal(6.0 , area(2 , 3));
        Assert.True(script.TryGetFunction<Func<string , string>>("Id" , out var id));
        Assert.Equal("a" , id("a"));
        Assert.True(script.TryGetFunction<Func<long , long>>("Same" , out var same));
        Assert.Equal(4L , same(4));
        // 없음, 변수, 매개변수나 반환 타입이 다름
        Assert.False(script.TryGetFunction<Action>("OnStop" , out var none));
        Assert.Null(none);
        Assert.False(script.TryGetFunction<Action>("value" , out _));
        Assert.False(script.TryGetFunction<Func<int , int>>("Add" , out _));
        Assert.False(script.TryGetFunction<Func<int , int , string>>("Add" , out _));
        // 실패한 뒤에도 스크립트는 그대로
        Assert.True(script.TryGetFunction<Action>("OnStart" , out _));
        Assert.Contains("없습니다" , Assert.Throws<ArgumentException>(() => script.GetFunction<Action>("OnStop")).Message);
        Assert.Contains("쓸수 없습니다" , Assert.Throws<ArgumentException>(() => script.GetFunction<Func<int , int>>("Add")).Message);
        Assert.Throws<ArgumentException>(() => script.TryGetFunction<Predicate<int>>("Add" , out _));
    }

    [Fact]
    public void Functions()
    {
        var script = J.NewRuntime().Compile(Code);
        Assert.Equal(new[] {
            "double Geo.Area { double w, double h }" , "int Add { int a, int b }" , "auto Id { auto x }" , "T Same<T> { T x }" , "void OnStart"
        } , script.Functions.Select(f => f.ToString()));
        var area = script.Functions[0];
        Assert.Equal("Geo.Area" , area.Name);
        Assert.Equal(new[] { false , true } , area.Parameters.Select(p => p.IsOptional));
        Assert.Equal("T" , Assert.Single(script.Functions[3].TypeParameters));
        Assert.Empty(J.NewRuntime().Compile("x = 1").Functions);
    }

    [Fact]
    public void FunctionsFromImports()
    {
        var rt = J.NewRuntime();
        rt.Import = ImportPolicy.Loader(_ => "int Twice { int x => return x * 2 }");
        var script = rt.Compile("import \"lib.uno\"\nint One { return 1 }");
        Assert.Equal(new[] { "One" , "Twice" } , script.Functions.Select(f => f.Name).OrderBy(x => x));
        Assert.True(script.TryGetFunction<Func<int , int>>("Twice" , out var twice));
        script.Run();
        Assert.Equal(6 , twice(3));
    }
}
