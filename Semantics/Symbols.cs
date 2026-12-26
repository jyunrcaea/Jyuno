using System.Reflection;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

internal abstract class Symbol
{
    public string Name = "";
}

internal sealed class NamespaceSymbol : Symbol
{
    public NamespaceSymbol? Parent;
    public readonly Dictionary<string , Symbol> Members = new();
    /// <summary>스크립트가 멤버를 더할수 없음 (Jyuno)</summary>
    public bool Reserved;
    /// <summary>enum이면 그 선언 (멤버는 모두 상수)</summary>
    public EnumDecl? Enum;
    /// <summary>enum의 값의 타입: <c>base = int</c>, 없으면 값에서 정한 타입 (여러 타입이 섞였으면 null)</summary>
    public JType? EnumType;
    public string FullName => Parent is null || Parent.Parent is null && Parent.Name == "" ? Name : Parent.FullName + "." + Name;

    /// <summary>복사본이면 원본</summary>
    public NamespaceSymbol? Original;

    public NamespaceSymbol Clone(NamespaceSymbol? parent)
    {
        var copy = new NamespaceSymbol { Name = Name , Parent = parent , Reserved = Reserved , Enum = Enum , EnumType = EnumType , Original = this };
        foreach (var (key, member) in Members)
            copy.Members[key] = member is NamespaceSymbol ns ? ns.Clone(copy) : member;
        return copy;
    }

    /// <summary>복사해 둔 상태로 원본을 되돌림 (원본 네임스페이스 객체는 그대로 씀)</summary>
    public void RestoreInto(NamespaceSymbol target)
    {
        target.Members.Clear();
        foreach (var (key, member) in Members)
        {
            if (member is NamespaceSymbol ns && ns.Original is NamespaceSymbol original)
            {
                ns.RestoreInto(original);
                target.Members[key] = original;
            }
            else
                target.Members[key] = member;
        }
    }
}

internal enum VarScope { Global, Local, Param }

internal sealed class VariableSymbol : Symbol
{
    public JType Type = null!;
    public VarScope Scope;
    /// <summary>지역 변수/매개변수가 속한 본문</summary>
    public BodyInfo? Owner;
    /// <summary>람다가 붙잡는 변수</summary>
    public bool Captured;
    /// <summary>for, catch 등 블록마다 새로 선언되는 변수 (함수 맨 위에 따로 선언하지 않음)</summary>
    public bool BlockScoped;
    public bool Const;
    /// <summary>const의 값 (마무리 단계에서 계산)</summary>
    public object? ConstValue;
    public bool ConstReady;
    public BExpr? ConstInit;
    /// <summary>상수의 값이 컬렉션이 될수 있음 (<c>constexpr</c> 변수와 매개변수. <c>const</c>는 값 하나만)</summary>
    public bool Constexpr;
    /// <summary>상수의 값이 컬렉션이면 그 원소들 (마무리 단계에서 계산)</summary>
    public ConstantList? ConstList;
    /// <summary>
    /// 검사 중에 이미 아는 값 (enum의 멤버, constexpr 매개변수): 읽는 자리마다 이 상수를 그대로 적은 것과 같음
    /// (타입을 적지 않은 숫자 상수는 자리마다 타입이 따로 정해짐)
    /// </summary>
    public BLiteral? Inline;
    /// <summary>타입을 적지 않은 constexpr 컬렉션: 읽는 자리마다 리스트나 배열이 됨 (값은 복사본이므로)</summary>
    public bool AnyCollection;
    /// <summary>constexpr 매개변수에 넘긴 상수가 같은 것인지 비교하는 글 (처음 넘길 때 정함)</summary>
    public string? ConstKey;
    public SourcePos Pos;
    public UnitInfo? Unit;
    /// <summary>전역 변수의 저장소 (실행 준비 때 만듦)</summary>
    /// <summary>전역 변수의 자리 (<see cref="ScriptProgram.SlotOf"/>), 아직 안 정했으면 -1</summary>
    public int Slot = -1;
}

