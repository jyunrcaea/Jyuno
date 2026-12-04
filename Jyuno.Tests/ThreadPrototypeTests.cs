namespace Jyuno.Tests;

// 실험: Jyuno.Thread, yield, lock 시제품
public class ThreadPrototypeTests
{
    static void threads(Runtime rt) => rt.AddLibrary(JyunoLibrary.Thread);

    [Fact]
    public void UsersExamplePrintsOnlyHello()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var output = J.Output("""
            using Jyuno
            t = Thread.New {
                Console.Write "Hello,"
                yield {
                    Wait 1000
                    Console.Write " World"
                }
            }
            Thread.Run t
            Thread.Pause t
            """ , threads);
        Assert.Equal("Hello," , output);
        // 두 방식을 합쳐도 1초씩 기다리지 않음 (멈춘 스레드는 메인이 끝날 때 중지되고, Wait도 중지에 깸)
        Assert.True(watch.ElapsedMilliseconds < 1500 , $"{watch.ElapsedMilliseconds}ms");
    }

    [Fact]
    public void PauseAndResume()
    {
        var output = J.Output("""
            using Jyuno
            t = Thread.New {
                yield {
                    repeat 5 {
                        Console.Write "x"
                        Wait 30
                    }
                }
            }
            Thread.Run t
            Wait 10
            Thread.Pause t
            Wait 200
            Console.Write (Thread.State t)
            Thread.Resume t
            Thread.Join t
            Console.Write (Thread.State t)
            """ , threads);
        Assert.Equal(5 , output.Count(c => c == 'x'));
        Assert.Contains("Paused" , output);
        Assert.EndsWith("Finished" , output);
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
            a = Thread.New { Work }
            b = Thread.New { Work }
            Thread.Run a
            Thread.Run b
            Thread.Join a
            Thread.Join b
            Console.WriteLine count
            """ , threads);
    }

    [Fact]
    public void LockOnValue()
    {
        J.Prints("20000\n" , """
            using Jyuno
            xs = [0]
            void Work, List<long> list {
                repeat 10000 {
                    lock list { list[0] += 1 }
                }
            }
            a = Thread.New { Work xs }
            b = Thread.New { Work xs }
            Thread.Run a
            Thread.Run b
            Thread.Join a
            Thread.Join b
            Console.WriteLine xs[0]
            """ , threads);
    }

    [Fact]
    public void StopOutsideYieldWaitsForYield()
    {
        J.Prints("A" , """
            using Jyuno
            t = Thread.New {
                Wait 50
                Console.Write "A"
                yield { Console.Write "B" }
                Console.Write "C"
            }
            Thread.Run t
            Thread.Stop t
            Thread.Join t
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
            t = Thread.New {
                yield {
                    try { Spin } finally { Console.Write "cleanup" }
                }
            }
            Thread.Run t
            Wait 30
            Thread.Stop t
            Thread.Join t
            Console.Write " " + (Thread.State t)
            """ , threads);
    }

    [Fact]
    public void NoPauseInsideLock()
    {
        // lock 안에서는 요청을 미루고, lock이 끝난 뒤의 확인 지점에서 멈춤
        J.Prints("12" , """
            using Jyuno
            t = Thread.New {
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
            Thread.Run t
            Wait 20
            Thread.Pause t
            Wait 200
            """ , threads);
    }

    [Fact]
    public void ThreadErrorComesOutOfJoin()
    {
        J.Prints("0으로 나눌수 없습니다. 4" , """
            using Jyuno
            t = Thread.New {
                x = 0
                y = 1 / x
            }
            Thread.Run t
            try {
                Thread.Join t
            } catch e {
                Console.Write e.Message + " " + e.Line
            }
            """ , threads);
    }

    [Fact]
    public void LockTargetMustBeReference()
    {
        J.CompileErrorContains("x = 1\nlock x { }" , "참조 타입");
    }
}
