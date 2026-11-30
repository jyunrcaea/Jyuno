using Jyuno.Compiler;
using Jyuno.Language;

namespace Jyuno;

//런타임 명령어 (1.8.0부터, JyunoCommandSetup.Runtime)
//
//runtime.load (경로): 스크립트 파일을 불러와서 이 인터프리터의 최상위 영역에서 실행함
//  불러온 파일이 만든 함수/변수/구조체는 불러온 쪽에서 그대로 쓸수 있고, 같은 인터프리터에서 실행하므로 설정(권한)도 같음
//  불러온 파일의 return은 그 파일의 실행만 끝내며, 돌려준 값이 runtime.load의 값
//  불러온 줄은 scripts 끝에 추가하고(같은 파일을 다시 불러올 때 내용이 같다면 그 줄들을 다시 씀), Run()의 반복문은 그 줄들을 건너뜀
//  파일 안의 goto 줄 번호와 레이블의 값은 그 파일 안의 줄 번호 (파일을 따로 실행할 때와 같음), goto로 다른 파일의 줄로 이동할수 없음
//  블록(if/end 등)은 파일 안에서만 짝을 찾음
//runtime.exit (값): 이 인터프리터를 바로 끝냄 (함수, 불러온 파일 안에서도). Run()은 최상위의 return처럼 그 값을 반환
//runtime.memorylimit: 이 인터프리터의 메모리 한도 (바이트, 0은 제한 없음, Interpreter.MemoryLimit)
//runtime.interpreters: 이 런타임의 인터프리터들 (interpret 값의 리스트, 만든 순서)
//interpret (경로): 같은 런타임에 새 인터프리터를 만듦 (아직 실행하지 않음), interpret 구조체 값을 돌려줌
//  r.run: 다른 스레드에서 실행을 시작 (비동기), r.running: 실행중인지, r.error: 마지막 실행에서 인터프리터 밖으로 나온 오류의 메시지 (성공했다면 null)
//  r.return: 마지막 실행의 반환값, r.await: 끝날 때까지 기다림, r.id: 인터프리터 번호, r.file: 스크립트 파일의 경로
//
//경로는 그 줄이 있는 파일을 기준으로 찾음 (Runtime.ResolveScriptPath, 불러온 파일의 줄이라면 그 파일, 아니라면 ScriptPath)
public partial class Interpreter
{
    //JyunoCommandSetup.Runtime (runtime.memorylimit과 runtime.interpreters는 그 런타임의 값을 읽으므로 런타임마다 새로 만듦)
    internal static void AddRuntimeCommands(CommandList dict)
    {
        dict.AddRuntimeFunction("runtime.load" , _ => new InterpreterFunction((interpreter , args) => interpreter.load_file(args)));
        dict.AddRuntimeFunction("runtime.exit" , _ => new InterpreterFunction((interpreter , args) => {
            if (args.Length > 1)
                throw new JyunoException("runtime.exit 다음에는 끝낼 때 돌려줄 값 하나만 올수 있습니다.");
            throw new JyunoExitException(interpreter , args.Length is 0 ? null : args[0]);
        }));
        dict.AddRuntimeFunction("interpret" , _ => new InterpreterFunction((interpreter , args) => interpreter.interpret(args)));
        dict.AddRuntimeVariable("runtime.memorylimit" , runtime => new ReadOnlyVariable("runtime.memorylimit" , () => active is Interpreter interpreter ? interpreter.MemoryLimit : runtime.DefaultMemoryLimit));
        dict.AddRuntimeVariable("runtime.interpreters" , runtime => new ReadOnlyVariable("runtime.interpreters" , () => {
            Interpreter reader = active ?? throw new JyunoException("runtime.interpreters는 스크립트를 실행하는 중에만 읽을수 있습니다.");
            List<object?> list = new();
            foreach (Interpreter interpreter in runtime.Interpreters)
                list.Add(reader.handle_of(interpreter));
            return list;
        }));
    }