/// <summary>스크립트가 선언한 함수</summary>
internal sealed class FunctionSymbol : Symbol
{
    public FuncDecl Decl = null!;
    public NamespaceSymbol Namespace = null!;
    public UnitInfo Unit = null!;
    public bool Constexpr;
    /// <summary>매개변수의 타입 (null이면 타입을 적지 않음)</summary>
    public JType?[] DeclaredParams = null!;
    /// <summary>반환 타입 (null이면 auto)</summary>
    public JType? DeclaredReturn;
    public bool Generic;
    /// <summary>constexpr 매개변수가 있음: 넘긴 상수마다 인스턴스를 만들고, 그 매개변수는 실행할 때 넘기지 않음</summary>
    public bool ConstParams;
    public readonly List<FunctionInstance> Instances = new();
    public string FullName => Owner is not null ? Owner.FullName + "." + Name
        : Namespace.Parent is null ? Name : Namespace.FullName + "." + Name;

    /// <summary>메서드나 생성자가 속한 타입 (첫 매개변수가 this)</summary>
    public TypeSymbol? Owner;
    /// <summary>생성자 (본문이 클래스 본문)</summary>
    public bool IsCtor;
    /// <summary>인터페이스의 메서드 (본문 없음)</summary>
    public bool Abstract;
    /// <summary>클래스 메서드의 가상 함수 자리 (없으면 -1), 인터페이스 메서드는 인터페이스 안의 순서</summary>
    public int Slot = -1;
    /// <summary>다시 정의한 부모의 메서드</summary>
    public FunctionSymbol? Overrides;
    /// <summary>매개변수 타입을 아직 정하지 않음 (import한 타입을 쓸수 있도록 처음 쓸 때 정함)</summary>
    public bool SignaturePending;
    /// <summary>private 메서드 (선언한 타입 안에서만 부름, 가상 함수가 아님)</summary>
    public bool Private;
    /// <summary>프로퍼티나 인덱서의 get/set이면 그 프로퍼티</summary>
    public ScriptPropertySymbol? Property;
    public bool IsSetter;
    /// <summary>타입 본문에 선언한 연산자 오버로드: 그 타입의 private 멤버를 쓸수 있음</summary>
    public TypeSymbol? AccessType;
    /// <summary>제네릭 함수의 타입 매개변수 <c>T Max&lt;T&gt;</c> (없으면 null)</summary>
    public IReadOnlyList<TypeParamDecl>? TypeParams;
    /// <summary>제네릭 타입의 메서드: 타입 매개변수의 값 (닫힌 타입 <c>Box&lt;int&gt;</c>의 T = int)</summary>
    public Dictionary<string , JType>? TypeEnv;
    /// <summary>타입 이름을 찾을 때 쓰는 타입 매개변수의 값 (자기 것, 없으면 속한 타입의 것)</summary>
    public Dictionary<string , JType>? Env => TypeEnv ?? Owner?.TypeEnv ?? AccessType?.TypeEnv;

    /// <summary>오류 메시지에 쓰는 이름 (<c>'Date.Day'의 get</c>, <c>'BitSet'의 인덱서</c>, <c>'Cat.Play'</c>)</summary>
    public string Title => Property is ScriptPropertySymbol p
        ? (p.Indexer ? $"'{p.Owner.Name}'의 인덱서({(IsSetter ? "set" : "get")})" : $"'{p.Owner.Name}.{p.Name}'의 {(IsSetter ? "set" : "get")}")
        : Owner is not null ? $"'{Owner.Name}.{Name}'" : $"'{Name}'";
}

