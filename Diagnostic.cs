using Jyuno.Syntax;

namespace Jyuno;

/// <summary>컴파일(문법, 이름, 타입) 오류나 경고 하나</summary>
public sealed class Diagnostic
{
    public Diagnostic(string? file , SourcePos pos , string message) : this(file , pos , message , false) { }
    internal Diagnostic(string? file , SourcePos pos , string message , bool isWarning)
    {
        File = file;
        Pos = pos;
        Message = message;
        IsWarning = isWarning;
    }
    /// <summary>경고 (컴파일은 되고 실행할수 있음). 아니면 컴파일 오류</summary>
    public bool IsWarning { get; }
    /// <summary>오류나 경고가 난 파일 (문자열로 넘긴 코드라면 null)</summary>
    public string? File { get; }
    public SourcePos Pos { get; }
    public int Line => Pos.Line;
    public int Column => Pos.Column;
    public string Message { get; }
    public override string ToString() => $"{File ?? "(코드)"}:{Pos.Line}:{Pos.Column}: {(IsWarning ? "경고: " : "")}{Message}";
}