    //인터프리터의 상태가 필요한 내장 명령어 (invoke_function이 호출한 인터프리터를 넘김)
    internal abstract class InterpreterCommand : FunctionInterface
    {
        public abstract object? Invoke(Interpreter interpreter , object?[] args);
        //C# 프로그램에서 직접 호출: 지금 이 스레드에서 실행중인 인터프리터
        public object? Execute(params object?[] args) => Invoke(active ?? throw new JyunoException("이 명령어는 스크립트를 실행하는 중에만 쓸수 있습니다.") , args);
        //처음 추가된 이름 (함수 값을 문자열로 바꿀 때 사용, 1.10.0부터)
        public string? Name { get; set; }
        public override string ToString() => FunctionText.Of(Name);
    }
    internal sealed class InterpreterFunction : InterpreterCommand
    {
        public InterpreterFunction(Func<Interpreter , object?[] , object?> body)
        {
            this.body = body;
        }
        readonly Func<Interpreter , object?[] , object?> body;
        public override object? Invoke(Interpreter interpreter , object?[] args) => body(interpreter , args);
    }

    //읽기만 할수 있는 내장 변수 (runtime.memorylimit, interpret 값의 running 등)
    internal sealed class ReadOnlyVariable : VariableInterface
    {
        public ReadOnlyVariable(string name , Func<object?> get)
        {
            this.name = name;
            this.get = get;
        }
        readonly string name;
        readonly Func<object?> get;
        public object? Get() => get();
        public void Set(object? value) => throw new JyunoException($"'{name}'은/는 읽기 전용이므로 값을 대입할수 없습니다.");
    }

    //인터프리터 번호 (이 런타임에서 만든 순서)
    internal readonly long Id;
    //스크립트가 interpret로 만든 인터프리터인지 (r.run으로 실행할수 있음, 프로그램이 만든 인터프리터는 실행할수 없음)
    bool spawned;

    //─────────── runtime.load ───────────

    //runtime.load로 불러온 파일 하나 (scripts의 Start부터 Lines.Length개의 줄)
    sealed class LoadedFile
    {
        public LoadedFile(string path , int start , string[] source , CommandLine[] lines)
        {
            Path = path;
            Start = start;
            Source = source;
            Lines = lines;
        }
        public readonly string Path;
        public readonly int Start;
        //읽은 내용 (같은 파일을 다시 불러올 때 바뀌었는지 비교)
        public readonly string[] Source;
        public readonly CommandLine[] Lines;
        public int End => Start + Lines.Length;
        //scripts의 그 자리에 아직 이 줄들이 있는지 (scripts는 공개된 목록이므로 프로그램이 실행 사이에 바꿀수 있음)
        public bool Valid(List<CommandLine> scripts)
        {
            if (scripts.Count < End)
                return false;
            for (int i = 0 ; i < Lines.Length ; i++)
            {
                if (!ReferenceEquals(scripts[Start + i] , Lines[i]))
                    return false;
            }
            return true;
        }
    }
    //불러온 파일들 (scripts 끝에 추가하므로 Start 순서)
    readonly List<LoadedFile> loaded = new();
    //불러온 줄 중 가장 앞의 줄 (없다면 int.MaxValue, 이보다 앞의 줄은 불러온 파일의 줄인지 찾지 않음)
    int loaded_from = int.MaxValue;

    //줄이 있는 불러온 파일 (스크립트의 줄이라면 null)
    LoadedFile? loaded_at(int line)
    {
        if (line < loaded_from)
            return null;
        int low = 0, high = loaded.Count - 1;
        while (low <= high)
        {
            int middle = (low + high) >> 1;
            LoadedFile file = loaded[middle];
            if (line < file.Start)
                high = middle - 1;
            else if (line >= file.End)
                low = middle + 1;
            else
                return file;
        }
        return null;
    }
    //줄이 있는 파일의 첫 줄 (goto와 레이블의 줄 번호는 이 줄부터 셈)
    int line_base(int line) => line < loaded_from ? 0 : loaded_at(line)?.Start ?? 0;
    //줄이 있는 파일의 경로 (상대 경로의 기준)
    string? source_path(int line) => (line >= 0 ? loaded_at(line)?.Path : null) ?? ScriptPath;

    /// <summary>
    /// scripts의 줄 번호(<see cref="CurrentExecuteLine"/>, <see cref="LastErrorLine"/>, <see cref="JyunoException.Line"/>, <see cref="GrammarError.Line"/>)가 어느 파일의 몇번째 줄인지 (1.8.0부터, 0부터).
    /// <c>runtime.load</c>로 불러온 파일의 줄이라면 그 파일의 절대 경로와 그 파일 안의 줄 번호, 아니라면 (<see cref="ScriptPath"/>, 줄 번호 그대로)를 돌려줍니다.
    /// </summary>
    public (string? Path, int Line) Locate(int line)
    {
        if (line >= 0 && loaded_at(line) is LoadedFile file)
            return (file.Path , line - file.Start);
        return (ScriptPath , line);
    }

