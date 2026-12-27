using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Jyuno.Semantics;
using Jyuno.Execution;

namespace Jyuno;

/// <summary>
/// 스크립트 실행 하나의 상태 (출력, 입력, 취소).
/// 호스트 함수가 첫 매개변수로 받을수 있습니다 (스크립트는 그 매개변수를 보지 않음).
/// </summary>
public sealed class ExecContext
{
    internal ExecContext(Runtime runtime)
    {
        Main = this;
        Runtime = runtime;
        Out = runtime.Out;
        In = runtime.In;
        CallDepthLimit = runtime.CallDepthLimit;
        MaxThreads = runtime.MaxThreads;
    }

    /// <summary>스크립트를 컴파일한 런타임</summary>
    public Runtime Runtime { get; }
    /// <summary>출력 (<see cref="Jyuno.Runtime.Out"/>)</summary>
    public TextWriter Out { get; internal set; }
    /// <summary>입력 (<see cref="Jyuno.Runtime.In"/>)</summary>
    public TextReader In { get; internal set; }
    /// <summary>
    /// 실행을 멈춰야 할 때 취소됨: <see cref="Script.Run"/>에 넘긴 토큰이 취소되거나 <see cref="Jyuno.Runtime.TimeLimit"/>이 지났을 때.
    /// 스크립트는 스스로 멈추지만 호스트 함수는 중간에 끊을수 없으므로, 오래 걸리는 호스트 함수는 이 토큰을 보거나 넘겨야 합니다
    /// </summary>
    public CancellationToken Token { get; internal set; }
    internal int CallDepthLimit;
    internal int MaxThreads;
    Random? rng;
    internal Random Rng => rng ??= new Random();

    // 실행 위치 (오류 메시지용). AOT로 만든 C# 코드가 직접 씀
    /// <summary>지금 실행중인 위치 (파일의 <see cref="UnitInfo.Base"/> + 줄). 오류가 났을 때 <see cref="ScriptProgram.Locate"/>로 파일과 줄을 찾음</summary>
    [Experimental("JYUNO002")]
    public int Position;

    // 확인할 것이 있을 때만 느린 확인을 함
    // 0이 아니면 느린 확인을 함. bit 0: 이 스레드의 이유 (취소 토큰, ttl, constexpr 단계), bit 1: 다른 스레드의 요청 (일시정지, 중지)
    int checks;
    const int LocalBit = 1, RemoteBit = 2;
    // constexpr 계산의 남은 단계 (음수면 제한 없음)
    internal long Fuel = -1;
    // constexpr 계산을 멈출 때 (Stopwatch의 눈금). 한 단계가 오래 걸리는 계산(아주 긴 문자열, 큰 bigint)은 단계의 수만으로는 막지 못함
    internal long FoldDeadline;
    // 메모리 한도 (실행 한 번과 그 실행의 스레드가 같은 계량기를 씀, 한도가 꺼져 있으면 null)
    internal MemoryMeter? Meter;

    // import로 이미 실행한 파일 (스레드의 문맥은 메인과 같은 집합을 씀, 프로그램의 ImportLock 안에서 고침)
    internal HashSet<UnitInfo> Executed = new();
    internal ScriptProgram Program = null!;
    internal ExecutionMode Mode;

    // ---------- 인스턴스 (한번 컴파일한 것을 따로 실행하는 상태 하나) ----------
    // 컴파일한 코드는 프로그램에 하나이고, 전역 변수와 잠금, 함수 값은 인스턴스마다 있음 (Script.CreateInstance)

    /// <summary>이 문맥이 속한 인스턴스의 메인 문맥 (메인이면 자기 자신). 인스턴스의 상태를 가짐</summary>
    internal ExecContext Main { get; private set; }
    /// <summary>실행 중이면 1 (한 인스턴스는 한번에 한 실행만, 메인 문맥에만)</summary>
    internal int Running;
    /// <summary>import한 파일의 실행은 한 스레드씩 (다른 스레드가 반쯤 실행한 파일을 보지 않게, 메인 문맥에만)</summary>
    internal readonly object ImportLock = new();
    readonly object globalLock = new();
    // 이 인스턴스의 함수 값과 호스트에 준 델리게이트 (메인 문맥에만)
    readonly Dictionary<object , Delegate> values = new();

