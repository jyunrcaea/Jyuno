namespace Jyuno;

/// <summary>Native JS 코드를 만드는 설정</summary>
public sealed class JavaScriptOptions
{
    /// <summary>프로그램을 담는 전역 변수의 이름 (<c>이름.run(io)</c>로 실행)</summary>
    public string GlobalName { get; set; } = "JyunoProgram";
    /// <summary>Node.js로 파일을 바로 실행하면 표준 입출력으로 실행하는 코드를 붙임</summary>
    public bool Node { get; set; } = true;
}
