using Jyuno.Execution;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

/// <summary>
/// 결과가 달라지지 않는 구조체 복사를 뺌 (마무리가 끝난 트리에서, JIT, AOT, Native JS가 같이 씀).
/// 빌리기: 부르는 함수가 매개변수를 읽기만 하고 그동안 원본을 바꿀 사람이 없으면 복사하지 않고 넘김 (for의 원소도 같음).
/// 옮기기: 지역 변수의 값을 다른 곳에 넣은 다음 다시 쓰지 않으면 복사하지 않고 그대로 넣음
/// </summary>
sealed class CopyElision
{
    /// <summary>복사를 몇개 뺐는지 (측정과 테스트용)</summary>
    public int Removed;
    readonly ScriptProgram program;
    readonly Dictionary<FunctionInstance , Info> infos = new();

    CopyElision(ScriptProgram program) => this.program = program;

    /// <summary>모든 함수의 마무리가 끝난 다음에 부름. 이미 본 함수는 다시 보지 않음</summary>
    public static int Apply(ScriptProgram program , IEnumerable<UnitInfo> units)
    {
        // 메모리 한도는 복사본의 크기도 셈: 모드마다 같도록 그대로 둠
        if (program.TrackMemory)
            return 0;
        var pass = new CopyElision(program);
        foreach (var f in program.Instances.ToList())
        {
            if (f.CopiesElided)
                continue;
            f.CopiesElided = true;
            pass.body(f.Block , f.Params , f);
        }
        foreach (var unit in units)
            if (unit.Block is not null && !unit.CopiesElided)
            {
                unit.CopiesElided = true;
                pass.body(unit.Block , new() , null);
            }
        return pass.Removed;
    }

    /// <summary>
    /// 함수 값과 람다는 라이브러리(ForEach, Map 등)와 호스트도 부르는데, 그때는 리스트의 원소를 복사하지 않고 넘김.
    /// 그래서 구조체 인자를 바꾸거나 다른 곳에 남기는 함수는 받은 쪽에서 복사함 (구조체는 값이므로 원소가 바뀌면 안됨). 모든 모드가 씀
    /// </summary>
    public static void ProtectValues(ScriptProgram program , IEnumerable<UnitInfo> units)
    {
        if (!program.Types.Exists(t => t.IsStruct))
            return;
        var pass = new CopyElision(program);
        foreach (var f in program.Instances)
        {
            if (f.CopyParams is not null)
                continue;
            f.CopyParams = f.Params.Select((p , n) => isStruct(p.Type) && !(n == 0 && p.Name == "this") && !pass.borrows(f , n)).ToArray();
            pass.protect(f.Block);
        }
        foreach (var unit in units)
            pass.protect(unit.Block);
    }

    void protect(BStmt s)
    {
        ExecContext.EnsureStack();
        void expression(BExpr e) => BoundTree.Children(e , expression , l => {
            protect(l.Block);
            if (!l.Params.Any(p => isStruct(p.Type)))
                return;
            var i = new Info { Mutates = new bool[l.Params.Count] };
            scan(l.Block , i , l.Params);
            for (int n = l.Params.Count - 1 ; n >= 0 ; n--)
            {
                var p = l.Params[n];
                if (!isStruct(p.Type) || !p.Captured && !i.Mutates[n])
                    continue;
                BVar own() => new() { Symbol = p , Type = p.Type , Clr = typeof(ScriptObject) , Pos = l.Pos , Done = true };
                l.Block.Statements.Insert(0 , new BAssign {
                    Target = own() , Line = l.Block.Line ,
                    Value = new BCopy { Operand = own() , Type = p.Type , Clr = typeof(ScriptObject) , Pos = l.Pos , Done = true }
                });
            }
        });
        void statement(BStmt x) => BoundTree.Children(x , expression , statement);
        statement(s);
    }

    static bool isStruct(JType t) => Unifier.StructOf(t) is not null;

    // ---------- 함수가 하는 일 ----------

    sealed class Info
    {
        /// <summary>남이 볼수 있는 구조체의 필드를 바꾸거나, 무엇을 하는지 모르는 함수를 부름</summary>
        public bool Shared;
        /// <summary>매개변수가 가리키는 구조체의 필드를 바꿈</summary>
        public bool[] Mutates = Array.Empty<bool>();
        public bool?[] Borrow = Array.Empty<bool?>();
    }

