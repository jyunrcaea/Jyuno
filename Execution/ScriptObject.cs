using System.Collections;
using System.Text;

namespace Jyuno.Execution;

/// <summary>
/// 스크립트가 선언한 클래스, 구조체, 인터페이스의 실행 정보 (이름, 필드, 가상 함수 표).
/// AOT로 만든 C# 코드가 직접 만들어 쓰므로 public입니다.
/// </summary>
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

/// <summary>
/// 스크립트의 클래스나 구조체 값. 필드는 선언한 순서대로 (부모 것이 앞) 들어 있습니다.
/// 클래스는 참조로 비교하고, 구조체는 필드를 비교합니다. 호스트(C#)에 넘어간 구조체 값은 스크립트의 값과 따로 복사된 값입니다.
/// </summary>
public class ScriptObject
{
    internal ScriptObject(ScriptClass type , object?[] fields)
    {
        Class = type;
        Fields = fields;
    }

    /// <summary>필드를 타입대로 담는 자식 클래스 (AOT로 만든 코드): <see cref="GetField"/>, <see cref="SetField"/>, <see cref="CopyFrom"/>을 다시 정의함</summary>
    protected ScriptObject(ScriptClass type)
    {
        Class = type;
        Fields = null!;
    }

    /// <summary>필드 값 (선언한 순서)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public virtual object? GetField(int index) => Fields[index];
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public virtual void SetField(int index , object? value) => Fields[index] = value;
    /// <summary>같은 .NET 클래스의 새 객체 (필드는 0이나 null)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public virtual ScriptObject Empty(ScriptClass type) => new(type , new object?[type.FieldNames.Length]);
    /// <summary>같은 타입이나 자식 구조체의 필드를 이 값에 복사 (구조체 필드는 복사본)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public virtual void CopyFrom(ScriptObject source) => throw new NotSupportedException();

    /// <summary>타입 정보</summary>
    public ScriptClass Class { get; }
    /// <summary>필드 값 (부모 필드가 앞). 필드를 타입대로 담는 자식 클래스에서는 null</summary>
    internal readonly object?[] Fields;

    /// <summary>타입 이름</summary>
    public string TypeName => Class.Name;
    /// <summary>필드 이름 (선언한 순서, 부모 필드가 앞)</summary>
    public IReadOnlyList<string> FieldNames => Class.FieldNames;
    /// <summary>구조체 값인지</summary>
    public bool IsStruct => Class.IsStruct;

    /// <summary>필드 값 (없으면 <see cref="KeyNotFoundException"/>)</summary>
    public object? this[string field]
    {
        get
        {
            int i = Array.IndexOf(Class.FieldNames , field);
            if (i < 0)
                throw new KeyNotFoundException($"'{Class.Name}'에는 필드 '{field}'이(가) 없습니다.");
            return GetField(i);
        }
    }

    public bool TryGetField(string field , out object? value)
    {
        int i = Array.IndexOf(Class.FieldNames , field);
        value = i < 0 ? null : GetField(i);
        return i >= 0;
    }

    // ---------- 필드 (실행 엔진과 AOT 코드가 부름) ----------

    /// <summary>받는 객체가 null이면 null 오류</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static ScriptObject NotNull(ScriptObject? value) => value ?? throw new NullReferenceException();

    /// <summary>검사기가 이미 타입을 확인한 객체를 그 클래스로 봄 (실행할 때는 확인하지 않음)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static T To<T>(ScriptObject? value) where T : class =>
#if NETSTANDARD2_1
        (T)(object)value!;
#else
        System.Runtime.CompilerServices.Unsafe.As<T>(value)!;
#endif

    /// <summary>가상 함수: 받는 객체가 null이면 null 오류, 아니면 실제 타입의 메서드 (AOT 코드가 부름)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static Delegate Virtual(ScriptObject? value , int slot , out ScriptObject self)
    {
        self = value ?? throw new NullReferenceException();
        return self.Class.Method(slot);
    }

    /// <summary>인터페이스 메서드: 받는 객체가 null이면 null 오류, 아니면 실제 타입의 메서드 (AOT 코드가 부름)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static Delegate Interface(ScriptObject? value , ScriptClass itf , int index , out ScriptObject self)
    {
        self = value ?? throw new NullReferenceException();
        return self.Class.InterfaceMethod(itf , index);
    }

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static T Get<T>(ScriptObject value , int index) => (T)value.Fields[index]!;

