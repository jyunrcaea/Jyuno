using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;

namespace Jyuno.Execution;

[Experimental("JYUNO002")]
public static class Errors
{
    /// <summary>오류 메시지 (스크립트가 보는 모양, 두 실행 엔진이 같음)</summary>
    public static string Describe(Exception e) => e switch {
        HostException h => Describe(h.InnerException!),
        JyunoException j => j.Message,
        DivideByZeroException => "0으로 나눌수 없습니다.",
        IndexOutOfRangeException or ArgumentOutOfRangeException => "인덱스가 범위를 벗어났습니다.",
        // ArgumentNullException: null에 .NET의 함수를 부름
        NullReferenceException or ArgumentNullException => "null을 처리할수 없습니다.",
        InvalidCastException => "값의 타입을 바꿀수 없습니다.",
        OverflowException => "값이 타입의 범위를 벗어났습니다.",
        FormatException => "문자열의 형식이 올바르지 않습니다.",
        OutOfMemoryException => "메모리가 부족합니다.",
        InsufficientExecutionStackException => "스택이 부족합니다. (함수 호출이나 식이 너무 깊음)",
        InvalidOperationException when fromNullable(e) => "null인 값을 썼습니다.",
        _ => e.Message
    };

    /// <summary>오류의 종류 (<see cref="Describe"/>와 같은 예외를 나눔)</summary>
    public static JyunoErrorCode CodeOf(Exception e) => e switch {
        HostException h => CodeOf(h.InnerException!),
        JyunoException j => j.Code,
        DivideByZeroException => JyunoErrorCode.DivideByZero,
        IndexOutOfRangeException or ArgumentOutOfRangeException => JyunoErrorCode.IndexOutOfRange,
        NullReferenceException or ArgumentNullException => JyunoErrorCode.NullValue,
        InvalidCastException => JyunoErrorCode.InvalidCast,
        OverflowException => JyunoErrorCode.Overflow,
        FormatException => JyunoErrorCode.InvalidFormat,
        OutOfMemoryException => JyunoErrorCode.Memory,
        InsufficientExecutionStackException => JyunoErrorCode.Stack,
        TtlExpiredException => JyunoErrorCode.Ttl,
        KeyNotFoundException => JyunoErrorCode.NotFound,
        ArgumentException => JyunoErrorCode.InvalidArgument,
        InvalidOperationException => fromNullable(e) ? JyunoErrorCode.NullValue : JyunoErrorCode.InvalidOperation,
        _ => JyunoErrorCode.Runtime
    };

    // Nullable<T>.Value에서 난 예외인지 (Interpret, JIT. AOT로 만든 코드는 Values.Unwrap이 바로 Jyuno 오류를 냄)
    // NativeAOT에서 메서드 정보가 트리밍되면 TargetSite가 null이라 원래 메시지를 씀
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming" , "IL2026" , Justification = "TargetSite가 없으면 원래 메시지를 쓰고, AOT로 만든 코드는 이 경로를 쓰지 않음")]
    static bool fromNullable(Exception e) =>
        e.TargetSite?.DeclaringType is { IsGenericType: true } t && t.GetGenericTypeDefinition() == typeof(Nullable<>);

    /// <summary>스크립트의 catch로 잡을수 있는 예외인지</summary>
    public static bool Catchable(Exception e) => e switch {
        JyunoLimitException => false,
        JyunoException => true,
        OperationCanceledException or TtlExpiredException or HostException or ThreadStopException => false,
        OutOfMemoryException or InsufficientExecutionStackException or ThreadAbortException => false,
        _ => true
    };

    /// <summary>호스트 함수가 던진 예외 (JyunoException, 취소, ttl은 그대로 지나감)</summary>
    public static Exception WrapHost(Exception e) => e switch {
        JyunoException or OperationCanceledException or TtlExpiredException or HostException or ThreadStopException => e,
        _ => new HostException(e)
    };

    /// <summary>실행 밖으로 나가는 예외를 프로그램에 보일 모양으로</summary>
    internal static Exception Finish(Exception e , ExecContext ctx)
    {
        ctx.Capture(e);
        int line = e.Data[ExecContext.LineKey] is int l ? l : -1;
        string? file = e.Data[ExecContext.FileKey] as string;
        switch (e)
        {
            case HostException h:
                return h.InnerException!;
            case OperationCanceledException:
                return e;
            case JyunoThrownException thrown:
                // 메시지를 여기서 만듦: 실행 밖에서 Message를 읽을 때 한도 오류가 나지 않게
                try
                {
                    _ = thrown.Message;
                }
                catch (Exception failure)
                {
                    failure.Data[ExecContext.LineKey] = thrown.Line;
                    failure.Data[ExecContext.FileKey] = thrown.File;
                    return Finish(failure , ctx);
                }
                return thrown;
            case JyunoException j:
                if (j.Line < 0)
                {
                    j.Line = line;
                    j.File = file;
                }
                return j;
            case TtlExpiredException:
                return new JyunoException(JyunoErrorCode.Ttl , "ttl의 시간이 지났습니다.") { Line = line , File = file };
            default:
                return new JyunoException(CodeOf(e) , Describe(e) , e) { Line = line , File = file };
        }
    }

    internal static void Throw(Exception e)
    {
        ExceptionDispatchInfo.Capture(e).Throw();
    }
}
