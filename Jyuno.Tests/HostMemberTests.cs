#nullable enable
using Jyuno.Library;

namespace Jyuno.Tests;

public interface INamed
{
    [JyunoMember] string Name { get; }
    [JyunoMember] string Greet(string who) => $"{who}님, {Name}입니다";
}

/// <summary>스크립트에 보이는 멤버를 표시한 호스트 클래스</summary>
public class Unit : INamed
{
    public int Reads;

    [JyunoMember] public int Hp { get; set; } = 10;
    [JyunoMember] public string Name { get; private set; } = "이름";
    [JyunoMember] public double Speed { get; init; } = 1.5;
    [JyunoMember] public long? Score { get; set; }
    [JyunoMember] public string? Title { get; set; }
    [JyunoMember] public Unit? Target { get; set; }
    [JyunoMember] public Unit Self { get { Reads++; return this; } }
    [JyunoMember] public Func<int , int> Rule { get; set; } = x => x + 1;
    [JyunoMember] public List<int> Items { get; } = new();
    [JyunoMember] public int Secret { private get; set; }
    [JyunoMember] public int Broken => throw new InvalidOperationException("호스트의 오류");
    [JyunoMember] public virtual string Kind => "유닛";
    [JyunoMember] public Point Place { get; set; } = new(1 , 2);

    [JyunoMember] public void Heal(int amount) => Hp += amount;
    [JyunoMember] public void Heal(int amount , string reason) { Hp += amount; Title = reason; }
    [JyunoMember] public int Damage(int amount , int armor = 3) { Hp -= amount - armor; return Hp; }
    [JyunoMember] public T Pick<T>(T a , T b) => Hp > 0 ? a : b;
    [JyunoMember] public int Apply(Func<int , int> f) => f(Hp);
    [JyunoMember] public void Fail() => throw new InvalidOperationException("호스트의 오류");

    // 표시하지 않은 것
    public string Password { get; set; } = "비밀";
    public void Delete() { }
}

public class Boss : Unit
{
    public override string Kind => "보스";
    [JyunoMember] public int Phase { get; set; } = 1;
    public new int Secret { get; set; }
}

public struct Point
{
    public Point(int x , int y) { X = x; Y = y; }
    [JyunoMember] public int X { get; set; }
    [JyunoMember] public int Y { get; set; }
    [JyunoMember] public int Sum(int more) => X + Y + more;
}

public class Pair<T>
{
    [JyunoMember] public T First { get; set; } = default!;
}

[JyunoNamespace("Game")]
[JyunoType(typeof(Unit))]
[JyunoType(typeof(Boss))]
[JyunoType(typeof(INamed))]
[JyunoType(typeof(Pair<>) , "Pair")]
[JyunoExtends(typeof(Unit))]
public static class UnitApi
{
    public static Unit Create() => new();
    public static Boss CreateBoss() => new();
    public static Unit Nothing() => null!;
    public static Pair<int> Pair() => new();
    public static INamed Named() => new Unit();
    // 표시한 메서드에 오버로드를 더함
    public static void Heal(Unit u , double rate) => u.Hp = (int)(u.Hp * rate);
    public static int Twice(Unit u) => u.Hp * 2;
    public static string Name(INamed n) => n.Name;
}

/// <summary>호스트 객체의 표시한 속성과 메서드 ([JyunoMember])</summary>
public class HostMemberTests
{
    static readonly Action<Runtime> game = rt => rt.AddType(typeof(UnitApi));

    static void lines(string code , params string[] expected) => J.LinesWith(game , "using Jyuno\n" + code , expected);

    [Fact]
    public void Properties() => lines("""
        u = Game.Create!
        Console.WriteLine u.Hp
        u.Hp = 25
        u.Hp += 5
        u.Hp -= 1
        Console.WriteLine u.Hp
        Console.WriteLine u.Name + " " + u.Speed
        u.Items.Add 3
        Console.WriteLine u.Items
        Unit same = u.Self
        same.Hp = 7
        Console.WriteLine u.Hp * 2 + u.Twice
        """ , "10" , "29" , "이름 1.5" , "[3]" , "28");

