using Jyuno.Language;
using System.Collections.ObjectModel;

namespace Jyuno;

/// <summary>
/// 런타임에 추가할 명령어 묶음 (1.9.0부터, <see cref="Jyuno.Runtime.AddCommands"/>).
/// 함수(<see cref="Functions"/>), 프로퍼티(<see cref="Properties"/>), 다른 묶음(<see cref="Setups"/>)을 각각 목록으로 담습니다.
/// <para>
/// Jyuno가 제공하는 명령어는 <see cref="Console"/>, <see cref="Math"/>, <see cref="File"/>, <see cref="Runtime"/> 같은 정적 프로퍼티로 꺼내 쓰고,
/// 프로그램의 명령어도 같은 방법으로 묶어서 추가할수 있습니다. 묶음 안에 묶음을 넣을수 있으므로(<see cref="Default"/>, <see cref="All"/>) 필요한 것만 골라 조립하세요.
/// </para>
/// <code>
/// Runtime runtime = new();
/// runtime.AddCommands(JyunoCommandSetup.Math , JyunoCommandSetup.Console);
/// runtime.AddCommands(new JyunoCommandSetup(functions: new[] { new JyunoCommandFunction("hello" , args => "hi") }));
/// </code>
/// 값을 만든 뒤에는 바꿀수 없습니다. (목록은 만들 때 복사해 둠)
/// </summary>
public readonly struct JyunoCommandSetup
{
    /// <summary>명령어 묶음을 만듭니다. 목록은 복사해 두므로, 넘긴 컬렉션을 나중에 바꿔도 이 묶음은 바뀌지 않습니다.</summary>
    /// <param name="functions">스크립트에서 호출할 함수들</param>
    /// <param name="properties">스크립트에서 읽고 쓸 프로퍼티(변수, 상수)들</param>
    /// <param name="setups">함께 추가할 다른 묶음들 (이 묶음의 함수/프로퍼티보다 먼저 추가됨)</param>
    public JyunoCommandSetup(IEnumerable<JyunoCommandFunction>? functions = null , IEnumerable<JyunoCommandProperty>? properties = null , IEnumerable<JyunoCommandSetup>? setups = null)
    {
        this.functions = copy(functions , nameof(functions));
        this.properties = copy(properties , nameof(properties));
        this.setups = setups is null ? null : Array.AsReadOnly(setups.ToArray());
    }

    readonly ReadOnlyCollection<JyunoCommandFunction>? functions;
    readonly ReadOnlyCollection<JyunoCommandProperty>? properties;
    readonly ReadOnlyCollection<JyunoCommandSetup>? setups;

    /// <summary>이 묶음의 함수들 (안에 넣은 묶음의 함수는 <see cref="Setups"/>에 있음)</summary>
    public IReadOnlyList<JyunoCommandFunction> Functions => functions ?? (IReadOnlyList<JyunoCommandFunction>)Array.Empty<JyunoCommandFunction>();
    /// <summary>이 묶음의 프로퍼티들 (안에 넣은 묶음의 프로퍼티는 <see cref="Setups"/>에 있음)</summary>
    public IReadOnlyList<JyunoCommandProperty> Properties => properties ?? (IReadOnlyList<JyunoCommandProperty>)Array.Empty<JyunoCommandProperty>();
    /// <summary>이 묶음 안에 넣은 다른 묶음들</summary>
    public IReadOnlyList<JyunoCommandSetup> Setups => setups ?? (IReadOnlyList<JyunoCommandSetup>)Array.Empty<JyunoCommandSetup>();

    static ReadOnlyCollection<T>? copy<T>(IEnumerable<T>? items , string name) where T : class
    {
        if (items is null)
            return null;
        T[] array = items.ToArray();
        if (Array.IndexOf(array , null) >= 0)
            throw new ArgumentException("목록에 null이 들어있습니다." , name);
        return Array.AsReadOnly(array);
    }

    //추가하는 순서: 안에 넣은 묶음(차례대로, 그 안의 묶음부터) → 이 묶음의 함수 → 이 묶음의 프로퍼티
    //같은 이름이 여러번 나오면 오류 없이 나중 것이 남음 (같은 묶음이 두번 들어와도 그대로 다시 추가)
    internal void ForEach(Action<string , Func<Jyuno.Runtime? , object> , CommandOrigin> add)
    {
        if (setups is not null)
        {
            foreach (JyunoCommandSetup setup in setups)
                setup.ForEach(add);
        }
        if (functions is not null)
        {
            foreach (JyunoCommandFunction function in functions)
                add(function.Name , function.Create , function.Origin);
        }
        if (properties is not null)
        {
            foreach (JyunoCommandProperty property in properties)
                add(property.Name , property.Create , property.Origin);
        }
    }

    //1.9.x까지 남겨둔 JyunoCommands.AddDefault 등: 런타임 없이 VariableDictionary에 추가 (이미 있는 이름은 그대로)
    internal void AddTo(VariableDictionary dict)
    {
        ForEach((name , create , _) => {
            if (!dict.ContainsKey(name))
                dict.Add(name , create(null));
        });
    }

    /// <summary>
    /// Jyuno의 필수 명령어 (null, true, false, int, add, length, string.*, array.*, list.* 등).
    /// 모든 런타임에 처음부터 들어있습니다. (같은 이름을 다른 명령어로 바꿨다면, 이 묶음을 다시 추가해 되돌릴수 있음)
    /// </summary>
    public static JyunoCommandSetup Essential { get; } = JyunoCommands.Build(JyunoCommands.AddEssential , CommandOrigin.Essential);
    /// <summary>콘솔 입출력 (console.write, console.readline 등, Windows에서는 console.title)</summary>
    public static JyunoCommandSetup Console { get; } = JyunoCommands.Build(JyunoCommands.AddConsole , CommandOrigin.Library);
    /// <summary>수학 (math.pi, math.sin, math.random 등)</summary>
    public static JyunoCommandSetup Math { get; } = JyunoCommands.Build(JyunoCommands.AddMath , CommandOrigin.Library);
    /// <summary>
    /// 파일, 디렉토리, 경로 (file.*, directory.*, path.*).
    /// 주의, 이 묶음을 추가하면 스크립트가 사용자의 파일 및 디렉터리를 조작할수 있습니다.
    /// </summary>
    public static JyunoCommandSetup File { get; } = JyunoCommands.Build(Files.Add , CommandOrigin.Library);
    /// <summary>
    /// 런타임 명령어: 다른 스크립트 파일을 불러와서 실행(runtime.load)하거나, 같은 런타임에 새 인터프리터를 만들어 다른 스레드에서 실행(interpret)하고,
    /// 인터프리터를 끝내거나(runtime.exit) 메모리 한도(runtime.memorylimit)와 인터프리터 목록(runtime.interpreters)을 읽습니다.
    /// 주의, 이 묶음을 추가하면 스크립트가 스크립트 파일(<see cref="Jyuno.Runtime.ReadScript"/>로 바꿀수 있음)을 읽고 스레드를 만들수 있습니다.
    /// </summary>
    public static JyunoCommandSetup Runtime { get; } = JyunoCommands.Build(Interpreter.AddRuntimeCommands , CommandOrigin.Runtime);
    /// <summary>
    /// 시간 (1.9.0부터): C#의 DateTime, TimeSpan을 옮긴 <c>datetime</c>, <c>timespan</c> 구조체 값과 <c>datetime.now</c>, <c>datetime.parse</c>, <c>timespan.fromseconds</c> 등.
    /// 값은 바꿀수 없으며(필드는 상수, <c>d.adddays 1</c> 같은 함수는 새 값을 돌려줌), 연산자(+, -, *, /, 비교)를 쓸수 있습니다.
    /// </summary>
    public static JyunoCommandSetup DateTime { get; } = JyunoCommands.Build(Interpreter.AddDateTimeCommands , CommandOrigin.Library);
    /// <summary>사용자의 보안에 해를 끼치지 않는 기본적인 기능 (<see cref="Console"/>, <see cref="Math"/>, <see cref="DateTime"/>. 콘솔과 수학은 1.8.x까지 <c>new Runtime()</c>에 들어있던 명령어)</summary>
    public static JyunoCommandSetup Default { get; } = new(setups: new[] { Console , Math , DateTime });
    /// <summary>Jyuno에서 제공할수 있는 모든 명령어 (<see cref="Console"/>, <see cref="Math"/>, <see cref="File"/>, <see cref="Runtime"/>, <see cref="DateTime"/>). 사용자의 보안에 악영향을 끼칠수 있으므로 주의하세요.</summary>
    public static JyunoCommandSetup All { get; } = new(setups: new[] { Console , Math , File , Runtime , DateTime });
}

