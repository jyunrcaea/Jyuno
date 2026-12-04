using System.Runtime.ExceptionServices;

namespace Jyuno.Execution;

/// <summary>
/// 스크립트의 스레드 (Jyuno.Thread.New). 같은 프로그램의 전역 변수와 붙잡은 변수를 함께 씀.
/// 일시정지와 중지는 요청만 하고, 스레드가 yield 블록 안의 확인 지점에 왔을 때 처리함.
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

    internal JyunoThread(ExecContext parent , Action body)
    {
        this.parent = parent;
        this.body = body;
    }

    /// <summary>Created, Running, Paused, Stopped, Finished, Failed</summary>
    public string State => state;
    internal bool HasRequest => requests != 0;
    internal bool StopRequested => (requests & StopBit) != 0;

    public void Run()
    {
        lock (gate)
        {
            if (thread is not null)
                throw new JyunoException("이미 실행한 스레드입니다.");
            var ctx = this.ctx = parent.CreateChild(this);
            thread = new Thread(() => main(ctx)) { IsBackground = true , Name = "Jyuno thread" };
            state = "Running";
        }
        var root = parent.Program.Context;   // 메인 문맥이 모든 스레드를 기억함
        lock (root.Threads)
            root.Threads.Add(this);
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
            error = Errors.Finish(e , ctx);
            ctx.Capture(error);   // 줄 번호는 이 스레드의 것 (Join한 곳이 아님)
            state = "Failed";
        }
        finally
        {
            ExecContext.Current = null;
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

    /// <summary>끝날 때까지 기다림. 스레드가 오류로 끝났으면 그 오류를 다시 던짐</summary>
    public void Join(ExecContext ctx)
    {
        if (thread is null)
            throw new JyunoException("실행하지 않은 스레드는 기다릴수 없습니다.");
        while (!ended.Wait(20 , ctx.Token))
            ctx.Tick();
        if (error is not null)
            ExceptionDispatchInfo.Capture(error).Throw();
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
