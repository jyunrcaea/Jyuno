using Jyuno.Library;

namespace Jyuno.Tests;

public class ErrorTests
{
    [Fact]
    public void RuntimeErrorHasLine()
    {
        var e = J.Throws<JyunoException>("""
            x = 0
            y = 1
            z = y / x
            """);
        Assert.Equal(3 , e.Line);
        Assert.Equal("0으로 나눌수 없습니다." , e.Message);
    }

    [Fact]
    public void ErrorLineInsideFunction()
    {
        var e = J.Throws<JyunoException>("""
            void Fail { long n =>
                if n == 0 {
                    xs = [1]
                    Jyuno.Console.WriteLine xs[5]
                }
                Fail n - 1
            }
            Fail 3
            """);
        Assert.Equal(4 , e.Line);
    }

    [Fact]
    public void UncaughtThrowCarriesValue()
    {
        var e = J.Throws<JyunoThrownException>("throw 7");
        Assert.Equal(7L , e.Value);
        Assert.Equal(1 , e.Line);
    }

    [Fact]
    public void CompileErrorsAreCollected()
    {
        var e = J.CompileError("""
            x = undefinedName
            y = alsoUndefined
            """);
        Assert.Equal(2 , e.Errors.Count);
        Assert.Equal(1 , e.Errors[0].Line);
        Assert.Equal(2 , e.Errors[1].Line);
        Assert.Throws<JyunoCompileException>(() => J.NewRuntime().Compile("y = 1 +"));
    }

    [Fact]
    public void HostExceptionIsNotCatchable()
    {
        void setup(Runtime rt) => rt.AddFunction("Boom" , new Action(() => throw new InvalidOperationException("host")));
        foreach (var mode in J.Modes)
        {
            var e = Assert.Throws<InvalidOperationException>(() => J.Run("""
                try { Boom } catch e { Jyuno.Console.WriteLine "caught" }
                """ , mode , setup));
            Assert.Equal("host" , e.Message);
        }
    }

    [Fact]
    public void CallDepthLimit()
    {
        void setup(Runtime rt) => rt.CallDepthLimit = 50;
        var e = J.Throws<JyunoLimitException>("""
            long F { long n => return (F n + 1) + 1 }
            F 0
            """ , setup);
        Assert.Contains("50" , e.Message);
    }

    [Fact]
    public void DeepRecursionDoesNotCrash()
    {
        void setup(Runtime rt) => rt.CallDepthLimit = 1_000_000;
        J.Throws<JyunoLimitException>("""
            long F { long n => return (F n + 1) + 1 }
            F 0
            """ , setup);
    }

