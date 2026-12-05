namespace Jyuno.Syntax;

public abstract class Node
{
    public SourcePos Pos { get; init; }
}

/// <summary>타입 표기: <c>int</c>, <c>int?</c>, <c>List&lt;string&gt;</c>, <c>int[]</c>, <c>Func&lt;int, bool&gt;</c></summary>
public sealed class TypeSyntax : Node
{
    public required string Name { get; init; }
    public IReadOnlyList<TypeSyntax> Args { get; init; } = Array.Empty<TypeSyntax>();
    public bool Nullable { get; init; }
    public int ArrayRank { get; init; }
    public override string ToString()
    {
        string s = Name;
        if (Args.Count > 0)
            s += "<" + string.Join(", " , Args) + ">";
        if (Nullable)
            s += "?";
        for (int i = 0 ; i < ArrayRank ; i++)
            s += "[]";
        return s;
    }
}

public sealed class Param : Node
{
    public TypeSyntax? Type { get; init; }
    public required string Name { get; init; }
}

// ---------- 식 ----------
public abstract class Expr : Node { }

public enum LiteralKind { Integer, Real, String, Char, Bool, Null }

public sealed class LiteralExpr : Expr
{
    public required LiteralKind Kind { get; init; }
    /// <summary>정수는 원문(10진수), 실수는 원문, 문자열/문자는 값, bool은 "true"/"false"</summary>
    public required string Text { get; init; }
    public string Suffix { get; init; } = "";
}

public sealed class NameExpr : Expr
{
    public required string Name { get; init; }
    /// <summary><c>::Name</c> (전역부터 찾기)</summary>
    public bool Global { get; init; }
}

public sealed class MemberExpr : Expr
{
    public required Expr Target { get; init; }
    public required string Name { get; init; }
    /// <summary><c>?.</c></summary>
    public bool NullConditional { get; init; }
}

public sealed class IndexExpr : Expr
{
    public required Expr Target { get; init; }
    public required Expr Index { get; init; }
}

public sealed class CallExpr : Expr
{
    public required Expr Callee { get; init; }
    public required IReadOnlyList<Expr> Args { get; init; }
}

/// <summary>함수 값 <c>:F</c></summary>
public sealed class FuncRefExpr : Expr
{
    public required Expr Target { get; init; }
}

public enum UnaryOp { Negate, Plus, Not, Complement }

public sealed class UnaryExpr : Expr
{
    public required UnaryOp Op { get; init; }
    public required Expr Operand { get; init; }
}

public enum BinaryOp
{
    Add, Sub, Mul, Div, Rem, Shl, Shr, Lt, Gt, Le, Ge, Eq, Ne, And, Or, Xor, AndAlso, OrElse, Coalesce
}

public sealed class BinaryExpr : Expr
{
    public required BinaryOp Op { get; init; }
    public required Expr Left { get; init; }
    public required Expr Right { get; init; }
}

public sealed class ConditionalExpr : Expr
{
    public required Expr Condition { get; init; }
    public required Expr WhenTrue { get; init; }
    public required Expr WhenFalse { get; init; }
}

public sealed class CastExpr : Expr
{
    public required TypeSyntax Type { get; init; }
    public required Expr Operand { get; init; }
}

/// <summary>형변환 <c>a -&gt; Cat</c> (클래스, 구조체, 인터페이스)</summary>
public sealed class AsExpr : Expr
{
    public required Expr Operand { get; init; }
    public required TypeSyntax Type { get; init; }
}

/// <summary><c>this</c>: 메서드와 생성자의 자기 객체</summary>
public sealed class ThisExpr : Expr { }

/// <summary><c>base</c>: 부모 타입의 멤버 (<c>base.Sound</c>, <c>base.Play</c>)</summary>
public sealed class BaseExpr : Expr { }

/// <summary>리스트 상수 <c>[1, 2, 3]</c> (제안)</summary>
public sealed class ListExpr : Expr
{
    public required IReadOnlyList<Expr> Items { get; init; }
}

/// <summary>Dictionary 상수 <c>["a": 1, "b": 2]</c>, 빈 것은 <c>[:]</c></summary>
public sealed class DictExpr : Expr
{
    public required IReadOnlyList<Expr> Keys { get; init; }
    public required IReadOnlyList<Expr> Values { get; init; }
}

/// <summary>람다 <c>{ a, b => 본문 }</c></summary>
public sealed class LambdaExpr : Expr
{
    public required IReadOnlyList<Param> Params { get; init; }
    public required BlockStmt Body { get; init; }
}

// ---------- 문장 ----------
public abstract class Stmt : Node { }

public sealed class BlockStmt : Stmt
{
    public required IReadOnlyList<Stmt> Statements { get; init; }
    public SourcePos End { get; init; }
}

public sealed class ExprStmt : Stmt
{
    public required Expr Expr { get; init; }
}

public sealed class AssignStmt : Stmt
{
    public required Expr Target { get; init; }
    /// <summary>null이면 <c>=</c>, 아니면 복합 대입(<c>+=</c> 등)의 연산자</summary>
    public BinaryOp? Op { get; init; }
    public required Expr Value { get; init; }
}

