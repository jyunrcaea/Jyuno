using System.Diagnostics.CodeAnalysis;

namespace Jyuno.Syntax;

/// <summary>
/// 토큰을 문법 트리로 바꿉니다.
/// <para>
/// 호출은 <c>함수 인자1 인자2</c>처럼 이름 뒤에 인자를 공백으로 나열합니다. 인자 하나는 연산자 식이고(<c>Console.WriteLine x + 1</c>),
/// 인자 안에서 다른 함수를 인자와 함께 부르려면 괄호로 감쌉니다(<c>F (G 1) 2</c>).
/// 앞의 이름이 인자를 받는 함수면 뒤는 모두 인자라서 <c>F -5</c>는 -5를 넘기는 호출이고, 함수가 아니면(<c>n -5</c>) 뺄셈입니다(<see cref="Expr.AsCall"/>).
/// </para>
/// </summary>
[Experimental("JYUNO001")]
public sealed class Parser
{
    readonly List<Token> tokens;
    readonly List<Diagnostic> diagnostics;
    readonly string? file;
    int index;
    /// <summary>이 파일이 선언한 타입, import한 타입, 라이브러리의 제네릭이 아닌 타입 이름 (<c>Animal Make { }</c>를 함수 선언으로 읽기 위해)</summary>
    readonly HashSet<string> typeNames = new();
    /// <summary>
    /// 이 파일이 선언하거나 import한 타입의 이름.
    /// 점으로 이은 머리(<c>m.Circle r</c>)는 <see cref="DeclaredTypes.Dotted"/>에 있을 때만 선언으로 읽음 (아니면 값의 멤버 호출. 라이브러리 타입은 점 없이만 씀).
    /// 네임스페이스 안의 짧은 이름은 그 네임스페이스 안(안쪽 네임스페이스 포함)이나 <c>using Geo</c>한 파일에서만 타입 이름 (C#과 같음)
    /// </summary>
    readonly DeclaredTypes declared;
    /// <summary>지금 읽는 제네릭 함수와 타입의 타입 매개변수 이름 (본문에서 'T Get { }'을 선언으로 읽음)</summary>
    readonly List<string> typeParamNames = new();

    /// <summary>타입 매개변수 이름을 넣고 <paramref name="f"/>를 읽은 뒤 뺌</summary>
    T withTypeParams<T>(IReadOnlyList<TypeParamDecl> tps , Func<T> f)
    {
        int count = typeParamNames.Count;
        typeParamNames.AddRange(tps.Select(tp => tp.Name));
        try
        {
            return f();
        }
        finally
        {
            typeParamNames.RemoveRange(count , typeParamNames.Count - count);
        }
    }
    /// <summary>지금 읽는 네임스페이스 블록 (<c>namespace A.B { }</c> 안이면 [A, B])</summary>
    readonly List<string> currentNamespace = new();

    sealed class ParseError : Exception { }

    /// <summary>너무 깊게 겹친 코드: 이어서 읽지 않고 끝냄</summary>
    sealed class TooDeep : Exception
    {
        public TooDeep(Diagnostic error) => Error = error;
        /// <summary>끝낸 뒤에 넣음 (미리 읽어 보던 중이면 그때까지 넣은 오류는 지워지므로)</summary>
        public Diagnostic Error { get; }
    }

    /// <summary>
    /// 트리의 깊이. 파서와 그 뒤의 단계, 실행이 모두 트리를 재귀로 따라가므로, 이보다 깊은 코드가 스택을 넘쳐서
    /// 프로그램을 죽이지 않게 여기서 막음 (1.x와 같은 값). <c>a + b + c</c>와 else if는 괄호 없이도 깊어짐
    /// </summary>
    const int MaxDepth = 600;
    /// <summary>괄호와 블록이 겹칠수 있는 깊이. JIT가 만드는 코드의 크기와 스택은 이 깊이의 제곱으로 커짐</summary>
    const int MaxNesting = 200;
    int nesting;
    /// <summary>지금 읽는 문장이나 식을 감싼 깊이</summary>
    int depth;
    /// <summary>지금 읽는 것의 안에서 다 읽은 부분의 높이 (<c>a + b + c</c>처럼 왼쪽으로 겹치는 것은 재귀 없이 커짐)</summary>
    int height;

    /// <summary>한 단계 들어감. 돌려준 값은 <see cref="leave"/>에</summary>
    int enter()
    {
        if (depth >= MaxDepth || nesting > MaxNesting)
            throw tooDeep();
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new TooDeep(new Diagnostic(file , peek().Pos , NoStack , JyunoErrorCode.Syntax));
        depth++;
        int siblings = height;
        height = 0;
        return siblings;
    }

    void leave(int siblings)
    {
        depth--;
        height = Math.Max(siblings , height + 1);
    }

    /// <summary>다 읽은 것을 왼쪽으로 한번 더 감쌈</summary>
    void grow(int by = 1)
    {
        if ((height += by) > MaxDepth)
            throw tooDeep();
    }

    internal const string NoStack = "컴파일할 스택이 부족합니다. (코드가 깊게 겹쳐 있거나 호출한 스레드의 스택이 작습니다. 중간 결과를 변수에 넣거나 함수로 나누세요)";

    TooDeep tooDeep() => new(new Diagnostic(file , peek().Pos , $"코드가 너무 깊게 겹쳐 있습니다. (괄호와 블록은 {MaxNesting}번, 이어 쓴 연산자와 else if는 {MaxDepth}개까지. 중간 결과를 변수에 넣거나 함수로 나누세요)" , JyunoErrorCode.Syntax));

    /// <summary>지금 읽는 문장이 클래스나 구조체 본문의 맨 바깥 문장 (private, 프로퍼티, 인덱서를 쓸수 있는 자리)</summary>
    bool typeBodyTop;
    /// <summary>다음 <see cref="statements"/>가 클래스나 구조체의 본문</summary>
    bool enterTypeBody;

    /// <summary>tryType가 '>>'를 '>' 두개로 나눈 자리와 원래 토큰 (선행 탐색이 실패해서 되돌아갈 때 다시 합침)</summary>
    readonly List<(int at, Token original)> splits = new();

    /// <summary>되돌아올 자리 (위치와 그때까지 나눈 '>>')</summary>
    (int index, int splits) mark() => (index, splits.Count);

    /// <summary>선행 탐색이 실패: 위치를 되돌리고 그 뒤에 나눈 '>>'를 다시 합침 ('a < b >> 1'을 식으로 읽게)</summary>
    void reset((int index, int splits) m)
    {
        while (splits.Count > m.splits)
        {
            var (at, original) = splits[^1];
            splits.RemoveAt(splits.Count - 1);
            tokens.RemoveAt(at + 1);
            tokens[at] = original;
        }
        index = m.index;
    }

    Parser(List<Token> tokens , string? file , List<Diagnostic> diagnostics , IEnumerable<string>? knownTypes , DeclaredTypes declared)
    {
        this.tokens = tokens;
        this.file = file;
        this.diagnostics = diagnostics;
        this.declared = declared;
        if (knownTypes is not null)
            typeNames.UnionWith(knownTypes);
        typeNames.UnionWith(declared.Top);
        typeNames.UnionWith(declared.Imported);
    }

    /// <param name="knownTypes">라이브러리의 타입 이름 (<c>DateTime d</c>를 처음 값으로 선언하는 문장으로 읽음)</param>
    public static CompilationUnit Parse(string source , string? file , List<Diagnostic> diagnostics , IEnumerable<string>? knownTypes = null) =>
        Parse(source , file , diagnostics , knownTypes , null , Library.Limits.DefaultMaxBigIntegerBits);

    /// <param name="addTypes">이 파일이 선언한 타입의 이름에 다른 파일의 것(import, REPL의 이전 조각)을 더하는 함수</param>
    /// <param name="maxBigIntegerBits">bigint 상수의 최대 비트 수</param>
    internal static CompilationUnit Parse(string source , string? file , List<Diagnostic> diagnostics , IEnumerable<string>? knownTypes , Action<DeclaredTypes>? addTypes , int maxBigIntegerBits)
    {
        var tokens = Lexer.Tokenize(source , file , diagnostics , maxBigIntegerBits);
        var declared = DeclaredTypes.Collect(tokens);
        addTypes?.Invoke(declared);
        var parser = new Parser(tokens , file , diagnostics , knownTypes , declared);
        try
        {
            return new CompilationUnit { Statements = parser.statements(top: true) , File = file };
        }
        catch (TooDeep deep)
        {
            diagnostics.Add(deep.Error);
            return new CompilationUnit { Statements = new List<Stmt>() , File = file };
        }
    }

    // ---------- 도우미 ----------
    Token peek(int offset = 0) => tokens[Math.Min(index + offset , tokens.Count - 1)];
    Token next() => tokens[index < tokens.Count - 1 ? index++ : index];
    bool at(TokenKind kind) => peek().Kind == kind;
    bool atKeyword(string word) => peek().IsKeyword(word);
    bool accept(TokenKind kind)
    {
        if (!at(kind))
            return false;
        next();
        return true;
    }
    Token expect(TokenKind kind , string what)
    {
        if (at(kind))
            return next();
        throw error(peek().Pos , $"{what}이(가) 필요한데 {peek()}이(가) 있습니다." + reservedHint(peek()));
    }

    /// <summary>예약어를 쓴 곳의 안내 (예약어가 아니면 비어 있음)</summary>
    static string reservedHint(Token t) => t.Kind != TokenKind.Keyword || !Lexer.Reserved.Contains(t.Text) ? "" : t.Text switch {
        "is" or "as" => $" ('{t.Text}'는 예약어입니다. 타입을 확인하고 바꾸려면 'x -> T'를 쓰세요. 아니면 null이 됩니다)",
        "public" => " ('public'은 예약어입니다. 멤버는 적지 않으면 public입니다)",
        "override" => " ('override'는 예약어입니다. 부모의 메서드와 같은 이름, 매개변수, 반환 타입으로 적으면 다시 정의합니다)",
        _ => $" ('{t.Text}'은(는) 예약어라서 이름으로도 쓸수 없습니다)"
    };

    string identifier(string what)
    {
        var t = peek();
        if (t.Kind == TokenKind.Identifier)
            return next().Text;
        // 'int record': 타입 다음의 이름이 예약어
        if (t.Kind == TokenKind.Keyword && Semantics.PrimType.FromName(t.Text) is not null && peek(1).Kind == TokenKind.Keyword)
            t = peek(1);
        if (t.Kind == TokenKind.Keyword)
            throw error(t.Pos , $"'{t.Text}'은(는) 키워드라서 {what}으로 쓸수 없습니다.");
        throw error(t.Pos , $"{what}이(가) 필요한데 {t}이(가) 있습니다.");
    }

    // 새로 만드는 이름 (변수, 함수, for 변수, 상수): 1.x와 달리 점이 들어갈수 없음
    string declaredName(string what)
    {
        string name = identifier(what);
        if (at(TokenKind.Dot) && peek(1).Kind == TokenKind.Identifier)
            throw error(peek().Pos , $"{what}에는 점을 쓸수 없습니다. ('{name}.{peek(1).Text}') 2.0에서 점은 멤버 접근입니다.");
        return name;
    }
    ParseError error(SourcePos pos , string message)
    {
        diagnostics.Add(new Diagnostic(file , pos , message , JyunoErrorCode.Syntax));
        return new ParseError();
    }
    void skipNewLines()
    {
        while (at(TokenKind.NewLine))
            next();
    }
    /// <summary>지금 읽는 문장이 switch의 <c>상수 => 문장</c> (쉼표와 닫는 대괄호에서도 끝남)</summary>
    bool inSwitchArm;
    bool atTerminator() => at(TokenKind.NewLine) || at(TokenKind.RBrace) || at(TokenKind.End) || inSwitchArm && (at(TokenKind.Comma) || at(TokenKind.RBracket));

