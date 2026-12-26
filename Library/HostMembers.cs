using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Jyuno.Semantics;

namespace Jyuno.Library;

/// <summary>스크립트에 보이는 호스트 객체의 멤버 하나 (<see cref="JyunoMemberAttribute"/>)</summary>
sealed class HostMember
{
    /// <summary>오류 메시지에 쓰는 이름 (<c>Player.Hp</c>)</summary>
    public string FullName = "";
    /// <summary>프로퍼티를 읽는 함수와 쓰는 함수, 메서드들. 받는 객체가 첫 매개변수 (<see cref="LibraryOverload.Instance"/>)</summary>
    public LibraryFunctionSymbol? Get, Set, Call;
}

/// <summary>
/// 호스트의 .NET 타입에서 스크립트에 보이는 인스턴스 멤버를 찾음. 표시한 것만 보이고 나머지는 없는 것과 같음.
/// 부모 클래스와 인터페이스의 표시도 봄
/// </summary>
sealed class HostMembers
{
    readonly ConcurrentDictionary<(Type, string) , HostMember?> found = new();

    public HostMember? Find(Type type , string name) => found.GetOrAdd((type, name) , static key => find(key.Item1 , key.Item2));

    const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    [UnconditionalSuppressMessage("Trimming" , "IL2070" , Justification = "코드가 쓰지 않는 호스트의 멤버가 지워지면 스크립트에서 없는 것으로 보임 (JyunoMemberAttribute의 설명)")]
    [UnconditionalSuppressMessage("Trimming" , "IL2075" , Justification = "위와 같음")]
    static HostMember? find(Type type , string name)
    {
        // Jyuno의 라이브러리와 .NET의 타입에는 표시가 없음
        if (type.Assembly == typeof(Runtime).Assembly || type.Assembly == typeof(object).Assembly)
            return null;
        var methods = new List<LibraryOverload>();
        var levels = new List<Type>();
        for (var t = type ; t is not null && t != typeof(object) && t != typeof(ValueType) ; t = t.BaseType)
            levels.Add(t);
        levels.AddRange(type.GetInterfaces());
        foreach (var t in levels)
        {
            foreach (var p in t.GetProperties(Declared))
            {
                if (p.Name != name || p.GetIndexParameters().Length > 0 || methods.Count > 0)
                    continue;
                // 자식 클래스가 표시 없이 다시 정의한 이름은 부모의 표시를 이어받고(override), 새로 만든 것(new)은 숨김
                if (!Attribute.IsDefined(p , typeof(JyunoMemberAttribute) , true))
                    return null;
                string full = $"{display(type)}.{name}";
                return new HostMember { FullName = full , Get = accessor(p.GetMethod , name , full) , Set = accessor(writable(p) , name , full) };
            }
            foreach (var m in t.GetMethods(Declared))
                if (m.Name == name && !m.IsSpecialName && Attribute.IsDefined(m , typeof(JyunoMemberAttribute) , true)
                    && !methods.Exists(o => sameParameters(o.Method , m)))
                    methods.Add(new LibraryOverload { Method = m , Host = true });
        }
        if (methods.Count == 0)
            return null;
        string fullName = $"{display(type)}.{name}";
        foreach (var o in methods)
            if (o.Method.GetParameters() is var ps && (ps.Length >= DelegateTypes.MaxParams || o.Method.ReturnType.IsByRef || o.Method.ReturnType.IsPointer
                || ps.Any(p => p.ParameterType.IsByRef || p.ParameterType.IsPointer || p.ParameterType == typeof(Execution.ExecContext))))
                throw new ArgumentException($"[JyunoMember]를 붙인 '{fullName}'은(는) 스크립트에서 부를수 없는 모양입니다. (ref/out, 포인터, ExecContext 매개변수는 쓸수 없고 매개변수는 {DelegateTypes.MaxParams - 1}개까지)");
        var symbol = new LibraryFunctionSymbol { Name = name , FullName = fullName };
        symbol.Overloads.AddRange(methods);
        return new HostMember { FullName = fullName , Call = symbol };
    }

    static string display(Type t) => new ClrType(t).Show();

    // 만들 때만 쓸수 있는 init은 읽기 전용
    static MethodInfo? writable(PropertyInfo p) =>
        p.SetMethod is { } set && !set.ReturnParameter.GetRequiredCustomModifiers().Any(m => m.FullName == "System.Runtime.CompilerServices.IsExternalInit") ? set : null;

    static LibraryFunctionSymbol? accessor(MethodInfo? m , string name , string fullName)
    {
        if (m is not { IsPublic: true })
            return null;
        var symbol = new LibraryFunctionSymbol { Name = name , FullName = fullName };
        symbol.Overloads.Add(new LibraryOverload { Method = m , Host = true });
        return symbol;
    }

    static bool sameParameters(MethodInfo a , MethodInfo b) =>
        a.GetParameters().Select(p => p.ParameterType).SequenceEqual(b.GetParameters().Select(p => p.ParameterType))
        && a.IsGenericMethodDefinition == b.IsGenericMethodDefinition;
}

/// <summary>인스턴스 메서드의 받는 객체 (첫 매개변수로 봄)</summary>
sealed class ReceiverParameter : ParameterInfo
{
    public ReceiverParameter(MethodInfo m)
    {
        ClassImpl = m.DeclaringType;
        NameImpl = "this";
        MemberImpl = m;
        PositionImpl = -1;
    }
    public override bool HasDefaultValue => false;
    public override IList<CustomAttributeData> GetCustomAttributesData() => Array.Empty<CustomAttributeData>();
    public override object[] GetCustomAttributes(bool inherit) => Array.Empty<object>();
    public override object[] GetCustomAttributes(Type attributeType , bool inherit) => (object[])Array.CreateInstance(attributeType , 0);
    public override bool IsDefined(Type attributeType , bool inherit) => false;
}
