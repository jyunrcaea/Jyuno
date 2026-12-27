#pragma warning disable JYUNO002 // 어림 크기 계산(Memory)을 직접 확인
using Jyuno.Execution;

namespace Jyuno.Tests;

/// <summary>메모리 한도 (Runtime.MemoryLimit): 실행 한 번이 만든 값의 어림 크기 합계</summary>
public class MemoryLimitTests
{
    static Action<Runtime> limit(long bytes) => rt => rt.MemoryLimit = bytes;

    const string message = "메모리 한도를 넘었습니다. (한도 100000바이트)";

    [Fact]
    public void OffByDefault()
    {
        var rt = new Runtime();
        Assert.Equal(0 , rt.MemoryLimit);
        var s = J.NewRuntime().Compile("using Jyuno\nList<string> l = List.New\nrepeat 100000 { l.Add \"abc\" + l.Count }\nreturn l.Count");
        Assert.Equal(100000 , s.Run());
        Assert.Equal(0 , s.MemoryUsed);
    }

    [Theory]
    // 문자열 이어붙이기
    [InlineData("s = \"\"\nrepeat 10000 { s = s + \"x\" }\nreturn s.Length")]
    // List.Add
    [InlineData("List<long> l = []\nrepeat 100000 { l.Add 1 }\nreturn l.Count")]
    // 라이브러리 함수가 만드는 배열
    [InlineData("int[] a = Array.New 100000\nreturn a.Length")]
    [InlineData("return (\"ab\".Repeat 100000).Length")]
    // 리스트 식
    [InlineData("n = 0\nrepeat 10000 { int[] a = [1, 2, 3, 4, 5, 6, 7, 8]\nn += a.Length }\nreturn n")]
    // 객체
    [InlineData("class P { x =>\n    int X = x\n}\nn = 0\nrepeat 10000 { p = P 1\nn += p.X }\nreturn n")]
    // 컬렉션
    [InlineData("Dictionary<int, string> d = Dictionary.New\nfor i in Array.Range 10000 { d[i] = \"v\" }\nreturn d.Count")]
    [InlineData("HashSet<long> s = HashSet.New\nfor i in Array.Range 10000 { s.Add i }\nreturn s.Count")]
    [InlineData("Queue<long> q = Queue.New\nrepeat 20000 { q.Enqueue 1 }\nreturn q.Count")]
    [InlineData("b = StringBuilder.New\nrepeat 60000 { b.Append \"x\" }\nreturn b.Length")]
    public void ThrowsInEveryMode(string body)
    {
        var e = J.Throws<JyunoLimitException>("using Jyuno\n" + body , limit(100000));
        Assert.Equal(message , e.Message);
    }

    [Fact]
    public void CannotBeCaught()
    {
        J.Throws<JyunoLimitException>("using Jyuno\ntry { s = \"x\".Repeat 1000000 } catch e { }\nreturn 1" , limit(100000));
    }

    [Fact]
    public void SmallProgramsRun()
    {
        J.Prints("100\nab\n" , "using Jyuno\nList<int> l = List.New\nfor i in Array.Range 100 { l.Add i }\nConsole.WriteLine l.Count\nConsole.WriteLine \"a\" + \"b\"" , limit(100000));
    }

    [Fact]
    public void HostCallsOutsideRunAreNotCounted()
    {
        // GetFunction으로 받은 함수를 Run 밖에서 부르면 실행 문맥이 없어서 세지 않음 (마지막 Run의 합계도 그대로)
        var rt = J.NewRuntime();
        rt.MemoryLimit = 1 << 20;
        var script = rt.Compile("using Jyuno\nstring Make { int n => \"ab\".Repeat n }\nx = Make 10\nreturn 0");
        script.Run();
        long used = script.MemoryUsed;
        Assert.True(used > 0);
        var make = script.GetFunction<Func<int , string>>("Make");
        Assert.Equal(200 , make(100).Length);
        Assert.Equal(used , script.MemoryUsed);
    }

