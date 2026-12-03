using Jyuno.Syntax;

namespace Jyuno;

/// <summary>컴파일(문법, 이름, 타입) 오류 하나</summary>
public sealed class Diagnostic
{
    public Diagnostic(string? file , SourcePos pos , string message)
    {
        File = file;
        Pos = pos;
        Message = message;
    }
    /// <summary>오류가 난 파일 (문자열로 넘긴 코드라면 null)</summary>
    public string? File { get; }
    public SourcePos Pos { get; }
    public int Line => Pos.Line;
    public int Column => Pos.Column;
    public string Message { get; }
    public override string ToString() => $"{File ?? "(코드)"}:{Pos.Line}:{Pos.Column}: {Message}";
}