/// <summary>
/// 클래스와 구조체의 프로퍼티 <c>int Day, get { ... }, set { x =&gt; ... }</c>와 인덱서 <c>bool this[], get { i =&gt; ... }</c>.
/// get과 set은 메서드로 만들어서 부름 (Interpret, JIT, AOT, Native JS가 메서드 호출로 실행)
/// </summary>
internal sealed class ScriptPropertySymbol : Symbol
{
    public PropertyDecl Decl = null!;
    /// <summary>선언한 타입</summary>
    public TypeSymbol Owner = null!;
    public JType Type = null!;
    public bool Private;
    public bool Indexer;
    /// <summary>읽는 메서드 (없으면 쓰기 전용). 부모의 것을 물려받았을수 있음</summary>
    public FunctionSymbol? Getter;
    /// <summary>쓰는 메서드 (없으면 읽기 전용). 부모의 것을 물려받았을수 있음</summary>
    public FunctionSymbol? Setter;
    public string Title => Indexer ? $"'{Owner.Name}'의 인덱서" : $"프로퍼티 '{Owner.Name}.{Name}'";
}

/// <summary>스크립트가 선언한 클래스, 구조체, 인터페이스</summary>
internal sealed class TypeSymbol : Symbol
{
    public TypeDecl Decl = null!;
    public TypeDeclKind Kind;
    public NamespaceSymbol Namespace = null!;
    public UnitInfo Unit = null!;
    public UserType Type = null!;
    /// <summary>부모 클래스나 구조체 (base =)</summary>
    public TypeSymbol? Base;
    public BaseStmt? BaseDecl;
    /// <summary>직접 구현하는 인터페이스 (인터페이스는 부모 인터페이스)</summary>
    public readonly List<TypeSymbol> Interfaces = new();
    /// <summary>구현하는 모든 인터페이스 (부모 클래스와 부모 인터페이스 것 포함)</summary>
    public readonly HashSet<TypeSymbol> AllInterfaces = new();
    /// <summary>필드 (부모 것이 앞)</summary>
    public readonly List<FieldSymbol> Fields = new();
    public readonly Dictionary<string , FieldSymbol> FieldMap = new();
    /// <summary>이름으로 찾는 메서드 (부모 것 포함, 다시 정의했으면 자식 것)</summary>
    public readonly Dictionary<string , FunctionSymbol> Methods = new();
    public readonly List<FunctionSymbol> OwnMethods = new();
    /// <summary>이름으로 찾는 프로퍼티 (부모 것 포함, 다시 정의했으면 자식 것)</summary>
    public readonly Dictionary<string , ScriptPropertySymbol> Properties = new();
    /// <summary>인덱서 <c>this[]</c> (부모 것 포함)</summary>
    public ScriptPropertySymbol? Indexer;
    /// <summary>클래스: 가상 함수 자리마다 이 클래스가 쓰는 메서드. 인터페이스: 부모 것을 포함한 모든 메서드</summary>
    public readonly List<FunctionSymbol> Slots = new();
    /// <summary>클래스: 구현하는 인터페이스의 메서드 순서 → 이 클래스의 가상 함수 자리</summary>
    public readonly Dictionary<TypeSymbol , int[]> InterfaceSlots = new();
    public FunctionSymbol? Ctor;
    public bool Resolving, Resolved;
    /// <summary>부모와 멤버를 정함 (검사기가 넣음, 처음 필요할 때 부름)</summary>
    public Action<TypeSymbol>? Resolve;
    /// <summary>실행 엔진이 쓰는 타입 정보 (Interpret, JIT)</summary>
    public Execution.ScriptClass? Runtime;
    public int Index;
    /// <summary>제네릭 타입 <c>class Box&lt;T&gt;</c>의 타입 매개변수 (틀은 실행 엔진에 넘기지 않고, 타입 인자마다 닫힌 타입을 만듦)</summary>
    public IReadOnlyList<TypeParamDecl>? TypeParams;
    /// <summary>닫힌 타입 <c>Box&lt;int&gt;</c>이면 그 틀</summary>
    public TypeSymbol? Template;
    /// <summary>닫힌 타입의 타입 인자</summary>
    public JType[]? TypeArgs;
    /// <summary>닫힌 타입의 타입 매개변수 이름 → 타입 인자</summary>
    public Dictionary<string , JType>? TypeEnv;
    /// <summary>틀: 타입 인자마다 만든 닫힌 타입</summary>
    public Dictionary<string , TypeSymbol>? Closed;
    /// <summary>인터페이스 구현 확인을 마침</summary>
    public bool Finished;
    /// <summary>라이브러리(Contains, Sort, HashSet 등)가 쓰는 연산자: 이 타입끼리의 <c>==</c>와 <c>&lt;</c> (선언하지 않았으면 null)</summary>
    public FunctionInstance? Equality, Less;
    /// <summary>인자 없는 <c>int GetHashCode</c>와 <c>string ToString</c> (부모 것 포함, 없으면 null)</summary>
    public FunctionInstance? Hash, Text;
    public bool IsTemplate => TypeParams is not null;
    public string FullName => Namespace.Parent is null ? Name : Namespace.FullName + "." + Name;
    public bool IsStruct => Kind == TypeDeclKind.Struct;
    public bool IsClass => Kind == TypeDeclKind.Class;
    public bool IsInterface => Kind == TypeDeclKind.Interface;

