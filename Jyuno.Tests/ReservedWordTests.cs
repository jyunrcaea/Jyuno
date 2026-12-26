#pragma warning disable JYUNO001 // 예약어 목록(Lexer.Keywords)
namespace Jyuno.Tests;

/// <summary>나중에 문법이 될수 있는 단어는 2.0부터 이름으로 쓸수 없음</summary>
public class ReservedWordTests
{
    public static TheoryData<string> Words => new(Syntax.Lexer.Reserved);

    [Theory]
    [MemberData(nameof(Words))]
    public void CannotBeNames(string word)
    {
        Assert.Contains($"'{word}'" , J.CompileError($"{word} = 5").Message);
        Assert.Contains($"'{word}'" , J.CompileError($"int {word} = 5").Message);
        Assert.Contains($"'{word}'" , J.CompileError($"void {word} {{ }}").Message);
        Assert.Contains($"'{word}'" , J.CompileError($"void F {{ int {word} => }}").Message);
        Assert.Throws<ArgumentException>(() => new Runtime().AddFunction(word , (Action)(() => { })));
        Assert.Throws<ArgumentException>(() => new Runtime().AddConstant("Game." + word , 1));
    }

    [Theory]
    [InlineData("class C { X = 1 }\nobject o = C\nif o is C { }" , "'x -> T'를 쓰세요")]
    [InlineData("class C { X = 1 }\nobject o = C\nc = o as C" , "'x -> T'를 쓰세요")]
    [InlineData("class C { public int X = 1 }" , "적지 않으면 public")]
    [InlineData("class C { override string ToString { => \"a\" } }" , "다시 정의합니다")]
    [InlineData("async void F { }" , "'async'은(는) 예약어")]
    public void HintsForOtherLanguages(string code , string hint) => J.CompileErrorContains(code , hint);

    [Fact]
    public void DifferentCaseIsAName() => J.Lines("""
        using Jyuno
        Record = 1
        class C { Event = 2 ; Out = 3 }
        c = C
        Console.WriteLine (Record + c.Event + c.Out)
        """ , "6");
}
