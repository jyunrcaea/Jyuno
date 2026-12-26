namespace Jyuno.Library;

/// <summary>이 정적 클래스의 public static 메서드와 프로퍼티를 스크립트의 네임스페이스에 넣음</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class JyunoNamespaceAttribute : Attribute
{
    public JyunoNamespaceAttribute(string name) => Name = name;
    public string Name { get; }
}

/// <summary>순수 함수: 같은 인자면 같은 결과이고 밖에 영향이 없음 (인자가 모두 상수면 미리 계산, constexpr 안에서 쓸수 있음)</summary>
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public sealed class PureAttribute : Attribute { }

/// <summary>이 타입 매개변수는 정수 타입만 (sbyte~ulong)</summary>
[AttributeUsage(AttributeTargets.GenericParameter)]
public sealed class IntegralAttribute : Attribute { }

/// <summary>이 타입 매개변수는 숫자 타입만 (정수, float, double, decimal)</summary>
[AttributeUsage(AttributeTargets.GenericParameter)]
public sealed class NumericAttribute : Attribute { }

/// <summary>스크립트에 보이지 않음</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class HiddenAttribute : Attribute { }

/// <summary>
/// 이 정적 클래스의 함수를 그 타입의 값에 멤버처럼 부를수 있게 함: <c>x.F a b</c>는 <c>F x a b</c>, <c>x.F</c>는 <c>F x</c>.
/// 첫 매개변수가 값을 받는 함수만 해당합니다. 리스트는 <c>typeof(List&lt;&gt;)</c>, 배열은 <c>typeof(Array)</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Class , AllowMultiple = true)]
public sealed class JyunoExtendsAttribute : Attribute
{
    public JyunoExtendsAttribute(Type type) => Type = type;
    public Type Type { get; }
}

/// <summary>
/// 호스트 클래스의 이 프로퍼티나 메서드를 스크립트에서 씀: <c>player.Hp</c>, <c>player.Hp = 5</c>, <c>player.Heal 10</c>.
/// 표시하지 않은 멤버는 스크립트에 보이지 않습니다. 부모 클래스와 인터페이스에 붙인 것도 이어받습니다.
/// 공개 set이 없으면(init 포함) 읽기만 됩니다. 구조체의 프로퍼티는 값을 복사해서 받으므로 읽기만 됩니다.
/// </summary>
/// <remarks>
/// 고칠수 없는 타입(다른 라이브러리의 것)에는 <see cref="JyunoExtendsAttribute"/>로 <c>static int X(Vector2 v) => v.X</c> 같은 함수를 묶습니다.
/// NativeAOT로 게시하고 Interpret로 실행하면 C# 코드가 쓰지 않는 멤버는 트리밍으로 지워질수 있습니다 (<c>[DynamicDependency]</c>로 보존).
/// </remarks>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Method)]
public sealed class JyunoMemberAttribute : Attribute { }

/// <summary>
/// .NET 타입을 스크립트에서 이 이름으로 씀: 변수와 매개변수의 타입(<c>Vector2 v</c>), 그 타입의 연산자 메서드(<c>op_Addition</c> 등).
/// 정적 클래스(<see cref="Runtime.AddType"/>로 넣는 것)에 붙입니다. 인스턴스의 프로퍼티와 메서드는 <see cref="JyunoMemberAttribute"/>를 붙인 것만 보입니다.
/// 제네릭 타입은 정의(<c>typeof(Pair&lt;,&gt;)</c>)를 넣고 스크립트에서 <c>Pair&lt;int, string&gt;</c>처럼 씁니다.
/// </summary>
[AttributeUsage(AttributeTargets.Class , AllowMultiple = true)]
public sealed class JyunoTypeAttribute : Attribute
{
    public JyunoTypeAttribute([System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods)] Type type , string? name = null)
    {
        Type = type;
        Name = name;
    }
    [System.Diagnostics.CodeAnalysis.DynamicallyAccessedMembers(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicMethods)]
    public Type Type { get; }
    /// <summary>스크립트에서 쓰는 이름 (null이면 .NET 이름)</summary>
    public string? Name { get; }
}

/// <summary>
/// 이 함수가 연산자: 이항 연산자는 매개변수 둘(왼쪽, 오른쪽), 단항 연산자(<c>-x</c>, <c>~x</c>)는 하나.
/// <c>+ - * / % &amp; | ^ &lt;&lt; &gt;&gt; &lt; &gt; &lt;= &gt;= == !=</c>, 단항은 <c>"-x"</c>, <c>"~x"</c>, <c>"+x"</c>로 적습니다.
/// <see cref="JyunoExtendsAttribute"/>가 붙은 클래스에서 피연산자의 타입으로 찾습니다.
/// </summary>
[AttributeUsage(AttributeTargets.Method , AllowMultiple = true)]
public sealed class JyunoOperatorAttribute : Attribute
{
    public JyunoOperatorAttribute(string op) => Op = op;
    public string Op { get; }
}

/// <summary>
/// <c>x[i]</c>: 매개변수 둘(값, 인덱스)이고 원소를 돌려주면 읽기, 셋(값, 인덱스, 원소)이고 void면 쓰기.
/// <see cref="JyunoExtendsAttribute"/>가 붙은 클래스에서 첫 매개변수의 타입으로 찾습니다.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class JyunoIndexerAttribute : Attribute { }

/// <summary><c>for x in 값</c>: 매개변수 하나(값)이고, 이 함수가 돌려주는 리스트나 배열을 돎</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class JyunoForEachAttribute : Attribute { }

/// <summary>메모리 한도: 이 함수가 돌려주는 값은 새로 만든 것이 아니므로 크기를 세지 않음 (가진 문자열을 그대로 돌려주는 함수)</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class NoTrackAttribute : Attribute { }
