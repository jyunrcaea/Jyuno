using Jyuno.Language;
using System.Runtime.CompilerServices;

namespace Jyuno;

public class Runtime
{
    /// <summary>
    /// 필수 명령어(<see cref="JyunoCommandSetup.Essential"/>)만 있는 런타임을 만듭니다. (1.9.0부터)
    /// 콘솔, 수학 등 다른 명령어는 <see cref="AddCommands"/>로 추가하세요. (1.8.x까지의 <c>new Runtime()</c>에 있던 콘솔, 수학 명령어는 <see cref="JyunoCommandSetup.Default"/>에 들어있음)
    /// </summary>
    public Runtime()
    {
        lock (Global)
        {
            add_commands(JyunoCommandSetup.Essential);
        }
    }
    /// <summary>
    /// 플래그로 고른 명령어가 있는 런타임을 만듭니다. (1.8.x까지의 방식, 1.9.x까지만 유지되며 2.0.0에서 제거됩니다)
    /// <c>new Runtime()</c>으로 만든 뒤 <see cref="AddCommands"/>에 같은 묶음(<see cref="JyunoCommandSetup.Console"/>, <see cref="JyunoCommandSetup.Math"/> 등)을 넘기는 것과 같습니다.
    /// </summary>
    [Obsolete(JyunoCommands.LegacyMessage)]
    public Runtime(AddJyunoCommandType create) : this()
    {
        List<JyunoCommandSetup> setups = new();
        if (create.HasFlag(AddJyunoCommandType.Console))
            setups.Add(JyunoCommandSetup.Console);
        if (create.HasFlag(AddJyunoCommandType.Math))
            setups.Add(JyunoCommandSetup.Math);
        if (create.HasFlag(AddJyunoCommandType.File))
            setups.Add(JyunoCommandSetup.File);
        if (create.HasFlag(AddJyunoCommandType.Runtime))
            setups.Add(JyunoCommandSetup.Runtime);
        AddCommands(setups);
    }

    /// <summary>
    /// 명령어 묶음들을 추가합니다. (1.9.0부터)
    /// <para>
    /// 넘긴 차례대로, 묶음마다 안에 넣은 묶음(<see cref="JyunoCommandSetup.Setups"/>)부터 추가한 뒤 그 묶음의 함수와 프로퍼티를 추가합니다.
    /// 같은 이름이 이미 있다면(이 런타임에 원래 있던 명령어, 앞서 추가한 묶음, <see cref="AddFunction"/>으로 추가한 함수 포함) 오류 없이 덮어쓰므로, 마지막에 추가한 것이 남습니다.
    /// 같은 묶음이 여러번 들어와도 그대로 다시 추가합니다.
    /// </para>
    /// <para>
    /// 인터프리터를 만든 뒤에도 추가할수 있습니다. 덮어쓴 이름은 그 인터프리터가 다음에 Run()/ExecuteLine()을 시작하거나 스크립트가 호출한 C# 함수가 돌아올 때부터 새 명령어를 가리킵니다.
    /// (스크립트가 같은 이름의 변수/함수를 만들었거나 그 이름을 삭제했다면 그쪽이 그대로 보입니다)
    /// </para>
    /// </summary>
    public void AddCommands(params IEnumerable<JyunoCommandSetup> setups)
    {
        if (setups is null)
            throw new ArgumentNullException(nameof(setups));
        //넘긴 컬렉션은 잠그기 전에 읽어둠
        JyunoCommandSetup[] list = setups.ToArray();
        lock (Global)
        {
            bool replaced = false;
            foreach (JyunoCommandSetup setup in list)
                replaced |= add_commands(setup);
            //이미 찾아둔 전역 이름이 바뀌었음을 인터프리터들에게 알림 (Interpreter.sync_globals)
            if (replaced)
                Interlocked.Increment(ref globals_version);
        }
    }
    //lock (Global) 안에서 호출, 이미 있던 이름을 덮어썼다면 true
    bool add_commands(JyunoCommandSetup setup)
    {
        bool replaced = false;
        setup.ForEach((name , create , origin) => {
            object holder = create(this);
            //함수 값을 문자열로 바꿀 때 보일 이름 (1.10.0부터)
            Interpreter.Name(holder , name);
            if (Global.TryGetValue(name , out object? previous))
            {
                replaced = true;
                if (previous is not null)
                    builtin_holders.Remove(previous);
            }
            Global[name] = holder;
            if (origin is CommandOrigin.Essential)
                builtin_holders.Add(holder);
            else if (origin is CommandOrigin.Runtime)
                runtime_commands = true;
        });
        return replaced;
    }
    //AddCommands가 이미 있던 전역 이름을 덮어쓸 때마다 증가 (인터프리터의 이름 해석 캐시 검증용)
    int globals_version;
    internal int GlobalsVersion => Volatile.Read(ref globals_version);
    //지금 전역 목록에 있는 필수 명령어의 값 (GetGlobals의 Builtin, 같은 이름을 다른 명령어로 덮어썼다면 빠짐)
    readonly HashSet<object> builtin_holders = new();
    //runtime.* 명령어와 interpret가 있는 런타임인지 (1.8.0부터, 없다면 인터프리터는 실행 상태를 다른 스레드에 알리지 않음, 한번 켜지면 꺼지지 않음)
    internal bool RuntimeCommands => runtime_commands;
    volatile bool runtime_commands;

