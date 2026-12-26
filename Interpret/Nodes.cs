#nullable disable
using System.Reflection;
using Jyuno.Execution;
using Jyuno.Semantics;

namespace Jyuno.Interpret;

// Interpret 엔진의 실행 트리. 마무리된 트리(BExpr/BStmt)를 타입별 노드로 한번 바꿔 두고(클로저 컴파일),
// 실행할 때는 노드의 Eval/Exec만 부릅니다. IL을 만들지 않으므로(Emit 없음) AOT 환경에서도 돕니다.

/// <summary>함수 한번 호출의 지역 변수 (변수마다 Cell, 람다는 Cell을 붙잡음)</summary>
class Frame
{
    public readonly Cell[] Slots;
    public readonly ExecContext Ctx;
    static readonly Cell[] none = Array.Empty<Cell>();
    public Frame(int slots , ExecContext ctx)
    {
        Slots = slots == 0 ? none : new Cell[slots];
        Ctx = ctx;
    }
}

sealed class Frame<R> : Frame
{
    public R Ret;
    public Frame(int slots , ExecContext ctx) : base(slots , ctx) { }
}

abstract class Node
{
    /// <summary>값을 object로 (미리 계산과 호스트용)</summary>
    public abstract object Box(Frame f);
    /// <summary>값을 버리고 실행만</summary>
    public abstract void Run(Frame f);
}

abstract class Node<T> : Node
{
    public abstract T Eval(Frame f);
    public override object Box(Frame f) => Eval(f);
    public override void Run(Frame f) => Eval(f);
}

enum Flow : byte { Normal, Break, Continue, Return }

abstract class SNode
{
    public int Line;
    public abstract Flow Exec(Frame f);
}

abstract class CellMaker
{
    public abstract Cell New();
    public static CellMaker For(Type t) => (CellMaker)Activator.CreateInstance(typeof(CellMaker<>).MakeGenericType(t));
}

sealed class CellMaker<T> : CellMaker
{
    public override Cell New() => new Cell<T>();
}

/// <summary>컴파일한 함수 본문 (함수 인스턴스, 람다, 파일 최상위)</summary>
sealed class FunctionCode
{
    public string Name;
    public UnitInfo Unit;
    public int SlotCount;
    /// <summary>첫 매개변수의 자리 (앞에는 람다가 붙잡은 변수)</summary>
    public int FirstParam;
    public SNode Body;
    public int[] LocalSlots = Array.Empty<int>();
    public CellMaker[] LocalMakers = Array.Empty<CellMaker>();

    public void InitLocals(Frame f)
    {
        var slots = f.Slots;
        for (int i = 0 ; i < LocalSlots.Length ; i++)
            slots[LocalSlots[i]] = LocalMakers[i].New();
    }
}

/// <summary>스크립트 함수/람다를 .NET 델리게이트로 만든 것의 대상</summary>
abstract class Thunk : IScriptFunction
{
    public FunctionCode Code;
    /// <summary>만든 인스턴스 (부를 때는 그 인스턴스에서 지금 스레드의 문맥을 씀: <see cref="ExecContext.Of"/>)</summary>
    public object Home;
    protected ExecContext Ctx => ExecContext.Of(Home);
    public Cell[] Captured;
    /// <summary>받아서 복사할 구조체 매개변수 (<see cref="FunctionInstance.CopyParams"/>)</summary>
    public bool[] Copies;
    public string Name => Code.Name;

    protected void Prepare(Frame f)
    {
        if (Captured is not null)
            Array.Copy(Captured , f.Slots , Captured.Length);
        Code.InitLocals(f);
    }

    protected void Run(Frame f)
    {
        var ctx = f.Ctx;
        int line = ctx.Position;
        ctx.Enter();
        try
        {
            for (int i = 0 ; Copies is not null && i < Copies.Length ; i++)
                if (Copies[i] && f.Slots[Code.FirstParam + i] is Cell<ScriptObject> cell)
                    cell.Value = ScriptObject.CopyOf(cell.Value);
            Code.Body.Exec(f);
        }
        finally
        {
            ctx.Exit();
        }
        ctx.Position = line;
    }

    public abstract Delegate Make();
    public Thunk Clone() => (Thunk)MemberwiseClone();
}

// ================= 값 =================

sealed class Const<T> : Node<T>
{
    readonly T value;
    public Const(object value) => this.value = (T)value;
    public override T Eval(Frame f) => value;
}

/// <summary>
/// 실행 문맥을 받는 라이브러리 함수(Random.Next, Wait 등)의 함수 값: 부를 때 지금 스레드의 문맥을 넘김.
/// 함수 값을 만든 스레드가 아닌 스레드에서 불러도 그 스레드의 문맥(난수, ttl, yield)을 씀.
/// JIT로 컴파일한 스크립트 함수를 인스턴스의 함수 값으로 만들 때도 씀
/// </summary>
abstract class ContextBound
{
    /// <summary>문맥을 찾는 값 (<see cref="ExecContext.Of"/>)</summary>
    public object Home;
    /// <summary>스레드를 만들수 없는 프로그램이면 인스턴스의 문맥은 이것 하나뿐 (찾지 않음)</summary>
    protected ExecContext Only;
    /// <param name="restore">부르기 전의 호출 깊이와 실행 위치를 되돌림 (스크립트 함수)</param>
    public abstract Delegate Make(Delegate target , bool restore);

