using Jyuno.Library;

namespace Jyuno.Tests;

// 대부분의 언어 테스트는 J 도우미가 Interpret, JIT, AOT 세 방식으로 돌림. 여기는 AOT만의 것
[JyunoNamespace("Hidden")]
static class HiddenApi
{
    public static long Add3(long x) => x + 3;
}

// 값 타입 상수, readonly 필드, 바꿀수 있는 정적 필드와 프로퍼티 (AOT는 NativeProgram이 타입을 알고 읽기/쓰기 함수를 만듦)
[JyunoNamespace("Shop")]
static class ShopApi
{
    public const double Rate = 1.5;
    public static readonly long Limit = 9;
    public static readonly char Mark = 'x';
    public static long Sold;
    public static string Owner { get; set; } = "jyuno";
}

// public 호스트 클래스: AOT 코드가 이름으로 찾지 않고 바로 읽고 씀
[JyunoNamespace("Board")]
public static class BoardApi
{
    public static long Score;
    public static string Title { get; set; } = "board";
    public static readonly long Size = 8;
}

// Func/Action이 아닌 델리게이트 (실행 중에 같은 모양의 Func로 바꿈)
public delegate long LongOp(long x);

public class AotTests
{
    [Fact]
    public void GeneratesClassWithOptions()
    {
        string cs = J.NewRuntime().GenerateCSharp("Jyuno.Console.WriteLine 1" , null , new CSharpOptions { Namespace = "My.Scripts" , ClassName = "Hello" , Public = false });
        Assert.Contains("namespace My.Scripts" , cs);
        Assert.Contains("internal sealed partial class Hello" , cs);
        Assert.Contains("global::Jyuno.Library.ConsoleLibrary.WriteLine(" , cs);
        // 같은 코드면 같은 결과
        Assert.Equal(cs , J.NewRuntime().GenerateCSharp("Jyuno.Console.WriteLine 1" , null , new CSharpOptions { Namespace = "My.Scripts" , ClassName = "Hello" , Public = false }));
    }

    [Fact]
    public void CompileErrorsAreReportedWhenGenerating()
    {
        var e = Assert.Throws<JyunoCompileException>(() => J.NewRuntime().GenerateCSharp("x = Foo"));
        Assert.Contains("Foo" , e.Message);
    }

    [Fact]
    public void CancellationStopsInfiniteLoop()
    {
        var rt = J.NewRuntime();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        Assert.ThrowsAny<OperationCanceledException>(() => AotCompiler.Run(rt , "try { while true { } } finally { while true { } }" , token: cts.Token));
    }

