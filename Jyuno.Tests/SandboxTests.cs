using System.Diagnostics;
using Jyuno;
using Xunit;

namespace Jyuno.Tests;

/// <summary>실행 시간의 한도(Runtime.TimeLimit)와 미리 정한 설정(Runtime.CreateSandboxed)</summary>
public class SandboxTests
{
    static Action<Runtime> limit(int ms , bool threads = false) => rt => {
        rt.TimeLimit = TimeSpan.FromMilliseconds(ms);
        if (threads)
            rt.AddLibrary(JyunoLibrary.Thread);
    };

    static void timesOut(Action run)
    {
        var watch = Stopwatch.StartNew();
        var e = Assert.Throws<JyunoLimitException>(run);
        Assert.Equal(JyunoErrorCode.Time , e.Code);
        Assert.Equal("실행 시간이 한도(0.05초)를 넘었습니다." , e.Message);
        Assert.True(watch.ElapsedMilliseconds < 4000 , $"{watch.ElapsedMilliseconds}ms");
    }

    public static TheoryData<string , ExecutionMode> Endless()
    {
        var data = new TheoryData<string , ExecutionMode>();
        foreach (var mode in J.Modes)
        {
            data.Add("int x = 0\nwhile true { x = 1 }" , mode);
            data.Add("int x = 0\ntry { while true { x = 1 } } catch e { return 1 }\nreturn 2" , mode);
            data.Add("int x = 0\ntry { while true { x = 1 } } finally { while true { x = 2 } }" , mode);
            data.Add("int F { int n => return n < 2 ? n : (F (n - 1)) + (F (n - 2)) }\nreturn F 90" , mode);
            data.Add("using Jyuno\nWait 1000000" , mode);
            data.Add("ttl 1000 { while true { } }" , mode);
            data.Add("using Jyuno\nint x = 0\nt = Thread { while true { x = 1 } }\nt.Run\nt.Join" , mode);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Endless))]
    public void EndlessScriptsStop(string code , ExecutionMode mode)
    {
        var rt = J.NewRuntime();
        limit(50 , threads: true)(rt);
        var s = rt.Compile(code , mode: mode);
        timesOut(() => s.Run());
        // 실행할 때마다 처음부터 셈
        timesOut(() => s.Run());
    }

    [Fact]
    public void NativeCodeStopsToo() =>
        timesOut(() => J.RunAot("int x = 0\nwhile true { x = 1 }" , limit(50)));

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void TheLineIsWhereItStopped(ExecutionMode mode)
    {
        var rt = J.NewRuntime();
        limit(50)(rt);
        var e = Assert.Throws<JyunoLimitException>(() => rt.Compile("int x = 0\n\nwhile true {\n    x = 1\n}" , mode: mode).Run());
        Assert.InRange(e.Line , 3 , 4);
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void TheCallersTokenStillCancels(ExecutionMode mode)
    {
        var rt = J.NewRuntime();
        rt.TimeLimit = TimeSpan.FromMinutes(1);
        var s = rt.Compile("int n = 0\nvoid F { => while true { n += 1 } }\nint G { => return n }\nwhile n == 0 { }" , mode: mode);
        using (var stop = new CancellationTokenSource(50))
            Assert.ThrowsAny<OperationCanceledException>(() => s.Run(stop.Token));
        rt.TimeLimit = TimeSpan.FromMilliseconds(50);
        timesOut(() => s.Call(s.GetFunction<Action>("F")));
        using (var stop = new CancellationTokenSource())
            timesOut(() => s.Call(s.GetFunction<Action>("F") , stop.Token));
        Assert.True(s.Call(s.GetFunction<Func<int>>("G")) > 0);
        // 끄면 제한 없음
        rt.TimeLimit = null;
        Assert.True(s.Call(s.GetFunction<Func<int>>("G")) > 0);
    }

    /// <summary>오래 걸리는 호스트 함수는 첫 매개변수 ExecContext의 토큰으로 스스로 멈춤</summary>
    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void HostFunctionsCanWatchTheToken(ExecutionMode mode)
    {
        var rt = new Runtime().AddLibrary(JyunoLibrary.Default)
            .AddFunction("Host.Sleep" , (ExecContext ctx) => { ctx.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(30)); ctx.Token.ThrowIfCancellationRequested(); });
        rt.TimeLimit = TimeSpan.FromMilliseconds(50);
        var s = rt.Compile("try { Host.Sleep } catch e { Jyuno.Console.WriteLine \"잡음\" }" , mode: mode);
        timesOut(() => s.Run());
        rt.TimeLimit = null;
        using var stop = new CancellationTokenSource(50);
        Assert.Throws<OperationCanceledException>(() => s.Run(stop.Token));
    }

    [Fact]
    public void ShowWritesLikeTheConsole()
    {
        Assert.Equal("null" , Runtime.Show(null));
        Assert.Equal("true" , Runtime.Show(true));
        Assert.Equal("1.5" , Runtime.Show(1.5));
        Assert.Equal("Point { X = 1, Name = a }" , Runtime.Show(new Runtime().Run("struct Point { int X = 1\n string Name = \"a\" }\nreturn Point!")));
    }

    [Fact]
    public void TheLimitMustBePositive()
    {
        var rt = new Runtime();
        Assert.Null(rt.TimeLimit);
        Assert.Throws<ArgumentOutOfRangeException>(() => rt.TimeLimit = TimeSpan.Zero);
        Assert.Throws<ArgumentOutOfRangeException>(() => rt.TimeLimit = TimeSpan.FromSeconds(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => rt.TimeLimit = TimeSpan.MaxValue);
        Assert.Null(rt.TimeLimit);
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void SandboxHasLimits(ExecutionMode mode)
    {
        var rt = Runtime.CreateSandboxed().AddLibrary(JyunoLibrary.Default);
        Assert.Equal(64L << 20 , rt.MemoryLimit);
        Assert.Equal(TimeSpan.FromSeconds(5) , rt.TimeLimit);
        var output = new StringWriter();
        rt.Out = output;
        // 표준 입력을 기다리지 않음
        rt.Compile("using Jyuno\nline = Console.ReadLine\nConsole.WriteLine (line == null)\nConsole.WriteLine \"안녕\"" , mode: mode).Run();
        Assert.Equal("true\n안녕\n" , output.ToString().Replace("\r\n" , "\n"));
        Assert.Equal(JyunoErrorCode.Memory , Assert.Throws<JyunoLimitException>(() =>
            rt.Compile("string s = \"abcdefgh\"\nwhile true { s = s + s }" , mode: mode).Run()).Code);
        Assert.Equal(JyunoErrorCode.CallDepth , Assert.Throws<JyunoLimitException>(() =>
            rt.Compile("void F { int n => F (n + 1) }\nF 0" , mode: mode).Run()).Code);
        Assert.Equal(JyunoErrorCode.ImportFailed , Assert.Throws<JyunoCompileException>(() => rt.Compile("import \"a.uno\"" , mode: mode)).Code);
        rt.TimeLimit = TimeSpan.FromMilliseconds(50);
        timesOut(() => rt.Compile("while true { }" , mode: mode).Run());
    }
}
