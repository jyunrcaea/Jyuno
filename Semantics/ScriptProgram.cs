using Jyuno.Execution;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

/// <summary>
/// 컴파일한 스크립트 하나 (처음 파일과 import한 파일, REPL의 조각 모두).
/// 런타임의 네임스페이스를 복사해서 쓰므로 스크립트가 선언한 이름은 다른 스크립트에 보이지 않습니다.
/// </summary>
sealed class ScriptProgram
{
    /// <summary>컴파일하는 프로그램 (기본 함수를 선언함)</summary>
    public ScriptProgram(Runtime runtime , ExecutionMode mode) : this(runtime , mode , runtimeOnly: true)
    {
        declarePrelude();
    }

    /// <summary>
    /// AOT로 만든 코드를 실행하는 프로그램: 컴파일하지 않으므로 기본 함수도 검사기도 만들지 않음.
    /// 이 생성자는 컴파일러(파서, 검사기, Finalizer, constexpr 계산의 Interpret)를 부르는 코드가 없어서
    /// NativeAOT 실행 파일에서 컴파일러가 트리밍됨
    /// </summary>
    public static ScriptProgram ForNativeCode(Runtime runtime) => new(runtime , ExecutionMode.Interpret , runtimeOnly: true);

    ScriptProgram(Runtime runtime , ExecutionMode mode , bool runtimeOnly)
    {
        Runtime = runtime;
        Mode = mode;
        Conversion = runtime.Conversion;
        TrackMemory = runtime.MemoryLimit > 0;
        Root = runtime.Root.Clone(null);
        Context = NewContext();
        HasThreads = Root.Members.TryGetValue("Jyuno" , out var jyuno) && jyuno is NamespaceSymbol ns && (ns.Members.ContainsKey("Thread") || ns.Members.ContainsKey("Threading"));
    }

    /// <summary>새 인스턴스의 메인 문맥</summary>
    public ExecContext NewContext() => new(Runtime) { Program = this , Mode = Mode };

    public readonly Runtime Runtime;
    public readonly ExecutionMode Mode;
    /// <summary>암묵적 형변환 규칙 (런타임의 것, AOT와 Native JS는 만드는 설정의 것)</summary>
    public ConversionMode Conversion;
    /// <summary>값을 만드는 식마다 크기를 셈 (컴파일할 때 <see cref="Runtime.MemoryLimit"/>이 켜져 있었음)</summary>
    public bool TrackMemory;
    /// <summary>상수 계산이 모두 올발라야 함 (AOT): 다른 방식처럼 실행할 때의 오류로 미루지 않고 컴파일 오류</summary>
    public bool ValidConstantsOnly;
    /// <summary>대화형 (조각마다 컴파일해서 앞 조각의 변수를 뒤 조각이 봄)</summary>
    public bool Interactive;
    public readonly NamespaceSymbol Root;
    /// <summary>처음 인스턴스의 메인 문맥 (<see cref="Script.CreateInstance"/>는 새 문맥을 만듦)</summary>
    public readonly ExecContext Context;
    /// <summary>스크립트가 스레드를 만들수 있음 (스레드 라이브러리를 넣음). 아니면 인스턴스의 실행 문맥은 언제나 메인 문맥 하나</summary>
    public readonly bool HasThreads;
    // 검사기는 처음 컴파일할 때 만듦 (AOT로 만든 코드를 실행할 때는 만들지 않음)
    Checker? checkerInstance;
    Checker checker => checkerInstance ??= new Checker(this);