    // 오류가 난 문장을 건너뜀 (같은 깊이의 줄 끝이나 닫는 중괄호까지)
    void synchronize()
    {
        // 줄바꿈이 토큰이 되는 괄호: '{'와 switch의 '[' (다른 대괄호는 짝을 맞추려고 넣음)
        var open = new Stack<char>();
        while (!at(TokenKind.End))
        {
            var t = peek();
            if (t.Kind == TokenKind.LBrace)
                open.Push('{');
            else if (t.Kind == TokenKind.LBracket)
                open.Push(t.SwitchCases ? 's' : '[');
            else if (t.Kind == TokenKind.RBracket)
            {
                if (open.Count > 0 && open.Peek() != '{')
                    open.Pop();
            }
            else if (t.Kind == TokenKind.RBrace)
            {
                while (open.Count > 0 && open.Peek() != '{')
                    open.Pop();
                if (open.Count == 0)
                    return;
                open.Pop();
            }
            else if (t.Kind == TokenKind.NewLine && !open.Any(c => c is '{' or 's'))
                return;
            next();
        }
    }

    // ---------- 문장 ----------
    List<Stmt> statements(bool top , bool functionBody = false)
    {
        var list = new List<Stmt>();
        bool typeBody = enterTypeBody;
        enterTypeBody = false;
        bool saved = typeBodyTop, savedArm = inSwitchArm;
        inSwitchArm = false;
        nesting++;
        int siblings = enter();
        try
        {
            // '{ int k => Tok k }': 본문이 '타입 이름'뿐이면 변수 선언이 아니라 생성자를 부르는 식
            if (functionBody && !typeBody && onlyConstructorCall())
            {
                skipNewLines();
                var pos = peek().Pos;
                list.Add(new ExprStmt { Expr = fullExpr(noLambda: false) , Pos = pos });
            }
            statementsCore(list , top , typeBody);
        }
        finally
        {
            leave(siblings);
            nesting--;
            typeBodyTop = saved;
            inSwitchArm = savedArm;
        }
        return list;
    }

    /// <summary>본문이 (<c>'{'</c> 뒤부터 <c>'}'</c>까지) 타입과 이름 하나뿐인지 (미리보기, 위치를 바꾸지 않음)</summary>
    bool onlyConstructorCall()
    {
        var save = mark();
        int diags = diagnostics.Count;
        try
        {
            skipNewLines();
            var t = peek();
            if (t.Kind is not (TokenKind.Identifier or TokenKind.Keyword) || !tryType(out var type) || type.Nullable && type.ArrayRank == 0)
                return false;
            // 'int x'는 값을 만드는 식이 아님 ('int[] n'은 길이 n인 배열)
            bool creates = type.ArrayRank > 0 || t.Kind == TokenKind.Identifier
                && (type.Args.Count > 0 || (type.Name.Contains('.') ? declared.Dotted.Contains(type.Name) : knownTypeName(type.Name)));
            if (!creates || !at(TokenKind.Identifier))
                return false;
            next();
            skipNewLines();
            return at(TokenKind.RBrace);
        }
        finally
        {
            reset(save);
            diagnostics.RemoveRange(diags , diagnostics.Count - diags);
        }
    }

    void statementsCore(List<Stmt> list , bool top , bool typeBody)
    {
        while (true)
        {
            typeBodyTop = typeBody;
            skipNewLines();
            if (at(TokenKind.End))
                break;
            if (at(TokenKind.RBrace))
            {
                if (!top)
                    break;
                error(peek().Pos , "여는 중괄호({) 없이 닫는 중괄호(})가 있습니다.");
                next();
                continue;
            }
            try
            {
                list.Add(statement());
                if (atKeyword("switch"))
                    throw error(peek().Pos , "switch를 인자로 넘기려면 괄호로 감싸세요. (Console.WriteLine (switch x [ ... ]))");
                if (!atTerminator())
                    throw error(peek().Pos , $"문장이 끝난 뒤에 {peek()}이(가) 남아 있습니다." + reservedHint(peek()));
            }
            catch (ParseError)
            {
                synchronize();
            }
        }
    }

    BlockStmt block()
    {
        var open = expect(TokenKind.LBrace , "여는 중괄호({)");
        var body = statements(top: false);
        var close = peek();
        if (!accept(TokenKind.RBrace))
            throw error(open.Pos , "블록의 닫는 중괄호(})가 없습니다.");
        return new BlockStmt { Statements = body , Pos = open.Pos , End = close.Pos };
    }

    // 줄바꿈 뒤에 이 키워드가 오면 줄바꿈을 건너뜀 (} 다음 줄의 else, catch, finally)
    bool acceptAfterNewLines(string keyword)
    {
        int i = 0;
        while (peek(i).Kind == TokenKind.NewLine)
            i++;
        if (!peek(i).IsKeyword(keyword))
            return false;
        index += i + 1;
        return true;
    }

    Stmt statement()
    {
        int siblings = enter();
        try
        {
            return statementCore();
        }
        finally
        {
            leave(siblings);
        }
    }

    Stmt statementCore()
    {
        var t = peek();
        var pos = t.Pos;
        if (t.Kind == TokenKind.Keyword)
        {
            switch (t.Text)
            {
                case "using":
                    next();
                    return new UsingStmt { Name = qualifiedName() , Pos = pos };
                case "import":
                    next();
                    return new ImportStmt { Path = fullExpr(noLambda: false) , Pos = pos };
                case "namespace":
                {
                    next();
                    var ns = qualifiedName();
                    currentNamespace.AddRange(ns);
                    try
                    {
                        return new NamespaceDecl { Name = ns , Body = block() , Pos = pos };
                    }
                    finally
                    {
                        currentNamespace.RemoveRange(currentNamespace.Count - ns.Count , ns.Count);
                    }
                }
                case "if":
                    return ifStatement();
                case "while":
                    next();
                    return new WhileStmt { Condition = fullExpr(noLambda: true) , Body = block() , Pos = pos };
                case "repeat":
                    next();
                    return new RepeatStmt { Count = fullExpr(noLambda: true) , Body = block() , Pos = pos };
                case "ttl":
                    next();
                    return new TtlStmt { Seconds = fullExpr(noLambda: true) , Body = block() , Pos = pos };
                case "yield":
                    next();
                    return new YieldStmt { Body = block() , Pos = pos };
                case "lock":
                    next();
                    return new LockStmt { Target = peek().Kind == TokenKind.LBrace ? null : fullExpr(noLambda: true) , Body = block() , Pos = pos };
                case "unchecked":
                {
                    next();
                    if (!at(TokenKind.LBrace))
                        throw error(peek().Pos , "unchecked 뒤에는 블록이 필요합니다. (unchecked { hash = hash * 31 + c })");
                    var wrapping = block();
                    wrapping.Unchecked = true;
                    return wrapping;
                }
                case "for":
                {
                    next();
                    string name = declaredName("for의 변수 이름");
                    if (!atKeyword("in"))
                        throw error(peek().Pos , "for 변수 뒤에는 in이 필요합니다. (for x in 목록 { ... })");
                    next();
                    return new ForStmt { Variable = name , Source = fullExpr(noLambda: true) , Body = block() , Pos = pos };
                }
                case "try":
                    return tryStatement();
                case "break":
                    next();
                    return new BreakStmt { Pos = pos };
                case "continue":
                    next();
                    return new ContinueStmt { Pos = pos };
                case "return":
                    next();
                    return new ReturnStmt { Value = atTerminator() ? null : fullExpr(noLambda: false) , Pos = pos };
                case "throw":
                    next();
                    return new ThrowStmt { Value = atTerminator() ? null : fullExpr(noLambda: false) , Pos = pos };
                case "const":
                    return constDeclaration();
                case "constexpr":
                    return constexprDeclaration();
                case "else":
                    throw error(pos , "else 앞에 if 블록이 없습니다.");
                case "catch":
                case "finally":
                    throw error(pos , $"{t.Text} 앞에 try 블록이 없습니다.");
                case "in":
                    throw error(pos , "in은 for에서만 씁니다.");
                case "class":
                    return typeDeclaration(TypeDeclKind.Class);
                case "struct":
                    return typeDeclaration(TypeDeclKind.Struct);
                case "interface":
                    return typeDeclaration(TypeDeclKind.Interface);
                case "enum":
                    return enumDeclaration();
                case "base" when peek(1).Kind == TokenKind.Assign:
                {
                    next();
                    next();
                    if (atTerminator())
                        throw error(pos , "base = 뒤에 부모 타입이 필요합니다. (base = Animal \"meow\")");
                    var e = fullExpr(noLambda: false);
                    e = e.AsCall?.Call ?? e; // 'base = Animal -5'
                    return e switch {
                        CallExpr { Callee: NameExpr or MemberExpr } call => new BaseStmt { Type = call.Callee , Args = call.Args , Pos = pos },
                        NameExpr or MemberExpr => new BaseStmt { Type = e , Args = Array.Empty<Expr>() , Pos = pos },
                        _ => throw error(pos , "base = 뒤에는 부모 타입과 생성자의 인자를 씁니다. (base = Animal \"meow\")")
                    };
                }
                case "this" when peek(1).Kind == TokenKind.Identifier:
                    return implementsStatement();
                case "operator":
                    throw error(pos , "연산자 오버로드에는 반환 타입이 필요합니다. (Vec2 operator+ { Vec2 a, Vec2 b => ... })");
                case "private":
                    return privateMember();
            }
            // 'int[n]', 'char[66, 'b']'은 배열을 만드는 식 ('int[] xs'는 선언)
            bool arrayCreation = IsTypeKeyword(t.Text) && peek(1).Kind == TokenKind.LBracket && !peek(1).SpaceBefore && peek(2).Kind != TokenKind.RBracket;
            if (t.Text == "auto" || t.Text == "void" || IsTypeKeyword(t.Text) && !arrayCreation)
                return declaration(constexpr: false);
        }
        if (t.Kind == TokenKind.LBrace)
            return block();
        if (t.Kind == TokenKind.Identifier && !inSwitchArm && looksLikeTypedDeclaration())
            return declaration(constexpr: false);
        // 'addconst { constexpr int x => ... }': 람다의 매개변수는 constexpr일수 없으니 반환 타입을 빼먹은 함수 선언
        if (t.Kind == TokenKind.Identifier && peek(1).Kind == TokenKind.LBrace && peek(2).IsKeyword("constexpr") && arrowAhead(2))
            throw error(pos , $"함수 선언에는 반환 타입이 필요합니다. ('auto {t.Text} {{ constexpr ... => ... }}')");
        // 식 문장 또는 대입
        var target = fullExpr(noLambda: false);
        var op = peek().Kind switch {
            TokenKind.Assign => (BinaryOp?)null,
            TokenKind.PlusAssign => BinaryOp.Add,
            TokenKind.MinusAssign => BinaryOp.Sub,
            TokenKind.StarAssign => BinaryOp.Mul,
            TokenKind.SlashAssign => BinaryOp.Div,
            TokenKind.PercentAssign => BinaryOp.Rem,
            TokenKind.AmpAssign => BinaryOp.And,
            TokenKind.PipeAssign => BinaryOp.Or,
            TokenKind.CaretAssign => BinaryOp.Xor,
            TokenKind.LessLessAssign => BinaryOp.Shl,
            TokenKind.GreaterGreaterAssign => BinaryOp.Shr,
            TokenKind.QuestionQuestionAssign => BinaryOp.Coalesce,
            _ => (BinaryOp?)(BinaryOp)(-1)
        };
        if (op is BinaryOp o && (int)o == -1)
            return new ExprStmt { Expr = target , Pos = pos };
        var assignTok = next();
        if (atTerminator())
            throw error(assignTok.Pos , "대입할 값이 없습니다. (2.0에는 변수 삭제 'x ='가 없습니다)");
        if (target is LiteralExpr)
            throw error(pos , "상수에는 대입할수 없습니다. (1.x의 '5 = x' 대신 'const x = 5'를 쓰세요)");
        var value = fullExpr(noLambda: false);
        return new AssignStmt { Target = target , Op = op , Value = value , Pos = pos };
    }