    //Run()의 반복문이 불러온 파일의 줄에 왔다면 그 파일의 끝으로 건너뜀 (그 줄은 다시 반복문이 1을 더함)
    bool skip_loaded()
    {
        if (loaded_at(CurrentExecuteLine) is not LoadedFile file)
            return false;
        CurrentExecuteLine = file.End - 1;
        return true;
    }

    //블록이 넘어갈수 없는 줄 (불러온 파일의 시작과 끝)
    HashSet<int>? loaded_boundaries()
    {
        if (loaded.Count is 0)
            return null;
        HashSet<int> boundaries = new();
        foreach (LoadedFile file in loaded)
        {
            boundaries.Add(file.Start);
            boundaries.Add(file.End);
        }
        return boundaries;
    }

    //프로그램이 scripts를 바꿨다면 더 이상 그 자리에 없는 불러온 파일의 기록을 지움
    void prune_loaded()
    {
        if (loaded.Count is 0 || loaded.TrueForAll(o => o.Valid(scripts)))
            return;
        loaded.RemoveAll(o => !o.Valid(scripts));
        loaded_from = loaded.Count > 0 ? loaded.Min(o => o.Start) : int.MaxValue;
        blocks = null;
    }

    //goto의 대상 줄 (scripts의 줄 번호): 불러온 파일 안에서는 그 파일 안의 줄 번호이며, 다른 파일의 줄로는 이동할수 없음
    int goto_destination(int line , long target)
    {
        LoadedFile? file = loaded_at(line);
        //파일의 줄 수와 같다면 파일의 끝 (스크립트라면 실행이 끝나고, 불러온 파일이라면 그 파일의 실행이 끝남)
        int length = file?.Lines.Length ?? scripts.Count;
        if (target > length)
            throw new JyunoException("실행 위치가 스크립트의 범위를 벗어났습니다.");
        int destination = (file?.Start ?? 0) + (int)target;
        //스크립트에서 불러온 파일이 시작하는 줄로 이동하는 것은 그 파일을 건너뛴 다음 줄과 같음 (Run()이 건너뜀, 파일을 불러오기 전에 그 줄 번호가 스크립트의 끝이었던 것과 같음)
        if (target < length && loaded_at(destination) is LoadedFile other && other != file && !(file is null && other.Start == destination))
            throw new JyunoException("goto로 다른 파일(runtime.load로 불러온 파일)의 줄로 이동할수 없습니다.");
        return destination;
    }

    //runtime.load (경로)
    object? load_file(object?[] args)
    {
        if (args.Length is not 1 || args[0] is not string path)
            throw new JyunoException("runtime.load 다음에는 불러올 스크립트 파일의 경로(문자열) 하나만 와야 합니다.");
        string full = Runtime.ResolveScriptPath(path , source_path(CurrentExecuteLine));
        string[] source = runtime.read_script(full);
        if (source.Length is 0)
            return null;
        LoadedFile file = add_loaded(full , source);
        //파일의 줄들을 함수 본문처럼 호출 한번으로 실행하되, 영역은 스크립트 최상위 영역 (만든 이름이 불러온 곳에서도 보임)
        //(호출 깊이에 포함되므로, 서로를 불러오는 파일도 CallDepthLimit에서 멈춤)
        return call_function(file.Start - 1 , file.End , top , Array.Empty<object?>());
    }

    LoadedFile add_loaded(string path , string[] source)
    {
        prune_loaded();
        //내용이 같다면 이미 추가한 줄을 다시 씀 (반복문에서 같은 파일을 불러와도 scripts가 늘어나지 않도록)
        foreach (LoadedFile existing in loaded)
        {
            if (existing.Path == path && existing.Source.AsSpan().SequenceEqual(source))
                return existing;
        }
        CommandLine[] lines = Array.ConvertAll(source , o => new CommandLine(o));
        LoadedFile file = new(path , scripts.Count , (string[])source.Clone() , lines);
        scripts.AddRange(lines);
        loaded.Add(file);
        loaded_from = Math.Min(loaded_from , file.Start);
        return file;
    }

    //─────────── 다른 인터프리터의 함수 ───────────

