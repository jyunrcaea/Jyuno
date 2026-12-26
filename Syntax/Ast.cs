using System.Diagnostics.CodeAnalysis;

namespace Jyuno.Syntax;

[Experimental("JYUNO001")]
public abstract class Node
{
    public SourcePos Pos { get; init; }
}

/// <summary>타입 표기: <c>int</c>, <c>int?</c>, <c>List&lt;string&gt;</c>, <c>int[]</c>, <c>Func&lt;int, bool&gt;</c></summary>
[Experimental("JYUNO001")]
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

/// <summary>
/// 제네릭의 타입 매개변수 <c>&lt;INumberBase T&gt;</c>, <c>&lt;struct T&gt;</c>: 이름 앞에 제약 (인터페이스, struct, class)
/// </summary>
[Experimental("JYUNO001")]
public sealed class TypeParamDecl : Node
{
    public required string Name { get; init; }
    public IReadOnlyList<TypeSyntax> Constraints { get; init; } = Array.Empty<TypeSyntax>();
    public bool Struct { get; init; }
    public bool Class { get; init; }
}

[Experimental("JYUNO001")]
public sealed class Param : Node
{
    public TypeSyntax? Type { get; init; }
    public required string Name { get; init; }
    /// <summary><c>constexpr int x</c>: 인자가 컴파일할 때 정해지는 값이어야 하고, 본문 안에서는 상수</summary>
    public bool Constexpr { get; init; }
    /// <summary>이름 바로 뒤에 적은 기본값 <c>int x 1</c>: 부를 때 이 인자를 빼면 쓰는 상수 (없으면 null)</summary>
    public Expr? Default { get; init; }
}

// ---------- 식 ----------
[Experimental("JYUNO001")]
public abstract class Expr : Node
{
    /// <summary>
    /// 앞을 띄우고 뒤를 붙여 쓴 '-' (<c>F -5</c>): <c>F</c>가 인자를 받는 함수인지는 검사기가 알 수 있어서 두 가지로 읽어 둠.
    /// 이 식은 뺄셈 <c>F - 5</c>이고, 함수면 대신 <see cref="MinusCall.Call"/> (없으면 null)
    /// </summary>
    public MinusCall? AsCall { get; internal set; }
}

/// <summary><c>F -5</c>를 호출로 읽은 것</summary>
[Experimental("JYUNO001")]
public sealed class MinusCall
{
    /// <summary>호출, 또는 앞의 단항 연산자와 형변환까지 붙은 호출 (<c>!F -5</c>)</summary>
    public required Expr Call { get; init; }
    /// <summary><see cref="Call"/> 안의 호출</summary>
    public required CallExpr Inner { get; init; }
    /// <summary>뺄셈으로 읽으면 식 뒤에 남는 것 (<c>F -5 3</c>의 3). 있으면 호출일 때만 올바름</summary>
    public Token? Extra { get; init; }
    /// <summary>검사기가 호출로 정했음 (마지막으로 검사한 인스턴스에서)</summary>
    internal bool Chosen;
}

[Experimental("JYUNO001")]
public enum LiteralKind { Integer, Real, String, Char, Bool, Null }

[Experimental("JYUNO001")]
public sealed class LiteralExpr : Expr
{
    public required LiteralKind Kind { get; init; }
    /// <summary>정수는 원문(10진수), 실수는 원문, 문자열/문자는 값, bool은 "true"/"false"</summary>
    public required string Text { get; init; }
    public string Suffix { get; init; } = "";
}

/// <summary>보간 문자열 <c>$"가{x}나{y,5:F2}다"</c></summary>
[Experimental("JYUNO001")]
public sealed class InterpolatedExpr : Expr
{
    public required IReadOnlyList<InterpolationHole> Holes { get; init; }
    /// <summary>마지막 값 뒤의 글</summary>
    public required string Tail { get; init; }
}