    /// <summary>이 인스턴스의 함수 값 (처음이면 만들고, 그 뒤로는 언제나 같은 델리게이트)</summary>
    internal Delegate FunctionValue(object key , Func<ExecContext , Delegate> make)
    {
        var all = Main.values;
        lock (all)
            if (all.TryGetValue(key , out var found))
                return found;
        // 잠금 밖에서 만듦 (컴파일하면서 다른 잠금을 잡음)
        var made = make(Main);
        lock (all)
            return all.TryGetValue(key , out var first) ? first : all[key] = made;
    }

    // 전역 변수의 저장소 (VariableSymbol.Slot 순서, 처음 쓸 때 만듦). 스레드의 문맥은 메인의 배열을 함께 보고, 늘어나면 다시 받음
    Cell?[] globals = Array.Empty<Cell?>();
    readonly object slotLock = new();

    /// <summary>전역 변수의 저장소</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Cell<T> Global<T>(int slot)
    {
        var all = globals;
        // 한 자리의 타입은 변하지 않음 (자리는 변수 하나의 것이고 다시 쓰지 않음)
#if NETSTANDARD2_1
        if ((uint)slot < (uint)all.Length && all[slot] is Cell<T> cell)
            return cell;
#else
        if ((uint)slot < (uint)all.Length && all[slot] is { } cell)
            return Unsafe.As<Cell<T>>(cell);
#endif
        return FindGlobal<T>(slot);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal Cell<T> FindGlobal<T>(int slot) => (Cell<T>)GlobalCell(slot , typeof(T));

    internal Cell GlobalCell(int slot , Type type)
    {
        lock (Main.slotLock)
        {
            var all = Main.globals;
            if (slot >= all.Length)
                Array.Resize(ref all , Math.Max(slot + 1 , all.Length * 2));
            var cell = all[slot] ??= Cell.Create(type);
            Main.globals = globals = all;
            return cell;
        }
    }

    /// <summary>전역 변수를 모두 처음 값으로</summary>
    internal void ResetGlobals()
    {
        lock (Main.slotLock)
            foreach (var cell in Main.globals)
                cell?.Reset();
    }

    // 호출 깊이는 실행 문맥(스레드)마다
    int depth;

    // 이 OS 스레드에서 지금 스크립트를 실행하는 문맥 (스레드마다 다른 ExecContext)
    [ThreadStatic] static ExecContext? current;

    /// <summary>지금 스레드에서 이 인스턴스를 실행하는 문맥 (없으면 그 메인 문맥)</summary>
    /// <param name="home">인스턴스의 메인 문맥. 프로그램이면 지금 실행하는 인스턴스 (없으면 처음 인스턴스)</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [Experimental("JYUNO002")]
    public static ExecContext Of(object home)
    {
        var c = current;
        return c is not null && ReferenceEquals(c.Main , home) ? c : elsewhere(home);
    }

    static ExecContext elsewhere(object home)
    {
        if (home is ExecContext main)
            return main;
        return current is { } c && ReferenceEquals(c.Program , home) ? c : ((ScriptProgram)home).Context;
    }

    internal static ExecContext? Current { get => current; set => current = value; }

    internal void Begin(CancellationToken token , bool fresh = true)
    {
        // 호스트가 부른 스크립트 함수가 시작한 스레드가 남았으면 먼저 정리
        FinishThreads();
        caller = token;
        // constexpr 계산은 따로 시간을 잼 (FoldDeadline)
        if (Fuel < 0 && Runtime.TimeLimit is TimeSpan time)
        {
            limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(time);
            deadline = Stopwatch.GetTimestamp() + (long)(time.TotalSeconds * Stopwatch.Frequency);
            token = limit.Token;
        }
        Token = token;
        watch(token);
        Out = Runtime.Out;
        In = Runtime.In;
        CallDepthLimit = Runtime.CallDepthLimit;
        MaxThreads = Runtime.MaxThreads;
        ttls.Clear();
        nearest = long.MaxValue;
        if (fresh)
            Executed.Clear();
        Position = 0;
        outSynchronized = false;
        yieldDepth = lockDepth = 0;
        long memory = Runtime.MemoryLimit;
        bool wasMetered = Meter is not null;
        lastMemory = 0;
        Meter = memory > 0 ? new MemoryMeter(memory) : null;
        if (wasMetered != Meter is not null)
            Memory.Metering(Meter is not null);
        updateChecks();
    }

    /// <summary>
    /// 실행이 끝남: 호스트가 실행 밖에서 부르는 함수가 끝난 실행의 토큰과 한도를 쓰지 않게 함
    /// (토큰과 한도를 주려면 <see cref="Script.Call(Action, CancellationToken)"/>)
    /// </summary>
    internal void End()
    {
        Unwatch();
        Token = caller = default;
        limit?.Dispose();
        limit = null;
        lastMemory = MemoryUsed;
        if (Meter is not null)
        {
            Meter = null;
            Memory.Metering(false);
        }
        updateChecks();
    }
    long lastMemory;

    // 실행 시간의 한도 (Runtime.TimeLimit): 시간이 되면 취소되는 토큰을 Token으로 씀. 부르는 쪽의 토큰은 caller
    CancellationTokenSource? limit;
    CancellationToken caller;
    long deadline;

    /// <summary>부르는 쪽이 아니라 시간의 한도가 취소함</summary>
    internal bool TimedOut => limit is { IsCancellationRequested: true } && !caller.IsCancellationRequested;

    internal JyunoLimitException TimeError(Exception canceled) =>
        new(JyunoErrorCode.Time , $"실행 시간이 한도({Runtime.TimeLimit?.TotalSeconds:0.###}초)를 넘었습니다.") {
            Line = canceled.Data[LineKey] is int line ? line : -1,
            File = canceled.Data[FileKey] as string,
        };

    void throwIfCanceled()
    {
        // 타이머가 없는 브라우저(스레드 하나)에서는 시계를 직접 봄
        if (!hasTimers && limit is not null && Stopwatch.GetTimestamp() >= deadline)
            limit.Cancel();
        Token.ThrowIfCancellationRequested();
    }

    /// <summary>마지막 실행이 지금까지 만든 값의 어림 크기 (바이트, 한도가 꺼져 있으면 0)</summary>
    internal long MemoryUsed => Meter?.Used ?? lastMemory;

    void updateChecks()
    {
        if (Token.IsCancellationRequested || ttls.Count > 0 && !alarmed || Fuel >= 0 || limit is not null && !hasTimers)
            orChecks(LocalBit);
        else
            clearLocal();
    }

    // 지우는 사이에 취소됐으면 다시 켬
    void clearLocal()
    {
        andChecks(~LocalBit);
        if (Token.IsCancellationRequested || Volatile.Read(ref aborted) || limit is not null && !hasTimers)
            orChecks(LocalBit);
    }

    // ---------- 취소와 ttl의 알림 (확인 지점마다 토큰과 시계를 보지 않게) ----------

    CancellationTokenRegistration registration;

    /// <summary>취소되면 표시만 받음 (그 전에는 확인 지점이 표시 하나만 읽음)</summary>
    void watch(CancellationToken token)
    {
        registration.Dispose();
        registration = token.CanBeCanceled ? token.Register(static c => ((ExecContext)c!).orChecks(LocalBit) , this , false) : default;
    }

    /// <summary>이 문맥의 실행이 끝남: 취소와 ttl의 알림을 더 받지 않음</summary>
    internal void Unwatch()
    {
        watch(default);
        alarm?.Dispose();
        alarm = null;
        Volatile.Write(ref alarmed , false);
    }

    // ttl: 처음 몇 번은 시계를 직접 보고, 그래도 안 끝나면 타이머를 걸고 표시를 지움. 타이머가 없는 브라우저(스레드 하나)에서는 계속 시계를 봄
    static readonly bool hasTimers = !RuntimeInformation.IsOSPlatform(OSPlatform.Create("BROWSER"));
    const int DirectLooks = 64;
    Timer? alarm;
    bool alarmed;
    int looks;

    void lookAtTtl()
    {
        long now = Stopwatch.GetTimestamp();
        if (now >= nearest)
        {
            // 바깥 ttl부터: 바깥이 먼저 지났다면 안쪽도 함께 빠져나감
            foreach (var frame in ttls)
                if (now >= frame.Deadline)
                    throw new TtlExpiredException(frame);
        }
        if (!hasTimers || ++looks < DirectLooks)
            return;
        long due = (long)Math.Ceiling((nearest - now) * 1000.0 / Stopwatch.Frequency);
        if (due <= 1)
            return;     // 거의 다 됐으면 계속 시계를 봄
        alarm ??= new Timer(static c => { var x = (ExecContext)c!; Volatile.Write(ref x.alarmed , false); x.orChecks(LocalBit); } , this , Timeout.Infinite , Timeout.Infinite);
        clearLocal();
        Volatile.Write(ref alarmed , true);
        alarm.Change(Math.Min(due , int.MaxValue - 1) , Timeout.Infinite);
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

    /// <summary>다른 스레드가 이 문맥을 끝냄: yield 밖이라도 다음 확인 지점마다 중지</summary>
    internal void Abort()
    {
        Volatile.Write(ref aborted , true);
        orChecks(LocalBit);
    }
    bool aborted;

    /// <summary>반복과 함수 호출마다 부름: 취소, ttl 시간, constexpr 단계 확인</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [Experimental("JYUNO002")]
    public void Tick()
    {
        // 반복 안에 다른 쓰기가 없어도 매번 읽어야 함 (다른 스레드가 바꿈)
        if (Volatile.Read(ref checks) != 0)
            slowTick();
    }

    /// <summary>확인 지점. 실행 위치는 멈춰야 할 때만 씀</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [Experimental("JYUNO002")]
    public void TickAt(int position)
    {
        if (Volatile.Read(ref checks) != 0)
            slowTick(position);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void slowTick(int position)
    {
        int saved = Position;
        Position = position;
        slowTick();
        Position = saved;
    }

    /// <summary>값을 계산하는 동안 바뀐 실행 위치를 되돌림</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [Experimental("JYUNO002")]
    public T At<T>(T value , int position)
    {
        Position = position;
        return value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void slowTick()
    {
        throwIfCanceled();
        if (Volatile.Read(ref aborted))
            throw new ThreadStopException();
        if (ttls.Count > 0 && !Volatile.Read(ref alarmed))
            lookAtTtl();
        if (Fuel >= 0 && (--Fuel < 0 || (Fuel & 15) == 0 && Stopwatch.GetTimestamp() > FoldDeadline))
            throw outOfFuel();
        if (ttls.Count == 0 && Fuel < 0 && (checks & LocalBit) != 0)
            updateChecks();     // 늦게 온 타이머의 표시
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
    /// <param name="cost">그 사이에 한 일 (constexpr 계산의 단계로 셈)</param>
    [Experimental("JYUNO002")]
    public void Poll(long cost = 0)
    {
        if ((Volatile.Read(ref checks) & LocalBit) == 0)
            return;
        throwIfCanceled();
        if (Volatile.Read(ref aborted))
            throw new ThreadStopException();
        if (ttls.Count > 0 && !Volatile.Read(ref alarmed))
            lookAtTtl();
        if (cost > 0 && Fuel >= 0 && ((Fuel = Math.Max(-1 , Fuel - cost)) < 0 || Stopwatch.GetTimestamp() > FoldDeadline))
            throw outOfFuel();
    }

    // 남은 단계가 없으므로 finally도 건너뜀 (finally의 반복은 세지 못해서 끝나지 않을수 있음)
    static JyunoLimitException outOfFuel() => new("constexpr 계산이 너무 오래 걸립니다. (계산 단계나 시간의 상한을 넘음)") { NoFinally = true };

    // ---------- 스레드, yield, lock ----------

    /// <summary>이 문맥을 실행하는 Jyuno 스레드 (메인 실행은 null)</summary>
    internal JyunoThread? Thread;
    /// <summary>이 실행이 만든 스레드 (메인 문맥에만)</summary>
    internal readonly List<JyunoThread> Threads = new();
    int yieldDepth, lockDepth;
    bool outSynchronized;

    /// <summary>yield 블록에 들어감: 여기부터 확인 지점마다 요청을 봄. 들어가는 곳도 확인 지점</summary>
    [Experimental("JYUNO002")]
    public void EnterYield()
    {
        yieldDepth++;
        if (Thread is { HasRequest: true })
            orChecks(RemoteBit);
        Tick();
    }

    [Experimental("JYUNO002")]
    public void ExitYield() => yieldDepth--;

    /// <summary>lock: 잠금을 기다리는 동안에도 취소, ttl의 시간, (yield 안이면) 중지를 받음</summary>
    [Experimental("JYUNO002")]
    public object EnterLock(object? target)
    {
        var o = target ?? throw new JyunoException(JyunoErrorCode.NullValue , "lock의 대상이 null입니다.");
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

    /// <summary>대상 없는 <c>lock { }</c>의 잠금 (인스턴스마다 하나)</summary>
    [Experimental("JYUNO002")]
    public object GlobalLock => Main.globalLock;

    [Experimental("JYUNO002")]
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
        var c = new ExecContext(Runtime) { Program = Program , Mode = Mode , Thread = thread , Main = Main , globals = Main.globals };
        c.Token = Token;
        c.Out = Out;
        c.In = In;
        c.CallDepthLimit = CallDepthLimit;
        c.MaxThreads = MaxThreads;
        c.Executed = Executed;
        c.Meter = Meter;
        c.outSynchronized = true;
        c.watch(Token);
        c.updateChecks();
        return c;
    }

    /// <summary>
    /// 메인 실행이 끝남: 남은 스레드에 중지를 요청하고 끝나길 기다림 (yield 밖을 실행중이면 yield에 오거나 끝날 때까지).
    /// 오류로 끝났는데 아무도 Join하지 않은 스레드가 있으면 처음 것의 오류
    /// </summary>
    /// <param name="abort">
    /// 메인이 한도를 넘음: yield 밖의 스레드도 다음 확인 지점에서 끝냄
    /// (메인의 finally를 돌리지 않으므로 메인이 알려주길 기다리는 스레드는 스스로 끝나지 않음)
    /// </param>
    internal Exception? FinishThreads(bool abort = false)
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
            {
                t.Stop();
                if (abort)
                    t.Abort();
            }
            foreach (var t in list)
            {
                t.WaitEnd();
                failure ??= t.UnobservedError;
            }
        }
    }

    // 스택이 충분하다고 확인한 주소의 범위 (이 안이면 다시 묻지 않음)
    nuint stackLow, stackSize;
    // 한번 확인하면 이만큼 아래까지는 다시 묻지 않음 (.NET은 64비트에서 128KB가 남았는지 확인하므로 그중 일부)
    const int StackStep = 16 * 1024;

    /// <summary>함수(람다 포함)에 들어갈 때. 이 함수의 깊이를 돌려줌 (<see cref="Exit(int)"/>에 넘김)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [Experimental("JYUNO002")]
    public unsafe int Enter()
    {
        int d = depth + 1;
        if (d > CallDepthLimit)
            throwDepth();
        byte probe;
        if ((nuint)(&probe) - stackLow > stackSize)
            checkStack((nuint)(&probe));
        depth = d;
        Tick();
        return d;
    }

    /// <summary>다른 함수를 부르지 않는 함수에 들어갈 때: 깊이를 세지 않고 한도만 확인</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [Experimental("JYUNO002")]
    public void EnterLeaf()
    {
        if (depth >= CallDepthLimit)
            throwDepth();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void throwDepth() => throw new JyunoLimitException(JyunoErrorCode.CallDepth , $"함수 호출이 너무 깊습니다. (최대 {CallDepthLimit})") { NoFinally = true };

    /// <summary>처음 오는 주소: .NET에 남은 스택을 묻고, 충분하면 확인한 범위를 넓힘</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    void checkStack(nuint address)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw TooDeep();
        // 바로 아래로 이어지면 범위를 넓히고, 아니면 (다른 스레드의 스택일수도 있으므로) 여기서 다시 시작
        nuint high = address < stackLow && stackLow - address < StackStep ? stackLow + stackSize : address;
        stackLow = address - StackStep;
        stackSize = high - stackLow;
    }

    /// <summary>트리를 재귀로 따라가는 곳에서: 스택이 넘쳐서 프로그램이 죽기 전에 오류로</summary>
    internal static void EnsureStack()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw TooDeep();
    }

    internal static JyunoLimitException TooDeep() => new(JyunoErrorCode.Stack , "스택이 부족합니다. (함수 호출이나 식이 너무 깊음)") { NoFinally = true };

    /// <summary>함수에서 나올 때 (<see cref="Enter"/>가 돌려준 깊이)</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [Experimental("JYUNO002")]
    public void Exit(int entered) => depth = entered - 1;

    /// <summary>함수에서 나올 때 (finally에서)</summary>
    [Experimental("JYUNO002")]
    public void Exit() => depth--;

    /// <summary>지금 호출 깊이 (AOT로 만든 코드가 오류를 잡은 뒤에 되돌림)</summary>
    [Experimental("JYUNO002")]
    public int Depth { get => depth; set => depth = value; }

    // ---------- ttl ----------
    internal sealed class TtlFrame
    {
        public long Deadline;
    }
    readonly List<TtlFrame> ttls = new();
    long nearest = long.MaxValue;

    /// <summary>ttl 블록 시작. 시간이 0 이하면 null (블록을 건너뜀)</summary>
    [Experimental("JYUNO002")]
    public object? PushTtl(double seconds)
    {
        if (double.IsNaN(seconds) || seconds <= 0)
            return null;
        long ticks = seconds >= TimeSpan.MaxValue.TotalSeconds / 2 ? long.MaxValue / 2 : (long)(seconds * Stopwatch.Frequency);
        var frame = new TtlFrame { Deadline = Stopwatch.GetTimestamp() + ticks };
        ttls.Add(frame);
        nearest = Math.Min(nearest , frame.Deadline);
        resetAlarm();
        return frame;
    }

    [Experimental("JYUNO002")]
    public void PopTtl(object frame)
    {
        ttls.Remove((TtlFrame)frame);
        nearest = ttls.Count == 0 ? long.MaxValue : ttls.Min(f => f.Deadline);
        resetAlarm();
    }

    // 가장 가까운 시간이 바뀌었으므로 다시 시계를 직접 봄 (늦게 온 옛 타이머는 표시만 한번 더 켬)
    void resetAlarm()
    {
        looks = 0;
        if (alarmed)
            alarm!.Change(Timeout.Infinite , Timeout.Infinite);
        Volatile.Write(ref alarmed , false);
        updateChecks();
    }

    /// <summary>이 ttl 블록의 시간이 지나서 난 예외인지</summary>
    [Experimental("JYUNO002")]
    public static bool IsTtlOf(Exception e , object frame) => e is TtlExpiredException t && t.Frame == frame;

    // ---------- 기다리기 (Jyuno.Wait) ----------

    /// <summary>
    /// 밀리초 동안 기다림. 취소되면 바로 깨어나서 <see cref="OperationCanceledException"/>,
    /// 바깥 ttl의 시간이 먼저 오면 그때 깨어나서 그 ttl 블록을 빠져나감 (<see cref="Tick"/>과 같은 처리)
    /// </summary>
    internal void Wait(long milliseconds)
    {
        if (milliseconds < 0)
            throw new JyunoException(JyunoErrorCode.InvalidArgument , "기다릴 시간은 0 이상이어야 합니다.");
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
            if (limit is not null && !hasTimers)
                until = Math.Min(until , deadline);
            double ms = Math.Ceiling((until - now) * 1000.0 / Stopwatch.Frequency);
            int timeout = ms >= int.MaxValue ? int.MaxValue - 1 : Math.Max(1 , (int)ms);
            // yield 밖의 스레드: 메인이 한도를 넘어 끝나면(Abort) 멈추도록 나누어 기다림
            if (Thread is not null && yieldDepth == 0)
                timeout = Math.Min(timeout , 100);
            if (yieldDepth > 0 && Thread is JyunoThread t)
                t.WaitForStop(timeout , Token);
            else if (Token.CanBeCanceled && hasTimers)
                Token.WaitHandle.WaitOne(timeout);
            else
                System.Threading.Thread.Sleep(timeout);
            Tick();
        }
    }

    // ---------- 오류 ----------

    /// <summary>예외가 처음 지나가는 곳의 위치를 기록 (이미 있으면 그대로)</summary>
    [Experimental("JYUNO002")]
    public void Capture(Exception e)
    {
        try
        {
            if (!e.Data.Contains(LineKey))
            {
                var (unit, line) = Program.Locate(Position);
                e.Data[LineKey] = line;
                e.Data[FileKey] = unit?.File;
            }
        }
        catch (Exception)
        {
            // Data를 쓸수 없는 예외는 위치 없이
        }
    }

    /// <summary>스크립트의 catch가 잡는지 (위치를 먼저 기록함, 예외 필터에서 부르므로 finally보다 먼저 돎)</summary>
    [Experimental("JYUNO002")]
    public bool CatchFilter(Exception e)
    {
        Capture(e);
        return Errors.Catchable(e);
    }

    /// <summary>
    /// 스크립트의 finally를 건너뛸지 정함 (예외 필터용, 항상 false): 호출 깊이, 스택, 메모리의 한도를 넘은 오류면 <paramref name="skip"/>이 true.
    /// 한도를 넘은 자리에서 finally가 함수를 또 부르면 부른 깊이마다 다시 한도까지 내려가서 끝나지 않고, .NET의 스택도 넘침.
    /// 메모리도 finally가 값을 만들 때마다 다시 넘어서 한도가 소용없어짐
    /// </summary>
    [Experimental("JYUNO002")]
    public static bool SkipFinally(Exception e , ref bool skip)
    {
        skip = e is JyunoLimitException { NoFinally: true } or InsufficientExecutionStackException;
        return false;
    }

    /// <summary>실행 밖으로 나가는 예외의 위치 기록 (예외 필터용, 항상 true)</summary>
    [Experimental("JYUNO002")]
    public bool CaptureFilter(Exception e)
    {
        Capture(e);
        return true;
    }

    internal const string LineKey = "Jyuno.Line";
    internal const string FileKey = "Jyuno.File";

    /// <summary>스크립트의 throw</summary>
    [Experimental("JYUNO002")]
    public Exception Throw(object? value)
    {
        var (unit, line) = Program.Locate(Position);
        var e = new JyunoThrownException(value) { Line = line , File = unit?.File };
        Capture(e);
        return e;
    }

    /// <summary>catch의 변수에 넣을 값</summary>
    [Experimental("JYUNO002")]
    public JyunoError ToError(Exception e)
    {
        Capture(e);
        int line = e.Data[LineKey] is int l ? l : Program.Locate(Position).line;
        if (e is JyunoThrownException thrown)
            return new JyunoError(null , thrown.Value , line , e);
        string message = Errors.Describe(e);
        return new JyunoError(message , message , line , e);
    }

    /// <summary>값 없는 throw: 처리중인 오류를 그대로 다시 던짐</summary>
    [Experimental("JYUNO002")]
    public static Exception Rethrow(JyunoError error)
    {
        ExceptionDispatchInfo.Capture(error.Source).Throw();
        return error.Source;
    }
}

/// <summary>ttl 블록의 시간이 지남 (스크립트의 catch로 잡을수 없음)</summary>
internal sealed class TtlExpiredException : Exception
{
    [Experimental("JYUNO002")]
    public TtlExpiredException(ExecContext.TtlFrame frame) : base("ttl의 시간이 지났습니다.") => Frame = frame;
    [Experimental("JYUNO002")]
    public ExecContext.TtlFrame Frame { get; }
}

/// <summary>호스트(C#) 함수가 던진 예외를 감쌈 (스크립트의 catch로 잡을수 없고, 실행 밖에서 원래 예외로 나옴)</summary>
internal sealed class HostException : Exception
{
    [Experimental("JYUNO002")]
    public HostException(Exception inner) : base(inner.Message , inner) { }
}
