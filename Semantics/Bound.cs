using System.Reflection;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

// 이름과 타입이 정해진 트리 (검사기가 만들고, 마무리 단계가 타입을 확정한 뒤 두 실행 엔진이 그대로 씀)

internal abstract class BExpr
{
    public JType Type = null!;
    public SourcePos Pos;
    /// <summary>마무리 단계가 정한 .NET 타입</summary>
    public Type Clr = null!;
    /// <summary>마무리 단계를 이미 거침 (같은 노드가 두 곳에 있을 때)</summary>
    public bool Done;
    /// <summary>계산할 때 일어날수 있는 일 (<see cref="Effects"/>가 처음 볼 때 계산)</summary>
    internal Effect Effect;
}

internal sealed class BLiteral : BExpr
{
    /// <summary>검사 중: 정수는 BigInteger, 실수는 원문 문자열, 그 외는 값. 마무리 뒤: Clr 타입의 값</summary>
    public object? Value;
    public LiteralKind Kind;
    public string? Suffix;
}

/// <summary>기본값 (<c>int x</c>처럼 값 없이 선언한 변수)</summary>
internal sealed class BDefault : BExpr { }

/// <summary>타입의 모양 (Json.Deserialize처럼 TypeShape를 받는 라이브러리 함수에 마무리 단계가 넣는 인자)</summary>
internal sealed class BShape : BExpr
{
    public JType Of = null!;
}

internal sealed class BVar : BExpr
{
    public VariableSymbol Symbol = null!;
}

internal sealed class BProperty : BExpr
{
    public PropertySymbol Symbol = null!;
}

internal sealed class BUnary : BExpr
{
    public UnaryOp Op;
    public BExpr Operand = null!;
    /// <summary><c>unchecked { }</c> 안: 넘치면 순환 (<see cref="Effects.Overflows(BUnary)"/>)</summary>
    public bool Unchecked;
}

internal sealed class BBinary : BExpr
{
    public BinaryOp Op;
    public BExpr Left = null!, Right = null!;
    /// <summary>마무리 뒤: 연산하는 타입 (두 피연산자를 이 타입으로 바꿈, 비교는 결과가 bool)</summary>
    public Type OpType = null!;
    /// <summary>null 가능 값의 연산 (하나라도 null이면 null, 비교는 false)</summary>
    public bool Lifted;
    /// <summary>문자열 이어붙이기</summary>
    public bool Concat;
    /// <summary><c>unchecked { }</c> 안: 넘치면 순환 (<see cref="Effects.Overflows(BBinary)"/>)</summary>
    public bool Unchecked;
}

internal sealed class BConditional : BExpr
{
    public BExpr Condition = null!, WhenTrue = null!, WhenFalse = null!;
}

internal enum ConvKind { Identity, Numeric, Box, Unbox, Wrap, Unwrap, Reference, LiftedNumeric, ToInt32Checked, NonNull }

internal sealed class BConvert : BExpr
{
    public BExpr Operand = null!;
    public bool Explicit;
    public ConvKind Kind;
    /// <summary>null인지 이미 확인해서 T?를 T로 읽은 것 (필드와 프로퍼티면 <see cref="ConvKind.NonNull"/>로 다시 확인)</summary>
    public bool Narrowed;
    /// <summary>복합 대입의 결과를 대상의 정수 타입으로 줄임: 범위를 넘으면 오류 (형변환 <c>(byte)x</c>는 잘라냄)</summary>
    public bool Checked;
}

/// <summary>
/// Script: 스크립트 함수 (메서드면 첫 인자가 this), Library: .NET 함수, Delegate: 함수 값,
/// Virtual: 클래스의 가상 함수 (첫 인자가 받는 객체, <see cref="BCall.Slot"/>), Interface: 인터페이스 메서드 (<see cref="BCall.Interface"/>의 Slot번째)
/// </summary>
internal enum CallKind { Script, Library, Delegate, Virtual, Interface }

internal sealed class BCall : BExpr
{
    public CallKind Kind;
    public FunctionInstance? Function;
    public LibraryFunctionSymbol? Library;
    public LibraryOverload? Overload;
    /// <summary>라이브러리 함수: 고른 오버로드 (제네릭이면 마무리 단계에서 타입을 채움)</summary>
    public MethodInfo? Method;
    /// <summary>제네릭 메서드의 타입 인자</summary>
    public JType[]? TypeArgs;
    public BExpr? Target;
    public List<BExpr> Args = new();
    /// <summary>constexpr 함수를 상수 인자로 부름 (마무리 뒤 미리 계산)</summary>
    public bool FoldRequired;
    /// <summary>Virtual: 가상 함수 자리, Interface: 인터페이스 안의 메서드 순서</summary>
    public int Slot;
    /// <summary>Interface: 부르는 인터페이스</summary>
    public TypeSymbol? Interface;
    /// <summary>첫 인자가 받는 객체 (메서드와 생성자): 구조체여도 복사하거나 잘라내지 않음</summary>
    public bool Receiver;
    /// <summary>받는 객체가 null인지 인자보다 먼저 확인 (Script: this가 아닌 클래스 값, Library: 호스트 객체의 메서드)</summary>
    public bool NullCheck;
}

