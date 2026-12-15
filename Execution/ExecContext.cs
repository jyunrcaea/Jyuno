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
        MaxThreads = runtime.MaxThreads;
    }

    public Runtime Runtime { get; }
    public TextWriter Out { get; internal set; }
    public TextReader In { get; internal set; }
    internal CancellationToken Token;
    internal int CallDepthLimit;
    internal int MaxThreads;
    Random? rng;
    internal Random Rng => rng ??= new Random();

    // 실행 위치 (오류 메시지용). AOT로 만든 C# 코드가 직접 씀
    /// <summary>지금 실행중인 줄 (AOT로 만든 코드가 문장마다 씀)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public int Line;
    /// <summary>지금 실행중인 파일 (AOT로 만든 코드가 함수에 들어갈 때 씀)</summary>
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public UnitInfo? Unit;

    // 확인할 것이 있을 때만 느린 확인을 함
    // 0이 아니면 느린 확인을 함. bit 0: 이 스레드의 이유 (취소 토큰, ttl, constexpr 단계), bit 1: 다른 스레드의 요청 (일시정지, 중지)
    int checks;
    const int LocalBit = 1, RemoteBit = 2;
    // constexpr 계산의 남은 단계 (음수면 제한 없음)
    internal long Fuel = -1;
    // 메모리 한도 (실행 한 번과 그 실행의 스레드가 같은 계량기를 씀, 한도가 꺼져 있으면 null)
    internal MemoryMeter? Meter;

    // import로 이미 실행한 파일 (스레드의 문맥은 메인과 같은 집합을 씀, 프로그램의 ImportLock 안에서 고침)
    internal HashSet<UnitInfo> Executed = new();
    internal ScriptProgram Program = null!;
    internal ExecutionMode Mode;

    // 호출 깊이는 실행 문맥(스레드)마다
    int depth;

    // 이 OS 스레드에서 지금 스크립트를 실행하는 문맥 (스레드마다 다른 ExecContext)
    [ThreadStatic] static ExecContext? current;

    /// <summary>지금 스레드에서 이 프로그램을 실행하는 문맥 (없으면 프로그램의 기본 문맥)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ExecContext Of(object program)
    {
        var c = current;
        return c is not null && ReferenceEquals(c.Program , program) ? c : ((ScriptProgram)program).Context;
    }

    internal static ExecContext? Current { get => current; set => current = value; }

    internal void Begin(CancellationToken token , bool fresh = true)
    {
        // 호스트가 부른 스크립트 함수가 시작한 스레드가 남았으면 먼저 정리
        FinishThreads();
        Token = token;
        Out = Runtime.Out;
        In = Runtime.In;
        CallDepthLimit = Runtime.CallDepthLimit;
        MaxThreads = Runtime.MaxThreads;
        ttls.Clear();
        nearest = long.MaxValue;
        if (fresh)
            Executed.Clear();
        Line = 0;
        outSynchronized = false;
        yieldDepth = lockDepth = 0;
        long memory = Runtime.MemoryLimit;
        bool wasMetered = Meter is not null;
        Meter = memory > 0 ? new MemoryMeter(memory) : null;
        if (wasMetered != Meter is not null)
            Memory.Metering(Meter is not null);
        updateChecks();
    }

    /// <summary>마지막 실행이 지금까지 만든 값의 어림 크기 (바이트, 한도가 꺼져 있으면 0)</summary>
    internal long MemoryUsed => Meter?.Used ?? 0;

    void updateChecks()
    {
        if (Token.CanBeCanceled || ttls.Count > 0 || Fuel >= 0)
            orChecks(LocalBit);
        else
            andChecks(~LocalBit);
    }

    void orChecks(int bit)
    {
        int old;
        do
            old = Volatile.Read(ref checks);
        while ((old & bit) != bit && Interlocked.CompareExchange(ref checks , old | bit , old) != old);
    }

    void andChecks(int mask)
    {
        int old;
        do
            old = Volatile.Read(ref checks);
        while ((old & ~mask) != 0 && Interlocked.CompareExchange(ref checks , old & mask , old) != old);
    }

    /// <summary>다른 스레드가 요청을 넣음: 다음 확인 지점에서 느린 확인을 하게 함</summary>
    internal void Poke() => orChecks(RemoteBit);

    /// <summary>반복과 함수 호출마다 부름: 취소, ttl 시간, constexpr 단계 확인</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Tick()
    {
        if (checks != 0)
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
        // 다른 스레드의 요청: yield 안 (lock 밖)에서만 받음. yield 밖이면 표시만 지우고 yield에 들어갈 때 봄
        if ((checks & RemoteBit) != 0 && lockDepth == 0)
        {
            andChecks(~RemoteBit);
            if (yieldDepth > 0 && Thread is { HasRequest: true } t)
                t.Honor(this);
        }
    }

    /// <summary>
    /// 오래 걸리는 라이브러리 함수 안의 확인 지점: 취소와 ttl의 시간만 봄.
    /// 스레드의 일시정지, 중지 요청은 받지 않으므로 라이브러리 함수 호출 하나는 쪼개지지 않음
    /// </summary>
    public void Poll()
    {
        if ((Volatile.Read(ref checks) & LocalBit) == 0)
            return;
        Token.ThrowIfCancellationRequested();
        if (ttls.Count > 0 && Stopwatch.GetTimestamp() >= nearest)
        {
            long now = Stopwatch.GetTimestamp();
            foreach (var frame in ttls)
                if (now >= frame.Deadline)
                    throw new TtlExpiredException(frame);
        }
    }

    // ---------- 스레드, yield, lock ----------

    /// <summary>이 문맥을 실행하는 Jyuno 스레드 (메인 실행은 null)</summary>
    internal JyunoThread? Thread;
    /// <summary>이 실행이 만든 스레드 (메인 문맥에만)</summary>
    internal readonly List<JyunoThread> Threads = new();
    int yieldDepth, lockDepth;
    bool outSynchronized;

    /// <summary>yield 블록에 들어감: 여기부터 확인 지점마다 요청을 봄. 들어가는 곳도 확인 지점</summary>
    public void EnterYield()
    {
        yieldDepth++;
        if (Thread is { HasRequest: true })
            orChecks(RemoteBit);
        Tick();
    }

    public void ExitYield() => yieldDepth--;

    /// <summary>lock: 잠금을 기다리는 동안에도 취소, ttl의 시간, (yield 안이면) 중지를 받음</summary>
    public object EnterLock(object? target)
    {
        var o = target ?? throw new JyunoException("lock의 대상이 null입니다.");
        if (!Monitor.TryEnter(o))
        {
            while (!Monitor.TryEnter(o , 20))
            {
                Poll();
                if (yieldDepth > 0 && Thread is { StopRequested: true } t)
                    t.Honor(this);
            }
        }
        lockDepth++;
        return o;
    }

    public object GlobalLock => Program.GlobalLock;

    public void ExitLock(object o)
    {
        lockDepth--;
        Monitor.Exit(o);
    }

    /// <summary>스레드 하나의 문맥 (같은 프로그램, 출력, 취소)</summary>
    internal ExecContext CreateChild(JyunoThread thread)
    {
        if (!outSynchronized)
        {
            Out = TextWriter.Synchronized(Out);
            In = TextReader.Synchronized(In);
            outSynchronized = true;
        }
        var c = new ExecContext(Runtime) { Program = Program , Mode = Mode , Thread = thread };
        c.Token = Token;
        c.Out = Out;
        c.In = In;
        c.CallDepthLimit = CallDepthLimit;
        c.MaxThreads = MaxThreads;
        c.Executed = Executed;
        c.Meter = Meter;
        c.outSynchronized = true;
        c.updateChecks();
        return c;
    }

    /// <summary>
    /// 메인 실행이 끝남: 남은 스레드에 중지를 요청하고 끝나길 기다림 (yield 밖을 실행중이면 yield에 오거나 끝날 때까지).
    /// 오류로 끝났는데 아무도 Join하지 않은 스레드가 있으면 처음 것의 오류
    /// </summary>
    internal Exception? FinishThreads()
    {
        Exception? failure = null;
        if (Threads.Count == 0)   // 스레드를 쓰지 않은 실행 (잠금 없이 빠르게)
            return null;
        while (true)
        {
            JyunoThread[] list;
            lock (Threads)
            {
                list = Threads.ToArray();
                Threads.Clear();
            }
            if (list.Length == 0)
                return failure;
            foreach (var t in list)
                t.Stop();
            foreach (var t in list)
            {
                t.WaitEnd();
                failure ??= t.UnobservedError;
            }
        }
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

    internal int Depth { get => depth; set => depth = value; }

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
            if (yieldDepth > 0 && Thread is JyunoThread t)
                t.WaitForStop(timeout , Token);
            else if (Token.CanBeCanceled)
                Token.WaitHandle.WaitOne(timeout);
            else
                System.Threading.Thread.Sleep(timeout);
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
