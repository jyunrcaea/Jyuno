using System.Numerics;

namespace Jyuno.Semantics;

/// <summary>
/// Jyuno의 타입. 추론이 끝나면 모두 .NET 타입(<see cref="Clr"/>) 하나에 대응합니다.
/// 추론 중에는 아직 정해지지 않은 <see cref="TypeVar"/>가 섞여 있을수 있습니다.
/// </summary>
internal abstract class JType
{
    /// <summary>타입 변수를 따라가서 지금 정해진 타입 (변수가 아직 미정이면 그 변수)</summary>
    public virtual JType Find() => this;
    /// <summary>추론이 끝난 뒤의 .NET 타입</summary>
    public abstract Type Clr { get; }
    public abstract string Show();
    public override string ToString() => Find().Show();
}

internal enum Prim
{
    SByte, Byte, Short, UShort, Int, UInt, Long, ULong, Float, Double, Decimal, Char, Bool, String, Object, Void,
    /// <summary>크기 제한 없는 정수 (.NET의 BigInteger)</summary>
    BigInt
}

internal sealed class PrimType : JType
{
    PrimType(Prim kind , Type clr , string name)
    {
        Kind = kind;
        clrType = clr;
        Name = name;
    }
    public Prim Kind { get; }
    public string Name { get; }
    readonly Type clrType;
    public override Type Clr => clrType;
    public override string Show() => Name;

    public static readonly PrimType SByte = new(Prim.SByte , typeof(sbyte) , "sbyte");
    public static readonly PrimType Byte = new(Prim.Byte , typeof(byte) , "byte");
    public static readonly PrimType Short = new(Prim.Short , typeof(short) , "short");
    public static readonly PrimType UShort = new(Prim.UShort , typeof(ushort) , "ushort");
    public static readonly PrimType Int = new(Prim.Int , typeof(int) , "int");
    public static readonly PrimType UInt = new(Prim.UInt , typeof(uint) , "uint");
    public static readonly PrimType Long = new(Prim.Long , typeof(long) , "long");
    public static readonly PrimType ULong = new(Prim.ULong , typeof(ulong) , "ulong");
    public static readonly PrimType Float = new(Prim.Float , typeof(float) , "float");
    public static readonly PrimType Double = new(Prim.Double , typeof(double) , "double");
    public static readonly PrimType Decimal = new(Prim.Decimal , typeof(decimal) , "decimal");
    public static readonly PrimType Char = new(Prim.Char , typeof(char) , "char");
    public static readonly PrimType Bool = new(Prim.Bool , typeof(bool) , "bool");
    public static readonly PrimType String = new(Prim.String , typeof(string) , "string");
    public static readonly PrimType Object = new(Prim.Object , typeof(object) , "object");
    public static readonly PrimType Void = new(Prim.Void , typeof(void) , "void");
    public static readonly PrimType BigInt = new(Prim.BigInt , typeof(BigInteger) , "bigint");

    public static PrimType? FromName(string name) => name switch {
        "sbyte" => SByte, "byte" => Byte, "short" => Short, "ushort" => UShort,
        "int" => Int, "uint" => UInt, "long" => Long, "ulong" => ULong,
        "float" => Float, "double" => Double, "decimal" => Decimal,
        "char" => Char, "bool" => Bool, "string" => String, "object" => Object, "void" => Void, "bigint" => BigInt,
        _ => null
    };

    public bool IsIntegral => Kind <= Prim.ULong;
    public bool IsFloating => Kind is Prim.Float or Prim.Double or Prim.Decimal;
    public bool IsNumeric => Kind <= Prim.Decimal || Kind == Prim.BigInt;
    /// <summary>bigint (정수지만 인덱스, repeat 횟수, 정수 제네릭 매개변수에는 쓰지 않음)</summary>
    public bool IsBigInt => Kind == Prim.BigInt;
    public bool IsValueType => Kind is not (Prim.String or Prim.Object or Prim.Void);
}

/// <summary>null 가능 타입 <c>T?</c>. 값 타입이면 <see cref="Nullable{T}"/>, 참조 타입이면 .NET에서는 그 타입 그대로입니다.</summary>
internal sealed class NullableType : JType
{
    public NullableType(JType inner) => Inner = inner;
    public JType Inner { get; }
    public override Type Clr
    {
        get
        {
            var inner = Inner.Find().Clr;
            return inner.IsValueType ? typeof(Nullable<>).MakeGenericType(inner) : inner;
        }
    }
    public override string Show() => Inner.Find().Show() + "?";
}

