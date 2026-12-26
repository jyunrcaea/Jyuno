using System.Diagnostics;

namespace Jyuno.Tests;

public class ThreadTests
{
    static void threads(Runtime rt) => rt.AddLibrary(JyunoLibrary.Thread);

    [Fact]
    public void UsersExamplePrintsOnlyHello()
    {
        var watch = Stopwatch.StartNew();
        var output = J.Output("""
            using Jyuno
            t = Jyuno.Thread {
                Console.Write "Hello,"
                yield {
                    Jyuno.Wait 1000
                    Console.Write " World"
                }
            }
            t.Run
            t.Pause
            """ , threads);
        Assert.Equal("Hello," , output);
        // 두 방식을 합쳐도 1초씩 기다리지 않음 (멈춘 스레드는 메인이 끝날 때 중지되고, Wait도 중지에 깸)
        Assert.True(watch.ElapsedMilliseconds < 1500 , $"{watch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void JoinRunsToTheEnd()
    {
        J.Prints("Hello, World Finished" , """
            using Jyuno
            t = Thread {
                Console.Write "Hello,"
                yield {
                    Wait 20
                    Console.Write " World"
                }
            }
            t.Run
            t.Join
            Console.Write " " + t.State
            """ , threads);
    }

    [Fact]
    public void PauseAndResume()
    {
        // 시간을 재지 않음: 스레드가 멈춘 것을 확인한 다음에 go를 켜므로, 멈춰 있지 않으면 x가 Paused보다 먼저 나옴
        var output = J.Output("""
            using Jyuno
            started = false
            go = false
            t = Thread {
                yield {
                    repeat 5 {
                        Console.Write "x"
                        started = true
                        while !go { Wait 1 }
                    }
                }
            }
            t.Run
            while !started { Wait 1 }
            t.Pause
            while t.State != "Paused" { Wait 1 }
            go = true
            Wait 50
            Console.Write t.State
            t.Resume
            t.Join
            Console.Write t.State
            """ , threads);
        Assert.Equal("xPausedxxxxFinished" , output);
    }

    [Fact]
    public void StatesAndIsAlive()
    {
        J.Prints("Created false Running true Finished false" , """
            using Jyuno
            go = false
            t = Thread {
                yield {
                    while !go { Wait 5 }
                }
            }
            Console.Write t.State + " " + t.IsAlive
            t.Run
            Console.Write " " + t.State + " " + t.IsAlive
            go = true
            t.Join
            Console.Write " " + t.State + " " + t.IsAlive
            """ , threads);
    }

    [Fact]
    public void JoinWithTimeout()
    {
        J.Prints("false true" , """
            using Jyuno
            t = Thread { Wait 200 }
            t.Run
            Console.Write (t.Join 10)
            Console.Write " "
            Console.Write (t.Join 5000)
            """ , threads);
    }

    [Fact]
    public void LockMakesUpdatesAtomic()
    {
        J.Prints("40000\n" , """
            using Jyuno
            count = 0
            void Work {
                repeat 20000 {
                    lock { count += 1 }
                }
            }
            a = Thread { Work }
            b = Thread { Work }
            a.Run
            b.Run
            a.Join
            b.Join
            Console.WriteLine count
            """ , threads);
    }

    [Fact]
    public void LockOnValue()
    {
        J.Prints("20000\n" , """
            using Jyuno
            xs = [0]
            void Work { List<long> list =>
                repeat 10000 {
                    lock list { list[0] += 1 }
                }
            }
            a = Thread { Work xs }
            b = Thread { Work xs }
            a.Run
            b.Run
            a.Join
            b.Join
            Console.WriteLine xs[0]
            """ , threads);
    }

    [Fact]
    public void YieldAndLockWithoutThreads()
    {
        // 스레드 라이브러리가 없어도 키워드는 있고, 아무 일도 하지 않음
        J.Prints("abc" , """
            using Jyuno
            yield { Console.Write "a" }
            lock { Console.Write "b" }
            s = "x"
            lock s { Console.Write "c" }
            """);
    }

    [Fact]
    public void LockOnNullIsError()
    {
        var e = J.Throws<JyunoException>("""
            List<long>? xs = null
            lock xs { }
            """);
        Assert.Contains("null" , e.Message);
    }

    [Fact]
    public void StopOutsideYieldWaitsForYield()
    {
        J.Prints("A" , """
            using Jyuno
            t = Thread {
                Wait 50
                Console.Write "A"
                yield { Console.Write "B" }
                Console.Write "C"
            }
            t.Run
            t.Stop
            t.Join
            """ , threads);
    }

    [Fact]
    public void StopRunsFinallyAndReachesCallees()
    {
        J.Prints("cleanup Stopped" , """
            using Jyuno
            void Spin {
                while true { }
            }
            t = Thread {
                yield {
                    try { Spin } finally { Console.Write "cleanup" }
                }
            }
            t.Run
            Wait 30
            t.Stop
            t.Join
            Console.Write " " + t.State
            """ , threads);
    }

    [Fact]
    public void StopIsNotCaught()
    {
        J.Prints("Stopped" , """
            using Jyuno
            t = Thread {
                yield {
                    try { Wait 5000 } catch e { Console.Write "caught" }
                }
            }
            t.Run
            Wait 20
            t.Stop
            t.Join
            Console.Write t.State
            """ , threads);
    }

    [Fact]
    public void NoPauseInsideLock()
    {
        // lock 안에서는 요청을 미루고, lock이 끝난 뒤의 확인 지점에서 멈춤
        J.Prints("12" , """
            using Jyuno
            t = Thread {
                yield {
                    lock {
                        Wait 50
                        Console.Write "1"
                        Wait 50
                        Console.Write "2"
                    }
                    Console.Write "3"
                }
            }
            t.Run
            Wait 20
            t.Pause
            Wait 200
            """ , threads);
    }

    [Fact]
    public void TtlEndsWaitingForLock()
    {
        // 다른 스레드가 오래 잡은 잠금을 기다리는 동안에도 ttl의 시간이 지나면 빠져나감
        J.Prints("timeout released" , """
            using Jyuno
            o = [1]
            taken = false
            t = Thread {
                lock o {
                    taken = true
                    Wait 600
                    Console.Write "released"
                }
            }
            t.Run
            while !taken { Wait 5 }
            ttl 0.1 {
                lock o { Console.Write "got " }
            }
            Console.Write "timeout "
            t.Join
            """ , threads);
    }

    [Fact]
    public void ThreadErrorComesOutOfJoin()
    {
        J.Prints("0으로 나눌수 없습니다. 4" , """
            using Jyuno
            t = Thread {
                x = 0
                y = 1 / x
            }
            t.Run
            try {
                t.Join
            } catch e {
                Console.Write e.Message + " " + e.Line
            }
            """ , threads);
    }

    [Fact]
    public void HostExceptionInThreadIsNotCaughtAtJoin()
    {
        // 메인처럼 Join한 곳에서도 호스트 함수의 예외는 스크립트의 catch가 잡지 못하고, 호스트는 원래 예외를 받음
        void setup(Runtime rt)
        {
            threads(rt);
            rt.AddFunction("Boom" , new Action(() => throw new InvalidOperationException("host")));
        }
        var e = J.Throws<InvalidOperationException>("""
            using Jyuno
            t = Thread { Boom }
            t.Run
            try {
                t.Join
            } catch e {
                Console.Write "caught"
            }
            """ , setup);
        Assert.Equal("host" , e.Message);
    }

    [Fact]
    public void UnjoinedThreadErrorComesOutOfRun()
    {
        var e = J.Throws<JyunoException>("""
            using Jyuno
            t = Thread {
                x = 0
                y = 1 / x
            }
            t.Run
            Wait 50
            Console.Write "main done"
            """ , threads);
        Assert.Equal("0으로 나눌수 없습니다." , e.Message);
        Assert.Equal(4 , e.Line);
    }

    [Fact]
    public void MainErrorWinsOverThreadError()
    {
        var e = J.Throws<JyunoThrownException>("""
            using Jyuno
            t = Thread { throw "thread" }
            t.Run
            Wait 50
            throw "main"
            """ , threads);
        Assert.Equal("main" , e.Value);
    }

    [Fact]
    public void RunTwiceIsError()
    {
        var e = J.Throws<JyunoException>("""
            using Jyuno
            t = Thread { }
            t.Run
            t.Run
            """ , threads);
        Assert.Contains("이미" , e.Message);
    }

    [Fact]
    public void ThreadCannotJoinItself()
    {
        J.Prints("스레드가 자기 자신을 기다릴수 없습니다." , """
            using Jyuno
            t = Thread { }
            t = Thread {
                try { t.Join } catch e { Console.Write e.Message }
            }
            t.Run
            t.Join
            """ , threads);
    }

    [Fact]
    public void MaxThreads()
    {
        void limit(Runtime rt)
        {
            threads(rt);
            rt.MaxThreads = 2;
        }
        var e = J.Throws<JyunoLimitException>("""
            using Jyuno
            go = false
            void Spin {
                while !go { Wait 5 }
            }
            a = Thread { Spin }
            b = Thread { Spin }
            c = Thread { Spin }
            a.Run
            b.Run
            try { c.Run } finally { go = true }
            """ , limit);
        Assert.Contains("2개" , e.Message);
        // 끝난 스레드는 세지 않음
        J.Prints("abc" , """
            using Jyuno
            a = Thread { Console.Write "a" }
            b = Thread { Console.Write "b" }
            c = Thread { Console.Write "c" }
            a.Run
            a.Join
            b.Run
            b.Join
            c.Run
            c.Join
            """ , rt => {
                threads(rt);
                rt.MaxThreads = 1;
            });
    }

    [Fact]
    public void LibraryFunctionValueUsesTheCallingThread()
    {
        // 메인에서 만든 :Wait를 스레드의 yield 안에서 부르면 그 스레드의 중지에 깸
        var watch = Stopwatch.StartNew();
        J.Prints("Stopped" , """
            using Jyuno
            w = :Wait
            t = Thread {
                yield { w 5000 }
            }
            t.Run
            Wait 30
            t.Stop
            t.Join
            Console.Write t.State
            """ , threads);
        Assert.True(watch.ElapsedMilliseconds < 3000 , $"{watch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void ImportRunsOnceAcrossThreads()
    {
        var files = new Dictionary<string , string> {
            ["lib.uno"] = """
                Jyuno.Console.Write "L"
                Jyuno.Wait 30
                loaded = true
                """,
        };
        void setup(Runtime rt)
        {
            threads(rt);
            rt.ImportBase = "/virtual";
            rt.Import = ImportPolicy.Loader(req => files.TryGetValue(Path.GetFileName(req.FullPath) , out var s) ? s : null);
        }
        const string code = """
            using Jyuno
            name = "lib" + ".uno"
            void Load {
                import name
                Console.Write " ok"
            }
            a = Thread { Load }
            b = Thread { Load }
            a.Run
            b.Run
            a.Join
            b.Join
            """;
        // 실행 중 import는 Interpret, JIT만 (AOT는 만들 때 함께 넣는 import만)
        foreach (var mode in J.Modes)
            Assert.Equal("L ok ok" , J.Run(code , mode , setup).output);
    }

    [Fact]
    public void ReplStopsThreadsAtTheEndOfEachInput()
    {
        foreach (var mode in J.Modes)
        {
            var sw = new StringWriter();
            var rt = J.NewRuntime(sw);
            threads(rt);
            var repl = rt.CreateRepl(mode);
            repl.Execute("using Jyuno");
            repl.Execute("t = Thread { yield { Wait 5000 } }");
            var watch = Stopwatch.StartNew();
            repl.Execute("t.Run");
            Assert.True(watch.ElapsedMilliseconds < 3000 , $"{mode} {watch.ElapsedMilliseconds}ms");
            Assert.Equal("Stopped" , repl.Execute("t.State"));
        }
    }

    [Fact]
    public void NotInDefault()
    {
        J.CompileErrorContains("using Jyuno\nt = Thread { }" , "Thread");
    }

    [Fact]
    public void LockTargetMustBeReference()
    {
        J.CompileErrorContains("x = 1\nlock x { }" , "참조 타입");
    }
}