/// <summary>보간 문자열의 <c>{값,자리:서식}</c>과 그 앞의 글</summary>
[Experimental("JYUNO001")]
public sealed class InterpolationHole : Node
{
    public required string Before { get; init; }
    public required Expr Value { get; init; }
    /// <summary>값 뒤에 적은 <c>,자리:서식</c> 그대로 (String.Format과 같은 모양, 없으면 빈 문자열)</summary>
    public string Format { get; init; } = "";
}

[Experimental("JYUNO001")]
public sealed class NameExpr : Expr
{
    public required string Name { get; init; }
    /// <summary>제네릭 함수나 타입의 타입 인자 <c>Max&lt;int&gt;</c> (없으면 null)</summary>
    public IReadOnlyList<TypeSyntax>? TypeArgs { get; init; }
    /// <summary><c>::Name</c> (전역부터 찾기)</summary>
    public bool Global { get; init; }
}

[Experimental("JYUNO001")]
public sealed class MemberExpr : Expr
{
    public required Expr Target { get; init; }
    public required string Name { get; init; }
    /// <summary><c>?.</c></summary>
    public bool NullConditional { get; init; }
    /// <summary>제네릭 메서드나 네임스페이스의 제네릭 함수의 타입 인자 <c>b.Map&lt;string&gt;</c>, <c>Geo.Max&lt;int&gt;</c> (없으면 null)</summary>
    public IReadOnlyList<TypeSyntax>? TypeArgs { get; init; }
}

/// <summary>
/// <c>x[i]</c>, <c>x[1..^2]</c> (범위), <c>x[^1]</c> (끝에서). 대상이 타입이면 배열 만들기:
/// <c>Vec2[10]</c> (길이), <c>Vec2[a, b, ...xs]</c> (원소). 원소가 둘 이상이거나 스프레드가 있으면 <see cref="Items"/>에 모두 있음
/// </summary>
[Experimental("JYUNO001")]
public sealed class IndexExpr : Expr
{
    public required Expr Target { get; init; }
    public required IReadOnlyList<Expr> Items { get; init; }
    public Expr Index => Items[0];
}

/// <summary>타입이 키워드나 제네릭인 배열 만들기: <c>int[10]</c> (길이 하나), <c>char[26, 'b', 'c']</c> (원소), <c>List&lt;int&gt;[3]</c></summary>
[Experimental("JYUNO001")]
public sealed class ArrayCreationExpr : Expr
{
    public required TypeSyntax Element { get; init; }
    public required IReadOnlyList<Expr> Items { get; init; }
}

/// <summary>스프레드 <c>...xs</c> (컬렉션 식의 원소 자리에만)</summary>
[Experimental("JYUNO001")]
public sealed class SpreadExpr : Expr
{
    public required Expr Operand { get; init; }
}

/// <summary>범위 <c>a..b</c>, <c>..b</c>, <c>a..</c>, <c>..</c> (인덱스 자리에만)</summary>
[Experimental("JYUNO001")]
public sealed class RangeExpr : Expr
{
    public Expr? Start { get; init; }
    public Expr? End { get; init; }
}

/// <summary>끝에서 센 인덱스 <c>^n</c> (인덱스와 범위 자리에만)</summary>
[Experimental("JYUNO001")]
public sealed class FromEndExpr : Expr
{
    public required Expr Operand { get; init; }
}

[Experimental("JYUNO001")]
public sealed class CallExpr : Expr
{
    public required Expr Callee { get; init; }
    public required IReadOnlyList<Expr> Args { get; init; }
    /// <summary>괄호 없이 쓴 연산자 식인 인자 (<c>Even n &amp;&amp; b</c>의 <c>n &amp;&amp; b</c>). 타입이 맞지 않으면 호출을 괄호로 묶으라고 알림</summary>
    public Expr? Loose { get; init; }
    /// <summary>두번째 뒤의 인자 중 '-'를 앞을 띄우고 뒤를 붙여 써서 새 인자가 된 것 (<c>F x -1</c>의 <c>-1</c>)</summary>
    public Expr? Minus { get; init; }
}

