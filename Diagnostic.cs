namespace Jyuno;

/// <summary>컴파일(문법, 이름, 타입) 오류나 경고 하나</summary>
public sealed class Diagnostic
{
    public Diagnostic(string? file , SourcePos pos , string message , JyunoErrorCode code = JyunoErrorCode.Compile , DiagnosticSeverity severity = DiagnosticSeverity.Error)
    {
        File = file;
        Pos = pos;
        Message = message;
        Code = code;
        Severity = severity;
    }
    /// <summary>오류의 종류. 메시지는 버전마다 바뀔수 있으므로 프로그램이 오류를 구분할 때 씁니다</summary>
    public JyunoErrorCode Code { get; }
    /// <summary>오류(컴파일하지 못함)인지 경고(컴파일은 됨)인지</summary>
    public DiagnosticSeverity Severity { get; }
    /// <summary>경고 (컴파일은 되고 실행할수 있음). 아니면 컴파일 오류</summary>
    public bool IsWarning => Severity == DiagnosticSeverity.Warning;
    /// <summary>오류나 경고가 난 파일 (문자열로 넘긴 코드라면 null)</summary>
    public string? File { get; }
    public SourcePos Pos { get; }
    public int Line => Pos.Line;
    public int Column => Pos.Column;
    public string Message { get; }
    /// <summary>뒤에 도움말을 붙인 같은 오류</summary>
    internal Diagnostic With(string hint) => new(File , Pos , Message + hint , Code , Severity);
    public override string ToString() => $"{File ?? "(코드)"}:{Pos.Line}:{Pos.Column}: {(IsWarning ? "경고: " : "")}{Message}";
}

/// <summary>소스 위치 (줄과 칸은 1부터)</summary>
public readonly record struct SourcePos(int Line , int Column)
{
    public override string ToString() => $"{Line}:{Column}";
}