    public readonly List<Diagnostic> Errors = new();
    /// <summary>성공한 컴파일(실행 중 import와 호스트가 만든 인스턴스 포함)의 경고</summary>
    public readonly List<Diagnostic> Warnings = new();
    public readonly List<UnitInfo> PendingUnits = new();
    public readonly List<FunctionInstance> PendingInstances = new();
    /// <summary>타입과 변환은 채웠지만 상수 부분을 아직 미리 계산하지 않은 함수</summary>
    public readonly HashSet<FunctionInstance> PendingFolds = new();
    public readonly List<FunctionInstance> Instances = new();
    public readonly List<FunctionSymbol> Functions = new();
    /// <summary>스크립트가 선언한 연산자 오버로드: 연산자("+", 단항은 "-x") → 함수</summary>
    public readonly Dictionary<string , List<FunctionSymbol>> Operators = new();
    /// <summary>스크립트가 선언한 클래스, 구조체, 인터페이스</summary>
    public readonly List<TypeSymbol> Types = new();
    public readonly List<VariableSymbol> Globals = new();
    public readonly List<VariableSymbol> Consts = new();
    /// <summary>타입을 모르는 채로 이름만 써서 읽은 변수 (나중에 함수 타입이 되면 오류)</summary>
    public readonly List<(BExpr read, UnitInfo unit)> PlainReads = new();
    public bool DeclaringPrelude;

    /// <summary>import한 파일 (전체 경로 → 파일)</summary>
    readonly Dictionary<string , UnitInfo> files = new(StringComparer.Ordinal);
    readonly List<string> importing = new();

    /// <summary>실행 엔진 (Interpret 또는 JIT)</summary>
    public Backend Backend = null!;
    /// <summary>constexpr 미리 계산에 쓰는 Interpret 엔진 (실행 엔진과 따로)</summary>
    public Interpret.Interpreter? FoldInterpreter;
    /// <summary>한번 컴파일하는 동안 미리 계산에 더 쓸수 있는 단계 (계산이 많은 코드의 컴파일이 끝나지 않는 것을 막음)</summary>
    public long FoldBudget;
    /// <summary>한번 컴파일하는 동안 미리 계산에 쓴 시간 (Stopwatch의 눈금)</summary>
    public long FoldTime;
    /// <summary>constexpr 매개변수와 enum의 값을 계산하는 동안: 아직 검사하지 않은 상수 (아래에 선언한 const)를 만나면 검사하게 함</summary>
    public Action<VariableSymbol>? BindConst;

    /// <summary>아직 마무리하지 않은 함수 인스턴스를 지금 마무리 (컴파일 중에 미리 계산할 때)</summary>
    public void EnsureFinalized(FunctionInstance inst)
    {
        // 여러 스레드가 처음 부르는 함수를 함께 컴파일할수 있음
        lock (CompileLock)
        {
            if (PendingInstances.Remove(inst))
                Finalizer.FinalizeInstance(this , inst);
            else if (PendingFolds.Remove(inst))
                Finalizer.FoldInstance(this , inst);
        }
    }

    /// <summary>검사와 마무리 (처음 부를 때, 실행 중 import, 호스트가 달라고 한 함수)는 한 스레드씩</summary>
    public readonly object CompileLock = new();

    int slots;

    /// <summary>전역 변수의 자리 (<see cref="ExecContext.Global"/>). 처음 쓸 때 정하고 다시 쓰지 않음 (REPL에서 되돌린 조각의 변수와 섞이지 않게)</summary>
    public int SlotOf(VariableSymbol v)
    {
        lock (v)
            return v.Slot >= 0 ? v.Slot : v.Slot = Interlocked.Increment(ref slots) - 1;
    }

    // ---------- 컴파일 ----------

    bool preludeDeclared;

    /// <summary>AOT로 만든 코드가 실행 중에 파일을 import할 때 (그때 처음 컴파일하므로 기본 함수가 필요)</summary>
    public void EnsurePrelude()
    {
        lock (CompileLock)
            if (!preludeDeclared)
                declarePrelude();
    }

