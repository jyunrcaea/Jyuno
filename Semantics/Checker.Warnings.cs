using Jyuno.Syntax;

namespace Jyuno.Semantics;

/// <summary>컴파일은 되지만 잘못 쓴 것 같은 코드의 경고</summary>
sealed partial class Checker
{
    // ---------- 오타로 생긴 지역 변수 ----------

    /// <summary>지금 검사하는 본문에서 이름에 처음 대입해서 만든 지역 변수와, 그 자리에서 보이는 이름</summary>
    List<(VariableSymbol Variable, Ctx Context)> created = new();

    /// <summary>
    /// 함수 안에서 <c>cuont = 5</c>는 새 지역 변수를 만드므로 전역 변수나 필드의 이름을 틀리게 써도 오류가 아님.
    /// 넣기만 하고 읽지 않는 새 변수의 이름이 그 자리에서 보이는 다른 변수와 비슷하면 경고
    /// </summary>
    void warnMistypedVariables(BBlock block , List<(VariableSymbol Variable, Ctx Context)> made)
    {
        if (made.Count == 0)
            return;
        var read = new HashSet<VariableSymbol>();
        var written = new HashSet<VariableSymbol>();
        void expression(BExpr e)
        {
            if (e is BVar v)
                read.Add(v.Symbol);
            BoundTree.Children(e , expression , l => statement(l.Block));
        }
        void statement(BStmt s)
        {
            if (s is BAssign { Target: BVar t } a)
            {
                written.Add(t.Symbol);
                expression(a.Value);
            }
            else
                BoundTree.Children(s , expression , statement);
        }
        statement(block);
        foreach (var (v, c) in made)
            // 람다를 여러번 검사하면 (오버로드를 고를 때) 버린 본문의 변수도 있음
            if (written.Contains(v) && !read.Contains(v) && !v.Name.StartsWith('_') && similarName(v , c) is string like)
                warning(c , v.Pos , $"'{v.Name}'은(는) 여기서 새로 만든 지역 변수인데 읽는 곳이 없습니다. '{like}'을(를) 쓰려던 것이 아닌지 확인하세요." , JyunoErrorCode.MistypedVariable);
    }

    /// <summary>그 자리에서 대입할수 있는 변수, 필드, 프로퍼티 가운데 이름이 비슷한 것</summary>
    string? similarName(VariableSymbol v , Ctx c)
    {
        IEnumerable<string> names()
        {
            for (var s = c.Scope ; s is not null ; s = s.Parent)
                foreach (var x in s.Vars.Values)
                    if (!x.Const && x.Name is not ("this" or "tmp"))
                        yield return x.Name;
            if (c.Owner is TypeSymbol owner)
                foreach (var name in owner.FieldMap.Keys.Concat(owner.Properties.Keys))
                    yield return name;
            for (var ns = c.Namespace ; ns is not null && ns != program.Root ; ns = ns.Parent)
                foreach (var x in ns.Members.Values)
                    if (x is VariableSymbol { Const: false })
                        yield return x.Name;
            foreach (var x in c.Unit.Root.Values)
                if (x is VariableSymbol { Const: false })
                    yield return x.Name;
        }
        return names().FirstOrDefault(n => n != v.Name && similar(n , v.Name));
    }

    /// <summary>대소문자만 다르거나 글자 하나를 넣고, 빼고, 바꾸고, 옆 글자와 자리를 바꾼 이름 (<c>x1</c>과 <c>x2</c>처럼 숫자만 다른 것은 아님)</summary>
    internal static bool similar(string a , string b)
    {
        if (string.Equals(a , b , StringComparison.OrdinalIgnoreCase))
            return true;
        if (a.Length > b.Length)
            (a, b) = (b, a);
        if (a.Length < 3 || b.Length - a.Length > 1)
            return false;
        int i = 0;
        while (i < a.Length && a[i] == b[i])
            i++;
        if (a.Length == b.Length)
        {
            if (string.CompareOrdinal(a , i + 1 , b , i + 1 , a.Length) == 0)
                return !char.IsDigit(a[i]) && !char.IsDigit(b[i]);
            return i + 1 < a.Length && a[i] == b[i + 1] && a[i + 1] == b[i] && string.CompareOrdinal(a , i + 2 , b , i + 2 , a.Length) == 0;
        }
        return !char.IsDigit(b[i]) && string.CompareOrdinal(a , i , b , i + 1 , b.Length) == 0;
    }

    // ---------- 부르지 않은 auto 함수의 이름 ----------