/// <summary>
/// 스크립트에서 호출할수 있는 함수 하나 (1.9.0부터, <see cref="JyunoCommandSetup.Functions"/>).
/// 프로그램이 만든 함수는 <see cref="Runtime.AddFunction"/>으로 추가한 함수와 같게 동작합니다. (메모리 한도에 대한 설명도 같음)
/// </summary>
public sealed class JyunoCommandFunction
{
    /// <param name="name">스크립트에서 부를 이름 (예: <c>game.score</c>)</param>
    /// <param name="function">인자들을 받아 값을 돌려주는 함수</param>
    public JyunoCommandFunction(string name , Func<object?[] , object?> function)
    {
        if (function is null)
            throw new ArgumentNullException(nameof(function));
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Create = _ => new NativeFunction(function) { Host = true };
        Origin = CommandOrigin.Host;
    }
    internal JyunoCommandFunction(string name , Func<Runtime? , object> create , CommandOrigin origin)
    {
        Name = name;
        Create = create;
        Origin = origin;
    }
    /// <summary>스크립트에서 부를 이름</summary>
    public string Name { get; }
    //런타임에 넣을 값 (런타임마다 새로 만듦, 런타임 명령어가 아니라면 인자는 쓰지 않음)
    internal Func<Runtime? , object> Create { get; }
    internal CommandOrigin Origin { get; }
    public override string ToString() => Name;
}