    /// <summary>문맥 말고도 받을수 있는 매개변수의 수</summary>
    public static int MaxParams => Arity.ContextFunc.Length - 1;

    public static Delegate Create(MethodInfo m , Type delegateType , object home)
    {
        var ps = m.GetParameters().Skip(1).Select(p => p.ParameterType).ToArray();
        var withCtx = ps.Prepend(typeof(ExecContext)).ToArray();
        var inner = m.ReturnType == typeof(void)
            ? DelegateTypes.Action(withCtx.Length).MakeGenericType(withCtx)
            : DelegateTypes.Func(withCtx.Length).MakeGenericType(withCtx.Append(m.ReturnType).ToArray());
        var d = Bind(m.CreateDelegate(inner) , ps , m.ReturnType , home , false);
        return d.GetType() == delegateType ? d : Delegate.CreateDelegate(delegateType , d.Target , d.Method);
    }

    /// <summary>첫 매개변수로 문맥을 받는 델리게이트 → 문맥을 스스로 찾는 델리게이트</summary>
    public static Delegate Bind(Delegate target , Type[] ps , Type result , object home , bool restore)
    {
        var wrapper = result != typeof(void) ? Arity.ContextFunc[ps.Length].MakeGenericType(ps.Append(result).ToArray())
            : ps.Length == 0 ? Arity.ContextAction[0] : Arity.ContextAction[ps.Length].MakeGenericType(ps);
        var bound = (ContextBound)Activator.CreateInstance(wrapper)!;
        bound.Home = home;
        if (home is ExecContext { Program: { HasThreads: false } } main)
            bound.Only = main;
        return bound.Make(target , restore);
    }
}

/// <summary>지금 실행 문맥 (스레드마다 다름)</summary>
sealed class CurrentContext : Node<ExecContext>
{
    public override ExecContext Eval(Frame f) => f.Ctx;
}

sealed class DefaultValue<T> : Node<T>
{
    public override T Eval(Frame f) => Values.Default<T>();
}

sealed class Local<T> : Node<T>
{
    readonly int slot;
    public Local(int slot) => this.slot = slot;
    public override T Eval(Frame f) => ((Cell<T>)f.Slots[slot]).Value;
}

sealed class Global<T> : Node<T>
{
    readonly int slot;
    public Global(int slot) => this.slot = slot;
    public override T Eval(Frame f) => f.Ctx.Global<T>(slot).Value;
}

sealed class PropertyGet<T> : Node<T>
{
    readonly Func<T> getter;
    public PropertyGet(Delegate getter) => this.getter = (Func<T>)getter;
    public override T Eval(Frame f)
    {
        try
        {
            return getter();
        }
        catch (Exception e)
        {
            throw Errors.WrapHost(e);
        }
    }
}

// ================= 연산자 =================

sealed class Binary<T, R> : Node<R>
{
    readonly Node<T> l, r;
    readonly Func<T , T , R> op;
    public Binary(Node l , Node r , Delegate op)
    {
        this.l = (Node<T>)l;
        this.r = (Node<T>)r;
        this.op = (Func<T , T , R>)op;
    }
    public override R Eval(Frame f) => op(l.Eval(f) , r.Eval(f));
}

sealed class LiftedBinary<T, R> : Node<R?> where T : struct where R : struct
{
    readonly Node<T?> l, r;
    readonly Func<T , T , R> op;
    public LiftedBinary(Node l , Node r , Delegate op)
    {
        this.l = (Node<T?>)l;
        this.r = (Node<T?>)r;
        this.op = (Func<T , T , R>)op;
    }
    public override R? Eval(Frame f)
    {
        var a = l.Eval(f);
        var b = r.Eval(f);
        return a.HasValue && b.HasValue ? op(a.GetValueOrDefault() , b.GetValueOrDefault()) : null;
    }
}

/// <summary>null 가능 값의 비교 (하나라도 null이면 false)</summary>
sealed class LiftedCompare<T> : Node<bool> where T : struct
{
    readonly Node<T?> l, r;
    readonly Func<T , T , bool> op;
    public LiftedCompare(Node l , Node r , Delegate op)
    {
        this.l = (Node<T?>)l;
        this.r = (Node<T?>)r;
        this.op = (Func<T , T , bool>)op;
    }
    public override bool Eval(Frame f)
    {
        var a = l.Eval(f);
        var b = r.Eval(f);
        return a.HasValue && b.HasValue && op(a.GetValueOrDefault() , b.GetValueOrDefault());
    }
}

