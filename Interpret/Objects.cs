#nullable disable
using Jyuno.Execution;
using Jyuno.Semantics;

namespace Jyuno.Interpret;

// 클래스, 구조체, 인터페이스의 노드: 객체 만들기, 필드, 복사와 잘라내기, ->, 가상 호출

/// <summary>타입의 실행 정보 (처음 쓸 때 만듦: 필드 타입이 모두 정해진 뒤)</summary>
sealed class ClassRef
{
    readonly ScriptProgram program;
    readonly TypeSymbol type;
    ScriptClass cls;
    public ClassRef(ScriptProgram program , TypeSymbol type)
    {
        this.program = program;
        this.type = type;
    }
    public ScriptClass Get() => cls ??= program.RuntimeClass(type);
}

/// <summary>새 객체를 만들고 생성자를 부름 (생성자의 this는 임시 자리로 넘김)</summary>
sealed class NewObject : Node<ScriptObject>
{
    readonly ClassRef cls;
    readonly int slot;
    readonly Node ctor;
    public NewObject(ClassRef cls , int slot , Node ctor)
    {
        this.cls = cls;
        this.slot = slot;
        this.ctor = ctor;
    }
    public override ScriptObject Eval(Frame f)
    {
        var o = cls.Get().New();
        if (ctor is not null)
        {
            f.Slots[slot] = new Cell<ScriptObject> { Value = o };
            ctor.Run(f);
        }
        return o;
    }
}

sealed class FieldGet<T> : Node<T>
{
    readonly Node<ScriptObject> x;
    readonly int index;
    readonly bool nullConditional;
    public FieldGet(Node x , int index , bool nullConditional)
    {
        this.x = (Node<ScriptObject>)x;
        this.index = index;
        this.nullConditional = nullConditional;
    }
    public override T Eval(Frame f)
    {
        var o = x.Eval(f);
        if (o is null && nullConditional)
            return default;
        return (T)(o.Fields is { } fields ? fields[index] : o.GetField(index));
    }
}

sealed class AssignField<T> : SNode
{
    readonly Node<ScriptObject> target;
    readonly int index;
    readonly Node<T> value;
    public AssignField(Node target , int index , Node value)
    {
        this.target = (Node<ScriptObject>)target;
        this.index = index;
        this.value = (Node<T>)value;
    }
    public override Flow Exec(Frame f)
    {
        var o = target.Eval(f);
        var v = value.Eval(f);
        if (o.Fields is { } fields)
            fields[index] = v;
        else
            o.SetField(index , v);
        return Flow.Normal;
    }
}

sealed class CopyNode : Node<ScriptObject>
{
    readonly Node<ScriptObject> x;
    public CopyNode(Node x) => this.x = (Node<ScriptObject>)x;
    public override ScriptObject Eval(Frame f) => ScriptObject.CopyOf(x.Eval(f));
}

/// <summary>메모리 한도: 만든 값의 크기를 셈</summary>
sealed class TrackNode<T> : Node<T>
{
    readonly Node<T> x;
    readonly int shape;
    readonly long unit;
    public TrackNode(Node x , int shape , long unit) => (this.x, this.shape, this.unit) = ((Node<T>)x , shape , unit);
    public override T Eval(Frame f) => Memory.Track(x.Eval(f) , shape , unit);
}

sealed class SliceNode : Node<ScriptObject>
{
    readonly Node<ScriptObject> x;
    readonly ClassRef target;
    public SliceNode(Node x , ClassRef target)
    {
        this.x = (Node<ScriptObject>)x;
        this.target = target;
    }
    public override ScriptObject Eval(Frame f) => ScriptObject.SliceOf(x.Eval(f) , target.Get());
}

sealed class AsNode : Node<ScriptObject>
{
    readonly Node<object> x;
    readonly ClassRef target;
    public AsNode(Node x , ClassRef target)
    {
        this.x = (Node<object>)x;
        this.target = target;
    }
    public override ScriptObject Eval(Frame f) => ScriptObject.As(x.Eval(f) , target.Get());
}

sealed class NotNullNode : Node<ScriptObject>
{
    readonly Node<ScriptObject> x;
    public NotNullNode(Node x) => this.x = (Node<ScriptObject>)x;
    public override ScriptObject Eval(Frame f) => x.Eval(f) ?? throw new NullReferenceException();
}

/// <summary>
/// 가상 함수와 인터페이스 메서드 호출: 받는 객체의 실제 타입의 메서드를 부름.
/// 받는 객체 → null 확인 → 인자 순서로 계산. 마지막에 부른 타입의 본문을 기억해 둠
/// </summary>
sealed class CallMethod<R> : Node<R>
{
    readonly Interpreter interp;
    readonly ScriptProgram program;
    readonly Node<ScriptObject> receiver;
    readonly ArgInit[] args;
    readonly int slot;
    readonly TypeSymbol itf;
    sealed class Entry
    {
        public ScriptClass Class;
        public FunctionCode Code;
    }
    Entry last;

    public CallMethod(Interpreter interp , ScriptProgram program , Node receiver , ArgInit[] args , int slot , TypeSymbol itf)
    {
        this.interp = interp;
        this.program = program;
        this.receiver = (Node<ScriptObject>)receiver;
        this.args = args;
        this.slot = slot;
        this.itf = itf;
    }

    FunctionCode resolve(ScriptClass cls)
    {
        var e = last;
        if (e is not null && e.Class == cls)
            return e.Code;
        var t = (TypeSymbol)cls.Symbol;
        int s = itf is null ? slot : t.InterfaceSlots[itf][slot];
        var code = interp.Code(program.Implementation(t , s));
        last = new Entry { Class = cls , Code = code };
        return code;
    }

    public override R Eval(Frame f)
    {
        var o = receiver.Eval(f) ?? throw new NullReferenceException();
        var code = resolve(o.Class);
        var callee = new Frame<R>(code.SlotCount , f.Ctx);
        var slots = callee.Slots;
        slots[0] = new Cell<ScriptObject> { Value = o };
        for (int i = 0 ; i < args.Length ; i++)
            args[i].Init(f , slots , i + 1);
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