    void declarePrelude()
    {
        preludeDeclared = true;
        const string prelude = """
            namespace Jyuno {
                constexpr auto Add { x, y => return x + y }
                constexpr auto Sub { x, y => return x - y }
            }
            """;
        DeclaringPrelude = true;
        var unit = parse(prelude , "(Jyuno)");
        checker.CheckUnit(unit);
        DeclaringPrelude = false;
        if (Errors.Count > 0)
            throw new InvalidOperationException("기본 함수를 컴파일할수 없습니다: " + Errors[0]);
    }

    UnitInfo parse(string source , string? file , UnitInfo? previous = null)
    {
        DeclaredTypes types = null!;
        var syntax = Parser.Parse(source , file , Errors , Runtime.Registry.Names.Where(n => !n.Value.IsGenericTypeDefinition).Select(n => n.Key) , declared => {
            types = declared;
            if (previous is not null)
            {
                declared.Import(previous.Types);
                declared.Imported.UnionWith(previous.Types.Imported);
                declared.Usings.UnionWith(previous.Types.Usings);
            }
            addImportedTypes(declared , file);
        });
        var unit = new UnitInfo { File = file , Syntax = syntax , Previous = previous , Types = types };
        AddPositions(unit , source.Count(c => c is '\n' or '\r') + 2);
        return unit;
    }

    // ---------- import한 타입의 이름 (구문 분석이 타입 이름을 알아야 해서 import 줄을 검사하기 전에 미리 읽음) ----------

    /// <summary>이번 컴파일에서 미리 읽은 파일 (전체 경로 → 내용이나 오류). import 줄에서도 이것을 써서 호스트의 불러오기 함수를 한번만 부름</summary>
    readonly Dictionary<string , (string? source, JyunoException? error)> loaded = new();
    readonly Dictionary<string , DeclaredTypes> scanned = new();

    /// <summary>문자열 상수로 적은 import가 불러올 파일의 타입 이름을 더함 (읽을수 없으면 건너뜀: 오류는 import 줄에서)</summary>
    void addImportedTypes(DeclaredTypes types , string? file)
    {
        foreach (var written in types.Imports)
        {
            try
            {
                types.Import(typesOf(request(written , file)));
            }
            catch (JyunoException)
            {
            }
        }
    }

    DeclaredTypes typesOf(ImportRequest req)
    {
        if (files.TryGetValue(req.FullPath , out var done))
            return done.Types;
        if (scanned.TryGetValue(req.FullPath , out var types))
            return types;
        types = DeclaredTypes.Collect(Lexer.Tokenize(load(req) , req.FullPath , new List<Diagnostic>()));
        scanned[req.FullPath] = types;
        addImportedTypes(types , req.FullPath);
        return types;
    }

    /// <summary>import할 파일의 내용</summary>
    string load(ImportRequest req)
    {
        if (!loaded.TryGetValue(req.FullPath , out var read))
        {
            try
            {
                read = (Runtime.Import.Load(req), null);
            }
            catch (JyunoException e)
            {
                read = (null, e);
            }
            loaded[req.FullPath] = read;
        }
        return read.source ?? throw read.error!;
    }

    // ---------- 실행 위치 (파일 + 줄을 int 하나로) ----------

    readonly List<UnitInfo> positions = new();
    int nextPosition;

    /// <summary>파일에 위치의 범위를 줌 (줄 수만큼)</summary>
    public void AddPositions(UnitInfo unit , int lines)
    {
        lock (positions)
        {
            unit.Base = nextPosition;
            nextPosition += lines + 1;
            positions.Add(unit);
        }
    }

    /// <summary>AOT로 만든 코드: 만들 때 정한 위치를 그대로 씀</summary>
    public void SetPositions(IEnumerable<UnitInfo> units)
    {
        lock (positions)
            positions.AddRange(units.OrderBy(u => u.Base));
    }

    /// <summary>실행 위치의 파일과 줄 (오류가 났을 때만 부름)</summary>
    public (UnitInfo? unit, int line) Locate(int position)
    {
        lock (positions)
        {
            for (int i = positions.Count - 1 ; i >= 0 ; i--)
                if (positions[i].Base <= position)
                    return (positions[i], position - positions[i].Base);
        }
        return (null, position);
    }

