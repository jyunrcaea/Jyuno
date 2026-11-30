using Jyuno.Compiler;
using Jyuno.Language;
using System.Runtime.ExceptionServices;

namespace Jyuno;

public partial class Interpreter : IDisposable
{
    public Interpreter(Runtime runtime , IEnumerable<string> script)
    {
        this.runtime = runtime;
        Id = runtime.NextId();
        foreach(var text in script)
        {
            scripts.Add(new(text));
        }
        //다른 인터프리터와 독립되어야 함.
        current = top = new Scope(null);
    }
    public bool EnableRemoveVariable { get; set; } = true;
    public bool BlockSubstitute { get; set; } = false;
    /// <summary>[실험, 1.5.2부터] 탈출 분석: 방금 만들어진 구조체 값은 다시 복사하지 않고, 읽기만 하는 내장 함수에는 복사하지 않고 넘깁니다. 실행 결과는 끈 것과 같습니다.</summary>
    public bool EscapeAnalysis { get; set; } = false;
    /// <summary>[실험, 1.5.2부터] 인라이닝: param 줄들과 return 한 줄로만 된 함수는 함수 영역과 호출 정보를 만들지 않고 바로 계산합니다. 실행 결과는 끈 것과 같습니다.</summary>
    public bool Inlining { get; set; } = false;
    public Runtime runtime { get; init; }
    /// <summary>
    /// 이 인터프리터가 실행하는 스크립트 파일의 경로 (1.8.0부터, 모른다면 null).
    /// 스크립트의 <c>runtime.load</c>와 <c>interpret</c>는 상대 경로를 이 파일이 있는 디렉토리를 기준으로 찾습니다. (null이라면 현재 작업 디렉토리, <see cref="Runtime.ResolveScriptPath"/>)
    /// </summary>
    public string? ScriptPath { get; set; }
    public int CurrentExecuteLine { get; private set; } = -1;
    /// <summary>
    /// 실행을 멈추게 하는 토큰 (1.6.2부터). 취소되면 다음 줄을 실행하기 전에 <see cref="OperationCanceledException"/>이 발생합니다.
    /// (무한 반복문 등을 멈출때 사용, 시간 제한은 <see cref="CancellationTokenSource.CancelAfter(TimeSpan)"/>)
    /// </summary>
    public CancellationToken CancellationToken { get; set; }
    /// <summary>함수 호출의 최대 깊이 (1.6.2부터, 기본값은 <see cref="MaxCallDepth"/>). 이보다 얕더라도 스택이 부족하면 오류가 납니다.</summary>
    public int CallDepthLimit
    {
        get => call_depth_limit;
        set => call_depth_limit = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value) , "함수 호출의 최대 깊이는 1 이상이어야 합니다.");
    }
    int call_depth_limit = MaxCallDepth;
    /// <summary>
    /// 마지막으로 Run() 또는 ExecuteLine() 밖으로 나간 예외가 발생한 줄 (1.6.2부터, 0부터, 알수 없다면 -1).
    /// <see cref="JyunoException"/>이 아닌 예외(프로그램이 추가한 함수의 예외 등)의 줄을 알아낼때 사용합니다.
    /// </summary>
    public int LastErrorLine { get; private set; } = -1;

    //변수 영역: 스크립트 최상위 영역, 또는 함수 호출 한번의 지역 영역
    //함수 영역의 Parent는 호출한 쪽이 아니라 함수를 만든 영역이므로, 다른 함수의 지역 변수는 보이지 않음
    sealed class Scope
    {
        public Scope(Scope? parent)
        {
            Parent = parent;
        }
        public readonly VariableDictionary Variables = new();
        public readonly Scope? Parent;
        //이 영역에 이름이 추가/교체/삭제될 때마다 증가 (이름 해석 캐시 검증용)
        public long Version;
        //다른 영역에서 이름을 찾을때 이 영역을 거쳐간 적이 있는지 (그렇다면 이 영역이 바뀔때 모든 캐시를 무효화)
        public bool Shared;
        //구조체 값 하나의 영역이라면 그 구조체 값 (필드와 구조체 함수가 이 영역에 있음)
        public StructInstance? Instance;
        //멤버 이름(me.name 등)은 미리 선언하지 않고 찾을 때 구조체 값을 따라가서 찾음 (1.6.2부터, Struct.cs의 find 참고)
        //이 영역에서 지웠거나 다른 이름으로 가려진 멤버 이름 (변수에 구조체 값을 다시 넣으면 다시 보임)
        public HashSet<string>? Hidden;
        //이 영역에 있는 점(.)이 들어간 이름의 개수 (구조체 값을 넣을때 덮어쓸 이름이 있는지 빠르게 확인하기 위함)
        public int Dotted;
        //이름을 처음 만든 순서 (구조체 값의 영역에서만 기록하며, 생성자가 끝나면 구조체 값의 Members가 됨)
        public List<string>? Order;

        //이름을 추가하거나 바꿈 (이미 있었다면 원래 있던 것을 previous로 돌려줌)
        public bool Set(string name , object? holder , out object? previous)
        {
            if (Variables.TryGetValue(name , out previous))
            {
                Variables[name] = holder;
                return true;
            }
            Variables.Add(name , holder);
            if (name.Contains('.'))
                Dotted++;
            Order?.Add(name);
            return false;
        }
        public bool Remove(string name , out object? holder)
        {
            if (!Variables.Remove(name , out holder))
                return false;
            if (name.Contains('.'))
                Dotted--;
            Order?.Remove(name);
            return true;
        }
    }
    //지금 실행중인 영역 (처음에는 스크립트 최상위 영역, for 문 안에서는 반복 한번의 영역)
    Scope current;
    //스크립트 최상위 영역
    readonly Scope top;
    //이 인터프리터에서만 삭제한 전역 함수/변수 (전역 목록은 다른 인터프리터와 공유하므로 직접 지우지 않음)
    HashSet<string> removed_globals = new();
    //Shared 영역 또는 removed_globals가 바뀔 때마다 증가 (이름 해석 캐시 검증용)
    long bindings_version = 0;
    //removed_globals가 바뀌거나 Runtime.AddCommands가 전역 이름을 덮어쓴 것을 알게 될 때마다 증가 (전역 목록에서 찾은 결과의 캐시 검증용)
    int global_epoch = 0;
    //마지막으로 확인한 Runtime.GlobalsVersion
    int globals_seen = 0;
    //Runtime.AddCommands가 전역 이름을 덮어썼다면 이름 해석 캐시를 모두 버림 (Run()/ExecuteLine()을 시작할 때, C# 함수가 돌아왔을 때 확인)
    void sync_globals()
    {
        int version = runtime.GlobalsVersion;
        if (version == globals_seen)
            return;
        globals_seen = version;
        global_epoch++;
        bindings_version++;
    }

    //이름 해석 캐시: 컴파일된 줄에서 이름이 나오는 자리마다 하나씩 있으며, 마지막으로 찾은 결과를 기억함
    //(전역 목록은 삭제되지 않고, 교체는 Runtime.AddCommands만 하므로(sync_globals), 한번 찾은 전역 함수/변수는 이 인터프리터에서 삭제하거나 AddCommands로 덮어쓰기 전까지 그대로임)
    sealed class NameSite
    {
        public NameSite(string name)
        {
            Name = name;
            //멤버 이름일수 있는지 (a.b.c → 점 앞의 이름 a, a.b 중 하나에 구조체 값이 있다면)
            //1.7.0부터 점 앞의 이름을 모두 만들어두지 않음 (점이 많은 긴 이름은 길이의 제곱만큼 메모리를 썼음)
            for (int dot = name.IndexOf('.') ; dot >= 0 ; dot = name.IndexOf('.' , dot + 1))
            {
                if (dot > 0 && dot < name.Length - 1)
                {
                    Member = true;
                    break;
                }
            }
            int first = name.IndexOf('.');
            if (first > 0 && first < name.Length - 1)
                First = name[..first];
        }
        public readonly string Name;
        //점이 들어간 이름이라면 멤버 이름일수 있음 (그 점 앞의 이름의 변수에 구조체 값이 있다면)
        public readonly bool Member;
        //첫 점 앞의 이름 (점이 들어간 이름이 없는 영역에서는 이 이름만 변수일수 있음, 이름이 점으로 시작한다면 null)
        public readonly string? First;
        //1단계: 같은 영역에서 다시 찾는 경우 (while 문 등)
        public Scope? Scope;
        public long ScopeVersion, Version;
        public object? Holder;
        //2단계: 바깥 영역이 같은 새 영역에서 찾는 경우 (for 문의 반복 한번, 같은 함수의 다른 호출 등)
        public Scope? Parent;
        public long ParentVersion;
        public object? ParentHolder;
        //3단계: 전역 목록에서 찾은 경우 (global_epoch로 검증)
        public object? Global;
        public int GlobalEpoch = -1;
    }
    //영역에 이름이 추가/교체/삭제되었음을 알림
    void scope_changed(Scope scope)
    {
        scope.Version++;
        if (scope.Shared)
            bindings_version++;
    }
    //지금 영역에서 이름을 찾음 (지금 영역 → 바깥 영역 → 전역 순서)
    bool resolve(NameSite site , out object? holder)
    {
        Scope scope = current;
        if (site.Scope == scope && site.ScopeVersion == scope.Version && site.Version == bindings_version)
        {
            holder = site.Holder;
            return true;
        }
        Scope? parent = scope.Parent;
        if (parent is not null && site.Parent == parent && site.ParentVersion == bindings_version && !scope.Variables.ContainsKey(site.Name)
            && !(site.Member && find_member(scope , site , out _)))
        {
            holder = site.ParentHolder;
            remember(site , scope , holder);
            return true;
        }
        return resolve_slow(site , out holder);
    }
    bool resolve_slow(NameSite site , out object? holder)
    {
        Scope scope = current;
        string name = site.Name;
        if (scope.Variables.TryGetValue(name , out holder) || (site.Member && find_member(scope , site , out holder)))
        {
            remember(site , scope , holder);
            return true;
        }
        bool found = false;
        for (Scope? outer = scope.Parent ; outer is not null ; outer = outer.Parent)
        {
            //이 영역이 바뀌면 이 결과도 바뀔수 있음
            outer.Shared = true;
            if (outer.Variables.TryGetValue(name , out holder) || (site.Member && find_member(outer , site , out holder)))
            {
                found = true;
                break;
            }
        }
        if (!found)
        {
            if (site.GlobalEpoch == global_epoch)
            {
                holder = site.Global;
            }
            else
            {
                if (!search_global(name , out holder))
                    return false;
                site.Global = holder;
                site.GlobalEpoch = global_epoch;
            }
        }
        remember(site , scope , holder);
        if (scope.Parent is not null)
        {
            site.Parent = scope.Parent;
            site.ParentVersion = bindings_version;
            site.ParentHolder = holder;
        }
        return true;
    }
    void remember(NameSite site , Scope scope , object? holder)
    {
        site.Scope = scope;
        site.ScopeVersion = scope.Version;
        site.Version = bindings_version;
        site.Holder = holder;
    }
    bool search_global(string name , out object? value)
    {
        if (!removed_globals.Contains(name))
        {
            //전역 목록은 다른 스레드에서 함수/변수가 추가될수 있으므로 잠금
            lock (runtime.Global)
            {
                if (runtime.Global.TryGetValue(name , out value)) return true;
            }
        }
        value = null;
        return false;
    }
    void substitute_variable(string name , object? value)
    {
        //새로 만드는 변수는 항상 지금 영역에 둠 (전역 목록은 다른 인터프리터와 공유함)
        Scope scope = current;
        //같은 이름의 멤버 이름이 있었다면 가려짐 (나중에 이 이름을 지워도 다시 보이지 않음)
        if (name.Contains('.') && !scope.Variables.ContainsKey(name) && find_member(scope , name , out _ , out _ , out _))
            (scope.Hidden ??= new()).Add(name);
        //구조체 값을 담은 변수를 덮어쓴다면 그 구조체 값은 더 이상 이 이름에 담겨있지 않음
        if (scope.Set(name , value , out object? previous))
            forget(scope , name , previous);
        scope_changed(scope);
    }
    bool remove_variable(string name)
    {
        //읽을 때와 같은 순서로 찾아서 삭제함 (호출한 다른 함수의 지역 변수는 삭제하지 않음)
        for (Scope? scope = current ; scope is not null ; scope = scope.Parent)
        {
            if (scope.Remove(name , out object? holder))
            {
                //구조체 값을 담은 변수라면 멤버 이름(이름.필드 등)도 함께 사라짐
                forget(scope , name , holder);
                scope_changed(scope);
                touch(scope);
                return true;
            }
            //멤버 이름이라면 이 영역에서만 보이지 않게 함 (구조체 값의 필드는 그대로)
            if (name.Contains('.') && find_member(scope , name , out _ , out _ , out _))
            {
                (scope.Hidden ??= new()).Add(name);
                scope_changed(scope);
                touch(scope);
                return true;
            }
        }
        //전역 함수/변수는 이 인터프리터에서만 보이지 않게 함
        if (removed_globals.Contains(name)) return false;
        lock (runtime.Global)
        {
            if (!runtime.Global.ContainsKey(name)) return false;
        }
        removed_globals.Add(name);
        global_epoch++;
        bindings_version++;
        return true;
    }
    static bool is_true(object?[] values) => values.Length > 0 && Parser.IsTrue(values[0]);

    public List<CommandLine> scripts = new();
    public object? ExecuteLine(string cmd)
    {
        int index = scripts.Count;
        scripts.Add(new(cmd));
        return ExecuteLine(index);
    }
    /// <summary>
    /// 한 줄만 실행합니다. 실행 위치를 옮기는 키워드(if, while, goto 등)는 Run()으로 실행할 때만 사용할수 있습니다.
    /// </summary>
    public object? ExecuteLine(int line)
    {
        //다른 스레드에서 실행중이라면 아무것도 바꾸기 전에 오류 (1.8.0부터)
        Interpreter? outer = enter();
        int current = CurrentExecuteLine;
        CurrentExecuteLine = line;
        int mark = hold_roots(out int floor);
        statement_floor = mark;
        try
        {
            materialize_inline();
            object? result = execute_line(line , false);
            escape(result is ReturnInfo ri ? ri.value : result);
            return result;
        }
        catch (GrammarErrorException e)
        {
            return e.Error;
        }
        //runtime.exit: 실행중인 Run()이 없다면 이 줄의 실행이 끝남 (Run() 도중에 C# 함수가 호출한 ExecuteLine()이라면 Run()까지 그대로 보내서 인터프리터를 끝냄)
        catch (JyunoExitException exit) when (exit.Interpreter == this && !running)
        {
            escape(exit.Value);
            return exit.Value;
        }
        catch (Exception e) when (mark_error(e))
        {
            throw;
        }
        finally
        {
            CurrentExecuteLine = current;
            release_roots(mark , floor);
            leave(outer);
        }
    }
    //예외가 Run()/ExecuteLine() 밖으로 나가기 전에 오류가 난 줄을 기록함 (예외 필터는 finally보다 먼저 실행되므로 가장 안쪽의 줄을 알수 있음, 예외를 잡지는 않음)
    bool mark_error(Exception e)
    {
        //ttl의 제한 시간이 지난 것은 오류가 아님 (C# 함수가 ttl 안에서 Run()을 다시 호출했다면 그 밖으로 지나갈수 있음), runtime.exit도 오류가 아님
        if (e is GrammarErrorException or TtlExpiredException or JyunoExitException)
            return false;
        //던진 구조체 값은 반환값처럼 인터프리터 밖으로 나간 값
        if (e is JyunoThrownException thrown)
            escape(thrown.Value);
        int line = CurrentExecuteLine;
        if (e is JyunoException jyuno && jyuno.Line < 0)
            jyuno.Line = line;
        LastErrorLine = e is JyunoException { Line: >= 0 } marked ? marked.Line : line;
        return false;
    }

    bool running = false;
    public object? Run(int start = 0)
    {
        //다른 스레드에서 실행중이라면 아무것도 바꾸기 전에 오류 (1.8.0부터)
        Interpreter? outer = enter();
        bool began = false;
        try
        {
            //이미 실행중인지 확인하고 실행중으로 표시 (runtime 명령어가 있다면 다른 스레드의 await가 볼수 있도록 잠금, RuntimeCommands.cs)
            begin_running();
            began = true;
            return run_script(start);
        }
        finally
        {
            leave(outer);
            //끝나기를 기다리던 다른 인터프리터는 이 스레드가 인터프리터에서 나온 뒤에 깨움
            if (began)
                end_running();
        }
    }
    object? run_script(int start)
    {
        //C# 함수가 ExecuteLine()으로 실행중인 줄(함수 호출 도중 등)에서 Run()을 호출했다면, 끝난 뒤 그 줄과 영역으로 되돌림
        int caller_line = CurrentExecuteLine;
        //실행 도중에 ExecuteLine(string)으로 추가된 줄은 그 자리에서 이미 실행되었으므로 다시 실행하지 않음
        int end = scripts.Count;
        //인라인된 호출 도중에 C# 함수가 Run()을 호출했다면 ExecuteLine()처럼 함수 영역을 먼저 만듦
        materialize_inline();
        Scope caller_scope = current;
        //인라인된 호출은 호출 프레임을 만들지 않으므로, 그 안에서 다시 실행한다면 프레임을 만들어 둠 (반복문의 상태가 바깥 호출과 섞이지 않도록)
        bool frameless = inline_depth > (frames.Count > 0 ? frames.Peek().InlineDepth : 0);
        if (frameless)
        {
            inline_depth--;
            frames.Push(new CallFrame(inline_args , inline_depth));
        }
        //스크립트가 바뀌었을수 있으므로 블록 정보를 새로 계산 (프로그램이 scripts를 바꿨다면 runtime.load로 불러온 줄의 기록도 확인)
        prune_loaded();
        blocks = null;
        top_repeat_counts.Clear();
        top_for_states.Clear();
        current = top;
        int mark = hold_roots(out int floor);
        //C# 함수에서 Run()을 호출했다면 그 함수를 호출한 줄의 영역
        roots.Add(caller_scope);
        statement_floor = roots.Count;
        try
        {
            //ttl 안에서 C# 함수가 Run()을 다시 호출했다면 그 실행도 시간 제한을 받음 (Ttl.cs)
            if (ttl is not null)
                return run_top_watched(start , end);
            for (CurrentExecuteLine = start ; CurrentExecuteLine < end ; CurrentExecuteLine++)
            {
                //runtime.load로 불러온 파일의 줄은 건너뜀 (불러온 곳에서 실행함, RuntimeCommands.cs)
                if (CurrentExecuteLine >= loaded_from && skip_loaded())
                    continue;
                next_statement();
                var ret = execute_line(CurrentExecuteLine , true);
                if (ret is ReturnInfo ri)
                {
                    escape(ri.value);
                    return ri.value;
                }
                //문법 오류가 있다면 실행을 멈추고 오류를 반환
                if (ret is GrammarError)
                    return ret;
            }
            return null;
        }
        catch (GrammarErrorException e)
        {
            //함수 안에서 발생한 문법 오류
            return e.Error;
        }
        //runtime.exit: 함수 안이나 불러온 파일 안에서 실행해도 바로 끝나며, 최상위의 return처럼 그 값을 반환 (1.8.0부터)
        catch (JyunoExitException exit) when (exit.Interpreter == this)
        {
            escape(exit.Value);
            return exit.Value;
        }
        catch (Exception e) when (mark_error(e))
        {
            throw;
        }
        finally
        {
            //반환되거나 예외가 발생해도 다시 실행할수 있도록 (for 문 안에서 끝났다면 최상위 영역으로 되돌림)
            current = caller_line >= 0 ? caller_scope : top;
            top_for_states.Clear();
            CurrentExecuteLine = caller_line;
            if (frameless)
            {
                frames.Pop();
                inline_depth++;
            }
            release_roots(mark , floor);
        }
    }
    object? execute_line(int line , bool flow)
    {
        if (CancellationToken.IsCancellationRequested)
            throw new OperationCanceledException("실행이 취소되었습니다." , CancellationToken);
        CompiledLine compiled = compiled_line(line);
        if (compiled.Error is string error)
            return new GrammarError(line , error);
        //키워드는 인터프리터 차원에서 관리
        if (compiled.Keyword is KeywordType keyword)
            return process_keyword(compiled , keyword , line , flow);
        return compiled.Expression();
    }

    //if/else/end 등의 짝 (Run 할때 계산)
    BlockMap? blocks = null;
    BlockMap get_blocks()
    {
        //ExecuteLine(string) 등으로 줄이 추가되었다면 다시 계산
        if (blocks is null || blocks.Count != scripts.Count)
        {
            //runtime.load로 불러온 파일의 블록은 그 파일 안에서만 짝을 찾음 (RuntimeCommands.cs)
            blocks = new BlockMap(scripts , loaded_boundaries());
            inline_shapes.Clear();
        }
        return blocks;
    }
    //repeat 줄 → 남은 반복 횟수 (함수 호출마다 따로 관리해야 재귀 호출에서도 섞이지 않음)
    Dictionary<int , long> top_repeat_counts = new();
    Dictionary<int , long> repeat_counts => frames.Count > 0 ? frames.Peek().RepeatCounts : top_repeat_counts;
    //for 줄 → 순회 상태 (repeat과 마찬가지로 함수 호출마다 따로 관리)
    Dictionary<int , ForState> top_for_states = new();
    Dictionary<int , ForState> for_states => frames.Count > 0 ? frames.Peek().ForStates : top_for_states;
    //for 문의 순회 상태: 순회할 원소, 지금 위치, for 문 바깥 영역
    sealed class ForState
    {
        public ForState(string name , object?[] items , Scope outer)
        {
            Name = name;
            Items = items;
            Outer = outer;
        }
        public readonly string Name;
        public readonly object?[] Items;
        public readonly Scope Outer;
        public int Index;
    }
    //for 문의 순회할 원소를 만들기 전에 메모리 한도를 확인 (문자열은 글자마다 한 글자 문자열 하나)
    static void reserve_for(object? source)
    {
        if (source is string chars)
            Reserve(chars.Length * 40L + 32);
        else if (source is System.Collections.IList list)
            ReserveItems(list.Count);
    }
    //반복 한번을 위한 새 영역을 만들고 원소를 변수에 넣음
    void enter_for(ForState state)
    {
        current = new Scope(state.Outer);
        declare_variable(state.Name , state.Items[state.Index]);
    }
    //for 문을 빠져나감 (for 문 바깥 영역으로 되돌림)
    void exit_for(int line)
    {
        if (for_states.Remove(line , out ForState? state))
            current = state.Outer;
    }
    //다음에 실행할 줄을 정함 (Run의 반복문에서 1을 더하므로 1을 뺌)
    void jump(int next_line) => CurrentExecuteLine = next_line - 1;
    KeywordType keyword_of(int line) => (KeywordType)scripts[line].tokens[0].value;

    object? process_keyword(CompiledLine compiled , KeywordType keyword , int line , bool flow)
    {
        Token[] tokens = compiled.Tokens;
        //반환
        if (keyword is KeywordType.Return)
        {
            var ret = compiled.Arguments();
            return new ReturnInfo(ret.Length is 0 ? null : ret[0]);
        }
        //지역 변수 선언 (실행 위치를 옮기지 않으므로 ExecuteLine()에서도 사용 가능)
        if (keyword is KeywordType.Local)
        {
            declare_local(compiled);
            return null;
        }
        //던지기 (실행 위치를 옮기지 않으므로 ExecuteLine()에서도 사용 가능, Try.cs)
        if (keyword is KeywordType.Throw)
            return throw_value(compiled , line);
        //나머지 키워드는 실행 위치를 옮기므로 Run()으로 실행할 때만 사용 가능
        if (!flow)
            throw new JyunoException($"'{keyword.ToString().ToLowerInvariant()}' 키워드는 Run()으로 실행할 때만 사용할수 있습니다.");
        BlockMap map = get_blocks();
        if (map.Errors[line] is string error)
            return new GrammarError(line , error);
        switch (keyword)
        {
            //이동
            case KeywordType.Goto:
                var target = compiled.Arguments();
                if (target.Length is 0)
                {
                    throw new JyunoException("이동할 값을 넣지 않았습니다.");
                }
                if (!Values.TryGetInteger(target[0] , out long goto_line))
                    throw new JyunoException("실행 위치는 음이 아닌 정수여야 합니다.");
                if (goto_line < 0)
                    throw new JyunoException("실행 위치를 음수로 이동할수 없습니다.");
                //runtime.load로 불러온 파일 안에서는 그 파일 안의 줄 번호 (1.8.0부터, RuntimeCommands.cs)
                int destination = goto_destination(line , goto_line);
                //함수 안팎으로는 이동할수 없음
                if ((destination < scripts.Count ? map.Owner[destination] : -1) != map.Owner[line])
                    throw new JyunoException("goto로 함수 안팎을 넘나들수 없습니다.");
                //try/catch 본문 안쪽으로는 이동할수 없음 (같은 본문이나 바깥 블록으로는 가능, 1.7.0부터)
                if (!map.CanEnter(line , destination))
                    throw new JyunoException("goto로 try/catch 블록 안쪽으로 들어갈수 없습니다.");
                //goto로 빠져나가는 for 문은 안쪽부터 정리 (마지막에 가장 바깥 for 문의 바깥 영역으로 되돌아감)
                foreach (int for_line in for_states.Keys.Where(o => !(o < destination && destination <= map.Pair[o])).OrderByDescending(o => o).ToList())
                    exit_for(for_line);
                //goto로 만든 반복문도 반복문의 끝(end)처럼 메모리 사용량을 확인
                poll_memory();
                jump(destination);
                break;
            //만약
            case KeywordType.If:
                //실행하지 않을꺼라면 else 또는 end 다음 줄로 건너뛰기
                if (!compiled.Condition())
                    jump(map.Pair[line] + 1);
                //실행할꺼면 어짜피 else 마주칠때까지 실행하면 됨
                break;
            case KeywordType.Else:
                //if가 참이어서 여기까지 왔으므로 end 다음 줄로 건너뛰기
                jump(map.Pair[line] + 1);
                break;
            case KeywordType.While:
                //실행하지 말아야 한다면 end 다음 줄로 건너뛰기
                if (!compiled.Condition())
                    jump(map.Pair[line] + 1);
                break;
            case KeywordType.Repeat:
                //repeat 줄은 반복문에 새로 들어올때만 실행되므로, 항상 횟수를 새로 정함
                var count = compiled.Arguments();
                //반복 횟수는 자연수여야만 함, 아니라면 실행하지 않음
                if (count.Length > 0 && Values.TryGetInteger(count[0] , out long n) && n > 0)
                {
                    repeat_counts[line] = n;
                }
                else
                {
                    repeat_counts.Remove(line);
                    jump(map.Pair[line] + 1);
                }
                break;
            case KeywordType.End:
                int opener = map.Pair[line];
                //반복문의 다음 반복: 지난번에 잰 뒤로 많이 할당했다면 메모리 사용량을 다시 잼 (if의 end에서도 확인하지만 비용은 같음)
                poll_memory();
                switch (keyword_of(opener))
                {
                    //while은 조건을 다시 검사
                    case KeywordType.While:
                        jump(opener);
                        break;
                    //repeat은 남은 횟수가 있다면 repeat 다음 줄부터 다시 실행
                    case KeywordType.Repeat:
                        if (repeat_counts.TryGetValue(opener , out long left) && left > 1)
                        {
                            repeat_counts[opener] = left - 1;
                            jump(opener + 1);
                        }
                        else
                            repeat_counts.Remove(opener);
                        break;
                    //for는 남은 원소가 있다면 새 영역에서 for 다음 줄부터 다시 실행
                    case KeywordType.For:
                        if (for_states.TryGetValue(opener , out ForState? state))
                        {
                            current = state.Outer;
                            if (++state.Index < state.Items.Length)
                            {
                                enter_for(state);
                                jump(opener + 1);
                            }
                            else
                                for_states.Remove(opener);
                        }
                        break;
                }
                break;
            case KeywordType.Break:
                //가장 안쪽 반복문의 end 다음 줄로 건너뛰기
                int loop_end = map.Pair[line];
                repeat_counts.Remove(map.Pair[loop_end]);
                exit_for(map.Pair[loop_end]);
                jump(loop_end + 1);
                break;
            //for (이름) (컬렉션): 컬렉션의 원소를 차례대로 (이름)에 넣고 for와 end 사이를 실행
            case KeywordType.For:
                if (tokens.Length < 3 || tokens[1].type is not TokenType.Name)
                    throw new JyunoException("for는 'for (이름) (배열/리스트/문자열)' 형식으로만 쓸수 있습니다.");
                //goto 등으로 순회 중인 for 줄로 다시 왔다면 이전 순회는 끝냄
                exit_for(line);
                var source = compiled.Arguments();
                if (source.Length is not 1)
                    throw new JyunoException("for 다음에는 변수 이름과 순회할 값 하나만 와야 합니다.");
                reserve_for(source[0]);
                object?[] items = source[0] switch {
                    string text => text.Select(c => (object?)c.ToString()).ToArray(),
                    //순회 도중 컬렉션이 바뀌어도 영향을 받지 않도록 복사
                    System.Collections.IList list => list.Cast<object?>().ToArray(),
                    _ => throw new JyunoException($"'{Values.Show(source[0])}'은/는 순회할수 없습니다. (배열/리스트/문자열만 가능)")
                };
                if (items.Length is 0)
                {
                    jump(map.Pair[line] + 1);
                    break;
                }
                ForState for_state = new((string)tokens[1].value , items , current);
                for_states[line] = for_state;
                enter_for(for_state);
                break;
            //함수 정의: 이름에 함수를 저장하고 endfunc 다음 줄로 건너뛰기
            case KeywordType.Func:
                if (tokens.Length != 2 || tokens[1].type is not (TokenType.Name or TokenType.Operator))
                    throw new JyunoException("func 다음에는 함수 이름 하나만 와야 합니다.");
                //func (연산자): 구조체의 연산자 다시 정의 (구조체 생성자 안에서만, 1.6.0부터)
                if (tokens[1].type is TokenType.Operator)
                {
                    string symbol = (string)tokens[1].value;
                    if (!Grammar.IsOverloadable(symbol))
                        throw new JyunoException($"연산자 '{symbol}'은/는 다시 정의할수 없습니다.");
                    if (map.Owner[line] < 0 || keyword_of(map.Owner[line]) is not KeywordType.Struct)
                        throw new JyunoException($"연산자 '{symbol}'은/는 구조체(struct) 안에서만 다시 정의할수 있습니다.");
                }
                substitute_variable((string)tokens[1].value , new JyunoFunction(this , (string)tokens[1].value , line , map.Pair[line] , current));
                jump(map.Pair[line] + 1);
                break;
            //구조체 정의: 이름에 구조체를 저장하고 endstruct 다음 줄로 건너뛰기 (Struct.cs)
            case KeywordType.Struct:
                if (tokens.Length != 2 || tokens[1].type is not TokenType.Name)
                    throw new JyunoException("struct 다음에는 구조체 이름 하나만 와야 합니다.");
                substitute_variable((string)tokens[1].value , new JyunoStructType(this , (string)tokens[1].value , line , map.Pair[line] , current , map.HasInnerStruct[line]));
                jump(map.Pair[line] + 1);
                break;
            //파라미터: 몇번째 param인지에 따라 인자를 받음 (인자가 부족하면 null)
            case KeywordType.Param:
                if (tokens.Length != 2 || tokens[1].type is not TokenType.Name)
                    throw new JyunoException("param 다음에는 파라미터 이름 하나만 와야 합니다.");
                if (frames.Count is 0)
                    throw new JyunoException("param은 함수가 호출되었을 때만 사용할수 있습니다.");
                object?[] args = frames.Peek().Args;
                int index = map.ParamIndex[line];
                object? arg = index < args.Length ? args[index] : null;
                //다시 실행될수 있는 param 줄(반복문 안, goto가 있는 함수)은 인자의 원래 값을 남겨둬야 하므로 소유권을 가져가지 않음
                if (!map.ParamOnce[line])
                    escape(arg);
                declare_variable((string)tokens[1].value , arg);
                break;
            //함수/구조체의 끝 (본문은 이 줄에 도달하면 끝남)
            case KeywordType.EndFunc:
            case KeywordType.EndStruct:
                break;
            //시간 제한 블록: 블록이 끝날 때까지 이 줄에서 실행함 (Ttl.cs)
            case KeywordType.Ttl:
                return run_ttl(compiled , line , map);
            //ttl을 거치지 않고 들어온 블록(goto 등)의 끝은 아무것도 하지 않음 (ttl을 거쳤다면 run_ttl이 이 줄을 건너뜀)
            case KeywordType.EndTtl:
                break;
            //try 블록: 블록이 끝날 때까지 이 줄에서 실행함 (Try.cs)
            case KeywordType.Try:
                return run_try(line , map);
            //try 블록 밖에서 catch 줄에 왔다면(Run(시작 줄) 등) try 본문이 끝난 것과 같음
            case KeywordType.Catch:
                jump(map.Pair[line] + 1);
                break;
            case KeywordType.Tried:
                break;
        }
        return null;
    }

    //local (이름) 또는 local (이름) = (값): 바깥에 같은 이름의 변수가 있어도 지금 영역에 변수를 새로 만듦
    void declare_local(CompiledLine compiled)
    {
        Token[] tokens = compiled.Tokens;
        if (tokens.Length < 2 || tokens[1].type is not TokenType.Name)
            throw new JyunoException("local 다음에는 변수 이름이 와야 합니다.");
        //대입 연산이 금지되었는가?
        if (BlockSubstitute)
            throw new JyunoException("런타임에서 변수 대입 연산을 허용하지 않습니다.");
        string name = (string)tokens[1].value;
        object? value = null;
        if (tokens.Length > 2)
        {
            if (compiled.LocalValue is not Func<object?> local_value)
                throw new JyunoException("local은 'local (이름)' 또는 'local (이름) = (값)' 형식으로만 쓸수 있습니다.");
            value = local_value();
        }
        //이미 지금 영역에 있는 이름이라면 일반 대입과 같음 (상수/함수는 바꿀수 없음)
        if (find(current , name , name.Contains('.') , out object? existing))
        {
            if (existing is VariableInterface vi)
                assign(vi , name , value);
            else
                throw new JyunoException($"'{name}'은/는 변수가 아닙니다.");
            return;
        }
        declare_variable(name , value);
    }

    //함수 호출 정보 (인자, 반복 횟수)
    sealed class CallFrame
    {
        public CallFrame(object?[] args , int inline_depth)
        {
            Args = args;
            InlineDepth = inline_depth;
        }
        public readonly object?[] Args;
        //이 호출이 시작될 때 진행중이던 인라인된 호출의 수 (이보다 많다면 가장 안쪽의 호출은 프레임이 없는 인라인된 호출)
        public readonly int InlineDepth;
        public readonly Dictionary<int , long> RepeatCounts = new();
        public readonly Dictionary<int , ForState> ForStates = new();
        //호출이 끝나면 되돌릴 상태: 호출한 줄, 호출한 쪽의 영역, 진행중이던 인라인된 호출
        public int Line;
        public Scope Caller = null!;
        public InlineShape? OuterInline;
        //메모리 한도: 호출 전의 roots 위치와 statement_floor, 돌려준 값 (Memory.cs)
        public int Mark, Floor;
        public object? Result;
    }
    Stack<CallFrame> frames = new();
    //무한 재귀로 프로그램이 죽지 않도록 제한 (기본값, 인터프리터마다 CallDepthLimit으로 바꿀수 있음)
    public const int MaxCallDepth = 200;
    //함수를 한번 더 호출할수 있는지 (깊이 제한, 그리고 C# 스택이 부족하면 프로그램이 죽으므로 그 전에 오류)
    void check_call_depth()
    {
        if (frames.Count + inline_depth >= call_depth_limit)
            throw new JyunoLimitException($"함수 호출이 너무 깊습니다. (최대 {call_depth_limit}번)");
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
            throw new JyunoLimitException("함수 호출이 너무 깊어서 스택이 부족합니다.");
        //인라인된 호출은 줄을 실행하지 않으므로, 한 줄 안에서 끝나지 않는 재귀도 멈출수 있도록 호출마다 취소를 확인 (1.7.0부터)
        check_cancel();
        poll_memory();
    }

    //스크립트에서 func로 만든 함수
    sealed class JyunoFunction : FunctionInterface
    {
        public JyunoFunction(Interpreter interpreter , string name , int line , int end , Scope scope)
        {
            this.interpreter = interpreter;
            Name = name;
            this.line = line;
            this.end = end;
            Scope = scope;
        }
        readonly Interpreter interpreter;
        readonly int line, end;
        //func 다음의 이름 (연산자 함수라면 기호, 함수 값을 문자열로 바꿀 때 사용, 1.10.0부터)
        public readonly string Name;
        //함수를 만든 인터프리터 (다른 인터프리터에서 호출하면 이 인터프리터에 들어가서 실행, invoke_function)
        public Interpreter Owner => interpreter;
        //func 줄 (같은 함수인지 비교할 때 사용)
        public int Line => line;
        //함수를 만든 영역 (함수 본문에서 읽을수 있는 바깥 변수, 구조체 함수라면 구조체 값의 영역)
        public readonly Scope Scope;
        //같은 함수를 다른 영역에 만듦 (구조체 값을 복사할때 사용)
        public JyunoFunction Rebind(Scope scope) => new(interpreter , Name , line , end , scope) { shape = shape , shape_known = shape_known };
        public override string ToString() => FunctionText.Of(Name);
        //[실험] 인라이닝: 본문의 모양 (한번만 계산하고, 호출할 때마다 본문의 줄이 그대로인지만 확인)
        InlineShape? shape;
        bool shape_known;
        //스크립트 안에서의 호출
        public object? Call(object?[] args)
        {
            if (interpreter.Inlining)
            {
                //프로그램이 scripts의 줄을 바꿨다면 본문의 모양을 다시 계산
                if (!shape_known || (shape is not null && !shape.Matches(interpreter.scripts)))
                {
                    shape = interpreter.inline_shape(line , end);
                    shape_known = true;
                }
                if (shape is not null)
                    return interpreter.call_inline(this , shape , args);
            }
            return interpreter.call_function(line , end , new Scope(Scope) , args);
        }
        //C# 프로그램에서의 호출: 주고받는 값은 인터프리터 밖의 값
        public object? Execute(params object?[] args)
        {
            Interpreter? outer = interpreter.enter();
            try
            {
                escape(args);
                object? result = Call(args);
                escape(result);
                return result;
            }
            finally
            {
                interpreter.leave(outer);
            }
        }
    }
    //스크립트에서 함수를 호출 (C# 함수라면 인자와 반환값은 인터프리터 밖으로 나갔다 들어온 값)
    object? invoke_function(FunctionInterface function , object?[] args)
    {
        switch (function)
        {
            //다른 인터프리터가 만든 함수/구조체 (interpret로 만든 인터프리터가 돌려준 구조체 값 등)는 그 인터프리터에서 실행 (RuntimeCommands.cs)
            case JyunoFunction jyuno:
                return jyuno.Owner == this ? jyuno.Call(args) : call_foreign(jyuno , jyuno.Owner , args);
            case JyunoStructType type:
                return type.Interpreter == this ? type.Call(args) : call_foreign(type , type.Interpreter , args);
            //인터프리터의 상태가 필요한 내장 명령어 (runtime.load 등, RuntimeCommands.cs)
            case InterpreterCommand command:
                return command.Invoke(this , args);
            default:
                escape(args);
                object? result = function.Execute(args);
                escape(result);
                if (function is NativeFunction { Host: true })
                {
                    after_host_call(result);
                    //C# 함수가 Runtime.AddCommands로 명령어를 바꿨을수 있음
                    sync_globals();
                }
                return result;
        }
    }
    //함수/구조체 본문(line과 end 사이)을 body 영역에서 실행 (함수 안에서 만든 변수는 함수가 끝나면 사라짐)
    object? call_function(int line , int end , Scope body , object?[] args)
    {
        check_call_depth();
        //돌아올 때 되돌릴 상태는 지역 변수 대신 호출 정보에 둠 (재귀 호출 한번마다 쓰는 스택을 줄여서, 깊은 재귀에서도 허용되는 식의 깊이가 줄지 않도록)
        CallFrame frame = begin_call(body , args);
        try
        {
            //ttl 안에서 호출한 함수라면 줄마다 시간 제한을 확인하는 반복문으로 실행 (Ttl.cs)
            if (ttl is not null)
                return frame.Result = call_watched(line , end);
            for (CurrentExecuteLine = line + 1 ; CurrentExecuteLine < end ; CurrentExecuteLine++)
            {
                next_statement();
                var ret = execute_line(CurrentExecuteLine , true);
                if (ret is ReturnInfo ri)
                    return frame.Result = ri.value;
                if (ret is GrammarError error)
                    throw new GrammarErrorException(error);
            }
            return null;
        }
        finally
        {
            end_call(frame);
        }
    }
    CallFrame begin_call(Scope body , object?[] args)
    {
        CallFrame frame = new(args , inline_depth) {
            Line = CurrentExecuteLine , Caller = current , OuterInline = inline_frame ,
            Mark = roots.Count , Floor = statement_floor
        };
        frames.Push(frame);
        //호출한 줄의 영역은 C# 스택에만 있으므로 메모리 사용량을 잴 때 포함 (메모리 한도가 없다면 재지 않으므로 생략)
        if (memory_limited)
            roots.Add(current);
        statement_floor = roots.Count;
        current = body;
        inline_frame = null;
        return frame;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    void end_call(CallFrame frame)
    {
        current = frame.Caller;
        inline_frame = frame.OuterInline;
        frames.Pop();
        CurrentExecuteLine = frame.Line;
        if (roots.Count > frame.Mark)
            roots.RemoveRange(frame.Mark , roots.Count - frame.Mark);
        statement_floor = frame.Floor;
        if (frame.Result is not null)
            hold_result(frame.Result);
    }
    //[실험] 인라이닝 ---
    //param 줄들과 return 한 줄로만 된 함수의 모양 (func 줄 → 모양, 인라인할수 없다면 null)
    sealed class InlineShape
    {
        public InlineShape((int Line, int Index, string Name)[] parameters , int ret , int first , CommandLine[] lines)
        {
            Params = parameters;
            Return = ret;
            First = first;
            Lines = lines;
        }
        public readonly (int Line, int Index, string Name)[] Params;
        public readonly int Return;
        //이 모양을 계산한 줄들 (func 줄부터 endfunc 줄까지)
        public readonly int First;
        public readonly CommandLine[] Lines;
        //scripts의 줄이 모양을 계산했을 때와 같은지 (scripts는 공개된 목록이므로 프로그램이 실행 사이에 줄을 바꾸거나 끼워넣을수 있음)
        public bool Matches(List<CommandLine> scripts)
        {
            CommandLine[] lines = Lines;
            if (scripts.Count < First + lines.Length)
                return false;
            for (int i = 0 ; i < lines.Length ; i++)
            {
                if (!ReferenceEquals(scripts[First + i] , lines[i]))
                    return false;
            }
            return true;
        }
        //영역을 만들지 않고 인자를 바로 읽는 return 식 (인라인할수 없는 식이라면 null)
        public Func<object?>? Direct;
        public bool DirectCompiled;
    }
    //return 식을 인라인용으로 컴파일하는 동안: 파라미터 이름 → 인자 번호
    Dictionary<string , int>? inline_params;
    bool inline_rejected;
    //인라인된 호출의 인자 (호출마다 바꾸고 되돌림)
    object?[] inline_args = Array.Empty<object?>();
    //지금 실행중인 곳이 영역을 만들지 않고 인라인된 호출의 return 식이라면 그 함수의 모양 (그 안에서 다른 함수를 호출하는 동안에는 null)
    InlineShape? inline_frame;
    int? inline_slot(string name) => inline_params is not null && inline_params.TryGetValue(name , out int index) ? index : null;
    //파라미터의 멤버 이름 (파라미터 이름 + "." + 멤버, 파라미터 이름에는 '.'이 없음)
    (int Slot, string Member)? inline_member(string name)
    {
        if (inline_params is null)
            return null;
        int dot = name.IndexOf('.');
        if (dot > 0 && dot < name.Length - 1 && inline_params.TryGetValue(name[..dot] , out int index))
            return (index , name[(dot + 1)..]);
        return null;
    }
    //파라미터 읽기: 인라인된 호출이 진행중이라면 인자를 바로 읽고, 함수 영역이 만들어진 뒤라면 원래대로(normal) 이름을 찾음
    Expr slot_read(int index , Expr normal)
    {
        object? slot()
        {
            object?[] args = inline_args;
            return index < args.Length ? args[index] : null;
        }
        Func<object?> normal_eval = normal.Eval;
        //변수를 읽을 때와 같이 구조체 값이라면 복사본
        Func<object?> eval = () => inline_frame is not null ? read(slot()) : normal_eval();
        if (normal.Borrow is not Func<object?> normal_borrow)
            return new Expr(eval) { MayEndEarly = normal.MayEndEarly };
        Func<bool>? normal_hosted = normal.Hosted;
        return new Expr(eval) {
            Borrow = () => inline_frame is null ? normal_borrow() : EscapeAnalysis ? slot() : read(slot()) ,
            //인자를 바로 읽는 동안에는 C# 코드가 실행되지 않음
            Hosted = normal_hosted is null ? null : () => inline_frame is null && normal_hosted()
        };
    }
    //식 맨 앞에 인자 없이 쓴 파라미터: slot_read와 같지만, 함수 값이라면 인자 없이 호출 (변수에 담긴 함수 값과 같음, 1.10.0부터)
    Expr slot_call(int index , Expr normal)
    {
        Func<object?> normal_eval = normal.Eval;
        return new Expr(() => {
            if (inline_frame is null)
                return normal_eval();
            object?[] args = inline_args;
            object? value = index < args.Length ? args[index] : null;
            return value is FunctionInterface function ? invoke_function(function , Array.Empty<object?>()) : read(value);
        }) { MayEndEarly = normal.MayEndEarly };
    }
    //인라인된 호출(영역을 만들지 않은 호출)이 진행중일때 C# 함수가 ExecuteLine()을 호출했다면, 그 줄이 함수 영역에서 실행되도록 영역을 만듦
    //(이 뒤로는 파라미터도 이 영역의 변수에서 읽음)
    void materialize_inline()
    {
        if (inline_frame is not InlineShape shape)
            return;
        object?[] args = inline_args;
        inline_frame = null;
        current = new Scope(current);
        foreach (var (_ , index , name) in shape.Params)
        {
            object? arg = index < args.Length ? args[index] : null;
            //구조체 인자는 이미 이 호출의 것이므로 그대로 변수에 넣음
            if (arg is StructInstance instance)
                instance.Fresh = true;
            declare_variable(name , arg);
        }
    }
    //return 식을 파라미터를 인자로 바로 읽도록 컴파일 (대입/복합 대입/레이블/삭제/상수 선언이 있다면 함수 영역에 이름이 생기므로 인라인하지 않음)
    Func<object?>? compile_direct(InlineShape shape)
    {
        Token[] tokens = scripts[shape.Return].tokens;
        //':'는 조건 연산자(a ? b : c)의 일부일수도 있으므로 '?'보다 많을 때만 레이블
        int questions = 0, colons = 0;
        foreach (Token token in tokens)
        {
            if (token.type is TokenType.Prefix && token.value is '=')
                return null;
            if (token.type is TokenType.Prefix && token.value is ':')
                colons++;
            if (token.type is TokenType.Operator && (string)token.value is string symbol)
            {
                if (Grammar.CompoundAssignment(symbol) is not null)
                    return null;
                if (symbol is "?")
                    questions++;
            }
        }
        if (colons > questions)
            return null;
        //파라미터 이름이 겹치거나 '.'이 있다면 구조체 파라미터의 멤버 이름과 서로 덮어쓸수 있으므로 인라인하지 않음
        Dictionary<string , int> parameters = new();
        foreach (var (_ , index , name) in shape.Params)
        {
            if (name.Contains('.') || !parameters.TryAdd(name , index))
                return null;
        }
        inline_params = parameters;
        inline_rejected = false;
        try
        {
            Expr[] arguments = compile_keyword_arguments(tokens , 1);
            if (inline_rejected)
                return null;
            if (arguments.Length is 0)
                return () => null;
            Func<object?> first = arguments[0].Eval;
            if (arguments.Length is 1)
                return first;
            Func<object?>[] rest = Array.ConvertAll(arguments[1..] , o => o.Eval);
            return () => {
                object? value = first();
                foreach (Func<object?> eval in rest)
                    eval();
                return value;
            };
        }
        finally
        {
            inline_params = null;
        }
    }
    readonly Dictionary<int , InlineShape?> inline_shapes = new();
    //인라인된 호출의 깊이 (CallDepthLimit 검사에 포함)
    int inline_depth = 0;

    InlineShape? inline_shape(int line , int end)
    {
        if (inline_shapes.TryGetValue(line , out InlineShape? shape) && (shape is null || shape.Matches(scripts)))
            return shape;
        BlockMap map = get_blocks();
        shape = null;
        List<(int, int, string)> parameters = new();
        int ret = -1;
        bool ok = end < map.Count && map.Pair[line] == end;
        for (int l = line + 1 ; ok && l < end ; l++)
        {
            Token[] tokens = scripts[l].tokens;
            if (tokens.Length is 0)
                continue;
            //return 다음에는 실행되지 않는 줄이 있어도 되지만, 단순하게 하기 위해 인라인하지 않음
            if (ret >= 0 || map.Errors[l] is not null || compiled_line(l).Error is not null || tokens[0].type is not TokenType.Keyword)
            {
                ok = false;
                break;
            }
            switch ((KeywordType)tokens[0].value)
            {
                case KeywordType.Param when tokens.Length is 2 && tokens[1].type is TokenType.Name:
                    parameters.Add((l , map.ParamIndex[l] , (string)tokens[1].value));
                    break;
                case KeywordType.Return:
                    ret = l;
                    break;
                default:
                    ok = false;
                    break;
            }
        }
        if (ok && ret >= 0)
            shape = new InlineShape(parameters.ToArray() , ret , line , scripts.GetRange(line , end - line + 1).ToArray());
        inline_shapes[line] = shape;
        return shape;
    }

    //함수 본문을 줄 단위로 실행하지 않고 바로 계산 (영역, 인자, 실행 위치, 오류는 call_function과 같음)
    object? call_inline(JyunoFunction function , InlineShape shape , object?[] args)
    {
        check_call_depth();
        //ttl 안에서의 호출은 줄을 실행하지 않으므로 호출마다 시간 제한을 확인
        if (ttl is not null)
            check_ttl();
        int current_line = CurrentExecuteLine;
        Scope caller = current;
        if (!shape.DirectCompiled)
        {
            shape.Direct = compile_direct(shape);
            shape.DirectCompiled = true;
        }
        InlineShape? outer_frame = inline_frame;
        if (shape.Direct is Func<object?> direct)
        {
            //파라미터가 받는 구조체 인자는 param처럼 소유권을 가져오거나 복사함 (인라인된 본문의 구조체 함수가 필드를 바꿀수 있으므로)
            int count = Math.Min(args.Length , shape.Params.Length);
            for (int i = 0 ; i < count ; i++)
            {
                if (args[i] is not StructInstance)
                    continue;
                args = (object?[])args.Clone();
                for (int j = i ; j < count ; j++)
                {
                    if (args[j] is StructInstance instance)
                        args[j] = take(instance);
                }
                break;
            }
            object?[] outer_args = inline_args;
            int direct_mark = hold_roots(out int direct_floor);
            if (memory_limited)
            {
                roots.Add(caller);
                roots.Add(outer_args);
            }
            //파라미터가 아닌 이름은 함수를 만든 영역에서 찾음 (함수 영역에는 파라미터만 있으므로 결과가 같음)
            current = function.Scope;
            inline_args = args;
            inline_frame = shape;
            inline_depth++;
            object? direct_result = null;
            try
            {
                CurrentExecuteLine = shape.Return;
                return direct_result = direct();
            }
            finally
            {
                current = caller;
                inline_args = outer_args;
                inline_frame = outer_frame;
                inline_depth--;
                CurrentExecuteLine = current_line;
                release_roots(direct_mark , direct_floor);
                hold_result(direct_result);
            }
        }
        object?[] caller_args = inline_args;
        int mark = hold_roots(out int floor);
        if (memory_limited)
        {
            roots.Add(caller);
            roots.Add(caller_args);
        }
        current = new Scope(function.Scope);
        inline_args = args;
        inline_frame = null;
        inline_depth++;
        object? result = null;
        try
        {
            foreach (var (line , index , name) in shape.Params)
            {
                CurrentExecuteLine = line;
                declare_variable(name , index < args.Length ? args[index] : null);
            }
            CurrentExecuteLine = shape.Return;
            object?[] ret = compiled_line(shape.Return).Arguments();
            return result = ret.Length is 0 ? null : ret[0];
        }
        finally
        {
            current = caller;
            inline_args = caller_args;
            inline_frame = outer_frame;
            inline_depth--;
            CurrentExecuteLine = current_line;
            release_roots(mark , floor);
            hold_result(result);
        }
    }

    //함수 안에서 발생한 문법 오류를 Run()/ExecuteLine()까지 전달
    sealed class GrammarErrorException : JyunoException
    {
        public GrammarErrorException(GrammarError error) : base(error.ToString())
        {
            Error = error;
        }
        public readonly GrammarError Error;
    }

    //스크립트를 한번 훑어서 if/while/repeat/for/func 블록의 짝을 미리 계산 (중첩된 블록과 break를 정확히 처리하기 위함)
    internal sealed class BlockMap
    {
        //if → else(없다면 end), else → end, while/repeat/for → end, end → 여는 키워드, break → 반복문의 end, func ↔ endfunc, struct ↔ endstruct, ttl ↔ endttl
        //try → catch, catch → tried, tried → try
        public readonly int[] Pair;
        //블록 구조가 잘못된 줄의 오류 메시지
        public readonly string?[] Errors;
        //각 줄이 속한 가장 안쪽 func/struct 줄 (함수 밖이라면 -1)
        public readonly int[] Owner;
        //param 줄이 함수의 몇번째 파라미터인지
        public readonly int[] ParamIndex;
        //param 줄이 함수 호출 한번에 최대 한번만 실행되는지 (반복문 안이 아니고, 함수에 goto가 없음)
        public readonly bool[] ParamOnce;
        //struct 줄: 그 구조체 안에(구조체 함수 안 포함) 다른 struct가 있는지
        public readonly bool[] HasInnerStruct;
        //각 줄이 속한 가장 안쪽 try 블록의 try 줄 (try 본문 또는 catch 본문, 같은 함수 안의 try만, 없다면 -1, 1.7.0부터)
        //try/catch/tried 줄 자신은 바깥 블록에 속함 (Region[try 줄]이 바깥 try)
        public readonly int[] Region;
        //Region의 try 블록 중 catch 본문(catch와 tried 사이)에 있는지
        public readonly bool[] InCatch;
        public int Count => Pair.Length;

        //goto로 from 줄에서 to 줄로 이동할수 있는지: try/catch 본문 안쪽으로 들어가지 않아야 함 (같은 본문이거나 바깥 블록)
        public bool CanEnter(int from , int to)
        {
            if (to >= Count || Region[to] < 0)
                return true;
            int target = Region[to];
            bool target_catch = InCatch[to];
            for (int t = Region[from] , c = InCatch[from] ? 1 : 0 ; t >= 0 ; c = InCatch[t] ? 1 : 0 , t = Region[t])
            {
                if (t == target && (c == 1) == target_catch)
                    return true;
            }
            return false;
        }

        public BlockMap(List<CommandLine> scripts , ISet<int>? boundaries = null) : this(scripts.Select(o => o.tokens).ToArray() , boundaries) { }

        //boundaries: 블록이 넘어갈수 없는 줄 (runtime.load로 불러온 파일의 시작과 끝, 그 앞에서 닫히지 않은 블록은 오류, 1.8.0부터)
        public BlockMap(IReadOnlyList<Token[]> lines , ISet<int>? boundaries = null)
        {
            Pair = new int[lines.Count];
            Errors = new string?[lines.Count];
            Owner = new int[lines.Count];
            ParamIndex = new int[lines.Count];
            ParamOnce = new bool[lines.Count];
            HasInnerStruct = new bool[lines.Count];
            Region = new int[lines.Count];
            InCatch = new bool[lines.Count];
            HashSet<int> has_goto = new();
            Array.Fill(Pair , -1);
            Stack<int> opened = new();
            List<(int line, int loop)> breaks = new();
            Dictionary<int , int> param_counts = new();
            KeywordType? keyword_at(int line)
            {
                Token[] tokens = lines[line];
                return tokens.Length > 0 && tokens[0].type is TokenType.Keyword ? (KeywordType)tokens[0].value : null;
            }
            //func와 struct는 본문을 따로 실행하는 블록 (goto/break로 넘나들수 없고, param의 순서를 따로 셈)
            bool is_body(int line) => keyword_at(line) is KeywordType.Func or KeywordType.Struct;
            //닫히지 않은 블록 표시
            void unclosed(int line)
            {
                if (keyword_at(line) is KeywordType.Func)
                {
                    Errors[line] = "func 키워드는 endfunc 키워드로 종료 표시가 있어야 합니다.";
                    return;
                }
                if (keyword_at(line) is KeywordType.Struct)
                {
                    Errors[line] = "struct 키워드는 endstruct 키워드로 종료 표시가 있어야 합니다.";
                    return;
                }
                if (keyword_at(line) is KeywordType.Ttl)
                {
                    Errors[line] = "ttl 키워드는 endttl 키워드로 종료 표시가 있어야 합니다.";
                    return;
                }
                if (keyword_at(line) is KeywordType.Try)
                {
                    Errors[line] = "try 키워드는 tried 키워드로 종료 표시가 있어야 합니다.";
                    //catch가 있는 try라면 catch도 오류
                    if (Pair[line] >= 0)
                        Errors[Pair[line]] = Errors[line];
                    return;
                }
                Errors[line] = "모든 조건문(if, while 등) 키워드는 end 키워드로 종료 표시가 있어야 합니다.";
                //else가 있는 if라면 else도 오류
                if (Pair[line] >= 0)
                    Errors[Pair[line]] = Errors[line];
            }

            //가장 안쪽의 try 줄 (같은 함수 안, 없다면 -1)
            int innermost_try()
            {
                foreach (int o in opened)
                {
                    if (is_body(o))
                        break;
                    if (keyword_at(o) is KeywordType.Try)
                        return o;
                }
                return -1;
            }
            //키워드 다음에 아무것도 없어야 하는 줄
            void bare(int line , string keyword)
            {
                if (lines[line].Length > 1 && Errors[line] is null)
                    Errors[line] = $"{keyword} 다음에는 아무것도 올수 없습니다.";
            }

            for (int line = 0 ; line < lines.Count ; line++)
            {
                if (boundaries is not null && opened.Count > 0 && boundaries.Contains(line))
                {
                    foreach (int o in opened)
                        unclosed(o);
                    opened.Clear();
                }
                Owner[line] = opened.FirstOrDefault(is_body , -1);
                Region[line] = innermost_try();
                //catch를 지난 try라면 catch 본문
                InCatch[line] = Region[line] >= 0 && Pair[Region[line]] >= 0;
                KeywordType? keyword = keyword_at(line);
                if (keyword is null)
                    continue;
                //catch/tried 줄은 try 줄처럼 바깥 블록에 속함 (goto로 이 줄에 오면 try 블록이 끝남)
                if (keyword is KeywordType.Catch or KeywordType.Tried && Region[line] >= 0)
                {
                    int try_line = Region[line];
                    Region[line] = Region[try_line];
                    InCatch[line] = InCatch[try_line];
                }
                if (keyword is KeywordType.Func or KeywordType.Struct or KeywordType.Ttl or KeywordType.Try || Grammar.Conditionals.Contains(keyword.Value))
                {
                    if (keyword is KeywordType.Try)
                        bare(line , "try");
                    if (keyword is KeywordType.Struct)
                    {
                        foreach (int o in opened)
                        {
                            if (keyword_at(o) is KeywordType.Struct)
                                HasInnerStruct[o] = true;
                        }
                    }
                    opened.Push(line);
                    continue;
                }
                switch (keyword)
                {
                    case KeywordType.Else:
                        //가장 안쪽 블록이 아직 else가 없는 if여야 함
                        if (opened.TryPeek(out int owner) && keyword_at(owner) is KeywordType.If && Pair[owner] < 0)
                            Pair[owner] = line;
                        else
                            Errors[line] = "else는 if와 end 사이에 한번만 쓸수 있습니다.";
                        break;
                    case KeywordType.End:
                        //func/struct는 end가 아닌 endfunc/endstruct로 닫아야 함
                        if (!opened.TryPeek(out int opener) || is_body(opener))
                        {
                            Errors[line] = "end와 짝이 되는 if, while, repeat, for 키워드가 없습니다.";
                            break;
                        }
                        //ttl은 endttl로 닫아야 함
                        if (keyword_at(opener) is KeywordType.Ttl)
                        {
                            Errors[line] = "end와 짝이 되는 if, while, repeat, for 키워드가 없습니다. (ttl은 endttl로 닫아야 합니다)";
                            break;
                        }
                        //try는 tried로 닫아야 함
                        if (keyword_at(opener) is KeywordType.Try)
                        {
                            Errors[line] = "end와 짝이 되는 if, while, repeat, for 키워드가 없습니다. (try는 tried로 닫아야 합니다)";
                            break;
                        }
                        opened.Pop();
                        //else가 있는 if라면 else가 end를 가리킴
                        if (Pair[opener] >= 0)
                            Pair[Pair[opener]] = line;
                        else
                            Pair[opener] = line;
                        Pair[line] = opener;
                        break;
                    case KeywordType.EndFunc:
                    case KeywordType.EndStruct:
                        bool is_func = keyword is KeywordType.EndFunc;
                        int func = Owner[line];
                        if (func < 0 || (keyword_at(func) is KeywordType.Func) != is_func)
                        {
                            Errors[line] = is_func ? "endfunc와 짝이 되는 func 키워드가 없습니다." : "endstruct와 짝이 되는 struct 키워드가 없습니다.";
                            break;
                        }
                        //함수 안에서 닫히지 않은 블록
                        while (opened.Peek() != func)
                            unclosed(opened.Pop());
                        opened.Pop();
                        Pair[func] = line;
                        Pair[line] = func;
                        break;
                    case KeywordType.EndTtl:
                        //가장 안쪽의 ttl (함수 밖의 ttl은 제외)
                        int ttl_line = -1;
                        foreach (int o in opened)
                        {
                            if (is_body(o))
                                break;
                            if (keyword_at(o) is KeywordType.Ttl)
                            {
                                ttl_line = o;
                                break;
                            }
                        }
                        if (ttl_line < 0)
                        {
                            Errors[line] = "endttl과 짝이 되는 ttl 키워드가 없습니다.";
                            break;
                        }
                        //ttl 안에서 닫히지 않은 블록
                        while (opened.Peek() != ttl_line)
                            unclosed(opened.Pop());
                        opened.Pop();
                        Pair[ttl_line] = line;
                        Pair[line] = ttl_line;
                        break;
                    case KeywordType.Catch:
                    {
                        //가장 안쪽 블록이 아직 catch가 없는 try여야 함
                        if (opened.TryPeek(out int try_line) && keyword_at(try_line) is KeywordType.Try && Pair[try_line] < 0)
                        {
                            Pair[try_line] = line;
                            Token[] tokens = lines[line];
                            if (tokens.Length > 2 || (tokens.Length is 2 && tokens[1].type is not TokenType.Name))
                                Errors[line] = "catch 다음에는 오류를 받을 변수 이름 하나만 올수 있습니다.";
                        }
                        else
                            Errors[line] = "catch는 try와 tried 사이에 한번만 쓸수 있습니다.";
                        break;
                    }
                    case KeywordType.Tried:
                    {
                        int try_line = innermost_try();
                        if (try_line < 0)
                        {
                            Errors[line] = "tried와 짝이 되는 try 키워드가 없습니다.";
                            break;
                        }
                        //try 안에서 닫히지 않은 블록
                        while (opened.Peek() != try_line)
                            unclosed(opened.Pop());
                        opened.Pop();
                        bare(line , "tried");
                        if (Pair[try_line] < 0)
                        {
                            //catch가 없는 try (오류를 처리할 곳이 없음)
                            Errors[try_line] = Errors[line] = "try와 tried 사이에는 catch가 있어야 합니다.";
                            Pair[line] = try_line;
                            break;
                        }
                        Pair[Pair[try_line]] = line;
                        Pair[line] = try_line;
                        break;
                    }
                    case KeywordType.Throw:
                        //값 없는 throw: 처리중인 오류를 다시 던지므로 catch 본문 안에서만 (같은 함수 안)
                        if (lines[line].Length is 1)
                        {
                            bool in_catch = false;
                            foreach (int o in opened)
                            {
                                if (is_body(o))
                                    break;
                                if (keyword_at(o) is KeywordType.Try && Pair[o] >= 0)
                                {
                                    in_catch = true;
                                    break;
                                }
                            }
                            if (!in_catch)
                                Errors[line] = "값 없는 throw는 catch와 tried 사이에서만 쓸수 있습니다. (처리중인 오류를 다시 던짐)";
                        }
                        break;
                    case KeywordType.Break:
                        //가장 안쪽 반복문 (함수 밖의 반복문은 제외, 반복문의 end는 아직 모르므로 나중에 연결)
                        int loop = -1;
                        foreach (int o in opened)
                        {
                            KeywordType? kind = keyword_at(o);
                            if (kind is KeywordType.Func or KeywordType.Struct)
                                break;
                            //if, ttl, try는 반복문이 아니므로 건너뜀 (break로 ttl/try를 빠져나갈수 있음)
                            if (kind is not (KeywordType.If or KeywordType.Ttl or KeywordType.Try))
                            {
                                loop = o;
                                break;
                            }
                        }
                        if (loop < 0)
                            Errors[line] = "break는 반복문(while, repeat, for) 안에서만 쓸수 있습니다.";
                        else
                            breaks.Add((line , loop));
                        break;
                    case KeywordType.Param:
                        //함수의 몇번째 param인지 기록
                        if (Owner[line] < 0)
                        {
                            Errors[line] = "param은 func와 endfunc(또는 struct와 endstruct) 사이에서만 쓸수 있습니다.";
                            break;
                        }
                        param_counts.TryGetValue(Owner[line] , out int index);
                        ParamIndex[line] = index;
                        param_counts[Owner[line]] = index + 1;
                        ParamOnce[line] = true;
                        foreach (int o in opened)
                        {
                            KeywordType? kind = keyword_at(o);
                            if (kind is KeywordType.Func or KeywordType.Struct)
                                break;
                            //ttl과 try는 다시 실행하지 않으므로 if와 같음
                            if (kind is not (KeywordType.If or KeywordType.Ttl or KeywordType.Try))
                                ParamOnce[line] = false;
                        }
                        break;
                    case KeywordType.Goto:
                        has_goto.Add(Owner[line]);
                        break;
                }
            }
            for (int line = 0 ; line < lines.Count ; line++)
            {
                if (ParamOnce[line] && has_goto.Contains(Owner[line]))
                    ParamOnce[line] = false;
            }
            //end/endfunc로 닫히지 않은 블록
            foreach (int line in opened)
                unclosed(line);
            foreach (var (line , loop) in breaks)
            {
                if (Errors[loop] is null)
                    Pair[line] = Pair[loop];
                else
                    Errors[line] = Errors[loop];
            }
        }
    }

    public void Dispose()
    {
        runtime.RemoveInterpreter(this);
    }
}

public class CommandLine
{
    public CommandLine(string str)
    {
        script = str;
    }
    public string script;
    public Token[] tokens {
        get => tok ?? Parse();
    }

    private Token[] Parse()
    {
        return tok = Parser.Tokenizer(script).ToArray();
    }
    private Token[]? tok = null;
    //처음 실행할때 컴파일한 결과
    internal Interpreter.CompiledLine? compiled = null;
}
