using System.Diagnostics.CodeAnalysis;
using System.Collections;
using System.Text;

namespace Jyuno.Execution;

/// <summary>
/// 스크립트가 선언한 클래스, 구조체, 인터페이스의 실행 정보 (이름, 필드, 가상 함수 표).
/// AOT로 만든 C# 코드가 직접 만들어 쓰므로 public입니다.
/// </summary>
[Experimental("JYUNO002")]
public sealed class ScriptClass
{
    /// <param name="kind">0: 클래스, 1: 구조체, 2: 인터페이스</param>
    /// <param name="defaults">필드마다 처음 값을 만드는 함수 (부모 필드 포함)</param>
    /// <param name="interfaces">구현하는 모든 인터페이스 (부모 것 포함)</param>
    public ScriptClass(string name , int kind , ScriptClass? baseClass , string[] fieldNames , Func<object?>[] defaults , ScriptClass[] interfaces)
    {
        Name = name;
        IsStruct = kind == 1;
        IsInterface = kind == 2;
        Base = baseClass;
        FieldNames = fieldNames;
        Defaults = defaults;
        Interfaces = interfaces;
    }

    /// <summary>AOT로 만든 코드: 필드를 타입대로 담는 클래스(<see cref="ScriptObject"/>의 자식)를 만드는 함수를 넘김</summary>
    public ScriptClass(string name , int kind , ScriptClass? baseClass , string[] fieldNames , Func<ScriptObject>? create , ScriptClass[] interfaces)
        : this(name , kind , baseClass , fieldNames , Array.Empty<Func<object?>>() , interfaces) => this.create = create;

    Func<ScriptObject>? create;

    /// <summary>JIT: 필드를 타입대로 담는 .NET 클래스 (<see cref="Jit.ObjectLayout"/>)</summary>
    internal object? Layout;

    /// <summary>JIT: 필드를 타입대로 담는 클래스의 객체를 만듦</summary>
    internal void SetLayout(object layout , ScriptObject prototype)
    {
        Layout = layout;
        create = () => {
            var o = prototype.Empty(this);
            for (int i = 0 ; i < Defaults.Length ; i++)
                if (Defaults[i]() is object v)
                    o.SetField(i , v);
            return o;
        };
    }

    /// <summary>인터페이스: 메서드마다 준 번호의 시작 (클래스의 <see cref="InterfaceTable"/>에서의 자리)</summary>
    internal int Selector;
    /// <summary>인터페이스 메서드의 번호 → 이 클래스의 메서드 (처음 부를 때 채움)</summary>
    internal Delegate?[] InterfaceTable = Array.Empty<Delegate?>();

    public string Name { get; }
    public bool IsStruct { get; }
    public bool IsInterface { get; }
    public ScriptClass? Base { get; }
    public string[] FieldNames { get; }
    internal readonly Func<object?>[] Defaults;
    internal readonly ScriptClass[] Interfaces;

    /// <summary>가상 함수 자리마다 이 클래스의 메서드 (델리게이트, 첫 매개변수가 this)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public Delegate?[] Table = Array.Empty<Delegate?>();
    /// <summary>구현한 인터페이스의 메서드 순서 → 가상 함수 자리</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public Dictionary<ScriptClass , int[]> InterfaceSlots = new();
    /// <summary>비어 있는 자리를 채움 (Interpret, JIT가 처음 부를 때 컴파일)</summary>
    internal Func<int , Delegate>? Resolver;
    /// <summary>검사기의 타입 (Interpret 엔진이 씀)</summary>
    internal object? Symbol;
    /// <summary>필드마다 타입의 모양을 만드는 함수 (Json.Deserialize가 처음 쓸 때 부름)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public Func<Library.TypeShape[]>? Shapes;
    Library.TypeShape[]? fieldShapes;
    internal Library.TypeShape[] FieldShapes => fieldShapes ??= Shapes?.Invoke() ?? throw new InvalidOperationException($"'{Name}'의 필드 모양이 없습니다.");

