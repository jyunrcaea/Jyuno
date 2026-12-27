namespace Jyuno.Tests;

/// <summary>Jyuno로 Jyuno의 컴파일러를 구현해 보면서 찾은 문제들 (네 방식 모두)</summary>
public class SelfHostTests
{
    // 자신을 두번씩 담은 객체: 글로 바꾸면 2의 거듭제곱으로 길어짐
    const string doubling = """
        using Jyuno
        class N { N? next =>
            N? A = next
            N? B = next
        }
        N? n = null
        repeat 60 { n = N n }

        """;

    [Fact]
    public void ThrownValueIsShownOnlyWhenMessageIsRead()
    {
        J.Lines(doubling + """
            try { throw n } catch e { Console.WriteLine "caught" }
            try { throw [1, 2] } catch e { Console.WriteLine e.Message }
            """ , "caught" , "[1, 2]");
    }

    [Theory]
    [InlineData("try {\n    throw n\n} catch e {\n    Console.WriteLine e.Message.Length\n}")]
    [InlineData("throw n")]
    [InlineData("Console.WriteLine n")]
    [InlineData("s = \"n = \" + n\nConsole.WriteLine s.Length")]
    [InlineData("xs = [n, n]\ns = String.Join \", \" xs\nConsole.WriteLine s.Length")]
    public void ShowingValueStopsAtStringLimit(string code)
    {
        var e = J.Throws<JyunoLimitException>(doubling + code , rt => rt.MaxStringLength = 100_000);
        Assert.Contains("100000" , e.Message.Replace("," , ""));
    }

    [Fact]
    public void ShowingValueStopsAtMemoryLimit() =>
        J.Throws<JyunoLimitException>(doubling + "Console.WriteLine n" , rt => rt.MemoryLimit = 4_000_000);

    [Fact]
    public void ReadLineIsNullAtEnd()
    {
        const string code = """
            using Jyuno
            int lines = 0
            while true {
                line = Console.ReadLine
                if line == null { break }
                lines += 1
                Console.WriteLine "[" + line.Trim + "]"
            }
            Console.WriteLine lines
            Console.WriteLine (Console.ReadLine ?? "end")
            f = :Console.ReadLine
            Console.WriteLine f == null
            """;
        Assert.Equal("[a]\n[]\n[b]\n3\nend\ntrue\n" , J.Output(code , input: "a\n\nb"));
        J.CompileErrorContains("Jyuno.Console.WriteLine Jyuno.Console.ReadLine.Length" , "null일수 있는 값('string?')의 멤버는 '?.Length'로 쓰거나 null을 먼저 확인하세요.");
        J.CompileErrorContains(J.Strict , "string s = Jyuno.Console.ReadLine" , "'x ?? 기본값'");
    }

    static readonly Dictionary<string , string> files = new()
    {
        ["shapes.uno"] = """
            import "base.uno"
            namespace Shapes {
                class Box { int side => base = Shape
                    int Side = side
                }
                class Pair<T> { T a, T b =>
                    T A = a
                    T B = b
                }
            }
            """,
        ["base.uno"] = """
            class Shape { }
            enum Color { Red, Blue }
            """
    };

    static void withFiles(Runtime rt) => rt.Import = ImportPolicy.Loader(req => files.TryGetValue(Path.GetFileName(req.FullPath) , out var s) ? s : null);

    [Fact]
    public void ImportedTypesDeclareFunctions()
    {
        // 불러온 파일의 타입을 반환 타입, 매개변수, 변수, 배열에 그대로 씀
        Assert.Equal("3\n2\n1\n1\ntrue\n4\n" , J.Output("""
            using Jyuno
            using Shapes
            import "shapes.uno"
            import "base.uno"
            Box Make { int n => return Box n }
            Pair<int> Two { return Pair 1 2 }
            Shapes.Box[] Many { return [Make 1, Make 4] }
            Color Other { Color c => return c == Color.Red ? Color.Blue : Color.Red }
            Console.WriteLine (Make 3).Side
            Console.WriteLine Two.B
            Box first = Many[0]
            Console.WriteLine first.Side
            Console.WriteLine (Other Color.Red)
            Box[] all = Many
            Shapes.Box? none = null
            Console.WriteLine none == null
            Console.WriteLine all[1].Side
            """ , withFiles));
    }