internal sealed class ListType : JType
{
    public ListType(JType element) => Element = element;
    public JType Element { get; }
    public override Type Clr => typeof(List<>).MakeGenericType(Element.Find().Clr);
    public override string Show() => $"List<{Element.Find().Show()}>";
}

internal sealed class ArrayType : JType
{
    public ArrayType(JType element) => Element = element;
    public JType Element { get; }
    public override Type Clr => Element.Find().Clr.MakeArrayType();
    public override string Show() => Element.Find().Show() + "[]";
}

/// <summary>함수 값의 타입. .NET의 <c>Func&lt;...&gt;</c> 또는 (반환이 void면) <c>Action&lt;...&gt;</c></summary>
internal sealed class FuncType : JType
{
    public FuncType(IReadOnlyList<JType> parameters , JType ret)
    {
        Params = parameters;
        Return = ret;
    }
    public IReadOnlyList<JType> Params { get; }
    public JType Return { get; }
    public override Type Clr
    {
        get
        {
            var ps = Params.Select(p => p.Find().Clr).ToList();
            var ret = Return.Find();
            if (ret is PrimType { Kind: Prim.Void })
                return ps.Count == 0 ? typeof(Action) : DelegateTypes.Action(ps.Count).MakeGenericType(ps.ToArray());
            ps.Add(ret.Clr);
            return DelegateTypes.Func(ps.Count - 1).MakeGenericType(ps.ToArray());
        }
    }
    public override string Show()
    {
        var ret = Return.Find();
        var ps = string.Join(", " , Params.Select(p => p.Find().Show()));
        return ret is PrimType { Kind: Prim.Void }
            ? (Params.Count == 0 ? "Action" : $"Action<{ps}>")
            : $"Func<{(Params.Count == 0 ? "" : ps + ", ")}{ret.Show()}>";
    }
}

/// <summary>catch의 변수가 갖는 오류 값의 타입 (<see cref="JyunoError"/>)</summary>
internal sealed class ErrorType : JType
{
    public static readonly ErrorType Instance = new();
    public override Type Clr => typeof(JyunoError);
    public override string Show() => "Error";
}

/// <summary>
/// 스크립트가 선언한 클래스, 구조체, 인터페이스. .NET에서는 모두 <see cref="ScriptObject"/>입니다.
/// (구조체는 넣을 때마다 복사해서 값처럼 다룸)
/// </summary>
internal sealed class UserType : JType
{
    public UserType(TypeSymbol symbol) => Symbol = symbol;
    public TypeSymbol Symbol { get; }
    public override Type Clr => typeof(ScriptObject);
    public override string Show() => Symbol.FullName;
}

/// <summary>
/// 라이브러리나 호스트의 그 밖의 .NET 타입. 제네릭이면 <see cref="Definition"/>과 타입 인자 <see cref="Args"/>
/// (Dictionary&lt;string, int&gt; 처럼 안에 아직 정해지지 않은 변수가 있을수 있음)
/// </summary>
internal sealed class ClrType : JType
{
    public ClrType(Type type)
    {
        if (type.IsGenericType && !type.IsGenericTypeDefinition)
        {
            Definition = type.GetGenericTypeDefinition();
            Args = type.GetGenericArguments().Select(a => Unifier.FromClr(a , null)).ToArray();
        }
        else
        {
            Definition = type;
            Args = Array.Empty<JType>();
        }
    }
    public ClrType(Type definition , IReadOnlyList<JType> args)
    {
        Definition = definition;
        Args = args;
    }
    /// <summary>제네릭이면 정의 (Dictionary&lt;,&gt;), 아니면 그 타입</summary>
    public Type Definition { get; }
    public IReadOnlyList<JType> Args { get; }
    /// <summary>타입 인자가 모두 정해짐</summary>
    public bool Closed => Args.All(a => a.Find() is not TypeVar);
    /// <summary>정해진 .NET 타입</summary>
    public Type Type => Clr;
    public override Type Clr => Args.Count == 0 ? Definition : Definition.MakeGenericType(Args.Select(a => a.Find().Clr).ToArray());
    public override string Show()
    {
        var name = Library.TypeRegistry.DisplayNames.TryGetValue(Definition , out var n) ? n : stripArity(Definition.Name);
        return Args.Count == 0 ? name : $"{name}<{string.Join(", " , Args.Select(a => a.Find().Show()))}>";
    }
    static string stripArity(string name)
    {
        int i = name.IndexOf('`');
        return i < 0 ? name : name.Substring(0 , i);
    }
}