/// <summary>null 가능 값의 == (둘 다 null이면 같음)</summary>
sealed class LiftedEquals<T> : Node<bool> where T : struct
{
    readonly Node<T?> l, r;
    readonly Func<T , T , bool> eq;
    readonly bool negate;
    public LiftedEquals(Node l , Node r , Delegate eq , bool negate)
    {
        this.l = (Node<T?>)l;
        this.r = (Node<T?>)r;
        this.eq = (Func<T , T , bool>)eq;
        this.negate = negate;
    }
    public override bool Eval(Frame f)
    {
        var a = l.Eval(f);
        var b = r.Eval(f);
        bool same = a.HasValue ? b.HasValue && eq(a.GetValueOrDefault() , b.GetValueOrDefault()) : !b.HasValue;
        return same != negate;
    }
}

sealed class Shift<T> : Node<T>
{
    readonly Node<T> l;
    readonly Node<int> r;
    readonly Func<T , int , T> op;
    public Shift(Node l , Node r , Delegate op)
    {
        this.l = (Node<T>)l;
        this.r = (Node<int>)r;
        this.op = (Func<T , int , T>)op;
    }
    public override T Eval(Frame f) => op(l.Eval(f) , r.Eval(f));
}

sealed class LiftedShift<T> : Node<T?> where T : struct
{
    readonly Node<T?> l;
    readonly Node<int?> r;
    readonly Func<T , int , T> op;
    public LiftedShift(Node l , Node r , Delegate op)
    {
        this.l = (Node<T?>)l;
        this.r = (Node<int?>)r;
        this.op = (Func<T , int , T>)op;
    }
    public override T? Eval(Frame f)
    {
        var a = l.Eval(f);
        var b = r.Eval(f);
        return a.HasValue && b.HasValue ? op(a.GetValueOrDefault() , b.GetValueOrDefault()) : null;
    }
}

sealed class Unary<T> : Node<T>
{
    readonly Node<T> x;
    readonly Func<T , T> op;
    public Unary(Node x , Delegate op)
    {
        this.x = (Node<T>)x;
        this.op = (Func<T , T>)op;
    }
    public override T Eval(Frame f) => op(x.Eval(f));
}

sealed class LiftedUnary<T> : Node<T?> where T : struct
{
    readonly Node<T?> x;
    readonly Func<T , T> op;
    public LiftedUnary(Node x , Delegate op)
    {
        this.x = (Node<T?>)x;
        this.op = (Func<T , T>)op;
    }
    public override T? Eval(Frame f)
    {
        var v = x.Eval(f);
        return v.HasValue ? op(v.GetValueOrDefault()) : null;
    }
}

sealed class Not : Node<bool>
{
    readonly Node<bool> x;
    public Not(Node x) => this.x = (Node<bool>)x;
    public override bool Eval(Frame f) => !x.Eval(f);
}

sealed class AndAlso : Node<bool>
{
    readonly Node<bool> l, r;
    public AndAlso(Node l , Node r)
    {
        this.l = (Node<bool>)l;
        this.r = (Node<bool>)r;
    }
    public override bool Eval(Frame f) => l.Eval(f) && r.Eval(f);
}

sealed class OrElse : Node<bool>
{
    readonly Node<bool> l, r;
    public OrElse(Node l , Node r)
    {
        this.l = (Node<bool>)l;
        this.r = (Node<bool>)r;
    }
    public override bool Eval(Frame f) => l.Eval(f) || r.Eval(f);
}

sealed class ConcatStrings : Node<string>
{
    readonly Node<string> l, r;
    public ConcatStrings(Node l , Node r)
    {
        this.l = (Node<string>)l;
        this.r = (Node<string>)r;
    }
    public override string Eval(Frame f) => Values.ConcatStrings(l.Eval(f) , r.Eval(f));
}

sealed class ConcatObjects : Node<string>
{
    readonly Node<object> l, r;
    public ConcatObjects(Node l , Node r)
    {
        this.l = (Node<object>)l;
        this.r = (Node<object>)r;
    }
    public override string Eval(Frame f) => Values.Concat(l.Eval(f) , r.Eval(f));
}

sealed class ObjectEquals : Node<bool>
{
    readonly Node<object> l, r;
    readonly bool negate;
    public ObjectEquals(Node l , Node r , bool negate)
    {
        this.l = (Node<object>)l;
        this.r = (Node<object>)r;
        this.negate = negate;
    }
    public override bool Eval(Frame f) => Values.ObjectEquals(l.Eval(f) , r.Eval(f)) != negate;
}

sealed class StringEquals : Node<bool>
{
    readonly Node<string> l, r;
    readonly bool negate;
    public StringEquals(Node l , Node r , bool negate)
    {
        this.l = (Node<string>)l;
        this.r = (Node<string>)r;
        this.negate = negate;
    }
    public override bool Eval(Frame f) => Values.StringEquals(l.Eval(f) , r.Eval(f)) != negate;
}

sealed class CoalesceValue<T> : Node<T> where T : struct
{
    readonly Node<T?> l;
    readonly Node<T> r;
    public CoalesceValue(Node l , Node r)
    {
        this.l = (Node<T?>)l;
        this.r = (Node<T>)r;
    }
    public override T Eval(Frame f)
    {
        var v = l.Eval(f);
        return v.HasValue ? v.GetValueOrDefault() : r.Eval(f);
    }
}

