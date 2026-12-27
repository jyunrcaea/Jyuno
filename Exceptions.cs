namespace Jyuno;

/// <summary>
/// 스크립트 실행 중 난 오류. 스크립트의 <c>catch</c>로 잡을수 있습니다.
/// <see cref="Line"/>과 <see cref="File"/>은 오류가 난 곳입니다.
/// </summary>
public class JyunoException : Exception
{
    public JyunoException(string message) : base(message) { }
    public JyunoException(string message , Exception? inner) : base(message , inner) { }
    public JyunoException(JyunoErrorCode code , string message , Exception? inner = null) : base(message , inner) => Code = code;
    /// <summary>
    /// 오류의 종류. 메시지는 버전마다 바뀔수 있으므로 프로그램이 오류를 구분할 때는 이 값을 씁니다.
    /// 코드 없이 만들면 <see cref="JyunoErrorCode.Runtime"/>
    /// </summary>
    public JyunoErrorCode Code { get; } = JyunoErrorCode.Runtime;
    /// <summary>오류가 난 줄 (모르면 -1)</summary>
    public int Line { get; internal set; } = -1;
    /// <summary>오류가 난 파일 (문자열로 넘긴 코드라면 null)</summary>
    public string? File { get; internal set; }
}

/// <summary>문법, 이름, 타입 오류로 컴파일할수 없음. 실행하기 전에 납니다.</summary>
public sealed class JyunoCompileException : JyunoException
{
    public JyunoCompileException(IReadOnlyList<Diagnostic> errors)
        : base(errors.Count > 0 ? errors[0].Code : JyunoErrorCode.Compile , string.Join(Environment.NewLine , errors.Select(e => e.ToString())))
    {
        Errors = errors;
        if (errors.Count > 0)
        {
            Line = errors[0].Line;
            File = errors[0].File;
        }
    }
    public IReadOnlyList<Diagnostic> Errors { get; }
}

/// <summary>
/// 프로그램이 정한 한도(호출 깊이, 스택, 메모리, 문자열 길이, 스레드 수 등)를 넘음.
/// 스크립트의 catch로 잡을수 없으며 항상 실행 밖으로 나옵니다.
/// </summary>
public class JyunoLimitException : JyunoException
{
    public JyunoLimitException(string message) : base(JyunoErrorCode.Limit , message) { }
    internal JyunoLimitException(JyunoErrorCode code , string message) : base(code , message) { }
    /// <summary>호출 깊이, 스택, 메모리의 한도: finally가 또 쓸 것이므로 스크립트의 finally도 건너뜀</summary>
    internal bool NoFinally;
}

/// <summary>스크립트가 <c>throw</c>로 던진 값을 아무도 잡지 않음</summary>
public sealed class JyunoThrownException : JyunoException
{
    string? message;
    public JyunoThrownException(object? value) : base(JyunoErrorCode.Thrown , null!) => Value = value;
    /// <summary>던진 값의 모양 (처음 읽을 때 만듦: 잡은 throw는 만들지 않음)</summary>
    public override string Message => message ??= Execution.Values.Show(Value);
    /// <summary>던진 값</summary>
    public object? Value { get; }
}

/// <summary>
/// 스크립트의 catch 변수가 받는 오류 값. <c>e.Message</c>, <c>e.Value</c>(throw로 던진 값, 그 외의 오류는 메시지),
/// <c>e.Line</c>, <c>e.Code</c>(오류의 종류)를 읽을수 있습니다.
/// </summary>
public sealed class JyunoError
{
    internal JyunoError(string? message , object? value , int line , Exception source)
    {
        Text = message;
        Value = value;
        Line = line;
        Source = source;
    }
    /// <summary>오류 메시지 (throw로 던진 값이면 그 값의 모양을 처음 읽을 때 만듦)</summary>
    public string Message => Text ??= Execution.Values.Show(Value);
    /// <summary>이미 만든 메시지 (아직 만들지 않았으면 null)</summary>
    internal string? Text { get; private set; }
    public object? Value { get; }
    public int Line { get; }
    /// <summary><see cref="JyunoErrorCode"/>의 이름 (<c>"DivideByZero"</c>, throw로 던진 값이면 <c>"Thrown"</c>)</summary>
    public string Code => Execution.Errors.CodeOf(Source).ToString();
    /// <summary>원래의 예외 (값 없는 throw로 다시 던질 때 씀)</summary>
    internal Exception Source { get; }
    public override string ToString() => Message;
}
