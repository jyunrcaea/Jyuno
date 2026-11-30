using Jyuno.Analysis;
using Jyuno.Language;

namespace Jyuno.Tests;

//런타임 명령어 (1.8.0부터, JyunoCommandSetup.Runtime): runtime.load, runtime.exit, runtime.memorylimit, runtime.interpreters, interpret
public sealed class RuntimeCommandTests : IDisposable
{
    readonly string root;

    public RuntimeCommandTests()
    {
        root = Path.Combine(Path.GetTempPath() , "jyuno-runtime-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(root))
                Directory.Delete(root , true);
        }
        catch (IOException) { }
    }

    static string Lit(string value) => "'" + value.Replace("\\" , "\\\\").Replace("'" , "\\'") + "'";

    string Write(string name , params string[] lines)
    {
        string path = Path.Combine(root , name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path , lines);
        return path;
    }

    //스크립트 파일(main.uno)을 만들고 그 파일을 실행하는 인터프리터 (out 함수로 출력한 값을 모음, 다른 스레드의 인터프리터도 씀)
    sealed class Host
    {
        public Host(string path , string[] lines , params JyunoCommandSetup[] commands)
        {
            Runtime = new Runtime();
            Runtime.AddCommands(commands);
            Runtime.AddFunction("out" , args => {
                lock (Output)
                {
                    if (Output.Count >= 1000)
                        throw new InvalidOperationException("출력이 너무 많습니다. (무한 루프?)");
                    Output.Add(args.Length > 0 ? args[0] : null);
                }
                return null;
            });
            Interpreter = Runtime.Create(lines);
            Interpreter.ScriptPath = path;
        }
        public readonly Runtime Runtime;
        public readonly Interpreter Interpreter;
        public readonly List<object?> Output = new();
        public object? Run()
        {
            Task<object?> task = Task.Run(() => Interpreter.Run());
            if (Task.WhenAny(task , Task.Delay(TimeSpan.FromSeconds(20))).GetAwaiter().GetResult() != task)
                throw new TimeoutException("스크립트가 끝나지 않습니다.");
            return task.GetAwaiter().GetResult();
        }
        public List<object?> Outputs()
        {
            lock (Output)
                return Output.ToList();
        }
    }

    Host Main(params string[] lines) => new(Write("main.uno" , lines) , lines , JyunoCommandSetup.Default , JyunoCommandSetup.Runtime);

    static Runtime NewRuntime(params JyunoCommandSetup[] setups)
    {
        Runtime runtime = new();
        runtime.AddCommands(setups);
        return runtime;
    }

    //─────────── 명령어 묶음 ───────────

    [Fact]
    public void RuntimeCommands_AreOnlyAddedWithRuntimeSetup()
    {
        var plain = NewRuntime(JyunoCommandSetup.Console , JyunoCommandSetup.Math , JyunoCommandSetup.File).GetGlobals();
        foreach (string name in new[] { "runtime.load" , "runtime.exit" , "runtime.memorylimit" , "runtime.interpreters" , "interpret" })
            Assert.False(plain.ContainsKey(name) , name);

        var globals = NewRuntime(JyunoCommandSetup.Runtime).GetGlobals();
        Assert.Equal(GlobalKind.Function , globals["runtime.load"].Kind);
        Assert.Equal(GlobalKind.Function , globals["runtime.exit"].Kind);
        Assert.Equal(GlobalKind.Function , globals["interpret"].Kind);
        //값이 실행 중에 바뀌므로 상수가 아닌 변수 (Native JS가 변환할 때의 값을 넣지 않도록)
        Assert.Equal(GlobalKind.Variable , globals["runtime.memorylimit"].Kind);
        Assert.Equal(GlobalKind.Variable , globals["runtime.interpreters"].Kind);
        Assert.False(globals["runtime.load"].Builtin);

        Assert.Contains(JyunoCommandSetup.Runtime , JyunoCommandSetup.All.Setups);
        Assert.DoesNotContain(JyunoCommandSetup.Runtime , JyunoCommandSetup.Default.Setups);
    }

