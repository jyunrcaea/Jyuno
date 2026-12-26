namespace Jyuno.Tests;

/// <summary>Native JS: 만든 JavaScript를 Node.js로 실행해서 Interpret와 같은지 (Node.js가 없으면 JS 부분은 건너뜀)</summary>
public class NativeJsTests
{
    // 오류 메시지와 줄 번호가 네 방식에서 같은지
    public static TheoryData<string> Errors => new() {
        "Console.WriteLine \"a\"\ns = \"abc\"\nConsole.WriteLine (Convert.ToInt32 s)",
        "s = \"3000000000\"\nConsole.WriteLine (Convert.ToInt32 s)",
        "x = 0\nConsole.WriteLine (10 / x)",
        "int a = -2147483648\nint b = -1\nConsole.WriteLine (a / b)",
        "long m = -9223372036854775807 - 1\nConsole.WriteLine (m / -1)",
        "xs = [1, 2]\nConsole.WriteLine xs[5]",
        "s = \"abc\"\nConsole.WriteLine (s.Substring 5)",
        "List<long> xs = [1]\nxs.RemoveAt 0\nConsole.WriteLine xs.First",
        "double z = 0\nConsole.WriteLine (Math.Sign (z / z))",
        "int m = -2147483648\nConsole.WriteLine (Math.Abs m)",
        "object o = 1\nstring s = (string)o\nConsole.WriteLine s",
        "object o = 1\nint i = (int)o\nConsole.WriteLine i",
        "try {\n    x = 0\n    Console.WriteLine 1 / x\n} finally {\n    Console.WriteLine \"cleanup\"\n}",
        "int? n = null\nint v = n.Value\nConsole.WriteLine v",
        "List<long> xs = [1, 2]\nxs.Insert 5 1",
        "n = -1\nConsole.WriteLine (\"a\".Repeat n)",
        "long ms = -1\nWait ms",
        "int[] a = Array.New (-1)",
        // 함수를 부른 원소 뒤에서 나는 오류의 줄 (바로 뒤가 아니어도)
        "int F { int n =>\n    return n\n}\nz = 0\nxs = [F 1, 2, F 3, 10 / z, 4]",
        "xs = List.New\nConsole.WriteLine (List.Max xs)",
    };

    [Theory]
    [MemberData(nameof(Errors))]
    public void ErrorsMatch(string code) => J.Throws<JyunoException>("using Jyuno\n" + code);

    [Theory]
    [InlineData("void F { int n =>\n    if n == 0 {\n        throw \"bottom\"\n    }\n    F n - 1\n}\nF 3")]
    [InlineData("throw [1, 2]")]
    [InlineData("using Jyuno\nxs = [3, 1, 2]\nxs.Sort { a, b =>\n    if a == 2 {\n        throw \"cmp\"\n    }\n    return a < b\n}")]
    public void UncaughtThrowMatches(string code) => J.Throws<JyunoThrownException>(code);

    [Fact]
    public void CallDepthLimitMatches() => J.Throws<JyunoLimitException>("long F { long n =>\n    return F n + 1\n}\nF 0");

    [Fact]
    public void CallDepthLimitZeroMatches()
    {
        // 상한 0은 함수를 부를수 없음 (JS도 0을 기본값 1000으로 바꾸지 않음)
        var e = J.Throws<JyunoLimitException>("long F { return 1 }\nJyuno.Console.WriteLine F" , rt => rt.CallDepthLimit = 0);
        Assert.Contains("(최대 0)" , e.Message);
    }

    [Fact]
    public void EveryLongHasOneShape()
    {
        // Native JS의 long은 2^53 미만이면 number, 그보다 크면 BigInt: 계산한 값과 글자로 읽은 값의 모양이 같아야 object의 ==가 맞음
        J.Lines("""
            using Jyuno
            bool same = true
            void Check { long r =>
                object a = r
                object b = (long)(BigInt.Parse $"{r}")
                if a != b {
                    same = false
                    Console.WriteLine $"다름: {r}"
                }
            }
            long max = 9007199254740991
            vs = [0L, 1L, -1L, 3L, max - 1, max, max + 1, max + 2, -max + 1, -max, -max - 1, -max - 2, 4611686018427387904L, 9223372036854775807L]
            unchecked {
                for x in vs {
                    Check (~x)
                    Check (-x)
                    for s in [0, 1, 31, 32, 53, 63] {
                        Check (x << s)
                        Check (x >> s)
                    }
                    for y in vs {
                        Check (x + y)
                        Check (x - y)
                        Check (x * y)
                        Check (x & y)
                        Check (x | y)
                        Check (x ^ y)
                        if y != 0 {
                            Check (x / y)
                            Check (x % y)
                        }
                    }
                }
            }
            Console.WriteLine same
            Console.WriteLine (~max)
            Console.WriteLine (~(-max))
            Console.WriteLine (~(~max) == max)
            """ , "true" , "-9007199254740992" , "9007199254740990" , "true");
    }

