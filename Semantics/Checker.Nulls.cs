using Jyuno.Syntax;

namespace Jyuno.Semantics;

/// <summary>
/// null 좁히기: null인지 확인한 자리부터는 <c>T?</c>를 <c>T</c>로 봅니다.
/// 변수는 다시 대입할 때까지 null이 될수 없으므로 그대로 읽고,
/// 필드와 프로퍼티는 그 사이에 부른 함수가 바꿀수도 있으므로 읽을 때 <c>x!</c>처럼 확인합니다 (null이면 실행 오류).
/// </summary>
sealed partial class Checker
{
    /// <summary>null인지 확인하는 자리: 변수, 또는 변수에서 시작하는 필드와 프로퍼티 (<c>a.Next.Name</c>이면 Path가 ".Next.Name")</summary>
    readonly record struct Place(VariableSymbol Root , string Path = "")
    {
        public bool IsVariable => Path.Length == 0;
        /// <summary>쓴 그대로의 경로 (<see cref="pathOf"/>). 변수면 null</summary>
        public string? FullPath => IsVariable ? null : Root.Name == "this" ? Path.Substring(1) : Root.Name + Path;
        /// <summary>경로의 맨 앞 이름</summary>
        public string Name => Root.Name == "this" && !IsVariable ? Members[0] : Root.Name;
        public string[] Members => IsVariable ? Array.Empty<string>() : Path.Substring(1).Split('.');
    }

    /// <summary>대입한 값이 null일수 없는 대입문 (방금 검사한 것)</summary>
    readonly HashSet<Stmt> nonNullAssigns = new();

    /// <summary>식이 가리키는 자리 (변수나 필드가 아니면 null)</summary>
    Place? placeOf(Expr e , Ctx c)
    {
        switch (e)
        {
            case NameExpr n:
                switch (lookup(n.Name , c , n.Global , n.Pos , quiet: true))
                {
                    case VariableSymbol v:
                        return new Place(v);
                    case FieldSymbol or ScriptPropertySymbol when lookupLocal("this" , c) is VariableSymbol self:
                        return new Place(self , "." + n.Name);
                    default:
                        return null;
                }
            case ThisExpr:
                return lookupLocal("this" , c) is VariableSymbol t ? new Place(t) : (Place?)null;
            case NonNullExpr nn:
                return placeOf(nn.Operand , c);
            case MemberExpr { NullConditional: false } m:
                if (placeOf(m.Target is BaseExpr ? new ThisExpr { Pos = m.Pos } : m.Target , c) is not Place p)
                    return null;
                p = new Place(p.Root , p.Path + "." + m.Name);
                return placeType(p) is null ? (Place?)null : p;
            default:
                return null;
        }
    }

    /// <summary>그 자리의 원래 타입 (그런 필드나 프로퍼티가 없으면 null)</summary>
    JType? placeType(Place p)
    {
        var type = p.Root.Type;
        foreach (var name in p.Members)
        {
            if (Unifier.UserOf(type) is not TypeSymbol t)
                return null;
            ensureResolved(t);
            if (t.FieldMap.TryGetValue(name , out var f))
                type = f.Type;
            else if (t.Properties.TryGetValue(name , out var property))
                type = property.Type;
            else
                return null;
        }
        return type;
    }

    // 문장이 그 자리의 값을 바꾸는지. 필드는 같은 경로로 대입할 때만 (C#처럼: 다른 이름으로 바꿨으면 읽을 때 확인해서 실행 오류)
    static bool assigns(Stmt s , Place p) => assigns(s , p.Name , p.FullPath);
    static bool lambdaAssigns(Expr? e , Place p) => lambdaAssigns(e , p.Name , p.FullPath);

    /// <summary>쓴 그대로의 경로 (<c>a.Next!.Next</c>는 "a.Next.Next", <c>this.Next</c>는 "Next"). 이름과 점이 아니면 null</summary>
    static string? pathOf(Expr e) => e switch {
        NameExpr n => n.Name,
        NonNullExpr nn => pathOf(nn.Operand),
        MemberExpr { Target: ThisExpr or BaseExpr } m => m.Name,
        MemberExpr m => pathOf(m.Target) is string left ? left + "." + m.Name : null,
        _ => null
    };

