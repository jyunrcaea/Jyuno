namespace Jyuno.Tests;

/// <summary>선언(auto나 타입을 적은 변수)은 언제나 지역 변수. 선언하지 않은 이름에 대입하면 전역 변수가 바뀜</summary>
public class LocalDeclarationTests
{
    [Fact]
    public void InFunctions()
    {
        J.Lines("""
            using Jyuno
            total = 100
            int Auto { int n =>
                auto total = n
                total += 1
                return total
            }
            int Typed { int n =>
                int total = n
                total += 1
                return total
            }
            int Assign { int n =>
                total = n
                return total
            }
            int Both { int n =>
                int total = n
                ::total += total
                return total
            }
            Console.WriteLine [Auto 1, total]
            Console.WriteLine [Typed 2, total]
            Console.WriteLine [Assign 3, total]
            Console.WriteLine [Both 4, total]
            """ , "[2, 100]" , "[3, 100]" , "[3, 3]" , "[4, 7]");
    }

    [Fact]
    public void InLambdas()
    {
        J.Lines("""
            using Jyuno
            total = 100
            f = { int n =>
                int total = n
                total += 1
                return total
            }
            void Run {
                g = { int n =>
                    auto total = n * 2
                    return total
                }
                Console.WriteLine [g 3, total]
            }
            Console.WriteLine [f 3, total]
            Run
            """ , "[4, 100]" , "[6, 100]");
    }

    [Fact]
    public void InMethodsAndNamespaces()
    {
        J.Lines("""
            using Jyuno
            namespace Game {
                int score = 1
                int Local { int n =>
                    int score = n
                    score += 1
                    return score
                }
                void Set { int n => score = n }
            }
            class Player {
                int Hp = 3
                int Local {
                    int Hp = 10
                    Hp += 1
                    this.Hp -= 1
                    return Hp
                }
                void Set { Hp = 9 }
            }
            Console.WriteLine [Game.Local 5, Game.score]
            Game.Set 7
            Console.WriteLine Game.score
            p = Player
            Console.WriteLine [p.Local, p.Hp]
            p.Set
            Console.WriteLine p.Hp
            """ , "[6, 1]" , "7" , "[11, 2]" , "9");
    }

    [Fact]
    public void InTopLevelBlocks()
    {
        // 최상위의 블록 안에서 선언한 변수도 그 블록의 지역 변수 (바깥의 같은 이름은 그대로)
        J.Lines("""
            using Jyuno
            hp = 3
            if hp == 3 {
                int hp = 10
                hp += 1
                Console.WriteLine hp
            }
            repeat 2 {
                auto hp = "s"
                hp += "t"
                Console.WriteLine hp
            }
            for i in [1, 2] {
                int hp = i
                hp *= 10
                Console.WriteLine hp
            }
            try {
                int hp = 1
                throw "x"
            } catch e {
                int hp = 9
                Console.WriteLine hp
            }
            switch hp [
                3 {
                    int hp = 4
                    Console.WriteLine hp + 1
                }
                { Console.WriteLine "else" }
            ]
            while hp > 1 {
                hp -= 1
                int left = hp
                Console.WriteLine left
            }
            Console.WriteLine hp
            """ , "11" , "st" , "st" , "10" , "20" , "9" , "5" , "2" , "1" , "1");
    }

    [Fact]
    public void SiblingBlocks()
    {
        // 최상위의 형제 블록은 같은 이름을 다른 타입으로 선언해도 되고, 블록 안의 람다가 그 변수를 봄
        J.Lines("""
            using Jyuno
            total = 100
            for i in [0, 1] {
                int total = i
                add = { int n => total += n }
                add 5
                Console.WriteLine total
            }
            if total == 100 { int t = 1
                Console.WriteLine t }
            if total == 100 { string t = "one"
                Console.WriteLine t }
            Console.WriteLine total
            """ , "5" , "6" , "1" , "one" , "100");
    }

    [Theory]
    // 선언보다 먼저 쓰거나 대입 (같은 이름의 전역 변수가 있어도 없어도 같음)
    [InlineData("void F {\n    total = 5\n    int total = 3\n}" , 3)]
    [InlineData("void F {\n    Jyuno.Console.WriteLine total\n    int total = 3\n}" , 2)]
    [InlineData("void F {\n    total += 1\n    auto total = 3\n}" , 2)]
    [InlineData("f = {\n    total = 5\n    int total = 3\n}" , 3)]
    [InlineData("if 1 < 2 {\n    total = 5\n    int total = 3\n}" , 3)]
    // 처음 값에 자기 자신
    [InlineData("void F {\n    int total = total + 1\n}" , 2)]
    [InlineData("void F {\n    auto total = total\n}" , 2)]
    public void UseBeforeDeclaration(string code , int line)
    {
        foreach (var globals in new[] { "" , "total = 100\n" })
        {
            var e = J.CompileError(globals + code);
            Assert.Contains("'total'" , e.Message);
            Assert.Equal(line + globals.Count(c => c == '\n') , e.Line);
        }
    }

    [Fact]
    public void Hints()
    {
        // 바깥의 같은 이름을 쓰려고 했다면 그 방법을 알려 줌
        J.CompileErrorContains("total = 1\nvoid F {\n    total = 5\n    int total = 3\n}" , "::total");
        J.CompileErrorContains("class P {\n    int hp = 1\n    void F {\n        hp = 5\n        int hp = 3\n    }\n}" , "this.hp");
        J.CompileErrorContains("namespace Game {\n    int hp = 1\n    void F {\n        hp = 5\n        int hp = 3\n    }\n}" , "Game.hp");
    }

    [Fact]
    public void BlockLocalsEndWithTheBlock()
    {
        J.CompileErrorContains("if 1 < 2 { int t = 3 }\nJyuno.Console.WriteLine t" , "'t'");
        J.CompileErrorContains("if 1 < 2 { int t = 3 }\nvoid F { Jyuno.Console.WriteLine t }\nF" , "'t'");
        // 블록에서 선언하지 않은 이름은 지금처럼 전역 변수
        J.Lines("if 1 < 2 { t = 3 }\nvoid F { Jyuno.Console.WriteLine t }\nF" , "3");
    }

    [Fact]
    public void AddingGlobalsKeepsMeaning()
    {
        // 함수의 뜻이 밖의 이름에 따라 바뀌지 않음
        const string function = """

            long Sum { long[] xs =>
                auto total = 0
                for x in xs {
                    long count = x
                    total += count
                }
                return total
            }
            Jyuno.Console.WriteLine (Sum [1, 2, 3])
            """;
        foreach (var globals in new[] { "" , "total = 5" , "total = \"a\"\ncount = [1]" , "void total { }\nconst count = 3" })
        {
            J.Lines(globals + function , "6");
            J.Lines(function + "\n" + (globals.StartsWith("void") ? "" : globals) , "6");
        }
    }

    [Fact]
    public void Repl()
    {
        foreach (var mode in J.Modes)
        {
            var repl = J.NewRuntime().CreateRepl(mode);
            repl.Execute("total = 1");
            repl.Execute("if total == 1 { int total = 5\n total += 1 }");
            Assert.Equal(1L , repl.Execute("total"));
            repl.Execute("void F { auto total = 9\n total += 1 }\nF");
            Assert.Equal(1L , repl.Execute("total"));
            Assert.Throws<JyunoCompileException>(() => repl.Execute("void G { total = 2\n int total = 3 }"));
            repl.Execute("void G { total = 2 }\nG");
            Assert.Equal(2L , repl.Execute("total"));
        }
    }
}