    [Fact]
    public void RuntimeSetup_AddedAfterInterpreterWasCreated()
    {
        Runtime runtime = new();
        runtime.DefaultMemoryLimit = 1234;
        string path = Write("late.uno" , "return 5");
        Interpreter interpreter = runtime.Create(new[] { $"r = interpret {Lit(path)}" , "r.run" , "r.await" , "return (list r.return runtime.memorylimit (length runtime.interpreters))" });
        using (Interpreter before = runtime.Create())
            Assert.ThrowsAny<JyunoException>(() => before.ExecuteLine("runtime.memorylimit"));
        runtime.AddCommands(JyunoCommandSetup.Runtime);
        Assert.Equal(new List<object?> { 5L , 1234L , 2L } , interpreter.Run());
    }

#pragma warning disable CS0618 //1.9.x까지 남겨둔 플래그
    [Fact]
    public void LegacyFlag_StillAddsRuntimeCommands()
    {
        Assert.True(Runtime.AddJyunoCommandType.All.HasFlag(Runtime.AddJyunoCommandType.Runtime));
        Assert.False(Runtime.AddJyunoCommandType.Default.HasFlag(Runtime.AddJyunoCommandType.Runtime));
        Assert.Equal(8 , (int)Runtime.AddJyunoCommandType.Runtime);
        Assert.True(new Runtime(Runtime.AddJyunoCommandType.Runtime).GetGlobals().ContainsKey("interpret"));
    }
#pragma warning restore CS0618

    //─────────── runtime.load ───────────

    [Fact]
    public void Load_RunsFileInSameInterpreter_AndDefinitionsStay()
    {
        Write("lib.uno" ,
            "greeting = 'hello'" ,
            "func twice" ,
            "param n" ,
            "return n * 2" ,
            "endfunc" ,
            "struct point" ,
            "param x" ,
            "param y" ,
            "endstruct" ,
            "return 'loaded'");
        Host host = Main(
            "result = runtime.load 'lib.uno'" ,
            "out result" ,
            "out greeting" ,
            "out (twice 21)" ,
            "p = point 1 2" ,
            "out p.y" ,
            "return 'done'");
        Assert.Equal("done" , host.Run());
        Assert.Equal(new object?[] { "loaded" , "hello" , 42L , 2L } , host.Outputs());
    }

    [Fact]
    public void Load_ReturnInFile_EndsOnlyTheFile()
    {
        Write("lib.uno" , "out 'lib start'" , "return 7" , "out 'not reached'");
        Host host = Main("out (runtime.load 'lib.uno')" , "out 'main continues'");
        Assert.Null(host.Run());
        Assert.Equal(new object?[] { "lib start" , 7L , "main continues" } , host.Outputs());
    }

    [Fact]
    public void Load_RelativePaths_UseTheDirectoryOfTheLoadingFile()
    {
        //sub/a.uno가 같은 디렉토리의 b.uno를 불러옴 (main.uno가 있는 디렉토리가 아닌 sub 기준)
        Write(Path.Combine("sub" , "a.uno") , "runtime.load 'b.uno'" , "a_loaded = true");
        Write(Path.Combine("sub" , "b.uno") , "b_value = 'from b'");
        Write("b.uno" , "b_value = 'wrong b'");
        string absolute = Write(Path.Combine("other" , "c.uno") , "c_value = 3");
        Host host = Main(
            "runtime.load " + Lit(Path.Combine("sub" , "a.uno")) ,
            "runtime.load " + Lit(absolute) ,
            "out a_loaded" ,
            "out b_value" ,
            "out c_value");
        host.Run();
        Assert.Equal(new object?[] { true , "from b" , 3L } , host.Outputs());
    }

    [Fact]
    public void Load_InsideFunction_DefinesNamesAtTopLevel()
    {
        Write("lib.uno" , "func helper" , "return 'help'" , "endfunc" , "shared = 1");
        Host host = Main(
            "func setup" ,
            "local mine = 5" ,
            "runtime.load 'lib.uno'" ,
            "return mine" ,
            "endfunc" ,
            "out (setup)" ,
            "out (helper)" ,
            "out shared");
        host.Run();
        Assert.Equal(new object?[] { 5L , "help" , 1L } , host.Outputs());
    }

    [Fact]
    public void Load_MissingFile_IsCatchableError()
    {
        Host host = Main(
            "try" ,
            "runtime.load 'missing.uno'" ,
            "catch e" ,
            "out (string.contains e 'missing.uno')" ,
            "tried" ,
            "runtime.load 1");
        var error = Assert.Throws<JyunoException>(() => host.Run());
        Assert.Contains("경로" , error.Message);
        Assert.Equal(new object?[] { true } , host.Outputs());
    }

