namespace Jyuno.Tests;

/// <summary>값이 없을수 있는 변수를 읽으면 컴파일 오류 (C#의 definite assignment)</summary>
public class AssignedTests
{
    const string Maybe = "값이 없을수 있습니다", Before = "값을 넣기 전에는 읽을수 없습니다";

    static string body(string code) => "using Jyuno\nvoid F { bool c, int n =>\n    " + code.Replace("\n" , "\n    ") + "\n}\nF true 3";
    static string top(string code) => "using Jyuno\nbool c = 1 < 2\nint n = 3\n" + code;

    /// <summary>함수 안과 최상위에서 같은 규칙</summary>
    [Theory]
    [InlineData("if c { x = 5 }\nConsole.WriteLine x")]
    [InlineData("if false { x = 5 }\nConsole.WriteLine x")]
    [InlineData("if c { x = 5 } else { n = 4 }\nConsole.WriteLine x")]
    [InlineData("if c { x = 5 } else if n > 3 { x = 6 }\nConsole.WriteLine x")]
    [InlineData("while n > 0 {\n    x = n\n    n -= 1\n}\nConsole.WriteLine x")]
    [InlineData("while true {\n    if n > 2 { break }\n    x = 1\n}\nConsole.WriteLine x")]
    [InlineData("repeat n { x = 5 }\nConsole.WriteLine x")]
    [InlineData("for i in [1, 2] { x = i }\nConsole.WriteLine x")]
    [InlineData("try {\n    n = n / n\n    x = 5\n} catch e { n = 0 }\nConsole.WriteLine x")]
    [InlineData("try { x = 5 } finally { Console.WriteLine x }")]
    [InlineData("switch n [\n    1 => x = 2\n    2 => x = 3\n]\nConsole.WriteLine x")]
    [InlineData("ttl 1 { x = 5 }\nConsole.WriteLine x")]
    [InlineData("if c { x = 5 }\nx += 1")]
    [InlineData("if c { x = [1] }\nx[0] = 2")]
    [InlineData("if c { x = List.New }\nx.Add 2")]
    [InlineData("if c { x = \"a\" }\nConsole.WriteLine $\"{n} {x}\"")]
    public void MaybeUnassignedIsError(string code)
    {
        J.CompileErrorContains(body(code) , Maybe);
        J.CompileErrorContains(top(code) , Maybe);
    }

    [Theory]
    [InlineData("if c { x = 5 } else { x = 6 }\nConsole.WriteLine x" , "5")]
    [InlineData("if true { x = 5 }\nConsole.WriteLine x" , "5")]
    [InlineData("int x\nif !c { x = 5 }\nConsole.WriteLine x" , "0")]
    [InlineData("string s\nConsole.WriteLine (s + \"|\")" , "|")]
    [InlineData("while true {\n    x = n\n    if x < 9 { break }\n}\nConsole.WriteLine x" , "3")]
    [InlineData("while true {\n    if n > 2 {\n        x = 7\n        break\n    }\n    n += 1\n}\nConsole.WriteLine x" , "7")]
    [InlineData("while true {\n    try { break } finally { x = 8 }\n}\nConsole.WriteLine x" , "8")]
    [InlineData("try { x = 5 / n } catch e { x = 0 }\nConsole.WriteLine x" , "1")]
    [InlineData("try { n = 1 } finally { x = 5 }\nConsole.WriteLine x" , "5")]
    [InlineData("try { x = 5 } catch e { throw }\nConsole.WriteLine x" , "5")]
    [InlineData("switch n [\n    1 => x = 2\n    x = 3\n]\nConsole.WriteLine x" , "3")]
    [InlineData("for i in [1, 2] {\n    if i == 1 {\n        x = i\n    } else {\n        continue\n    }\n    Console.WriteLine x\n}" , "1")]
    [InlineData("lock { x = 5 }\nunchecked { y = x }\nConsole.WriteLine y" , "5")]
    [InlineData("if c { x = 5 }\nx = 6\nConsole.WriteLine x" , "6")]
    [InlineData("xs = [3, 4]\nConsole.WriteLine xs[^1]\nxs[^1] += n\nConsole.WriteLine xs" , "4 [3, 7]")]
    public void AssignedOnEveryPath(string code , string expected)
    {
        var lines = expected.Split(' ' , 2);
        J.Lines(body(code) , lines);
        J.Lines(top(code) , lines);
    }

    [Fact]
    public void ReturnAndThrowLeave()
    {
        J.Lines("""
            using Jyuno
            int F { int n =>
                if n > 0 { x = n } else if n == 0 { return -1 } else { throw "음수" }
                return x
            }
            Console.WriteLine (F 3)
            Console.WriteLine (F 0)
            """ , "3" , "-1");
    }

    [Theory]
    [InlineData("Console.WriteLine y\ny = 3")]
    [InlineData("Console.WriteLine y\nint y = 3")]
    [InlineData("Console.WriteLine y\nint y")]
    [InlineData("int z = y + 1\ny = 3")]
    [InlineData("Console.WriteLine Game.Score\nnamespace Game { Score = 3 }")]
    public void TopLevelReadBeforeAssignment(string code) => J.CompileErrorContains("using Jyuno\n" + code , Before);

    [Fact]
    public void FunctionsAndLambdasMayReadGlobalsAssignedLater()
    {
        // 언제 불리는지 모르므로 확인하지 않음: 대입하기 전이면 타입의 처음 값
        J.Lines("""
            using Jyuno
            void Show { => Console.WriteLine total }
            show = { => Console.WriteLine (total + 1) }
            Show
            show
            total = 7
            Show
            show
            """ , "0" , "1" , "7" , "8");
    }

    [Fact]
    public void LambdaCapturesNeedAValue()
    {
        J.CompileErrorContains(body("if c { x = 5 }\nf = { => x + 1 }\nConsole.WriteLine (f!)") , Maybe);
        J.Lines(body("if c { x = 5 } else { x = 6 }\nf = { => x + 1 }\nConsole.WriteLine (f!)") , "6");
        J.CompileErrorContains(body("f = { int v =>\n    if v > 1 { y = v }\n    return y\n}\nConsole.WriteLine (f 1)") , Maybe);
    }

    [Fact]
    public void EachVariableIsReportedOnce()
    {
        var errors = Assert.Throws<JyunoCompileException>(() => new Runtime().Compile("if 1 < 2 { x = 5 }\ny = x + x\nz = x\nreturn y + z")).Errors;
        var e = Assert.Single(errors);
        Assert.Equal((2, 5) , (e.Pos.Line, e.Pos.Column));
    }

    [Fact]
    public void ReplKeepsEarlierVariables()
    {
        var repl = new Runtime().CreateRepl();
        repl.Execute("if false { x = 5 }");
        Assert.Equal(0L , repl.Execute("x"));
        Assert.Throws<JyunoCompileException>(() => repl.Execute("if false { y = 5 }\ny"));
    }
}