    // 조건이 참/거짓일 때 null이 아닌 자리 (x != null, x == null, a && b)
    (List<Place> whenTrue, List<Place> whenFalse) nullChecks(Expr cond , Ctx c)
    {
        var t = new List<Place>();
        var f = new List<Place>();
        if (readAsCall(cond))
            return (t, f);
        switch (cond)
        {
            case BinaryExpr { Op: BinaryOp.Ne or BinaryOp.Eq } b:
            {
                Expr? other = b.Right is LiteralExpr { Kind: LiteralKind.Null } ? b.Left : b.Left is LiteralExpr { Kind: LiteralKind.Null } ? b.Right : null;
                if (other is not null && placeOf(other , c) is Place p)
                    (b.Op == BinaryOp.Ne ? t : f).Add(p);
                break;
            }
            case BinaryExpr { Op: BinaryOp.AndAlso } and:
                t.AddRange(nullChecks(and.Left , c).whenTrue);
                t.AddRange(nullChecks(and.Right , c).whenTrue);
                break;
            case BinaryExpr { Op: BinaryOp.OrElse } or:
                f.AddRange(nullChecks(or.Left , c).whenFalse);
                f.AddRange(nullChecks(or.Right , c).whenFalse);
                break;
            case UnaryExpr { Op: UnaryOp.Not } not:
                var inner = nullChecks(not.Operand , c);
                t.AddRange(inner.whenFalse);
                f.AddRange(inner.whenTrue);
                break;
        }
        return (t, f);
    }

    Ctx narrow(Ctx c , List<Place> places , Stmt body)
    {
        if (places.Count == 0)
            return c;
        var n = c.Copy();
        foreach (var p in places)
            narrowPlace(n , p , assigns(body , p) , body is BlockStmt || body is IfStmt i && !lambdaAssigns(i.Condition , p));
        return n;
    }

    /// <summary>조건이 null인지 확인한 자리들을 그 안의 블록에 알림 (<see cref="Ctx.NullChecked"/>)</summary>
    Ctx insideCheck(Ctx c , Expr condition)
    {
        var places = new List<Place>();
        mentioned(condition , c , places);
        if (places.Count == 0)
            return c;
        var n = c.Copy();
        n.NullChecked = c.NullChecked is null ? new(places) : new(c.NullChecked.Concat(places));
        return n;
    }

    // 조건 안에서 null과 비교하는 자리 모두
    void mentioned(Expr condition , Ctx c , List<Place> places)
    {
        if (readAsCall(condition))
            return;
        switch (condition)
        {
            case BinaryExpr { Op: BinaryOp.AndAlso or BinaryOp.OrElse } b:
                mentioned(b.Left , c , places);
                mentioned(b.Right , c , places);
                break;
            case UnaryExpr { Op: UnaryOp.Not } not:
                mentioned(not.Operand , c , places);
                break;
            default:
                var (t, f) = nullChecks(condition , c);
                places.AddRange(t);
                places.AddRange(f);
                break;
        }
    }

    /// <summary>식 안에서만 좁힘 (<c>x != null &amp;&amp; x.V</c>, <c>x != null ? x.V : 0</c>)</summary>
    Ctx narrowExpr(Ctx c , List<Place> places)
    {
        if (places.Count == 0)
            return c;
        var n = c.Copy();
        n.Narrowed = c.Narrowed is null ? new() : new(c.Narrowed);
        foreach (var p in places)
            if (placeType(p) is JType type && nonNull(type) is JType inner)
                n.Narrowed[p] = inner;
        return n;
    }

    /// <param name="reassigned">좁힌 곳 안에서 그 자리에 대입함: 대입하는 문장까지만 좁힘 (<see cref="forgetAssigned"/>)</param>
    /// <param name="flows">대입하는 문장을 만나면 좁히기를 그만둘수 있는 곳 (블록)</param>
    void narrowPlace(Ctx c , Place p , bool reassigned , bool flows)
    {
        // 타입이 아직 정해지지 않은 변수는 대입이 타입을 정할수 있으므로 건드리지 않음
        if (placeType(p) is not JType type || reassigned && (!flows || type.Find() is not NullableType) || nonNull(type) is not JType inner)
            return;
        c.Narrowed = c.Narrowed is null ? new() : new(c.Narrowed);
        c.Narrowed[p] = inner;
        if (reassigned)
            c.Reassigned = c.Reassigned is null ? new() { p } : new(c.Reassigned) { p };
        else if (c.Reassigned?.Contains(p) == true)
        {
            c.Reassigned = new(c.Reassigned);
            c.Reassigned.Remove(p);
        }
    }