    /// <summary>처음 파일 (또는 REPL 조각)을 검사하고 마무리. 오류가 있으면 <see cref="JyunoCompileException"/></summary>
    public UnitInfo CompileUnit(string source , string? file , bool interactive = false , UnitInfo? previous = null)
    {
        return compile(() => compileUnit(source , file , interactive , previous));
    }

    /// <summary>한번에 하나씩 컴파일하고, 끝나면 (잠금을 푼 뒤에) 새로 생긴 경고를 <see cref="Runtime.OnWarning"/>에 알림</summary>
    T compile<T>(Func<T> work)
    {
        T result;
        Diagnostic[] found;
        lock (CompileLock)
        {
            int before = Warnings.Count;
            FoldBudget = Interpret.Interpreter.FoldBudget;
            FoldTime = 0;
            result = work();
            found = Warnings.Skip(before).ToArray();
        }
        if (Runtime.OnWarning is Action<Diagnostic> report)
            foreach (var w in found)
                report(w);
        return result;
    }

    /// <summary>경고의 복사본 (<paramref name="from"/>번째부터)</summary>
    public IReadOnlyList<Diagnostic> WarningsFrom(int from)
    {
        lock (CompileLock)
            return Warnings.Skip(from).ToArray();
    }

    UnitInfo compileUnit(string source , string? file , bool interactive , UnitInfo? previous)
    {
        var snapshot = new Snapshot(this);
        int before = Errors.Count;
        try
        {
            var unit = parse(source , file , previous);
            if (Errors.Count == before)
            {
                if (file is not null)
                    importing.Add(Path.GetFullPath(file));
                try
                {
                    checker.CheckUnit(unit , interactive);
                }
                finally
                {
                    if (file is not null)
                        importing.RemoveAt(importing.Count - 1);
                }
                resolveGlobals(unit);
            }
            if (Errors.Count == before)
                Finalizer.Run(this , interactive ? unit : null);
            if (Errors.Count > before)
            {
                var errors = Errors.Skip(before).ToList();
                snapshot.Restore();
                throw new JyunoCompileException(errors);
            }
            if (file is not null)
                files[Path.GetFullPath(file)] = unit;
            // 이미 쓰고 있는 타입의 연산자를 나중에 선언했을수 있음 (REPL)
            foreach (var t in Types)
                if (t.Runtime is not null)
                    attach(t , t.Runtime);
            return unit;
        }
        catch (JyunoCompileException)
        {
            throw;
        }
        // 컴파일하다 스택이 모자람 (ExecContext.EnsureStack)
        catch (JyunoLimitException e)
        {
            var errors = Errors.Skip(before).ToList();
            snapshot.Restore();
            throw new JyunoCompileException(errors.Count > 0 ? errors : new() { new Diagnostic(file , new SourcePos(1 , 1) , e.Message , e.Code) });
        }
        catch
        {
            snapshot.Restore();
            throw;
        }
        finally
        {
            loaded.Clear();
            scanned.Clear();
        }
    }

    // 파일 단위 추론: 파일 끝까지 타입이 미정인 전역 변수는 기본 타입으로
    static void resolveGlobals(UnitInfo unit)
    {
        foreach (var g in unit.Globals)
            Unifier.Resolve(g.Type);
    }