    // 'private 필드 = 값', 'private int x', 'private void M { }', 'private int P, get { ... }' (클래스와 구조체 본문의 맨 바깥에만)
    Stmt privateMember()
    {
        var pos = next().Pos;
        if (!typeBodyTop)
            throw error(pos , "private은 클래스와 구조체 본문에서 필드, 메서드, 프로퍼티 앞에만 씁니다.");
        if (atKeyword("private"))
            throw error(peek().Pos , "private이 두번 있습니다.");
        if (atTerminator())
            throw error(pos , "private 뒤에 필드, 메서드, 프로퍼티가 필요합니다.");
        var inner = statement();
        switch (inner)
        {
            case VarDeclStmt { Const: false } d:
                d.Private = true;
                return d;
            case AssignStmt { Target: NameExpr { Global: false } , Op: null } a:
                a.Private = true;
                return a;
            case FuncDecl { Operator: null } f:
                f.Private = true;
                return f;
            case FuncDecl:
                throw error(pos , "연산자 오버로드에는 private을 쓸수 없습니다. (연산자는 어디서나 쓰는 전역 함수입니다)");
            case PropertyDecl p:
                p.Private = true;
                return p;
            case VarDeclStmt { Const: true }:
                throw error(pos , "const에는 private을 쓸수 없습니다.");
            default:
                throw error(pos , "private은 필드, 메서드, 프로퍼티 앞에만 씁니다.");
        }
    }

    /// <summary>점 없는 이름이 여기서 보이는 타입 이름인지 (최상위나 라이브러리의 타입, 지금 네임스페이스나 using한 네임스페이스의 타입)</summary>
    bool knownTypeName(string name)
    {
        if (typeNames.Contains(name) || typeParamNames.Contains(name))
            return true;
        if (!declared.Spaced.TryGetValue(name , out var spaces))
            return false;
        string current = string.Join("." , currentNamespace);
        foreach (var ns in spaces)
            if (declared.Usings.Contains(ns) || current == ns || current.StartsWith(ns + "." , StringComparison.Ordinal))
                return true;
        return false;
    }

    internal static bool IsTypeKeyword(string word) => word is "sbyte" or "byte" or "short" or "ushort" or "int" or "uint"
        or "long" or "ulong" or "float" or "double" or "decimal" or "char" or "bool" or "string" or "object" or "bigint";

    // 식별자로 시작하는 문장이 List<int> xs = ... 같은 선언인지
    bool looksLikeTypedDeclaration()
    {
        // 'Animal a = 값', 'Animal Make, string name { }': 이름 두개 뒤에 = 이나 , 가 오면 호출일수 없으므로 선언
        // 'Animal Make { }': 이 파일이 선언한 타입이면 함수 선언 (아니면 람다를 넘기는 호출)
        {
            int i = 0;
            string path = peek().Text;
            while (peek(i + 1).Kind == TokenKind.Dot && peek(i + 2).Kind == TokenKind.Identifier)
            {
                i += 2;
                path += "." + peek(i).Text;
            }
            // 'Vec2 operator+ { ... }': 연산자 오버로드
            if (peek(i + 1).IsKeyword("operator"))
                return true;
            // 'Vec2 this[], get { ... }': 인덱서
            if (atIndexerName(i + 1))
                return true;
            if (peek(i + 1).Kind == TokenKind.Identifier)
            {
                var after = peek(i + 2).Kind;
                // 'T Max<T> { ... }': 이름 바로 뒤에 타입 매개변수가 오고 그 뒤가 본문이면 제네릭 함수 선언
                if (after == TokenKind.Less && !peek(i + 2).SpaceBefore && typeParametersThenBrace(i + 2))
                    return true;
                if (after is TokenKind.Assign or TokenKind.Comma)
                    return true;
                // 점으로 이은 머리는 그 전체가 타입 이름일 때만 (C#처럼 'm.Circle r'은 값 m의 멤버 Circle을 부름)
                bool known = i == 0 ? knownTypeName(path) : declared.Dotted.Contains(path);
                if (after == TokenKind.LBrace && known)
                    return true;
                // 'Point p': 이 파일이 선언한 타입이면 처음 값으로 선언 (아니면 인자 하나인 호출)
                if (after is TokenKind.NewLine or TokenKind.End or TokenKind.RBrace && known)
                    return true;
            }
            // 'Geo.Box<int> b = ...': 점으로 이은 제네릭 타입. '=' 말고는 선언한 타입일 때만 ('b.Map<int> f'는 메서드 호출)
            if (i > 0)
            {
                var mark = peek(i + 1);
                bool dotted = declared.Dotted.Contains(path);
                if (mark.Kind == TokenKind.Less && !mark.SpaceBefore)
                    return typedDeclarationAhead(assignOnly: !dotted);
                // 'Geo.Box[] bs = ...', 'Geo.Box? b = null'
                return dotted && (mark.Kind == TokenKind.Question || mark.Kind == TokenKind.LBracket && !mark.SpaceBefore && peek(i + 2).Kind == TokenKind.RBracket)
                    && typedDeclarationAhead(assignOnly: false);
            }
        }
        // 제네릭(<), 배열([]), null 가능(?) 표시가 있는 타입만 (그냥 'Foo bar'는 함수 호출)
        var second = peek(1);
        if (second.Kind != TokenKind.Less && second.Kind != TokenKind.Question
            && !(second.Kind == TokenKind.LBracket && !second.SpaceBefore && peek(2).Kind == TokenKind.RBracket))
            return false;
        return typedDeclarationAhead(assignOnly: false);
    }

    /// <summary>타입 표기 뒤에 선언하는 이름이 오는지 (미리보기, 위치를 바꾸지 않음). <paramref name="assignOnly"/>: '타입 이름 =' 만</summary>
    bool typedDeclarationAhead(bool assignOnly)
    {
        var save = mark();
        int diags = diagnostics.Count;
        try
        {
            if (!tryType(out _))
                return false;
            if (atKeyword("operator") || atIndexerName(0))
                return true;
            if (!at(TokenKind.Identifier))
                return false;
            var after = peek(1).Kind;
            if (assignOnly)
                return after == TokenKind.Assign;
            // 'List<U> Map<T, U> { ... }'
            if (after == TokenKind.Less && !peek(1).SpaceBefore && typeParametersThenBrace(1))
                return true;
            return after is TokenKind.Assign or TokenKind.Comma or TokenKind.LBrace or TokenKind.NewLine or TokenKind.RBrace or TokenKind.End;
        }
        finally
        {
            reset(save);
            diagnostics.RemoveRange(diags , diagnostics.Count - diags);
        }
    }

    Stmt constDeclaration()
    {
        bool constexpr = atKeyword("constexpr");
        var pos = next().Pos;
        TypeSyntax? type = null;
        var save = mark();
        if (atKeyword("auto"))
            next();
        else if (tryType(out var t) && at(TokenKind.Identifier))
            type = t;
        else
            reset(save);
        string name = declaredName("상수 이름");
        expect(TokenKind.Assign , "'='");
        if (atTerminator())
            throw error(peek().Pos , "상수에는 값이 필요합니다.");
        var value = fullExpr(noLambda: false);
        return new VarDeclStmt { Type = type , Auto = type is null , Const = true , Constexpr = constexpr , Name = name , Init = value , Pos = pos };
    }

    // 'constexpr fibo = [0, 1, 1]', 'constexpr int x = 5'는 상수, 'constexpr int Sq { int x => ... }'는 함수
    Stmt constexprDeclaration()
    {
        var save = mark();
        next();
        bool variable = at(TokenKind.Identifier) && peek(1).Kind == TokenKind.Assign;
        if (!variable)
        {
            if (atKeyword("auto"))
                next();
            else if (!tryType(out _))
                throw error(peek().Pos , "constexpr 뒤에는 상수나 함수의 선언이 필요합니다. (constexpr xs = [1, 2], constexpr int F { int x => ... })");
            variable = at(TokenKind.Identifier) && peek(1).Kind is TokenKind.Assign or TokenKind.NewLine or TokenKind.End or TokenKind.RBrace;
        }
        reset(save);
        if (variable)
            return constDeclaration();
        next();
        return declaration(constexpr: true);
    }

    /// <summary>
    /// <c>enum Num { One = 1, 2 = Two, const int Three = 3, Four }</c>.
    /// 상수 선언(<c>값 = 이름</c>, <c>const 이름 = 값</c>)이든 변수 선언(<c>이름 = 값</c>, <c>int 이름 = 값</c>)이든 모두 멤버
    /// </summary>
    Stmt enumDeclaration()
    {
        var pos = next().Pos;
        string name = identifier("enum 이름");
        if (at(TokenKind.Less))
            throw error(peek().Pos , "enum은 제네릭일수 없습니다.");
        if (!at(TokenKind.LBrace))
            throw error(peek().Pos , "enum 본문의 여는 중괄호({)가 필요합니다. (enum Num { One = 1 })");
        var open = next();
        TypeSyntax? underlying = null;
        var members = new List<EnumMember>();
        while (true)
        {
            while (at(TokenKind.NewLine) || at(TokenKind.Comma) && members.Count > 0)
                next();
            if (at(TokenKind.RBrace) || at(TokenKind.End))
                break;
            try
            {
                if (atKeyword("base"))
                {
                    var bpos = next().Pos;
                    expect(TokenKind.Assign , "'='");
                    if (!tryType(out var bt))
                        throw error(peek().Pos , "base = 뒤에는 값의 타입이 필요합니다. (base = int)");
                    if (underlying is not null)
                        throw error(bpos , "base가 두번 있습니다.");
                    if (members.Count > 0)
                        throw error(bpos , "base는 멤버보다 먼저 적어야 합니다.");
                    underlying = bt;
                }
                else
                    members.Add(enumMember());
                if (!atTerminator() && !at(TokenKind.Comma))
                    throw error(peek().Pos , $"enum의 멤버 뒤에 {peek()}이(가) 남아 있습니다. 멤버는 줄바꿈이나 쉼표로 나눕니다.");
                if (at(TokenKind.Comma))
                    next();
            }
            catch (ParseError)
            {
                synchronize();
            }
        }
        if (!accept(TokenKind.RBrace))
            throw error(open.Pos , "enum의 닫는 중괄호(})가 없습니다.");
        return new EnumDecl { Name = name , Base = underlying , Members = members , Pos = pos };
    }

    EnumMember enumMember()
    {
        var pos = peek().Pos;
        if (at(TokenKind.Identifier))
        {
            var after = peek(1).Kind;
            // 'Four': 앞의 값에 1을 더함
            if (after is TokenKind.NewLine or TokenKind.Comma or TokenKind.RBrace or TokenKind.End)
                return new EnumMember { Name = next().Text , Pos = pos };
            // 'One = 1'
            if (after == TokenKind.Assign)
                return new EnumMember { Name = next().Text , Value = enumValue() , Pos = pos };
        }
        bool constant = atKeyword("const") || atKeyword("constexpr");
        if (constant)
            next();
        // 'const One = 1', 'int One = 1', 'auto One = 1'
        TypeSyntax? type = null;
        var save = mark();
        if (atKeyword("auto"))
            next();
        else if (tryType(out var t) && at(TokenKind.Identifier))
            type = t;
        else
            reset(save);
        if (at(TokenKind.Identifier) && peek(1).Kind == TokenKind.Assign)
            return new EnumMember { Name = next().Text , Type = type , Value = enumValue() , Pos = pos };
        if (constant || type is not null)
        {
            if (at(TokenKind.Identifier) && peek(1).Kind == TokenKind.LBrace)
                throw error(pos , "enum 안에는 값만 쓸수 있습니다. 함수는 밖에 선언하세요.");
            string missing = identifier("enum의 멤버 이름");
            throw error(peek().Pos , $"enum의 멤버 '{missing}'에 값이 필요합니다. ({missing} = 값)");
        }
        // '4 = Four': 값이 먼저인 상수 선언
        var value = fullExpr(noLambda: true);
        if (!accept(TokenKind.Assign))
            throw error(pos , "enum 안에는 '이름 = 값', '값 = 이름', '이름'만 쓸수 있습니다.");
        return new EnumMember { Name = identifier("enum의 멤버 이름") , Value = value , Pos = pos };
    }

    Expr enumValue()
    {
        var assign = next();
        if (atTerminator() || at(TokenKind.Comma))
            throw error(assign.Pos , "'=' 뒤에 값이 필요합니다.");
        return fullExpr(noLambda: false);
    }

