using System.Runtime.CompilerServices;
using System.Text;
using Jyuno.Library;

namespace Jyuno.Execution;

/// <summary>
/// 값을 글로 바꾸는 동안 쓰는 곳 (<see cref="Values.Show"/>). 다 만든 뒤가 아니라 쓰는 도중에
/// <see cref="Runtime.MaxStringLength"/>, <see cref="Runtime.MemoryLimit"/>, 취소와 ttl, 남은 스택을 확인합니다.
/// 메모리는 세지 않고 (결과를 쓰는 곳에서 셈) 남은 양에 들어가는지만 봅니다.
/// </summary>
sealed class ShowWriter
{
    readonly StringBuilder sb = new();
    // 이 길이를 넘으면 멈춤 (문자열 길이의 상한과 남은 메모리 중 작은 쪽)
    readonly long room;
    long left;
    int count;

    public ShowWriter()
    {
        room = Limits.MaxStringLength;
        if (Memory.Active && ExecContext.Current?.Meter is MemoryMeter m)
            room = Math.Min(room , Memory.StringRoom(m.Limit - m.Used));
        left = room;
    }

    public void Append(string s)
    {
        if ((left -= s.Length) < 0)
            tooLong();
        sb.Append(s);
        if ((++count & 1023) == 0)
            Limits.Poll();
    }

    /// <summary>안에 다른 값이 든 값에 들어갈 때: 깊은 값이 스택을 다 쓰지 않게</summary>
    public static void Enter()
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw ExecContext.TooDeep();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    void tooLong()
    {
        if (room < Limits.MaxStringLength)
            ExecContext.Current!.Meter!.TooMuch();
        Limits.Length(room + 1);
    }

    public override string ToString() => sb.ToString();
}
