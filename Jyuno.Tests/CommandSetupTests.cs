using Jyuno.Analysis;
using Jyuno.Language;

namespace Jyuno.Tests;

//명령어 묶음 (1.9.0부터): new Runtime(), Runtime.AddCommands, JyunoCommandSetup
public class CommandSetupTests
{
    static Runtime NewRuntime(params JyunoCommandSetup[] setups)
    {
        Runtime runtime = new();
        runtime.AddCommands(setups);
        return runtime;
    }
    static JyunoCommandSetup Functions(params JyunoCommandFunction[] functions) => new(functions);
    static JyunoCommandFunction Returns(string name , object? value) => new(name , _ => value);

    //묶음 안에 넣은 묶음까지 포함한 이름들
    static SortedSet<string> Names(JyunoCommandSetup setup)
    {
        SortedSet<string> names = new(StringComparer.Ordinal);
        foreach (JyunoCommandSetup inner in setup.Setups)
            names.UnionWith(Names(inner));
        names.UnionWith(setup.Functions.Select(f => f.Name));
        names.UnionWith(setup.Properties.Select(p => p.Name));
        return names;
    }

    [Fact]
    public void NewRuntime_HasOnlyEssentialCommands()
    {
        var globals = new Runtime().GetGlobals();
        Assert.Equal(Names(JyunoCommandSetup.Essential) , new SortedSet<string>(globals.Keys , StringComparer.Ordinal));
        Assert.True(globals["add"].Builtin);
        Assert.True(globals["string.split"].Builtin);
        Assert.Equal(true , globals["true"].Value);
        Assert.False(globals.ContainsKey("math.pi"));
        Assert.False(globals.ContainsKey("console.writeline"));
        Assert.Equal(3L , new Runtime().Create().ExecuteLine("(add 1 2)"));
    }

#pragma warning disable CS0618 //1.9.x까지 남겨둔 플래그와 같은지 비교
    [Fact]
    public void Presets_MatchLegacyFlags()
    {
        static string Show(IReadOnlyDictionary<string , GlobalName> globals)
            => string.Join("\n" , globals.OrderBy(p => p.Key , StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value.Kind} {p.Value.Builtin} {p.Value.Value}"));
        for (int flags = 0 ; flags < 16 ; flags++)
        {
            List<JyunoCommandSetup> setups = new();
            if ((flags & 1) != 0) setups.Add(JyunoCommandSetup.Console);
            if ((flags & 2) != 0) setups.Add(JyunoCommandSetup.Math);
            if ((flags & 4) != 0) setups.Add(JyunoCommandSetup.File);
            if ((flags & 8) != 0) setups.Add(JyunoCommandSetup.Runtime);
            string legacy = Show(new Runtime((Runtime.AddJyunoCommandType)flags).GetGlobals());
            Assert.Equal(legacy , Show(NewRuntime(setups.ToArray()).GetGlobals()));
        }
        //1.9.0의 Default와 All에는 플래그에 없는 시간 명령어도 들어있음
        Assert.Equal(Show(new Runtime(Runtime.AddJyunoCommandType.Default).GetGlobals()) , Show(NewRuntime(JyunoCommandSetup.Console , JyunoCommandSetup.Math).GetGlobals()));
        Assert.Equal(Show(new Runtime(Runtime.AddJyunoCommandType.Default | Runtime.AddJyunoCommandType.File).GetGlobals()) ,
            Show(NewRuntime(JyunoCommandSetup.Default , JyunoCommandSetup.File).GetGlobals().Where(o => !Names(JyunoCommandSetup.DateTime).Contains(o.Key)).ToDictionary(o => o.Key , o => o.Value)));
        Assert.Equal(Show(new Runtime(Runtime.AddJyunoCommandType.All).GetGlobals()) , Show(NewRuntime(JyunoCommandSetup.Console , JyunoCommandSetup.Math , JyunoCommandSetup.File , JyunoCommandSetup.Runtime).GetGlobals()));
    }

    [Fact]
    public void LegacyJyunoCommands_StillFillDictionary()
    {
        VariableDictionary dict = new();
        JyunoCommands.AddDefault(dict);
        JyunoCommands.AddMath(dict);
        Assert.Equal(Names(JyunoCommandSetup.Essential).Union(Names(JyunoCommandSetup.Math)).OrderBy(o => o , StringComparer.Ordinal) , dict.Keys.OrderBy(o => o , StringComparer.Ordinal));
        //이미 있는 이름은 그대로 (1.8.x와 같음)
        VariableDictionary kept = new();
        kept.AddFunction("math.pi" , _ => 1L);
        JyunoCommands.AddMath(kept);
        Assert.IsType<NativeFunction>(kept["math.pi"]);
        Assert.IsType<NativeConstantVariable>(dict["math.pi"]);
    }
#pragma warning restore CS0618

    [Fact]
    public void Presets_AreNestedAndDisjoint()
    {
        Assert.Equal(new[] { JyunoCommandSetup.Console , JyunoCommandSetup.Math , JyunoCommandSetup.DateTime } , JyunoCommandSetup.Default.Setups);
        Assert.Equal(new[] { JyunoCommandSetup.Console , JyunoCommandSetup.Math , JyunoCommandSetup.File , JyunoCommandSetup.Runtime , JyunoCommandSetup.DateTime } , JyunoCommandSetup.All.Setups);
        Assert.Empty(JyunoCommandSetup.Default.Functions);
        Assert.Empty(JyunoCommandSetup.All.Properties);
        Assert.Contains(JyunoCommandSetup.Math.Functions , f => f.Name == "math.sin");
        Assert.Contains(JyunoCommandSetup.Math.Properties , p => p.Name == "math.pi");
        var groups = new[] { JyunoCommandSetup.Essential , JyunoCommandSetup.Console , JyunoCommandSetup.Math , JyunoCommandSetup.File , JyunoCommandSetup.Runtime , JyunoCommandSetup.DateTime };
        Assert.Equal(groups.Sum(g => Names(g).Count) , groups.SelectMany(Names).Distinct().Count());
    }

    [Fact]
    public void CustomSetup_FunctionsAndProperties()
    {
        object? value = 1L;
        JyunoCommandSetup game = new(
            functions: new[] { new JyunoCommandFunction("game.double" , args => (long)args[0]! * 2) } ,
            properties: new[] {
                new JyunoCommandProperty("game.value" , () => value , v => value = v) ,
                new JyunoCommandProperty("game.readonly" , () => "r") ,
                JyunoCommandProperty.Constant("game.version" , 3L)
            });
        Runtime runtime = NewRuntime(game);
        Interpreter interpreter = runtime.Create(new[] { "game.value = (game.double 21)" , "return (list game.value game.readonly game.version)" });
        Assert.Equal(new List<object?> { 42L , "r" , 3L } , interpreter.Run());
        Assert.Equal(42L , value);
        Assert.Contains("읽기 전용" , Assert.Throws<JyunoException>(() => runtime.Create().ExecuteLine("game.readonly = 1")).Message);
        Assert.Throws<JyunoException>(() => runtime.Create().ExecuteLine("game.version = 1"));

        var globals = runtime.GetGlobals();
        Assert.Equal(GlobalKind.Function , globals["game.double"].Kind);
        Assert.False(globals["game.double"].Builtin);
        Assert.Equal(GlobalKind.Variable , globals["game.value"].Kind);
        Assert.Equal(GlobalKind.Variable , globals["game.readonly"].Kind);
        Assert.Equal(GlobalKind.Constant , globals["game.version"].Kind);
        Assert.Equal(3L , globals["game.version"].Value);
    }

    [Fact]
    public void NestedSetupsComeFirst_AndLastOneWins()
    {
        JyunoCommandSetup inner = Functions(Returns("a" , "inner") , Returns("b" , "inner"));
        JyunoCommandSetup outer = new(functions: new[] { Returns("a" , "outer") } , setups: new[] { inner });
        Runtime runtime = NewRuntime(outer);
        Assert.Equal("outer" , runtime.Create().ExecuteLine("(a)"));
        Assert.Equal("inner" , runtime.Create().ExecuteLine("(b)"));
        //나중에 넘긴 묶음이 이김
        Assert.Equal("inner" , NewRuntime(outer , inner).Create().ExecuteLine("(a)"));
        //같은 묶음이 여러번 들어와도 오류 없음
        Runtime twice = NewRuntime(JyunoCommandSetup.Math , JyunoCommandSetup.Math , new JyunoCommandSetup(setups: new[] { JyunoCommandSetup.Math , JyunoCommandSetup.Default }));
        Assert.Equal(Math.PI , twice.Create().ExecuteLine("math.pi"));
        //같은 묶음 안에서는 함수 다음에 프로퍼티
        Runtime same = NewRuntime(new JyunoCommandSetup(new[] { Returns("x" , 1L) } , new[] { JyunoCommandProperty.Constant("x" , 2L) }));
        Assert.Equal(GlobalKind.Constant , same.GetGlobals()["x"].Kind);
    }

    [Fact]
    public void AddCommands_OverwritesEssentialAndHostCommands()
    {
        Runtime runtime = new();
        Assert.True(runtime.AddFunction("host.f" , _ => 1L));
        runtime.AddCommands(Functions(Returns("host.f" , 2L) , Returns("length" , -1L)));
        Assert.Equal(2L , runtime.Create().ExecuteLine("(host.f)"));
        Assert.Equal(-1L , runtime.Create().ExecuteLine("(length 'abc')"));
        //Native JS는 필수 명령어가 아닌 이름을 프로그램의 함수로 부름
        Assert.False(runtime.GetGlobals()["length"].Builtin);
        //AddFunction은 그대로 이미 있는 이름을 바꾸지 않음
        Assert.False(runtime.AddFunction("length" , _ => 0L));

        runtime.AddCommands(JyunoCommandSetup.Essential);
        Assert.Equal(3L , runtime.Create().ExecuteLine("(length 'abc')"));
        Assert.True(runtime.GetGlobals()["length"].Builtin);
        Assert.Equal(2L , runtime.Create().ExecuteLine("(host.f)"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Overwrite_IsSeenByExistingInterpreter_OnNextRun(bool optimize)
    {
        Runtime runtime = NewRuntime(JyunoCommandSetup.Math , Functions(new JyunoCommandFunction("f" , args => args[0])));
        Interpreter interpreter = runtime.Create(new[] {
            "func g" ,
            "  return (list math.pi (add 1 2) (f 1) (less 1 2))" ,
            "endfunc" ,
            "l = (list)" ,
            "i = 0" ,
            "while (less i 2)" ,
            "  list.push l (add 1 2)" ,
            "  i = add i 1" ,
            "end" ,
            "return (list math.pi (add 1 2) (f 1) (g) l)"
        });
        interpreter.EscapeAnalysis = optimize;
        interpreter.Inlining = optimize;
        List<object?> before = new() { 3L , 3L };
        Assert.Equal(new List<object?> { Math.PI , 3L , 1L , new List<object?> { Math.PI , 3L , 1L , true } , before } , interpreter.Run());

        runtime.AddCommands(new JyunoCommandSetup(
            functions: new[] { Returns("add" , "added") , Returns("f" , "new f") , Returns("less" , false) } ,
            properties: new[] { JyunoCommandProperty.Constant("math.pi" , 3L) }));
        Assert.Equal(new List<object?> { 3L , "added" , "new f" , new List<object?> { 3L , "added" , "new f" , false } , new List<object?>() } , interpreter.Run());
    }

    [Fact]
    public void Overwrite_ByHostFunctionDuringRun()
    {
        Runtime runtime = new();
        runtime.AddCommands(Functions(Returns("v" , "old") , new JyunoCommandFunction("swap" , _ => {
            runtime.AddCommands(Functions(Returns("v" , "new")));
            return null;
        })));
        Interpreter interpreter = runtime.Create(new[] {
            "func read" ,
            "  return (v)" ,
            "endfunc" ,
            "a = (v)" ,
            "b = (read)" ,
            "swap" ,
            "return (list a b (v) (read))"
        });
        Assert.Equal(new List<object?> { "old" , "old" , "new" , "new" } , interpreter.Run());
    }

    [Fact]
    public void RemovedName_StaysHidden_AfterOverwrite()
    {
        Runtime runtime = NewRuntime(Functions(Returns("v" , 1L)));
        Interpreter interpreter = runtime.Create(new[] { "v =" });
        interpreter.Run();
        runtime.AddCommands(Functions(Returns("v" , 2L)));
        Assert.Throws<JyunoException>(() => interpreter.ExecuteLine("(v)"));
        Assert.Equal(2L , runtime.Create().ExecuteLine("(v)"));
    }

    [Fact]
    public void Setup_IsCopiedAndValidated()
    {
        List<JyunoCommandFunction> list = new() { Returns("a" , 1L) };
        JyunoCommandSetup setup = new(list);
        list.Add(Returns("b" , 2L));
        Assert.Single(setup.Functions);
        Assert.Throws<NotSupportedException>(() => ((IList<JyunoCommandFunction>)setup.Functions).Add(Returns("c" , 3L)));
        Assert.Throws<ArgumentException>(() => new JyunoCommandSetup(new JyunoCommandFunction[] { null! }));
        Assert.Throws<ArgumentException>(() => new JyunoCommandSetup(properties: new JyunoCommandProperty[] { null! }));
        Assert.Throws<ArgumentNullException>(() => new JyunoCommandFunction(null! , _ => null));
        Assert.Throws<ArgumentNullException>(() => new JyunoCommandFunction("x" , null!));
        Assert.Throws<ArgumentNullException>(() => new JyunoCommandProperty("x" , null!));
        Assert.Throws<ArgumentNullException>(() => JyunoCommandProperty.Constant(null! , 1L));

        JyunoCommandSetup empty = default;
        Assert.Empty(empty.Functions);
        Assert.Empty(empty.Properties);
        Assert.Empty(empty.Setups);
        Runtime runtime = new();
        runtime.AddCommands(empty);
        runtime.AddCommands();
        runtime.AddCommands(new List<JyunoCommandSetup> { JyunoCommandSetup.Math });
        Assert.Equal(Math.PI , runtime.Create().ExecuteLine("math.pi"));
        Assert.Throws<ArgumentNullException>(() => runtime.AddCommands((IEnumerable<JyunoCommandSetup>)null!));
    }

    [Fact]
    public void Preset_CanBeFiltered()
    {
        JyunoCommandSetup paths = new(
            JyunoCommandSetup.File.Functions.Where(f => f.Name.StartsWith("path.")) ,
            JyunoCommandSetup.File.Properties.Where(p => p.Name.StartsWith("path.")));
        Runtime runtime = NewRuntime(paths);
        var globals = runtime.GetGlobals();
        Assert.True(globals.ContainsKey("path.combine"));
        Assert.True(globals.ContainsKey("path.sep"));
        Assert.False(globals.ContainsKey("file.read"));
        Assert.False(globals.ContainsKey("directory.create"));
        Assert.Equal(Path.Combine("a" , "b") , runtime.Create().ExecuteLine("(path.combine 'a' 'b')"));
    }

    [Fact]
    public void SetupFunction_CountsReturnedValueLikeAddFunction()
    {
        //프로그램이 만든 함수가 돌려준 큰 값은 AddFunction처럼 메모리 한도에서 셈
        Runtime runtime = NewRuntime(Functions(new JyunoCommandFunction("big" , _ => new string('a' , 4_000_000))));
        Interpreter interpreter = runtime.Create(new[] { "x = (big)" , "y = (list x)" , "i = 0" , "while (less i 10)" , "  i = add i 1" , "end" });
        interpreter.MemoryLimit = 1024 * 1024;
        Assert.Throws<JyunoLimitException>(() => interpreter.Run());
    }
}