sealed class CoalesceNullable<T> : Node<T?> where T : struct
{
    readonly Node<T?> l, r;
    public CoalesceNullable(Node l , Node r)
    {
        this.l = (Node<T?>)l;
        this.r = (Node<T?>)r;
    }
    public override T? Eval(Frame f)
    {
        var v = l.Eval(f);
        return v.HasValue ? v : r.Eval(f);
    }
}

sealed class CoalesceRef<T> : Node<T> where T : class
{
    readonly Node<T> l, r;
    public CoalesceRef(Node l , Node r)
    {
        this.l = (Node<T>)l;
        this.r = (Node<T>)r;
    }
    public override T Eval(Frame f) => l.Eval(f) ?? r.Eval(f);
}

sealed class Conditional<T> : Node<T>
{
    readonly Node<bool> c;
    readonly Node<T> a, b;
    public Conditional(Node c , Node a , Node b)
    {
        this.c = (Node<bool>)c;
        this.a = (Node<T>)a;
        this.b = (Node<T>)b;
    }
    public override T Eval(Frame f) => c.Eval(f) ? a.Eval(f) : b.Eval(f);
}

/// <summary>값을 지역 변수에 넣고 식을 계산 (값으로 쓰는 switch)</summary>
sealed class Let<V, T> : Node<T>
{
    readonly int slot;
    readonly Node<V> value;
    readonly Node<T> body;
    public Let(int slot , Node value , Node body)
    {
        this.slot = slot;
        this.value = (Node<V>)value;
        this.body = (Node<T>)body;
    }
    public override T Eval(Frame f)
    {
        ((Cell<V>)f.Slots[slot]).Value = value.Eval(f);
        return body.Eval(f);
    }
}

sealed class ThrowValue<T> : Node<T>
{
    readonly Node<object> value;
    public ThrowValue(Node value) => this.value = (Node<object>)value;
    public override T Eval(Frame f) => throw f.Ctx.Throw(value.Eval(f));
}

/// <summary>constexpr 컬렉션의 복사본 (미리 계산하는 중인 함수를 그 안에서 부를 때만. 보통은 마무리 단계가 리스트로 바꿈)</summary>
sealed class ConstCopy<T> : Node<T>
{
    readonly Semantics.ConstantList list;
    public ConstCopy(Semantics.ConstantList list) => this.list = list;
    public override T Eval(Frame f) => (T)list.Copy(typeof(T));
}

// ================= 변환 =================

sealed class NumConv<S, T> : Node<T>
{
    readonly Node<S> x;
    readonly Func<S , T> conv;
    public NumConv(Node x , Delegate conv)
    {
        this.x = (Node<S>)x;
        this.conv = (Func<S , T>)conv;
    }
    public override T Eval(Frame f) => conv(x.Eval(f));
}

interface IEnumConv
{
    Delegate Make(Delegate conv);
}

/// <summary>.NET enum이 있는 숫자 변환: S, T는 enum이거나 숫자, US, UT는 그 안의 정수</summary>
sealed class EnumConv<S, US, UT, T> : IEnumConv
{
    public Delegate Make(Delegate conv)
    {
        var f = (Func<US , UT>)conv;
        // 박싱한 enum은 안의 정수로, 박싱한 정수는 enum으로 꺼낼수 있음
        return (Func<S , T>)(x => (T)(object)f((US)(object)x!)!);
    }
}

sealed class LiftedConv<S, T> : Node<T?> where S : struct where T : struct
{
    readonly Node<S?> x;
    readonly Func<S , T> conv;
    public LiftedConv(Node x , Delegate conv)
    {
        this.x = (Node<S?>)x;
        this.conv = (Func<S , T>)conv;
    }
    public override T? Eval(Frame f)
    {
        var v = x.Eval(f);
        return v.HasValue ? conv(v.GetValueOrDefault()) : null;
    }
}

sealed class BoxNode<S> : Node<object>
{
    readonly Node<S> x;
    public BoxNode(Node x) => this.x = (Node<S>)x;
    public override object Eval(Frame f) => x.Eval(f);
}

/// <summary>object에서 꺼냄 (값 타입은 언박싱, 참조 타입은 형변환)</summary>
sealed class CastNode<T> : Node<T>
{
    readonly Node<object> x;
    public CastNode(Node x) => this.x = (Node<object>)x;
    public override T Eval(Frame f) => (T)x.Eval(f);
}

sealed class Upcast<S, T> : Node<T>
{
    readonly Node<S> x;
    public Upcast(Node x) => this.x = (Node<S>)x;
    public override T Eval(Frame f) => (T)(object)x.Eval(f);
}

sealed class Wrap<T> : Node<T?> where T : struct
{
    readonly Node<T> x;
    public Wrap(Node x) => this.x = (Node<T>)x;
    public override T? Eval(Frame f) => x.Eval(f);
}

sealed class Unwrap<T> : Node<T> where T : struct
{
    readonly Node<T?> x;
    public Unwrap(Node x) => this.x = (Node<T?>)x;
    public override T Eval(Frame f) => Values.Unwrap(x.Eval(f));
}

