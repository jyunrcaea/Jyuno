using Jyuno;
using Xunit;

namespace Jyuno.Tests;

/// <summary>한번 컴파일한 것을 따로 실행하는 인스턴스 (Script.CreateInstance)와 실행 밖의 콜백 (Script.Call)</summary>
public class InstanceTests
{
    static Script compile(string code , ExecutionMode mode , Action<Runtime>? setup = null)
    {
        var runtime = J.NewRuntime(TextWriter.Null).AddLibrary(JyunoLibrary.Thread);
        setup?.Invoke(runtime);
        return runtime.Compile(code , mode: mode);
    }

    // ---------- CreateInstance ----------

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void GlobalsAreSeparate(ExecutionMode mode)
    {
        var a = compile("""
            int count = 0
            string name = "없음"
            int Add { int n => count += n
                return count }
            return count
            """ , mode);
        var b = a.CreateInstance();
        // 실행하기 전의 전역 변수는 처음 값
        Assert.Equal(0 , b.GetGlobal("count"));
        Assert.Equal("" , b.GetGlobal("name"));
        a.Run();
        b.Run();
        var addA = a.GetFunction<Func<int , int>>("Add");
        var addB = b.GetFunction<Func<int , int>>("Add");
        Assert.NotSame(addA , addB);
        Assert.Same(addB , b.GetFunction<Func<int , int>>("Add"));
        Assert.Equal(5 , addA(5));
        Assert.Equal(7 , addA(2));
        Assert.Equal(1 , addB(1));
        b.SetGlobal("count" , 100);
        Assert.Equal(7 , a.GetGlobal("count"));
        Assert.Equal(101 , addB(1));
        Assert.Equal(8 , addA(1));
        // 다시 실행하면 그 인스턴스만 처음 상태로
        a.Run();
        Assert.Equal(0 , a.GetGlobal("count"));
        Assert.Equal(101 , b.GetGlobal("count"));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void FunctionValuesRememberTheirInstance(ExecutionMode mode)
    {
        // 람다, 함수 값, 부분 적용, 안쪽 람다를 호스트가 받아서 실행이 끝난 뒤에 부름
        var got = new List<Func<int , int>>();
        var a = compile("""
            int total = 0
            int Add { int n => total += n
                return total }
            Func<int, int> Make { int k => return { int n => return Add (n * k) } }
            void Main { int start =>
                total = start
                Host.Keep { int n => return Add n }
                Host.Keep :Add
                Host.Keep (Make 10)
                Func<Func<int, int>> outer = { => return { int n =>
                    total += n
                    return total
                } }
                Host.Keep (outer!)
            }
            """ , mode , r => r.AddFunction("Host.Keep" , (Func<int , int> f) => got.Add(f)));
        var b = a.CreateInstance();
        a.Run();
        b.Run();
        a.GetFunction<Action<int>>("Main")(1000);
        b.GetFunction<Action<int>>("Main")(5000);
        Assert.Equal(8 , got.Count);
        int[] results = got.Select(f => f(1)).ToArray();
        Assert.Equal(new[] { 1001 , 1002 , 1012 , 1013 , 5001 , 5002 , 5012 , 5013 } , results);
        // 다른 인스턴스가 실행하는 중에 불러도 자기 것을 씀
        Assert.Equal(1014 , b.Call(() => got[0](1)));
        Assert.Equal(1015 , b.Call(() => got[3](1)));
        Assert.Equal(5013 , b.GetGlobal("total"));
        // 이름으로 쓴 함수 값은 GetFunction이 주는 것과 같은 델리게이트
        Assert.Same(a.GetFunction<Func<int , int>>("Add") , got[1]);
        Assert.Same(b.GetFunction<Func<int , int>>("Add") , got[5]);
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void InstancesRunAtTheSameTime(ExecutionMode mode)
    {
        const string code = """
            using Jyuno
            int start = Host.Start!
            long sum = 0
            List<int> seen = []
            int Twice { int n => return n * 2 }
            int i = 0
            repeat 20000 {
                sum += (Twice i) + start
                if i % 1000 == 0 { seen.Add i }
                i += 1
            }
            mapped = Array.Map seen.ToArray! :Twice
            return sum + seen.Count + mapped.Length
            """;
        int next = 0;
        var values = new ThreadLocal<int>(() => Interlocked.Increment(ref next));
        var first = compile(code , mode , r => r.AddFunction("Host.Start" , () => values.Value));
        var all = Enumerable.Range(0 , 6).Select(i => i == 0 ? first : first.CreateInstance()).ToArray();
        var results = new object?[all.Length];
        var starts = new int[all.Length];
        var threads = all.Select((s , i) => new Thread(() => {
            starts[i] = values.Value;
            for (int k = 0 ; k < 5 ; k++)
                results[i] = s.Run();
        })).ToList();
        threads.ForEach(t => t.Start());
        threads.ForEach(t => t.Join());
        for (int i = 0 ; i < all.Length ; i++)
            Assert.Equal(19999L * 20000 + 20000L * starts[i] + 40 , Convert.ToInt64(results[i]));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void OneInstanceRunsOnceAtATime(ExecutionMode mode)
    {
        Script? a = null, b = null;
        Exception? same = null;
        object? other = null;
        a = compile("Host.Again\nreturn 3" , mode , r => r.AddFunction("Host.Again" , () => {
            if (other is not null || same is not null)
                return;
            same = Record.Exception(() => a!.Run());
            other = "실행중";
            other = b!.Run();
        }));
        b = a.CreateInstance();
        Assert.Equal(3L , a.Run());
        Assert.IsType<InvalidOperationException>(same);
        Assert.Contains("CreateInstance" , same!.Message);
        Assert.Equal(3L , other);
        // 끝나면 다시 실행할수 있음
        Assert.Equal(3L , a.Run());
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void EachInstanceRunsItsImports(ExecutionMode mode)
    {
        var files = new Dictionary<string , string> {
            ["fixed.uno"] = "int loaded = Host.Next!\nint Loaded { return loaded }",
            ["late.uno"] = "Host.Late",
        };
        int next = 0, late = 0;
        var a = compile("import \"fixed.uno\"\npath = \"late\"\nimport (path + \".uno\")\nimport (path + \".uno\")\nreturn Loaded!" , mode , r => {
            r.ImportBase = "/virtual";
            r.Import = ImportPolicy.Loader(req => files.TryGetValue(Path.GetFileName(req.FullPath) , out var text) ? text : null);
            r.AddFunction("Host.Next" , () => ++next);
            r.AddFunction("Host.Late" , () => { late++; });
        });
        var b = a.CreateInstance();
        Assert.Equal(1 , a.Run());
        Assert.Equal(2 , b.Run());
        Assert.Equal(1 , a.GetFunction<Func<int>>("Loaded")());
        Assert.Equal(3 , a.Run());
        Assert.Equal(2 , b.GetFunction<Func<int>>("Loaded")());
        Assert.Equal(3 , late);
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void ClassesAndThreadsUseTheirInstance(ExecutionMode mode)
    {
        // 가상 메서드, 연산자, ToString, 스레드가 실행하는 인스턴스의 전역 변수를 봄
        var a = compile("""
            using Jyuno
            int step = 0
            int hits = 0
            class Item { int v =>
                int V = v
                int Next { return V + step }
                string ToString { return Convert.ToString (V + step) }
                bool operator< { Item a, Item b =>
                    hits += 1
                    return a.V < b.V
                }
            }
            class Sub { int v =>
                base = Item v
                int Next { return V + step * 2 }
            }
            string Work { int s =>
                step = s
                hits = 0
                List<Item> items = [Item 3, Sub 1, Item 2]
                items.Sort
                int sum = 0
                t = Thread { lock { for x in items { sum += x.Next! } } }
                t.Run
                t.Join
                return Convert.ToString sum + ":" + items[0] + ":" + (hits > 0)
            }
            """ , mode);
        var b = a.CreateInstance();
        a.Run();
        b.Run();
        var workA = a.GetFunction<Func<int , string>>("Work");
        var workB = b.GetFunction<Func<int , string>>("Work");
        for (int i = 0 ; i < 3 ; i++)
        {
            Assert.Equal("46:11:true" , a.Call(() => workA(10)));
            Assert.Equal("406:101:true" , b.Call(() => workB(100)));
        }
        Assert.Equal(10 , a.GetGlobal("step"));
        Assert.Equal(100 , b.GetGlobal("step"));
    }

    // ---------- Call ----------

    const string Loop = "int n = 0\nint Count { => n += 1\n return n }\nvoid Forever { => while true { n += 1 } }\nvoid Deep { int k => Deep (k + 1) }\nstring Big { int k => string s = \"a\"\n repeat k { s = s + s }\n return s }\nint Div { int k => return 10 / k }";

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void CallTakesATokenEachTime(ExecutionMode mode)
    {
        var s = compile(Loop , mode);
        s.Run();
        var forever = s.GetFunction<Action>("Forever");
        var count = s.GetFunction<Func<int>>("Count");
        for (int i = 0 ; i < 2 ; i++)
        {
            using var stop = new CancellationTokenSource(50);
            Assert.ThrowsAny<OperationCanceledException>(() => s.Call(forever , stop.Token));
            // 취소된 토큰은 그 호출에만
            s.Call(count);
            count();
        }
        Assert.True((int)s.GetGlobal("n")! > 4);
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void CallbacksDoNotUseTheFinishedRun(ExecutionMode mode)
    {
        var s = compile(Loop , mode);
        using var stop = new CancellationTokenSource();
        s.Run(stop.Token);
        stop.Cancel();
        var count = s.GetFunction<Func<int>>("Count");
        Assert.Equal(1 , count());
        Assert.Equal(2 , s.Call(count));
        using var second = new CancellationTokenSource();
        Assert.Equal(3 , s.Call(count , second.Token));
        second.Cancel();
        Assert.Equal(4 , count());
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void CallHasTheLimitsOfTheRuntime(ExecutionMode mode)
    {
        var s = compile(Loop , mode , r => {
            r.MemoryLimit = 1_000_000;
            r.CallDepthLimit = 50;
        });
        s.Run();
        var big = s.GetFunction<Func<int , string>>("Big");
        var deep = s.GetFunction<Action<int>>("Deep");
        for (int i = 0 ; i < 3 ; i++)
        {
            // 부를 때마다 처음부터 셈
            Assert.Equal(1 << 16 , s.Call(() => big(16)).Length);
            Assert.InRange(s.MemoryUsed , 200_000 , 400_000);
        }
        Assert.Equal(JyunoErrorCode.Memory , Assert.Throws<JyunoLimitException>(() => s.Call(() => big(22))).Code);
        Assert.Equal(JyunoErrorCode.CallDepth , Assert.Throws<JyunoLimitException>(() => s.Call(() => deep(0))).Code);
        // 그냥 부르면 세지 않음
        long used = s.MemoryUsed;
        Assert.Equal(1 << 20 , big(20).Length);
        Assert.Equal(used , s.MemoryUsed);
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void CallShapesErrorsLikeRun(ExecutionMode mode)
    {
        var s = compile(Loop , mode);
        s.Run();
        var div = s.GetFunction<Func<int , int>>("Div");
        Assert.Equal(5 , s.Call(() => div(2)));
        var e = Assert.Throws<JyunoException>(() => s.Call(() => div(0)));
        Assert.Equal(JyunoErrorCode.DivideByZero , e.Code);
        Assert.Equal(9 , e.Line);
        Assert.Equal(10 , s.Call(() => div(1)));
        Assert.Throws<ArgumentNullException>(() => s.Call((Action)null!));
        Assert.Throws<ArgumentNullException>(() => s.Call((Func<int>)null!));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void CallInsideARunIsAnError(ExecutionMode mode)
    {
        Script? s = null;
        Exception? nested = null;
        int direct = 0;
        s = compile("int n = 5\nint Get { => n += 1\n return n }\nHost.Tick :Get\nreturn n" , mode , r => r.AddFunction("Host.Tick" , (Func<int> f) => {
            nested = Record.Exception(() => s!.Call(f));
            direct = f();
        }));
        Assert.Equal(6 , s.Run());
        Assert.IsType<InvalidOperationException>(nested);
        Assert.Equal(6 , direct);
        Assert.Equal(7 , s.Call(s.GetFunction<Func<int>>("Get")));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void CallStopsTheThreadsItStarted(ExecutionMode mode)
    {
        var s = compile("""
            using Jyuno
            int n = 0
            void Start { =>
                t = Thread { yield { while true { n += 1 } } }
                t.Run
                Wait 20
            }
            """ , mode);
        s.Run();
        s.Call(s.GetFunction<Action>("Start"));
        int after = (int)s.GetGlobal("n")!;
        Thread.Sleep(30);
        Assert.Equal(after , s.GetGlobal("n"));
    }
}