    [Fact]
    public void Load_GotoAndLabels_UseLineNumbersInsideTheFile()
    {
        //파일을 따로 실행할 때와 같은 줄 번호 (스크립트 앞부분의 줄 수와 관계없음)
        string[] lib = {
            "i = 0" ,
            "out 'lib'" ,
            "i += 1" ,
            "if i < 3" ,
            "goto 1" ,
            "end" ,
            "again:" ,
            "out again" ,
            "if i < 4" ,
            "i += 1" ,
            "goto again" ,
            "end"
        };
        Write("lib.uno" , lib);
        Host host = Main("x = 1" , "y = 2" , "z = 3" , "runtime.load 'lib.uno'" , "out 'end'");
        host.Run();
        Assert.Equal(new object?[] { "lib" , "lib" , "lib" , 6 , 6 , "end" } , host.Outputs());
        //따로 실행해도 같음
        Host alone = Main(lib);
        alone.Run();
        Assert.Equal(new object?[] { "lib" , "lib" , "lib" , 6 , 6 } , alone.Outputs());
    }

    [Fact]
    public void Load_GotoToFileEnd_EndsOnlyTheFile_AndCannotLeaveTheFile()
    {
        Write("end.uno" , "out 'a'" , "goto 3" , "out 'skipped'");
        Write("out.uno" , "goto 0" , "");
        Host host = Main("runtime.load 'end.uno'" , "out 'main'");
        host.Run();
        Assert.Equal(new object?[] { "a" , "main" } , host.Outputs());

        //불러온 파일에서는 파일의 줄 수를 넘을수 없고, 스크립트에서는 불러온 파일 안으로 이동할수 없음
        Write("far.uno" , "goto 5");
        var error = Assert.Throws<JyunoException>(() => Main("runtime.load 'far.uno'").Run());
        Assert.Contains("범위" , error.Message);
        Host into = Main("runtime.load 'end.uno'" , "goto 3");
        var into_error = Assert.Throws<JyunoException>(() => into.Run());
        Assert.Contains("다른 파일" , into_error.Message);
    }

    [Fact]
    public void Load_ScriptGotoToOldEnd_StillEndsTheScript()
    {
        //불러오기 전에 스크립트의 끝이었던 줄 번호(= 불러온 파일이 시작하는 줄)로 이동하면 스크립트가 끝남
        Write("lib.uno" , "out 'lib'");
        Host host = Main("runtime.load 'lib.uno'" , "out 'once'" , "goto 3");
        host.Run();
        Assert.Equal(new object?[] { "lib" , "once" } , host.Outputs());
    }

    [Fact]
    public void Load_BlocksDoNotCrossFiles()
    {
        //불러온 파일의 닫히지 않은 if는 그 파일의 문법 오류이며, 불러온 쪽의 줄과 짝이 되지 않음
        Write("broken.uno" , "if true" , "out 'inside'");
        Host host = Main("runtime.load 'broken.uno'" , "out 'after'");
        var result = Assert.IsType<GrammarError>(host.Run());
        var (path , line) = host.Interpreter.Locate(result.Line);
        Assert.Equal(Path.Combine(root , "broken.uno") , path);
        Assert.Equal(0 , line);
        Assert.Empty(host.Outputs());

        //스크립트 끝의 닫히지 않은 블록도 불러온 파일의 end와 짝이 되지 않음
        Write("closer.uno" , "end");
        Host unclosed = Main("while false" , "runtime.load 'closer.uno'");
        Assert.IsType<GrammarError>(unclosed.Run());
    }

    [Fact]
    public void Load_ErrorLine_CanBeLocatedInTheLoadedFile()
    {
        Write("lib.uno" , "func boom" , "x = 1" , "throw 'boom!'" , "endfunc");
        Host host = Main("runtime.load 'lib.uno'" , "boom");
        var error = Assert.Throws<JyunoThrownException>(() => host.Run());
        Assert.Equal("boom!" , error.Message);
        Assert.Equal((Path.Combine(root , "lib.uno") , 2) , host.Interpreter.Locate(error.Line));
        Assert.Equal((Path.Combine(root , "main.uno") , 1) , host.Interpreter.Locate(1));
    }