sealed class NonNull<T> : Node<T> where T : class
{
    readonly Node<T> x;
    public NonNull(Node x) => this.x = (Node<T>)x;
    public override T Eval(Frame f) => Values.NonNull(x.Eval(f));
}

sealed class ToIndex<S> : Node<int>
{
    readonly Node<S> x;
    readonly Func<S , int> conv;
    public ToIndex(Node x , Delegate conv)
    {
        this.x = (Node<S>)x;
        this.conv = (Func<S , int>)conv;
    }
    public override int Eval(Frame f) => conv(x.Eval(f));
}

// ================= 호출과 함수 값 =================

abstract class ArgInit
{
    public abstract void Init(Frame caller , Cell[] slots , int slot);
}

sealed class ArgInit<T> : ArgInit
{
    readonly Node<T> arg;
    public ArgInit(Node arg) => this.arg = (Node<T>)arg;
    public override void Init(Frame caller , Cell[] slots , int slot) => slots[slot] = new Cell<T> { Value = arg.Eval(caller) };
}

sealed class CallScript<R> : Node<R>
{
    readonly Interpreter interp;
    readonly FunctionInstance inst;
    readonly ArgInit[] args;
    FunctionCode code;
    public CallScript(Interpreter interp , FunctionInstance inst , ArgInit[] args)
    {
        this.interp = interp;
        this.inst = inst;
        this.args = args;
    }
    public override R Eval(Frame f)
    {
        var code = this.code ??= interp.Code(inst);
        var callee = new Frame<R>(code.SlotCount , f.Ctx);
        var slots = callee.Slots;
        for (int i = 0 ; i < args.Length ; i++)
            args[i].Init(f , slots , i);
        code.InitLocals(callee);
        var ctx = f.Ctx;
        int line = ctx.Position;
        ctx.Enter();
        try
        {
            code.Body.Exec(callee);
        }
        finally
        {
            ctx.Exit();
        }
        ctx.Position = line;
        return callee.Ret;
    }
}

sealed class InvokeVariadic : Node<object>
{
    readonly Func<object[] , object> fn;
    readonly Node[] args;
    public InvokeVariadic(Delegate fn , Node[] args)
    {
        this.fn = (Func<object[] , object>)fn;
        this.args = args;
    }
    public override object Eval(Frame f)
    {
        var values = new object[args.Length];
        for (int i = 0 ; i < args.Length ; i++)
            values[i] = args[i].Box(f);
        var ctx = f.Ctx;
        int line = ctx.Position;
        object r;
        try
        {
            r = fn(values);
        }
        catch (Exception e)
        {
            throw Errors.WrapHost(e);
        }
        ctx.Position = line;
        return r;
    }
}

/// <summary>람다: 지금 프레임의 Cell을 붙잡은 델리게이트를 만듦</summary>
sealed class MakeLambda<D> : Node<D> where D : class
{
    readonly Thunk prototype;
    readonly int[] captures;
    public MakeLambda(Thunk prototype , int[] captures)
    {
        this.prototype = prototype;
        this.captures = captures;
    }
    public override D Eval(Frame f)
    {
        var t = prototype.Clone();
        t.Home = f.Ctx.Main;
        if (captures.Length > 0)
        {
            var cells = new Cell[captures.Length];
            for (int i = 0 ; i < cells.Length ; i++)
                cells[i] = f.Slots[captures[i]];
            t.Captured = cells;
        }
        return (D)(object)t.Make();
    }
}

/// <summary>이름으로 쓴 함수 값 (스크립트 함수, 실행 문맥을 받는 라이브러리 함수)</summary>
sealed class FunctionValueNode<D> : Node<D> where D : Delegate
{
    readonly FunctionValue<D> value;
    public FunctionValueNode(object key , Func<ExecContext , Delegate> make) => value = new FunctionValue<D>(key , make);
    public override D Eval(Frame f) => value.Get(f.Ctx);
}

// ================= 멤버와 인덱스 =================

/// <summary>호스트 객체의 메서드를 부르기 전에 받는 객체가 null인지 확인</summary>
sealed class NotNull<T> : Node<T>
{
    readonly Node<T> value;
    public NotNull(Node value) => this.value = (Node<T>)value;
    public override T Eval(Frame f) => value.Eval(f) ?? throw new NullReferenceException();
}

sealed class Getter<S, R> : Node<R>
{
    readonly Node<S> x;
    readonly Func<S , R> get;
    public Getter(Node x , Delegate get)
    {
        this.x = (Node<S>)x;
        this.get = (Func<S , R>)get;
    }
    public override R Eval(Frame f) => get(x.Eval(f));
}

sealed class NullCondValue<S, R> : Node<R?> where S : class where R : struct
{
    readonly Node<S> x;
    readonly Func<S , R> get;
    public NullCondValue(Node x , Delegate get)
    {
        this.x = (Node<S>)x;
        this.get = (Func<S , R>)get;
    }
    public override R? Eval(Frame f)
    {
        var v = x.Eval(f);
        return v is null ? null : get(v);
    }
}