    [Fact]
    public void StructFieldsOfLibraryTypesAreCompared()
    {
        // 날짜처럼 .NET에서 값 타입인 것은 내용으로, 컬렉션은 같은 객체인지로 (구조체끼리의 ==, object의 ==, Contains, HashSet 모두)
        J.Lines("""
            using Jyuno
            struct Event { DateTime at, TimeSpan? length =>
                At = at
                Length = length
            }
            struct Pair { Tuple<int, DateTime> t, KeyValuePair<string, double> p =>
                T = t
                P = p
            }
            struct Any { object v => V = v }
            struct Items { List<int> l => L = l }
            DateTime Day { int year => return DateTime.New year 1 1 0 0 0 }
            a = Event (Day 2026) (TimeSpan.FromHours 1.0)
            b = Event (Day 2026) (TimeSpan.FromHours 1.0)
            c = Event (Day 2027) (TimeSpan.FromHours 1.0)
            d = Event (Day 2026) null
            object oa = a
            object ob = b
            Console.WriteLine $"{a == b} {a != b} {a == c} {a == d} {d == (Event (Day 2026) null)} {oa == ob}"
            HashSet<Event> set = HashSet.New
            for e in [a, b, c, d] { set.Add e }
            Console.WriteLine $"{[c, a].Contains b} {[c, a].IndexOf b} {set.Count}"
            Dictionary<string, double> prices = ["x": 1.5]
            for p in prices {
                for q in prices {
                    Console.WriteLine $"{(Pair (Tuple.Create 1 (Day 2026)) p) == (Pair (Tuple.Create 1 (Day 2026)) q)} {(Pair (Tuple.Create 1 (Day 2026)) p) == (Pair (Tuple.Create 2 (Day 2026)) q)}"
                }
            }
            Console.WriteLine $"{(Any (Day 2026)) == (Any (Day 2026))} {(Any (Day 2026)) == (Any (Day 2027))}"
            xs = [1, 2]
            Console.WriteLine $"{(Items xs) == (Items xs)} {(Items xs) == (Items [1, 2])}"
            """ , "true false false false true true" , "true 1 3" , "true false" , "true false" , "true false");
    }

    [Fact]
    public void NaNStructKeysAreNeverEqual()
    {
        // 구조체의 실수 필드는 ==로 비교하므로 NaN이 든 구조체 키는 자신과도 다름 (.NET의 Dictionary, HashSet과 Native JS가 같음)
        J.Lines("""
            using Jyuno
            struct P { X = 0.0 }
            nan = 0.0 / 0.0
            P a
            a.X = nan
            P b
            b.X = nan
            HashSet<P> s
            Console.WriteLine (s.Add a)
            Console.WriteLine (s.Add b)
            Console.WriteLine (s.Add a)
            Console.WriteLine s.Count
            Console.WriteLine (s.Contains a)
            Dictionary<P, int> d = [:]
            d[a] = 1
            d[b] = 2
            Console.WriteLine d.Count
            Console.WriteLine (d.ContainsKey a)
            HashSet<double> hd
            hd.Add nan
            hd.Add nan
            Console.WriteLine hd.Count
            """ , "true" , "true" , "true" , "3" , "false" , "2" , "false" , "1");
    }

    [Fact]
    public void GeneratedFileRunsWithNode()
    {
        if (JsRunner.Node is null)
            return;
        var js = J.NewRuntime().GenerateJavaScript("using Jyuno\nConsole.WriteLine (Console.ReadLine + \"!\")\nreturn 3");
        var r = JsRunner.Run(js , "hi\n");
        Assert.Equal("ok" , r.Status);
        Assert.Equal("hi!\n" , r.Output);
        Assert.Equal("3" , r.Text);
    }