    //다른 인터프리터가 만든 함수/구조체 (interpret로 만든 인터프리터가 돌려준 구조체 값의 구조체 함수 등):
    //C#에서 호출할 때처럼 그 인터프리터에 들어가서 실행 (그 인터프리터가 다른 스레드에서 실행중이라면 오류, 그 함수가 runtime.exit를 실행하면 그 호출만 끝남)
    static object? call_foreign(FunctionInterface function , Interpreter owner , object?[] args)
    {
        try
        {
            return function.Execute(args);
        }
        catch (JyunoExitException exit) when (exit.Interpreter == owner)
        {
            return exit.Value;
        }
    }

    //─────────── 실행 상태 (interpret 값) ───────────

    //아래 상태는 run_sync로 잠금 (다른 인터프리터의 스레드가 읽고 기다림)
    readonly object run_sync = new();
    //r.run으로 시작한 실행이 아직 끝나지 않았는지 (스레드를 시작했지만 Run()에 들어가기 전 포함)
    bool async_running;
    //마지막으로 r.run한 실행의 오류 메시지와 반환값 (반환값은 이 인터프리터의 변수와 나눠 쓰지 않도록 복사해 둔 것)
    string? last_error;
    object? last_result;

    //Run()을 시작하고 끝낼 때: 이미 실행중인지 확인하고 표시 (runtime 명령어가 있다면 다른 스레드의 await가 볼수 있도록 잠그고 알림)
    void begin_running()
    {
        if (!runtime.RuntimeCommands)
        {
            if (running)
                throw new JyunoException("이미 실행중입니다.");
            running = true;
            return;
        }
        lock (run_sync)
        {
            if (running)
                throw new JyunoException("이미 실행중입니다.");
            running = true;
        }
    }
    void end_running()
    {
        if (!runtime.RuntimeCommands)
        {
            running = false;
            return;
        }
        lock (run_sync)
        {
            running = false;
            Monitor.PulseAll(run_sync);
        }
    }
    bool busy
    {
        get
        {
            lock (run_sync)
                return async_running || running;
        }
    }

    //interpret 값의 구조체 (스크립트의 struct가 아닌 내장 구조체, 줄 번호가 -1이라서 어느 인터프리터에서 만들었든 같은 구조체)
    JyunoStructType? handle_type;
    //target 인터프리터를 가리키는 interpret 값 (멤버는 target의 상태를 읽고 바꾸는 내장 함수/변수이므로, 값을 복사해도 같은 인터프리터를 가리킴)
    StructInstance handle_of(Interpreter target)
    {
        JyunoStructType type = handle_type ??= new JyunoStructType(this , "interpret" , -1 , -1 , top , false);
        Scope scope = new(null);
        StructInstance handle = new(type , scope);
        scope.Set("id" , new JyunoConstantVariable(target.Id) , out _);
        scope.Set("file" , new ReadOnlyVariable("file" , () => target.ScriptPath) , out _);
        scope.Set("running" , new ReadOnlyVariable("running" , () => target.busy) , out _);
        scope.Set("error" , new ReadOnlyVariable("error" , () => {
            lock (target.run_sync)
                return target.last_error;
        }) , out _);
        scope.Set("return" , new ReadOnlyVariable("return" , target.read_result) , out _);
        scope.Set("run" , new InterpreterFunction((caller , _) => target.start(caller)) { Name = "run" } , out _);
        scope.Set("await" , new InterpreterFunction((caller , _) => target.wait(caller)) { Name = "await" } , out _);
        handle.Members = new[] { "id" , "file" , "running" , "error" , "return" , "run" , "await" };
        return handle;
    }

    //interpret (경로)
    object? interpret(object?[] args)
    {
        if (args.Length is not 1 || args[0] is not string path)
            throw new JyunoException("interpret 다음에는 실행할 스크립트 파일의 경로(문자열) 하나만 와야 합니다.");
        string full = Runtime.ResolveScriptPath(path , source_path(CurrentExecuteLine));
        string[] source = runtime.read_script(full);
        Interpreter child = runtime.Create(source);
        child.ScriptPath = full;
        child.spawned = true;
        //만든 인터프리터의 설정을 물려받음 (새 인터프리터로 메모리 한도나 삭제 금지 등을 벗어나지 않도록)
        child.EnableRemoveVariable = EnableRemoveVariable;
        child.BlockSubstitute = BlockSubstitute;
        child.EscapeAnalysis = EscapeAnalysis;
        child.Inlining = Inlining;
        child.CallDepthLimit = CallDepthLimit;
        child.memory_limit = memory_limit;
        child.CancellationToken = CancellationToken;
        return handle_of(child);
    }

