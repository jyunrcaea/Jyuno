using System.Diagnostics.CodeAnalysis;
using System.ComponentModel;
using System.Reflection;
using Jyuno.Execution;
using Jyuno.Semantics;

namespace Jyuno.Aot;

/// <summary>
/// AOT(Native C#)로 만든 코드가 실행할 때 쓰는 프로그램 하나의 상태.
/// 실행 문맥(출력, 취소, ttl, 스레드, 호출 깊이)은 Interpret, JIT와 같은 <see cref="ExecContext"/>를 씁니다.
/// 직접 쓸 일은 없습니다. 만든 코드의 <c>Run(runtime)</c>을 부르세요.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[Experimental("JYUNO002")]
public sealed class NativeProgram
{
    readonly ScriptProgram program;
    readonly UnitInfo[] units;

    /// <param name="files">파일 이름 (0번이 처음 파일, 오류 메시지에 씀)</param>
    /// <param name="bases">파일마다 실행 위치가 시작하는 값 (<see cref="UnitInfo.Base"/>)</param>
    public NativeProgram(Runtime runtime , string?[] files , int[] bases)
    {
        if (runtime is null)
            throw new ArgumentNullException(nameof(runtime));
        program = ScriptProgram.ForNativeCode(runtime);
        units = files.Select((f , i) => new UnitInfo { File = f , Base = bases[i] }).ToArray();
        program.SetPositions(units);
    }

    /// <summary><see cref="ExecContext.Of"/>에 넘기는 값</summary>
    public object Key => program.Context;

    /// <summary>스레드를 만들지 않는 프로그램의 실행 문맥 (하나뿐)</summary>
    public ExecContext Context => program.Context;

    public Runtime Runtime => program.Runtime;

    /// <summary>마지막 실행이 만든 문자열, 배열, 컬렉션, 객체의 어림 크기 합계 (바이트, <see cref="Jyuno.Runtime.MemoryLimit"/>이 꺼져 있으면 0)</summary>
    public long MemoryUsed => program.Context.MemoryUsed;

    /// <summary>처음 파일을 실행 (<see cref="Script.Run"/>과 같음: 남은 스레드 정리, 오류 위치)</summary>
    public object? Run(Func<object?> main , CancellationToken token = default)
    {
        var ctx = program.Context;
        return Script.Start(ctx , token , fresh: true , () => {
            ctx.Executed.Add(units[0]);
            ctx.Position = units[0].Base;
            return main();
        });
    }

    /// <summary>import: 파일을 한번만 실행 (여러 스레드가 함께 import하면 한쪽이 다 실행할 때까지 기다림)</summary>
    public void Import(int unit , Func<object?> run)
    {
        var ctx = ExecContext.Of(program.Context);
        var gate = ctx.EnterLock(ctx.Main.ImportLock);
        try
        {
            if (!ctx.Executed.Add(units[unit]))
                return;
            int position = ctx.Position;
            ctx.Position = units[unit].Base;
            run();
            ctx.Position = position;
        }
        finally
        {
            ctx.ExitLock(gate);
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
    /// <remarks>라이브러리 클래스의 정적 필드/프로퍼티는 T를 아는 여기서 바로 만듦 (실행 중 제네릭 생성이 없어서 NativeAOT에서도 됨)</remarks>
    public Func<T> Getter<T>(string fullName) => find(fullName) switch {
        PropertySymbol { Member: FieldInfo f } when f.FieldType == typeof(T) => () => (T)f.GetValue(null)!,
        PropertySymbol { Member: PropertyInfo { GetMethod: { } get } p } when p.PropertyType == typeof(T) => (Func<T>)get.CreateDelegate(typeof(Func<T>)),
        PropertySymbol { Member: null , GivenGetter: Func<T> getter } => getter,
        _ => throw missing(fullName , "값"),
    };

    /// <summary>호스트가 <see cref="Runtime.AddProperty{T}"/>로 넣은 값을 쓰는 함수</summary>
    public Action<T> Setter<T>(string fullName) => find(fullName) switch {
        PropertySymbol { Member: FieldInfo { IsLiteral: false , IsInitOnly: false } f } when f.FieldType == typeof(T) => v => f.SetValue(null , v),
        PropertySymbol { Member: PropertyInfo { SetMethod: { IsPublic: true } set } p } when p.PropertyType == typeof(T) => (Action<T>)set.CreateDelegate(typeof(Action<T>)),
        PropertySymbol { Member: null , GivenSetter: Action<T> setter } => setter,
        _ => throw missing(fullName , "값"),
    };

    /// <summary>호스트가 <see cref="Runtime.AddConstant{T}"/>로 넣은 상수 (코드에 값을 쓸수 없는 타입)</summary>
    public T Constant<T>(string fullName) =>
        find(fullName) is PropertySymbol { IsConstant: true , Constant: var value } && (value is T || value is null && default(T) is null)
            ? (T)value!
            : throw missing(fullName , "상수");
}