    //인터프리터가 다른 스레드에서 읽을수 있으므로, 항상 lock (Global) 안에서 사용해야 함
    internal readonly VariableDictionary Global = new();
    /// <summary>
    /// 스크립트에서 호출할수 있는 C# 함수를 추가합니다.
    /// <para>
    /// 메모리 한도(<see cref="DefaultMemoryLimit"/>, <see cref="Interpreter.MemoryLimit"/>)는 C# 함수가 실행되는 동안 확인하지 않습니다.
    /// 함수 안에서 큰 값을 만들거나 오래 반복한다면 함수가 직접 크기를 제한해 주세요.
    /// 함수가 돌아온 뒤에는 다음 확인 지점(반복, 함수 호출 등)에서 다시 재며, 이때 함수가 이 스레드에서 할당한 양과 돌려준 문자열/배열/리스트는 포함되지만,
    /// 다른 스레드에서 할당한 양이나 C# 객체(정적 필드, 캡처한 변수 등)에 붙잡아 둔 값은 세지 않습니다.
    /// </para>
    /// </summary>
    public bool AddFunction(string name,Func<object?[],object?> func)
    {
        lock (Global)
        {
            return Global.TryAdd(name , new NativeFunction(func) { Host = true , Name = name });
        }
    }
    public bool AddVariable(string name,Func<object?> get, Action<object?> set)
    {
        lock (Global)
        {
            return Global.AddVariable(name , get , set);
        }
    }
    /// <summary>
    /// 이 런타임의 전역 이름(필수 명령어, 추가한 명령어 묶음, 프로그램이 추가한 함수/변수)을 돌려줍니다.
    /// 코드를 실행하지 않고 분석하거나 다른 언어로 변환할때 사용합니다. (예: <see cref="Analysis.ScriptAnalysis.CheckNativeJs"/>)
    /// </summary>
    public IReadOnlyDictionary<string , Analysis.GlobalName> GetGlobals()
    {
        lock (Global)
        {
            Dictionary<string , Analysis.GlobalName> result = new();
            foreach (var (name , holder) in Global)
            {
                bool builtin = holder is not null && builtin_holders.Contains(holder);
                result[name] = holder switch {
                    NativeConstantVariable constant => new(name , Analysis.GlobalKind.Constant , builtin , constant.Get()),
                    VariableInterface => new(name , Analysis.GlobalKind.Variable , builtin , null),
                    _ => new(name , Analysis.GlobalKind.Function , builtin , null)
                };
            }
            return result;
        }
    }
    /// <summary>
    /// 이 런타임의 인터프리터마다 스크립트가 붙잡고 있을수 있는 메모리의 대략적인 최대 크기 (바이트, 1.7.0부터). 0(기본값)이면 제한하지 않습니다.
    /// 인터프리터마다 따로 재고 따로 제한하며(합계가 아님), <see cref="Interpreter.MemoryLimit"/>를 정한 인터프리터는 그 값을 따릅니다.
    /// 이미 만든 인터프리터에도 바로 적용됩니다.
    /// </summary>
    public long DefaultMemoryLimit
    {
        get => Volatile.Read(ref memory_limit);
        set => Volatile.Write(ref memory_limit , value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value) , "메모리 한도는 0 이상이어야 합니다. (0은 제한 없음)"));
    }
    long memory_limit;

    //Dispose 하지 않은 인터프리터도 GC가 수거할수 있도록 약한 참조로 보관 (스레드 안전)
    readonly ConditionalWeakTable<Interpreter , object> interpreters = new();
    static readonly object alive = new();
    /// <summary>
    /// 이 런타임에서 생성된 인터프리터 중, 아직 Dispose 되지 않았고 사용중인 인터프리터 목록입니다.
    /// </summary>
    public IReadOnlyCollection<Interpreter> Interpreters => interpreters.Select(pair => pair.Key).OrderBy(o => o.Id).ToList();
    //인터프리터마다 붙이는 번호 (만든 순서, 스크립트의 runtime.interpreters와 interpret 값의 id)
    long next_id;
    internal long NextId() => Interlocked.Increment(ref next_id);
    public Interpreter Create(string[]? script = null)
    {
        Interpreter interpret = new(this , script ?? Array.Empty<string>());
        interpreters.Add(interpret , alive);
        return interpret;
    }
    internal void RemoveInterpreter(Interpreter interpreter)
    {
        interpreters.Remove(interpreter);
    }

    /// <summary>
    /// 스크립트의 <c>runtime.load</c>와 <c>interpret</c>가 스크립트 파일을 읽는 함수 (1.8.0부터, <see cref="JyunoCommandSetup.Runtime"/>).
    /// 인자는 <see cref="ResolveScriptPath"/>로 바꾼 절대 경로이고, 파일의 줄들을 돌려줘야 합니다. null(기본값)이면 <see cref="File.ReadAllLines(string)"/>로 읽습니다.
    /// 정해진 디렉토리 밖의 파일을 막거나, 파일 시스템 대신 메모리의 스크립트를 쓰고 싶을 때 바꾸세요. (막을 때는 <see cref="JyunoException"/>을 던지면 스크립트의 catch로 잡을수 있습니다)
    /// 여러 인터프리터(다른 스레드 포함)에서 동시에 호출될수 있습니다.
    /// </summary>
    public Func<string , string[]>? ReadScript { get; set; }

    //스크립트 파일을 읽음 (오류는 스크립트의 catch로 잡을수 있는 JyunoException)
    internal string[] read_script(string path)
    {
        Func<string , string[]>? reader = ReadScript;
        try
        {
            if (reader is not null)
                return reader(path) ?? throw new JyunoException($"스크립트 파일을 읽을수 없습니다: '{path}'");
            if (!File.Exists(path))
                throw new JyunoException($"스크립트 파일을 찾을수 없습니다: '{path}'");
            //큰 파일은 읽기 전에 메모리 한도를 확인
            Interpreter.Reserve(new FileInfo(path).Length * 2L + 64);
            return File.ReadAllLines(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException)
        {
            throw new JyunoException($"스크립트 파일을 읽을수 없습니다: '{path}' ({e.Message})" , e);
        }
    }

    /// <summary>
    /// <c>runtime.load</c>와 <c>interpret</c>가 경로를 찾는 규칙 (1.8.0부터): 절대 경로라면 그대로, 상대 경로라면 <paramref name="scriptPath"/> 파일이 있는 디렉토리를 기준으로 바꾼 절대 경로.
    /// <paramref name="scriptPath"/>가 null이라면 현재 작업 디렉토리를 기준으로 합니다.
    /// (스크립트에서는 그 줄이 있는 파일: runtime.load로 불러온 파일의 줄이라면 그 파일, 아니라면 <see cref="Interpreter.ScriptPath"/>)
    /// Native JS처럼 컴파일할 때 runtime.load를 처리하는 도구도 이 규칙을 쓰면 실행할 때와 같은 파일을 찾습니다.
    /// </summary>
    public static string ResolveScriptPath(string path , string? scriptPath)
    {
        if (Path.IsPathFullyQualified(path))
            return Path.GetFullPath(path);
        string? directory = scriptPath is null ? null : Path.GetDirectoryName(Path.GetFullPath(scriptPath));
        return Path.GetFullPath(path , string.IsNullOrEmpty(directory) ? Directory.GetCurrentDirectory() : directory);
    }

    /// <summary>
    /// 1.8.x까지 런타임의 명령어를 고르던 플래그입니다. 1.9.0부터는 <see cref="JyunoCommandSetup"/>의 묶음을 <see cref="AddCommands"/>로 추가하세요.
    /// (Console → <see cref="JyunoCommandSetup.Console"/>, Math → <see cref="JyunoCommandSetup.Math"/>, File → <see cref="JyunoCommandSetup.File"/>,
    /// Runtime → <see cref="JyunoCommandSetup.Runtime"/>, Default → <see cref="JyunoCommandSetup.Default"/>, All → <see cref="JyunoCommandSetup.All"/>.
    /// 1.9.0의 <see cref="JyunoCommandSetup.Default"/>와 <see cref="JyunoCommandSetup.All"/>에는 플래그에 없는 <see cref="JyunoCommandSetup.DateTime"/>도 들어있습니다)
    /// </summary>
    [Flags]
    [Obsolete(JyunoCommands.LegacyMessage)]
    public enum AddJyunoCommandType
    {
        /// <summary>
        /// Jyuno의 필수 명령어 (제외할수 없습니다.)
        /// </summary>
        Essential = 0,
        Console = 1,
        Math = 2,
        /// <summary>
        /// 주의, 이 플래그를 포함할 경우, 사용자의 파일 및 디렉터리를 조작할수 있습니다.
        /// </summary>
        File = 4,
        /// <summary>
        /// 런타임 명령어 (1.8.0부터): 다른 스크립트 파일을 불러와서 실행(runtime.load)하거나, 같은 런타임에 새 인터프리터를 만들어 다른 스레드에서 실행(interpret)하고,
        /// 인터프리터를 끝내거나(runtime.exit) 메모리 한도(runtime.memorylimit)와 인터프리터 목록(runtime.interpreters)을 읽습니다.
        /// 주의, 이 플래그를 포함할 경우 스크립트가 스크립트 파일(<see cref="ReadScript"/>로 바꿀수 있음)을 읽고 스레드를 만들수 있습니다.
        /// </summary>
        Runtime = 8,
        /// <summary>
        /// 사용자의 보안에 해를 끼치지 않는 Jyuno의 기본적인 기능이 포함되어있습니다. (콘솔 입출력, 수학 등)
        /// </summary>
        Default = Essential | Console | Math,
        /// <summary>
        /// Jyuno에서 제공할수 있는 모든 명령어가 포함됩니다. 사용자의 보안에 악영향을 끼칠수 있으므로 주의하세요.
        /// </summary>
        All = Essential | Console | Math | File | Runtime
    }
}