/// <summary>함수 값 <c>:F</c></summary>
[Experimental("JYUNO001")]
public sealed class FuncRefExpr : Expr
{
    public required Expr Target { get; init; }
}

[Experimental("JYUNO001")]
public enum UnaryOp { Negate, Plus, Not, Complement }

[Experimental("JYUNO001")]
public sealed class UnaryExpr : Expr
{
    public required UnaryOp Op { get; init; }
    public required Expr Operand { get; init; }
}

[Experimental("JYUNO001")]
public enum BinaryOp
{
    Add, Sub, Mul, Div, Rem, Shl, Shr, Lt, Gt, Le, Ge, Eq, Ne, And, Or, Xor, AndAlso, OrElse, Coalesce
}

[Experimental("JYUNO001")]
public sealed class BinaryExpr : Expr
{
    public required BinaryOp Op { get; init; }
    public required Expr Left { get; init; }
    public required Expr Right { get; init; }
}

[Experimental("JYUNO001")]
public sealed class ConditionalExpr : Expr
{
    public required Expr Condition { get; init; }
    public required Expr WhenTrue { get; init; }
    public required Expr WhenFalse { get; init; }
}

[Experimental("JYUNO001")]
public sealed class CastExpr : Expr
{
    public required TypeSyntax Type { get; init; }
    public required Expr Operand { get; init; }
}

/// <summary>형변환 <c>a -&gt; Cat</c> (클래스, 구조체, 인터페이스)</summary>
[Experimental("JYUNO001")]
public sealed class AsExpr : Expr
{
    public required Expr Operand { get; init; }
    public required TypeSyntax Type { get; init; }
}

/// <summary><c>x!</c>: null이 아니라고 보고 <c>?</c>가 빠진 타입으로 (실행할 때 null이면 오류)</summary>
[Experimental("JYUNO001")]
public sealed class NonNullExpr : Expr
{
    public required Expr Operand { get; init; }
}

/// <summary><c>this</c>: 메서드와 생성자의 자기 객체</summary>
[Experimental("JYUNO001")]
public sealed class ThisExpr : Expr { }

/// <summary><c>base</c>: 부모 타입의 멤버 (<c>base.Sound</c>, <c>base.Play</c>)</summary>
[Experimental("JYUNO001")]
public sealed class BaseExpr : Expr { }

/// <summary>컬렉션 식 <c>[1, 2, 3]</c>, <c>[1, ...xs, 2]</c>: 받는 자리의 타입(리스트, 배열 등)으로 만들고, 정해주는 곳이 없으면 배열</summary>
[Experimental("JYUNO001")]
public sealed class ListExpr : Expr
{
    public required IReadOnlyList<Expr> Items { get; init; }
}

/// <summary>Dictionary 상수 <c>["a": 1, "b": 2]</c>, 빈 것은 <c>[:]</c></summary>
[Experimental("JYUNO001")]
public sealed class DictExpr : Expr
{
    public required IReadOnlyList<Expr> Keys { get; init; }
    public required IReadOnlyList<Expr> Values { get; init; }
}

/// <summary>
/// <c>switch 값 [ 상수 => 식, 상수 { 본문 }, 기본값 ]</c>. 값 자리에서는 고른 케이스의 식이 값이고, 문장이면 고른 케이스를 실행
/// </summary>
[Experimental("JYUNO001")]
public sealed class SwitchExpr : Expr
{
    public required Expr Value { get; init; }
    public required IReadOnlyList<SwitchCase> Cases { get; init; }
}