    /// <summary>실패한 컴파일(REPL 조각, 실행 중 import)이 남긴 것을 되돌림</summary>
    sealed class Snapshot
    {
        readonly ScriptProgram p;
        readonly int instances, functions, globals, consts, plainReads, errors, warnings, types;
        readonly NamespaceSymbol root;
        /// <summary>그때까지 불러온 파일 (실패한 컴파일 중에 불러온 파일은 되돌릴 때 잊음)</summary>
        readonly HashSet<string> files;
        public Snapshot(ScriptProgram p)
        {
            this.p = p;
            files = new HashSet<string>(p.files.Keys , StringComparer.Ordinal);
            instances = p.Instances.Count;
            functions = p.Functions.Count;
            types = p.Types.Count;
            globals = p.Globals.Count;
            consts = p.Consts.Count;
            plainReads = p.PlainReads.Count;
            errors = p.Errors.Count;
            warnings = p.Warnings.Count;
            root = p.Root.Clone(null);
        }
        public void Restore()
        {
            foreach (var f in p.Functions)
                f.Instances.RemoveAll(i => i.Index >= instances);
            p.Instances.RemoveRange(instances , p.Instances.Count - instances);
            p.Functions.RemoveRange(functions , p.Functions.Count - functions);
            // 연산자 오버로드 (선언한 것과 제네릭 타입을 닫으며 등록한 것)
            var alive = new HashSet<FunctionSymbol>(p.Functions);
            foreach (var list in p.Operators.Values)
                list.RemoveAll(f => !alive.Contains(f));
            p.Types.RemoveRange(types , p.Types.Count - types);
            foreach (var t in p.Types)
            {
                t.Equality = alive.Contains(t.Equality?.Symbol!) ? t.Equality : null;
                t.Less = alive.Contains(t.Less?.Symbol!) ? t.Less : null;
            }
            p.Globals.RemoveRange(globals , p.Globals.Count - globals);
            p.Consts.RemoveRange(consts , p.Consts.Count - consts);
            p.PlainReads.RemoveRange(plainReads , p.PlainReads.Count - plainReads);
            p.PendingInstances.Clear();
            p.PendingFolds.Clear();
            p.PendingUnits.Clear();
            p.Errors.RemoveRange(errors , p.Errors.Count - errors);
            p.Warnings.RemoveRange(warnings , p.Warnings.Count - warnings);
            root.RestoreInto(p.Root);
            // 되돌린 컴파일이 불러온 파일: 그 함수와 전역 변수도 지웠으므로 다음 import는 처음부터 다시 검사
            foreach (var key in p.files.Keys.Where(k => !files.Contains(k)).ToList())
                p.files.Remove(key);
        }
    }

    // ---------- 클래스와 구조체의 실행 정보 ----------

    int selectors;
    Jit.ObjectTypes? objectTypes;

    /// <summary>타입의 실행 정보 (Interpret, JIT). 필드 타입이 정해진 뒤에 부름</summary>
    public Execution.ScriptClass RuntimeClass(TypeSymbol t)
    {
        lock (CompileLock)
        {
            if (t.Runtime is not null)
                return t.Runtime;
            var baseClass = t.Base is null ? null : RuntimeClass(t.Base);
            var interfaces = t.AllInterfaces.OrderBy(i => i.Index).Select(RuntimeClass).ToArray();
            var defaults = t.Fields.Select(f => {
                var ft = Unifier.Resolve(f.Type);
                if (ft is UserType { Symbol.IsStruct: true } st)
                {
                    // 구조체 필드의 처음 값은 필드가 모두 처음 값인 구조체 (생성자는 부르지 않음)
                    var sc = RuntimeClass(st.Symbol);
                    return (Func<object?>)sc.New;
                }
                return Execution.DefaultFactory.For(ft.Clr);
            }).ToArray();
            var rc = new Execution.ScriptClass(t.FullName , t.IsStruct ? 1 : t.IsInterface ? 2 : 0 , baseClass ,
                t.Fields.Select(f => f.Name).ToArray() , defaults , interfaces) { Symbol = t };
            rc.Shapes = () => t.Fields.Select(f => Library.TypeShape.From(Unifier.Resolve(f.Type) , RuntimeClass)).ToArray();
            if (!t.IsInterface)
            {
                rc.Table = new Delegate?[t.Slots.Count];
                rc.Resolver = slot => Backend.GetMethod(Implementation(t , slot));
                foreach (var (itf, map) in t.InterfaceSlots)
                    rc.InterfaceSlots[RuntimeClass(itf)] = map;
            }
            if (t.IsInterface)
            {
                rc.Selector = selectors;
                selectors += t.Slots.Count;
            }
            else if (Mode == ExecutionMode.Jit && Jit.ObjectTypes.Supported && (baseClass is null || baseClass.Layout is not null))
            {
                var layout = (objectTypes ??= new Jit.ObjectTypes()).Create(t , (Jit.ObjectLayout?)baseClass?.Layout);
                rc.SetLayout(layout , (Execution.ScriptObject)layout.Constructor.Invoke(new object[] { rc }));
            }
            attach(t , rc);
            t.Runtime = rc;
            return rc;
        }
    }