    [Fact]
    public void ErrorHasFileNameAndLine()
    {
        var dir = Directory.CreateTempSubdirectory("jyuno-aot");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName , "lib.uno") , "void Boom {\n    xs = [1]\n    Jyuno.Console.WriteLine xs[3]\n}\n");
            string main = Path.Combine(dir.FullName , "main.uno");
            File.WriteAllText(main , "import \"lib.uno\"\nBoom\n");
            var rt = J.NewRuntime();
            rt.Import = ImportPolicy.AllowAll;
            string cs = rt.GenerateCSharpFile(main , new CSharpOptions { Namespace = "Gen" , ClassName = "Script" });
            // 만든 코드에는 빌드한 곳의 경로가 들어가지 않음
            Assert.DoesNotContain(dir.FullName , cs);
            Assert.DoesNotContain("../" , cs);
            var run = AotCompiler.Compile(cs);
            var e = Assert.Throws<System.Reflection.TargetInvocationException>(() => run.Invoke(null , new object?[] { rt , CancellationToken.None }));
            var error = Assert.IsType<JyunoException>(e.InnerException);
            Assert.Equal("lib.uno" , error.File);
            Assert.Equal(3 , error.Line);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void NonPublicHostClassIsCalledThroughDelegate()
    {
        var output = new StringWriter();
        var rt = J.NewRuntime(output);
        rt.AddType(typeof(HiddenApi));
        Assert.Equal(10L , AotCompiler.Run(rt , "using Hidden\nf = :Add3\nreturn (Add3 4) + (f 0)"));
    }

    [Fact]
    public void MissingHostFunctionAtRunTimeIsClearError()
    {
        var rt = J.NewRuntime();
        rt.AddFunction("Log" , new Action<string>(_ => { }));
        string cs = AotCompiler.Generate(rt , "Log \"hi\"");
        var run = AotCompiler.Compile(cs);
        var e = Assert.Throws<System.Reflection.TargetInvocationException>(() => run.Invoke(null , new object?[] { J.NewRuntime() , CancellationToken.None }));
        Assert.Contains("'Log'" , Assert.IsType<JyunoException>(e.InnerException).Message);
    }

    [Fact]
    public void EachRunStartsFresh()
    {
        var rt = J.NewRuntime();
        string cs = AotCompiler.Generate(rt , "long count\ncount += 1\nreturn count");
        var run = AotCompiler.Compile(cs);
        Assert.Equal(1L , run.Invoke(null , new object?[] { rt , CancellationToken.None }));
        Assert.Equal(1L , run.Invoke(null , new object?[] { rt , CancellationToken.None }));
    }

    [Fact]
    public void HostTypeWithValueTypeConstantsAndFields()
    {
        void setup(Runtime rt)
        {
            ShopApi.Sold = 0;
            ShopApi.Owner = "jyuno";
            rt.AddType(typeof(ShopApi));
        }
        Assert.Equal("1.5\n9\nx\n3\njyuno!\n" , J.Output("""
            using Shop
            Jyuno.Console.WriteLine Rate
            Jyuno.Console.WriteLine Limit
            Jyuno.Console.WriteLine Mark
            Sold = Sold + 3
            Jyuno.Console.WriteLine Sold
            Owner = Owner + "!"
            Jyuno.Console.WriteLine Owner
            """ , setup));
    }

    [Fact]
    public void ImportMustBeConstantAndTopLevel()
    {
        var files = new Dictionary<string , string> { ["lib.uno"] = "long Twice { long x => return x * 2 }" };
        void setup(Runtime rt)
        {
            rt.ImportBase = "/virtual";
            rt.Import = ImportPolicy.Loader(req => files.TryGetValue(Path.GetFileName(req.FullPath) , out var s) ? s : null);
        }
        // 파일 최상위의 상수 경로: 만들 때 함께 넣음 (C/C++의 include처럼)
        Assert.Equal("6\n" , J.Output("import \"lib.uno\"\nJyuno.Console.WriteLine (Twice 3)" , setup));
        // 블록 안의 import: Interpret, JIT는 되지만 AOT는 만들 때 오류
        const string inBlock = "if true {\n    import \"lib.uno\"\n}\nJyuno.Console.WriteLine 1";
        foreach (var mode in J.Modes)
            Assert.Equal("1\n" , J.Run(inBlock , mode , setup).output);
        var e = Assert.Throws<JyunoException>(() => J.RunAot(inBlock , setup));
        Assert.Contains("함수나 블록 안의 import" , e.Message);
    }

    [Fact]
    public void JsonCollectionsUseGeneratedFactories()
    {
        // 컬렉션은 만든 코드가 타입을 알고 만들어서 NativeAOT에서 생성자가 트리밍되지 않음
        string cs = AotCompiler.Generate(J.NewRuntime() , """
            List<long> a = Jyuno.Json.Deserialize "[1]"
            HashSet<string> b = Jyuno.Json.Deserialize "[]"
            int[] c = Jyuno.Json.Deserialize "[2]"
            Dictionary<string, long> d = Jyuno.Json.Deserialize "{}"
            """);
        Assert.Contains("NewList<long>" , cs);
        Assert.Contains("NewSet<string>" , cs);
        Assert.Contains("AddToSet<string>" , cs);
        Assert.Contains("NewArray<int>" , cs);
        Assert.Contains("NewDictionary<string, long>" , cs);
    }

    [Fact]
    public void PublicHostMembersAreAccessedDirectly()
    {
        void setup(Runtime rt)
        {
            BoardApi.Score = 1;
            BoardApi.Title = "board";
            rt.AddType(typeof(BoardApi));
        }
        const string code = """
            using Board
            Score = Score + Size
            Title = Title + "!"
            Jyuno.Console.WriteLine Score
            Jyuno.Console.WriteLine Title
            """;
        Assert.Equal("9\nboard!\n" , J.Output(code , setup));
        // 이름으로 찾는 Getter/Setter 대신 코드에서 바로 (트리밍이 쓰는 멤버를 알고, 실행 파일이 라이브러리를 리플렉션으로 등록하지 않아도 됨)
        var rt = J.NewRuntime();
        setup(rt);
        string cs = AotCompiler.Generate(rt , code);
        Assert.Contains("global::Jyuno.Tests.BoardApi.@Score" , cs);
        Assert.Contains("global::Jyuno.Tests.BoardApi.@Title" , cs);
        Assert.DoesNotContain("__p.Getter" , cs);
        Assert.DoesNotContain("__p.Setter" , cs);
    }

    [Fact]
    public void CustomDelegateHostFunction()
    {
        Assert.Equal("10\n" , J.Output("Jyuno.Console.WriteLine (Double 5)" , rt => rt.AddFunction("Double" , new LongOp(x => x * 2))));
    }
}
