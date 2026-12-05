namespace Jyuno;

/// <summary>AOT(Native C#) 코드를 만드는 설정</summary>
public sealed class CSharpOptions
{
    /// <summary>만들 클래스의 네임스페이스 (null이면 전역)</summary>
    public string? Namespace { get; set; }
    /// <summary>만들 클래스의 이름</summary>
    public string ClassName { get; set; } = "JyunoScript";
    /// <summary>클래스를 public으로 (false면 internal)</summary>
    public bool Public { get; set; } = true;
}