/// <summary>
/// 스크립트에서 읽고 쓸수 있는 프로퍼티 하나 (1.9.0부터, <see cref="JyunoCommandSetup.Properties"/>).
/// 값을 읽을 때마다 <c>get</c>을, 대입할 때마다 <c>set</c>을 호출합니다.
/// </summary>
public sealed class JyunoCommandProperty
{
    /// <param name="name">스크립트에서 쓸 이름 (예: <c>game.title</c>)</param>
    /// <param name="get">값을 읽을 때 호출</param>
    /// <param name="set">값을 대입할 때 호출. null이라면 읽기 전용 (대입하면 스크립트에서 잡을수 있는 오류)</param>
    public JyunoCommandProperty(string name , Func<object?> get , Action<object?>? set = null)
    {
        if (get is null)
            throw new ArgumentNullException(nameof(get));
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Create = set is null ? _ => new Interpreter.ReadOnlyVariable(name , get) : _ => new NativeVariable(get , set);
        Origin = CommandOrigin.Host;
    }
    internal JyunoCommandProperty(string name , Func<Runtime? , object> create , CommandOrigin origin)
    {
        Name = name;
        Create = create;
        Origin = origin;
    }
    /// <summary>
    /// 바뀌지 않는 값(null, bool, 정수(long), 실수(double), 문자열)을 담은 상수를 만듭니다. (math.pi처럼 대입할수 없고, 컴파일할 때 미리 계산하거나 코드 분석에서 값을 볼수 있음)
    /// </summary>
    public static JyunoCommandProperty Constant(string name , object? value)
    {
        if (name is null)
            throw new ArgumentNullException(nameof(name));
        return new(name , _ => new NativeConstantVariable(() => value) , CommandOrigin.Host);
    }
    /// <summary>스크립트에서 쓸 이름</summary>
    public string Name { get; }
    internal Func<Runtime? , object> Create { get; }
    internal CommandOrigin Origin { get; }
    public override string ToString() => Name;
}

//명령어를 누가 만들었는지
internal enum CommandOrigin : byte
{
    //프로그램이 만든 명령어
    Host,
    //Jyuno의 필수 명령어 (Runtime.GetGlobals의 Builtin)
    Essential,
    //Jyuno의 다른 내장 명령어 (console.*, math.*, file.* 등)
    Library,
    //런타임 명령어 (런타임마다 상태가 있음, 추가하면 인터프리터가 실행 상태를 다른 스레드에 알림)
    Runtime
}

//내장 명령어 묶음을 만들 때 채우는 목록 (JyunoCommands, Strings, Files, RuntimeCommands의 Add 함수들)
internal sealed class CommandList
{
    public CommandList(CommandOrigin origin)
    {
        this.origin = origin;
    }
    readonly CommandOrigin origin;
    readonly List<JyunoCommandFunction> functions = new();
    readonly List<JyunoCommandProperty> properties = new();

    public void AddFunction(string name , Func<object?[] , object?> native_function)
        => functions.Add(new(name , _ => new NativeFunction(native_function) , origin));
    //상수 계산(미리 계산)이 가능한 내장 함수 추가 (when: 인자를 보고 미리 계산해도 되는지 판단, 없다면 항상 가능)
    public void AddPureFunction(string name , Func<object?[] , object?> native_function , Func<object?[] , bool>? when = null , Intrinsic intrinsic = Intrinsic.None)
    {
        Func<object?[] , bool> foldable = when ?? (_ => true);
        functions.Add(new(name , _ => new NativeFunction(native_function) { Foldable = foldable , Intrinsic = intrinsic } , origin));
    }
    //런타임마다 따로 만드는 함수 (런타임 명령어)
    public void AddRuntimeFunction(string name , Func<Runtime , object> create)
        => functions.Add(new(name , runtime => create(runtime ?? throw new InvalidOperationException($"'{name}'은/는 런타임에만 추가할수 있습니다.")) , origin));
    public void AddVariable(string name , Func<object?> get , Action<object?> set)
        => properties.Add(new(name , _ => new NativeVariable(get , set) , origin));
    //읽기만 할수 있는 프로퍼티 (읽을 때마다 get을 호출)
    public void AddReadOnlyVariable(string name , Func<object?> get)
        => properties.Add(new(name , _ => new Interpreter.ReadOnlyVariable(name , get) , origin));
    //호출한 인터프리터가 필요한 함수 (구조체 값을 만드는 함수 등)
    public void AddInterpreterFunction(string name , Func<Interpreter , object?[] , object?> body)
        => functions.Add(new(name , _ => new Interpreter.InterpreterFunction(body) , origin));
    public void AddConstantVariable(string name , Func<object?> get)
        => properties.Add(new(name , _ => new NativeConstantVariable(get) , origin));
    //런타임마다 따로 만드는 프로퍼티 (런타임 명령어)
    public void AddRuntimeVariable(string name , Func<Runtime , object> create)
        => properties.Add(new(name , runtime => create(runtime ?? throw new InvalidOperationException($"'{name}'은/는 런타임에만 추가할수 있습니다.")) , origin));

    public JyunoCommandSetup ToSetup() => new(functions , properties);
}
