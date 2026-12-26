namespace Jyuno.Syntax;

/// <summary>토큰 종류 (2.0)</summary>
public enum TokenKind
{
    End,
    NewLine,      // 문장 구분 (줄바꿈 또는 ;)
    Identifier,
    Keyword,
    Integer,      // 정수 상수 (접미사 포함)
    Real,         // 실수 상수 (접미사 포함)
    String,
    Char,
    // 기호
    LParen, RParen, LBracket, RBracket, LBrace, RBrace,
    Comma, Dot, QuestionDot, Colon, ColonColon, Question, Arrow,
    /// <summary><c>..</c> (범위 <c>a[1..^2]</c>)</summary>
    DotDot,
    /// <summary><c>...</c> (스프레드 <c>[1, ...xs]</c>)</summary>
    Ellipsis,
    /// <summary><c>-&gt;</c> (형변환 <c>a -&gt; Cat</c>)</summary>
    ThinArrow,
    Plus, Minus, Star, Slash, Percent, Amp, Pipe, Caret, Tilde, Bang,
    Less, Greater, LessEqual, GreaterEqual, EqualEqual, BangEqual,
    AmpAmp, PipePipe, QuestionQuestion, LessLess, GreaterGreater,
    Assign, PlusAssign, MinusAssign, StarAssign, SlashAssign, PercentAssign,
    AmpAssign, PipeAssign, CaretAssign, LessLessAssign, GreaterGreaterAssign, QuestionQuestionAssign,
    // 보간 문자열 $"가{x,5:F2}나{y}다": Start(가) x Format(,5:F2) Text(나) y End(다). 중괄호가 없으면 그냥 String
    /// <summary><c>$"가{</c></summary>
    InterpolationStart,
    /// <summary><c>}나{</c></summary>
    InterpolationText,
    /// <summary><c>}다"</c></summary>
    InterpolationEnd,
    /// <summary>값 뒤의 자리 맞춤과 서식 <c>,5:F2</c></summary>
    InterpolationFormat,
}

/// <summary>소스 위치 (줄과 칸은 1부터)</summary>
public readonly record struct SourcePos(int Line , int Column)
{
    public override string ToString() => $"{Line}:{Column}";
}

public sealed class Token
{
    public Token(TokenKind kind , string text , SourcePos pos , bool spaceBefore)
    {
        Kind = kind;
        Text = text;
        Pos = pos;
        SpaceBefore = spaceBefore;
    }
    public TokenKind Kind { get; }
    /// <summary>원문 (문자열/문자 상수는 이스케이프를 푼 값)</summary>
    public string Text { get; }
    public SourcePos Pos { get; }
    /// <summary>바로 앞에 공백(또는 줄의 시작)이 있었는지. <c>a[0]</c>(인덱스)와 <c>F [1, 2]</c>(리스트 인자)를 구별합니다.</summary>
    public bool SpaceBefore { get; }
    /// <summary>숫자 상수의 접미사 (u, l, ul, f, d, m), 없으면 빈 문자열</summary>
    public string Suffix { get; init; } = "";
    /// <summary><c>switch 값 [ 케이스 ]</c>의 케이스를 여는 대괄호 (안에서 줄바꿈이 케이스를 나눔)</summary>
    public bool SwitchCases { get; init; }

    public bool Is(TokenKind kind) => Kind == kind;
    public bool IsKeyword(string word) => Kind == TokenKind.Keyword && Text == word;
    public override string ToString() => Kind switch {
        TokenKind.End => "파일 끝",
        TokenKind.NewLine => "줄 끝",
        TokenKind.String => $"\"{Text}\"",
        TokenKind.Char => $"'{Text}'",
        TokenKind.InterpolationStart => "보간 문자열",
        TokenKind.InterpolationText or TokenKind.InterpolationEnd => "보간 문자열의 '}'",
        _ => Text
    };
}
