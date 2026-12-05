using Jyuno.Library;

namespace Jyuno.Tests;

// 대부분의 언어 테스트는 J 도우미가 Interpret, JIT, AOT 세 방식으로 돌림. 여기는 AOT만의 것
[JyunoNamespace("Hidden")]
static class HiddenApi
{
    public static long Add3(long x) => x + 3;
}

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
}