    [Fact]
    public void NullableProperties() => lines("""
        u = Game.Create!
        Console.WriteLine (u.Score == null) + " " + (u.Title == null) + " " + (u.Target == null)
        u.Score ??= 5
        u.Score ??= 6
        u.Title = "제목"
        Console.WriteLine (u.Score ?? 0) + " " + (u.Title ?? "없음")
        u.Title = null
        Console.WriteLine u.Title ?? "없음"
        Console.WriteLine u.Target?.Hp ?? -1
        Console.WriteLine u.Target?.Name ?? "없음"
        other = Game.Create!
        other.Hp = 77
        u.Target = other
        Console.WriteLine u.Target?.Hp ?? -1
        t = u.Target
        if t != null {
            t.Hp += 1
            Console.WriteLine t.Hp
        }
        """ , "true true true" , "5 제목" , "없음" , "-1" , "없음" , "77" , "78");

    [Fact]
    public void Methods() => lines("""
        u = Game.Create!
        u.Heal 5
        Console.WriteLine u.Hp
        u.Heal 5 "포션"
        Console.WriteLine u.Hp + " " + (u.Title ?? "")
        u.Heal 0.5
        Console.WriteLine u.Hp
        Console.WriteLine (u.Damage 5)
        Console.WriteLine (u.Damage 5 0)
        Console.WriteLine (u.Pick 1 2) + " " + (u.Pick "가" "나")
        Console.WriteLine (u.Apply { x => x * 100 })
        Console.WriteLine (u.Rule 5)
        u.Rule = { int x => return x * 3 }
        Console.WriteLine (u.Rule 5)
        """ , "15" , "20 포션" , "10" , "8" , "3" , "1 가" , "300" , "6" , "15");

    [Fact]
    public void InheritedMembers() => lines("""
        b = Game.CreateBoss!
        b.Hp = 100
        b.Phase += 1
        b.Heal 1
        Console.WriteLine b.Kind + " " + b.Hp + " " + b.Phase
        Unit u = b
        Console.WriteLine u.Kind + " " + b.Twice + " " + (Game.Name b)
        INamed any = b
        b.Heal 0.5
        Console.WriteLine any.Name + " " + b.Hp
        n = Game.Named!
        Console.WriteLine n.Name + " " + (n.Greet "손")
        """ , "보스 101 2" , "보스 202 이름" , "이름 50" , "이름 손님, 이름입니다");

    [Fact]
    public void StructAndGenericMembers() => lines("""
        u = Game.Create!
        p = u.Place
        Console.WriteLine p.X + p.Y + (p.Sum 10)
        x = Game.Pair!
        x.First = 3
        x.First *= 2
        Console.WriteLine x.First
        """ , "16" , "6");

    [Fact]
    public void TargetIsReadOnce() => lines("""
        u = Game.Create!
        int calls = 0
        Unit Get { => calls += 1
            return u }
        Get!.Hp += 5
        Get!.Hp = 1
        Get!.Heal 1
        Console.WriteLine calls + " " + u.Hp + " " + (Get!.Self.Self?.Hp ?? 0)
        """ , "3 2 2");

    [Theory]
    [InlineData("return u.Password" , "'Unit'에는 'Password'이(가) 없습니다. (C#의 멤버는 [JyunoMember]를 붙인 프로퍼티와 메서드만 보입니다)")]
    [InlineData("u.Password = \"a\"" , "'Unit'에는 'Password'이(가) 없습니다. (C#의 멤버는 [JyunoMember]를 붙인 프로퍼티와 메서드만 보입니다)")]
    [InlineData("u.Delete" , "'Unit'에는 'Delete'이(가) 없습니다. (C#의 멤버는 [JyunoMember]를 붙인 프로퍼티와 메서드만 보입니다)")]
    [InlineData("return u.Reads" , "[JyunoMember]")]
    [InlineData("return u.Nope" , "'Unit'에는 'Nope'이(가) 없습니다.")]
    [InlineData("return u.GetType" , "'Unit'에는 'GetType'이(가) 없습니다.")]
    [InlineData("return Game.CreateBoss!.Secret" , "'Boss'에는 'Secret'이(가) 없습니다.")]
    public void UnmarkedMembersAreHidden(string code , string message) =>
        J.CompileErrorContains(game , "u = Game.Create!\n" + code , message);