    /// <summary>
    /// auto 함수와 제네릭 함수는 부르는 곳의 타입으로 검사하므로, 한번도 부르지 않으면 본문을 보지 않음.
    /// 이름은 타입과 관계없이 찾을수 있으므로 없는 이름만 경고
    /// </summary>
    void warnUnknownNames(UnitInfo unit)
    {
        foreach (var f in program.Functions)
        {
            if (f.Unit != unit || f.Instances.Count > 0 || !f.Generic && f.TypeParams is null || f.Owner is { IsTemplate: true } || f.AccessType is { IsTemplate: true })
                continue;
            var body = new BodyInfo { Unit = unit , Return = PrimType.Object , Name = f.FullName };
            var scope = new Scope(null , body);
            var c = new Ctx { Body = body , Scope = scope , BodyScope = scope , Namespace = f.Namespace , Unit = unit , Owner = f.Owner };
            var names = new NameCollector();
            foreach (var p in f.Decl.Params)
                names.Declared.Add(p.Name);
            foreach (var p in f.Decl.TypeParams)
                names.Declared.Add(p.Name);
            names.Visit(f.Decl.Body);
            foreach (var n in names.Used)
            {
                bool known = !n.Global && names.Declared.Contains(n.Name)
                    || lookup(n.Name , c , n.Global , n.Pos , quiet: true) is not null
                    || n.Name is "List" or "Func" or "Action" or "Error" || program.Runtime.Registry.Names.ContainsKey(n.Name);
                if (!known)
                    warning(c , n.Pos , $"'{(n.Global ? "::" : "")}{n.Name}'이(가) 정의되지 않았습니다. ('{f.Name}'을(를) 부르는 곳이 없어서 나머지는 검사하지 않았습니다)" , JyunoErrorCode.UncheckedName);
            }
        }
    }

    /// <summary>함수 본문이 쓰는 이름과, 본문 어디서든 만드는 이름 (순서는 보지 않음)</summary>
    sealed class NameCollector
    {
        public readonly HashSet<string> Declared = new();
        public readonly List<NameExpr> Used = new();

        public void Visit(Stmt? s)
        {
            switch (s)
            {
                case AssignStmt a:
                    if (a.Target is NameExpr { Global: false } made && a.Op is null)
                        Declared.Add(made.Name);
                    else
                        visit(a.Target);
                    visit(a.Value);
                    break;
                case VarDeclStmt d: Declared.Add(d.Name); visit(d.Init); break;
                case ExprStmt e: visit(e.Expr); break;
                case ReturnStmt r: visit(r.Value); break;
                case ThrowStmt t: visit(t.Value); break;
                case BlockStmt b: foreach (var x in b.Statements) Visit(x); break;
                case IfStmt i: visit(i.Condition); Visit(i.Then); Visit(i.Else); break;
                case WhileStmt w: visit(w.Condition); Visit(w.Body); break;
                case RepeatStmt r: visit(r.Count); Visit(r.Body); break;
                case ForStmt f: Declared.Add(f.Variable); visit(f.Source); Visit(f.Body); break;
                case TtlStmt t: visit(t.Seconds); Visit(t.Body); break;
                case YieldStmt y: Visit(y.Body); break;
                case LockStmt l: visit(l.Target); Visit(l.Body); break;
                case TryStmt t:
                    if (t.CatchVariable is not null)
                        Declared.Add(t.CatchVariable);
                    Visit(t.Body);
                    Visit(t.Catch);
                    Visit(t.Finally);
                    break;
            }
        }

        void visit(Expr? e)
        {
            Execution.ExecContext.EnsureStack();
            switch (e)
            {
                case NameExpr n: Used.Add(n); break;
                case LambdaExpr l:
                    foreach (var p in l.Params)
                        Declared.Add(p.Name);
                    Visit(l.Body);
                    break;
                case InterpolatedExpr s: foreach (var h in s.Holes) visit(h.Value); break;
                case MemberExpr m: visit(m.Target); break;
                case IndexExpr x: visit(x.Target); all(x.Items); break;
                case ArrayCreationExpr a: all(a.Items); break;
                case SpreadExpr s: visit(s.Operand); break;
                case RangeExpr r: visit(r.Start); visit(r.End); break;
                case FromEndExpr f: visit(f.Operand); break;
                case CallExpr c: visit(c.Callee); all(c.Args); break;
                case FuncRefExpr f: visit(f.Target); break;
                case UnaryExpr u: visit(u.Operand); break;
                case BinaryExpr b: visit(b.Left); visit(b.Right); break;
                case ConditionalExpr c: visit(c.Condition); visit(c.WhenTrue); visit(c.WhenFalse); break;
                case CastExpr c: visit(c.Operand); break;
                case AsExpr a: visit(a.Operand); break;
                case NonNullExpr n: visit(n.Operand); break;
                case ListExpr l: all(l.Items); break;
                case DictExpr d: all(d.Keys); all(d.Values); break;
                // 케이스의 상수는 값의 enum에 따라 뜻이 달라질수 있으므로 보지 않음
                case SwitchExpr s:
                    visit(s.Value);
                    foreach (var k in s.Cases)
                        Visit(k.Body);
                    break;
            }
        }

        void all(IReadOnlyList<Expr> list)
        {
            foreach (var x in list)
                visit(x);
        }
    }
}