/// <summary>switch의 케이스 하나</summary>
[Experimental("JYUNO001")]
public sealed class SwitchCase : Node
{
    /// <summary>비교할 상수. null이면 어느 케이스에도 맞지 않을 때의 기본 케이스 (항상 마지막)</summary>
    public Expr? Constant { get; init; }
    /// <summary><c>상수 => 식</c>의 식 (문장 하나), <c>상수 { 본문 }</c>의 본문. null이면 <c>상수 => continue</c> (다음 케이스로 이어짐)</summary>
    public Stmt? Body { get; init; }
}

/// <summary>람다 <c>{ a, b => 본문 }</c></summary>
[Experimental("JYUNO001")]
public sealed class LambdaExpr : Expr
{
    public required IReadOnlyList<Param> Params { get; init; }
    public required BlockStmt Body { get; init; }
}

// ---------- 문장 ----------
[Experimental("JYUNO001")]
public abstract class Stmt : Node { }

[Experimental("JYUNO001")]
public sealed class BlockStmt : Stmt
{
    public required IReadOnlyList<Stmt> Statements { get; init; }
    /// <summary><c>unchecked { }</c>: 안의 정수 계산은 넘치면 오류가 나지 않고 순환함</summary>
    public bool Unchecked { get; set; }
    public SourcePos End { get; init; }
}

[Experimental("JYUNO001")]
public sealed class ExprStmt : Stmt
{
    public required Expr Expr { get; init; }
}

[Experimental("JYUNO001")]
public sealed class AssignStmt : Stmt
{
    public required Expr Target { get; init; }
    /// <summary><c>private data = 값</c>: 클래스와 구조체 본문에서 private 필드를 만드는 대입</summary>
    public bool Private { get; set; }
    /// <summary>null이면 <c>=</c>, 아니면 복합 대입(<c>+=</c> 등)의 연산자</summary>
    public BinaryOp? Op { get; init; }
    public required Expr Value { get; init; }
}

[Experimental("JYUNO001")]
public sealed class VarDeclStmt : Stmt
{
    /// <summary>null이면 <c>auto</c></summary>
    public TypeSyntax? Type { get; init; }
    public bool Auto { get; init; }
    public bool Const { get; init; }
    /// <summary><c>constexpr xs = [1, 2]</c>: 컬렉션도 될수 있는 상수 (<see cref="Const"/>도 참)</summary>
    public bool Constexpr { get; init; }
    public required string Name { get; init; }
    public Expr? Init { get; init; }
    /// <summary><c>private int x = 1</c> (클래스와 구조체 본문의 필드)</summary>
    public bool Private { get; set; }
}

[Experimental("JYUNO001")]
public sealed class FuncDecl : Stmt
{
    /// <summary>null이면 <c>auto</c></summary>
    public TypeSyntax? ReturnType { get; init; }
    /// <summary>연산자 오버로드 <c>Vec2 operator+ { Vec2 a, Vec2 b => ... }</c>의 연산자 (<c>+</c>, <c>==</c> 등). 아니면 null</summary>
    public string? Operator { get; init; }
    public bool Constexpr { get; init; }
    public required string Name { get; init; }
    /// <summary>제네릭 함수의 타입 매개변수 <c>T Max&lt;T&gt; { ... }</c> (없으면 빈 목록)</summary>
    public IReadOnlyList<TypeParamDecl> TypeParams { get; init; } = Array.Empty<TypeParamDecl>();
    public required IReadOnlyList<Param> Params { get; init; }
    public required BlockStmt Body { get; init; }
    /// <summary><c>private void Helper { }</c> (클래스와 구조체의 메서드)</summary>
    public bool Private { get; set; }
}

/// <summary>
/// 프로퍼티 <c>int Day, get { return day }, private set { x =&gt; day = x }</c>와
/// 인덱서 <c>bool this[], get { i =&gt; ... }, set { i, v =&gt; ... }</c> (클래스와 구조체 본문)
/// </summary>
[Experimental("JYUNO001")]
public sealed class PropertyDecl : Stmt
{
    public required TypeSyntax Type { get; init; }
    /// <summary>프로퍼티 이름 (인덱서는 <c>this[]</c>)</summary>
    public required string Name { get; init; }
    public bool Indexer { get; init; }
    public bool Private { get; set; }
    public AccessorDecl? Getter { get; init; }
    public AccessorDecl? Setter { get; init; }
}