    // switch 값 [ 상수 => 식, 상수 { 본문 }, 기본값 ]
    Expr switchExpr()
    {
        var pos = next().Pos;
        if (atTerminator() || peek().SwitchCases)
            throw error(pos , "switch 뒤에 값이 필요합니다. (switch x [ 1 => \"one\" ])");
        var value = fullExpr(noLambda: true);
        if (!peek().SwitchCases)
            throw error(peek().Pos , at(TokenKind.LBrace)
                ? "switch의 케이스는 대괄호 안에 씁니다. (switch x [ 1 => \"one\" ])"
                : $"switch의 값 뒤에는 케이스 목록이 필요한데 {peek()}이(가) 있습니다. (switch x [ 1 => \"one\" ])");
        int start = index;
        next();
        var cases = new List<SwitchCase>();
        bool savedColon = keyColon, savedArm = inSwitchArm, savedTop = typeBodyTop;
        keyColon = false;
        inSwitchArm = false;
        typeBodyTop = false;
        try
        {
            while (true)
            {
                skipNewLines();
                if (at(TokenKind.RBracket))
                    break;
                if (at(TokenKind.End) || at(TokenKind.RBrace))
                    throw error(tokens[start].Pos , "switch의 닫는 대괄호(])가 없습니다.");
                if (cases.Count > 0 && cases[^1].Constant is null)
                    throw error(cases[^1].Pos , "상수가 없는 기본 케이스는 마지막에 하나만 쓸수 있습니다. (케이스는 '상수 => 식'이나 '상수 { 본문 }'이고, 여러 상수를 묶으려면 '1 => continue'로 다음 케이스에 잇습니다)");
                cases.Add(switchCase());
                if (!at(TokenKind.NewLine) && !at(TokenKind.RBracket) && !accept(TokenKind.Comma))
                    throw error(peek().Pos , $"케이스 뒤에 {peek()}이(가) 남아 있습니다. 케이스는 줄바꿈이나 쉼표로 나눕니다.");
            }
            next();
        }
        catch (ParseError)
        {
            skipBrackets(start);
            throw;
        }
        finally
        {
            keyColon = savedColon;
            inSwitchArm = savedArm;
            typeBodyTop = savedTop;
        }
        if (cases.Count == 0)
            throw error(pos , "switch에 케이스가 없습니다.");
        if (cases[^1] is { Constant: not null , Body: null } last)
            throw error(last.Pos , "마지막 케이스의 '=> continue'는 이어질 다음 케이스가 없습니다. (아무것도 하지 않으려면 '상수 { }')");
        return new SwitchExpr { Value = value , Cases = cases , Pos = pos };
    }

    SwitchCase switchCase()
    {
        var pos = peek().Pos;
        // '{ 본문 }': 기본 케이스 ('{ x => ... }'는 값이 람다인 기본 케이스)
        if (at(TokenKind.LBrace) && arrowAhead(1))
            return new SwitchCase { Body = switchArm(isDefault: true) , Pos = pos };
        if (at(TokenKind.LBrace))
            return new SwitchCase { Body = block() , Pos = pos };
        // 'return 0', 'throw "?"'도 기본 케이스가 될수 있음
        if (peek().Kind == TokenKind.Keyword && peek().Text is "return" or "throw" or "break" or "continue")
            return new SwitchCase { Body = switchArm(isDefault: true) , Pos = pos };
        var save = mark();
        var constant = fullExpr(noLambda: true);
        if (accept(TokenKind.Arrow))
            return new SwitchCase { Constant = constant , Body = switchArm(isDefault: false) , Pos = pos };
        if (at(TokenKind.LBrace))
            return new SwitchCase { Constant = constant , Body = block() , Pos = pos };
        // 상수가 없으면 기본 케이스. 값뿐이면 읽은 것을 그대로 쓰고(겹친 switch를 두번씩 읽지 않도록), 'x = 1'이면 문장으로 다시 읽음
        if ((at(TokenKind.NewLine) || at(TokenKind.Comma) || at(TokenKind.RBracket)) && !(tokens[save.index] is { Kind: TokenKind.Keyword } t && IsTypeKeyword(t.Text)))
            return new SwitchCase { Body = new ExprStmt { Expr = constant , Pos = pos } , Pos = pos };
        reset(save);
        return new SwitchCase { Body = switchArm(isDefault: true) , Pos = pos };
    }

    /// <summary><c>=></c> 뒤의 문장 하나. <c>상수 => continue</c>면 null (다음 케이스로 이어짐)</summary>
    Stmt? switchArm(bool isDefault)
    {
        var t = peek();
        if (at(TokenKind.NewLine) || at(TokenKind.Comma) || at(TokenKind.RBracket))
            throw error(t.Pos , "'=>' 뒤에 식이 필요합니다.");
        inSwitchArm = true;
        try
        {
            if (t.IsKeyword("break"))
                throw error(t.Pos , "switch의 케이스는 저절로 끝나서 break가 필요없습니다. 아무것도 하지 않으려면 '상수 { }', 반복문을 끝내려면 '상수 { break }'로 쓰세요.");
            if (t.IsKeyword("continue"))
            {
                next();
                if (isDefault)
                    throw error(t.Pos , "기본 케이스 뒤에는 이어질 케이스가 없습니다. 반복문의 다음 차례로 가려면 '{ continue }'로 쓰세요.");
                return null;
            }
            if (at(TokenKind.LBrace))
                return new ExprStmt { Expr = fullExpr(noLambda: false) , Pos = t.Pos };
            var body = statement();
            if (body is not (ExprStmt or AssignStmt or ReturnStmt or ThrowStmt))
                throw error(t.Pos , "'=>' 뒤에는 식이나 문장 하나만 쓸수 있습니다. 여러 문장은 '상수 { 본문 }'으로 쓰세요.");
            return body;
        }
        finally
        {
            inSwitchArm = false;
        }
    }

    /// <summary>구문 오류가 난 대괄호를 닫는 곳까지 건너뜀 (짝이 없으면 그대로)</summary>
    void skipBrackets(int start)
    {
        int depth = 0;
        for (int i = start ; i < tokens.Count ; i++)
        {
            var k = tokens[i].Kind;
            if (k is TokenKind.LBracket or TokenKind.LParen or TokenKind.LBrace)
                depth++;
            else if (k is TokenKind.RBracket or TokenKind.RParen or TokenKind.RBrace && --depth == 0)
            {
                if (k == TokenKind.RBracket)
                    index = Math.Max(index , i + 1);
                return;
            }
        }
    }

    Stmt declaration(bool constexpr)
    {
        var pos = peek().Pos;
        TypeSyntax? type;
        bool auto = false;
        if (atKeyword("auto"))
        {
            next();
            type = null;
            auto = true;
        }
        else if (!tryType(out type))
            throw error(pos , "타입이 필요합니다.");
        var nameTok = peek();
        if (atKeyword("operator"))
            return operatorDeclaration(type , constexpr , pos);
        if (atIndexerName(0))
        {
            next();
            next();
            next();
            if (!at(TokenKind.Comma) || !atAccessor(1))
                throw error(nameTok.Pos , "인덱서는 'bool this[], get { i => ... }, set { i, v => ... }'처럼 선언합니다.");
            return propertyDeclaration(type , auto , constexpr , "this[]" , indexer: true , pos);
        }
        string name = declaredName(constexpr ? "함수 이름" : "이름");
        if (at(TokenKind.Less) && !peek().SpaceBefore)
        {
            // 'T Max<T> { T a, T b => ... }': 제네릭 함수
            var typeParams = typeParameters("함수");
            if (!at(TokenKind.LBrace))
                throw error(peek().Pos , "제네릭 함수의 타입 매개변수 뒤에는 '{ 매개변수 => 본문 }'이 필요합니다.");
            var gfn = withTypeParams(typeParams , () => (LambdaExpr)lambda());
            return new FuncDecl { ReturnType = type , Constexpr = constexpr , Name = name , TypeParams = typeParams , Params = gfn.Params , Body = gfn.Body , Pos = pos };
        }
        if (at(TokenKind.Comma) && atAccessor(1))
            return propertyDeclaration(type , auto , constexpr , name , indexer: false , pos);
        if (at(TokenKind.Comma))
            throw oldFunctionSyntax(type , auto , name , pos);
        if (at(TokenKind.LBrace))
        {
            // 'auto Add { int a, int b => 본문 }': 매개변수는 람다처럼 중괄호 안의 첫 줄
            var fn = (LambdaExpr)lambda();
            return new FuncDecl { ReturnType = type , Constexpr = constexpr , Name = name , Params = fn.Params , Body = fn.Body , Pos = pos };
        }
        if (constexpr)
            throw error(peek().Pos , $"'{name}' 뒤에 {peek()}이(가) 있습니다. 상수는 'constexpr {name} = 값', 함수는 'constexpr int {name} {{ int x => ... }}'으로 선언합니다.");
        if (type is { Name: "void" })
            throw error(pos , "void는 함수의 반환 타입에만 쓸수 있습니다.");
        if (accept(TokenKind.Assign))
        {
            var init = fullExpr(noLambda: false);
            return new VarDeclStmt { Type = type , Auto = auto , Name = name , Init = init , Pos = pos };
        }
        if (auto)
            throw error(nameTok.Pos , "auto 변수에는 값이 필요합니다. (auto x = 값)");
        if (!atTerminator())
            throw error(peek().Pos , $"선언 뒤에 {peek()}이(가) 있습니다. 값은 '='로 넣습니다.");
        return new VarDeclStmt { Type = type , Name = name , Pos = pos };
    }

    /// <summary><c>this[]</c> (인덱서의 이름)</summary>
    bool atIndexerName(int offset) => peek(offset).IsKeyword("this") && peek(offset + 1).Kind == TokenKind.LBracket
        && !peek(offset + 1).SpaceBefore && peek(offset + 2).Kind == TokenKind.RBracket;

    /// <summary>프로퍼티의 접근자 <c>get {</c>, <c>set {</c>, <c>private get {</c>가 시작되는지</summary>
    bool atAccessor(int offset)
    {
        if (peek(offset).IsKeyword("private"))
            offset++;
        return peek(offset) is { Kind: TokenKind.Identifier , Text: "get" or "set" } && peek(offset + 1).Kind == TokenKind.LBrace;
    }

    // 'int Day, get { return day }, private set { x => day = x }', 'bool this[], get { i => ... }, set { i, v => ... }'
    Stmt propertyDeclaration(TypeSyntax? type , bool auto , bool constexpr , string name , bool indexer , SourcePos pos)
    {
        string what = indexer ? "인덱서" : "프로퍼티";
        if (!typeBodyTop)
            throw error(pos , $"{what}는 클래스와 구조체 본문에만 선언할수 있습니다.");
        if (constexpr)
            throw error(pos , $"{what}에는 constexpr을 쓸수 없습니다.");
        if (auto || type is null)
            throw error(pos , $"{what}에는 타입을 적어야 합니다. (int {(indexer ? "this[]" : name)}, get {{ ... }})");
        if (type.Name == "void")
            throw error(pos , $"{what}의 타입은 void일수 없습니다.");
        AccessorDecl? getter = null, setter = null;
        while (accept(TokenKind.Comma))
        {
            var apos = peek().Pos;
            bool priv = false;
            if (atKeyword("private"))
            {
                next();
                priv = true;
            }
            if (peek() is { Kind: TokenKind.Identifier } unknown && peek(1) is { Kind: TokenKind.Identifier , Text: "get" or "set" })
                throw error(unknown.Pos , $"'{unknown.Text}'은(는) 접근제한자가 아닙니다. (get과 set 앞에는 private만 씁니다)");
            if (peek() is not { Kind: TokenKind.Identifier , Text: "get" or "set" })
                throw error(peek().Pos , $"{what}에는 'get {{ ... }}'과 'set {{ 값 => ... }}'을 쉼표로 이어서 씁니다.");
            string which = next().Text;
            if (!at(TokenKind.LBrace))
                throw error(peek().Pos , $"{which} 뒤에는 본문 '{{ ... }}'이 필요합니다.");
            var fn = (LambdaExpr)lambda(what);
            var accessor = new AccessorDecl { Private = priv , Params = fn.Params , Body = fn.Body , Pos = apos };
            if (which == "get")
            {
                if (getter is not null)
                    throw error(apos , $"{what}에 get이 두번 있습니다.");
                getter = accessor;
            }
            else
            {
                if (setter is not null)
                    throw error(apos , $"{what}에 set이 두번 있습니다.");
                setter = accessor;
            }
        }
        return new PropertyDecl { Type = type , Name = name , Indexer = indexer , Getter = getter , Setter = setter , Pos = pos };
    }