    /// <summary>
    /// 좁힌 자리에 대입하는 문장부터는 원래 타입으로. <c>n = n.Next</c>처럼 바로 대입하는 문장의 오른쪽은 대입하기 전이므로 좁힌 그대로이고,
    /// 대입한 값이 null일수 없으면 그 뒤에도 좁힌 그대로
    /// </summary>
    void forgetAssigned(Stmt stmt , Ctx c , bool after)
    {
        if (c.Narrowed is null || c.Narrowed.Count == 0)
            return;
        List<Place>? gone = null;
        foreach (var p in c.Narrowed.Keys)
        {
            // if는 조건을 보고 나서 한쪽만 실행하므로, 좁힌 채로 검사하고 (안의 블록에서 차례로 그만둠) 끝난 뒤에 정함
            bool plain = stmt switch {
                AssignStmt { Target: NameExpr or MemberExpr } a => !lambdaAssigns(a.Value , p) && !lambdaAssigns(a.Target , p),
                IfStmt i => !conditionAssigns(i , p),
                _ => false
            };
            if (plain == after && assigns(stmt , p) && !(plain && nonNullAfter(stmt , p , true , c)))
                (gone ??= new()).Add(p);
        }
        if (gone is null)
            return;
        c.Narrowed = new(c.Narrowed);
        foreach (var p in gone)
            c.Narrowed.Remove(p);
    }

    static bool conditionAssigns(IfStmt i , Place p) => lambdaAssigns(i.Condition , p) || i.Else is IfStmt rest && conditionAssigns(rest , p);

    // 바로 그 자리에 null일수 없는 값을 대입하는 문장인지 (이미 검사한 문장)
    bool assignsNonNull(Stmt stmt , Place p , Ctx c) => stmt is AssignStmt a && nonNullAssigns.Contains(a) && placeOf(a.Target , c) == p;

    /// <summary>
    /// 문장이 끝나고 같은 블록의 다음 문장으로 왔으면 null이 아닌 자리를 좁힘:
    /// <c>if x == null { return }</c>, <c>if x == null { x = 값 }</c>, <c>while x == null { }</c>, <c>x ??= 값</c>
    /// </summary>
    void narrowRest(Stmt stmt , Ctx c , IReadOnlyList<Stmt> statements , int next)
    {
        IEnumerable<Place> proven;
        switch (stmt)
        {
            case IfStmt i:
            {
                var all = new List<Place>();
                checkedIn(i , c , all);
                proven = all.Distinct().Where(p => nonNullAfter(i , p , false , c));
                break;
            }
            case WhileStmt w when !hasBreak(w.Body.Statements):
                proven = nullChecks(w.Condition , c).whenFalse.Distinct();
                break;
            case AssignStmt a when nonNullAssigns.Contains(a) && placeOf(a.Target , c) is Place target
                && (a.Op == BinaryOp.Coalesce || a == checkedInit || c.NullChecked?.Contains(target) == true):
                proven = new[] { target };
                break;
            case VarDeclStmt d when d == checkedInit && lookup(d.Name , c , false , d.Pos , quiet: true) is VariableSymbol v:
                proven = new[] { new Place(v) };
                break;
            default:
                return;
        }
        foreach (var p in proven.ToList())
            if (c.Narrowed?.ContainsKey(p) != true)
                narrowPlace(c , p , statements.Skip(next).Any(s => assigns(s , p)) , flows: true);
    }

    // if와 이어진 else if의 조건들이 null인지 확인하는 자리
    void checkedIn(IfStmt i , Ctx c , List<Place> places)
    {
        mentioned(i.Condition , c , places);
        if (i.Else is IfStmt rest)
            checkedIn(rest , c , places);
    }