    [Theory]
    [InlineData("u.Name = \"a\"" , "'Unit.Name'은(는) 읽기 전용입니다.")]
    [InlineData("u.Speed = 2.0" , "'Unit.Speed'은(는) 읽기 전용입니다.")]
    [InlineData("u.Items = []" , "읽기 전용")]
    [InlineData("u.Heal = 3" , "메서드 'Unit.Heal'에는 대입할수 없습니다.")]
    [InlineData("return u.Secret" , "'Unit.Secret'은(는) 쓰기만 할수 있습니다.")]
    [InlineData("u.Secret += 1" , "쓰기만 할수 있어서")]
    [InlineData("p = u.Place\np.X = 3" , "구조체")]
    [InlineData("u.Place.X = 3" , "구조체")]
    [InlineData("u.Hp = \"a\"" , "대입할 값")]
    [InlineData("u.Hp = null" , "대입할 값")]
    [InlineData("u.Name = null" , "읽기 전용")]
    [InlineData("return u.Target.Hp" , "null일수 있는 값('Unit?')의 멤버는 '?.Hp'로 쓰거나 null을 먼저 확인하세요.")]
    [InlineData("u.Target.Hp = 3" , "null을 먼저 확인하세요.")]
    [InlineData("u.Target.Heal 3" , "null을 먼저 확인하세요.")]
    [InlineData("u.Heal true" , "'Unit.Heal'에 (Unit, bool)를 받는 오버로드가 없습니다.")]
    [InlineData("constexpr int A = Game.Create!.Hp" , "컴파일할 때 계산할수")]
    public void Mistakes(string code , string message) =>
        J.CompileErrorContains(game , "u = Game.Create!\n" + code , message);

    [Fact]
    public void NullReceiver()
    {
        // 받는 객체가 null이면 스크립트가 잡을수 있는 오류 (인자보다 먼저 확인)
        lines("""
            u = Game.Nothing
            int n = 0
            int Next { => n += 1
                return n }
            try { Console.WriteLine u.Hp } catch e { Console.WriteLine e.Code }
            try { u.Hp = Next! } catch e { Console.WriteLine e.Code }
            try { u.Heal Next! } catch e { Console.WriteLine e.Code }
            Console.WriteLine n
            """ , "NullValue" , "NullValue" , "NullValue" , "0");
        J.Throws<JyunoException>("u = Game.Nothing\n\nreturn u.Hp" , game);
    }

    [Theory]
    [InlineData("return u.Broken")]
    [InlineData("u.Fail")]
    public void HostErrorsPassThrough(string code)
    {
        // 호스트가 던진 예외는 스크립트의 catch로 잡을수 없고 그대로 나옴
        foreach (var mode in J.Modes)
            Assert.Equal("호스트의 오류" , Assert.Throws<InvalidOperationException>(() => J.Run($"u = Game.Create!\ntry {{ {code} }} catch e {{ }}" , mode , game)).Message);
        Assert.Throws<InvalidOperationException>(() => J.RunAot($"u = Game.Create!\ntry {{ {code} }} catch e {{ }}" , game));
    }

    public class Bad
    {
        [JyunoMember] public void Swap(ref int x) => x = 1;
    }

    [Fact]
    public void UnsupportedShapesAreExplained()
    {
        var rt = J.NewRuntime().AddFunction("Bad" , () => new Bad());
        var e = Assert.Throws<ArgumentException>(() => rt.Compile("b = Bad!\nb.Swap 1"));
        Assert.Contains("'Bad.Swap'" , e.Message);
    }

    [Fact]
    public void JavaScriptUsesTheHostsObjects()
    {
        const string code = """
            using Jyuno
            u = Game.Create!
            u.Hp += 5
            u.Heal 2
            Console.WriteLine u.Hp + " " + (u.Damage 1 0) + " " + (u.Target?.Hp ?? -1)
            n = Game.Nothing
            try { n.Hp = 1 } catch e { Console.WriteLine e.Code }
            """;
        var rt = J.NewRuntime();
        game(rt);
        var js = rt.GenerateJavaScript(code , null , new JavaScriptOptions { Node = false });
        var result = JsRunner.RunWithHost(js , """
            {
                'Game.Create': () => ({ Hp: 10, Target: null, Heal(n) { this.Hp += n; }, Damage(n, armor) { this.Hp -= n - armor; return this.Hp; } }),
                'Game.Nothing': () => null
            }
            """);
        if (result is not null)
            Assert.Equal("17 16 -1\nNullValue\n" , result);
    }
}
