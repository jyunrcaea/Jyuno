using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Jyuno.Syntax;

/// <summary>
/// 소스를 토큰으로 나눕니다.
/// 줄바꿈은 문장을 나누는 <see cref="TokenKind.NewLine"/>이 되지만, 괄호(<c>( )</c>, <c>[ ]</c>) 안이거나
/// 줄이 연산자, 쉼표, 여는 괄호로 끝나면 다음 줄에 이어진 것으로 봅니다. <c>;</c>도 문장 구분입니다.
/// <c>switch 값 [ ... ]</c>의 대괄호 안에서는 줄바꿈이 케이스를 나눕니다.
/// </summary>
[Experimental("JYUNO001")]
public sealed class Lexer
{
    /// <summary>아직 뜻이 없지만 나중에 문법이 될수 있어서 이름으로 쓰지 못하게 예약한 단어</summary>
    public static readonly HashSet<string> Reserved = new() {
        "is", "as", "static", "abstract", "async", "await", "do", "when", "where",
        "public", "protected", "override", "params", "ref", "out", "record", "event",
    };

    /// <summary>이름으로 쓸수 없는 단어 (<see cref="Reserved"/> 포함)</summary>
    public static readonly HashSet<string> Keywords = new(Reserved) {
        "if", "else", "while", "repeat", "for", "in", "break", "continue", "return", "throw",
        "try", "catch", "finally", "ttl", "yield", "lock", "using", "import", "namespace", "const", "constexpr",
        "auto", "void", "true", "false", "null",
        "class", "struct", "interface", "base", "this", "operator", "private", "enum", "switch", "unchecked",
        "sbyte", "byte", "short", "ushort", "int", "uint", "long", "ulong",
        "float", "double", "decimal", "char", "bool", "string", "object", "bigint",
    };

    readonly string src;
    readonly List<Token> tokens = new();
    readonly List<Diagnostic> diagnostics;
    readonly string? file;
    // bigint 상수의 최대 비트 수 (Runtime.MaxBigIntegerBits)
    readonly int maxBigIntegerBits;
    int pos, line = 1, col = 1;
    // ( [ { 중첩 (괄호 안의 줄바꿈은 무시, 중괄호 안은 문장 구분). 's'는 switch의 케이스를 여는 대괄호 (줄바꿈이 케이스를 나눔)
    readonly Stack<char> nesting = new();
    // 아직 케이스의 대괄호가 나오지 않은 switch들의 중첩 깊이
    readonly Stack<int> switches = new();

    Lexer(string source , string? file , List<Diagnostic> diagnostics , int maxBigIntegerBits)
    {
        src = source;
        this.file = file;
        this.diagnostics = diagnostics;
        this.maxBigIntegerBits = maxBigIntegerBits;
    }

    /// <param name="maxBigIntegerBits">bigint 상수(<c>123n</c>)의 최대 비트 수 (<see cref="Runtime.MaxBigIntegerBits"/>)</param>
    public static List<Token> Tokenize(string source , string? file , List<Diagnostic> diagnostics , int maxBigIntegerBits = Library.Limits.DefaultMaxBigIntegerBits)
    {
        var lexer = new Lexer(source , file , diagnostics , maxBigIntegerBits);
        lexer.run();
        return lexer.tokens;
    }

    char peek(int offset = 0) => pos + offset < src.Length ? src[pos + offset] : '\0';
    void advance()
    {
        if (src[pos] == '\n')
        {
            line++;
            col = 1;
        }
        else
            col++;
        pos++;
    }

    void error(SourcePos at , string message , JyunoErrorCode code = JyunoErrorCode.Syntax) => diagnostics.Add(new Diagnostic(file , at , message , code));