    // 'auto Add, x, y { }' (preview.4까지의 함수 선언): 새 모양을 알려주는 오류
    ParseError oldFunctionSyntax(TypeSyntax? type , bool auto , string name , SourcePos pos , bool signature = false)
    {
        var ps = new List<string>();
        int i = 0;
        bool stop(TokenKind k) => k is TokenKind.LBrace or TokenKind.NewLine or TokenKind.End || signature && k is TokenKind.RBrace;
        while (!stop(peek(i).Kind))
        {
            if (peek(i).Kind != TokenKind.Comma)
            {
                var part = new System.Text.StringBuilder();
                while (peek(i).Kind != TokenKind.Comma && !stop(peek(i).Kind))
                {
                    if (part.Length > 0 && peek(i).SpaceBefore)
                        part.Append(' ');
                    part.Append(peek(i).Text);
                    i++;
                }
                ps.Add(part.ToString());
                continue;
            }
            i++;
        }
        string head = auto ? "auto" : type?.ToString() ?? "auto";
        if (signature)
            return error(pos , $"함수의 매개변수는 중괄호 안에 씁니다: '{head} {name} {{ {string.Join(", " , ps)} }}' (2.0-preview.5부터)");
        return error(pos , $"함수의 매개변수는 중괄호 안에 씁니다: '{head} {name} {{ {string.Join(", " , ps)} => ... }}' (2.0-preview.5부터)");
    }

    // 'Vec2 operator+ { Vec2 a, Vec2 b => ... }', 단항은 매개변수 하나 ('Vec2 operator- { Vec2 a => ... }')
    Stmt operatorDeclaration(TypeSyntax? type , bool constexpr , SourcePos pos)
    {
        var opTok = next();
        var t = peek();
        string? op = t.Kind switch {
            TokenKind.Plus => "+", TokenKind.Minus => "-", TokenKind.Star => "*", TokenKind.Slash => "/", TokenKind.Percent => "%",
            TokenKind.Amp => "&", TokenKind.Pipe => "|", TokenKind.Caret => "^", TokenKind.LessLess => "<<", TokenKind.GreaterGreater => ">>",
            TokenKind.EqualEqual => "==", TokenKind.BangEqual => "!=", TokenKind.Less => "<", TokenKind.Greater => ">",
            TokenKind.LessEqual => "<=", TokenKind.GreaterEqual => ">=", TokenKind.Bang => "!", TokenKind.Tilde => "~",
            _ => null
        };
        if (op is null)
            throw error(t.Pos , $"operator 뒤에는 오버로드할 연산자가 필요합니다. (+ - * / % & | ^ << >> == != < > <= >= ! ~)");
        next();
        if (constexpr)
            throw error(pos , "연산자 오버로드에는 constexpr을 쓸수 없습니다.");
        if (!at(TokenKind.LBrace))
            throw error(peek().Pos , $"operator{op} 뒤에는 '{{ 매개변수 => 본문 }}'이 필요합니다.");
        var fn = (LambdaExpr)lambda("연산자 오버로드");
        return new FuncDecl { ReturnType = type , Name = "operator" + op , Operator = op , Params = fn.Params , Body = fn.Body , Pos = pos };
    }

    Stmt ifStatement()
    {
        // else if는 앞의 if 안에 들어 있음
        int siblings = enter();
        try
        {
            return ifStatementCore();
        }
        finally
        {
            leave(siblings);
        }
    }

    Stmt ifStatementCore()
    {
        var pos = next().Pos;
        var cond = fullExpr(noLambda: true);
        var then = block();
        Stmt? otherwise = null;
        if (acceptAfterNewLines("else"))
            otherwise = atKeyword("if") ? ifStatement() : block();
        return new IfStmt { Condition = cond , Then = then , Else = otherwise , Pos = pos };
    }

    Stmt tryStatement()
    {
        var pos = next().Pos;
        var body = block();
        string? variable = null;
        BlockStmt? handler = null, fin = null;
        if (acceptAfterNewLines("catch"))
        {
            if (at(TokenKind.Identifier))
                variable = next().Text;
            handler = block();
        }
        if (acceptAfterNewLines("finally"))
            fin = block();
        if (handler is null && fin is null)
            throw error(pos , "try 뒤에는 catch나 finally가 필요합니다.");
        return new TryStmt { Body = body , CatchVariable = variable , Catch = handler , Finally = fin , Pos = pos };
    }

    // ---------- 타입 선언 ----------
    Stmt typeDeclaration(TypeDeclKind kind)
    {
        var pos = next().Pos;
        string what = kind switch { TypeDeclKind.Class => "클래스", TypeDeclKind.Struct => "구조체", _ => "인터페이스" };
        string name = identifier($"{what} 이름");
        IReadOnlyList<TypeParamDecl> typeParams = Array.Empty<TypeParamDecl>();
        if (at(TokenKind.Less))
            typeParams = typeParameters(what);
        if (!at(TokenKind.LBrace))
            throw error(peek().Pos , $"{what} 본문의 여는 중괄호({{)가 필요합니다.");
        if (kind == TypeDeclKind.Interface)
            return withTypeParams(typeParams , () => interfaceBody(name , typeParams , pos));
        // 본문은 람다처럼 '{ 매개변수 =>'로 시작할수 있음 (본문이 곧 생성자)
        LambdaExpr body;
        enterTypeBody = true;
        try
        {
            body = withTypeParams(typeParams , () => (LambdaExpr)lambda());
        }
        finally
        {
            enterTypeBody = false;
        }
        return new TypeDecl { Kind = kind , Name = name , TypeParams = typeParams , Params = body.Params , Body = body.Body , Pos = pos };
    }

    Stmt interfaceBody(string name , IReadOnlyList<TypeParamDecl> typeParams , SourcePos pos)
    {
        var open = next();
        var sigs = new List<MethodSig>();
        var bases = new List<ImplementsStmt>();
        while (true)
        {
            skipNewLines();
            if (at(TokenKind.RBrace) || at(TokenKind.End))
                break;
            try
            {
                if (atKeyword("this") && peek(1).Kind == TokenKind.Identifier)
                    bases.Add(implementsStatement());
                else if (atKeyword("private"))
                    throw error(peek().Pos , "인터페이스의 메서드에는 private을 쓸수 없습니다.");
                else
                    sigs.Add(methodSignature());
                if (!atTerminator())
                    throw error(peek().Pos , $"문장이 끝난 뒤에 {peek()}이(가) 남아 있습니다." + reservedHint(peek()));
            }
            catch (ParseError)
            {
                synchronize();
            }
        }
        var close = peek();
        if (!accept(TokenKind.RBrace))
            throw error(open.Pos , "인터페이스의 닫는 중괄호(})가 없습니다.");
        return new TypeDecl {
            Kind = TypeDeclKind.Interface , Name = name , TypeParams = typeParams , Signatures = sigs , Bases = bases , Pos = pos ,
            Body = new BlockStmt { Statements = Array.Empty<Stmt>() , Pos = open.Pos , End = close.Pos }
        };
    }

    MethodSig methodSignature()
    {
        var pos = peek().Pos;
        if (atKeyword("auto"))
            throw error(pos , "인터페이스의 메서드에는 반환 타입을 적어야 합니다. (auto는 쓸수 없음)");
        if (!tryType(out var ret))
            throw error(pos , "인터페이스 안에는 메서드 선언(반환 타입 이름, 매개변수)과 'this 부모 인터페이스'만 쓸수 있습니다.");
        if (atIndexerName(0))
            throw error(pos , "인터페이스에는 인덱서를 선언할수 없습니다.");
        string name = identifier("메서드 이름");
        if (at(TokenKind.Less) && !peek().SpaceBefore)
            throw error(peek().Pos , "인터페이스 안에는 제네릭 메서드를 선언할수 없습니다. 인터페이스를 제네릭으로 선언하세요. ('interface IName<T> { ... }')");
        var ps = new List<Param>();
        if (at(TokenKind.Comma) && (peek(1).IsKeyword("private") || peek(1) is { Kind: TokenKind.Identifier , Text: "get" or "set" }))
            return interfaceProperty(ret , name , pos);
        if (at(TokenKind.Comma))
            throw oldFunctionSyntax(ret , false , name , pos , signature: true);
        // 'void Play { int times }': 매개변수만 중괄호 안에 (본문 없음)
        if (accept(TokenKind.LBrace))
        {
            if (!at(TokenKind.RBrace))
            {
                do
                {
                    if (atKeyword("constexpr"))
                        throw error(peek().Pos , "인터페이스의 메서드에는 constexpr 매개변수를 쓸수 없습니다. (어느 메서드가 불릴지 실행할 때 정해집니다)");
                    ps.Add(parameter(ps , "매개변수 이름" , noDefault: null));
                }
                while (accept(TokenKind.Comma));
            }
            if (at(TokenKind.Arrow) || !at(TokenKind.RBrace))
                throw error(peek().Pos , "인터페이스의 메서드에는 본문을 쓸수 없습니다. 매개변수만 '{ int times }'처럼 씁니다.");
            next();
        }
        return new MethodSig { ReturnType = ret , Name = name , Params = ps , Pos = pos };
    }

    // 'int Count, get, set': 인터페이스의 프로퍼티 (접근자에 본문 없음)
    MethodSig interfaceProperty(TypeSyntax type , string name , SourcePos pos)
    {
        if (type.Name == "void")
            throw error(pos , "프로퍼티의 타입은 void일수 없습니다.");
        bool getter = false, setter = false;
        while (accept(TokenKind.Comma))
        {
            if (atKeyword("private"))
                throw error(peek().Pos , "인터페이스의 프로퍼티에는 private을 쓸수 없습니다.");
            if (peek() is not { Kind: TokenKind.Identifier , Text: "get" or "set" })
                throw error(peek().Pos , "인터페이스의 프로퍼티에는 'get'과 'set'을 쉼표로 이어서 씁니다. ('int Count, get, set')");
            var token = next();
            if (at(TokenKind.LBrace))
                throw error(peek().Pos , "인터페이스의 프로퍼티에는 본문을 쓸수 없습니다. ('int Count, get, set')");
            if (token.Text == "get" ? getter : setter)
                throw error(token.Pos , $"프로퍼티에 {token.Text}이 두번 있습니다.");
            if (token.Text == "get")
                getter = true;
            else
                setter = true;
        }
        return new MethodSig { ReturnType = type , Name = name , Params = Array.Empty<Param>() , Property = true , Getter = getter , Setter = setter , Pos = pos };
    }

    /// <summary>
    /// 타입 매개변수 목록 <c>&lt;T&gt;</c>, <c>&lt;IEnumerable T1, INumberBase T2&gt;</c>, <c>&lt;struct T1, class T2&gt;</c>, <c>&lt;IComparable INumber T&gt;</c>:
    /// 쉼표로 나눈 칸마다 제약(0개 이상) 뒤에 이름
    /// </summary>
    IReadOnlyList<TypeParamDecl> typeParameters(string what)
    {
        var open = next();
        var list = new List<TypeParamDecl>();
        var names = new HashSet<string>();
        while (true)
        {
            var ppos = peek().Pos;
            var constraints = new List<TypeSyntax>();
            bool isStruct = false, isClass = false;
            string? name = null;
            while (true)
            {
                if (atKeyword("struct") || atKeyword("class"))
                {
                    var k = next();
                    if (k.Text == "struct")
                        isStruct = true;
                    else
                        isClass = true;
                    continue;
                }
                var tpos = peek().Pos;
                if (!tryType(out var ty))
                    throw error(peek().Pos , $"{what}의 타입 매개변수는 '<T>'나 '<INumberBase T, class U>'처럼 (제약 뒤에) 이름을 씁니다.");
                if (at(TokenKind.Comma) || at(TokenKind.Greater) || at(TokenKind.GreaterGreater))
                {
                    if (ty.Args.Count > 0 || ty.Nullable || ty.ArrayRank > 0 || ty.Name.Contains('.') || IsTypeKeyword(ty.Name))
                        throw error(tpos , $"타입 매개변수의 이름이 필요합니다. ('{ty}'은(는) 이름으로 쓸수 없습니다)");
                    name = ty.Name;
                    break;
                }
                constraints.Add(ty);
            }
            if (isStruct && isClass)
                throw error(ppos , $"타입 매개변수 '{name}'에 struct와 class를 함께 쓸수 없습니다.");
            if (!names.Add(name))
                throw error(ppos , $"타입 매개변수 '{name}'이(가) 두번 있습니다.");
            list.Add(new TypeParamDecl { Name = name , Constraints = constraints , Struct = isStruct , Class = isClass , Pos = ppos });
            if (accept(TokenKind.Comma))
                continue;
            if (at(TokenKind.GreaterGreater))
                throw error(peek().Pos , "타입 매개변수 목록은 '>' 하나로 닫습니다.");
            if (accept(TokenKind.Greater))
                return list;
            throw error(open.Pos , "타입 매개변수 목록의 닫는 '>'가 없습니다.");
        }
    }