sealed class NullCondRef<S, R> : Node<R> where S : class where R : class
{
    readonly Node<S> x;
    readonly Func<S , R> get;
    public NullCondRef(Node x , Delegate get)
    {
        this.x = (Node<S>)x;
        this.get = (Func<S , R>)get;
    }
    public override R Eval(Frame f)
    {
        var v = x.Eval(f);
        return v is null ? null : get(v);
    }
}

sealed class HasValue<T> : Node<bool> where T : struct
{
    readonly Node<T?> x;
    public HasValue(Node x) => this.x = (Node<T?>)x;
    public override bool Eval(Frame f) => x.Eval(f).HasValue;
}

sealed class ListGet<T> : Node<T>
{
    readonly Node<List<T>> list;
    readonly Node<int> index;
    public ListGet(Node list , Node index)
    {
        this.list = (Node<List<T>>)list;
        this.index = (Node<int>)index;
    }
    public override T Eval(Frame f) => list.Eval(f)[index.Eval(f)];
}

sealed class ArrayGet<T> : Node<T>
{
    readonly Node<T[]> array;
    readonly Node<int> index;
    public ArrayGet(Node array , Node index)
    {
        this.array = (Node<T[]>)array;
        this.index = (Node<int>)index;
    }
    public override T Eval(Frame f) => array.Eval(f)[index.Eval(f)];
}

sealed class StringGet : Node<char>
{
    readonly Node<string> s;
    readonly Node<int> index;
    public StringGet(Node s , Node index)
    {
        this.s = (Node<string>)s;
        this.index = (Node<int>)index;
    }
    public override char Eval(Frame f) => s.Eval(f)[index.Eval(f)];
}

sealed class ListLiteral<T> : Node<List<T>>
{
    readonly Node<T>[] items;
    public ListLiteral(Node[] items) => this.items = items.Cast<Node<T>>().ToArray();
    public override List<T> Eval(Frame f)
    {
        var list = new List<T>(items.Length);
        foreach (var item in items)
            list.Add(item.Eval(f));
        return list;
    }
}

sealed class ArrayLiteral<T> : Node<T[]>
{
    readonly Node<T>[] items;
    public ArrayLiteral(Node[] items) => this.items = items.Cast<Node<T>>().ToArray();
    public override T[] Eval(Frame f)
    {
        var array = new T[items.Length];
        for (int i = 0 ; i < items.Length ; i++)
            array[i] = items[i].Eval(f);
        return array;
    }
}

// ================= 문장 =================

sealed class Block : SNode
{
    readonly SNode[] statements;
    public Block(SNode[] statements) => this.statements = statements;
    public override Flow Exec(Frame f)
    {
        var ctx = f.Ctx;
        foreach (var s in statements)
        {
            ctx.Position = s.Line;
            var r = s.Exec(f);
            if (r != Flow.Normal)
                return r;
        }
        return Flow.Normal;
    }
}

/// <summary>yield 안의 블록: 문장마다 확인 지점</summary>
sealed class SafeBlock : SNode
{
    readonly SNode[] statements;
    public SafeBlock(SNode[] statements) => this.statements = statements;
    public override Flow Exec(Frame f)
    {
        var ctx = f.Ctx;
        foreach (var s in statements)
        {
            ctx.Position = s.Line;
            ctx.Tick();
            var r = s.Exec(f);
            if (r != Flow.Normal)
                return r;
        }
        return Flow.Normal;
    }
}

sealed class YieldBlock : SNode
{
    readonly SNode body;
    public YieldBlock(SNode body) => this.body = body;
    public override Flow Exec(Frame f)
    {
        var ctx = f.Ctx;
        ctx.EnterYield();
        try
        {
            return body.Exec(f);
        }
        finally
        {
            ctx.ExitYield();
        }
    }
}

sealed class LockBlock : SNode
{
    readonly Node target;
    readonly SNode body;
    public LockBlock(Node target , SNode body)
    {
        this.target = target;
        this.body = body;
    }
    public override Flow Exec(Frame f)
    {
        var ctx = f.Ctx;
        var o = ctx.EnterLock(target is null ? ctx.GlobalLock : target.Box(f));
        try
        {
            return body.Exec(f);
        }
        finally
        {
            ctx.ExitLock(o);
        }
    }
}

sealed class ExprStmt : SNode
{
    readonly Node x;
    public ExprStmt(Node x) => this.x = x;
    public override Flow Exec(Frame f)
    {
        x.Run(f);
        return Flow.Normal;
    }
}

sealed class AssignLocal<T> : SNode
{
    readonly int slot;
    readonly Node<T> value;
    public AssignLocal(int slot , Node value)
    {
        this.slot = slot;
        this.value = (Node<T>)value;
    }
    public override Flow Exec(Frame f)
    {
        ((Cell<T>)f.Slots[slot]).Value = value.Eval(f);
        return Flow.Normal;
    }
}

/// <summary>복합 대입의 대상(리스트, 인덱스)을 한번만 계산해 둠</summary>
sealed class SetTemp<T> : SNode
{
    readonly int slot;
    readonly Node<T> value;
    public SetTemp(int slot , Node value)
    {
        this.slot = slot;
        this.value = (Node<T>)value;
    }
    public override Flow Exec(Frame f)
    {
        f.Slots[slot] = new Cell<T> { Value = value.Eval(f) };
        return Flow.Normal;
    }
}

