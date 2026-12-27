using System.Diagnostics;
using System.Numerics;

namespace Jyuno.Tests;

/// <summary>프로세스를 죽이거나 끝나지 않을수 있는 코드가 오류로 멈추는지 (깊은 중첩, 커지는 타입, finally 안의 재귀, 오래 걸리는 계산)</summary>
public class LimitTests
{
    static string repeat(string s , int n) => string.Concat(Enumerable.Repeat(s , n));

    /// <summary>작은 스택의 스레드에서 (호스트가 어느 스레드에서 부를지 모름)</summary>
    static void onStack(int kb , Action action)
    {
        Exception? failure = null;
        var t = new Thread(() => {
            try
            {
                action();
            }
            catch (Exception e)
            {
                failure = e;
            }
        } , kb << 10);
        t.Start();
        t.Join();
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
    }

    /// <summary>모양과 겹친 횟수로 만든 코드</summary>
    static string nested(string shape , int n) => shape switch {
        "괄호" => "x = " + repeat("(" , n) + "1" + repeat(")" , n) ,
        "더하기" => "a = 1\nx = " + string.Join(" + " , Enumerable.Repeat("a" , n)) ,
        "문자열 더하기" => "a = \"q\"\nx = " + string.Join(" + " , Enumerable.Repeat("a" , n)) ,
        "보간" => "a = 1\nx = $\"" + repeat("{a}" , n) + "\"" ,
        "&&" => "a = 1\nx = " + string.Join(" && " , Enumerable.Repeat("a > 0" , n)) ,
        "배열" => "x = " + repeat("[" , n) + "1" + repeat("]" , n) ,
        "if" => "a = 1\n" + repeat("if a == 1 { " , n) + "a = 1" + repeat(" }" , n) ,
        "else if" => "a = 1\nif a == 0 { }" + string.Concat(Enumerable.Range(1 , n).Select(i => $" else if a == {i + 1} {{ a = 2 }}")) ,
        "try" => "a = 1\n" + repeat("try { " , n) + "a = 2" + repeat(" } finally { a = 3 }" , n) ,
        "람다" => "x = " + repeat("({ int v => return " , n) + "1" + repeat(" })" , n) ,
        "호출" => "int F { int v => return v }\nx = " + repeat("(F -" , n) + "1" + repeat(")" , n) ,
        "?:" => "a = 1\nx = " + repeat("a == 2 ? 1 : " , n) + "a" ,
        "??" => "int? a = null\nx = " + repeat("a ?? " , n) + "1" ,
        "!" => "a = true\nx = " + repeat("!" , n) + "a" ,
        "멤버" => "class C { C Me { return this } }\nc = C\nx = c" + repeat(".Me" , n) ,
        "switch" => "a = 1\nx = " + repeat("switch a [ 2 => 0, " , n) + "a" + repeat("]" , n) ,
        "타입" => "using Jyuno\n" + repeat("List<" , n) + "int" + repeat(">" , n) + " x" ,
        "닫지 않은 괄호" => "x = " + repeat("(" , n) ,
        "네임스페이스" => string.Concat(Enumerable.Range(0 , n).Select(i => $"namespace N{i} {{ ")) + "int F { return 1 }" + repeat(" }" , n) ,
        _ => throw new ArgumentOutOfRangeException(nameof(shape))
    };

    public static TheoryData<string> Shapes => new() {
        "괄호" , "더하기" , "문자열 더하기" , "보간" , "&&" , "배열" , "if" , "else if" , "try" , "람다" , "호출" , "?:" , "??" , "!" , "멤버" , "switch" , "타입" , "닫지 않은 괄호" , "네임스페이스"
    };