    [Fact]
    public void ActiveOnlyWhileAContextIsMetered()
    {
        // 한도를 켠 실행 뒤에 같은 런타임으로 한도 없이 실행하면 라이브러리의 세는 길을 끔
        var rt = J.NewRuntime();
        rt.MemoryLimit = 1 << 20;
        var script = rt.Compile("using Jyuno\nreturn 1");
        script.Run();
        rt.MemoryLimit = 0;
        script.Run();
        Assert.Equal(0 , script.MemoryUsed);
    }

    [Fact]
    public void ResetsEveryRun()
    {
        var rt = J.NewRuntime();
        rt.MemoryLimit = 100000;
        var s = rt.Compile("using Jyuno\nreturn (\"ab\".Repeat 20000).Length");
        // 한 번에 약 80000바이트: 실행마다 처음부터 셈
        for (int i = 0 ; i < 3 ; i++)
            Assert.Equal(40000 , s.Run());
        Assert.InRange(s.MemoryUsed , 80000 , 100000);
    }

    [Fact]
    public void CountsAreTheSameEverywhere()
    {
        const string code = """
            using Jyuno
            class P { x =>
                int X = x
                string Name = "p" + x
            }
            struct V { double x =>
                X = x
            }
            List<P> ps = []
            for i in Array.Range 50 { ps.Add (P i) }
            vs = [V 1.0, V 2.0]
            Dictionary<string, int> d = Dictionary.New
            for p in ps { d[p.Name] = p.X }
            words = "a,b,c,d".Split ","
            b = StringBuilder.New
            for w in words { b.Append w }
            HashSet<int> s = HashSet.New
            s.Add 1
            s.Add 2
            t = b.ToString
            text = t + ps.Count
            return text
            """;
        var rt = J.NewRuntime();
        rt.MemoryLimit = 1 << 30;
        var interpreted = rt.Compile(code , null , ExecutionMode.Interpret);
        Assert.Equal("abcd50" , interpreted.Run());
        var jit = rt.Compile(code , null , ExecutionMode.Jit);
        jit.Run();
        Assert.True(interpreted.MemoryUsed > 5000);
        Assert.Equal(interpreted.MemoryUsed , jit.MemoryUsed);
        if (J.RunJs(code , r => r.MemoryLimit = 1 << 30) is { } js)
        {
            Assert.Equal("ok" , js.Status);
            Assert.Equal(interpreted.MemoryUsed , js.Memory);
        }
    }

    [Fact]
    public void ThreadsShareTheLimit()
    {
        var e = J.Throws<JyunoLimitException>("""
            using Jyuno
            Action work = {
                List<long> l = List.New
                repeat 5000 { l.Add 1 }
            }
            t1 = Thread :work
            t2 = Thread :work
            t3 = Thread :work
            t1.Run
            t2.Run
            t3.Run
            t1.Join
            t2.Join
            t3.Join
            return 1
            """ , rt => { rt.MemoryLimit = 100000; rt.AddLibrary(JyunoLibrary.Thread); });
        Assert.Equal(message , e.Message);
    }

    /// <summary>finally가 값을 또 만들어서 한도가 소용없어지지 않게 (호출 깊이의 한도와 같음). 메인이 알려주길 기다리던 스레드도 끝남</summary>
    [Fact]
    public void FinallyIsSkipped()
    {
        const string code = """
            using Jyuno
            List<string> all
            try { while true { all.Add (String.Repeat "a" 1000) } } catch { Console.WriteLine "catch" } finally { Console.WriteLine "finally" }
            """;
        void check(Func<Runtime , object?> run , Runtime rt)
        {
            var output = new StringWriter();
            rt.Out = output;
            rt.MemoryLimit = 100000;
            Assert.Equal(message , Assert.Throws<JyunoLimitException>(() => run(rt)).Message);
            Assert.Equal("" , output.ToString());
        }
        foreach (var mode in J.Modes)
            check(rt => rt.Run(code , mode) , J.NewRuntime());
        check(rt => AotCompiler.Run(rt , code) , J.NewRuntime());
        if (J.RunJs(code , limit(100000)) is { } js)
            Assert.Equal(("limit", "") , (js.Status, js.Output));
        J.Throws<JyunoLimitException>("""
            using Jyuno
            go = false
            t = Thread { while !go { Wait 5 } }
            t.Run
            List<string> all
            try { while true { all.Add (String.Repeat "a" 1000) } } finally { go = true }
            """ , rt => { rt.MemoryLimit = 100000; rt.AddLibrary(JyunoLibrary.Thread); });
    }