    void run()
    {
        bool space = true;
        while (pos < src.Length)
        {
            char c = peek();
            if (c == '\n')
            {
                advance();
                newline();
                space = true;
                continue;
            }
            if (c == ' ' || c == '\t' || c == '\r' || c == '﻿')
            {
                advance();
                space = true;
                continue;
            }
            if (c == '/' && peek(1) == '/')
            {
                while (pos < src.Length && peek() != '\n')
                    advance();
                continue;
            }
            if (c == '/' && peek(1) == '*')
            {
                var start = new SourcePos(line , col);
                advance(); advance();
                while (pos < src.Length && !(peek() == '*' && peek(1) == '/'))
                    advance();
                if (pos >= src.Length)
                    error(start , "주석(/*)이 닫히지 않았습니다.");
                else
                {
                    advance(); advance();
                }
                space = true;
                continue;
            }
            space = token(space);
        }
        newline();
        tokens.Add(new Token(TokenKind.End , "" , new SourcePos(line , col) , true));
    }

    /// <summary>빈칸과 주석이 아닌 토큰 하나. 그 뒤를 띄어 쓴 것으로 볼지를 돌려줌</summary>
    bool token(bool space)
    {
        var at = new SourcePos(line , col);
        char c = peek();
        if (c == ';')
        {
            advance();
            add(TokenKind.NewLine , ";" , at , space);
            return true;
        }
        if (char.IsDigit(c))
            number(at , space);
        else if (c == '"')
            str(at , space);
        else if (c == '$' && peek(1) == '"')
            interpolated(at , space);
        else if (c == '\'')
            chr(at , space);
        else if (char.IsLetter(c) || c == '_')
        {
            int start = pos;
            while (pos < src.Length && (char.IsLetterOrDigit(peek()) || peek() == '_'))
                advance();
            string word = src.Substring(start , pos - start);
            add(Keywords.Contains(word) ? TokenKind.Keyword : TokenKind.Identifier , word , at , space);
        }
        else
            symbol(at , space);
        return false;
    }

    const int MaxInterpolationDepth = 16;
    int interpolationDepth;
    bool tooDeep;

    /// <summary>보간 문자열 <c>$"가{x}나"</c>. 중괄호를 그대로 쓰려면 <c>{{</c>와 <c>}}</c></summary>
    void interpolated(SourcePos at , bool space)
    {
        if (interpolationDepth >= MaxInterpolationDepth)
        {
            error(at , $"보간 문자열은 {MaxInterpolationDepth}번까지만 겹칠수 있습니다.");
            // 나머지 줄은 건너뜀. 바깥의 '{'가 닫히지 않은 것은 따로 오류로 보지 않음
            tooDeep = true;
            while (pos < src.Length && peek() != '\n')
                advance();
            return;
        }
        interpolationDepth++;
        advance();
        advance();
        var sb = new StringBuilder();
        var from = at;
        bool holes = false;
        int first = tokens.Count;
        while (true)
        {
            if (pos >= src.Length || peek() == '\n')
            {
                error(at , "문자열이 닫히지 않았습니다.");
                break;
            }
            var here = new SourcePos(line , col);
            char c = peek();
            advance();
            if (c == '"')
                break;
            if (c == '\\')
                sb.Append(escape(here));
            else if (c is '{' or '}' && peek() == c)
            {
                advance();
                sb.Append(c);
            }
            else if (c == '}')
                error(here , "보간 문자열에서 '}'를 그대로 쓰려면 '}}'로 적으세요.");
            else if (c != '{')
                sb.Append(c);
            else
            {
                add(holes ? TokenKind.InterpolationText : TokenKind.InterpolationStart , sb.ToString() , from , space && !holes);
                sb.Clear();
                holes = true;
                from = new SourcePos(line , col);
                if (!hole(at , ref from))
                {
                    // 오류는 넣었으므로 구문 분석은 그냥 문자열로 보고 이어감
                    tokens.RemoveRange(first , tokens.Count - first);
                    holes = false;
                    from = at;
                    break;
                }
            }
        }
        add(holes ? TokenKind.InterpolationEnd : TokenKind.String , sb.ToString() , from , space && !holes);
        if (--interpolationDepth == 0)
            tooDeep = false;
    }