    [Theory , MemberData(nameof(Shapes))]
    public void DeepNestingIsACompileError(string shape)
    {
        string code = nested(shape , 20000);
        foreach (int kb in new[] { 256 , 8192 })
            onStack(kb , () => {
                var e = J.CompileError(code);
                Assert.Contains(e.Errors , d => d.Message.Contains("코드가 너무 깊게 겹쳐 있습니다" , StringComparison.Ordinal)
                    || d.Message.Contains("컴파일할 스택이 부족합니다" , StringComparison.Ordinal));
            });
    }

    [Theory , MemberData(nameof(Shapes))]
    public void OrdinaryNestingStillRuns(string shape)
    {
        if (shape is "닫지 않은 괄호")
            return;
        onStack(1024 , () => {
            string code = nested(shape , 60);
            foreach (var mode in J.Modes)
                J.Run(code , mode);
            var rt = J.NewRuntime();
            Assert.NotEmpty(rt.GenerateCSharp(code));
            Assert.NotEmpty(rt.GenerateJavaScript(code));
        });
    }

    [Fact]
    public void ErrorsBeforeTheDeepPartAreKept()
    {
        var e = J.CompileError("x = )\ny = " + repeat("(" , 5000) + "1" + repeat(")" , 5000));
        Assert.Contains(e.Errors , d => d.Message.Contains("너무 깊게" , StringComparison.Ordinal));
        Assert.Equal(1 , e.Errors[0].Line);
    }

    [Fact]
    public void GrowingTypesAreACompileError()
    {
        // 줄마다 타입의 크기가 두배
        J.CompileErrorContains("using Jyuno\na0 = 1\n" + string.Concat(Enumerable.Range(1 , 40).Select(i => $"a{i} = Tuple.Create a{i - 1} a{i - 1}\n")) , "결과의 타입이 너무 큽니다");
        J.CompileErrorContains("class P<A, B> { A a, B b => X = a\n Y = b }\na0 = 1\n" + string.Concat(Enumerable.Range(1 , 40).Select(i => $"a{i} = P a{i - 1} a{i - 1}\n")) , "'P'");
        // auto 함수가 부를 때마다 더 큰 타입으로 만들어짐
        J.CompileErrorContains("auto F { x, int n => \n if n == 0 { return 0 }\n return F [x] (n - 1) }\ny = F 1 3" , "'F'");
        // 함수마다 다음 함수를 두 타입으로: 만드는 함수가 2의 거듭제곱으로 늘어남
        J.CompileErrorContains("using Jyuno\n" + string.Concat(Enumerable.Range(0 , 16).Select(i => $"auto F{i} {{ x => return Tuple.Create (F{i + 1} [x]) (F{i + 1} 1.0) == null }}\n")) + "auto F16 { x => return 1 }\ny = F0 1" , "너무 많습니다");
    }

    [Theory]
    [InlineData("int F { int n => \n try { return F n + 1 } finally { F n + 1 }\n}\nF 0")]
    [InlineData("void F { int n => \n try { F n + 1 } catch { F n + 1 } finally { F n + 1 }\n}\nF 0")]
    [InlineData("Action<int>? g = null\ng = { int n => try { g! n + 1 } finally { g! n + 1 } }\ng! 0")]
    [InlineData("class C { int n => try { x = C n + 1 } finally { x = C n + 1 } }\nx = C 0")]
    public void RecursionInFinallyStopsAtTheDepthLimit(string code)
    {
        // finally를 돌면 호출 깊이마다 두배로 늘어나서 끝나지 않음
        var e = J.Throws<JyunoLimitException>(code , rt => rt.CallDepthLimit = 200);
        Assert.Equal("함수 호출이 너무 깊습니다. (최대 200)" , e.Message);
    }