/// <summary>객체 만들기: 새 객체에 생성자를 부름 (<c>Cat "meow"</c>)</summary>
internal sealed class BNew : BExpr
{
    public TypeSymbol Class = null!;
    /// <summary>null이면 생성자를 부르지 않음 (구조체의 처음 값)</summary>
    public FunctionInstance? Ctor;
    /// <summary>생성자의 인자 (this 빼고)</summary>
    public List<BExpr> Args = new();
}

/// <summary>필드 읽기 (대입의 대상도 됨)</summary>
internal sealed class BField : BExpr
{
    public BExpr Target = null!;
    public FieldSymbol Field = null!;
    /// <summary><c>?.</c> (대상이 null이면 null)</summary>
    public bool NullConditional;
}

/// <summary>구조체 값의 복사본 (변수, 필드, 인자, 리스트에 넣을 때)</summary>
internal sealed class BCopy : BExpr
{
    public BExpr Operand = null!;
}

/// <summary>메모리 한도: 만든 값의 크기를 셈 (<see cref="Execution.Memory.Track"/>, 한도를 켜고 컴파일할 때만 마무리 단계가 넣음)</summary>
internal sealed class BTrack : BExpr
{
    public BExpr Operand = null!;
    /// <summary><see cref="Execution.Memory"/>의 모양 번호</summary>
    public int Shape;
    /// <summary>원소 하나의 크기 (<see cref="Execution.Memory.Fixed"/>면 전체 크기)</summary>
    public long Unit;
}

/// <summary>자식 구조체 값을 부모 구조체로 (부모 필드만 복사한 새 값)</summary>
internal sealed class BSlice : BExpr
{
    public BExpr Operand = null!;
    public TypeSymbol Target = null!;
}

/// <summary><c>a -&gt; Cat</c>: 실행할 때 타입을 확인 (아니면 null)</summary>
internal sealed class BAs : BExpr
{
    public BExpr Operand = null!;
    public TypeSymbol Target = null!;
}

/// <summary>함수 값 <c>:F</c></summary>
internal sealed class BFuncValue : BExpr
{
    public FunctionInstance? Function;
    public MethodInfo? Method;
    public LibraryFunctionSymbol? Library;
    public LibraryOverload? Overload;
    public JType[]? TypeArgs;
}

internal sealed class BLambda : BExpr
{
    public BodyInfo Body = null!;
    public List<VariableSymbol> Params = new();
    public JType Return = null!;
    public BBlock Block = null!;
}

internal sealed class BMember : BExpr
{
    public BExpr Target = null!;
    public string Name = "";
    public bool NullConditional;
    /// <summary>마무리 뒤: 읽을 프로퍼티</summary>
    public PropertyInfo? Property;
}

internal sealed class BIndex : BExpr
{
    public BExpr Target = null!, Index = null!;
}

/// <summary>
/// 컬렉션 식 <c>[1, ...xs, 2]</c>. 타입(<see cref="BExpr.Type"/>)이 리스트면 리스트, 배열이면 배열을 만듦.
/// <see cref="Spread"/>가 있으면 그 자리의 원소는 펼칠 리스트, 배열, 문자열
/// </summary>
internal sealed class BList : BExpr
{
    public JType Element = null!;
    public List<BExpr> Items = new();
    /// <summary>스프레드 자리 (없으면 null)</summary>
    public bool[]? Spread;
    /// <summary>마무리 뒤: 배열을 만듦</summary>
    public bool IsArray => Clr.IsArray;
}

/// <summary>
/// constexpr 컬렉션의 값. 원소는 <see cref="BLiteral"/>이거나 (컬렉션의 컬렉션이면) <see cref="BConstList"/>.
/// 실행할 때 원소를 꺼내거나 for로 돌 때는 하나를 같이 쓰고, 값으로 읽으면 복사본을 만듦
/// </summary>
internal sealed class ConstantList
{
    /// <summary>처음 담은 상수의 이름 (오류 메시지)</summary>
    public string? Name;
    public JType Element = null!;
    public BExpr[] Items = Array.Empty<BExpr>();
    /// <summary>같이 쓰는 값 (Interpret, JIT). .NET 타입(리스트나 배열)마다 하나</summary>
    readonly Dictionary<Type , object> shared = new();