    [Fact]
    public void GlobalNameOption()
    {
        var js = J.NewRuntime().GenerateJavaScript("return 1" , null , new JavaScriptOptions { GlobalName = "Plugin" , Node = false });
        Assert.Contains("var Plugin = (function" , js);
        Assert.DoesNotContain("require.main" , js);
    }

    [Theory]
    [InlineData("using Jyuno\nt = Thread { }\nt.Run" , "스레드를")]
    [InlineData("decimal d = 1.5m\nreturn d" , "decimal을")]
    public void UnsupportedFeaturesAreCompileTimeErrors(string code , string what)
    {
        var rt = J.NewRuntime().AddLibrary(JyunoLibrary.Thread);
        var e = Assert.Throws<JyunoException>(() => rt.GenerateJavaScript(code));
        Assert.Equal($"Native JS에서는 {what} 쓸수 없습니다." , e.Message);
    }

    [Fact]
    public void HostFunctionsComeFromIo()
    {
        if (JsRunner.Node is null)
            return;
        var rt = J.NewRuntime();
        rt.AddFunction("Game.Score" , (Func<long , long>)(x => x * 2));
        var js = rt.GenerateJavaScript("using Jyuno\nConsole.WriteLine (Game.Score 21)" , null , new JavaScriptOptions { Node = false });
        var dir = Path.Combine(Path.GetTempPath() , "jyuno-js-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir , "p.js") , js);
            File.WriteAllText(Path.Combine(dir , "main.js") , """
                const P = require('./p.js');
                let out = '';
                const r = P.run({ write: (t) => { out += t; }, readLine: () => null, host: { 'Game.Score': (x) => x * 2 } });
                process.stdout.write(r.status + ':' + out);
                const r2 = P.run({ write: () => { }, readLine: () => null });
                process.stdout.write('|' + r2.status + ':' + r2.message);
                """);
            var psi = new System.Diagnostics.ProcessStartInfo(JsRunner.Node , "main.js") { WorkingDirectory = dir , RedirectStandardOutput = true , UseShellExecute = false , StandardOutputEncoding = System.Text.Encoding.UTF8 };
            using var p = System.Diagnostics.Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            Assert.Equal("ok:42\n|host:호스트 함수 'Game.Score'이(가) 없습니다." , output);
        }
        finally
        {
            Directory.Delete(dir , true);
        }
    }
}

/// <summary>표준 라이브러리의 함수가 Native JS 런타임에도 있는지 (이름_매개변수 수)</summary>
public class NativeJsLibraryTests
{
    [Fact]
    public void ArrayModuleIsInRuntime()
    {
        if (JsRunner.Node is null)
            return;
        using var stream = typeof(Runtime).Assembly.GetManifestResourceStream("Jyuno.Aot.jyuno-runtime.js")!;
        string runtime = new StreamReader(stream).ReadToEnd();
        string path = Path.Combine(Path.GetTempPath() , "jyuno-runtime-keys-" + Environment.ProcessId + ".js");
        File.WriteAllText(path , runtime + "\nprocess.stdout.write(JSON.stringify(Object.fromEntries(Object.entries($.L).map(([k, v]) => [k, Object.keys(v)]))));\n");
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo(JsRunner.Node , $"\"{path}\"") { RedirectStandardOutput = true , UseShellExecute = false };
            using var p = System.Diagnostics.Process.Start(psi)!;
            string json = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            var keys = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string , string[]>>(json)!;
            var missing = new List<string>();
            var classes = new[] {
                typeof(Library.ArrayLibrary) , typeof(Library.ArrayRefLibrary) , typeof(Library.ArrayRandomLibrary) ,
                typeof(Library.RangeLibrary) , typeof(Library.TupleLibrary) , typeof(Library.ListLibrary) ,
            };
            foreach (var cls in classes)
            {
                foreach (var m in cls.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
                {
                    var ps = m.GetParameters();
                    int count = ps.Length - (ps.Length > 0 && ps[0].ParameterType == typeof(ExecContext) ? 1 : 0);
                    string key = $"{m.Name}_{count}";
                    if (!keys.TryGetValue(cls.Name , out var names) || !names.Contains(key))
                        missing.Add($"{cls.Name}.{key}");
                }
            }
            Assert.Empty(missing);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