public sealed class VarDeclStmt : Stmt
{
    /// <summary>null이면 <c>auto</c></summary>
    public TypeSyntax? Type { get; init; }
    public bool Auto { get; init; }
    public bool Const { get; init; }
    public required string Name { get; init; }
    public Expr? Init { get; init; }
}

public sealed class FuncDecl : Stmt
{
    /// <summary>null이면 <c>auto</c></summary>
    public TypeSyntax? ReturnType { get; init; }
    public bool Constexpr { get; init; }
    public required string Name { get; init; }
    public required IReadOnlyList<Param> Params { get; init; }
    public required BlockStmt Body { get; init; }
}

public enum TypeDeclKind { Class, Struct, Interface }

/// <summary>
/// <c>class Name { 매개변수 => 본문 }</c>, <c>struct</c>, <c>interface</c>.
/// 클래스와 구조체의 본문은 생성자이고, 본문의 함수 선언은 메서드입니다.
/// </summary>
public sealed class TypeDecl : Stmt
{
    public required TypeDeclKind Kind { get; init; }
    public required string Name { get; init; }
    /// <summary>생성자의 매개변수</summary>
    public IReadOnlyList<Param> Params { get; init; } = Array.Empty<Param>();
    /// <summary>생성자 본문 (메서드 선언, <c>base =</c>, <c>this IA IB</c> 포함). 인터페이스는 빈 블록</summary>
    public required BlockStmt Body { get; init; }
    /// <summary>인터페이스의 메서드</summary>
    public IReadOnlyList<MethodSig> Signatures { get; init; } = Array.Empty<MethodSig>();
    /// <summary>인터페이스의 <c>this IA IB</c> (부모 인터페이스)</summary>
    public IReadOnlyList<ImplementsStmt> Bases { get; init; } = Array.Empty<ImplementsStmt>();
}

/// <summary>인터페이스의 메서드 선언 (본문 없음)</summary>
public sealed class MethodSig : Node
{
    public required TypeSyntax ReturnType { get; init; }
    public required string Name { get; init; }
    public required IReadOnlyList<Param> Params { get; init; }
}

/// <summary><c>base = Animal "meow"</c>: 부모 타입과 그 생성자의 인자</summary>
public sealed class BaseStmt : Stmt
{
    public required Expr Type { get; init; }
    public required IReadOnlyList<Expr> Args { get; init; }
}

/// <summary><c>this IPlayable IShow</c>: 구현하는 인터페이스 (인터페이스 안에서는 부모 인터페이스)</summary>
public sealed class ImplementsStmt : Stmt
{
    public required IReadOnlyList<IReadOnlyList<string>> Names { get; init; }
}

public sealed class NamespaceDecl : Stmt
{
    public required IReadOnlyList<string> Name { get; init; }
    public required BlockStmt Body { get; init; }
}

public sealed class UsingStmt : Stmt
{
    public required IReadOnlyList<string> Name { get; init; }
}

public sealed class ImportStmt : Stmt
{
    public required Expr Path { get; init; }
}

public sealed class IfStmt : Stmt
{
    public required Expr Condition { get; init; }
    public required BlockStmt Then { get; init; }
    /// <summary><see cref="BlockStmt"/> 또는 <see cref="IfStmt"/> (else if)</summary>
    public Stmt? Else { get; init; }
}

public sealed class WhileStmt : Stmt
{
    public required Expr Condition { get; init; }
    public required BlockStmt Body { get; init; }
}

public sealed class RepeatStmt : Stmt
{
    public required Expr Count { get; init; }
    public required BlockStmt Body { get; init; }
}

public sealed class ForStmt : Stmt
{
    public required string Variable { get; init; }
    public required Expr Source { get; init; }
    public required BlockStmt Body { get; init; }
}

public sealed class TtlStmt : Stmt
{
    public required Expr Seconds { get; init; }
    public required BlockStmt Body { get; init; }
}

/// <summary>yield { ... }: 이 블록을 실행하는 동안(부른 함수 안도) 일시정지와 중지를 받음</summary>
public sealed class YieldStmt : Stmt
{
    public required BlockStmt Body { get; init; }
}

/// <summary>lock 대상 { ... } 또는 lock { ... } (프로그램 하나의 잠금)</summary>
public sealed class LockStmt : Stmt
{
    public Expr? Target { get; init; }
    public required BlockStmt Body { get; init; }
}

public sealed class TryStmt : Stmt
{
    public required BlockStmt Body { get; init; }
    public string? CatchVariable { get; init; }
    public BlockStmt? Catch { get; init; }
    public BlockStmt? Finally { get; init; }
}

public sealed class BreakStmt : Stmt { }
public sealed class ContinueStmt : Stmt { }

public sealed class ReturnStmt : Stmt
{
    public Expr? Value { get; init; }
}

public sealed class ThrowStmt : Stmt
{
    public Expr? Value { get; init; }
}

/// <summary>파일 하나</summary>
public sealed class CompilationUnit
{
    public required IReadOnlyList<Stmt> Statements { get; init; }
    public string? File { get; init; }
}
