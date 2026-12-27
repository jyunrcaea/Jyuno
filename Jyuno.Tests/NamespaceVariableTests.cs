namespace Jyuno.Tests;

/// <summary>네임스페이스 안의 변수: 전역 변수처럼 하나만 있고, 안에서는 짧은 이름, 밖에서는 'Ns.x'</summary>
public class NamespaceVariableTests
{
    [Fact]
    public void DeclareReadAndAssign()
    {
        J.Lines("""
            namespace Game {
                int score = 10
                auto name = "hero"
                level = 1
                int hits
                void Add { int n => score += n }
                string Show { return name + " " + score + " " + level }
            }
            Jyuno.Console.WriteLine Game.Show
            Game.Add 5
            Game.score *= 2
            Game.level = Game.level + 1
            Jyuno.Console.WriteLine Game.Show
            Jyuno.Console.WriteLine Game.score
            Jyuno.Console.WriteLine Game.hits
            """ , "hero 10 1" , "hero 30 2" , "30" , "0");
    }

    [Fact]
    public void ShortNameInsideAndNestedNamespaces()
    {
        J.Lines("""
            namespace Outer {
                count = 1
                namespace Inner {
                    count = 100
                    int Get { return count }
                }
                int Get { return count + Inner.count }
                void Bump { count += 1; Inner.count += 10 }
            }
            Outer.Bump
            Jyuno.Console.WriteLine Outer.Get
            Jyuno.Console.WriteLine Outer.Inner.Get
            Jyuno.Console.WriteLine Outer.Inner.count
            """ , "112" , "110" , "110");
    }

    [Fact]
    public void SameNameAsGlobalIsSeparate()
    {
        // 네임스페이스 안의 'x = 값'은 바깥 전역 변수에 대입하지 않고 네임스페이스의 변수를 만듦
        J.Lines("""
            x = 1
            namespace A {
                x = 2
                int Read { return x }
            }
            Jyuno.Console.WriteLine x
            Jyuno.Console.WriteLine A.x
            Jyuno.Console.WriteLine A.Read
            """ , "1" , "2" , "2");
    }

    [Fact]
    public void InitializersRunInOrderAtTheNamespace()
    {
        // 값은 실행이 네임스페이스 블록에 왔을 때 위에서부터 넣음 (함수가 그 전에 읽으면 기본값, 최상위 코드가 읽으면 컴파일 오류)
        J.Lines("""
            void Log { string s => Jyuno.Console.WriteLine s }
            void Before { => Log ("before " + Cfg.size) }
            Before
            namespace Cfg {
                int size = 4
                int area = size * size
                int Twice { return size * 2 }
                int twice = Twice
            }
            Log ("after " + Cfg.size + " " + Cfg.area + " " + Cfg.twice)
            """ , "before 0" , "after 4 16 8");
    }

    [Fact]
    public void UsesGlobalsAndConstsAndMergedNamespaces()
    {
        J.Lines("""
            base0 = 3
            namespace M {
                const K = 5
                int value = base0 * K
            }
            namespace M {
                List<int> items = [1, 2]
                void Push { int v => items.Add v }
            }
            M.Push M.value
            Jyuno.Console.WriteLine M.items.Count
            Jyuno.Console.WriteLine M.items[2]
            """ , "3" , "15");
    }

    [Fact]
    public void StructAndLambdaValues()
    {
        J.Lines("""
            struct Vec { int x =>
                X = x
            }
            namespace World {
                Vec origin = Vec 0
                auto scale = { int v => v * 3 }
                void Move { origin.X += 2 }
            }
            World.Move
            World.Move
            Jyuno.Console.WriteLine World.origin.X
            Jyuno.Console.WriteLine (World.scale 4)
            """ , "4" , "12");
    }

    [Fact]
    public void UsingBringsShortName()
    {
        J.Lines("""
            using Stats
            namespace Stats { hits = 0 }
            hits += 3
            Stats.hits += 1
            Jyuno.Console.WriteLine hits
            """ , "4");
    }

    [Theory]
    [InlineData("namespace A { int x = 1\nint x = 2 }" , "이미")]
    [InlineData("namespace A { void x { }\nint x = 1 }" , "이미")]
    [InlineData("namespace A { private int x = 1 }" , "private")]
    [InlineData("namespace A { x += 1 }" , "네임스페이스 안에는")]
    [InlineData("namespace A { Jyuno.Console.WriteLine 1 }" , "네임스페이스 안에는")]
    [InlineData("namespace A { int x = \"a\" }" , "x")]
    [InlineData("namespace A { const K = 1 }\nA.K = 2" , "상수")]
    [InlineData("namespace N { int x = 1 }\nconstexpr int F { return N.x }\ny = F" , "전역 변수")]
    public void Errors(string code , string text) => J.CompileErrorContains(code , text);

    [Fact]
    public void DottedNamespaceName()
    {
        J.Lines("namespace A.B { v = 7 }\nnamespace A { int W { return B.v * 2 } }\nJyuno.Console.WriteLine A.W" , "14");
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void Repl(ExecutionMode mode)
    {
        var repl = J.NewRuntime().CreateRepl(mode);
        repl.Execute("namespace N { int x = 1 }");
        repl.Execute("void Bump { N.x += 1 }");
        repl.Execute("Bump");
        Assert.Equal(2 , Convert.ToInt32(repl.Execute("N.x")));
        // 다른 선언처럼 뒤의 조각이 다시 선언할수 있음
        repl.Execute("namespace N { string x = \"s\" }");
        Assert.Equal("s" , repl.Execute("N.x"));
        Assert.Throws<JyunoCompileException>(() => repl.Execute("namespace N { int y = \"bad\" }"));
        repl.Execute("namespace N { y = 3 }");
        Assert.Equal(3L , Convert.ToInt64(repl.Execute("N.y")));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void HostGetAndSetByDottedName(ExecutionMode mode)
    {
        var script = J.NewRuntime().Compile("""
            namespace Game { long total = 1 }
            void Bump { Game.total += 10 }
            Bump
            """ , null , mode);
        script.Run();
        Assert.Equal(11L , script.GetGlobal("Game.total"));
        script.SetGlobal("Game.total" , 5L);
        Assert.Equal(5L , script.GetGlobal("Game.total"));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void RunResetsNamespaceVariables(ExecutionMode mode)
    {
        var script = J.NewRuntime().Compile("namespace N { count = 0 }\nN.count += 1\nreturn N.count" , null , mode);
        Assert.Equal(1L , Convert.ToInt64(script.Run()));
        Assert.Equal(1L , Convert.ToInt64(script.Run()));
    }

    [Fact]
    public void ImportedFileNamespaceVariable()
    {
        var d = Path.Combine(Path.GetTempPath() , "jyuno-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d , "lib.uno") , """
            namespace Lib {
                int calls = 0
                void Hit { calls += 1 }
            }
            """);
        var output = J.Output("""
            import "lib.uno"
            Lib.Hit
            Lib.Hit
            Lib.calls += 10
            Jyuno.Console.WriteLine Lib.calls
            """ , rt => rt.Import = ImportPolicy.Directories(d) , file: Path.Combine(d , "main.uno"));
        Assert.Equal("12\n" , output);
    }
}
