namespace Jyuno.Tests;

/// <summary>null일수 있는 값(T?)을 T에 넣기: 엄격은 오류, 기본은 경고하고 바꿈, 관대는 그냥 바꿈. 정말 null이면 네 방식 모두 실행 오류</summary>
public class NullConversionTests
{
    const string message = "null인 값을 썼습니다.";

    static IReadOnlyList<Diagnostic> warnings(string code , Action<Runtime>? setup = null , ExecutionMode mode = ExecutionMode.Interpret)
    {
        var rt = J.NewRuntime();
        setup?.Invoke(rt);
        return rt.Compile(code , null , mode).Warnings;
    }

    /// <summary>엄격은 오류, 기본은 경고 하나, 관대는 경고 없음. 기본과 관대의 결과는 같음</summary>
    static void check(string code , string output , string what , int line , int column)
    {
        code = "using Jyuno\n" + code;
        var error = J.CompileError(code , J.Strict);
        Assert.Contains("null일수 있는 값입니다." , error.Message);
        Assert.Contains("형변환 옵션이 엄격" , error.Message);
        var w = Assert.Single(warnings(code));
        Assert.True(w.IsWarning);
        Assert.StartsWith(what , w.Message);
        Assert.Contains("'x!'로 쓰세요" , w.Message);
        Assert.Equal((line, column) , (w.Line, w.Column));
        Assert.Empty(warnings(code , J.Lenient));
        Assert.Equal(output + "\n" , J.Output(code));
        Assert.Equal(output + "\n" , J.Output(code , J.Lenient));
    }

    [Fact]
    public void Declaration() => check("""
        string? a = String.Repeat "ab" 2
        string s = a
        Console.WriteLine s.Length
        """ , "4" , "'s'의 값: null일수 있는 'string?' 값을 'string'(으)로 바꿉니다." , 3 , 12);

    [Fact]
    public void ReadLine()
    {
        const string code = """
            using Jyuno
            string s = Console.ReadLine
            Console.WriteLine "[" + s + "]"
            """;
        J.CompileErrorContains(J.Strict , code , "null일수 있는 값입니다.");
        Assert.Single(warnings(code));
        Assert.Empty(warnings(code , J.Lenient));
        foreach (var setup in new Action<Runtime>?[] { null , J.Lenient })
        {
            Assert.Equal("[line]\n" , J.Output(code , setup , input: "line\nnext"));
            // 입력이 끝나서 정말 null이면 그 줄에서 오류
            var e = J.Throws<JyunoException>(code , setup);
            Assert.Equal((message, 2) , (e.Message, e.Line));
        }
    }

    [Theory]
    [InlineData("int? n = \"abc\".Length\nint m = n\nConsole.WriteLine m" , "3" , "'m'의 값: null일수 있는 'int?' 값을 'int'(으)로" , 3 , 9)]
    [InlineData("int? n = \"abc\".Length\nint m = 1\nm = n\nConsole.WriteLine m" , "3" , "대입할 값: null일수 있는 'int?' 값을" , 4 , 5)]
    [InlineData("int? n = \"abc\".Length\nint m = 1\nm += n\nConsole.WriteLine m" , "4" , "대입할 값: null일수 있는 'int?' 값을" , 4 , 6)]
    [InlineData("string F { string? s => return s }\nConsole.WriteLine (F \"a\")" , "a" , "반환값: null일수 있는 'string?' 값을" , 2 , 32)]
    [InlineData("string F { string s => return s + \"!\" }\nstring? a = \"a\"\nConsole.WriteLine (F a)" , "a!" , "'F'의 1번째 인자: null일수 있는 'string?' 값을" , 4 , 22)]
    [InlineData("bool? b = \"a\".Length == 1\nif b { Console.WriteLine 1 }" , "1" , "조건: null일수 있는 'bool?' 값을" , 3 , 4)]
    [InlineData("string? a = \"a\"\nConsole.WriteLine (String.ToUpper a)" , "A" , "'Jyuno.String.ToUpper'의 1번째 인자: null일수 있는 'string?' 값을" , 3 , 35)]
    [InlineData("int? n = -3\nConsole.WriteLine (Math.Abs n)" , "3" , "'Jyuno.Math.Abs'의 1번째 인자: null일수 있는 'int?' 값을 'int'(으)로" , 3 , 29)]
    [InlineData("int? n = 3\nConsole.WriteLine (Math.Max 1 n)" , "3" , "'Jyuno.Math.Max'의 2번째 인자: null일수 있는 'int?' 값을 'int'(으)로" , 3 , 31)]
    [InlineData("List<string> xs = []\nstring? a = \"a\"\nxs.Add a\nConsole.WriteLine xs" , "[a]" , "'Jyuno.List.Add'의 2번째 인자: null일수 있는 'string?' 값을" , 4 , 8)]
    [InlineData("int? n = 3\nint[] xs = [1, n]\nConsole.WriteLine xs" , "[1, 3]" , "컬렉션의 원소: null일수 있는 'int?' 값을" , 3 , 16)]
    [InlineData("struct P { int X = 3 }\nP? p = P\nP q = p\nConsole.WriteLine q.X" , "3" , "'q'의 값: null일수 있는 'P?' 값을 'P'(으)로" , 4 , 7)]
    [InlineData("class P { int X = 3 }\nP? p = P\nP q = p\nConsole.WriteLine q.X" , "3" , "'q'의 값: null일수 있는 'P?' 값을 'P'(으)로" , 4 , 7)]
    [InlineData("List<int>? a = [1, 2]\nList<int> xs = a\nConsole.WriteLine xs.Count" , "2" , "'xs'의 값: null일수 있는 'List<int>?' 값을" , 3 , 16)]
    [InlineData("Func<int, int>? f = { int x => x + 1 }\nFunc<int, int> g = f\nConsole.WriteLine (g 1)" , "2" , "'g'의 값: null일수 있는 'Func<int, int>?' 값을" , 3 , 20)]
    [InlineData("class P { string S = \"\" }\np = P\nstring? a = \"a\"\np.S = a\nConsole.WriteLine p.S" , "a" , "대입할 값: null일수 있는 'string?' 값을" , 5 , 7)]
    public void Everywhere(string code , string output , string what , int line , int column) => check(code , output , what , line , column);