sealed class AssignGlobal<T> : SNode
{
    readonly int slot;
    readonly Node<T> value;
    public AssignGlobal(int slot , Node value)
    {
        this.slot = slot;
        this.value = (Node<T>)value;
    }
    public override Flow Exec(Frame f)
    {
        var v = value.Eval(f);
        f.Ctx.Global<T>(slot).Value = v;
        return Flow.Normal;
    }
}

sealed class AssignProperty<T> : SNode
{
    readonly Action<T> setter;
    readonly Node<T> value;
    public AssignProperty(Delegate setter , Node value)
    {
        this.setter = (Action<T>)setter;
        this.value = (Node<T>)value;
    }
    public override Flow Exec(Frame f)
    {
        var v = value.Eval(f);
        try
        {
            setter(v);
        }
        catch (Exception e)
        {
            throw Errors.WrapHost(e);
        }
        return Flow.Normal;
    }
}

sealed class AssignList<T> : SNode
{
    readonly Node<List<T>> list;
    readonly Node<int> index;
    readonly Node<T> value;
    public AssignList(Node list , Node index , Node value)
    {
        this.list = (Node<List<T>>)list;
        this.index = (Node<int>)index;
        this.value = (Node<T>)value;
    }
    public override Flow Exec(Frame f)
    {
        var l = list.Eval(f);
        int i = index.Eval(f);
        l[i] = value.Eval(f);
        return Flow.Normal;
    }
}

sealed class AssignArray<T> : SNode
{
    readonly Node<T[]> array;
    readonly Node<int> index;
    readonly Node<T> value;
    public AssignArray(Node array , Node index , Node value)
    {
        this.array = (Node<T[]>)array;
        this.index = (Node<int>)index;
        this.value = (Node<T>)value;
    }
    public override Flow Exec(Frame f)
    {
        var a = array.Eval(f);
        int i = index.Eval(f);
        a[i] = value.Eval(f);
        return Flow.Normal;
    }
}

sealed class If : SNode
{
    readonly Node<bool> cond;
    readonly SNode then, otherwise;
    public If(Node cond , SNode then , SNode otherwise)
    {
        this.cond = (Node<bool>)cond;
        this.then = then;
        this.otherwise = otherwise;
    }
    public override Flow Exec(Frame f)
    {
        if (cond.Eval(f))
            return then.Exec(f);
        return otherwise is null ? Flow.Normal : otherwise.Exec(f);
    }
}

sealed class While : SNode
{
    readonly Node<bool> cond;
    readonly SNode body;
    public While(Node cond , SNode body)
    {
        this.cond = (Node<bool>)cond;
        this.body = body;
    }
    public override Flow Exec(Frame f)
    {
        var ctx = f.Ctx;
        while (true)
        {
            ctx.Position = Line;
            if (!cond.Eval(f))
                break;
            ctx.Tick();
            var r = body.Exec(f);
            if (r == Flow.Break)
                break;
            if (r == Flow.Return)
                return r;
        }
        return Flow.Normal;
    }
}

sealed class Repeat : SNode
{
    readonly Node<long> count;
    readonly SNode body;
    public Repeat(Node count , SNode body)
    {
        this.count = (Node<long>)count;
        this.body = body;
    }
    public override Flow Exec(Frame f)
    {
        var ctx = f.Ctx;
        long n = count.Eval(f);
        for (long i = 0 ; i < n ; i++)
        {
            ctx.Tick();
            var r = body.Exec(f);
            if (r == Flow.Break)
                break;
            if (r == Flow.Return)
                return r;
        }
        return Flow.Normal;
    }
}

sealed class ForList<T> : SNode
{
    readonly Node<List<T>> source;
    readonly int slot;
    readonly SNode body;
    /// <summary>원소가 구조체면 변수에 복사본을 넣음</summary>
    readonly bool copy;
    public ForList(Node source , int slot , SNode body , bool copy)
    {
        this.source = (Node<List<T>>)source;
        this.slot = slot;
        this.body = body;
        this.copy = copy;
    }
    public override Flow Exec(Frame f)
    {
        var ctx = f.Ctx;
        var list = source.Eval(f);
        for (int i = 0 ; i < list.Count ; i++)
        {
            ctx.Tick();
            var item = list[i];
            if (copy)
                item = (T)(object)ScriptObject.CopyOf((ScriptObject)(object)item);
            f.Slots[slot] = new Cell<T> { Value = item };
            var r = body.Exec(f);
            if (r == Flow.Break)
                break;
            if (r == Flow.Return)
                return r;
        }
        return Flow.Normal;
    }
}