    /// <summary>보간 문자열의 <c>{ }</c> 안 (여는 중괄호 뒤부터 닫는 중괄호까지). 닫히지 않았으면 false</summary>
    bool hole(SourcePos start , ref SourcePos close)
    {
        int depth = nesting.Count, before = diagnostics.Count;
        // '{a ? b : c}'의 ':'는 서식이 아니라 조건 연산자의 것
        int conditions = 0;
        bool space = true, closed = false;
        while (pos < src.Length && peek() != '\n')
        {
            char c = peek();
            if (c is ' ' or '\t' or '\r')
            {
                advance();
                space = true;
                continue;
            }
            bool outer = nesting.Count <= depth;
            if (outer && (c == '}' || c == ',' || c == ':' && peek(1) != ':' && conditions == 0))
            {
                if (c != '}')
                    format();
                close = new SourcePos(line , col);
                if (closed = peek() == '}')
                    advance();
                break;
            }
            if (outer && c == ':' && peek(1) != ':')
                conditions--;
            int count = tokens.Count;
            space = token(space);
            if (outer && tokens.Count == count + 1 && tokens[count].Kind == TokenKind.Question)
                conditions++;
        }
        while (nesting.Count > depth)
            nesting.Pop();
        while (switches.Count > 0 && switches.Peek() > depth)
            switches.Pop();
        if (!closed && !tooDeep)
        {
            diagnostics.RemoveRange(before , diagnostics.Count - before);
            error(start , "보간 문자열의 '{'가 닫히지 않았습니다. (같은 줄에서 '}'로 닫으세요. 중괄호를 그대로 쓰려면 '{{')");
            while (pos < src.Length && peek() != '\n')
                advance();
        }
        return closed;
    }

    /// <summary>값 뒤의 <c>,자리</c>와 <c>:서식</c> (닫는 중괄호 앞까지)</summary>
    void format()
    {
        var at = new SourcePos(line , col);
        int start = pos;
        while (pos < src.Length && peek() is not ('}' or '{' or '"' or '\n'))
            advance();
        string text = src.Substring(start , pos - start);
        int i = 0;
        if (text[0] == ',')
        {
            int colon = text.IndexOf(':');
            string align = (colon < 0 ? text : text.Substring(0 , colon)).Substring(1).Trim();
            if (!int.TryParse(align , NumberStyles.AllowLeadingSign , CultureInfo.InvariantCulture , out int width) || System.Math.Abs((long)width) > 999999)
            {
                error(at , "보간 문자열의 값 뒤에 쉼표를 쓰면 자리 수가 필요합니다. (오른쪽 맞춤 '{x,5}', 왼쪽 맞춤 '{x,-5}')");
                return;
            }
            i = colon < 0 ? text.Length : colon;
            text = "," + width.ToString(CultureInfo.InvariantCulture) + text.Substring(i);
        }
        add(TokenKind.InterpolationFormat , text , at , false);
    }

    // 이 줄에서 이름에 붙여 연 타입 인자 목록 'Max<' 의 수: 붙여서 닫은 '>'로 줄이 끝나면 ('f = :Max<int>') 다음 줄에 잇지 않음
    int typeArgs;
    bool closedTypeArgs;