    [Fact]
    public void Constants()
    {
        // null과 상수가 섞인 값
        const string code = "using Jyuno\nint x = Console.ReadLine == null ? 5 : null\nConsole.WriteLine x";
        J.CompileErrorContains(J.Strict , code , "null을 'int'에 넣을수 없습니다.");
        Assert.StartsWith("'x'의 값: null일수 있는 'int?' 값을 'int'(으)로" , Assert.Single(warnings(code)).Message);
        J.Lines(code , "5");
        J.LinesWith(J.Lenient , code , "5");
        var e = J.Throws<JyunoException>(code.Replace("==" , "!="));
        Assert.Equal((message, 2) , (e.Message, e.Line));
    }

    [Theory]
    // null뿐인 값은 언제나 오류
    [InlineData("string s = null" , "null을 'string'에 넣을수 없습니다.")]
    [InlineData("string F { return null }" , "null을 'string'에 넣을수 없습니다.")]
    // 안쪽 타입도 맞지 않음
    [InlineData("string? a = \"a\"\nint n = a" , "'string?'을(를) 'int'(으)로 바꿀수 없습니다.")]
    [InlineData("class A { }\nclass B { base = A }\nA? a = B\nB b = a" , "'x -> B'로 바꾸세요.")]
    // 안에 들어있는 타입은 바꾸지 않음
    [InlineData("List<string?> a = []\nList<string> b = a" , "바꿀수 없습니다")]
    // 멤버를 읽는 것은 변환이 아님
    [InlineData("string? a = \"a\"\nConsole.WriteLine a.Length" , "null일수 있는 값('string?')의 멤버는")]
    public void StillErrors(string code , string text)
    {
        code = "using Jyuno\n" + code;
        foreach (var setup in new[] { J.Strict , _ => { } , J.Lenient })
            J.CompileErrorContains(setup , code , text);
    }

    [Fact]
    public void WidensAfterNull()
    {
        // null을 뺀 뒤 넓어지는 변환까지 (엄격은 둘 다 적어야 함)
        const string code = "using Jyuno\nint? n = 3\ndouble m = n\nConsole.WriteLine m / 2";
        J.CompileErrorContains(J.Strict , code , "(double)x 처럼 형변환하세요.");
        Assert.StartsWith("'m'의 값: null일수 있는 'int?' 값을 'double'(으)로" , Assert.Single(warnings(code)).Message);
        J.Lines(code , "1.5");
        J.LinesWith(J.Lenient , code , "1.5");
    }

    [Fact]
    public void NarrowingLosesOnlyInLenient()
    {
        // 좁아지는 숫자 변환은 관대에서만 (null이 아닌 값과 같은 규칙)
        const string code = "using Jyuno\nlong? n = 5000000000\nint m = n\nConsole.WriteLine m";
        J.CompileErrorContains(code , "(int)x 처럼 형변환하세요.");
        J.LinesWith(J.Lenient , code , "705032704");
        J.LinesWith(J.Lenient , "using Jyuno\nint? n = 2\nif n { Console.WriteLine \"yes\" }" , "yes");
    }