/// <summary>프로퍼티의 <c>get { ... }</c>, <c>set { 값 =&gt; ... }</c>. 인덱서는 인덱스가 앞의 매개변수</summary>
[Experimental("JYUNO001")]
public sealed class AccessorDecl : Node
{
    public bool Private { get; init; }
    public required IReadOnlyList<Param> Params { get; init; }
    public required BlockStmt Body { get; init; }
}

[Experimental("JYUNO001")]
public enum TypeDeclKind { Class, Struct, Interface }

/// <summary>
/// <c>class Name { 매개변수 => 본문 }</c>, <c>struct</c>, <c>interface</c>.
/// 클래스와 구조체의 본문은 생성자이고, 본문의 함수 선언은 메서드입니다.
/// </summary>
[Experimental("JYUNO001")]
public sealed class TypeDecl : Stmt
{
    public required TypeDeclKind Kind { get; init; }
    public required string Name { get; init; }
    /// <summary>제네릭 타입의 타입 매개변수 <c>class Box&lt;T&gt;</c></summary>
    public IReadOnlyList<TypeParamDecl> TypeParams { get; init; } = Array.Empty<TypeParamDecl>();
    /// <summary>생성자의 매개변수</summary>
    public IReadOnlyList<Param> Params { get; init; } = Array.Empty<Param>();
    /// <summary>생성자 본문 (메서드 선언, <c>base =</c>, <c>this IA IB</c> 포함). 인터페이스는 빈 블록</summary>
    public required BlockStmt Body { get; init; }
    /// <summary>인터페이스의 메서드</summary>
    public IReadOnlyList<MethodSig> Signatures { get; init; } = Array.Empty<MethodSig>();
    /// <summary>인터페이스의 <c>this IA IB</c> (부모 인터페이스)</summary>
    public IReadOnlyList<ImplementsStmt> Bases { get; init; } = Array.Empty<ImplementsStmt>();
}

/// <summary>
/// <c>enum Num { One = 1, 4 = Four, const Two = 2, Three }</c>: 이름을 붙인 상수의 모음 (<c>Num.One</c>).
/// <c>base = int</c>가 있으면 모든 값이 그 타입
/// </summary>
[Experimental("JYUNO001")]
public sealed class EnumDecl : Stmt
{
    public required string Name { get; init; }
    /// <summary><c>base = 타입</c> (없으면 null)</summary>
    public TypeSyntax? Base { get; init; }
    public required IReadOnlyList<EnumMember> Members { get; init; }
}

/// <summary>enum의 멤버 하나</summary>
[Experimental("JYUNO001")]
public sealed class EnumMember : Node
{
    public required string Name { get; init; }
    /// <summary>타입을 적은 선언 <c>int One = 1</c>의 타입 (없으면 null)</summary>
    public TypeSyntax? Type { get; init; }
    /// <summary>null이면 앞의 멤버에 1을 더한 값 (첫 멤버는 0)</summary>
    public Expr? Value { get; init; }
}

/// <summary>인터페이스의 메서드 선언 (본문 없음)</summary>
[Experimental("JYUNO001")]
public sealed class MethodSig : Node
{
    public required TypeSyntax ReturnType { get; init; }
    public required string Name { get; init; }
    public required IReadOnlyList<Param> Params { get; init; }
    /// <summary>프로퍼티 <c>int Count, get, set</c> (반환 타입이 프로퍼티의 타입)</summary>
    public bool Property { get; init; }
    public bool Getter { get; init; }
    public bool Setter { get; init; }
}

/// <summary><c>base = Animal "meow"</c>: 부모 타입과 그 생성자의 인자</summary>
[Experimental("JYUNO001")]
public sealed class BaseStmt : Stmt
{
    public required Expr Type { get; init; }
    public required IReadOnlyList<Expr> Args { get; init; }
}