    [Fact]
    public void ThrowInsideSortKeepsValue()
    {
        J.Lines("""
            using Jyuno
            class Stop { int code => int Code = code }
            int[] xs = [3, 1, 2]
            List<int> ys = [3, 1, 2]
            try { xs.Sort { int a, int b => throw Stop 7 } } catch e { Console.WriteLine e.Value }
            try { ys.Sort { a, b =>
                if a == 2 { throw "두" }
                return a < b
            } } catch e { Console.WriteLine e.Message }
            try { Console.WriteLine (xs.SortBy { x =>
                if x == 1 { throw 5 }
                return x
            }) } catch e { Console.WriteLine e.Value }
            """ , "Stop { Code = 7 }" , "두" , "5");
        var thrown = J.Throws<JyunoThrownException>("using Jyuno\nxs = [2, 1]\nxs.Sort { a, b =>\n    throw 7\n}");
        Assert.Equal(4 , thrown.Line);
    }

    [Fact]
    public void SortIsStableAndHandlesBadComparers()
    {
        J.Lines("""
            using Jyuno
            words = ["bb", "a", "cc", "dd", "b", "aa"]
            Console.WriteLine (words.SortBy { w => w.Length })
            xs = [5, 3, 1, 4, 2]
            Console.WriteLine (xs.SortWith { a, b => 1 })
            Console.WriteLine (xs.SortDescending)
            """ , "[a, b, bb, cc, dd, aa]" , "[5, 3, 1, 4, 2]" , "[5, 4, 3, 2, 1]");
    }

    [Theory]
    [InlineData("double z = 0\nConsole.WriteLine (Math.Sign (z / z))" , "NaN의 부호는 정할수 없습니다.")]
    [InlineData("class A { }\nA[] xs = [A, A]\nxs.Sort" , "크기를 비교할수 없는 값입니다. ('A'에 'bool operator<'를 정의하면 비교할수 있습니다)")]
    public void MessagesAreKorean(string code , string message) => Assert.Equal(message , J.Throws<JyunoException>("using Jyuno\n" + code).Message);

    [Fact]
    public void EmptyListAsArgument()
    {
        J.Lines("""
            using Jyuno
            int Count { int[] xs, int k => return xs.Length + k }
            Console.WriteLine (Count [1] 5)
            Console.WriteLine (Count [] 5)
            class Item { int V = 1 }
            Item[] none = []
            Console.WriteLine none.Length
            """ , "6" , "5" , "0");
    }

    [Fact]
    public void ConstructorCallAsWholeBody()
    {
        // 본문이 'Tok k' 뿐이면 변수 선언이 아니라 생성자 호출
        J.Lines("""
            using Jyuno
            class Tok { int kind => int Kind = kind }
            Tok Make { int k => Tok k }
            f = { int k => Tok k }
            Console.WriteLine (Make 3).Kind
            Console.WriteLine (f 4).Kind
            int Declared { int k =>
                Tok t
                return t.Kind + k
            }
            """ , "3" , "4");
    }

    const string family = """
        using Jyuno
        interface INamed { string Name { } }
        class X { int V = 1 }
        class A { base = X }
        class B { base = X }
        class C { this INamed
            string Name { return "c" }
        }
        class D { this INamed
            string Name { return "d" }
        }

        """;