    //r.run: 다른 스레드에서 Run()을 시작
    object? start(Interpreter caller)
    {
        if (!spawned)
            throw new JyunoException("interpret로 만든 인터프리터만 run으로 실행할수 있습니다. (프로그램이 만든 인터프리터는 프로그램이 실행합니다)");
        lock (run_sync)
        {
            if (async_running || running)
                throw new JyunoException("이미 실행중인 인터프리터입니다. (끝날 때까지 기다리려면 await)");
            async_running = true;
            last_error = null;
            last_result = null;
        }
        //실행을 시작한 인터프리터가 취소되면 함께 멈춤
        CancellationToken = caller.CancellationToken;
        Thread thread = new(run_async) { IsBackground = true , Name = "Jyuno interpret" };
        try
        {
            thread.Start();
        }
        catch (Exception e) when (e is OutOfMemoryException or ThreadStartException)
        {
            finish(null , e.Message);
            throw new JyunoException($"인터프리터를 실행할 스레드를 만들수 없습니다. ({e.Message})" , e);
        }
        return null;
    }

    //r.run으로 시작한 스레드
    void run_async()
    {
        object? result = null;
        string? error = null;
        Interpreter? outer = null;
        bool entered = false;
        try
        {
            //반환값을 복사할 때까지 다른 스레드가 이 인터프리터에 들어오지 않도록 들어가 있음
            outer = enter();
            entered = true;
            object? value = Run();
            if (value is GrammarError grammar)
                error = grammar.ToString();
            else
            {
                //반환값은 이 인터프리터의 변수가 담고 있을수 있으므로 복사해 둠 (다시 실행해도 바뀌지 않도록)
                Dictionary<object , object>? copied = null;
                result = copy_value(value , ref copied);
            }
        }
        catch (Exception e)
        {
            error = e.Message;
        }
        finally
        {
            if (entered)
                leave(outer);
            finish(result , error);
        }
    }

    void finish(object? result , string? error)
    {
        lock (run_sync)
        {
            last_result = result;
            last_error = error;
            async_running = false;
            Monitor.PulseAll(run_sync);
        }
    }

    //r.return: 읽는 인터프리터의 값으로 복사 (배열/리스트를 다른 스레드의 인터프리터와 나눠 쓰지 않도록 읽을 때마다)
    object? read_result()
    {
        object? result;
        lock (run_sync)
            result = last_result;
        if (result is null or string or long or double or bool)
            return result;
        Dictionary<object , object>? copied = null;
        return (active ?? this).copy_value(result , ref copied);
    }

    //다른 인터프리터가 끝나기를 기다리는 중인 인터프리터 → 기다리는 인터프리터 (서로 기다리는지 확인, await_lock으로 잠금)
    Interpreter? awaiting;
    static readonly object await_lock = new();
    //기다리는 동안 취소와 ttl의 제한 시간을 확인하는 간격 (ms)
    const int AwaitSlice = 10;

    //r.await: 이 인터프리터가 끝날 때까지 caller를 실행하는 스레드에서 기다림
    object? wait(Interpreter caller)
    {
        if (caller == this)
            throw new JyunoException("인터프리터가 자기 자신이 끝나기를 기다릴수 없습니다.");
        //같은 스레드에서 실행중인 인터프리터(caller를 실행한 C# 함수 바깥에서 실행중 등)는 이 스레드가 기다리는 동안 끝날수 없음
        if (Volatile.Read(ref owner_thread) == Environment.CurrentManagedThreadId)
            throw new JyunoException("같은 스레드에서 실행중인 인터프리터는 기다릴수 없습니다.");
        lock (await_lock)
        {
            for (Interpreter? waiting = this ; waiting is not null ; waiting = waiting.awaiting)
            {
                if (waiting == caller)
                    throw new JyunoException("서로 끝나기를 기다리게 되므로 기다릴수 없습니다.");
            }
            caller.awaiting = this;
        }
        try
        {
            lock (run_sync)
            {
                while (async_running || running)
                {
                    Monitor.Wait(run_sync , AwaitSlice);
                    //기다리는 동안에도 기다리는 쪽의 취소와 ttl의 제한 시간을 확인
                    caller.check_cancel();
                    if (caller.ttl is not null)
                        caller.check_ttl();
                }
            }
        }
        finally
        {
            lock (await_lock)
                caller.awaiting = null;
        }
        return null;
    }
}