    /// <summary>스크립트가 선언한 이 타입끼리의 <c>==</c>와 <c>&lt;</c> (부모 것 포함, 없으면 null)</summary>
    internal Func<ScriptObject , ScriptObject , bool>? Equality, Less;
    /// <summary>스크립트가 선언한 <c>int GetHashCode</c>와 <c>string ToString</c> (부모 것 포함, 없으면 null)</summary>
    internal Func<ScriptObject , int>? Hash;
    internal Func<ScriptObject , string?>? Text;

    /// <summary>라이브러리가 부를 연산자와 메서드를 정함 (실행 엔진과 AOT 코드가 부름, 없는 것은 null)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public void Own(Func<ScriptObject , ScriptObject , bool>? equality , Func<ScriptObject , ScriptObject , bool>? less ,
        Func<ScriptObject , int>? hash , Func<ScriptObject , string?>? text) => (Equality , Less , Hash , Text) = (equality , less , hash , text);

    /// <summary>두 타입이 모두 해당하는 가장 가까운 타입 가운데 <paramref name="has"/>인 것 (부모 클래스부터, 그 다음 인터페이스)</summary>
    static ScriptClass? common(ScriptClass a , ScriptClass b , Func<ScriptClass , bool> has)
    {
        for (var c = a ; c is not null ; c = c.Base)
            if (b.Is(c))
                return has(c) ? c : null;
        foreach (var i in a.Interfaces)
            if (has(i) && b.Is(i))
                return i;
        return null;
    }

    internal static Func<ScriptObject , ScriptObject , bool>? EqualityOf(ScriptObject a , ScriptObject b) =>
        a.Class.Equality is null || a.Class == b.Class ? a.Class.Equality : common(a.Class , b.Class , c => c.Equality is not null)?.Equality;

    internal static Func<ScriptObject , ScriptObject , bool>? LessOf(ScriptObject a , ScriptObject b) =>
        a.Class.Less is null || a.Class == b.Class ? a.Class.Less : common(a.Class , b.Class , c => c.Less is not null)?.Less;

    /// <summary>이 타입이 <paramref name="target"/>이거나 그 자식(구현)인지</summary>
    public bool Is(ScriptClass target)
    {
        if (target.IsInterface)
            return Array.IndexOf(Interfaces , target) >= 0;
        for (var c = this ; c is not null ; c = c.Base)
            if (c == target)
                return true;
        return false;
    }

    /// <summary>새 객체 (필드는 처음 값)</summary>
    public ScriptObject New()
    {
        if (create is not null)
            return create();
        var fields = new object?[Defaults.Length];
        for (int i = 0 ; i < fields.Length ; i++)
            fields[i] = Defaults[i]();
        return new ScriptObject(this , fields);
    }

    /// <summary>가상 함수 자리의 메서드</summary>
    public Delegate Method(int slot)
    {
        var table = Table;
        return table[slot] ?? (table[slot] = Resolver!(slot));
    }

    /// <summary>인터페이스 메서드 (인터페이스 안의 순서)</summary>
    public Delegate InterfaceMethod(ScriptClass itf , int index)
    {
        // 사전에서 찾지 않고 번호로 바로 봄
        int k = itf.Selector + index;
        var table = InterfaceTable;
        return (uint)k < (uint)table.Length && table[k] is { } d ? d : findInterface(itf , index);
    }

    Delegate findInterface(ScriptClass itf , int index)
    {
        var d = Method(InterfaceSlots[itf][index]);
        lock (InterfaceSlots)
        {
            var table = InterfaceTable;
            int k = itf.Selector + index;
            if (k >= table.Length)
                Array.Resize(ref table , k + 1);
            table[k] = d;
            InterfaceTable = table;
        }
        return d;
    }

    public override string ToString() => Name;
}
