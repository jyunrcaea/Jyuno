using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Jyuno.Semantics;

namespace Jyuno.Execution;

/// <summary>
/// 스크립트 실행 하나의 상태 (출력, 취소, ttl, 호출 깊이, 실행 위치).
/// 라이브러리 함수가 첫 매개변수로 받을수 있습니다.
/// </summary>
public sealed class ExecContext
{
    internal ExecContext(Runtime runtime)
    {
        Runtime = runtime;
        Out = runtime.Out;
        In = runtime.In;
        CallDepthLimit = runtime.CallDepthLimit;
    }

    public Runtime Runtime { get; }
    public TextWriter Out { get; internal set; }
    public TextReader In { get; internal set; }
    internal CancellationToken Token;
    internal int CallDepthLimit;
    Random? rng;
    internal Random Rng => rng ??= new Random();

    // 실행 위치 (오류 메시지용)
    internal int Line;
    internal UnitInfo? Unit;

    // 확인할 것이 있을 때만 느린 확인을 함
    internal bool Checks;
    // constexpr 계산의 남은 단계 (음수면 제한 없음)
    internal long Fuel = -1;

    // import로 이미 실행한 파일
    internal readonly HashSet<UnitInfo> Executed = new();
    internal ScriptProgram Program = null!;
    internal ExecutionMode Mode;

    [ThreadStatic] static int depth;

    internal void Begin(CancellationToken token , bool fresh = true)
    {
        Token = token;
        Out = Runtime.Out;
        In = Runtime.In;
        CallDepthLimit = Runtime.CallDepthLimit;
        ttls.Clear();
        nearest = long.MaxValue;
        if (fresh)
            Executed.Clear();
        Line = 0;
        updateChecks();
    }

    void updateChecks() => Checks = Token.CanBeCanceled || ttls.Count > 0 || Fuel >= 0;

    /// <summary>반복과 함수 호출마다 부름: 취소, ttl 시간, constexpr 단계 확인</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Tick()
    {
        if (Checks)
            slowTick();
    }

    void slowTick()
    {
        Token.ThrowIfCancellationRequested();
        if (ttls.Count > 0 && Stopwatch.GetTimestamp() >= nearest)
        {
            long now = Stopwatch.GetTimestamp();
            // 바깥 ttl부터: 바깥이 먼저 지났다면 안쪽도 함께 빠져나감
            foreach (var frame in ttls)
                if (now >= frame.Deadline)
                    throw new TtlExpiredException(frame);
        }
        if (Fuel >= 0 && --Fuel < 0)
            throw new JyunoLimitException("constexpr 계산이 너무 오래 걸립니다. (계산 단계 상한을 넘음)");
    }

