using System.Runtime.ExceptionServices;
using Jyuno.Execution;

namespace Jyuno;

/// <summary>
/// 스크립트의 스레드 (<c>Jyuno.Thread { }</c>). 같은 프로그램의 전역 변수와 붙잡은 변수를 함께 씁니다.
/// 일시정지와 중지는 요청만 하고, 스레드가 yield 블록 안의 확인 지점에 왔을 때 처리합니다.
/// </summary>
public sealed class JyunoThread
{
    const int PauseBit = 1, StopBit = 2;

    readonly Action body;
    readonly ExecContext parent;
    ExecContext? ctx;
    readonly object gate = new();
    readonly ManualResetEventSlim stopSignal = new(false);
    readonly ManualResetEventSlim ended = new(false);
    volatile int requests;
    volatile string state = "Created";
    bool stopping;
    Thread? thread;
    Exception? error;
    // 호스트 함수가 던진 예외로 끝남: Join에서도 스크립트의 catch가 잡지 못하게 HostException으로 다시 던짐
    bool hostError;
    // Join으로 오류를 받아 감 (Run이 끝날 때 다시 던지지 않음)
    volatile bool observed;

    internal JyunoThread(ExecContext parent , Action body)
    {
        this.parent = parent;
        this.body = body ?? throw new JyunoException(JyunoErrorCode.NullValue , "스레드가 실행할 함수가 null입니다.");
    }

    /// <summary>Created, Running, Paused, Stopped, Finished, Failed</summary>
    public string State => state;
    /// <summary>시작했고 아직 끝나지 않음</summary>
    public bool IsAlive => thread is not null && !ended.IsSet;
    internal bool HasRequest => requests != 0;
    internal bool StopRequested => (requests & StopBit) != 0;
    internal bool Ended => ended.IsSet;
    /// <summary>오류로 끝났고 아무도 Join하지 않음</summary>
    internal Exception? UnobservedError => ended.IsSet && !observed ? error : null;

    public void Run()
    {
        var root = parent.Main;   // 메인 문맥이 모든 스레드를 기억함
        lock (root.Threads)
        {
            lock (gate)
            {
                if (thread is not null)
                    throw new JyunoException(JyunoErrorCode.InvalidOperation , "이미 실행한 스레드입니다.");
                // 끝난 스레드는 잊음 (Join하지 않은 오류는 Run이 끝날 때 던지므로 남김)
                root.Threads.RemoveAll(t => t.Ended && t.UnobservedError is null);
                int alive = root.Threads.Count(t => !t.Ended);
                if (alive >= parent.MaxThreads)
                    throw new JyunoLimitException(JyunoErrorCode.ThreadCount , $"스레드는 한번에 {parent.MaxThreads}개까지 실행할수 있습니다.");
                var ctx = this.ctx = parent.CreateChild(this);
                thread = new Thread(() => main(ctx)) { IsBackground = true , Name = "Jyuno thread" };
                state = "Running";
                root.Threads.Add(this);
            }
        }
        thread.Start();
    }

    void main(ExecContext ctx)
    {
        ExecContext.Current = ctx;
        try
        {
            body();
            state = "Finished";
        }
        catch (ThreadStopException)
        {
            state = "Stopped";
        }
        catch (Exception e)
        {
            hostError = e is HostException;
            error = Errors.Finish(e , ctx);
            ctx.Capture(error);   // 줄 번호는 이 스레드의 것 (Join한 곳이 아님)
            state = "Failed";
        }
        finally
        {
            ExecContext.Current = null;
            ctx.Unwatch();
            ended.Set();
        }
    }

    public void Pause()
    {
        lock (gate)
            requests |= PauseBit;
        ctx?.Poke();
    }

    public void Resume()
    {
        lock (gate)
        {
            requests &= ~PauseBit;
            Monitor.PulseAll(gate);
        }
    }

    public void Stop()
    {
        lock (gate)
        {
            requests |= StopBit;
            Monitor.PulseAll(gate);
        }
        ctx?.Poke();
        stopSignal.Set();
    }

    /// <summary>메인이 한도를 넘어서 끝남: yield 밖이라도 끝냄</summary>
    internal void Abort() => ctx?.Abort();

    /// <summary>
    /// 끝날 때까지 (음수면 끝없이, 아니면 밀리초까지) 기다림. 끝났으면 true.
    /// 스레드가 오류로 끝났으면 그 오류를 다시 던짐. 기다리는 동안에도 <paramref name="ctx"/>의 확인 지점을 지남 (취소, ttl, yield 안이면 일시정지와 중지)
    /// </summary>
    public bool Join(ExecContext ctx , long milliseconds)
    {
        if (thread is null)
            throw new JyunoException(JyunoErrorCode.InvalidOperation , "실행하지 않은 스레드는 기다릴수 없습니다.");
        if (ctx.Thread == this)
            throw new JyunoException(JyunoErrorCode.InvalidOperation , "스레드가 자기 자신을 기다릴수 없습니다.");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            long left = milliseconds < 0 ? long.MaxValue : milliseconds - watch.ElapsedMilliseconds;
            if (ended.Wait((int)Math.Clamp(left , 0 , 20) , ctx.Token))
                break;
            ctx.Tick();
            if (left <= 0)
                return false;
        }
        if (error is not null)
        {
            observed = true;
            // 메인에서 호스트 예외를 잡지 못하는 것처럼 Join한 곳에서도 잡지 못함 (밖으로 나가면 호스트는 원래 예외를 받음)
            if (hostError)
                throw new HostException(error);
            ExceptionDispatchInfo.Capture(error).Throw();
        }
        return true;
    }

    internal void WaitEnd()
    {
        if (thread is not null)
            ended.Wait();
    }

    /// <summary>Jyuno.Wait: yield 안에서는 중지 요청이 오면 일찍 깸</summary>
    internal void WaitForStop(int timeout , CancellationToken token) => stopSignal.Wait(timeout , token);

    /// <summary>확인 지점에서 요청을 처리 (이 스레드에서 부름)</summary>
    internal void Honor(ExecContext ctx)
    {
        if (stopping)
            return;
        if ((requests & PauseBit) != 0 && (requests & StopBit) == 0)
        {
            lock (gate)
            {
                state = "Paused";
                while ((requests & PauseBit) != 0 && (requests & StopBit) == 0)
                {
                    Monitor.Wait(gate , 50);
                    ctx.Token.ThrowIfCancellationRequested();
                }
                state = "Running";
            }
        }
        if ((requests & StopBit) != 0)
        {
            stopping = true;
            throw new ThreadStopException();
        }
    }
}

/// <summary>스레드의 중지 (스크립트의 catch로 잡을수 없고 finally는 돎)</summary>
internal sealed class ThreadStopException : Exception
{
    public ThreadStopException() : base("스레드가 중지되었습니다.") { }
}