/// <summary>타입 변수가 받을수 있는 값의 종류</summary>
internal enum VarKind
{
    /// <summary>아무 타입</summary>
    Any,
    /// <summary>숫자 연산에 쓰인 값 (정해지지 않으면 long)</summary>
    Numeric,
    /// <summary>접미사 없는 정수 상수 (정수, 실수, decimal 타입 모두 됨, 기본 long)</summary>
    IntLit,
    /// <summary>접미사 없는 실수 상수 (float, double, decimal, 기본 double)</summary>
    RealLit,
    /// <summary>정수 타입만 (repeat 횟수, 인덱스, 정수 제네릭 매개변수, 기본 long)</summary>
    Integral,
    /// <summary>컬렉션 식 <c>[1, 2]</c>: 리스트나 배열 (<see cref="TypeVar.Element"/>가 원소, 정해주는 곳이 없으면 배열)</summary>
    Collection,
}

/// <summary>
/// 아직 정해지지 않은 타입. 처음 "타입을 정해주는 곳"에서 다른 타입과 합쳐지고(unify), 끝까지 정해지지 않으면 기본 타입이 됩니다.
/// </summary>
internal sealed class TypeVar : JType
{
    static int counter;
    public TypeVar(VarKind kind = VarKind.Any) => Kind = kind;
    public int Id { get; } = Interlocked.Increment(ref counter);
    public JType? Bound;
    public VarKind Kind;
    /// <summary>null이 들어온 적이 있음 (정해지면 T?)</summary>
    public bool Nullable;
    /// <summary>이 변수에 들어온 정수 상수의 범위 (타입이 정해질 때 들어가는지 검사)</summary>
    public BigInteger? Min, Max;
    /// <summary>타입이 함수 타입으로 정해질 때 할 일 (auto 함수의 함수 값 등)</summary>
    public List<Action<FuncType>>? OnFunc;
    /// <summary><see cref="VarKind.Collection"/>의 원소 타입</summary>
    public JType? Element;

    public override JType Find()
    {
        if (Bound is null)
            return this;
        var found = Bound.Find();
        if (found != Bound)
            Bound = found;
        return found;
    }
    public override Type Clr
    {
        get
        {
            var found = Find();
            if (found is TypeVar)
                throw new InvalidOperationException("타입이 정해지지 않았습니다.");
            return found.Clr;
        }
    }
    public override string Show() => Kind switch {
        VarKind.IntLit => "(정수 상수)",
        VarKind.RealLit => "(실수 상수)",
        VarKind.Numeric => "(숫자)",
        VarKind.Collection => $"[{Element?.Find().Show()}]",
        _ => "(미정)"
    };
}

static class DelegateTypes
{
    static readonly Type[] funcs = {
        typeof(Func<>), typeof(Func<,>), typeof(Func<,,>), typeof(Func<,,,>), typeof(Func<,,,,>), typeof(Func<,,,,,>),
        typeof(Func<,,,,,,>), typeof(Func<,,,,,,,>), typeof(Func<,,,,,,,,>), typeof(Func<,,,,,,,,,>), typeof(Func<,,,,,,,,,,>),
        typeof(Func<,,,,,,,,,,,>), typeof(Func<,,,,,,,,,,,,>), typeof(Func<,,,,,,,,,,,,,>), typeof(Func<,,,,,,,,,,,,,,>),
        typeof(Func<,,,,,,,,,,,,,,,>), typeof(Func<,,,,,,,,,,,,,,,,>),
    };
    static readonly Type[] actions = {
        typeof(Action), typeof(Action<>), typeof(Action<,>), typeof(Action<,,>), typeof(Action<,,,>), typeof(Action<,,,,>),
        typeof(Action<,,,,,>), typeof(Action<,,,,,,>), typeof(Action<,,,,,,,>), typeof(Action<,,,,,,,,>), typeof(Action<,,,,,,,,,>),
        typeof(Action<,,,,,,,,,,>), typeof(Action<,,,,,,,,,,,>), typeof(Action<,,,,,,,,,,,,>), typeof(Action<,,,,,,,,,,,,,>),
        typeof(Action<,,,,,,,,,,,,,,>), typeof(Action<,,,,,,,,,,,,,,,>),
    };
    public const int MaxParams = 16;
    public static Type Func(int parameters) => funcs[parameters];
    public static Type Action(int parameters) => actions[parameters];

    public static bool IsFunc(Type t) => t.IsGenericType && Array.IndexOf(funcs , t.GetGenericTypeDefinition()) >= 0;
    public static bool IsAction(Type t) => t == typeof(Action) || (t.IsGenericType && Array.IndexOf(actions , t.GetGenericTypeDefinition()) >= 0);
}