    Info info(FunctionInstance f)
    {
        if (infos.TryGetValue(f , out var i))
            return i;
        // 자기를 다시 부르는 함수는 계산하는 동안 무엇이든 하는 것으로 봄
        int n = f.Params.Count;
        infos[f] = new Info { Shared = true , Mutates = Enumerable.Repeat(true , n).ToArray() , Borrow = Enumerable.Repeat<bool?>(false , n).ToArray() };
        i = new Info { Mutates = new bool[n] , Borrow = new bool?[n] };
        scan(f.Block , i , f.Params);
        return infos[f] = i;
    }

    enum Root { Fresh, Local, Shared }

    // 필드를 따라 올라간 구조체의 주인
    static (Root , VariableSymbol?) root(BExpr e)
    {
        switch (e)
        {
            case BField f: return f.Field.Owner.IsStruct ? root(f.Target) : (Root.Shared, null);
            case BVar { Symbol: var v }: return v.Scope == VarScope.Global || v.Captured ? (Root.Shared, null) : (Root.Local, v);
            case BConvert { Kind: ConvKind.Identity } c: return root(c.Operand);
            case BNew or BCopy or BSlice or BDefault: return (Root.Fresh, null);
            default: return (Root.Shared, null);
        }
    }

    void scan(BStmt s , Info i , List<VariableSymbol> parameters)
    {
        ExecContext.EnsureStack();
        void mutate(BExpr target)
        {
            var (kind , v) = root(target);
            if (kind == Root.Shared)
                i.Shared = true;
            else if (v is not null && parameters.IndexOf(v) is >= 0 and var n)
                i.Mutates[n] = true;
        }
        void expression(BExpr e)
        {
            switch (e)
            {
                case BCall { Kind: CallKind.Script } c:
                {
                    var f = info(c.Function!);
                    i.Shared |= f.Shared;
                    for (int n = 0 ; n < c.Args.Count && n < f.Mutates.Length ; n++)
                        if (f.Mutates[n] && isStruct(c.Args[n].Type))
                            mutate(c.Args[n]);
                    break;
                }
                case BCall c when (Effects.Of(c) & Effect.Calls) != 0:
                case BProperty { Symbol.IsConstant: false }:
                    i.Shared = true;
                    break;
                case BNew { Ctor: FunctionInstance ctor }:
                    i.Shared |= info(ctor).Shared;
                    break;
            }
            BoundTree.Children(e , expression);
        }
        void statement(BStmt x)
        {
            if (x is BAssign { Target: BField { Field.Owner.IsStruct: true } f })
                mutate(f.Target);
            else if (x is BImport)
                i.Shared = true;
            BoundTree.Children(x , expression , statement);
        }
        statement(s);
    }

    /// <summary>n번째 매개변수를 읽기만 함: 원본을 그대로 받아도 됨</summary>
    bool borrows(FunctionInstance f , int n)
    {
        var i = info(f);
        if (n >= i.Borrow.Length)
            return false;
        if (i.Borrow[n] is bool known)
            return known;
        i.Borrow[n] = false;
        return (i.Borrow[n] = !i.Mutates[n] && readOnly(f.Params[n] , f.Block)).Value;
    }

    /// <summary>변수가 가리키는 구조체를 이 안에서 읽기만 하고 다른 곳에 남기지 않음</summary>
    bool readOnly(VariableSymbol v , BStmt body)
    {
        if (v.Captured || v.Scope == VarScope.Global)
            return false;
        bool ok = true;
        // direct: 이 자리에서 v를 그대로 써도 됨
        void expression(BExpr e , bool direct)
        {
            if (!ok)
                return;
            switch (e)
            {
                case BVar x:
                    if (x.Symbol == v && !direct)
                        ok = false;
                    return;
                case BField f:
                    // 구조체 필드는 v의 일부이므로 같은 규칙
                    expression(f.Target , direct || !isStruct(f.Type));
                    return;
                case BCopy or BSlice:
                    BoundTree.Children(e , x => expression(x , true));
                    return;
                case BBinary { Op: BinaryOp.Eq or BinaryOp.Ne }:
                    BoundTree.Children(e , x => expression(x , true));
                    return;
                case BCall { Kind: CallKind.Script } c:
                    for (int n = 0 ; n < c.Args.Count ; n++)
                        expression(c.Args[n] , borrows(c.Function! , n));
                    return;
                default:
                    BoundTree.Children(e , x => expression(x , false));
                    return;
            }
        }
        void statement(BStmt s)
        {
            if (s is BAssign { Target: BField f } a && root(f) is (Root.Local, var owner) && owner == v)
                ok = false;
            else if (s is BAssign { Target: BVar { Symbol: var t } } && t == v)
                expression(((BAssign)s).Value , false);
            else
                BoundTree.Children(s , x => expression(x , s is BExprStmt) , statement);
        }
        statement(body);
        return ok;
    }