    /// <summary>offset의 '<'부터 타입 매개변수 목록이고 그 뒤가 '{'인지 (미리보기, 위치를 바꾸지 않음)</summary>
    bool typeParametersThenBrace(int offset)
    {
        int depth = 0;
        for (int i = offset ; ; i++)
        {
            var k = peek(i).Kind;
            if (k == TokenKind.Less)
                depth++;
            else if (k == TokenKind.Greater)
                depth--;
            else if (k == TokenKind.GreaterGreater)
                depth -= 2;
            else if (k is not (TokenKind.Identifier or TokenKind.Comma or TokenKind.Dot or TokenKind.Question or TokenKind.LBracket or TokenKind.RBracket)
                && !(peek(i).Kind == TokenKind.Keyword && (peek(i).Text is "struct" or "class" || IsTypeKeyword(peek(i).Text))))
                return false;
            if (depth <= 0)
                return peek(i + 1).Kind == TokenKind.LBrace;
        }
    }

    /// <summary>이름 뒤의 타입 인자 <c>&lt;int, string&gt;</c> (아니면 위치를 되돌리고 false)</summary>
    bool tryTypeArguments(out IReadOnlyList<TypeSyntax> args)
    {
        var save = mark();
        var list = new List<TypeSyntax>();
        args = list;
        next();
        while (true)
        {
            if (!tryType(out var a))
            {
                reset(save);
                return false;
            }
            list.Add(a);
            if (accept(TokenKind.Comma))
                continue;
            if (accept(TokenKind.Greater))
                return true;
            reset(save);
            return false;
        }
    }

    // this IPlayable IShow<int>
    ImplementsStmt implementsStatement()
    {
        var pos = next().Pos;
        var types = new List<TypeSyntax>();
        while (at(TokenKind.Identifier))
        {
            var tpos = peek().Pos;
            if (!tryType(out var ty) || ty.Nullable || ty.ArrayRank > 0)
                throw error(tpos , "this 뒤에는 구현할 인터페이스의 이름을 씁니다. ('this IShow', 'this IBox<int>')");
            types.Add(ty);
        }
        return new ImplementsStmt { Types = types , Pos = pos };
    }

    List<string> qualifiedName()
    {
        var parts = new List<string> { identifier("이름") };
        while (accept(TokenKind.Dot))
            parts.Add(identifier("이름"));
        return parts;
    }

    // ---------- 타입 ----------
    bool tryType(out TypeSyntax type)
    {
        nesting++;
        int siblings = enter();
        try
        {
            return tryTypeCore(out type);
        }
        finally
        {
            leave(siblings);
            nesting--;
        }
    }

    bool tryTypeCore(out TypeSyntax type)
    {
        var save = mark();
        type = null!;
        var t = peek();
        string name;
        var args = new List<TypeSyntax>();
        if (t.Kind == TokenKind.Keyword && (IsTypeKeyword(t.Text) || t.Text == "void"))
        {
            next();
            name = t.Text;
        }
        else if (t.Kind == TokenKind.Identifier)
        {
            next();
            name = t.Text;
            while (at(TokenKind.Dot) && peek(1).Kind == TokenKind.Identifier)
            {
                next();
                name += "." + next().Text;
            }
            if (at(TokenKind.Less))
            {
                next();
                while (true)
                {
                    if (!tryType(out var arg))
                    {
                        reset(save);
                        return false;
                    }
                    args.Add(arg);
                    if (accept(TokenKind.Comma))
                        continue;
                    if (at(TokenKind.GreaterGreater))
                    {
                        // List<List<int>> 의 >> 를 > 두개로 나눔
                        var gg = peek();
                        splits.Add((index, gg));
                        tokens[index] = new Token(TokenKind.Greater , ">" , gg.Pos , gg.SpaceBefore);
                        tokens.Insert(index + 1 , new Token(TokenKind.Greater , ">" , new SourcePos(gg.Pos.Line , gg.Pos.Column + 1) , false));
                    }
                    if (accept(TokenKind.Greater))
                        break;
                    reset(save);
                    return false;
                }
            }
        }
        else
            return false;
        bool nullable = false;
        int rank = 0;
        while (true)
        {
            if (at(TokenKind.Question) && rank == 0 && !nullable)
            {
                next();
                nullable = true;
                continue;
            }
            // 'Count [] 5': 타입 이름이 아닌 이름 뒤에 띄어 쓴 '[]'는 빈 배열 인자
            if (at(TokenKind.LBracket) && peek(1).Kind == TokenKind.RBracket && (!peek().SpaceBefore || t.Kind == TokenKind.Keyword
                || args.Count > 0 || nullable || rank > 0 || (name.Contains('.') ? declared.Dotted.Contains(name) : knownTypeName(name))))
            {
                next();
                next();
                rank++;
                grow();
                continue;
            }
            break;
        }
        type = new TypeSyntax { Name = name , Args = args , Nullable = nullable , ArrayRank = rank , Pos = t.Pos };
        return true;
    }

    // ---------- 식 ----------

    /// <summary>
    /// 호출을 포함한 식. 맨 앞이 이름(또는 멤버, 괄호 식)이고 그 뒤에 인자가 시작되면 호출이고, 뒤의 것은 모두 그 인자입니다.
    /// </summary>
    /// <param name="noLambda">제어문 머리(if, while 등): <c>{</c>는 람다가 아니라 본문</param>
    Expr fullExpr(bool noLambda)
    {
        // 괄호나 람다 안: 바깥 호출의 인자가 아님
        var saved = (inArgument, operands);
        inArgument = false;
        operands = null;
        nesting++;
        int siblings = enter();
        try
        {
            return fullExprCore(noLambda);
        }
        finally
        {
            leave(siblings);
            nesting--;
            (inArgument, operands) = saved;
        }
    }

    Expr fullExprCore(bool noLambda)
    {
        var t = peek();
        // 'int[] n', 'Vec2[] 10': 배열 타입을 길이 하나로 부름 (길이 n인 배열)
        if (atArrayTypeCall(noLambda))
        {
            tryType(out var arrayType);
            var args = new List<Expr>();
            while (argStart(noLambda))
                args.Add(conditional(noLambda));
            if (args.Count != 1)
                throw error(t.Pos , $"'{arrayType}'에는 길이 하나를 넣습니다. ({arrayType} n)");
            var element = new TypeSyntax { Name = arrayType.Name , Args = arrayType.Args , Nullable = arrayType.Nullable , ArrayRank = arrayType.ArrayRank - 1 , Pos = arrayType.Pos };
            return new ArrayCreationExpr { Element = element , Items = args , Pos = t.Pos };
        }
        // 앞에 붙은 단항 연산자와 형변환은 뒤의 호출 전체에 적용: '!d.ContainsKey w'는 !(d.ContainsKey w)
        var prefixes = new List<Prefix>();
        while (tryPrefix(out var prefix))
        {
            prefixes.Add(prefix);
            grow();
        }
        t = peek();
        // 문자열, 문자, 리스트 상수는 멤버 호출만 ("a,b".Split ",")
        bool literal = t.Kind is TokenKind.String or TokenKind.Char or TokenKind.InterpolationStart || t.Kind == TokenKind.LBracket || atArrayCreation();
        bool self = t.Kind == TokenKind.Keyword && t.Text is "this" or "base";
        if (!(t.Kind is TokenKind.Identifier or TokenKind.ColonColon or TokenKind.LParen || literal || self))
            return prefixes.Count == 0 ? conditional(noLambda) : conditional(noLambda , wrap(prefixes , unary(noLambda)));
        var head = postfix(noLambda);
        if (!(literal ? head is MemberExpr : canCall(head)) || !argStart(noLambda) && !minusArg())
            return conditional(noLambda , wrap(prefixes , head));
        if (!minusArg())
            return wrap(prefixes , call(head , noLambda));
        // 'F -5': F가 인자를 받는 함수면 F(-5), 아니면 F - 5. 두 가지로 읽고 검사기가 고름.
        // 앞에서 읽은 피연산자를 다시 쓰므로 괄호가 겹쳐도 한번씩만 읽음
        int from = index;
        operands = new();
        var invoked = call(head , noLambda);
        int to = index;
        index = from;
        inArgument = false;
        var plain = conditional(noLambda , wrap(prefixes , head));
        operands = null;
        plain.AsCall = new MinusCall { Call = wrap(prefixes , invoked) , Inner = invoked , Extra = index < to ? peek() : null };
        index = to;
        return plain;
    }

    /// <summary>이름 뒤의 인자들을 읽은 호출</summary>
    CallExpr call(Expr head , bool noLambda)
    {
        var args = new List<Expr>();
        Expr? loose = null, minus = null;
        inArgument = true;
        bool negative;
        while ((negative = minusArg()) || argStart(noLambda))
        {
            var arg = conditional(noLambda);
            args.Add(arg);
            if (arg is BinaryExpr or ConditionalExpr && !ReferenceEquals(arg , grouped))
                loose = arg;
            if (negative && args.Count > 1)
                minus ??= arg;
        }
        inArgument = false;
        return new CallExpr { Callee = head , Args = args , Loose = loose , Minus = minus , Pos = head.Pos };
    }

    /// <summary>괄호 없이 나열한 인자를 읽는 중: 앞을 띄우고 뒤를 붙여 쓴 '-'는 새 인자 (<c>F x -1</c>은 F(x, -1), <c>F x - 1</c>은 F(x - 1))</summary>
    bool inArgument;

    /// <summary>앞을 띄우고 뒤의 값에 붙여 쓴 '-' (<c>F -5</c>). <c>F - 5</c>와 <c>F-5</c>는 뺄셈</summary>
    bool minusArg()
    {
        var after = peek(1);
        return at(TokenKind.Minus) && peek().SpaceBefore && !after.SpaceBefore && after.Kind is not (TokenKind.NewLine or TokenKind.End);
    }

    /// <summary>'F -5'를 두 가지로 읽는 동안: 자리마다 읽은 피연산자와 그 끝</summary>
    Dictionary<int , (Expr operand, int end, int height)>? operands;

    /// <summary>앞에 붙은 단항 연산자나 형변환</summary>
    readonly record struct Prefix(UnaryOp Op , TypeSyntax? Cast , SourcePos Pos);

    bool tryPrefix(out Prefix prefix)
    {
        var t = peek();
        prefix = default;
        if (unaryOp(t.Kind) is UnaryOp op)
        {
            next();
            prefix = new Prefix(op , null , t.Pos);
            return true;
        }
        // 형변환 (int)x : 괄호 안이 키워드 타입일 때만
        if (t.Kind != TokenKind.LParen || peek(1).Kind != TokenKind.Keyword || !IsTypeKeyword(peek(1).Text))
            return false;
        var save = mark();
        next();
        if (tryType(out var type) && accept(TokenKind.RParen))
        {
            prefix = new Prefix(default , type , t.Pos);
            return true;
        }
        reset(save);
        return false;
    }

    static UnaryOp? unaryOp(TokenKind kind) => kind switch {
        TokenKind.Minus => UnaryOp.Negate,
        TokenKind.Plus => UnaryOp.Plus,
        TokenKind.Bang => UnaryOp.Not,
        TokenKind.Tilde => UnaryOp.Complement,
        _ => null
    };

    static Expr wrap(List<Prefix> prefixes , Expr operand)
    {
        for (int i = prefixes.Count - 1 ; i >= 0 ; i--)
            operand = wrap(prefixes[i] , operand);
        return operand;
    }

