using System.Runtime.CompilerServices;

namespace Jyuno.Execution;

/// <summary>
/// 이름으로 쓴 함수 값 하나 (<c>Map Twice list</c>의 Twice). 컴파일한 코드는 인스턴스들이 함께 쓰지만 함수 값은
/// 만든 인스턴스를 기억해야 해서, 인스턴스마다 하나씩 만들어 둠 (마지막에 쓴 인스턴스의 것은 바로 찾음)
/// </summary>
/// <param name="key">같은 값인지 가르는 것 (스크립트 함수는 그 함수, 아니면 자기 자신)</param>
/// <param name="make">인스턴스의 메인 문맥 → 델리게이트</param>
sealed class FunctionValue<D>(object? key , Func<ExecContext , Delegate> make) where D : Delegate
{
    sealed class Entry(ExecContext home , D value)
    {
        public readonly ExecContext Home = home;
        public readonly D Value = value;
    }
    Entry? last;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public D Get(ExecContext ctx) => last is { } e && ReferenceEquals(e.Home , ctx.Main) ? e.Value : find(ctx.Main);

    D find(ExecContext home)
    {
        var value = (D)home.FunctionValue(key ?? this , make);
        last = new Entry(home , value);
        return value;
    }
}