    void add(TokenKind kind , string text , SourcePos at , bool space , string suffix = "")
    {
        closedTypeArgs = false;
        if (kind == TokenKind.Less && !space && tokens.Count > 0 && tokens[^1].Kind == TokenKind.Identifier)
            typeArgs++;
        else if (kind is TokenKind.Greater or TokenKind.GreaterGreater && !space && typeArgs > 0)
        {
            typeArgs = Math.Max(0 , typeArgs - (kind == TokenKind.Greater ? 1 : 2));
            closedTypeArgs = true;
        }
        // 'switch x [': 같은 깊이에서 띄어 쓴 첫 대괄호가 케이스 목록 (switch 바로 뒤의 대괄호는 값인 컬렉션)
        bool cases = kind == TokenKind.LBracket && space && switches.Count > 0 && switches.Peek() == nesting.Count && !tokens[^1].IsKeyword("switch");
        if (cases)
            switches.Pop();
        else if (kind == TokenKind.Keyword && text == "switch")
            switches.Push(nesting.Count);
        tokens.Add(new Token(kind , text , at , space) { Suffix = suffix , SwitchCases = cases });
        switch (kind)
        {
            case TokenKind.LParen: nesting.Push('('); break;
            case TokenKind.LBracket: nesting.Push(cases ? 's' : '['); break;
            case TokenKind.LBrace: nesting.Push('{'); break;
            case TokenKind.RParen:
            case TokenKind.RBracket:
            case TokenKind.RBrace:
                if (nesting.Count > 0)
                    nesting.Pop();
                while (switches.Count > 0 && switches.Peek() > nesting.Count)
                    switches.Pop();
                break;
        }
    }

    void newline()
    {
        // 괄호 안이면 무시
        if (nesting.Count > 0 && nesting.Peek() is not ('{' or 's'))
            return;
        if (tokens.Count == 0)
            return;
        var last = tokens[^1];
        bool closed = closedTypeArgs;
        typeArgs = 0;
        closedTypeArgs = false;
        // 'x = node.Next!': 값에 붙여 쓴 '!'는 줄을 끝낼수 있음
        bool nonNull = last.Kind == TokenKind.Bang && !last.SpaceBefore && tokens.Count > 1
            && (tokens[^2].Kind is TokenKind.Identifier or TokenKind.RParen or TokenKind.RBracket or TokenKind.Bang || tokens[^2].IsKeyword("this"));
        if (last.Kind == TokenKind.NewLine || continues(last.Kind) && !closed && !nonNull)
            return;
        // 문장이 끝날 때까지 케이스 목록이 나오지 않은 switch (구문 오류)
        while (switches.Count > 0 && switches.Peek() >= nesting.Count)
            switches.Pop();
        tokens.Add(new Token(TokenKind.NewLine , "\n" , new SourcePos(line - 1 , 0) , true));
    }

    // 줄이 이 토큰으로 끝나면 다음 줄에 이어짐
    static bool continues(TokenKind kind) => kind switch {
        TokenKind.Comma or TokenKind.Dot or TokenKind.QuestionDot or TokenKind.ColonColon or TokenKind.Arrow or TokenKind.ThinArrow
        or TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash or TokenKind.Percent
        or TokenKind.Amp or TokenKind.Pipe or TokenKind.Caret or TokenKind.Tilde or TokenKind.Bang
        or TokenKind.Less or TokenKind.Greater or TokenKind.LessEqual or TokenKind.GreaterEqual
        or TokenKind.EqualEqual or TokenKind.BangEqual or TokenKind.AmpAmp or TokenKind.PipePipe
        or TokenKind.QuestionQuestion or TokenKind.LessLess or TokenKind.GreaterGreater or TokenKind.Question or TokenKind.Colon
        or TokenKind.Assign or TokenKind.PlusAssign or TokenKind.MinusAssign or TokenKind.StarAssign
        or TokenKind.SlashAssign or TokenKind.PercentAssign or TokenKind.AmpAssign or TokenKind.PipeAssign
        or TokenKind.CaretAssign or TokenKind.LessLessAssign or TokenKind.GreaterGreaterAssign
        or TokenKind.QuestionQuestionAssign or TokenKind.LParen or TokenKind.LBracket => true,
        _ => false
    };