    [Fact]
    public void Load_RerunAndRepeatedLoads_DoNotRunOrGrowLoadedLines()
    {
        Write("lib.uno" , "count = (count ?? 0) + 1" , "out 'lib'");
        Host host = Main("count = null" , "repeat 3" , "runtime.load 'lib.uno'" , "end" , "out count");
        host.Run();
        int lines = host.Interpreter.scripts.Count;
        Assert.Equal(5 + 2 , lines);
        //다시 실행해도 불러온 줄을 스크립트의 줄처럼 실행하지 않음
        host.Run();
        Assert.Equal(lines , host.Interpreter.scripts.Count);
        Assert.Equal(new object?[] { "lib" , "lib" , "lib" , 3L , "lib" , "lib" , "lib" , 3L } , host.Outputs());

        //내용이 바뀌면 새로 읽은 줄을 실행
        Write("lib.uno" , "out 'changed'");
        host.Interpreter.ExecuteLine("runtime.load 'lib.uno'");
        Assert.Equal("changed" , host.Outputs()[^1]);
    }

    [Fact]
    public void Load_AfterReplLines_DoesNotBreakLaterBlocks()
    {
        //대화형 프롬프트처럼 줄을 추가하며 실행해도, 불러온 줄 다음에 추가한 블록을 실행할수 있음
        Write("lib.uno" , "func inc" , "param n" , "return n + 1" , "endfunc");
        Host host = Main();
        host.Interpreter.ExecuteLine("runtime.load 'lib.uno'");
        int start = host.Interpreter.scripts.Count;
        foreach (string line in new[] { "i = 0" , "while i < 3" , "i = inc i" , "end" , "out i" })
            host.Interpreter.scripts.Add(new CommandLine(line));
        host.Interpreter.Run(start);
        Assert.Equal(new object?[] { 3L } , host.Outputs());
    }

    [Fact]
    public void Load_CyclicLoads_StopAtCallDepthLimit()
    {
        Write("a.uno" , "runtime.load 'b.uno'");
        Write("b.uno" , "runtime.load 'a.uno'");
        Host host = Main("runtime.load 'a.uno'");
        Assert.Throws<JyunoLimitException>(() => host.Run());
    }

    [Fact]
    public void Load_UsesReadScriptHook()
    {
        Host host = Main("runtime.load 'virtual.uno'" , "out v" , "try" , "runtime.load 'denied.uno'" , "catch e" , "out e" , "tried");
        List<string> asked = new();
        host.Runtime.ReadScript = path => {
            asked.Add(path);
            if (Path.GetFileName(path) == "denied.uno")
                throw new JyunoException("허용하지 않는 파일");
            return new[] { "v = 'virtual'" };
        };
        host.Run();
        Assert.Equal(new object?[] { "virtual" , "허용하지 않는 파일" } , host.Outputs());
        Assert.Equal(new[] { Path.Combine(root , "virtual.uno") , Path.Combine(root , "denied.uno") } , asked);
    }

    [Fact]
    public void Load_InheritsInterpreterSettings()
    {
        //같은 인터프리터에서 실행하므로 설정(삭제 금지 등)도 그대로
        Write("lib.uno" , "out =");
        Host host = Main("runtime.load 'lib.uno'");
        host.Interpreter.EnableRemoveVariable = false;
        Assert.Throws<JyunoException>(() => host.Run());
    }

    [Fact]
    public void ResolveScriptPath_FollowsTheRules()
    {
        string script = Path.Combine(root , "dir" , "main.uno");
        Assert.Equal(Path.Combine(root , "dir" , "lib.uno") , Runtime.ResolveScriptPath("lib.uno" , script));
        Assert.Equal(Path.Combine(root , "lib.uno") , Runtime.ResolveScriptPath(Path.Combine(".." , "lib.uno") , script));
        string absolute = Path.Combine(root , "x" , "y.uno");
        Assert.Equal(absolute , Runtime.ResolveScriptPath(absolute , script));
        Assert.Equal(Path.GetFullPath("lib.uno") , Runtime.ResolveScriptPath("lib.uno" , null));
    }

    //─────────── runtime.exit ───────────