    [Fact]
    public void JsCanOverrideTheLimit()
    {
        if (J.RunJs("using Jyuno\nreturn (\"ab\".Repeat 100000).Length" , limit(100000)) is { } js)
            Assert.Equal("limit" , js.Status);
    }

    [Fact]
    public void SizesFollowDotNetLayout()
    {
        Assert.Equal(24 , Memory.StringBytes(0));
        Assert.Equal(32 , Memory.StringBytes(5));
        Assert.Equal(4 , Memory.ElementSize(typeof(int)));
        Assert.Equal(8 , Memory.ElementSize(typeof(string)));
        Assert.Equal(16 , Memory.ElementSize(typeof(long?)));
        Assert.Equal(16 , Memory.ElementSize(typeof((int, string))));
        Assert.True(Memory.ShapeOf(typeof(List<int>) , out int shape , out long unit));
        Assert.Equal((Memory.List, 4L) , (shape, unit));
        Assert.Equal(32 + 24 + 400 , Memory.SizeOf(Memory.List , 100 , 4));
    }
}

/// <summary>프로세스 전체가 함께 보는 표시를 확인하므로 다른 테스트와 함께 돌지 않음</summary>
[CollectionDefinition("프로세스 전체의 상태" , DisableParallelization = true)]
public class ProcessStateCollection { }

[Collection("프로세스 전체의 상태")]
public class MemoryMeteringTests
{
    static readonly System.Reflection.FieldInfo counter = typeof(Memory).GetField("metered" , System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
    static int metered => (int)counter.GetValue(null)!;

    static Runtime limited(Action<Runtime>? setup = null)
    {
        var rt = J.NewRuntime();
        rt.MemoryLimit = 1 << 20;
        setup?.Invoke(rt);
        return rt;
    }

    [Fact]
    public void OffWhenNothingIsRunning()
    {
        Assert.Equal(0 , metered);
        const string code = "using Jyuno\nconstexpr string Twice { string s => return s + s }\nconst x = Twice \"ab\"\nSeen\nreturn x.Repeat 3";
        int during = 0;
        Action<Runtime> see = rt => rt.AddFunction("Seen" , () => { during = metered; });
        // 컴파일할 때의 계산(constexpr)만 하고 실행하지 않아도, 오류로 끝나도 다시 꺼짐
        limited(see).Compile(code);
        Assert.Equal(0 , metered);
        Assert.Throws<JyunoCompileException>(() => limited().Compile("constexpr string F { string s =>\n repeat 30 { s = s + s }\n return s\n}\nconst x = F \"ab\""));
        Assert.Equal(0 , metered);
        foreach (var mode in J.Modes)
        {
            limited(see).Compile(code , null , mode).Run();
            Assert.Equal((1, 0) , (during, metered));
            Assert.Throws<JyunoLimitException>(() => limited().Compile("using Jyuno\nn = 10000000\nreturn \"ab\".Repeat n" , null , mode).Run());
            Assert.Equal(0 , metered);
        }
        during = 0;
        AotCompiler.Run(limited(see) , code , null);
        Assert.Equal((1, 0) , (during, metered));
        var repl = limited().CreateRepl();
        repl.Execute("using Jyuno\nx = \"ab\".Repeat 10");
        Assert.Equal(0 , metered);
    }
}