    [Theory]
    [InlineData("void F { int n => F n + 1 }\ntry { F 0 } catch { Console.WriteLine \"catch\" } finally { Console.WriteLine \"finally\" }" , "")]
    [InlineData("try { x = String.Repeat \"a\" 100000000 } catch { Console.WriteLine \"catch\" } finally { Console.WriteLine \"finally\" }" , "finally\n")]
    [InlineData("try { try { throw 1 } finally { Console.WriteLine \"a\" } } finally { Console.WriteLine \"b\" }" , "a\nb\n")]
    [InlineData("try { throw 1 } catch { throw 2 } finally { Console.WriteLine \"f\" }" , "f\n")]
    public void DepthErrorsSkipFinally(string body , string printed)
    {
        string code = "using Jyuno\n" + body;
        foreach (var mode in J.Modes)
        {
            var sw = new StringWriter();
            Assert.ThrowsAny<JyunoException>(() => J.NewRuntime(sw).Run(code , mode));
            Assert.Equal(printed , J.Normalize(sw.ToString()));
        }
        var aot = new StringWriter();
        Assert.ThrowsAny<JyunoException>(() => AotCompiler.Run(J.NewRuntime(aot) , code));
        Assert.Equal(printed , J.Normalize(aot.ToString()));
        if (J.RunJs(code) is { } js)
        {
            Assert.NotEqual("ok" , js.Status);
            Assert.Equal(printed , js.Output);
        }
    }

    [Fact]
    public void FinallyStillRunsOtherwise()
    {
        J.Lines("""
            using Jyuno
            int F { int n =>
                try { if n > 2 { return n } } finally { Console.WriteLine $"f{n}" }
                return -1
            }
            Console.WriteLine (F 1)
            Console.WriteLine (F 5)
            for i in [1, 2, 3] {
                try { if i == 2 { continue } } finally { Console.WriteLine i }
            }
            ttl 0.05 { try { while true { } } finally { Console.WriteLine "ttl" } }
            try { try { throw "e" } finally { Console.WriteLine "안" } } catch e { Console.WriteLine e.Message }
            """ , "f1" , "-1" , "f5" , "5" , "1" , "2" , "3" , "ttl" , "안" , "e");
    }

    // ---------- 오래 걸리는 계산 ----------

    // 한번에 계산하면 몇분이 걸리는 ModPow
    const string slowModPow = "BigInt.ModPow (BigInt.Pow n 90000) (BigInt.Pow 5n 90000) (BigInt.Pow 11n 70000)";

