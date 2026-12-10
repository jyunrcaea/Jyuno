using Jyuno.Library;

namespace Jyuno.Tests;

public sealed class Player
{
    public int Hp = 10;
}

[JyunoNamespace("Game.Players")]
[JyunoExtends(typeof(Player))]
public static class PlayerApi
{
    public static void Heal(Player p , int amount) => p.Hp += amount;
    public static int Hp(Player p) => p.Hp;
}

[JyunoNamespace("Game.Text")]
[JyunoExtends(typeof(string))]
public static class TextExtensions
{
    public static string Shout(string s) => s.ToUpperInvariant() + "!";
}

// x.F a b는 값의 타입에 묶인 네임스페이스의 F x a b
public class MemberCallTests
{
    [Fact]
    public void StringFunctions()
    {
        J.Lines("""
            using Jyuno
            s = "  Hello, World  "
            Console.WriteLine s.Trim
            Console.WriteLine s.Trim.ToUpper
            Console.WriteLine (s.Trim.Replace "World" "Jyuno")
            Console.WriteLine (s.Contains "World")
            parts = "a,b,c".Split ","
            Console.WriteLine parts.Length
            Console.WriteLine s.Length
            """ , "Hello, World" , "HELLO, WORLD" , "Hello, Jyuno" , "true" , "3" , "16");
    }

    [Fact]
    public void ListFunctions()
    {
        J.Lines("""
            using Jyuno
            List<long> xs = [3, 1, 2]
            xs.Add 5
            xs.Sort
            Console.WriteLine xs
            Console.WriteLine xs.Count
            Console.WriteLine (xs.Count { x => x > 1 })
            Console.WriteLine (xs.Select { x => x * 10 }).Sum
            Console.WriteLine xs.First + xs.Last
            """ , "[1, 2, 3, 5]" , "4" , "3" , "110" , "6");
    }

    [Fact]
    public void ArrayAndCharFunctions()
    {
        J.Lines("""
            using Jyuno
            a = [3, 1, 2]
            a.Sort
            Console.WriteLine a.ToList
            c = 'q'
            Console.WriteLine c.ToUpper
            Console.WriteLine c.IsLetter
            """ , "[1, 2, 3]" , "Q" , "true");
    }

    [Fact]
    public void WorksWithoutUsing()
    {
        J.Prints("hi\n" , """
            s = " hi "
            Jyuno.Console.WriteLine s.Trim
            """);
    }

    [Fact]
    public void SameAsNamespaceCall()
    {
        J.Prints("true\n" , """
            using Jyuno
            s = "abc"
            Console.WriteLine (s.Substring 1 1) == (String.Substring s 1 1)
            """);
    }

    [Fact]
    public void HostTypes()
    {
        var player = new Player();
        J.Prints("15 HI!" , """
            using Jyuno
            Game.Me.Heal 5
            Console.Write Game.Me.Hp
            Console.Write " " + "hi".Shout
            """ , rt => {
                player.Hp = 10;
                rt.AddType(typeof(PlayerApi)).AddType(typeof(TextExtensions)).AddConstant("Game.Me" , player);
            });
    }

    [Fact]
    public void UnknownMember()
    {
        J.CompileErrorContains("s = \"x\"\ny = s.Nope" , "'string'에는 'Nope'이(가) 없습니다.");
        J.CompileErrorContains("s = \"x\"\ns.Nope 1" , "'string'에는 'Nope'이(가) 없습니다.");
        // 첫 매개변수가 그 값이 아닌 함수는 멤버로 부를수 없음
        J.CompileErrorContains("s = \"x\"\ny = s.FromChars" , "없습니다");
    }

    [Fact]
    public void NullConditionalIsNotAMemberCall()
    {
        J.CompileErrorContains("string? s = null\ny = s?.Trim" , "?.Trim");
    }

    [Fact]
    public void WrongArgumentsAreReported()
    {
        J.CompileErrorContains("s = \"x\"\ny = s.Substring \"a\"" , "Jyuno.String.Substring");
    }
}
