using System.ComponentModel;
using Jyuno.Execution;
using Jyuno.Semantics;

namespace Jyuno.Aot;

/// <summary>
/// AOT(Native C#)로 만든 코드가 실행할 때 쓰는 프로그램 하나의 상태.
/// 실행 문맥(출력, 취소, ttl, 스레드, 호출 깊이)은 Interpret, JIT와 같은 <see cref="ExecContext"/>를 씁니다.
/// 직접 쓸 일은 없습니다. 만든 코드의 <c>Run(runtime)</c>을 부르세요.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class NativeProgram
{
    readonly ScriptProgram program;
    readonly UnitInfo[] units;

    /// <param name="files">파일 이름 (0번이 처음 파일, 오류 메시지에 씀)</param>
    public NativeProgram(Runtime runtime , string?[] files)
    {
        if (runtime is null)
            throw new ArgumentNullException(nameof(runtime));
        program = new ScriptProgram(runtime , ExecutionMode.Interpret , native: true);
        units = files.Select(f => new UnitInfo { File = f }).ToArray();
    }

    /// <summary><see cref="ExecContext.Of"/>에 넘기는 값</summary>
    public object Key => program;

    public Runtime Runtime => program.Runtime;

    /// <summary>파일 (실행 위치를 <see cref="ExecContext.Unit"/>에 넣을 때)</summary>
    public UnitInfo[] Units => units;

    /// <summary>처음 파일을 실행 (<see cref="Script.Run"/>과 같음: 남은 스레드 정리, 오류 위치)</summary>
    public object? Run(Func<object?> main , CancellationToken token = default)
    {
        var ctx = program.Context;
        ctx.Begin(token);
        return Script.Finish(ctx , () => Script.Execute(program , ctx , () => {
            ctx.Executed.Add(units[0]);
            ctx.Unit = units[0];
            return main();
        }));
    }

    /// <summary>import: 파일을 한번만 실행 (여러 스레드가 함께 import하면 한쪽이 다 실행할 때까지 기다림)</summary>
    public void Import(int unit , Func<object?> run)
    {
        var ctx = ExecContext.Of(program);
        var gate = ctx.EnterLock(program.ImportLock);
        try
        {
            if (!ctx.Executed.Add(units[unit]))
                return;
            int line = ctx.Line;
            var saved = ctx.Unit;
            ctx.Unit = units[unit];
            run();
            ctx.Line = line;
            ctx.Unit = saved;
        }
        finally
        {
            ctx.ExitLock(gate);
        }
    }

    Interpret.Interpreter? interpreter;

    /// <summary>
    /// 경로를 실행 중에 정하는 import: 그 파일은 실행할 때 컴파일해서 Interpret 방식으로 실행 (플러그인).
    /// 상대 경로는 런타임의 <see cref="Runtime.ImportBase"/>(없으면 현재 디렉토리)를 기준으로 찾습니다.
    /// </summary>
    public void ImportPath(string path , int importer)
    {
        var ctx = ExecContext.Of(program);
        Interpret.Interpreter run;
        lock (program.CompileLock)
        {
            if (interpreter is null)
            {
                program.EnsurePrelude();
                interpreter = new Interpret.Interpreter(program , program.Context);
                program.Backend = interpreter;
            }
            run = interpreter;
        }
        var unit = program.ImportAtRunTime(path , runtimeImporter(importer));
        run.RunImport(ctx , unit);
    }

    // 실행 중 import의 기준: AOT로 만든 코드에는 원래 파일의 위치가 없으므로 런타임의 ImportBase
    readonly Dictionary<int , UnitInfo> importers = new();
    UnitInfo runtimeImporter(int unit)
    {
        lock (importers)
        {
            if (!importers.TryGetValue(unit , out var u))
                importers[unit] = u = new UnitInfo { File = null };
            return u;
        }
    }

    // ---------- 호스트가 넣은 이름 ----------

    Symbol? find(string fullName)
    {
        Symbol? current = Runtime.Root;
        foreach (var part in fullName.Split(new[] { '.' } , StringSplitOptions.RemoveEmptyEntries))
        {
            if (current is not NamespaceSymbol ns || !ns.Members.TryGetValue(part , out current))
                return null;
        }
        return current;
    }

    static JyunoException missing(string fullName , string what) =>
        new($"AOT로 만든 코드가 쓰는 {what} '{fullName}'이(가) 런타임에 없거나 타입이 다릅니다. 코드를 만들 때와 같은 런타임 설정으로 실행하세요.");

    /// <summary>호스트가 <see cref="Runtime.AddFunction"/>, <see cref="Runtime.AddVariadicFunction"/>으로 넣은 함수</summary>
    /// <param name="parameters">고른 오버로드의 매개변수 타입 (실행 문맥 제외)</param>
    public TDelegate Host<TDelegate>(string fullName , params Type[] parameters) where TDelegate : Delegate
    {
        var o = overload(fullName , parameters);
        if (o?.Target is not Delegate target)
            throw missing(fullName , "호스트 함수");
        if (target is TDelegate same)
            return same;
        try
        {
            return (TDelegate)Delegate.CreateDelegate(typeof(TDelegate) , target.Target , target.Method);
        }
        catch (ArgumentException)
        {
            throw missing(fullName , "호스트 함수");
        }
    }

    /// <summary>호스트가 <see cref="Runtime.AddType"/>으로 넣은 클래스의 메서드 (만든 코드가 이름으로 부를수 없을 때)</summary>
    public TDelegate HostMethod<TDelegate>(string fullName , params Type[] parameters) where TDelegate : Delegate
    {
        var o = overload(fullName , parameters);
        if (o is null || o.Target is not null)
            throw missing(fullName , "호스트 함수");
        try
        {
            return (TDelegate)o.Method.CreateDelegate(typeof(TDelegate));
        }
        catch (ArgumentException)
        {
            throw missing(fullName , "호스트 함수");
        }
    }

    LibraryOverload? overload(string fullName , Type[] parameters)
    {
        if (find(fullName) is not LibraryFunctionSymbol f)
            return null;
        foreach (var o in f.Overloads)
        {
            var ps = o.Variadic ? new[] { typeof(object?[]) } : o.Parameters.Select(p => p.ParameterType).ToArray();
            if (ps.SequenceEqual(parameters))
                return o;
        }
        return null;
    }

    /// <summary>호스트가 <see cref="Runtime.AddProperty{T}"/>로 넣은 값을 읽는 함수</summary>
    public Func<T> Getter<T>(string fullName) =>
        find(fullName) is PropertySymbol { Getter: Func<T> getter } ? getter : throw missing(fullName , "값");

    /// <summary>호스트가 <see cref="Runtime.AddProperty{T}"/>로 넣은 값을 쓰는 함수</summary>
    public Action<T> Setter<T>(string fullName) =>
        find(fullName) is PropertySymbol { Setter: Action<T> setter } ? setter : throw missing(fullName , "값");

    /// <summary>호스트가 <see cref="Runtime.AddConstant{T}"/>로 넣은 상수 (코드에 값을 쓸수 없는 타입)</summary>
    public T Constant<T>(string fullName) =>
        find(fullName) is PropertySymbol { IsConstant: true , Constant: var value } && (value is T || value is null && default(T) is null)
            ? (T)value!
            : throw missing(fullName , "상수");
}