    [Fact]
    public void Exit_EndsInterpreterImmediately_EvenInsideFunctions()
    {
        Host host = Main(
            "func inner" ,
            "out 'inner'" ,
            "runtime.exit 3" ,
            "out 'not after exit'" ,
            "endfunc" ,
            "func outer" ,
            "inner" ,
            "out 'not in outer'" ,
            "endfunc" ,
            "try" ,
            "outer" ,
            "catch e" ,
            "out 'not caught'" ,
            "tried" ,
            "out 'not in main'");
        Assert.Equal(3L , host.Run());
        Assert.Equal(new object?[] { "inner" } , host.Outputs());
        Assert.Equal(-1 , host.Interpreter.LastErrorLine);
        //다시 실행할수 있음
        Assert.Equal(3L , host.Run());
    }

    [Fact]
    public void Exit_FromLoadedFileAndTtl_EndsTheWholeInterpreter()
    {
        Write("lib.uno" , "ttl 10" , "while true" , "runtime.exit 'bye'" , "end" , "endttl");
        Host host = Main("runtime.load 'lib.uno'" , "out 'not reached'");
        Assert.Equal("bye" , host.Run());
        Assert.Empty(host.Outputs());
    }

    [Fact]
    public void Exit_WithoutValue_AndInExecuteLine()
    {
        Host host = Main("runtime.exit" , "out 'no'");
        Assert.Null(host.Run());
        Assert.Empty(host.Outputs());
        Assert.Equal(5L , host.Interpreter.ExecuteLine("runtime.exit 5"));
        Assert.Throws<JyunoException>(() => host.Interpreter.ExecuteLine("runtime.exit 1 2"));
    }

    [Fact]
    public void Exit_InExecuteLineCalledDuringRun_EndsTheRun()
    {
        //Run() 도중에 C# 함수가 ExecuteLine()으로 runtime.exit를 실행하면, 그 C# 함수를 지나 Run()까지 끝남
        Host host = Main("call_exit" , "out 'not reached'");
        object? seen = null;
        host.Runtime.AddFunction("call_exit" , _ => {
            try
            {
                return host.Interpreter.ExecuteLine("runtime.exit 'from host'");
            }
            catch (JyunoExitException e)
            {
                seen = e.Value;
                Assert.Same(host.Interpreter , e.Interpreter);
                throw;
            }
        });
        Assert.Equal("from host" , host.Run());
        Assert.Equal("from host" , seen);
        Assert.Empty(host.Outputs());
    }

    //─────────── runtime.memorylimit ───────────

    [Fact]
    public void MemoryLimit_ReadsTheInterpretersLimit()
    {
        Host host = Main("out runtime.memorylimit");
        host.Run();
        host.Runtime.DefaultMemoryLimit = 64L << 20;
        host.Run();
        host.Interpreter.MemoryLimit = 1234567;
        host.Run();
        Assert.Equal(new object?[] { 0L , 64L << 20 , 1234567L } , host.Outputs());
        var error = Assert.Throws<JyunoException>(() => host.Interpreter.ExecuteLine("runtime.memorylimit = 0"));
        Assert.Contains("읽기 전용" , error.Message);
    }

    //─────────── interpret ───────────

    [Fact]
    public void Interpret_CreatesButDoesNotRun_ThenRunsAsynchronously()
    {
        Write("child.uno" , "out 'child'" , "return 40 + 2");
        Host host = Main(
            "r = interpret 'child.uno'" ,
            "out r.running" ,
            "out r.return" ,
            "out (length runtime.interpreters)" ,
            "r.run" ,
            "r.await" ,
            "out r.running" ,
            "out r.error" ,
            "out r.return");
        host.Run();
        Assert.Equal(new object?[] { false , null , 2L , "child" , false , null , 42L } , host.Outputs());
    }