    void number(SourcePos at , bool space)
    {
        int start = pos;
        bool real = false;
        if (peek() == '0' && (peek(1) == 'x' || peek(1) == 'X' || peek(1) == 'b' || peek(1) == 'B'))
        {
            bool hex = peek(1) is 'x' or 'X';
            advance(); advance();
            int digits = pos;
            while (pos < src.Length && ((hex ? Uri.IsHexDigit(peek()) : peek() is '0' or '1') || peek() == '_'))
                advance();
            string body = src.Substring(digits , pos - digits).Replace("_" , "");
            string suffix = intSuffix();
            if (body.Length == 0)
            {
                error(at , "숫자가 없습니다.");
                body = "0";
            }
            body = fits(body , hex ? 4 : 1 , suffix , at , src.Substring(start , pos - start - suffix.Length));
            add(TokenKind.Integer , fromHex(hex ? body : toHex(body)).ToString(CultureInfo.InvariantCulture) , at , space , suffix);
            return;
        }
        while (pos < src.Length && (char.IsDigit(peek()) || peek() == '_'))
            advance();
        if (peek() == '.' && char.IsDigit(peek(1)))
        {
            real = true;
            advance();
            while (pos < src.Length && (char.IsDigit(peek()) || peek() == '_'))
                advance();
        }
        if ((peek() == 'e' || peek() == 'E') && (char.IsDigit(peek(1)) || ((peek(1) == '+' || peek(1) == '-') && char.IsDigit(peek(2)))))
        {
            real = true;
            advance();
            if (peek() == '+' || peek() == '-')
                advance();
            while (pos < src.Length && char.IsDigit(peek()))
                advance();
        }
        string text = src.Substring(start , pos - start).Replace("_" , "");
        string suf;
        if (peek() is 'f' or 'F' or 'd' or 'D' or 'm' or 'M')
        {
            suf = char.ToLowerInvariant(peek()).ToString();
            advance();
            real = true;
        }
        else
        {
            suf = intSuffix();
            if (real && suf.Length > 0)
                error(at , $"실수에는 '{suf}' 접미사를 붙일수 없습니다.");
        }
        if (char.IsLetterOrDigit(peek()) || peek() == '_')
        {
            int bad = pos;
            while (pos < src.Length && (char.IsLetterOrDigit(peek()) || peek() == '_'))
                advance();
            error(at , $"숫자 뒤에 알수 없는 글자 '{src.Substring(bad , pos - bad)}'가 있습니다.");
        }
        if (!real)
            text = fits(text , 3.321928094887362 , suf , at , text);
        add(real ? TokenKind.Real : TokenKind.Integer , text , at , space , suf);
    }

    /// <summary>
    /// 정수 상수의 자리 수가 타입에 들어가는지 (아니면 오류를 넣고 "0").
    /// 값을 계산하기 전에 글자 수로 확인함: 아주 긴 상수의 진법을 바꾸느라 컴파일이 멈추지 않게.
    /// 자리 수로 어림하므로 몇 비트 넘는 것은 지나가고, 값을 만든 뒤에 검사기가 다시 봄
    /// </summary>
    /// <param name="digits">앞에 붙은 것(0x)과 '_'를 뺀 숫자</param>
    /// <param name="bitsPerDigit">한 자리의 비트 수</param>
    /// <param name="written">오류 메시지에 적을 상수 (접미사 없이)</param>
    string fits(string digits , double bitsPerDigit , string suffix , SourcePos at , string written)
    {
        int zeros = 0;
        while (zeros < digits.Length - 1 && digits[zeros] == '0')
            zeros++;
        bool big = suffix == "n";
        int max = big ? maxBigIntegerBits : 64;
        // 이 자리 수로 가장 작은 값(첫 자리가 1)의 비트 수
        if ((long)((digits.Length - zeros - 1) * bitsPerDigit) + 1 <= max)
            return digits;
        error(at , TooBig(written , big ? max : null) , JyunoErrorCode.ConstantOutOfRange);
        return "0";
    }