    // ---------- 바꾸기 ----------

    void body(BBlock block , List<VariableSymbol> parameters , FunctionInstance? f)
    {
        borrow(block);
        move(block , parameters , f);
    }

    void borrow(BStmt s)
    {
        ExecContext.EnsureStack();
        void expression(BExpr e)
        {
            BoundTree.Children(e , expression , l => {
                borrow(l.Block);
                move(l.Block , l.Params , null);
            });
            if (e is BCall { Kind: CallKind.Script } c)
                arguments(c.Function! , c.Args , 0);
            else if (e is BNew { Ctor: FunctionInstance ctor } n)
                arguments(ctor , n.Args , 1);
        }
        void statement(BStmt x)
        {
            BoundTree.Children(x , expression , statement);
            if (x is BFor { CopyElement: true } f && readOnly(f.Variable , f.Body))
            {
                var i = new Info { Mutates = Array.Empty<bool>() };
                scan(f.Body , i , new());
                if (!i.Shared)
                {
                    f.CopyElement = false;
                    Removed++;
                }
            }
        }
        statement(s);
    }

    void arguments(FunctionInstance f , List<BExpr> args , int skip)
    {
        if (!args.Any(a => a is BCopy))
            return;
        var i = info(f);
        // 받는 객체를 바꾸는 메서드: 인자가 받는 객체와 같은 값일수 있음 (생성자의 this는 새 객체)
        if (i.Shared || skip == 0 && i.Mutates.Any(m => m))
            return;
        for (int n = 0 ; n < args.Count ; n++)
            if (args[n] is BCopy c && borrows(f , n + skip) && args.Skip(n + 1).All(quiet))
            {
                args[n] = c.Operand;
                Removed++;
            }
    }

    /// <summary>계산하는 동안 구조체의 필드를 바꾸지 않는 식</summary>
    bool quiet(BExpr e)
    {
        var i = new Info();
        scan(new BExprStmt { Expr = e } , i , new());
        // 지역 변수의 구조체를 바꾸는 메서드도 안됨
        bool ok = !i.Shared;
        void see(BExpr x)
        {
            if (x is BCall { Kind: CallKind.Script } c && info(c.Function!).Mutates.Any(m => m))
                ok = false;
            BoundTree.Children(x , see);
        }
        see(e);
        return ok;
    }

    // ---------- 옮기기: 뒤에서부터 보면서 다시 쓰이는 변수를 찾음 ----------

    readonly Dictionary<VariableSymbol , int> candidates = new();
    ulong onBreak , onContinue;

    void move(BBlock block , List<VariableSymbol> parameters , FunctionInstance? f)
    {
        candidates.Clear();
        bool plain = true;
        var borrowed = new List<VariableSymbol>();
        void collect(VariableSymbol v)
        {
            if (isStruct(v.Type) && v is { Captured: false, Scope: not VarScope.Global, Name: not "this" } && !candidates.ContainsKey(v))
                candidates[v] = candidates.Count;
        }
        void see(BStmt s)
        {
            // 오류를 잡는 함수는 문장 중간에서 나갈수 있음
            if (s is BTry or BTtl or BYield or BLock or BImport)
                plain = false;
            if (s is BAssign { Target: BVar t })
                collect(t.Symbol);
            else if (s is BFor f)
            {
                if (f.CopyElement)
                    collect(f.Variable);
                else
                    borrowed.Add(f.Variable);
            }
            BoundTree.Children(s , _ => { } , see);
        }
        see(block);
        foreach (var v in borrowed)
            candidates.Remove(v);
        for (int n = 0 ; n < parameters.Count ; n++)
            // 빌려 받을수 있는 매개변수는 부르는 쪽의 것일수 있음
            if (f is not null && !borrows(f , n))
                collect(parameters[n]);
            else
                candidates.Remove(parameters[n]);
        if (!plain || candidates.Count == 0 || candidates.Values.Max() >= 64)
            return;
        live(block , 0 , true);
    }