    [Theory]
    [InlineData("string F { string? s => return s }\nF null" , 2)]
    [InlineData("int? n = null\nif Console.ReadLine != null { n = 1 }\nint m = n" , 4)]
    [InlineData("int? n = null\nif Console.ReadLine != null { n = 1 }\nConsole.WriteLine (Math.Abs n)" , 4)]
    [InlineData("bool? b = null\nif Console.ReadLine != null { b = true }\nwhile b { }" , 4)]
    [InlineData("int? n = null\nif Console.ReadLine != null { n = 1 }\nConsole.WriteLine [1, 2][n]" , 4)]
    [InlineData("class P { string S = \"\" }\np = P\np.S = Console.ReadLine" , 4)]
    public void NullAtRunTime(string code , int line)
    {
        code = "using Jyuno\n" + code;
        foreach (var setup in new Action<Runtime>?[] { null , J.Lenient })
        {
            var e = J.Throws<JyunoException>(code , setup);
            Assert.Equal((message, line) , (e.Message, e.Line));
        }
    }

    [Fact]
    public void CheckedValuesDoNotWarn()
    {
        // 확인했거나, 기본값이 있거나, !를 쓴 값은 엄격에서도 되고 경고가 없음
        const string code = """
            using Jyuno
            int F { string? s, int? n =>
                if s == null { return 0 }
                string t = s
                int m = n ?? 1
                m += n!
                n ??= 3
                int k = n
                return t.Length + m + k
            }
            Console.WriteLine (F "abc" 2)
            """;
        foreach (var setup in new Action<Runtime>[] { J.Strict , _ => { } , J.Lenient })
        {
            Assert.Empty(warnings(code , setup));
            J.LinesWith(setup , code , "9");
        }
    }

    [Fact]
    public void WarningsAreReported()
    {
        const string code = "auto F { x =>\n    string s = x\n    return s\n}\nstring? a = \"a\"\nF a\nF a\nint? n = 1\nint m = n";
        foreach (var mode in J.Modes)
        {
            var told = new List<Diagnostic>();
            var rt = J.NewRuntime();
            rt.OnWarning = told.Add;
            var script = rt.Compile(code , "main.uno" , mode);
            // 호출마다가 아니라 자리마다 한번 (파일 순서가 아니라 검사한 순서)
            Assert.Equal(new[] { 2 , 9 } , script.Warnings.Select(w => w.Line).OrderBy(x => x));
            Assert.Equal(script.Warnings , told);
            Assert.All(told , w => Assert.StartsWith("main.uno:" + w.Line + ":" , w.ToString()));
            Assert.All(told , w => Assert.Contains(": 경고: " , w.ToString()));
            script.Run();
            Assert.Equal(2 , told.Count);
        }
        // AOT와 Native JS 코드를 만들 때도 (옵션에서 정한 규칙으로)
        int count = 0;
        var gen = J.NewRuntime();
        gen.OnWarning = _ => count++;
        gen.GenerateCSharp(code);
        Assert.Equal(2 , count);
        gen.GenerateJavaScript(code);
        Assert.Equal(4 , count);
        gen.GenerateCSharp(code , options: new CSharpOptions { Conversion = ConversionMode.Lenient });
        Assert.Equal(4 , count);
        Assert.Throws<JyunoCompileException>(() => gen.GenerateJavaScript(code , options: new JavaScriptOptions { Conversion = ConversionMode.Strict }));
        // 컴파일 오류가 있으면 경고 없이 오류만
        var e = Assert.Throws<JyunoCompileException>(() => gen.Compile(code + "\nint z = \"a\""));
        Assert.All(e.Errors , d => Assert.False(d.IsWarning));
        Assert.Equal(4 , count);
    }

    [Fact]
    public void ReplWarnings()
    {
        foreach (var mode in J.Modes)
        {
            var rt = J.NewRuntime();
            int told = 0;
            rt.OnWarning = _ => told++;
            var repl = rt.CreateRepl(mode);
            repl.Execute("int? n = 1");
            Assert.Empty(repl.Warnings);
            repl.Execute("int m = n");
            Assert.Single(repl.Warnings);
            Assert.ThrowsAny<JyunoCompileException>(() => repl.Execute("int k = n\nint z = \"a\""));
            Assert.Empty(repl.Warnings);
            repl.Execute("m + 1");
            Assert.Empty(repl.Warnings);
            Assert.Equal(1 , told);
        }
    }

    [Fact]
    public void ImportWarnings()
    {
        // 실행 중에 불러온 파일의 경고도
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir , "a.uno") , "int? a = 1\nint b = a");
            foreach (var mode in J.Modes)
            {
                var rt = J.NewRuntime();
                rt.Import = ImportPolicy.AllowAll;
                rt.ImportBase = dir;
                int told = 0;
                rt.OnWarning = _ => told++;
                var script = rt.Compile("name = \"a\"\nimport name + \".uno\"" , null , mode);
                Assert.Empty(script.Warnings);
                script.Run();
                Assert.Equal("a.uno" , Path.GetFileName(Assert.Single(script.Warnings).File));
                Assert.Equal(1 , told);
            }
        }
        finally
        {
            Directory.Delete(dir , true);
        }
    }
}