    /// <summary>너무 큰 정수 상수의 오류 메시지 (아주 긴 상수는 앞부분만)</summary>
    /// <param name="maxBits">bigint 상수면 최대 비트 수</param>
    internal static string TooBig(string written , int? maxBits)
    {
        bool cut = written.Length > 40;
        string shown = cut ? written.Substring(0 , 40) + "…" : written;
        return maxBits is int max ? $"bigint 상수 {shown}이(가) 너무 큽니다. (최대 {max}비트)"
            : $"정수 상수 {shown}이(가) 너무 큽니다. (bigint는 {(cut ? "" : written + "n처럼 ")}n을 붙이세요)";
    }

    // 16진수로 읽는 것은 자리 수에 비례함 (한 자리씩 곱해서 더하면 제곱에 비례). 맨 앞의 0은 음수로 읽지 않게
    static System.Numerics.BigInteger fromHex(string digits) =>
        System.Numerics.BigInteger.Parse("0" + digits , NumberStyles.AllowHexSpecifier , CultureInfo.InvariantCulture);

    /// <summary>2진수 숫자를 네 자리씩 16진수로</summary>
    static string toHex(string binary)
    {
        var hex = new StringBuilder(binary.Length / 4 + 1);
        int digit = 0;
        for (int i = 0 ; i < binary.Length ; i++)
        {
            digit = digit << 1 | binary[i] - '0';
            if ((binary.Length - i - 1) % 4 == 0)
            {
                hex.Append("0123456789ABCDEF"[digit]);
                digit = 0;
            }
        }
        return hex.ToString();
    }

    string intSuffix()
    {
        string s = "";
        if (peek() is 'u' or 'U')
        {
            advance();
            s = "u";
            if (peek() is 'l' or 'L')
            {
                advance();
                s = "ul";
            }
        }
        else if (peek() is 'l' or 'L')
        {
            advance();
            s = "l";
            if (peek() is 'u' or 'U')
            {
                advance();
                s = "ul";
            }
        }
        else if (peek() == 'n')
        {
            // 123n: bigint
            advance();
            s = "n";
        }
        return s;
    }

    char escape(SourcePos at)
    {
        // 역슬래시는 이미 지남
        if (pos >= src.Length)
            return '\\';
        char e = peek();
        advance();
        switch (e)
        {
            case 'n': return '\n';
            case 't': return '\t';
            case 'r': return '\r';
            case '0': return '\0';
            case 'u':
                // HexNumber는 앞뒤 공백도 받으므로 16진수 글자만 받는 AllowHexSpecifier
                if (pos + 4 <= src.Length && ushort.TryParse(src.Substring(pos , 4) , NumberStyles.AllowHexSpecifier , CultureInfo.InvariantCulture , out ushort code))
                {
                    for (int i = 0 ; i < 4 ; i++)
                        advance();
                    return (char)code;
                }
                error(at , "\\u 뒤에는 16진수 4자리가 필요합니다.");
                return 'u';
            default: return e; // \\, \", \' 등은 그 글자
        }
    }

    void str(SourcePos at , bool space)
    {
        advance();
        var sb = new StringBuilder();
        while (true)
        {
            if (pos >= src.Length || peek() == '\n')
            {
                error(at , "문자열이 닫히지 않았습니다.");
                break;
            }
            char c = peek();
            advance();
            if (c == '"')
                break;
            if (c == '\\')
                sb.Append(escape(at));
            else
                sb.Append(c);
        }
        add(TokenKind.String , sb.ToString() , at , space);
    }

    void chr(SourcePos at , bool space)
    {
        advance();
        var sb = new StringBuilder();
        while (true)
        {
            if (pos >= src.Length || peek() == '\n')
            {
                error(at , "문자 상수가 닫히지 않았습니다.");
                break;
            }
            char c = peek();
            advance();
            if (c == '\'')
                break;
            sb.Append(c == '\\' ? escape(at) : c);
        }
        if (sb.Length != 1)
            error(at , "문자 상수('a')에는 글자가 하나만 있어야 합니다. 문자열은 큰따옴표(\"...\")로 씁니다.");
        add(TokenKind.Char , sb.Length > 0 ? sb.ToString(0 , 1) : "\0" , at , space);
    }