    [Fact]
    public void Interpret_RunIsAsynchronous_AndRunningIsLive()
    {
        using ManualResetEventSlim gate = new(false);
        Write("child.uno" , "wait_gate" , "return 'finished'");
        Host host = Main(
            "r = interpret 'child.uno'" ,
            "r.run" ,
            "out r.running" ,
            "try" ,
            "r.run" ,
            "catch e" ,
            "out 'already'" ,
            "tried" ,
            "open_gate" ,
            "r.await" ,
            "out r.running" ,
            "out r.return" ,
            "r.run" ,
            "r.await" ,
            "out r.return");
        host.Runtime.AddFunction("wait_gate" , _ => {
            if (!gate.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException();
            return null;
        });
        host.Runtime.AddFunction("open_gate" , _ => {
            gate.Set();
            return null;
        });
        host.Run();
        Assert.Equal(new object?[] { true , "already" , false , "finished" , "finished" } , host.Outputs());
    }

    [Fact]
    public void Interpret_Error_IsTheMessageThatReachedTheInterpreter()
    {
        Write("throws.uno" , "throw 'custom failure'");
        Write("fails.uno" , "x = undefined_name");
        Write("grammar.uno" , "if true");
        Write("exits.uno" , "func f" , "runtime.exit 'exit value'" , "endfunc" , "f" , "return 'no'");
        Host host = Main(
            "for name (array 'throws.uno' 'fails.uno' 'grammar.uno' 'exits.uno')" ,
            "r = interpret name" ,
            "r.run" ,
            "r.await" ,
            "out r.error" ,
            "out r.return" ,
            "end");
        host.Run();
        var output = host.Outputs();
        Assert.Equal("custom failure" , output[0]);
        Assert.Null(output[1]);
        Assert.Contains("undefined_name" , Assert.IsType<string>(output[2]));
        Assert.Null(output[3]);
        Assert.StartsWith("문법 오류" , Assert.IsType<string>(output[4]));
        Assert.Null(output[5]);
        //runtime.exit는 오류가 아님
        Assert.Null(output[6]);
        Assert.Equal("exit value" , output[7]);
    }

    [Fact]
    public void Interpret_ReturnValue_IsCopiedForTheReader()
    {
        Write("child.uno" , "data = list 1 2 3" , "return data");
        Host host = Main(
            "r = interpret 'child.uno'" ,
            "r.run" ,
            "r.await" ,
            "a = r.return" ,
            "list.push a 4" ,
            "out (length a)" ,
            "out (length r.return)");
        host.Run();
        Assert.Equal(new object?[] { 4L , 3L } , host.Outputs());
    }

    [Fact]
    public void Interpret_StructFromChild_MethodsRunInTheChild()
    {
        Write("child.uno" ,
            "base = 100" ,
            "struct counter" ,
            "param n" ,
            "func next" ,
            "n += 1" ,
            "return n + base" ,
            "endfunc" ,
            "func +" ,
            "param other" ,
            "return counter (n + other)" ,
            "endfunc" ,
            "endstruct" ,
            "return counter 1");
        Host host = Main(
            "r = interpret 'child.uno'" ,
            "r.run" ,
            "r.await" ,
            "c = r.return" ,
            "out (c.next)" ,
            "out (c.next)" ,
            "out c.n" ,
            "d = c + 10" ,
            "out d.n" ,
            "out (string c)");
        host.Run();
        Assert.Equal(new object?[] { 102L , 103L , 3L , 13L , "counter { n = 3 }" } , host.Outputs());
    }

    [Fact]
    public void Interpret_Handle_FieldsAndList()
    {
        Write("child.uno" , "return 1");
        Host host = Main(
            "a = interpret 'child.uno'" ,
            "b = interpret 'child.uno'" ,
            "all = runtime.interpreters" ,
            "out (length all)" ,
            "first = all 0" ,
            "out first.running" ,
            "out (first.id < a.id && a.id < b.id)" ,
            "out (equal a.file b.file)" ,
            "copy = a" ,
            "out (copy == a)" ,
            "out (a == b)" ,
            "out (string.startswith (string a) 'interpret { id = ')" ,
            "try" ,
            "a.running = true" ,
            "catch e" ,
            "out e" ,
            "tried" ,
            "try" ,
            "first.run" ,
            "catch e" ,
            "out 'host interpreter'" ,
            "tried" ,
            "try" ,
            "first.await" ,
            "catch e" ,
            "out 'self'" ,
            "tried");
        host.Run();
        Assert.Equal(new object?[] { 3L , true , true , true , true , false , true , "'running'은/는 읽기 전용이므로 값을 대입할수 없습니다." , "host interpreter" , "self" } , host.Outputs());
        Assert.Equal(Path.Combine(root , "child.uno") , host.Runtime.Interpreters.Last().ScriptPath);
    }

    [Fact]
    public void Interpret_MutualAwait_IsAnError()
    {
        //자식이 부모를 기다리는 동안 부모가 자식을 기다리면 서로 기다리게 됨
        using ManualResetEventSlim child_waiting = new(false);
        Write("child.uno" ,
            "parent = runtime.interpreters 0" ,
            "signal" ,
            "parent.await" ,
            "return 'parent finished'");
        Host host = Main(
            "r = interpret 'child.uno'" ,
            "r.run" ,
            "wait_child" ,
            "try" ,
            "r.await" ,
            "catch e" ,
            "out e" ,
            "tried" ,
            "return 'parent'");
        host.Runtime.AddFunction("signal" , _ => {
            child_waiting.Set();
            return null;
        });
        host.Runtime.AddFunction("wait_child" , _ => {
            child_waiting.Wait(TimeSpan.FromSeconds(10));
            //자식이 parent.await에 들어갈 때까지
            Thread.Sleep(100);
            return null;
        });
        Assert.Equal("parent" , host.Run());
        Assert.Equal(new object?[] { "서로 끝나기를 기다리게 되므로 기다릴수 없습니다." } , host.Outputs());
        //부모가 끝났으므로 자식도 끝남
        Interpreter child = host.Runtime.Interpreters.Last();
        Assert.NotSame(host.Interpreter , child);
        host.Interpreter.ExecuteLine("probe = runtime.interpreters 1");
        Assert.True(SpinWait.SpinUntil(() => host.Interpreter.ExecuteLine("probe.running") is false , TimeSpan.FromSeconds(10)));
        Assert.Equal("parent finished" , host.Interpreter.ExecuteLine("probe.return"));
    }

    [Fact]
    public void Interpret_ChildInheritsSettingsAndCancellation()
    {
        Write("limits.uno" , "return (list runtime.memorylimit)");
        Write("forever.uno" , "while true" , "end");
        Host host = Main(
            "r = interpret 'limits.uno'" ,
            "r.run" ,
            "r.await" ,
            "out (r.return 0)" ,
            "f = interpret 'forever.uno'" ,
            "f.run" ,
            "ttl 0.2" ,
            "f.await" ,
            "endttl" ,
            "out f.running" ,
            "cancel_all" ,
            "f.await");
        host.Interpreter.MemoryLimit = 50L << 20;
        using CancellationTokenSource cancel = new();
        host.Interpreter.CancellationToken = cancel.Token;
        host.Runtime.AddFunction("cancel_all" , _ => {
            cancel.Cancel();
            return null;
        });
        //부모도 취소되어 마지막 await에서 멈춤
        Assert.ThrowsAny<OperationCanceledException>(() => host.Run());
        Assert.Equal(new object?[] { 50L << 20 , true } , host.Outputs());
        //자식도 취소되어 끝남
        Interpreter child = host.Runtime.Interpreters.Last();
        host.Interpreter.CancellationToken = default;
        host.Interpreter.ExecuteLine("probe = runtime.interpreters 2");
        Assert.True(SpinWait.SpinUntil(() => host.Interpreter.ExecuteLine("probe.running") is false , TimeSpan.FromSeconds(10)));
        Assert.Equal("실행이 취소되었습니다." , host.Interpreter.ExecuteLine("probe.error"));
        Assert.Equal(Path.Combine(root , "forever.uno") , child.ScriptPath);
    }

    [Fact]
    public void Interpret_MissingFileOrBadArguments_AreCatchable()
    {
        Host host = Main(
            "try" ,
            "r = interpret 'nope.uno'" ,
            "catch e" ,
            "out (string.contains e 'nope.uno')" ,
            "tried" ,
            "try" ,
            "r = interpret" ,
            "catch e" ,
            "out 'bad'" ,
            "tried");
        host.Run();
        Assert.Equal(new object?[] { true , "bad" } , host.Outputs());
    }

    [Fact]
    public void Interpret_ManyChildren_RunConcurrently()
    {
        Write("child.uno" , "s = 0" , "for i (list.range 0 1000)" , "s += i" , "end" , "return s");
        Host host = Main(
            "children = list" ,
            "repeat 8" ,
            "r = interpret 'child.uno'" ,
            "r.run" ,
            "list.push children r" ,
            "end" ,
            "total = 0" ,
            "for c children" ,
            "c.await" ,
            "total += c.return" ,
            "end" ,
            "return total");
        Assert.Equal(8L * 499500 , host.Run());
    }

    //─────────── 인터프리터를 다른 스레드에서 동시에 실행 ───────────

    [Fact]
    public void Interpreter_UsedFromTwoThreads_IsAnError()
    {
        using ManualResetEventSlim inside = new(false), release = new(false);
        Runtime runtime = new();
        runtime.AddFunction("hold" , _ => {
            inside.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            return null;
        });
        Interpreter interpreter = runtime.Create(new[] { "hold" , "return 1" });
        Task<object?> task = Task.Run(() => interpreter.Run());
        Assert.True(inside.Wait(TimeSpan.FromSeconds(10)));
        var error = Assert.Throws<JyunoException>(() => interpreter.ExecuteLine("(add 1 2)"));
        Assert.Contains("다른 스레드" , error.Message);
        Assert.Throws<JyunoException>(() => interpreter.Run());
        release.Set();
        Assert.Equal(1L , task.GetAwaiter().GetResult());
        //끝난 뒤에는 이 스레드에서 실행할수 있음
        Assert.Equal(3L , interpreter.ExecuteLine("(add 1 2)"));
        Assert.Equal(1L , interpreter.Run());
    }

    //─────────── Native JS 제약 ───────────

    static IReadOnlyList<GrammarError> CheckNativeJs(params string[] lines)
        => ScriptAnalysis.Analyze(lines).CheckNativeJs(NewRuntime(JyunoCommandSetup.Default , JyunoCommandSetup.Runtime).GetGlobals());

    [Fact]
    public void Analysis_HeaderLoads()
    {
        var analysis = ScriptAnalysis.Analyze(new[] { "// 머리말" , "runtime.load 'a.uno'" , "" , "runtime.load \"dir/b.uno\"" , "x = 1" , "runtime.load 'c.uno'" });
        Assert.Equal(new[] { new ScriptLoad(1 , "a.uno") , new ScriptLoad(3 , "dir/b.uno") } , analysis.HeaderLoads);
        Assert.Empty(ScriptAnalysis.Analyze(new[] { "x = 1" , "runtime.load 'a.uno'" }).HeaderLoads);
        Assert.Empty(ScriptAnalysis.Analyze(new[] { "runtime.load name" }).HeaderLoads);
    }

    [Fact]
    public void NativeJs_AllowsOnlyHeaderLoadsWithStringConstants()
    {
        Assert.Empty(CheckNativeJs("runtime.load 'a.uno'" , "// 주석" , "runtime.load 'b.uno'" , "x = 1" , "runtime.exit x" , "y = runtime.memorylimit"));

        Assert.Equal(new[] { 1 } , CheckNativeJs("x = 1" , "runtime.load 'a.uno'").Select(o => o.Line));
        Assert.Equal(new[] { 0 } , CheckNativeJs("name = 'a.uno'" , "runtime.load name").Select(o => o.Line - 1));
        Assert.Equal(new[] { 0 } , CheckNativeJs("x = runtime.load 'a.uno'").Select(o => o.Line));
        Assert.Equal(new[] { 0 } , CheckNativeJs("runtime.load ('a.uno')").Select(o => o.Line));
        Assert.Equal(new[] { 1 } , CheckNativeJs("func f" , "runtime.load 'a.uno'" , "endfunc").Select(o => o.Line));
        Assert.Contains("맨 위" , CheckNativeJs("x = 1" , "runtime.load 'a.uno'")[0].Message);

        var errors = CheckNativeJs("r = interpret 'a.uno'" , "x = runtime.interpreters" , "out (length runtime.interpreters)");
        Assert.Equal(new[] { 0 , 1 , 2 } , errors.Select(o => o.Line));
        Assert.All(errors , o => Assert.Contains("다른 인터프리터" , o.Message));

        //런타임 명령어가 없는 전역 이름으로 검사하면 프로그램이 추가한 이름일수 있으므로 제약이 없음
        Assert.Empty(ScriptAnalysis.Analyze(new[] { "x = 1" , "runtime.load name" , "interpret 'x'" }).CheckNativeJs(new Runtime().GetGlobals()));
    }
}