    /// <summary>라이브러리가 부를 연산자와 메서드를 실행 정보에 넣음 (처음 부를 때 컴파일)</summary>
    void attach(TypeSymbol t , Execution.ScriptClass rc)
    {
        rc.Own(
            t.Equality is null ? null : delayed<Func<Execution.ScriptObject , Execution.ScriptObject , bool>>(t.Equality) is var equal ? (a , b) => equal()(a , b) : null ,
            t.Less is null ? null : delayed<Func<Execution.ScriptObject , Execution.ScriptObject , bool>>(t.Less) is var less ? (a , b) => less()(a , b) : null ,
            t.Hash is null ? null : delayed<Func<Execution.ScriptObject , int>>(t.Hash) is var hash ? x => hash()(x) : null ,
            t.Text is null ? null : delayed<Func<Execution.ScriptObject , string?>>(t.Text) is var text ? x => text()(x) : null);
    }

    Func<D> delayed<D>(FunctionInstance inst) where D : Delegate
    {
        D? found = null;
        return () => {
            if (found is null)
            {
                EnsureFinalized(inst);
                found = (D)Backend.GetDelegate(inst , this);
            }
            return found;
        };
    }

    /// <summary>클래스의 가상 함수 자리에 들어가는 메서드 인스턴스</summary>
    public FunctionInstance Implementation(TypeSymbol t , int slot)
    {
        var inst = t.Slots[slot].Instances[0];
        EnsureFinalized(inst);
        return inst;
    }

    // ---------- import ----------

    /// <summary>경로가 컴파일할 때 정해지는 식이면 그 문자열</summary>
    public string? TryConstantString(BExpr path) => Finalizer.TryConstant(this , path) as string;

    ImportRequest request(string written , string? importer)
    {
        if (string.IsNullOrWhiteSpace(written))
            throw new JyunoException(JyunoErrorCode.ImportFailed , "import의 경로가 비었습니다.");
        string baseDir = importer is string f
            ? Path.GetDirectoryName(Path.GetFullPath(f)) ?? Directory.GetCurrentDirectory()
            : Runtime.ImportBase ?? Directory.GetCurrentDirectory();
        string full;
        try
        {
            full = Path.GetFullPath(Path.Combine(baseDir , written));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new JyunoException(JyunoErrorCode.ImportFailed , $"import의 경로 '{written}'이(가) 올바르지 않습니다.");
        }
        return new ImportRequest(full , importer is null ? null : Path.GetFullPath(importer) , written);
    }

    /// <summary>경로가 상수인 import: 컴파일할 때 불러와 검사 (실행은 그 줄에 왔을 때)</summary>
    public UnitInfo? ImportAtCompileTime(string written , UnitInfo importer , SourcePos pos)
    {
        var req = request(written , importer.File);
        if (files.TryGetValue(req.FullPath , out var done))
            return done;
        if (importing.Contains(req.FullPath))
            throw new JyunoException(JyunoErrorCode.ImportFailed , $"순환 import입니다: {string.Join(" → " , importing.Select(Path.GetFileName))} → {Path.GetFileName(req.FullPath)}");
        string source = load(req);
        int before = Errors.Count;
        var unit = parse(source , req.FullPath);
        if (Errors.Count > before)
            return null;
        importing.Add(req.FullPath);
        try
        {
            checker.CheckUnit(unit);
        }
        finally
        {
            importing.RemoveAt(importing.Count - 1);
        }
        resolveGlobals(unit);
        files[req.FullPath] = unit;
        return unit;
    }