    static Expr wrap(Prefix p , Expr operand)
    {
        if (p.Cast is not null)
            return new CastExpr { Type = p.Cast , Operand = operand , Pos = p.Pos };
        // -123 은 바로 음수 상수로 (long.MinValue 같은 상수를 쓸수 있도록)
        if (p.Op == UnaryOp.Negate && operand is LiteralExpr { Kind: LiteralKind.Integer or LiteralKind.Real } lit && !lit.Text.StartsWith("-"))
            return new LiteralExpr { Kind = lit.Kind , Text = "-" + lit.Text , Suffix = lit.Suffix , Pos = p.Pos };
        return new UnaryExpr { Op = p.Op , Operand = operand , Pos = p.Pos };
    }

    /// <summary>마지막으로 읽은 괄호 안의 식 (인자가 괄호로 묶은 식인지 확인할 때)</summary>
    Expr? grouped;

    static bool canCall(Expr head) => head is NameExpr or MemberExpr or IndexExpr or CallExpr or NonNullExpr;

    // 대괄호 상수의 원소 (Dictionary의 키일수 있음: 바로 붙은 ':'는 함수 값 인자가 아니라 키와 값 사이)
    bool keyColon;
    Expr bracketItem()
    {
        bool saved = keyColon;
        keyColon = true;
        try
        {
            return fullExpr(noLambda: false);
        }
        finally
        {
            keyColon = saved;
        }
    }

    // 다음 토큰이 인자의 시작인지 ('-'는 minusArg)
    bool argStart(bool noLambda)
    {
        var t = peek();
        // '["a" : 1]'의 ':'는 키와 값 사이 (함수 값 ':F'는 이름에 붙여 씀)
        if (keyColon && t.Kind == TokenKind.Colon && (!t.SpaceBefore || peek(1).SpaceBefore))
            return false;
        return t.Kind switch {
            TokenKind.Identifier or TokenKind.Integer or TokenKind.Real or TokenKind.String or TokenKind.Char or TokenKind.InterpolationStart
                or TokenKind.LParen or TokenKind.Colon or TokenKind.ColonColon or TokenKind.Bang or TokenKind.Tilde => true,
            TokenKind.LBracket => t.SpaceBefore && !t.SwitchCases,
            TokenKind.LBrace => !noLambda,
            TokenKind.Keyword => t.Text is "true" or "false" or "null" or "this" or "base",
            _ => false
        };
    }

    // 조건 연산자 ? : (인자 하나 크기의 식, 이름 뒤에 인자를 붙인 호출은 괄호 안에서만)
    Expr conditional(bool noLambda , Expr? first = null)
    {
        var cond = binary(0 , noLambda , first);
        if (at(TokenKind.Question))
        {
            var q = next();
            // ':' 앞에서는 새 인자가 시작될수 없음
            bool saved = inArgument;
            inArgument = false;
            var a = conditional(noLambda);
            inArgument = saved;
            expect(TokenKind.Colon , "조건 연산자의 ':'");
            var b = deeper(-1 , noLambda);
            return new ConditionalExpr { Condition = cond , WhenTrue = a , WhenFalse = b , Pos = q.Pos };
        }
        return cond;
    }

    const int AsPrecedence = 12;

    static int precedence(TokenKind kind) => kind switch {
        TokenKind.QuestionQuestion => 1,
        TokenKind.PipePipe => 2,
        TokenKind.AmpAmp => 3,
        TokenKind.Pipe => 4,
        TokenKind.Caret => 5,
        TokenKind.Amp => 6,
        TokenKind.EqualEqual or TokenKind.BangEqual => 7,
        TokenKind.Less or TokenKind.Greater or TokenKind.LessEqual or TokenKind.GreaterEqual => 8,
        TokenKind.LessLess or TokenKind.GreaterGreater => 9,
        TokenKind.Plus or TokenKind.Minus => 10,
        TokenKind.Star or TokenKind.Slash or TokenKind.Percent => 11,
        _ => -1
    };

    static BinaryOp binaryOp(TokenKind kind) => kind switch {
        TokenKind.QuestionQuestion => BinaryOp.Coalesce,
        TokenKind.PipePipe => BinaryOp.OrElse,
        TokenKind.AmpAmp => BinaryOp.AndAlso,
        TokenKind.Pipe => BinaryOp.Or,
        TokenKind.Caret => BinaryOp.Xor,
        TokenKind.Amp => BinaryOp.And,
        TokenKind.EqualEqual => BinaryOp.Eq,
        TokenKind.BangEqual => BinaryOp.Ne,
        TokenKind.Less => BinaryOp.Lt,
        TokenKind.Greater => BinaryOp.Gt,
        TokenKind.LessEqual => BinaryOp.Le,
        TokenKind.GreaterEqual => BinaryOp.Ge,
        TokenKind.LessLess => BinaryOp.Shl,
        TokenKind.GreaterGreater => BinaryOp.Shr,
        TokenKind.Plus => BinaryOp.Add,
        TokenKind.Minus => BinaryOp.Sub,
        TokenKind.Star => BinaryOp.Mul,
        TokenKind.Slash => BinaryOp.Div,
        TokenKind.Percent => BinaryOp.Rem,
        _ => throw new InvalidOperationException()
    };

    Expr binary(int minPrec , bool noLambda , Expr? first = null)
    {
        var left = first ?? unary(noLambda);
        while (true)
        {
            var t = peek();
            // a -> Cat: 곱셈보다 먼저 묶음 (오른쪽은 타입)
            if (t.Kind == TokenKind.ThinArrow)
            {
                if (AsPrecedence < minPrec)
                    return left;
                next();
                if (!tryType(out var asType))
                    throw error(peek().Pos , "'->' 뒤에는 타입이 필요합니다. (a -> Cat)");
                left = new AsExpr { Operand = left , Type = asType , Pos = t.Pos };
                grow();
                continue;
            }
            int prec = precedence(t.Kind);
            if (prec < 0 || prec < minPrec || inArgument && minusArg())
                return left;
            next();
            if (at(TokenKind.NewLine) || at(TokenKind.End))
                throw error(t.Pos , $"'{t.Text}' 뒤에 값이 없습니다.");
            // ?? 는 오른쪽부터 묶음
            var right = t.Kind == TokenKind.QuestionQuestion ? deeper(prec , noLambda) : binary(prec + 1 , noLambda);
            left = new BinaryExpr { Op = binaryOp(t.Kind) , Left = left , Right = right , Pos = t.Pos };
            grow();
        }
    }

    /// <summary>오른쪽으로 이어지는 식 (<c>a ?? b ?? c</c>, 0보다 작으면 <c>a ? b : c ? d : e</c>)</summary>
    Expr deeper(int prec , bool noLambda)
    {
        int siblings = enter();
        try
        {
            return prec < 0 ? conditional(noLambda) : binary(prec , noLambda);
        }
        finally
        {
            leave(siblings);
        }
    }

    Expr unary(bool noLambda)
    {
        if (operands is null)
            return unaryDeeper(noLambda);
        // 같은 자리의 피연산자는 다시 읽지 않음 ('F -5'를 두 가지로 읽을 때)
        int at = index;
        if (operands.TryGetValue(at , out var read))
        {
            index = read.end;
            height = Math.Max(height , read.height);
            return read.operand;
        }
        int siblings = height;
        height = 0;
        var operand = unaryDeeper(noLambda);
        operands[at] = (operand, index, height);
        height = Math.Max(siblings , height);
        return operand;
    }

    Expr unaryDeeper(bool noLambda)
    {
        int siblings = enter();
        try
        {
            return unaryCore(noLambda);
        }
        finally
        {
            leave(siblings);
        }
    }

    Expr unaryCore(bool noLambda)
    {
        // ^n: 끝에서 센 인덱스 (인덱스 자리에서만 씀, 검사기가 확인)
        if (at(TokenKind.Caret))
        {
            var t = next();
            return new FromEndExpr { Operand = unary(noLambda) , Pos = t.Pos };
        }
        return tryPrefix(out var prefix) ? wrap(prefix , unary(noLambda)) : postfix(noLambda);
    }

    Expr postfix(bool noLambda)
    {
        var e = primary(noLambda);
        while (true)
        {
            var t = peek();
            if (t.Kind == TokenKind.Dot)
            {
                next();
                string member = identifier("멤버 이름");
                // 'b.Map<string> f', 'Geo.Max<int> 1 2': 멤버 이름에 바로 붙은 타입 인자
                e = at(TokenKind.Less) && !peek().SpaceBefore && !peek(1).SpaceBefore && tryTypeArguments(out var memberTypeArgs)
                    ? new MemberExpr { Target = e , Name = member , TypeArgs = memberTypeArgs , Pos = t.Pos }
                    : new MemberExpr { Target = e , Name = member , Pos = t.Pos };
            }
            else if (t.Kind == TokenKind.QuestionDot)
            {
                next();
                e = new MemberExpr { Target = e , Name = identifier("멤버 이름") , NullConditional = true , Pos = t.Pos };
            }
            else if (t.Kind == TokenKind.LBracket && !t.SpaceBefore)
            {
                next();
                var items = bracketItems(ranges: true);
                expect(TokenKind.RBracket , "닫는 대괄호(])");
                if (items.Count == 0)
                    throw error(t.Pos , "대괄호 안에 인덱스가 필요합니다.");
                e = new IndexExpr { Target = e , Items = items , Pos = t.Pos };
            }
            // 'node.Next!': 붙여 쓴 '!' ('F !x'는 인자 !x)
            else if (t.Kind == TokenKind.Bang && !t.SpaceBefore)
            {
                next();
                e = new NonNullExpr { Operand = e , Pos = t.Pos };
            }
            else
                return e;
            grow();
        }
    }

    Expr primary(bool noLambda)
    {
        var t = peek();
        switch (t.Kind)
        {
            case TokenKind.Integer:
                next();
                return new LiteralExpr { Kind = LiteralKind.Integer , Text = t.Text , Suffix = t.Suffix , Pos = t.Pos };
            case TokenKind.Real:
                next();
                return new LiteralExpr { Kind = LiteralKind.Real , Text = t.Text , Suffix = t.Suffix , Pos = t.Pos };
            case TokenKind.String:
                next();
                return new LiteralExpr { Kind = LiteralKind.String , Text = t.Text , Pos = t.Pos };
            case TokenKind.Char:
                next();
                return new LiteralExpr { Kind = LiteralKind.Char , Text = t.Text , Pos = t.Pos };
            case TokenKind.InterpolationStart:
                return interpolated();
            case TokenKind.Keyword when atArrayCreation():
            case TokenKind.Identifier when peek(1).Kind is TokenKind.Less or TokenKind.Question && atArrayCreation():
            {
                // int[10], char[26, 'b', 'c'], List<int>[3], int[][2]
                tryType(out var elementType);
                next();
                var items = bracketItems(ranges: false);
                expect(TokenKind.RBracket , "닫는 대괄호(])");
                if (items.Count == 0)
                    throw error(t.Pos , $"'{elementType}[]' 뒤에는 길이나 원소가 필요합니다. ({elementType}[10], {elementType}[a, b]) 빈 배열은 {elementType}[0]입니다.");
                return new ArrayCreationExpr { Element = elementType , Items = items , Pos = t.Pos };
            }
            case TokenKind.Identifier:
                next();
                // 'Max<int> a b', 'Box<string> "x"': 이름에 바로 붙은 타입 인자 (비교 a < b 와 구별: '<' 앞에 빈칸이 없고 타입 목록과 '>'가 이어짐)
                if (at(TokenKind.Less) && !peek().SpaceBefore && !peek(1).SpaceBefore && tryTypeArguments(out var typeArgs))
                    return new NameExpr { Name = t.Text , TypeArgs = typeArgs , Pos = t.Pos };
                return new NameExpr { Name = t.Text , Pos = t.Pos };
            case TokenKind.ColonColon:
                next();
                return new NameExpr { Name = identifier("이름") , Global = true , Pos = t.Pos };
            case TokenKind.Keyword when t.Text is "true" or "false":
                next();
                return new LiteralExpr { Kind = LiteralKind.Bool , Text = t.Text , Pos = t.Pos };
            case TokenKind.Keyword when t.Text == "this":
                next();
                return new ThisExpr { Pos = t.Pos };
            case TokenKind.Keyword when t.Text == "base":
                next();
                if (!at(TokenKind.Dot))
                    throw error(t.Pos , "base는 'base.Sound'처럼 부모의 멤버를 쓸 때나 'base = Animal ...'로 부모를 정할 때만 씁니다.");
                return new BaseExpr { Pos = t.Pos };
            case TokenKind.Keyword when t.Text == "switch":
                return switchExpr();
            case TokenKind.Keyword when t.Text == "null":
                next();
                return new LiteralExpr { Kind = LiteralKind.Null , Text = "null" , Pos = t.Pos };
            case TokenKind.LParen:
            {
                next();
                var inner = fullExpr(noLambda: false);
                expect(TokenKind.RParen , "닫는 괄호())");
                grouped = inner;
                return inner;
            }
            case TokenKind.LBracket:
            {
                next();
                // [:] 는 빈 Dictionary
                if (at(TokenKind.Colon) && peek(1).Kind == TokenKind.RBracket)
                {
                    next();
                    next();
                    return new DictExpr { Keys = Array.Empty<Expr>() , Values = Array.Empty<Expr>() , Pos = t.Pos };
                }
                var items = new List<Expr>();
                if (!at(TokenKind.RBracket))
                {
                    items.Add(at(TokenKind.Ellipsis) ? spread() : bracketItem());
                    // ["a": 1, "b": 2] 는 Dictionary
                    if (items[0] is not SpreadExpr && accept(TokenKind.Colon))
                    {
                        var values = new List<Expr> { fullExpr(noLambda: false) };
                        while (accept(TokenKind.Comma))
                        {
                            items.Add(bracketItem());
                            expect(TokenKind.Colon , "Dictionary 상수의 ':'");
                            values.Add(fullExpr(noLambda: false));
                        }
                        expect(TokenKind.RBracket , "닫는 대괄호(])");
                        return new DictExpr { Keys = items , Values = values , Pos = t.Pos };
                    }
                    while (accept(TokenKind.Comma))
                    {
                        if (at(TokenKind.RBracket))
                            break; // 끝의 쉼표
                        items.Add(at(TokenKind.Ellipsis) ? spread() : fullExpr(noLambda: false));
                    }
                }
                expect(TokenKind.RBracket , "닫는 대괄호(])");
                return new ListExpr { Items = items , Pos = t.Pos };
            }
            case TokenKind.Colon:
            {
                next();
                var target = postfixName();
                return new FuncRefExpr { Target = target , Pos = t.Pos };
            }
            case TokenKind.LBrace:
                if (noLambda)
                    throw error(t.Pos , "여기서는 람다를 쓸수 없습니다. 조건 안의 람다는 괄호로 감싸세요.");
                return lambda("람다");
            case TokenKind.NewLine:
            case TokenKind.End:
                throw error(t.Pos , "값이 필요합니다.");
            case TokenKind.Keyword:
                throw error(t.Pos , $"'{t.Text}'은(는) 여기에 쓸수 없습니다." + reservedHint(t));
            default:
                throw error(t.Pos , $"{t}은(는) 값이 아닙니다.");
        }
    }