sealed class ForArray<T> : SNode
{
    readonly Node<T[]> source;
    readonly int slot;
    readonly SNode body;
    /// <summary>원소가 구조체면 변수에 복사본을 넣음</summary>
    readonly bool copy;
    public ForArray(Node source , int slot , SNode body , bool copy)
    {
        this.source = (Node<T[]>)source;
        this.slot = slot;
        this.body = body;
        this.copy = copy;
    }
    public override Flow Exec(Frame f)
    {
        var ctx = f.Ctx;
        var array = source.Eval(f);
        for (int i = 0 ; i < array.Length ; i++)
        {
            ctx.Tick();
            var item = array[i];
            if (copy)
                item = (T)(object)ScriptObject.CopyOf((ScriptObject)(object)item);
            f.Slots[slot] = new Cell<T> { Value = item };
            var r = body.Exec(f);
            if (r == Flow.Break)
                break;
            if (r == Flow.Return)
                return r;
        }
        return Flow.Normal;
    }
}

sealed class ForString : SNode
{
    readonly Node<string> source;
    readonly int slot;
    readonly SNode body;
    public ForString(Node source , int slot , SNode body)
    {
        this.source = (Node<string>)source;
        this.slot = slot;
        this.body = body;
    }
    public override Flow Exec(Frame f)
    {
        var ctx = f.Ctx;
        var s = source.Eval(f);
        for (int i = 0 ; i < s.Length ; i++)
        {
            ctx.Tick();
            f.Slots[slot] = new Cell<char> { Value = s[i] };
            var r = body.Exec(f);
            if (r == Flow.Break)
                break;
            if (r == Flow.Return)
                return r;
        }
        return Flow.Normal;
    }
}

sealed class Break : SNode
{
    public override Flow Exec(Frame f) => Flow.Break;
}

sealed class Continue : SNode
{
    public override Flow Exec(Frame f) => Flow.Continue;
}

sealed class ReturnValue<R> : SNode
{
    readonly Node<R> value;
    public ReturnValue(Node value) => this.value = (Node<R>)value;
    public override Flow Exec(Frame f)
    {
        ((Frame<R>)f).Ret = value.Eval(f);
        return Flow.Return;
    }
}

sealed class ReturnVoid : SNode
{
    public override Flow Exec(Frame f) => Flow.Return;
}

sealed class Throw : SNode
{
    readonly Node<object> value;
    public Throw(Node value) => this.value = (Node<object>)value;
    public override Flow Exec(Frame f) => throw f.Ctx.Throw(value.Eval(f));
}

sealed class Rethrow : SNode
{
    readonly Node<JyunoError> error;
    public Rethrow(Node error) => this.error = (Node<JyunoError>)error;
    public override Flow Exec(Frame f) => throw ExecContext.Rethrow(error.Eval(f));
}

sealed class Try : SNode
{
    readonly SNode body, handler, final;
    readonly int slot;
    readonly UnitInfo unit;
    public Try(SNode body , SNode handler , int slot , SNode final , UnitInfo unit)
    {
        this.body = body;
        this.handler = handler;
        this.slot = slot;
        this.final = final;
        this.unit = unit;
    }
    public override Flow Exec(Frame f)
    {
        var ctx = f.Ctx;
        bool skip = false;
        try
        {
            if (handler is null)
                return body.Exec(f);
            try
            {
                return body.Exec(f);
            }
            catch (Exception e) when (ctx.CatchFilter(e))
            {
                f.Slots[slot] = new Cell<JyunoError> { Value = ctx.ToError(e) };
                return handler.Exec(f);
            }
        }
        catch (Exception e) when (ExecContext.SkipFinally(e , ref skip))
        {
            throw;
        }
        finally
        {
            if (final is not null && !skip)
                final.Exec(f);
        }
    }
}

sealed class Ttl : SNode
{
    readonly Node<double> seconds;
    readonly SNode body;
    public Ttl(Node seconds , SNode body)
    {
        this.seconds = (Node<double>)seconds;
        this.body = body;
    }
    public override Flow Exec(Frame f)
    {
        var ctx = f.Ctx;
        var frame = ctx.PushTtl(seconds.Eval(f));
        if (frame is null)
            return Flow.Normal;
        try
        {
            return body.Exec(f);
        }
        catch (Exception e) when (ExecContext.IsTtlOf(e , frame))
        {
            return Flow.Normal;
        }
        finally
        {
            ctx.PopTtl(frame);
        }
    }
}

sealed class Import : SNode
{
    readonly Interpreter interp;
    readonly UnitInfo unit;
    public Import(Interpreter interp , UnitInfo unit)
    {
        this.interp = interp;
        this.unit = unit;
    }
    public override Flow Exec(Frame f)
    {
        interp.RunImport(f.Ctx , unit);
        return Flow.Normal;
    }
}

sealed class ImportPath : SNode
{
    readonly Interpreter interp;
    readonly Node<string> path;
    readonly UnitInfo importer;
    public ImportPath(Interpreter interp , Node path , UnitInfo importer)
    {
        this.interp = interp;
        this.path = (Node<string>)path;
        this.importer = importer;
    }
    public override Flow Exec(Frame f)
    {
        var unit = f.Ctx.Program.ImportAtRunTime(path.Eval(f) , importer);
        interp.RunImport(f.Ctx , unit);
        return Flow.Normal;
    }
}