    [Fact]
    public void LimitIsNotCatchable()
    {
        void setup(Runtime rt) => rt.CallDepthLimit = 20;
        J.Throws<JyunoLimitException>("""
            void F { F }
            try { F } catch e { }
            """ , setup);
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void CancellationStopsInfiniteLoop(ExecutionMode mode)
    {
        var script = J.NewRuntime().Compile("while true { }" , null , mode);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        Assert.ThrowsAny<OperationCanceledException>(() => script.Run(cts.Token));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void CancellationAlsoStopsFinally(ExecutionMode mode)
    {
        var script = J.NewRuntime().Compile("try { while true { } } finally { while true { } }" , null , mode);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        Assert.ThrowsAny<OperationCanceledException>(() => script.Run(cts.Token));
    }
}

public class NamespaceTests
{
    [Fact]
    public void NestedNamespacesAndGlobalPrefix()
    {
        J.Lines("""
            namespace Game {
                namespace Items {
                    void Spawn { name => ::Jyuno.Console.WriteLine "spawn " + name }
                }
                void Start { Items.Spawn "sword" }
                namespace Jyuno { void Hidden { } }
                void Log { msg => ::Jyuno.Console.WriteLine msg }
            }
            Game.Start
            Game.Items.Spawn "shield"
            Game.Log "log"
            """ , "spawn sword" , "spawn shield" , "log");
    }

    [Fact]
    public void ScriptNameShadowsUsing()
    {
        J.Lines("""
            using Jyuno
            auto Add { x, y => return x * y }
            Console.WriteLine (Add 3 4)
            Console.WriteLine (Jyuno.Add 3 4)
            """ , "12" , "7");
    }

    [Fact]
    public void CannotDeclareIntoJyuno()
    {
        J.CompileErrorContains("namespace Jyuno { void F { } }" , "Jyuno");
    }

    [Fact]
    public void AmbiguousUsingIsError()
    {
        J.CompileErrorContains("""
            using A
            using B
            namespace A { void F { } }
            namespace B { void F { } }
            F
            """ , "모두");
    }

    [Fact]
    public void UsingMustBeAtTop()
    {
        J.CompileErrorContains("x = 1\nusing Jyuno" , "using");
    }
}

public class ImportTests
{
    static string dir()
    {
        var d = Path.Combine(Path.GetTempPath() , "jyuno-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void DisabledByDefault()
    {
        var d = dir();
        File.WriteAllText(Path.Combine(d , "lib.uno") , "x = 1");
        var e = Assert.Throws<JyunoCompileException>(() => J.NewRuntime().Compile("import \"lib.uno\"" , Path.Combine(d , "main.uno")));
        Assert.Contains("허용" , e.Message);
    }

    [Fact]
    public void ImportRunsOnceAndExportsNames()
    {
        var d = dir();
        File.WriteAllText(Path.Combine(d , "lib.uno") , """
            Jyuno.Console.WriteLine "loaded"
            counter = 0
            void Bump { counter += 1 }
            """);
        var output = J.Output("""
            import "lib.uno"
            import "lib.uno"
            Bump
            Bump
            Jyuno.Console.WriteLine counter
            """ , rt => rt.Import = ImportPolicy.Directories(d) , file: Path.Combine(d , "main.uno"));
        Assert.Equal("loaded\n2\n" , output);
    }

    [Fact]
    public void DirectoriesPolicyBlocksOutside()
    {
        var d = dir();
        var inner = Path.Combine(d , "scripts");
        Directory.CreateDirectory(inner);
        File.WriteAllText(Path.Combine(d , "secret.uno") , "x = 1");
        var rt = J.NewRuntime();
        rt.Import = ImportPolicy.Directories(inner);
        var e = Assert.Throws<JyunoCompileException>(() => rt.Compile("import \"../secret.uno\"" , Path.Combine(inner , "main.uno")));
        Assert.Contains("허용" , e.Message);
        // 이름 앞부분만 같은 디렉토리 (scripts-evil)도 막음
        var evil = inner + "-evil";
        Directory.CreateDirectory(evil);
        File.WriteAllText(Path.Combine(evil , "x.uno") , "x = 1");
        Assert.Throws<JyunoCompileException>(() => rt.Compile("import \"../scripts-evil/x.uno\"" , Path.Combine(inner , "main.uno")));
    }

    [Fact]
    public void DirectoriesPolicyFollowsLinks()
    {
        var d = dir();
        string scripts = Path.Combine(d , "scripts") , outside = Path.Combine(d , "outside");
        Directory.CreateDirectory(Path.Combine(scripts , "sub"));
        Directory.CreateDirectory(Path.Combine(outside , "sub"));
        File.WriteAllText(Path.Combine(outside , "secret.uno") , "int Value { return 42 }");
        File.WriteAllText(Path.Combine(scripts , "lib.uno") , "int Value { return 1 }");
        string at(string name) => Path.Combine(scripts , name.Replace('/' , Path.DirectorySeparatorChar));
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(d , "linked") , scripts);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;     // Windows에서 권한이 없으면 링크를 만들수 없음
        }
        void file(string name , string target) => File.CreateSymbolicLink(at(name) , target.Replace('/' , Path.DirectorySeparatorChar));

        // 안을 가리키는 링크는 됨 (허용한 디렉토리가 링크여도, 위로 갔다가 돌아와도)
        file("sub/up.uno" , "../lib.uno");
        file("absolute.uno" , at("lib.uno"));
        foreach (var root in new[] { scripts , Path.Combine(d , "linked") })
            foreach (var name in new[] { "lib.uno" , "sub/up.uno" , "absolute.uno" })
                Assert.Equal(1 , import(root , name));

        // 밖을 가리키는 링크는 거부
        file("file.uno" , at("../outside/secret.uno"));
        file("relative.uno" , "../outside/secret.uno");
        Directory.CreateSymbolicLink(at("dir") , outside);
        foreach (var name in new[] { "file.uno" , "relative.uno" , "dir/secret.uno" })
            denied(name , "허용한 디렉토리 밖의 경로");

        // 링크에 적힌 '..'는 앞의 링크(inner)를 따라간 곳의 부모: scripts/secret.uno가 아니라 outside/secret.uno
        Directory.CreateSymbolicLink(at("inner") , Path.Combine(outside , "sub"));
        file("parent.uno" , "inner/../secret.uno");
        denied("parent.uno" , "허용한 디렉토리 밖의 경로");

        // 끝까지 따라가지 못하면 거부 (서로 가리키는 링크, 너무 긴 링크)
        file("a.uno" , "b.uno");
        file("b.uno" , "a.uno");
        denied("a.uno" , "실제 경로를 알수 없음");
        file("chain0.uno" , at("../outside/secret.uno"));
        for (int i = 1 ; i <= 45 ; i++)
            file($"chain{i}.uno" , $"chain{i - 1}.uno");
        denied("chain39.uno" , "허용한 디렉토리 밖의 경로");
        denied("chain45.uno" , "실제 경로를 알수 없음");

        object? import(string root , string name)
        {
            var rt = J.NewRuntime();
            rt.Import = ImportPolicy.Directories(root);
            return rt.Compile($"import \"{name}\"\nreturn Value" , Path.Combine(root , "main.uno")).Run();
        }
        void denied(string name , string rule) =>
            Assert.Contains($"import가 허용되지 않았습니다: '{name}' ({rule})" , Assert.Throws<JyunoCompileException>(() => import(scripts , name)).Message);
    }

    [Fact]
    public void CircularImportIsError()
    {
        var d = dir();
        File.WriteAllText(Path.Combine(d , "a.uno") , "import \"b.uno\"");
        File.WriteAllText(Path.Combine(d , "b.uno") , "import \"a.uno\"");
        var rt = J.NewRuntime();
        rt.Import = ImportPolicy.AllowAll;
        var e = Assert.Throws<JyunoCompileException>(() => rt.CompileFile(Path.Combine(d , "a.uno")));
        Assert.Contains("순환" , e.Message);
    }

    [Fact]
    public void LoaderPolicyAndVariablePath()
    {
        var files = new Dictionary<string , string> {
            ["plugin.uno"] = "Jyuno.Console.WriteLine \"plugin \" + 1",
        };
        void setup(Runtime rt)
        {
            rt.ImportBase = "/virtual";
            rt.Import = ImportPolicy.Loader(req => files.TryGetValue(Path.GetFileName(req.FullPath) , out var s) ? s : null);
        }
        const string code = """
            name = "plugin" + ".uno"
            import name
            import name
            """;
        foreach (var mode in J.Modes)
            Assert.Equal("plugin 1\n" , J.Run(code , mode , setup).output);
        // AOT의 import는 만들 때 함께 넣는 include: 경로를 실행 중에 정하면 만들 때 오류
        var e = Assert.Throws<JyunoException>(() => J.RunAot(code , setup));
        Assert.Contains("경로를 실행 중에 정하는 import" , e.Message);
        foreach (var mode in J.Modes)
            Assert.Throws<JyunoException>(() => J.Run("""
                name = "missing.uno"
                import name
                """ , mode , setup));
    }

    [Fact]
    public void ConstexprPathIsResolvedAtCompileTime()
    {
        var d = dir();
        File.WriteAllText(Path.Combine(d , "math.uno") , "long Square { long x => return x * x }");
        var output = J.Output("""
            constexpr string Lib { string name => return name + ".uno" }
            import (Lib "math")
            Jyuno.Console.WriteLine (Square 7)
            """ , rt => rt.Import = ImportPolicy.AllowAll , file: Path.Combine(d , "main.uno"));
        Assert.Equal("49\n" , output);
    }

    [Fact]
    public void ConstexprPathReadsConst()
    {
        // 검사 중에 미리 계산하는 constexpr 함수도 const의 값을 읽음 (빈 전역 변수의 null이 아님)
        var d = dir();
        Directory.CreateDirectory(Path.Combine(d , "lib"));
        File.WriteAllText(Path.Combine(d , "lib" , "math.uno") , "long Square { long x => return x * x }");
        var output = J.Output("""
            const DIR = "lib"
            constexpr string GetPath { return DIR + "/math.uno" }
            import GetPath
            Jyuno.Console.WriteLine (Square 7)
            Jyuno.Console.WriteLine GetPath
            """ , rt => rt.Import = ImportPolicy.AllowAll , file: Path.Combine(d , "main.uno"));
        Assert.Equal("49\nlib/math.uno\n" , output);
        // 아래에 선언한 const는 아직 값을 모르므로 오류
        var rt = J.NewRuntime();
        rt.Import = ImportPolicy.AllowAll;
        var e = Assert.Throws<JyunoCompileException>(() => rt.Compile("""
            constexpr string GetPath { return DIR + "/math.uno" }
            import GetPath
            const DIR = "lib"
            """ , Path.Combine(d , "main.uno")));
        Assert.Contains("'DIR'" , e.Message);
    }
}

[JyunoNamespace("Game")]
public static class GameApi
{
    public static int Score;
    public static int Twice(int x) => x * 2;
    [Pure] public static string Shout(string s) => s.ToUpperInvariant() + "!";
    public static void Fire(Action<long> callback) => callback(42);
}

public class HostTests
{
    [Fact]
    public void FunctionsPropertiesConstants()
    {
        long stored = 0;
        void setup(Runtime rt)
        {
            rt.AddFunction("Game.Console2.Hello" , new Action<string>(s => rt.Out.WriteLine("hello " + s)));
            rt.AddType(typeof(GameApi));
            rt.AddConstant("Game.Version" , 2);
            rt.AddProperty("Game.Stored" , () => stored , v => stored = v);
        }
        Assert.Equal("hello jyuno\n42\nHI!\n2\n6\n42\n" , J.Output("""
            using Game
            Console2.Hello "jyuno"
            Jyuno.Console.WriteLine (Twice 21)
            Jyuno.Console.WriteLine (Shout "hi")
            Jyuno.Console.WriteLine Version
            Stored = 5
            Jyuno.Console.WriteLine Stored + 1
            Fire { v => Jyuno.Console.WriteLine v }
            """ , setup));
    }

    [Fact]
    public void NullableConstantsAreConstants()
    {
        // int?, double? 같은 null 가능 상수도 쓰는 곳에 값이 들어감 (Native JS도 만들수 있음)
        void setup(Runtime rt)
        {
            rt.AddConstant<int?>("Game.Level" , 3);
            rt.AddConstant<int?>("Game.None" , null);
            rt.AddConstant<double?>("Game.Scale" , 1.5);
        }
        const string code = """
            using Game
            Jyuno.Console.WriteLine Level + 1
            Jyuno.Console.WriteLine None == null
            Jyuno.Console.WriteLine (None ?? 7)
            Jyuno.Console.WriteLine Scale
            """;
        Assert.Equal("4\ntrue\n7\n1.5\n" , J.Output(code , setup));
        if (JsRunner.Node is not null)
            Assert.NotNull(J.RunJs(code , setup));
    }

    [Fact]
    public void HostFunctionTakingContextIsNotAFunctionValue()
    {
        // 실행 문맥을 받는 호스트 함수는 함수 값으로 쓸수 없음: 실행할 때가 아니라 컴파일할 때 알림. 부르는 것은 됨
        void setup(Runtime rt) => rt.AddFunction("Twice" , new Func<ExecContext , long , long>((ctx , x) => x * 2));
        var e = J.CompileError("long Apply { f, long x => return f x }\nJyuno.Console.WriteLine (Apply :Twice 3)" , setup);
        Assert.Contains("실행 문맥" , e.Message);
        foreach (var mode in J.Modes)
            Assert.Equal("6\n" , J.Run("Jyuno.Console.WriteLine (Twice 3)" , mode , setup).output);
    }

    [Fact]
    public void VariadicFunction()
    {
        Assert.Equal("3\n" , J.Output("Jyuno.Console.WriteLine (Count 1 \"a\" 2.5)" ,
            rt => rt.AddVariadicFunction("Count" , args => args.Length)));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void GetFunctionAndGlobals(ExecutionMode mode)
    {
        var script = J.NewRuntime().Compile("""
            total = 0
            auto Add3 { x, y, z => return x + y + z }
            void Bump { long n => total += n }
            """ , null , mode);
        script.Run();
        var add = script.GetFunction<Func<int , int , int , int>>("Add3");
        Assert.Equal(6 , add(1 , 2 , 3));
        var addD = script.GetFunction<Func<double , double , double , double>>("Add3");
        Assert.Equal(1.5 , addD(0.5 , 0.5 , 0.5));
        var bump = script.GetFunction<Action<long>>("Bump");
        bump(5);
        bump(6);
        Assert.Equal(11L , script.GetGlobal("total"));
        script.SetGlobal("total" , 100L);
        Assert.Equal(100L , script.GetGlobal("total"));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void RunResetsGlobals(ExecutionMode mode)
    {
        var script = J.NewRuntime().Compile("count = 0\ncount += 1\nreturn count" , null , mode);
        Assert.Equal(1L , script.Run());
        Assert.Equal(1L , script.Run());
    }
}

public class ReplTests
{
    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void SubmissionsSeePreviousNames(ExecutionMode mode)
    {
        var sw = new StringWriter();
        var repl = J.NewRuntime(sw).CreateRepl(mode);
        Assert.Null(repl.Execute("x = 20"));
        Assert.Equal(21L , repl.Execute("x + 1"));
        repl.Execute("auto Sq { v => return v * v }");
        Assert.Equal(400L , repl.Execute("Sq x"));
        Assert.Throws<JyunoCompileException>(() => repl.Execute("y = undefined"));
        Assert.Equal(20L , repl.Execute("x"));
        repl.Execute("x = \"text\"" is var _ ? "long z = x * 2" : "");
        Assert.Equal(40L , repl.Execute("z"));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void LessThenShiftIsExpression(ExecutionMode mode)
    {
        // 'a < b >> 1'을 타입(a<b>)으로 읽어 보다 실패해도 '>>'는 그대로 (식으로 읽음)
        var repl = J.NewRuntime().CreateRepl(mode);
        repl.Execute("a = 1\nb = 8");
        Assert.Equal(true , repl.Execute("a < b >> 1"));
        Assert.Equal(false , repl.Execute("a < b >> 4"));
        Assert.Equal(true , repl.Execute("List<List<long>> xs = [[1]]\nxs[0][0] < b >> 1"));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void FailedSubmissionForgetsImportedFile(ExecutionMode mode)
    {
        // 컴파일에 실패한 조각이 불러온 파일은 그 함수, 전역 변수와 함께 잊음 (다음 import가 다시 검사)
        var rt = J.NewRuntime();
        rt.ImportBase = "/virtual";
        rt.Import = ImportPolicy.Loader(req => Path.GetFileName(req.FullPath) == "lib.uno"
            ? "counter = 10\nlong Twice { long x => return x * 2 }"
            : null);
        var repl = rt.CreateRepl(mode);
        Assert.Throws<JyunoCompileException>(() => repl.Execute("import \"lib.uno\"\nundefined 1"));
        Assert.Equal(20L , repl.Execute("import \"lib.uno\"\nTwice counter"));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void GlobalReadBeforeItsLineInSubmission(ExecutionMode mode)
    {
        // 조각은 전역 변수를 Reset하지 않으므로 셀을 만들 때부터 기본값이어야 함
        var repl = J.NewRuntime().CreateRepl(mode);
        Assert.Equal(3 , repl.Execute("int L { return s.Length }\nauto before = L\nstring s = \"abc\"\nbefore + L"));
    }
}

public class WaitTests
{
    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void WaitsAtLeastTheGivenTime(ExecutionMode mode)
    {
        var sw = new StringWriter();
        var script = J.NewRuntime(sw).Compile("""
            using Jyuno
            Console.Write "a"
            Wait 60
            ms = 20
            Jyuno.Wait ms
            Wait 0
            Console.Write "b"
            """ , null , mode);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        script.Run();
        Assert.True(watch.ElapsedMilliseconds >= 75 , $"{watch.ElapsedMilliseconds}ms");
        Assert.Equal("ab" , sw.ToString());
    }

    [Fact]
    public void NegativeTimeIsCatchableError()
    {
        J.Lines("""
            using Jyuno
            try {
                Wait (-1)
            } catch e {
                Console.WriteLine e.Message
            }
            """ , "기다릴 시간은 0 이상이어야 합니다.");
    }

    [Fact]
    public void TtlWakesTheWait()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        J.Lines("""
            using Jyuno
            ttl 0.05 {
                Wait 10000
                Console.WriteLine "끝까지 기다림"
            }
            Console.WriteLine "ttl 밖"
            """ , "ttl 밖");
        Assert.True(watch.ElapsedMilliseconds < 5000 , $"{watch.ElapsedMilliseconds}ms");
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void CancellationWakesTheWait(ExecutionMode mode)
    {
        var script = J.NewRuntime().Compile("Jyuno.Wait 100000" , null , mode);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() => script.Run(cts.Token));
        Assert.True(watch.ElapsedMilliseconds < 5000 , $"{watch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void OnlyWithTheTimeLibrary()
    {
        Assert.Throws<JyunoCompileException>(() => new Runtime().Compile("Jyuno.Wait 1"));
        new Runtime().AddLibrary(JyunoLibrary.Time).Compile("Jyuno.Wait 1").Run();
    }
}