    /// <summary>이 타입이 <paramref name="other"/>이거나 그 자식(구현)인지</summary>
    public bool IsA(TypeSymbol other)
    {
        if (other == this)
            return true;
        if (!Resolved)
            Resolve?.Invoke(this);
        if (other.IsInterface)
            return AllInterfaces.Contains(other);
        for (var b = Base ; b is not null ; b = b.Base)
            if (b == other)
                return true;
        return false;
    }

    public override string ToString() => FullName;
}

/// <summary>클래스와 구조체의 필드</summary>
internal sealed class FieldSymbol : Symbol
{
    public JType Type = null!;
    /// <summary>객체의 필드 배열에서의 자리 (부모 필드가 앞)</summary>
    public int Index;
    public TypeSymbol Owner = null!;
    public SourcePos Pos;
    /// <summary>필드를 만든 문장 (타입을 적은 선언이면 그 위치)</summary>
    public Stmt? Decl;
    /// <summary>private 필드 (선언한 타입 안에서만 씀)</summary>
    public bool Private;
}

/// <summary>함수를 인자 타입마다 따로 만든 것 (타입을 모두 적은 함수는 하나)</summary>
internal sealed class FunctionInstance
{
    public FunctionSymbol Symbol = null!;
    /// <summary>실행할 때 넘기는 매개변수의 타입 (메서드는 this가 처음, constexpr 매개변수는 빠짐)</summary>
    public JType[] ParamTypes = null!;
    JType[]? allParamTypes;
    /// <summary>constexpr 매개변수까지 모두 있는 타입 (constexpr 매개변수가 없으면 <see cref="ParamTypes"/>와 같음)</summary>
    public JType[] AllParamTypes { get => allParamTypes ?? ParamTypes; set => allParamTypes = value; }
    /// <summary>constexpr 매개변수의 상수 (선언한 매개변수마다 하나, 그 밖의 매개변수는 null). constexpr 매개변수가 없으면 null</summary>
    public ConstArg?[]? ConstArgs;
    public JType ReturnType = null!;
    public BodyInfo Body = null!;
    public BBlock Block = null!;
    public List<VariableSymbol> Params = new();
    public bool Checking;
    public bool Checked;
    public int Index;
    /// <summary>제네릭 함수의 타입 인자 (그 밖에는 null)</summary>
    public JType[]? TypeArgs;
    /// <summary>본문을 검사할 때 쓰는 타입 매개변수의 값 (속한 타입의 것 포함)</summary>
    public Dictionary<string , JType>? TypeEnv;
    public FuncType FuncType => new(ParamTypes , ReturnType);
    FunctionSummary? summary;
    /// <summary>본문의 효과 (마무리가 끝난 뒤에 부름)</summary>
    internal FunctionSummary Summary
    {
        get
        {
            if (summary is null)
            {
                // 자기를 다시 부르는 함수: 계산하는 동안은 보통 함수로 봄 (호출이 있는 함수는 어차피 그러함)
                summary = FunctionSummary.Any;
                summary = new FunctionSummary(Block);
            }
            return summary.Value;
        }
    }
    internal bool CopiesElided;
    /// <summary>함수 값으로 불릴 때 받는 쪽에서 복사할 구조체 매개변수 (<see cref="CopyElision.ProtectValues"/>가 정함, 없으면 null)</summary>
    internal bool[]? CopyParams;
    // 실행 엔진이 쓰는 값
    public object? InterpretCode;
    public object? JitBox;
    public override string ToString() => $"{Symbol.FullName}{(TypeArgs is null ? "" : "<" + string.Join(", " , TypeArgs.Select(a => a.Find().Show())) + ">")}({string.Join(", " , ParamTypes.Select(p => p.Find().Show()))})";
}