    /// <summary>함수(람다 포함)에 들어갈 때</summary>
    public void Enter()
    {
        if (++depth > CallDepthLimit)
        {
            depth--;
            throw new JyunoLimitException($"함수 호출이 너무 깊습니다. (최대 {CallDepthLimit})");
        }
        try
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
        }
        catch (InsufficientExecutionStackException)
        {
            depth--;
            throw new JyunoLimitException("스택이 부족합니다. (함수 호출이나 식이 너무 깊음)");
        }
        Tick();
    }

    /// <summary>함수에서 나올 때 (finally에서)</summary>
    public void Exit() => depth--;

    internal static int Depth { get => depth; set => depth = value; }

    // ---------- ttl ----------
    internal sealed class TtlFrame
    {
        public long Deadline;
    }
    readonly List<TtlFrame> ttls = new();
    long nearest = long.MaxValue;

    /// <summary>ttl 블록 시작. 시간이 0 이하면 null (블록을 건너뜀)</summary>
    public object? PushTtl(double seconds)
    {
        if (double.IsNaN(seconds) || seconds <= 0)
            return null;
        long ticks = seconds >= TimeSpan.MaxValue.TotalSeconds / 2 ? long.MaxValue / 2 : (long)(seconds * Stopwatch.Frequency);
        var frame = new TtlFrame { Deadline = Stopwatch.GetTimestamp() + ticks };
        ttls.Add(frame);
        nearest = Math.Min(nearest , frame.Deadline);
        updateChecks();
        return frame;
    }

    public void PopTtl(object frame)
    {
        ttls.Remove((TtlFrame)frame);
        nearest = ttls.Count == 0 ? long.MaxValue : ttls.Min(f => f.Deadline);
        updateChecks();
    }

    /// <summary>이 ttl 블록의 시간이 지나서 난 예외인지</summary>
    public static bool IsTtlOf(Exception e , object frame) => e is TtlExpiredException t && t.Frame == frame;

    // ---------- 기다리기 (Jyuno.Wait) ----------

    /// <summary>
    /// 밀리초 동안 기다림. 취소되면 바로 깨어나서 <see cref="OperationCanceledException"/>,
    /// 바깥 ttl의 시간이 먼저 오면 그때 깨어나서 그 ttl 블록을 빠져나감 (<see cref="Tick"/>과 같은 처리)
    /// </summary>
    internal void Wait(long milliseconds)
    {
        if (milliseconds < 0)
            throw new JyunoException("기다릴 시간은 0 이상이어야 합니다.");
        Tick();
        if (milliseconds == 0)
            return;
        // 아주 긴 시간은 끝이 없는 것으로 (Stopwatch 눈금으로 바꾸다 넘치지 않게)
        double span = milliseconds * (double)Stopwatch.Frequency / 1000;
        long end = span >= long.MaxValue / 4 ? long.MaxValue : Stopwatch.GetTimestamp() + (long)Math.Ceiling(span);
        while (true)
        {
            long now = Stopwatch.GetTimestamp();
            if (now >= end)
                return;
            // 바깥 ttl이 먼저 끝나면 그때 깨어남
            long until = Math.Min(end , nearest);
            double ms = Math.Ceiling((until - now) * 1000.0 / Stopwatch.Frequency);
            int timeout = ms >= int.MaxValue ? int.MaxValue - 1 : Math.Max(1 , (int)ms);
            if (Token.CanBeCanceled)
                Token.WaitHandle.WaitOne(timeout);
            else
                Thread.Sleep(timeout);
            Tick();
        }
    }

    // ---------- 오류 ----------

    /// <summary>예외가 처음 지나가는 곳의 위치를 기록 (이미 있으면 그대로)</summary>
    public void Capture(Exception e)
    {
        try
        {
            if (!e.Data.Contains(LineKey))
            {
                e.Data[LineKey] = Line;
                e.Data[FileKey] = Unit?.File;
            }
        }
        catch (Exception)
        {
            // Data를 쓸수 없는 예외는 위치 없이
        }
    }

    /// <summary>스크립트의 catch가 잡는지 (위치를 먼저 기록함, 예외 필터에서 부르므로 finally보다 먼저 돎)</summary>
    public bool CatchFilter(Exception e)
    {
        Capture(e);
        return Errors.Catchable(e);
    }

    /// <summary>실행 밖으로 나가는 예외의 위치 기록 (예외 필터용, 항상 true)</summary>
    public bool CaptureFilter(Exception e)
    {
        Capture(e);
        return true;
    }

    internal const string LineKey = "Jyuno.Line";
    internal const string FileKey = "Jyuno.File";

    /// <summary>스크립트의 throw</summary>
    public Exception Throw(object? value)
    {
        var e = new JyunoThrownException(value) { Line = Line , File = Unit?.File };
        Capture(e);
        return e;
    }

    /// <summary>catch의 변수에 넣을 값</summary>
    public JyunoError ToError(Exception e)
    {
        Capture(e);
        object? value = e is JyunoThrownException thrown ? thrown.Value : Errors.Describe(e);
        int line = e.Data[LineKey] is int l ? l : Line;
        return new JyunoError(Errors.Describe(e) , value , line , e);
    }

    /// <summary>값 없는 throw: 처리중인 오류를 그대로 다시 던짐</summary>
    public static Exception Rethrow(JyunoError error)
    {
        ExceptionDispatchInfo.Capture(error.Source).Throw();
        return error.Source;
    }
}

/// <summary>ttl 블록의 시간이 지남 (스크립트의 catch로 잡을수 없음)</summary>
internal sealed class TtlExpiredException : Exception
{
    public TtlExpiredException(ExecContext.TtlFrame frame) : base("ttl의 시간이 지났습니다.") => Frame = frame;
    public ExecContext.TtlFrame Frame { get; }
}

/// <summary>호스트(C#) 함수가 던진 예외를 감쌈 (스크립트의 catch로 잡을수 없고, 실행 밖에서 원래 예외로 나옴)</summary>
internal sealed class HostException : Exception
{
    public HostException(Exception inner) : base(inner.Message , inner) { }
}
