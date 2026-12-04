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
