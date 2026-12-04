using System.Reflection;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

public abstract class Symbol
{
    public string Name = "";
}

public sealed class NamespaceSymbol : Symbol
{
    public NamespaceSymbol? Parent;
    public readonly Dictionary<string , Symbol> Members = new();
    /// <summary>스크립트가 멤버를 더할수 없음 (Jyuno)</summary>
    public bool Reserved;
    public string FullName => Parent is null || Parent.Parent is null && Parent.Name == "" ? Name : Parent.FullName + "." + Name;

    /// <summary>복사본이면 원본</summary>
    public NamespaceSymbol? Original;

    public NamespaceSymbol Clone(NamespaceSymbol? parent)
    {
        var copy = new NamespaceSymbol { Name = Name , Parent = parent , Reserved = Reserved , Original = this };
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

public enum VarScope { Global, Local, Param }

public sealed class VariableSymbol : Symbol
{
    public JType Type = null!;
    public VarScope Scope;
    /// <summary>지역 변수/매개변수가 속한 본문</summary>
    public BodyInfo? Owner;
    /// <summary>람다가 붙잡는 변수</summary>
    public bool Captured;
    public bool Const;
    /// <summary>const의 값 (마무리 단계에서 계산)</summary>
    public object? ConstValue;
    public bool ConstReady;
    public BExpr? ConstInit;
    public SourcePos Pos;
    public UnitInfo? Unit;
    /// <summary>전역 변수의 저장소 (실행 준비 때 만듦)</summary>
    public Execution.Cell? Cell;
    /// <summary>실행 엔진이 쓰는 자리 번호</summary>
    public int Slot = -1;
}

/// <summary>스크립트가 선언한 함수</summary>
public sealed class FunctionSymbol : Symbol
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
    public readonly List<FunctionInstance> Instances = new();
    public string FullName => Namespace.Parent is null ? Name : Namespace.FullName + "." + Name;
}

/// <summary>함수를 인자 타입마다 따로 만든 것 (타입을 모두 적은 함수는 하나)</summary>
public sealed class FunctionInstance
{
    public FunctionSymbol Symbol = null!;
    public JType[] ParamTypes = null!;
    public JType ReturnType = null!;
    public BodyInfo Body = null!;
    public BBlock Block = null!;
    public List<VariableSymbol> Params = new();
    public bool Checking;
    public bool Checked;
    public int Index;
    public FuncType FuncType => new(ParamTypes , ReturnType);
    // 실행 엔진이 쓰는 값
    public object? InterpretCode;
    public object? JitBox;
    public override string ToString() => $"{Symbol.FullName}({string.Join(", " , ParamTypes.Select(p => p.Find().Show()))})";
}

/// <summary>.NET으로 만든 함수의 오버로드 하나 (라이브러리 또는 호스트)</summary>
public sealed class LibraryOverload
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
    public ParameterInfo[] Parameters => NeedsContext ? Method.GetParameters().Skip(1).ToArray() : Method.GetParameters();
}

public sealed class LibraryFunctionSymbol : Symbol
{
    public string FullName = "";
    public readonly List<LibraryOverload> Overloads = new();
}

public sealed class PropertySymbol : Symbol
{
    public string FullName = "";
    public JType Type = null!;
    /// <summary>상수 (Math.PI 등)</summary>
    public bool IsConstant;
    public object? Constant;
    /// <summary>호스트가 준 읽기 함수 Func&lt;T&gt;</summary>
    public Delegate? Getter;
    /// <summary>호스트가 준 쓰기 함수 Action&lt;T&gt; (없으면 읽기 전용)</summary>
    public Delegate? Setter;
}

/// <summary>함수, 람다, 파일 최상위의 본문</summary>
public sealed class BodyInfo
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
public sealed class UnitInfo
{
    public string? File;
    public CompilationUnit Syntax = null!;
    /// <summary>이 파일에서 보이는 최상위 이름 (자기 전역 변수와 함수, import로 받은 이름)</summary>
    public readonly Dictionary<string , Symbol> Root = new();
    /// <summary>이 파일이 선언한 최상위 이름 (import하는 쪽에 넘겨줌)</summary>
    public readonly Dictionary<string , Symbol> Exports = new();
    public readonly List<NamespaceSymbol> Usings = new();
    /// <summary>아직 없는 네임스페이스의 using (같은 파일의 뒤쪽이나 import한 파일이 선언하면 그때 연결)</summary>
    public readonly List<(IReadOnlyList<string> name, Syntax.SourcePos pos)> PendingUsings = new();
    public readonly List<VariableSymbol> Globals = new();
    public BodyInfo TopLevel = null!;
    public BBlock Block = null!;
    public bool Checking, Checked;
    public int Index;
    /// <summary>REPL에서 줄마다 만드는 조각 (이전 조각의 이름이 보임)</summary>
    public UnitInfo? Previous;
    public override string ToString() => File ?? "(코드)";
}
