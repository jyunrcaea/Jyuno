using System.Collections.Concurrent;
using System.Reflection;
using Jyuno.Semantics;

namespace Jyuno.Library;

/// <summary>
/// 값의 타입에 묶인 것들: 멤버 호출(<see cref="JyunoExtendsAttribute"/>), 스크립트에서 쓰는 타입 이름(<see cref="JyunoTypeAttribute"/>),
/// 연산자, 인덱서, for. 열쇠는 <see cref="LibraryLoader.ExtensionKey"/> (제네릭은 정의, 배열은 Array)
/// </summary>
sealed class TypeRegistry
{
    /// <summary>멤버 호출: 값의 타입 → 함수를 찾을 네임스페이스</summary>
    public readonly Dictionary<Type , List<string>> Extensions = new();
    /// <summary>스크립트의 타입 이름 → .NET 타입 (제네릭은 정의)</summary>
    public readonly Dictionary<string , Type> Names = new();
    /// <summary>이름을 넣은 타입 (공개 인스턴스 프로퍼티를 읽을수 있음)</summary>
    public readonly HashSet<Type> Visible = new();
    /// <summary>(피연산자 타입, 연산자) → 연산자 함수. 단항은 "-x"처럼</summary>
    public readonly Dictionary<(Type, string) , LibraryFunctionSymbol> Operators = new();
    public readonly Dictionary<Type , LibraryFunctionSymbol> Getters = new(), Setters = new(), ForEach = new();

    /// <summary>스크립트에 보이는 이름 (오류 메시지용, 프로세스 전체)</summary>
    public static readonly ConcurrentDictionary<Type , string> DisplayNames = new() { [typeof(ValueTuple<,,>)] = "Tuple" };

    static readonly Dictionary<string , string> clrOperators = new() {
        ["op_Addition"] = "+", ["op_Subtraction"] = "-", ["op_Multiply"] = "*", ["op_Division"] = "/", ["op_Modulus"] = "%",
        ["op_BitwiseAnd"] = "&", ["op_BitwiseOr"] = "|", ["op_ExclusiveOr"] = "^", ["op_LeftShift"] = "<<", ["op_RightShift"] = ">>",
        ["op_LessThan"] = "<", ["op_GreaterThan"] = ">", ["op_LessThanOrEqual"] = "<=", ["op_GreaterThanOrEqual"] = ">=",
        ["op_Equality"] = "==", ["op_Inequality"] = "!=",
        ["op_UnaryNegation"] = "-x", ["op_UnaryPlus"] = "+x", ["op_OnesComplement"] = "~x",
    };

    /// <summary>.NET 연산자 메서드의 연산자 (아니면 null)</summary>
    public static string? ClrOperator(MethodInfo m) => m.IsSpecialName && clrOperators.TryGetValue(m.Name , out var op) ? op : null;

    public void AddName(string name , [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods)] Type type , bool host)
    {
        if (!validName(name))
            throw new ArgumentException($"'{name}'은(는) 타입 이름으로 쓸수 없습니다.");
        if (PrimType.FromName(name) is not null || name is "List" or "Func" or "Action" or "Error")
            throw new ArgumentException($"'{name}'은(는) Jyuno의 타입 이름입니다.");
        var key = LibraryLoader.ExtensionKey(type);
        Names[name] = key;
        Visible.Add(key);
        DisplayNames[key] = name;
        // 호스트 타입의 .NET 연산자 메서드
        if (host)
            foreach (var m in staticMethods(type))
                if (ClrOperator(m) is string op && m.GetParameters().Length == (op.EndsWith("x") ? 1 : 2))
                    AddOperator(op , m.GetParameters()[0].ParameterType , new LibraryOverload { Method = m , Host = true , Pure = false } , key.Name);
    }

    // 제네릭 타입은 정의의 메서드 (매개변수의 표시가 정의에도 같은 멤버를 남김)
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming" , "IL2075" , Justification = "닫힌 제네릭 타입에 붙인 DynamicallyAccessedMembers는 그 정의의 멤버도 보존함")]
    static MethodInfo[] staticMethods([System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods)] Type type) =>
        (type.IsGenericType ? type.GetGenericTypeDefinition() : type).GetMethods(BindingFlags.Public | BindingFlags.Static);

    public void AddOperator(string op , Type operand , LibraryOverload overload , string owner)
    {
        var key = (LibraryLoader.ExtensionKey(operand), op);
        if (!Operators.TryGetValue(key , out var sym))
            Operators[key] = sym = new LibraryFunctionSymbol { Name = op , FullName = $"{owner}.operator {op}" };
        sym.Overloads.RemoveAll(o => o.Method == overload.Method);
        sym.Overloads.Add(overload);
    }

    public static void AddTo(Dictionary<Type , LibraryFunctionSymbol> table , Type receiver , LibraryOverload overload , string fullName)
    {
        var key = LibraryLoader.ExtensionKey(receiver);
        if (!table.TryGetValue(key , out var sym))
            table[key] = sym = new LibraryFunctionSymbol { Name = fullName , FullName = fullName };
        sym.Overloads.RemoveAll(o => o.Method == overload.Method);
        sym.Overloads.Add(overload);
    }

    static bool validName(string s) => s.Length > 0 && (char.IsLetter(s[0]) || s[0] == '_') && s.All(c => char.IsLetterOrDigit(c) || c == '_');
}