/// <summary>constexpr 매개변수에 넘긴 상수</summary>
internal sealed class ConstArg
{
    /// <summary>같은 상수인지 비교하는 글 (같으면 인스턴스를 같이 씀)</summary>
    public string Key = "";
    /// <summary>본문에서 매개변수의 이름이 가리키는 상수 (부르는 쪽의 상수를 그대로 넘겼으면 그 상수)</summary>
    public VariableSymbol Symbol = null!;
}

/// <summary>.NET으로 만든 함수의 오버로드 하나 (라이브러리 또는 호스트)</summary>
internal sealed class LibraryOverload
{
    public MethodInfo Method = null!;
    /// <summary>호스트가 넘긴 델리게이트 (null이면 정적 메서드)</summary>
    public Delegate? Target;
    /// <summary>첫 매개변수가 실행 문맥(ExecContext)</summary>
    public bool NeedsContext;
    /// <summary>같은 인자면 같은 결과이고 밖에 영향이 없음 (상수 미리 계산, constexpr에서 쓸수 있음)</summary>
    public bool Pure;
    /// <summary>인자를 object?[]로 받는 호스트 함수 (인자 개수와 타입 검사 없음)</summary>
    public bool Variadic;
    public bool Host;
    /// <summary>(실행 문맥 다음) 매개변수가 첫 타입 인자의 모양(TypeShape): 마무리 단계가 넣음</summary>
    public bool Shape;
    /// <summary>스크립트가 넣는 매개변수 (실행 문맥과 타입 모양은 뺌)</summary>
    public ParameterInfo[] Parameters => AllParameters(Method).Skip(Hidden).ToArray();
    /// <summary>호스트 클래스의 인스턴스 메서드 (<see cref="Library.JyunoMemberAttribute"/>): 받는 객체가 첫 매개변수</summary>
    public bool Instance => Target is null && !Method.IsStatic;
    /// <summary>받는 객체와 숨은 매개변수까지 (<paramref name="m"/>: <see cref="Method"/>이거나 그 타입 인자를 정한 것)</summary>
    public ParameterInfo[] AllParameters(MethodInfo m) => Instance ? m.GetParameters().Prepend(new Library.ReceiverParameter(m)).ToArray() : m.GetParameters();
    public int Hidden => (NeedsContext ? 1 : 0) + (Shape ? 1 : 0);
    /// <summary>꼭 넣어야 하는 인자의 개수 (끝에 이어진, C#의 기본값이 있는 매개변수는 뺄수 있음)</summary>
    public int Required
    {
        get
        {
            var ps = Parameters;
            int n = ps.Length;
            while (n > 0 && optional(ps[n - 1]))
                n--;
            return n;
        }
    }
    /// <summary>인자를 이만큼 넣을수 있는지</summary>
    public bool Accepts(int count) => count == Parameters.Length || count < Parameters.Length && count >= Required;

    // 스크립트의 상수로 쓸수 있는 기본값만 (숫자, char, bool, string, null이나 타입의 처음 값)
    static bool optional(ParameterInfo p) => p.IsOptional && p.HasDefaultValue && !p.ParameterType.IsGenericParameter && p.DefaultValue is null or bool or char or string or decimal
        or sbyte or byte or short or ushort or int or uint or long or ulong or float or double;
}

internal sealed class LibraryFunctionSymbol : Symbol
{
    public string FullName = "";
    public readonly List<LibraryOverload> Overloads = new();
}