    ulong bit(VariableSymbol v) => candidates.TryGetValue(v , out int n) ? 1ul << n : 0;

    ulong uses(BExpr? e)
    {
        ulong r = 0;
        void see(BExpr x)
        {
            if (x is BVar v)
                r |= bit(v.Symbol);
            BoundTree.Children(x , see);
        }
        if (e is not null)
            see(e);
        return r;
    }

    // 문장 하나에서 v를 쓰는 횟수
    int count(BExpr e , VariableSymbol v)
    {
        int n = e is BVar x && x.Symbol == v ? 1 : 0;
        BoundTree.Children(e , c => n += count(c , v));
        return n;
    }

    // 값의 복사본이고 그 변수를 다시 쓰지 않으면 변수의 값을 그대로
    BExpr take(BExpr value , ulong after , params BExpr?[] statement)
    {
        if (value is BCopy { Operand: BVar { Symbol: var v } operand } && bit(v) is var b && b != 0 && (after & b) == 0 && statement.Sum(x => x is null ? 0 : count(x , v)) == 1)
        {
            Removed++;
            return operand;
        }
        return value;
    }

    void takeArguments(BExpr e , ulong after , params BExpr?[] statement)
    {
        void see(BExpr x)
        {
            var args = x switch { BCall c => c.Args , BNew n => n.Args , BList l => l.Items , _ => null };
            if (args is not null)
                for (int n = 0 ; n < args.Count ; n++)
                    args[n] = take(args[n] , after , statement);
            BoundTree.Children(x , see);
        }
        see(e);
    }

    /// <summary>문장 앞에서 살아 있는 변수. after: 문장 다음에 살아 있는 변수. apply면 복사를 뺌</summary>
    ulong live(BStmt? s , ulong after , bool apply)
    {
        ExecContext.EnsureStack();
        switch (s)
        {
            case null:
                return after;
            case BBlock b:
                for (int n = b.Statements.Count - 1 ; n >= 0 ; n--)
                    after = live(b.Statements[n] , after , apply);
                return after;
            case BAssign { Target: BVar t } a:
                after &= ~bit(t.Symbol);
                if (apply)
                {
                    a.Value = take(a.Value , after , a.Value);
                    takeArguments(a.Value , after , a.Value);
                }
                return after | uses(a.Value);
            case BAssign a:
                if (apply)
                {
                    a.Value = take(a.Value , after , a.Target , a.Value);
                    takeArguments(a.Value , after , a.Target , a.Value);
                }
                return after | uses(a.Target) | uses(a.Value);
            case BExprStmt e:
                if (apply)
                    takeArguments(e.Expr , after , e.Expr);
                return after | uses(e.Expr);
            case BReturn { Value: BExpr v } r:
                if (apply)
                {
                    r.Value = take(v , 0 , v);
                    takeArguments(r.Value , 0 , r.Value);
                }
                return uses(v);
            case BReturn:
                return 0;
            case BThrow t:
                return uses(t.Value);
            case BIf i:
                return uses(i.Condition) | live(i.Then , after , apply) | live(i.Else , after , apply);
            case BBreak:
                return onBreak;
            case BContinue:
                return onContinue;
            case BWhile w:
                return loop(w.Body , after | uses(w.Condition) , after , 0 , apply);
            case BRepeat r:
                return uses(r.Count) | loop(r.Body , after , after , 0 , apply);
            case BFor f:
                return uses(f.Source) | loop(f.Body , after , after , bit(f.Variable) , apply);
            default:
                return ulong.MaxValue;
        }
    }

    ulong loop(BBlock body , ulong head , ulong after , ulong own , bool apply)
    {
        var (b , c) = (onBreak , onContinue);
        while (true)
        {
            (onBreak , onContinue) = (after , head);
            ulong next = head | live(body , head , false) & ~own;
            if (next == head)
                break;
            head = next;
        }
        if (apply)
        {
            (onBreak , onContinue) = (after , head);
            live(body , head , true);
        }
        (onBreak , onContinue) = (b , c);
        return head;
    }
}