    /// <summary>경로에 변수를 쓴 import: 실행 중에 불러와 컴파일 (한번 불러온 파일은 다시 쓰지 않음)</summary>
    public UnitInfo ImportAtRunTime(string written , UnitInfo importer)
    {
        return compile(() => importAtRunTime(written , importer));
    }

    UnitInfo importAtRunTime(string written , UnitInfo importer)
    {
        var req = request(written , importer.File);
        if (files.TryGetValue(req.FullPath , out var done))
            return done;
        if (importing.Contains(req.FullPath))
            throw new JyunoException(JyunoErrorCode.ImportFailed , $"순환 import입니다: {Path.GetFileName(req.FullPath)}");
        string source = load(req);
        return compileUnit(source , req.FullPath , interactive: false , previous: null);
    }

    /// <summary>호스트가 델리게이트 타입으로 달라고 한 함수의 인스턴스 (만들수 없으면 null)</summary>
    public FunctionInstance? InstantiateForHost(FunctionSymbol f , FuncType type)
    {
        return compile(() => instantiateForHost(f , type));
    }

    FunctionInstance? instantiateForHost(FunctionSymbol f , FuncType type)
    {
        var snapshot = new Snapshot(this);
        int before = Errors.Count;
        var inst = checker.Instantiate(f , type);
        if (Errors.Count == before)
            Finalizer.Run(this , null);
        if (Errors.Count > before || inst is null)
        {
            snapshot.Restore();
            return null;
        }
        return inst;
    }

    /// <summary>이 파일에서 이름으로 찾을수 있는 스크립트 함수 (메서드, 연산자, 기본 함수는 빼고)</summary>
    public IReadOnlyList<ScriptFunction> FunctionsOf(UnitInfo unit)
    {
        lock (CompileLock)
            return Functions.Where(f => f.Owner is null && f.Decl.Operator is null && !f.Namespace.Reserved && FindName(unit , f.FullName) == f)
                .Select(f => new ScriptFunction(f)).ToArray();
    }

    /// <summary>스크립트의 이름 (전역 변수 또는 함수, 점으로 이은 전체 이름도 됨)</summary>
    public Symbol? FindName(UnitInfo unit , string name)
    {
        if (unit.Root.TryGetValue(name , out var s))
            return s;
        var parts = name.Split('.');
        Symbol? current = Root;
        foreach (var part in parts)
        {
            if (current is not NamespaceSymbol ns || !ns.Members.TryGetValue(part , out current))
                return null;
        }
        return current;
    }
}

/// <summary>실행 엔진이 할 일</summary>
abstract class Backend
{
    /// <summary>파일의 최상위 코드를 실행 (top-level의 return 값)</summary>
    public abstract object? RunUnit(ExecContext ctx , UnitInfo unit);

    /// <summary>인스턴스의 함수 값 (한 인스턴스에서는 언제나 같은 델리게이트). 호스트가 부를수 있음</summary>
    public Delegate GetValue(FunctionInstance function , ExecContext ctx) => ctx.FunctionValue(function , home => GetDelegate(function , home));

    /// <summary>스크립트 함수를 델리게이트로</summary>
    /// <param name="home">부를 때 쓸 인스턴스 (<see cref="ExecContext.Of"/>에 넘기는 값)</param>
    public abstract Delegate GetDelegate(FunctionInstance function , object home);
    /// <summary>가상 함수 표에 넣는 델리게이트 (첫 매개변수로 실행 문맥을 받음). Interpret는 표를 쓰지 않음</summary>
    public abstract Delegate GetMethod(FunctionInstance function);
}