    /// <summary><c>x?.F</c>: x가 null이면 처음 값 (null)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static T GetOrDefault<T>(ScriptObject? value , int index) => value is null ? default! : (T)value.Fields[index]!;

    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static void Set<T>(ScriptObject value , int index , T field) => value.Fields[index] = field;

    // ---------- 구조체의 값 동작 (실행 엔진이 부름) ----------

    /// <summary>구조체 값의 복사본 (필드의 구조체도 복사, 리스트와 클래스 값은 같은 것을 가리킴). null이면 null</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static ScriptObject? CopyOf(ScriptObject? value) => value is null ? null : value.copy(value.Class , value.Class.FieldNames.Length);

    /// <summary>자식 구조체 값을 부모 구조체로 (부모 필드만 복사한 새 값)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static ScriptObject? SliceOf(ScriptObject? value , ScriptClass target) =>
        value is null ? null : value.copy(target , target.FieldNames.Length);

    ScriptObject copy(ScriptClass type , int count)
    {
        if (Fields is null)
        {
            var o = type.New();
            o.CopyFrom(this);
            return o;
        }
        var fields = new object?[count];
        for (int i = 0 ; i < count ; i++)
        {
            var v = Fields[i];
            fields[i] = CopyValue(v);
        }
        return new ScriptObject(type , fields);
    }

    /// <summary>값이 구조체면 복사본, 아니면 그대로</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static object? CopyValue(object? value) => value is ScriptObject { Class.IsStruct: true } s ? s.copy(s.Class , s.Class.FieldNames.Length) : value;

    /// <summary><c>a -&gt; T</c>: 값이 T(또는 그 자식)면 그 값 (구조체는 복사본), 아니면 null</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static ScriptObject? As(object? value , ScriptClass target)
    {
        if (value is not ScriptObject o || !o.Class.Is(target))
            return null;
        if (!target.IsStruct)
            return o;
        return o.copy(target , target.FieldNames.Length);
    }

    // ---------- 비교와 문자열 ----------

    /// <summary>
    /// 스크립트가 <c>==</c>를 선언했으면 그 결과 (두 객체가 모두 해당하는 가장 가까운 타입의 것).
    /// 아니면 구조체는 같은 타입이고 필드가 모두 같으면 같음 (실수의 NaN은 자신과도 다름), 클래스는 같은 객체일 때만
    /// </summary>
    public override bool Equals(object? obj)
    {
        if (Class.Equality is not null && obj is ScriptObject o && ScriptClass.EqualityOf(this , o) is { } equal)
            return equal(this , o);
        if (!Class.IsStruct)
            return ReferenceEquals(this , obj);
        if (obj is not ScriptObject other || other.Class != Class)
            return false;
        for (int i = 0 ; i < Class.FieldNames.Length ; i++)
            if (!FieldEquals(GetField(i) , other.GetField(i)))
                return false;
        return true;
    }

    static bool FieldEquals(object? a , object? b) => a switch {
        null => b is null,
        double x => b is double y && x == y,
        float x => b is float y && x == y,
        string x => b is string y && string.Equals(x , y , StringComparison.Ordinal),
        ScriptObject x when x.Class.IsStruct || x.Class.Equality is not null => x.Equals(b),
        _ => a.GetType().IsValueType ? a.Equals(b) : ReferenceEquals(a , b)
    };

    /// <summary>
    /// 스크립트가 <c>==</c>를 선언했으면 <c>GetHashCode</c>의 결과. <c>==</c>만 있고 <c>GetHashCode</c>가 없으면 모두 0:
    /// 느리지만 틀리지 않음 (HashSet과 Dictionary의 키로 쓰는 것은 컴파일 오류)
    /// </summary>
    public override int GetHashCode()
    {
        if (Class.Equality is not null)
            return Class.Hash is { } own ? own(this) : 0;
        if (!Class.IsStruct)
            return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
        int h = Class.GetHashCode();
        for (int i = 0 ; i < Class.FieldNames.Length ; i++)
        {
            var v = GetField(i);
            int fh = v switch {
                null => 0,
                ScriptObject s when s.Class.IsStruct || s.Class.Equality is not null => s.GetHashCode(),
                string s => StringComparer.Ordinal.GetHashCode(s),
                _ => v.GetType().IsValueType ? v.GetHashCode() : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(v)
            };
            h = unchecked(h * 31 + fh);
        }
        return h;
    }

    /// <summary>스크립트의 <c>string ToString</c>의 결과. 없으면 <c>Cat { Sound = meow, Lives = 9 }</c> (자기 자신을 다시 만나면 <c>Cat { ... }</c>)</summary>
    public override string ToString() => Values.Show(this);
}
