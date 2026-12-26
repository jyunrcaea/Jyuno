namespace Jyuno.Tests;

/// <summary>컴파일은 되지만 잘못 쓴 것 같은 코드의 경고</summary>
public class WarningTests
{
    static string[] warnings(string code)
        => J.NewRuntime().Compile("using Jyuno\n" + code , "test.uno").Warnings.Select(w => $"{w.Line - 1}:{w.Column} {w.Message}").ToArray();

    [Theory]
    [InlineData("int count = 0\nvoid F { cuont = 5 }\nF" , "2:10" , "cuont" , "count")]
    [InlineData("int count = 0\nvoid F { Count = 5 }\nF" , "2:10" , "Count" , "count")]
    [InlineData("int count = 0\nvoid F { counts = 5; counts = 6 }\nF" , "2:10" , "counts" , "count")]
    [InlineData("class P {\n int Health = 3\n void Hit { Helth = Health - 1 }\n}\np = P\np.Hit" , "3:13" , "Helth" , "Health")]
    [InlineData("class P {\n int H = 0\n int Health, get { return H }, set { v => H = v }\n void Hit { health = 1 }\n}\np = P\np.Hit" , "4:13" , "health" , "Health")]
    [InlineData("void F { items = 3; h = { => itmes = 4 }; h; Console.WriteLine items }\nF" , "1:30" , "itmes" , "items")]
    [InlineData("namespace Game { int score = 0\n void F { scroe = 1 } }\nGame.F" , "2:11" , "scroe" , "score")]
    [InlineData("int count = 0\nh = { => cuont = 5 }\nh" , "2:10" , "cuont" , "count")]
    public void NewVariableNamedLikeAnother(string code , string at , string name , string like)
        => Assert.Equal(new[] { $"{at} '{name}'은(는) 여기서 새로 만든 지역 변수인데 읽는 곳이 없습니다. '{like}'을(를) 쓰려던 것이 아닌지 확인하세요." } , warnings(code));

    [Theory]
    // 읽음
    [InlineData("int count = 0\nvoid F { counts = 5; Console.WriteLine counts }\nF")]
    // 비슷한 이름이 없음
    [InlineData("int count = 0\nvoid F { total = 5 }\nF")]
    // 숫자만 다름
    [InlineData("void F { x1 = 1; x2 = 2; abc1 = 1; abc2 = 1; abc = 3 }\nF")]
    // 짧은 이름
    [InlineData("int a = 0\nvoid F { b = 1; ab = 1; ac = 2 }\nF")]
    // 일부러 쓰지 않는 이름
    [InlineData("int count = 0\nvoid F { _count = 5 }\nF")]
    // 타입을 적은 선언
    [InlineData("int count = 0\nvoid F { int cuont = 5 }\nF")]
    // 최상위에서 만드는 변수
    [InlineData("count = 0\ncuont = 5")]
    // 전역 변수에 대입
    [InlineData("int count = 0\nvoid F { count = 5 }\nF")]
    public void NoWarningForNewVariable(string code) => Assert.Empty(warnings(code));

    [Theory]
    [InlineData("auto F { x => return x + bad }" , "1:26" , "bad" , "F")]
    [InlineData("auto F { x => Prnt x; return x }" , "1:15" , "Prnt" , "F")]
    [InlineData("T F<T> { T x => return Foo x }" , "1:24" , "Foo" , "F")]
    [InlineData("auto F { x => ::count = x; return x }" , "1:15" , "::count" , "F")]
    [InlineData("auto F { x => h = { y => y + w }; return h x }" , "1:30" , "w" , "F")]
    [InlineData("auto F { x => return $\"{x} {nmae}\" }" , "1:29" , "nmae" , "F")]
    [InlineData("class Q {\n int Value = 3\n auto Sum { a => return a + Vaule + Value }\n}\nQ" , "3:29" , "Vaule" , "Sum")]
    public void UnknownNameInUncalledAuto(string code , string at , string name , string function)
        => Assert.Equal(new[] { $"{at} '{name}'이(가) 정의되지 않았습니다. ('{function}'을(를) 부르는 곳이 없어서 나머지는 검사하지 않았습니다)" } , warnings(code));

    [Theory]
    [InlineData("auto F { x => a = x; List<int> l = [1]; b = l.Count; Func<int,int> f = { v => v + 1 }; for i in l { b = i }; try { b = 1 } catch e { Console.WriteLine e.Message }; return f b + G a }\nauto G { x => x }")]
    [InlineData("enum Color { Red, Green }\nauto F { c => return switch c [ Red => 1, 2 ] }")]
    [InlineData("auto F { x => return { y => y + x } }\nstring Name = \"a\"\nauto N { x => return Name + x }")]
    [InlineData("T Max<T> { T a, T b => return a > b ? a : b }\nT Id<T> { T a => return Max<T> a a }")]
    [InlineData("class P { int A = 1\n auto F { x => y = G x; return this.A + A + y }\n auto G { x => x } }\nP")]
    [InlineData("auto F { x => return Math.Max x 3 }")]
    public void NoWarningForKnownNames(string code) => Assert.Empty(warnings(code));

    [Fact]
    public void ReplWarns()
    {
        var repl = J.NewRuntime().CreateRepl();
        repl.Execute("auto F { x => return bad + x }");
        Assert.StartsWith("'bad'" , Assert.Single(repl.Warnings).Message);
        repl.Execute("int count = 0\nvoid G { cuont = 1 }");
        Assert.StartsWith("'cuont'" , Assert.Single(repl.Warnings).Message);
        repl.Execute("void H { cuont = 1; Prnt = 2 }");
        Assert.StartsWith("'cuont'" , Assert.Single(repl.Warnings).Message);
    }

    [Fact]
    public void WarningsDoNotStopCompiling()
    {
        var seen = new List<string>();
        var rt = J.NewRuntime();
        rt.OnWarning = d => seen.Add(d.Message);
        var script = rt.Compile("int count = 0\nvoid F { cuont = 5 }\nF\nreturn count");
        Assert.Equal(0 , script.Run());
        Assert.Single(seen);
    }
}