    [Fact]
    public void ConditionalOfSiblingClasses()
    {
        J.Lines(family + """
            X Pick { bool c => return c ? A : B }
            INamed Named { bool c => return c ? C : D }
            object Any { bool c => return c ? A : "문자열" }
            Console.WriteLine (Pick true)
            Console.WriteLine (Named false).Name
            Console.WriteLine (Any false)
            x = 1 > 2 ? A : B
            Console.WriteLine x.V
            y = 1 > 2 ? C : D
            Console.WriteLine y.Name
            z = switch 3 [ 1 => A, 2 => X, B ]
            Console.WriteLine z
            A? a = null
            X r = a ?? B
            Console.WriteLine r
            a = A
            Console.WriteLine (a ?? B)
            B? b = null
            both = true ? b : a
            Console.WriteLine both == null
            """ , "A { V = 1 }" , "d" , "문자열" , "1" , "d" , "B { V = 1 }" , "B { V = 1 }" , "A { V = 1 }" , "true");
        J.CompileErrorContains(family + "x = true ? A : C" , "조건 연산자의 두 값의 타입 'A'와(과) 'C'이(가) 맞지 않습니다.");
    }

    [Fact]
    public void LambdaForNullableFunction()
    {
        J.Lines("""
            using Jyuno
            class Box { Func<int, int>? F = null }
            b = Box
            b.F = { x => x + 1 }
            Func<int, int>? g = { x => x * 2 }
            int Apply { Func<int, int>? h, int v => return h == null ? v : (h v) }
            Console.WriteLine (b.F! 4)
            if g != null { Console.WriteLine (g 4) }
            Console.WriteLine (Apply { q => q * 10 } 4)
            Console.WriteLine (Apply null 4)
            Func<int, int, int>? add = :Add
            Console.WriteLine (add! 2 3)
            """ , "5" , "8" , "40" , "4" , "5");
    }

    [Theory]
    [InlineData("int a = 1\n\ndecimal d = 1.5m\nreturn d" , 3 , "decimal을")]
    [InlineData("class A {\n    int X = 1\n    decimal Y = 2\n}\na = A" , 3 , "decimal을")]
    [InlineData("void F { int x =>\n    y = 1\n    z = (decimal)x\n}\nF 1" , 3 , "decimal을")]
    [InlineData("f = { int x =>\n    y = x\n    return (decimal)y > 1m\n}\nx = f 1" , 3 , "decimal을")]
    [InlineData("x = 1\nimport (\"a\" + x + \".uno\")" , 2 , "경로를 실행 중에 정하는 import를")]
    public void NativeJsUnsupportedHasLine(string code , int line , string what)
    {
        var e = Assert.Throws<JyunoException>(() => J.NewRuntime().GenerateJavaScript(code , "/a/main.uno"));
        Assert.Equal($"Native JS에서는 {what} 쓸수 없습니다." , e.Message);
        Assert.Equal(line , e.Line);
        Assert.Equal("/a/main.uno" , e.File);
    }

    [Theory]
    [InlineData("bool B { int n => return Even n && n > 2 }" , "'(Even x) && ...'")]
    [InlineData("string S { int n => return Even n ? \"짝수\" : \"홀수\" }" , "'(Even x) ? ...'")]
    public void CallBeforeOperatorHint(string code , string hint)
    {
        const string even = "bool Even { int n => return n % 2 == 0 }\n";
        J.CompileErrorContains(even + code , hint);
        J.Lines(even + """
            string S { int n => return (Even n) && n > 2 ? "큰 짝수" : "그 외" }
            Jyuno.Console.WriteLine (S 4)
            """ , "큰 짝수");
    }

    [Fact]
    public void EmptyIfInNestedTry()
    {
        // 할 일이 없는 if가 겹친 try의 처음에 있으면 .NET 11의 JIT(clrjit)가 죽어서 프로세스가 끝났음
        J.Lines("""
            using Jyuno
            int F { int n =>
                try {
                    if (n + 3) > 1 { }
                    try {
                        Console.WriteLine "본문"
                    } catch e {
                    } finally {
                    }
                } finally {
                }
                return n
            }
            Console.WriteLine (F 4)
            """ , "본문" , "4");
    }
}