internal sealed class PropertySymbol : Symbol
{
    public string FullName = "";
    public JType Type = null!;
    /// <summary>상수 (Math.PI 등)</summary>
    public bool IsConstant;
    public object? Constant;
    /// <summary>
    /// 라이브러리 클래스의 정적 필드나 프로퍼티. 읽기/쓰기 함수는 Interpret, JIT가 처음 쓸 때 만듦
    /// (AOT로 만든 코드는 <see cref="Aot.NativeProgram.Getter{T}"/>가 타입을 알고 바로 만들어서 실행 중 제네릭 생성이 없음)
    /// </summary>
    public System.Reflection.MemberInfo? Member;
    Delegate? getter, setter;
    /// <summary>호스트가 준 읽기 함수 Func&lt;T&gt;</summary>
    public Delegate? Getter
    {
        get => getter ??= Member is null ? null : Library.LibraryLoader.MakeGetter(this);
        set => getter = value;
    }
    /// <summary>호스트가 준 쓰기 함수 Action&lt;T&gt; (없으면 읽기 전용)</summary>
    public Delegate? Setter
    {
        get => setter ??= Member is null ? null : Library.LibraryLoader.MakeSetter(this);
        set => setter = value;
    }
    /// <summary>호스트가 직접 준 읽기/쓰기 함수 (<see cref="Member"/>로 만들지 않음: AOT 실행 파일이 쓰므로 실행 중 제네릭 생성 코드에 닿지 않음)</summary>
    internal Delegate? GivenGetter => getter;
    internal Delegate? GivenSetter => setter;
}

/// <summary>함수, 람다, 파일 최상위의 본문</summary>
internal sealed class BodyInfo
{
    public BodyInfo? Parent;
    public FunctionInstance? Function;
    public bool IsLambda;
    public bool IsTopLevel;
    public bool Constexpr;
    public JType Return = null!;
    public readonly List<VariableSymbol> Locals = new();
    /// <summary>바깥 본문에서 붙잡은 변수 (람다)</summary>
    public readonly List<VariableSymbol> Captures = new();
    public UnitInfo Unit = null!;
    public int SlotCount;
    public string Name = "";
}

/// <summary>파일 하나 (import한 파일 포함)</summary>
internal sealed class UnitInfo
{
    public string? File;
    public CompilationUnit Syntax = null!;
    /// <summary>구문 분석에 쓴 타입의 이름 (이 파일이 선언한 것과, 네임스페이스 안의 것은 import한 것까지)</summary>
    internal Syntax.DeclaredTypes Types = new();
    /// <summary>이 파일에서 보이는 최상위 이름 (자기 전역 변수와 함수, import로 받은 이름)</summary>
    public readonly Dictionary<string , Symbol> Root = new();
    /// <summary>이 파일이 선언한 최상위 이름 (import하는 쪽에 넘겨줌)</summary>
    public readonly Dictionary<string , Symbol> Exports = new();
    public readonly List<NamespaceSymbol> Usings = new();
    /// <summary>아직 없는 네임스페이스의 using (같은 파일의 뒤쪽이나 import한 파일이 선언하면 그때 연결)</summary>
    public readonly List<(IReadOnlyList<string> name, SourcePos pos)> PendingUsings = new();
    public readonly List<VariableSymbol> Globals = new();
    /// <summary>최상위의 블록(if, for 등) 안에서 선언한 지역 변수의 이름과 자리 (블록 밖에서 쓰면 알려줌)</summary>
    internal readonly Dictionary<string , SourcePos> BlockLocals = new();
    public BodyInfo TopLevel = null!;
    public BBlock Block = null!;
    public bool Checking, Checked;
    internal bool CopiesElided;
    public int Index;
    /// <summary>실행 위치 하나로 파일과 줄을 함께 나타내려고 파일마다 겹치지 않게 준 범위의 시작 (위치 = Base + 줄)</summary>
    public int Base;
    /// <summary>REPL에서 줄마다 만드는 조각 (이전 조각의 이름이 보임)</summary>
    public UnitInfo? Previous;
    public override string ToString() => File ?? "(코드)";
}