    [Fact]
    public void ModPowStopsWhenCancelled()
    {
        string code = "using Jyuno\nn = 7n\nreturn " + slowModPow;
        var runs = new Func<CancellationToken , object?>[] {
            t => J.NewRuntime().Run(code , ExecutionMode.Interpret , t) ,
            t => J.NewRuntime().Run(code , ExecutionMode.Jit , t) ,
            t => AotCompiler.Run(J.NewRuntime() , code , null , t)
        };
        foreach (var run in runs)
        {
            using var cancel = new CancellationTokenSource(300);
            var watch = Stopwatch.StartNew();
            Assert.ThrowsAny<OperationCanceledException>(() => run(cancel.Token));
            // 취소한 뒤 곧 멈춤 (바쁜 기계를 생각해서 넉넉하게)
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20) , watch.Elapsed.ToString());
        }
    }

    [Fact]
    public void ModPowStopsAtTtl() =>
        J.Lines("using Jyuno\nn = 7n\nttl 0.2 {\n x = " + slowModPow + "\n Console.WriteLine \"끝남\"\n}\nConsole.WriteLine \"다음\"" , "다음");

    [Fact]
    public void ModPowDoesNotStopTheCompiler()
    {
        // 상수뿐이어도 오래 걸리면 실행할 때로 미룸 (constexpr이면 컴파일 오류)
        J.NewRuntime().Compile("using Jyuno\nx = " + slowModPow.Replace("Pow n" , "Pow 7n" , StringComparison.Ordinal));
        J.CompileErrorContains("using Jyuno\nconstexpr bigint F { bigint n => return " + slowModPow + " }\nx = F 7n" , "constexpr 계산이 너무 오래 걸립니다");
        J.Lines("using Jyuno\nconst bigint k = BigInt.ModPow 3n 1000n 1000007n\nConsole.WriteLine k" , "297623");
    }

    /// <summary>오래 걸리는 식을 0.3초 뒤에 취소하면 곧 멈추는지 (멈추지 않으면 기다리지 않고 실패)</summary>
    static void stopsWhenCancelled(string expression)
    {
        var rt = J.NewRuntime();
        rt.MaxBigIntegerBits = 1 << 26;
        var script = rt.Compile("using Jyuno\nn = 3n\nreturn " + expression);
        using var cancel = new CancellationTokenSource(300);
        Exception? stopped = null;
        var run = new Thread(() => stopped = Record.Exception(() => script.Run(cancel.Token))) { IsBackground = true };
        run.Start();
        Assert.True(run.Join(TimeSpan.FromSeconds(30)) , "취소했는데 멈추지 않음: " + expression);
        Assert.IsAssignableFrom<OperationCanceledException>(stopped);
    }

    [Theory]
    // 지수의 비트 수와 한 단계의 비용의 곱이 long을 넘는 크기
    [InlineData("BigInt.ModPow n (1n << 9000000) (1n << 33554400)")]
    [InlineData("((n << 20000000) + 1n).ToString 2")]
    [InlineData("((n << 20000000) + 1n).ToString 7")]
    public void BigIntFunctionsStopWhenCancelled(string expression) => stopsWhenCancelled(expression);

    [Fact]
    public void BigIntFunctionsStillFitInConstants()
    {
        // 기본 상한(262144비트)까지는 컴파일할 때 계산할수 있음
        J.Lines("""
            using Jyuno
            constexpr int Digits { int radix => return ((1n << 262143).ToString radix).Length }
            constexpr long Root { int bits => return BigInt.BitLength (((1n << bits) - 1n).Sqrt) }
            const a = Digits 2
            const b = Digits 3
            const c = Root 262143
            Console.WriteLine a
            Console.WriteLine b
            Console.WriteLine c
            """ , "262144" , "165394" , "131072");
    }

    [Fact]
    public void ManyConstantsShareOneBudget()
    {
        // 하나하나는 한도 안이지만 모두 더하면 몇분이 걸리는 계산
        string code = "constexpr long F { long n => \n t = n\n while t < n + 2000000 { t += 1 }\n return t }\n" + string.Concat(Enumerable.Range(0 , 2000).Select(i => $"x{i} = F {i}\n"));
        var watch = Stopwatch.StartNew();
        J.CompileErrorContains(code , "constexpr 계산이 너무 오래 걸립니다");
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60) , watch.Elapsed.ToString());
    }

    [Fact]
    public void ModPowMatchesDotNet()
    {
        var random = new Random(11);
        for (int i = 0 ; i < 60 ; i++)
        {
            // 마지막 몇개는 나눠서 계산하는 크기
            int size = i < 50 ? 40 : i < 56 ? 500 : 4500;
            BigInteger x = big(size * 2) , e = BigInteger.Abs(big(i < 50 ? size : i < 56 ? 700 : 4)) , m = big(size);
            if (!m.IsZero)
                Assert.Equal(BigInteger.ModPow(x , e , m) , Library.BigIntLibrary.ModPow(x , e , m));
        }

        BigInteger big(int bytes)
        {
            var b = new byte[bytes];
            random.NextBytes(b);
            return new BigInteger(b);
        }
    }

    [Fact]
    public void MemoryLimitAppliesWhileCompiling()
    {
        const string code = "using Jyuno\nconstexpr string F { string s => \n repeat 21 { s = s + s }\n return s }\nx = F \"abcdefgh\"";
        J.CompileErrorContains(rt => rt.MemoryLimit = 1 << 20 , code , "메모리 한도를 넘었습니다");
    }

    // Outer를 계산하다가 아직 마무리되지 않은 Inner를 부르므로, Outer의 계산 중간에 Inner의 상수(Leaf 1)를 먼저 계산함
    static string nestedFold(string outer , string leaf = "return x * 2") => $$"""
        using Jyuno
        const x = Outer 1
        constexpr long Outer { long n =>
        {{outer}}
        }
        constexpr long Leaf { long x =>
        {{leaf}}
        }
        constexpr long Inner { long x =>
            return x + (Leaf 1)
        }
        Console.WriteLine x
        """;

    [Fact]
    public void ConstantsInsideAConstantKeepTheOuterSteps()
    {
        const string loop = "\nlong s = 0\nwhile s < 30000000 { s += 1 }\nreturn a + s";
        J.CompileErrorContains(nestedFold("long a = 3" + loop) , "constexpr 계산이 너무 오래 걸립니다");
        // 안쪽 계산이 끝나면서 바깥의 한도를 끄지 않음
        J.CompileErrorContains(nestedFold("long a = Inner n" + loop) , "constexpr 계산이 너무 오래 걸립니다");
        // 안쪽 계산은 단계를 따로 받음 (Inner를 먼저 선언했을 때와 같음)
        J.Lines(nestedFold("long s = 0\nwhile s < 3000000 { s += 1 }\nlong a = Inner n\nwhile s < 6000000 { s += 1 }\nreturn a + s" , "long s = 0\nwhile s < 6000000 { s += 1 }\nreturn s") , "12000001");
    }

    [Fact]
    public void ConstantsInsideAConstantKeepTheOuterMemory()
    {
        // 문자열을 두배로 늘린 합계 약 524KB, 이어붙인 것 약 262KB
        const string text = "s = \"abcdefgh\"\nrepeat 14 { s = s + s }\n" , more = "\ns = s + \"!\"\nreturn a + s.Length";
        // 안쪽 계산이 만드는 값 약 131KB
        const string leaf = "s = \"abcdefgh\"\nrepeat 12 { s = s + s }\nreturn s.Length";
        Action<Runtime> limit(long bytes) => rt => rt.MemoryLimit = bytes;
        J.CompileErrorContains(limit(700_000) , nestedFold(text + "long a = 1" + more , leaf) , "메모리 한도를 넘었습니다");
        // 안쪽 계산이 바깥이 쓴 메모리를 0으로 되돌리지 않음
        J.CompileErrorContains(limit(700_000) , nestedFold(text + "long a = Inner n" + more , leaf) , "메모리 한도를 넘었습니다");
        // 안쪽 계산이 쓴 메모리는 바깥에 남지 않음
        J.LinesWith(limit(800_000) , nestedFold(text + "long a = Inner n" + more , leaf) , (1 + 32768 + 131072 + 1).ToString());
        // 안쪽 계산도 바깥이 쓴 만큼에서 이어서 셈
        J.CompileErrorContains(limit(600_000) , nestedFold(text + "long a = Inner n\nreturn a" , leaf) , "메모리 한도를 넘었습니다");
    }

    [Fact]
    public void FinallyDoesNotRunAfterTheStepsRunOut()
    {
        string? message = null;
        var compile = new Thread(() => message = J.CompileError("constexpr long F { long n =>\n long s = 0\n try { while true { s += 1 } } finally { while true { s += 1 } }\n return s\n}\nconst x = F 1").Message) { IsBackground = true };
        compile.Start();
        Assert.True(compile.Join(TimeSpan.FromSeconds(30)) , "컴파일이 끝나지 않음");
        Assert.Contains("constexpr 계산이 너무 오래 걸립니다" , message);
    }

    // ---------- 긴 정수 상수 ----------

    [Theory]
    [InlineData("0x" , 'F' , "")]
    [InlineData("0x" , '1' , "n")]
    [InlineData("0b" , '1' , "")]
    [InlineData("0b" , '1' , "n")]
    [InlineData("" , '9' , "")]
    [InlineData("" , '9' , "n")]
    public void HugeIntegerConstantsAreCompileErrors(string prefix , char digit , string suffix)
    {
        // 값을 계산하기 전에 자리 수로 거르므로 길이에 비례하는 시간만 걸림 (전에는 40만 자리에 20초가 넘음)
        var watch = Stopwatch.StartNew();
        var e = J.CompileError("x = " + prefix + new string(digit , 3_000_000) + suffix);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10) , watch.Elapsed.ToString());
        var error = Assert.Single(e.Errors);
        Assert.Contains("너무 큽니다" , error.Message);
        Assert.Equal(JyunoErrorCode.ConstantOutOfRange , error.Code);
        // 상수를 통째로 메시지에 넣지 않음
        Assert.True(error.Message.Length < 200 , error.Message.Length.ToString());
    }

    [Fact]
    public void IntegerConstantsAtTheEdge()
    {
        J.Lines("using Jyuno\nConsole.WriteLine 0xFFFF_FFFF_FFFF_FFFF\nConsole.WriteLine 0b" + repeat("1" , 64) + "\nConsole.WriteLine 18446744073709551615\nConsole.WriteLine 0x" + repeat("0" , 100000) + "2a\nConsole.WriteLine 0b0\nConsole.WriteLine 0b10_1101n" ,
            "18446744073709551615" , "18446744073709551615" , "18446744073709551615" , "42" , "0" , "45");
        J.CompileErrorContains("x = 0x1_0000_0000_0000_0000" , "정수 상수 0x1_0000_0000_0000_0000이(가) 너무 큽니다. (bigint는 0x1_0000_0000_0000_0000n처럼 n을 붙이세요)");
        J.CompileErrorContains("x = 0b1" + repeat("0" , 64) , "정수 상수 0b10000000000000000000000000000000000000…이(가) 너무 큽니다. (bigint는 n을 붙이세요)");
        J.CompileErrorContains("x = 18446744073709551616" , "정수 상수 18446744073709551616이(가) 너무 큽니다. (bigint는 18446744073709551616n처럼 n을 붙이세요)");
    }

    [Fact]
    public void BigIntConstantsFollowMaxBigIntegerBits()
    {
        string bits(int n) => "using Jyuno\nreturn BigInt.BitLength 0b" + repeat("1" , n) + "n";
        Assert.Equal(262144L , J.Result(bits(262144)));
        J.CompileErrorContains(bits(262145) , "너무 큽니다. (최대 262144비트)");
        Action<Runtime> small = rt => rt.MaxBigIntegerBits = 100 , large = rt => rt.MaxBigIntegerBits = 300000;
        Assert.Equal(100L , J.Result(bits(100) , small));
        J.CompileErrorContains(small , bits(101) , "너무 큽니다. (최대 100비트)");
        J.CompileErrorContains(small , "x = 0x1F" + repeat("0" , 24) + "n" , "너무 큽니다. (최대 100비트)");
        J.CompileErrorContains(small , "x = 1267650600228229401496703205376n" , "너무 큽니다. (최대 100비트)");
        Assert.Equal(100L , J.Result("using Jyuno\nreturn BigInt.BitLength 1267650600228229401496703205375n" , small));
        Assert.Equal(300000L , J.Result(bits(300000) , large));
    }

    [Fact]
    public void LongListsCompileInLinearTime()
    {
        // 전에는 원소마다 뒤의 원소를 모두 다시 봐서 4만개에 6초
        string code = "using Jyuno\nint a = 1\nList<int> xs = [" + string.Join(", " , Enumerable.Range(0 , 100_000).Select(i => i % 2 == 0 ? "a" : i.ToString())) + "]\nreturn xs.Count";
        var watch = Stopwatch.StartNew();
        Assert.Equal(100_000 , J.Run(code , ExecutionMode.Jit).result);
        J.NewRuntime().GenerateCSharp(code);
        J.NewRuntime().GenerateJavaScript(code);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20) , watch.Elapsed.ToString());
    }

    // ---------- 호스트 ----------

    [Theory , MemberData(nameof(Modes))]
    public void OneRunAtATime(ExecutionMode mode)
    {
        Script script = null!;
        var rt = J.NewRuntime();
        Exception? nested = null;
        rt.AddFunction("Again" , () => nested = Record.Exception(() => script.Run()));
        script = rt.Compile("using Jyuno\nt = 0\nfor i in Array.Range 10 { t += 1\n if i == 5 { Again } }\nreturn t" , null , mode);
        Assert.Equal(10L , script.Run());
        Assert.IsType<InvalidOperationException>(nested);
        // 끝난 뒤에는 (오류로 끝나도) 다시 실행할수 있음
        Assert.Equal(10L , script.Run());
        var failing = J.NewRuntime().Compile("throw 1" , null , mode);
        Assert.Throws<JyunoThrownException>(() => failing.Run());
        Assert.Throws<JyunoThrownException>(() => failing.Run());

        ReplSession repl = null!;
        var rt2 = J.NewRuntime();
        rt2.AddFunction("Again" , () => nested = Record.Exception(() => repl.Execute("1")));
        repl = rt2.CreateRepl(mode);
        nested = null;
        repl.Execute("Again");
        Assert.IsType<InvalidOperationException>(nested);
        Assert.Equal(3 , Convert.ToInt32(repl.Execute("1 + 2")));
    }

    public static TheoryData<ExecutionMode> Modes => J.ModeData;

    public enum Small : byte { One = 1, Many = 200 }
    public enum Large : ulong { Max = ulong.MaxValue }

    [Fact]
    public void HostEnumsAreIntegersInEveryMode()
    {
        static void setup(Runtime rt)
        {
            rt.AddFunction("Day" , () => DayOfWeek.Friday);
            rt.AddFunction("Show" , (DayOfWeek d) => d.ToString());
            rt.AddFunction("Maybe" , (bool b) => b ? (DayOfWeek?)DayOfWeek.Monday : null);
            rt.AddFunction("ShowMaybe" , (DayOfWeek? d) => d?.ToString() ?? "없음");
            rt.AddFunction("Byte" , () => Small.Many);
            rt.AddFunction("ShowByte" , (Small d) => d.ToString());
            rt.AddFunction("Big" , () => Large.Max);
        }
        J.LinesWith(setup , """
            using Jyuno
            d = Day
            Console.WriteLine d
            Console.WriteLine (Show d)
            Console.WriteLine (Show 3)
            Console.WriteLine (Day + 1)
            Console.WriteLine (ShowMaybe (Maybe true))
            Console.WriteLine (ShowMaybe (Maybe false))
            Console.WriteLine (ShowByte Byte)
            Console.WriteLine (Array.Range 300)[Byte]
            Console.WriteLine [0, 10, 20, 30, 40, 50][Day]
            Console.WriteLine Big
            try { Console.WriteLine [1][Big] } catch { Console.WriteLine "범위" }
            """ , "5" , "Friday" , "Wednesday" , "6" , "Monday" , "없음" , "Many" , "200" , "50" , "18446744073709551615" , "범위");
    }

    [Fact]
    public void SmallIntegersIndex()
    {
        J.Lines("""
            using Jyuno
            xs = Array.Range 300
            List<int> ys = [1, 2, 3]
            byte a = 2
            ushort b = 2
            short c = 2
            sbyte d = 2
            short minus = -1
            ys[a] = 9
            ys[d] += 1
            Console.WriteLine $"{xs[a]} {xs[b]} {xs[c]} {xs[d]} {ys[c]} {"abc"[a]}"
            try { Console.WriteLine xs[minus] } catch { Console.WriteLine "범위" }
            """ , "2 2 2 2 10 c" , "범위");
    }
}