    /// <summary>문장이 끝나고 다음 문장으로 왔을 때 그 자리가 null이 아닌지 (<paramref name="before"/>: 문장 앞에서 null이 아니었는지)</summary>
    bool nonNullAfter(Stmt stmt , Place p , bool before , Ctx c)
    {
        switch (stmt)
        {
            case AssignStmt a when assignsNonNull(a , p , c) && !lambdaAssigns(a.Value , p) && !lambdaAssigns(a.Target , p):
                return true;
            case IfStmt i when !lambdaAssigns(i.Condition , p):
            {
                var (whenTrue, whenFalse) = nullChecks(i.Condition , c);
                return (leaves(i.Then) || nonNullAfter(i.Then , p , before || whenTrue.Contains(p) , c))
                    && (i.Else is null ? before || whenFalse.Contains(p) : leaves(i.Else) || nonNullAfter(i.Else , p , before || whenFalse.Contains(p) , c));
            }
            // 이름이 같은 지역 변수를 선언하는 블록이면 그 안의 이름은 다른 변수
            case BlockStmt b when !b.Statements.Any(s => s is VarDeclStmt d && d.Name == p.Name):
                foreach (var s in b.Statements)
                    before = nonNullAfter(s , p , before , c);
                return before;
            default:
                return before && !assigns(stmt , p);
        }
    }

    // ---------- 좁힌 값 읽기 ----------

    /// <summary>null인지 확인한 필드나 프로퍼티를 읽은 값이면 <c>x!</c>처럼 (변수는 읽는 자리에서 바로 좁힘)</summary>
    BExpr narrowMember(BExpr read , Expr e , Ctx c)
    {
        if (c.Narrowed is null || read is BError || read.Type.Find() is not NullableType
            || placeOf(e , c) is not Place { IsVariable: false } p || !c.Narrowed.TryGetValue(p , out var inner))
            return read;
        return new BConvert { Operand = read , Type = inner , Kind = ConvKind.NonNull , Narrowed = true , Pos = e.Pos };
    }

    /// <summary>그 식의 자리를 좁히지 않고 검사 (<c>x!</c>의 x: 함수 값이면 부르지 않고 그 뒤의 인자로 부르도록)</summary>
    Ctx withoutNarrowing(Expr e , Ctx c)
    {
        if (c.Narrowed is null || placeOf(e , c) is not Place p || !c.Narrowed.ContainsKey(p))
            return c;
        var n = c.Copy();
        n.Narrowed = new(c.Narrowed);
        n.Narrowed.Remove(p);
        return n;
    }

    /// <summary>null을 받을수 있는 곳(<c>== null</c>, <c>??</c>, <c>?.</c>, <c>T?</c> 자리)에 쓴 좁힌 필드: 확인하지 않고 원래 값 그대로</summary>
    static BExpr unnarrow(BExpr x) => x is BConvert { Narrowed: true , Kind: ConvKind.NonNull } n ? n.Operand : x;

    /// <summary>
    /// 좁힌 필드로 타입이 정해지는 변수 (<c>cur = list.Head</c>): 변수의 타입은 필드의 타입 그대로 <c>T?</c>이고, 다시 대입할 때까지 좁힘
    /// (<c>cur = cur.Next</c>를 쓸수 있도록)
    /// </summary>
    BExpr keepNullable(BExpr value , JType target , Stmt stmt)
    {
        if (value is not BConvert { Narrowed: true , Kind: ConvKind.NonNull } n || target.Find() is not TypeVar t || !Unifier.Unify(t , n.Operand.Type))
            return value;
        checkedInit = stmt;
        nonNullAssigns.Add(stmt);
        n.Narrowed = false; // null인지 확인한 값을 넣음
        return new BConvert { Operand = n , Type = n.Operand.Type , Pos = n.Pos };
    }

    /// <summary>좁힌 필드로 타입이 정해진 변수를 만든 문장 (방금 검사한 것)</summary>
    Stmt? checkedInit;

    /// <summary>값이 null일수 없는지 (모르면 false)</summary>
    static bool neverNull(BExpr x) => x is BLiteral lit ? lit.Kind != LiteralKind.Null
        : x is not BError && x.Type.Find() is not (TypeVar or NullableType or PrimType { Kind: Prim.Object });

    // null 가능 타입의 안쪽 타입 (아직 변수인데 null이 들어온 적이 있으면 T?로 정함)
    static JType? nonNull(JType type)
    {
        var t = type.Find();
        if (t is NullableType n)
            return n.Inner;
        if (t is TypeVar { Nullable: true } v)
        {
            var inner = new TypeVar(v.Kind) { Min = v.Min , Max = v.Max };
            v.Nullable = false;
            var kind = v.Kind;
            v.Kind = VarKind.Any;
            if (Unifier.Unify(v , new NullableType(inner)))
                return inner;
            v.Nullable = true;
            v.Kind = kind;
        }
        return null;
    }
}