    // $"가{x}나{y,5:F2}다"
    Expr interpolated()
    {
        var start = next();
        string before = start.Text;
        var holes = new List<InterpolationHole>();
        while (true)
        {
            var t = peek();
            if (t.Kind is TokenKind.InterpolationText or TokenKind.InterpolationEnd or TokenKind.InterpolationFormat)
                throw error(t.Pos , "보간 문자열의 '{ }' 안에 값이 필요합니다. (중괄호를 그대로 쓰려면 '{{'와 '}}')");
            var value = fullExpr(noLambda: false);
            string format = at(TokenKind.InterpolationFormat) ? next().Text : "";
            holes.Add(new InterpolationHole { Before = before , Value = value , Format = format , Pos = t.Pos });
            // 앞의 글과 이 값을 차례로 이음
            grow(2);
            if (at(TokenKind.InterpolationText))
            {
                before = next().Text;
                continue;
            }
            var end = expect(TokenKind.InterpolationEnd , "보간 문자열의 닫는 중괄호(})");
            return new InterpolatedExpr { Holes = holes , Tail = end.Text , Pos = start.Pos };
        }
    }

    /// <summary>타입 뒤에 바로 '['가 오는 배열 만들기인지 (<c>int[10]</c>, <c>List&lt;int&gt;[3]</c>, <c>int?[2]</c>)</summary>
    bool atArrayCreation()
    {
        var t = peek();
        if (t.Kind == TokenKind.Keyword ? !IsTypeKeyword(t.Text) : t.Kind != TokenKind.Identifier)
            return false;
        // 그냥 이름 뒤의 '['는 인덱스 (타입이면 검사기가 배열 만들기로 읽음)
        if (t.Kind == TokenKind.Identifier && peek(1).Kind is not (TokenKind.Less or TokenKind.Question))
            return false;
        if (t.Kind == TokenKind.Identifier && peek(1).Kind == TokenKind.Question && !knownTypeName(t.Text))
            return false;
        var save = mark();
        int diags = diagnostics.Count;
        try
        {
            return tryType(out _) && at(TokenKind.LBracket) && !peek().SpaceBefore;
        }
        finally
        {
            reset(save);
            diagnostics.RemoveRange(diags , diagnostics.Count - diags);
        }
    }

    /// <summary>배열 타입 뒤에 인자가 오는지 (<c>int[] n</c>: 길이 n인 배열)</summary>
    bool atArrayTypeCall(bool noLambda)
    {
        var t = peek();
        if (t.Kind == TokenKind.Keyword ? !IsTypeKeyword(t.Text) : t.Kind != TokenKind.Identifier)
            return false;
        var save = mark();
        int diags = diagnostics.Count;
        try
        {
            return tryType(out var type) && type.ArrayRank > 0 && tokens[index - 1].Kind == TokenKind.RBracket
                && peek().Kind is not TokenKind.LBrace && argStart(noLambda);
        }
        finally
        {
            reset(save);
            diagnostics.RemoveRange(diags , diagnostics.Count - diags);
        }
    }

    // ...xs
    Expr spread()
    {
        var t = next();
        if (at(TokenKind.Comma) || at(TokenKind.RBracket))
            throw error(t.Pos , "'...' 뒤에 펼칠 값이 필요합니다. ([1, ...xs])");
        return new SpreadExpr { Operand = fullExpr(noLambda: false) , Pos = t.Pos };
    }

    /// <summary>대괄호 안의 원소: 쉼표로 나눈 식, 스프레드 <c>...xs</c>, (인덱스면) 범위 <c>a..b</c></summary>
    List<Expr> bracketItems(bool ranges)
    {
        var items = new List<Expr>();
        if (at(TokenKind.RBracket))
            return items;
        do
        {
            if (at(TokenKind.RBracket) && items.Count > 0)
                break; // 끝의 쉼표
            if (at(TokenKind.Ellipsis))
            {
                items.Add(spread());
                continue;
            }
            var start = peek();
            Expr? from = at(TokenKind.DotDot) ? null : fullExpr(noLambda: false);
            if (at(TokenKind.DotDot))
            {
                var dots = next();
                if (!ranges)
                    throw error(dots.Pos , "범위(a..b)는 인덱스 자리(xs[1..^2])에만 씁니다.");
                Expr? to = at(TokenKind.RBracket) || at(TokenKind.Comma) ? null : fullExpr(noLambda: false);
                items.Add(new RangeExpr { Start = from , End = to , Pos = from?.Pos ?? dots.Pos });
                continue;
            }
            items.Add(from!);
        }
        while (accept(TokenKind.Comma));
        return items;
    }

    // :F 의 F (이름과 멤버만)
    Expr postfixName()
    {
        var t = peek();
        Expr e;
        if (t.Kind == TokenKind.ColonColon)
        {
            next();
            e = new NameExpr { Name = identifier("함수 이름") , Global = true , Pos = t.Pos };
        }
        else if (t.Kind == TokenKind.Identifier)
        {
            next();
            // ':Max<int>': 제네릭 함수의 타입 인자
            if (at(TokenKind.Less) && !peek().SpaceBefore && !peek(1).SpaceBefore && tryTypeArguments(out var typeArgs))
                return new NameExpr { Name = t.Text , TypeArgs = typeArgs , Pos = t.Pos };
            e = new NameExpr { Name = t.Text , Pos = t.Pos };
        }
        else
            throw error(t.Pos , "':' 뒤에는 함수 이름이 필요합니다. (:F)");
        while (at(TokenKind.Dot))
        {
            var d = next();
            string member = identifier("멤버 이름");
            e = at(TokenKind.Less) && !peek().SpaceBefore && !peek(1).SpaceBefore && tryTypeArguments(out var memberTypeArgs)
                ? new MemberExpr { Target = e , Name = member , TypeArgs = memberTypeArgs , Pos = d.Pos }
                : new MemberExpr { Target = e , Name = member , Pos = d.Pos };
        }
        return e;
    }

    /// <summary>같은 줄, 같은 깊이에 <c>=></c>가 있는지 (중괄호 안의 매개변수)</summary>
    bool arrowAhead(int offset)
    {
        int depth = 0;
        for (int i = offset ; ; i++)
        {
            var k = peek(i).Kind;
            if (k is TokenKind.End or TokenKind.NewLine)
                return false;
            if (k is TokenKind.LBrace or TokenKind.LParen or TokenKind.LBracket)
                depth++;
            else if (k is TokenKind.RBrace or TokenKind.RParen or TokenKind.RBracket)
            {
                if (depth == 0)
                    return false;
                depth--;
            }
            else if (k == TokenKind.Arrow && depth == 0)
                return true;
        }
    }

    /// <summary>매개변수 하나: <c>[constexpr] [타입] 이름 [기본값]</c></summary>
    /// <param name="before">앞의 매개변수들</param>
    /// <param name="noDefault">기본값을 쓸수 없는 곳이면 그 이름 (쓸수 있으면 null)</param>
    Param parameter(IReadOnlyList<Param> before , string what , string? noDefault)
    {
        var pos = peek().Pos;
        // 'constexpr int x', 'constexpr y': 인자가 상수여야 하는 매개변수
        bool constant = atKeyword("constexpr");
        if (constant)
            next();
        TypeSyntax? type = null;
        var save = mark();
        if (tryType(out var written) && at(TokenKind.Identifier))
            type = written;
        else
            reset(save);
        string name = identifier(what);
        Expr? value = null;
        // 오류를 넣고 이어서 읽음 (뒤의 본문까지 오류가 되지 않게)
        if (at(TokenKind.Assign))
        {
            error(peek().Pos , $"매개변수의 기본값은 '=' 없이 이름 바로 뒤에 씁니다. ('{(type is null ? "" : type + " ")}{name} 1')");
            next();
        }
        if (!at(TokenKind.Comma) && !at(TokenKind.Arrow) && !at(TokenKind.RBrace))
        {
            // 'int x 1', 'int x -1', 'string s "a"'
            var start = peek();
            value = fullExpr(noLambda: true);
            if (noDefault is not null)
                error(start.Pos , $"{noDefault}의 매개변수에는 기본값을 쓸수 없습니다. (함수, 메서드, 생성자에만: 'auto F {{ int x 1 => ... }}')");
        }
        else if (before.Count > 0 && before[^1].Default is not null)
            error(pos , $"기본값이 있는 매개변수 뒤에는 기본값이 없는 매개변수 '{name}'을(를) 쓸수 없습니다. 기본값이 있는 것을 뒤로 옮기세요.");
        return new Param { Type = type , Name = name , Constexpr = constant , Default = value , Pos = pos };
    }

    /// <param name="noDefault">매개변수에 기본값을 쓸수 없는 곳의 이름 (함수, 메서드, 생성자의 선언이면 null)</param>
    Expr lambda(string? noDefault = null)
    {
        var open = next();
        var ps = new List<Param>();
        // 같은 줄에서 => 를 찾으면 매개변수가 있는 람다
        if (arrowAhead(0))
        {
            if (!at(TokenKind.Arrow))
            {
                do
                    ps.Add(parameter(ps , "람다의 매개변수 이름" , noDefault));
                while (accept(TokenKind.Comma));
            }
            expect(TokenKind.Arrow , "'=>'");
        }
        var body = statements(top: false , functionBody: true);
        var close = peek();
        if (!accept(TokenKind.RBrace))
            throw error(open.Pos , "람다의 닫는 중괄호(})가 없습니다.");
        return new LambdaExpr { Params = ps , Body = new BlockStmt { Statements = body , Pos = open.Pos , End = close.Pos } , Pos = open.Pos };
    }
}