    void symbol(SourcePos at , bool space)
    {
        char c = peek();
        char n = peek(1);
        char n2 = peek(2);
        (TokenKind kind, int len) = c switch {
            '(' => (TokenKind.LParen, 1),
            ')' => (TokenKind.RParen, 1),
            '[' => (TokenKind.LBracket, 1),
            ']' => (TokenKind.RBracket, 1),
            '{' => (TokenKind.LBrace, 1),
            '}' => (TokenKind.RBrace, 1),
            ',' => (TokenKind.Comma, 1),
            '.' when n == '.' && n2 == '.' => (TokenKind.Ellipsis, 3),
            '.' when n == '.' => (TokenKind.DotDot, 2),
            '.' => (TokenKind.Dot, 1),
            ':' when n == ':' && n2 == ':' => (TokenKind.Colon, 1), // ::: 는 : 와 :: (전역 이름의 함수 값)
            ':' when n == ':' => (TokenKind.ColonColon, 2),
            ':' => (TokenKind.Colon, 1),
            '?' when n == '?' && n2 == '=' => (TokenKind.QuestionQuestionAssign, 3),
            '?' when n == '?' => (TokenKind.QuestionQuestion, 2),
            '?' when n == '.' && !char.IsDigit(n2) => (TokenKind.QuestionDot, 2),
            '?' => (TokenKind.Question, 1),
            '=' when n == '>' => (TokenKind.Arrow, 2),
            '=' when n == '=' => (TokenKind.EqualEqual, 2),
            '=' => (TokenKind.Assign, 1),
            '+' when n == '=' => (TokenKind.PlusAssign, 2),
            '+' => (TokenKind.Plus, 1),
            '-' when n == '=' => (TokenKind.MinusAssign, 2),
            '-' when n == '>' => (TokenKind.ThinArrow, 2),
            '-' => (TokenKind.Minus, 1),
            '*' when n == '=' => (TokenKind.StarAssign, 2),
            '*' => (TokenKind.Star, 1),
            '/' when n == '=' => (TokenKind.SlashAssign, 2),
            '/' => (TokenKind.Slash, 1),
            '%' when n == '=' => (TokenKind.PercentAssign, 2),
            '%' => (TokenKind.Percent, 1),
            '&' when n == '&' => (TokenKind.AmpAmp, 2),
            '&' when n == '=' => (TokenKind.AmpAssign, 2),
            '&' => (TokenKind.Amp, 1),
            '|' when n == '|' => (TokenKind.PipePipe, 2),
            '|' when n == '=' => (TokenKind.PipeAssign, 2),
            '|' => (TokenKind.Pipe, 1),
            '^' when n == '=' => (TokenKind.CaretAssign, 2),
            '^' => (TokenKind.Caret, 1),
            '~' => (TokenKind.Tilde, 1),
            '!' when n == '=' => (TokenKind.BangEqual, 2),
            '!' => (TokenKind.Bang, 1),
            '<' when n == '<' && n2 == '=' => (TokenKind.LessLessAssign, 3),
            '<' when n == '<' => (TokenKind.LessLess, 2),
            '<' when n == '=' => (TokenKind.LessEqual, 2),
            '<' => (TokenKind.Less, 1),
            '>' when n == '>' && n2 == '=' => (TokenKind.GreaterGreaterAssign, 3),
            '>' when n == '>' => (TokenKind.GreaterGreater, 2),
            '>' when n == '=' => (TokenKind.GreaterEqual, 2),
            '>' => (TokenKind.Greater, 1),
            _ => (TokenKind.End, 0)
        };
        if (len == 0)
        {
            error(at , $"알수 없는 글자 '{c}'입니다.");
            advance();
            return;
        }
        string text = src.Substring(pos , len);
        for (int i = 0 ; i < len ; i++)
            advance();
        add(kind , text , at , space);
    }
}
