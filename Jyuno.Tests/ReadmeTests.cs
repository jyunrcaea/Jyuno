#nullable enable
using Jyuno.Library;

namespace Jyuno.Tests;

public class ReadmePlayer
{
    [JyunoMember] public int Hp { get; set; } = 100;
    [JyunoMember] public string Name { get; init; } = "지윤";
    [JyunoMember] public void Heal(int amount) => Hp += amount;
    public void Delete() { }
}

[JyunoNamespace("Game"), JyunoType(typeof(ReadmePlayer) , "Player")]
public static class ReadmeApi
{
    [ThreadStatic] static ReadmePlayer? me;
    public static ReadmePlayer Me => me ??= new();
    public static void Reset() => me = null;
}

/// <summary>README의 예제가 그대로 됨</summary>
public class ReadmeTests
{
    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void HostObjects(ExecutionMode mode)
    {
        ReadmeApi.Reset();
        var runtime = Runtime.CreateSandboxed();
        runtime.AddLibrary(JyunoLibrary.Default);
        runtime.AddType(typeof(ReadmeApi));
        var output = new StringWriter();
        runtime.Out = output;
        runtime.Run("using Jyuno\nusing Game\nPlayer p = Me\np.Heal 10\np.Hp -= 3\nConsole.WriteLine $\"{p.Name} {p.Hp}\"" , mode);
        Assert.Equal("지윤 107" , output.ToString().Trim());
        Assert.Contains("[JyunoMember]" , Assert.Throws<JyunoCompileException>(() => runtime.Compile("using Game\nMe.Delete")).Message);
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void Callbacks(ExecutionMode mode)
    {
        var script = Runtime.CreateSandboxed().Compile("double time = 0\nint ticks = 0\nvoid OnTick { double dt =>\n    time += dt\n    ticks += 1\n}\nint Count { => ticks }" , mode: mode);
        using var stop = new CancellationTokenSource();
        script.Run();
        var onTick = script.GetFunction<Action<double>>("OnTick");
        var count = script.GetFunction<Func<int>>("Count");
        for (int i = 0 ; i < 3 ; i++)
            script.Call(() => onTick(0.5) , stop.Token);
        int n = script.Call(() => count());
        Assert.Equal((3, 1.5) , (n, script.GetGlobal("time")));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void Instances(ExecutionMode mode)
    {
        var script = Runtime.CreateSandboxed().Compile("int room = 0\nint sum = 0\nvoid Update { repeat 100 { sum += room } }" , mode: mode);
        var sums = new int[20];
        Parallel.For(0 , sums.Length , room => {
            var instance = script.CreateInstance();
            instance.Run();
            instance.SetGlobal("room" , room);
            instance.Call(instance.GetFunction<Action>("Update"));
            sums[room] = (int)instance.GetGlobal("sum")!;
        });
        Assert.Equal(Enumerable.Range(0 , sums.Length).Select(i => i * 100) , sums);
    }
}