    public object Shared(Type type)
    {
        lock (shared)
        {
            if (!shared.TryGetValue(type , out var value))
                shared[type] = value = Copy(type);
            return value;
        }
    }

    /// <summary>새로 만든 값</summary>
    public object Copy(Type type)
    {
        var element = type.IsArray ? type.GetElementType()! : type.GetGenericArguments()[0];
        var array = Array.CreateInstance(element , Items.Length);
        for (int i = 0 ; i < Items.Length ; i++)
            array.SetValue(Items[i] is BConstList inner ? inner.Value.Copy(element) : ((BLiteral)Items[i]).Value , i);
        return type.IsArray ? array : Activator.CreateInstance(type , new object[] { array })!;
    }
}

/// <summary>constexpr 컬렉션을 복사하지 않고 읽음 (마무리 단계가 인덱스, for, 순수 함수의 인자에만 둠)</summary>
internal sealed class BConstList : BExpr
{
    public ConstantList Value = null!;
}

/// <summary>값을 임시 변수에 한번만 계산해 두고 <see cref="Body"/>를 계산 (값으로 쓰는 switch)</summary>
internal sealed class BLet : BExpr
{
    public VariableSymbol Symbol = null!;
    public BExpr Value = null!;
    public BExpr Body = null!;
}

/// <summary>값 자리의 throw (값으로 쓰는 switch의 케이스)</summary>
internal sealed class BThrowValue : BExpr
{
    public BExpr Value = null!;
}

/// <summary>switch의 값: 마무리 단계가 케이스의 상수를 확인한 뒤 값만 남김</summary>
internal sealed class BSwitchValue : BExpr
{
    public BExpr Operand = null!;
    public List<BExpr> Cases = new();
}

/// <summary>오류 처리 중 다시 계산하지 않도록 둔 자리 (오류가 난 식)</summary>
internal sealed class BError : BExpr { }

// ---------- 문장 ----------
internal abstract class BStmt
{
    public int Line;
}

internal sealed class BBlock : BStmt
{
    public List<BStmt> Statements = new();
}

internal sealed class BExprStmt : BStmt
{
    public BExpr Expr = null!;
}

internal sealed class BAssign : BStmt
{
    public BExpr Target = null!;
    public BExpr Value = null!;
    /// <summary>복합 대입 (+= 등): 값 안에 대상을 다시 읽는 노드가 있음 (인덱스 대상은 한번만 계산해야 함)</summary>
    public bool Compound;
}

internal sealed class BIf : BStmt
{
    public BExpr Condition = null!;
    public BBlock Then = null!;
    public BStmt? Else;
}

internal sealed class BWhile : BStmt
{
    public BExpr Condition = null!;
    public BBlock Body = null!;
}

internal sealed class BRepeat : BStmt
{
    public BExpr Count = null!;
    public BBlock Body = null!;
}

internal enum ForKind { List, Array, String }

internal sealed class BFor : BStmt
{
    public VariableSymbol Variable = null!;
    public BExpr Source = null!;
    public ForKind Kind;
    public BBlock Body = null!;
    /// <summary>원소가 구조체: 변수에 복사본을 넣음</summary>
    public bool CopyElement;
}

internal sealed class BBreak : BStmt { }
internal sealed class BContinue : BStmt { }

internal sealed class BReturn : BStmt
{
    public BExpr? Value;
}

internal sealed class BThrow : BStmt
{
    public BExpr? Value;
    /// <summary>값 없는 throw: Value(catch 변수)의 오류를 그대로 다시 던짐</summary>
    public bool Rethrow;
}

internal sealed class BTry : BStmt
{
    public BBlock Body = null!;
    public VariableSymbol? CatchVariable;
    public BBlock? Catch;
    public BBlock? Finally;
}

internal sealed class BTtl : BStmt
{
    public BExpr Seconds = null!;
    public BBlock Body = null!;
}

internal sealed class BYield : BStmt
{
    public BBlock Body = null!;
}

internal sealed class BLock : BStmt
{
    /// <summary>잠글 값 (null이면 프로그램 하나의 잠금)</summary>
    public BExpr? Target;
    public BBlock Body = null!;
}

internal sealed class BImport : BStmt
{
    /// <summary>컴파일할 때 불러온 파일 (경로가 상수일 때)</summary>
    public UnitInfo? Unit;
    /// <summary>실행할 때 계산하는 경로 (경로에 변수를 쓴 경우)</summary>
    public BExpr? Path;
    /// <summary>import를 쓴 파일 (상대 경로의 기준)</summary>
    public UnitInfo Importer = null!;
}