/// <summary><c>this IPlayable IShow&lt;int&gt;</c>: 구현하는 인터페이스 (인터페이스 안에서는 부모 인터페이스)</summary>
[Experimental("JYUNO001")]
public sealed class ImplementsStmt : Stmt
{
    /// <summary>인터페이스마다 타입 표기 (제네릭 인터페이스는 타입 인자를 적음)</summary>
    public required IReadOnlyList<TypeSyntax> Types { get; init; }
    /// <summary>인터페이스마다 점으로 나눈 이름 (타입 인자 빼고)</summary>
    public IReadOnlyList<IReadOnlyList<string>> Names => Types.Select(t => (IReadOnlyList<string>)t.Name.Split('.')).ToList();
}

[Experimental("JYUNO001")]
public sealed class NamespaceDecl : Stmt
{
    public required IReadOnlyList<string> Name { get; init; }
    public required BlockStmt Body { get; init; }
}

[Experimental("JYUNO001")]
public sealed class UsingStmt : Stmt
{
    public required IReadOnlyList<string> Name { get; init; }
}

[Experimental("JYUNO001")]
public sealed class ImportStmt : Stmt
{
    public required Expr Path { get; init; }
}

[Experimental("JYUNO001")]
public sealed class IfStmt : Stmt
{
    public required Expr Condition { get; init; }
    public required BlockStmt Then { get; init; }
    /// <summary><see cref="BlockStmt"/> 또는 <see cref="IfStmt"/> (else if)</summary>
    public Stmt? Else { get; init; }
}

[Experimental("JYUNO001")]
public sealed class WhileStmt : Stmt
{
    public required Expr Condition { get; init; }
    public required BlockStmt Body { get; init; }
}

[Experimental("JYUNO001")]
public sealed class RepeatStmt : Stmt
{
    public required Expr Count { get; init; }
    public required BlockStmt Body { get; init; }
}

[Experimental("JYUNO001")]
public sealed class ForStmt : Stmt
{
    public required string Variable { get; init; }
    public required Expr Source { get; init; }
    public required BlockStmt Body { get; init; }
}

[Experimental("JYUNO001")]
public sealed class TtlStmt : Stmt
{
    public required Expr Seconds { get; init; }
    public required BlockStmt Body { get; init; }
}

/// <summary>yield { ... }: 이 블록을 실행하는 동안(부른 함수 안도) 일시정지와 중지를 받음</summary>
[Experimental("JYUNO001")]
public sealed class YieldStmt : Stmt
{
    public required BlockStmt Body { get; init; }
}

/// <summary>lock 대상 { ... } 또는 lock { ... } (프로그램 하나의 잠금)</summary>
[Experimental("JYUNO001")]
public sealed class LockStmt : Stmt
{
    public Expr? Target { get; init; }
    public required BlockStmt Body { get; init; }
}

[Experimental("JYUNO001")]
public sealed class TryStmt : Stmt
{
    public required BlockStmt Body { get; init; }
    public string? CatchVariable { get; init; }
    public BlockStmt? Catch { get; init; }
    public BlockStmt? Finally { get; init; }
}

[Experimental("JYUNO001")]
public sealed class BreakStmt : Stmt { }
[Experimental("JYUNO001")]
public sealed class ContinueStmt : Stmt { }

[Experimental("JYUNO001")]
public sealed class ReturnStmt : Stmt
{
    public Expr? Value { get; init; }
}

[Experimental("JYUNO001")]
public sealed class ThrowStmt : Stmt
{
    public Expr? Value { get; init; }
}

/// <summary>파일 하나</summary>
[Experimental("JYUNO001")]
public sealed class CompilationUnit
{
    public required IReadOnlyList<Stmt> Statements { get; init; }
    public string? File { get; init; }
}
