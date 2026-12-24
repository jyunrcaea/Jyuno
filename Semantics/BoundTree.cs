namespace Jyuno.Semantics;

/// <summary>마무리가 끝난 트리를 도는 도구</summary>
static class BoundTree
{
    /// <summary>식의 바로 아래 식 (계산하는 순서). 람다의 본문은 <paramref name="lambda"/>로</summary>
    public static void Children(BExpr e , Action<BExpr> visit , Action<BLambda>? lambda = null)
    {
        switch (e)
        {
            case BUnary u: visit(u.Operand); break;
            case BBinary b: visit(b.Left); visit(b.Right); break;
            case BConditional c: visit(c.Condition); visit(c.WhenTrue); visit(c.WhenFalse); break;
            case BConvert c: visit(c.Operand); break;
            case BCall c:
                if (c.Target is not null)
                    visit(c.Target);
                foreach (var a in c.Args)
                    visit(a);
                break;
            case BNew n:
                foreach (var a in n.Args)
                    visit(a);
                break;
            case BField f: visit(f.Target); break;
            case BCopy c: visit(c.Operand); break;
            case BTrack t: visit(t.Operand); break;
            case BSlice s: visit(s.Operand); break;
            case BAs a: visit(a.Operand); break;
            case BLambda l: lambda?.Invoke(l); break;
            case BMember m: visit(m.Target); break;
            case BIndex i: visit(i.Target); visit(i.Index); break;
            case BList l:
                foreach (var x in l.Items)
                    visit(x);
                break;
            case BLet l: visit(l.Value); visit(l.Body); break;
            case BThrowValue t: visit(t.Value); break;
            case BSwitchValue s:
                visit(s.Operand);
                foreach (var x in s.Cases)
                    visit(x);
                break;
        }
    }

    /// <summary>문장의 바로 아래 식과 문장</summary>
    public static void Children(BStmt s , Action<BExpr> expr , Action<BStmt> stmt)
    {
        void e(BExpr? x) { if (x is not null) expr(x); }
        void b(BStmt? x) { if (x is not null) stmt(x); }
        switch (s)
        {
            case BBlock x: foreach (var i in x.Statements) stmt(i); break;
            case BExprStmt x: e(x.Expr); break;
            case BAssign x: e(x.Target); e(x.Value); break;
            case BIf x: e(x.Condition); b(x.Then); b(x.Else); break;
            case BWhile x: e(x.Condition); b(x.Body); break;
            case BRepeat x: e(x.Count); b(x.Body); break;
            case BFor x: e(x.Source); b(x.Body); break;
            case BReturn x: e(x.Value); break;
            case BThrow x: e(x.Value); break;
            case BTry x: b(x.Body); b(x.Catch); b(x.Finally); break;
            case BTtl x: e(x.Seconds); b(x.Body); break;
            case BYield x: b(x.Body); break;
            case BLock x: e(x.Target); b(x.Body); break;
            case BImport x: e(x.Path); break;
        }
    }

    /// <summary>문장 안의 모든 식 (람다의 본문 안은 lambda가 true)</summary>
    public static void Walk(BStmt s , Action<BExpr , bool> visit , bool lambda = false)
    {
        void expr(BExpr e , bool inside)
        {
            visit(e , inside);
            Children(e , x => expr(x , inside) , l => Walk(l.Block , visit , true));
        }
        Children(s , e => expr(e , lambda) , x => Walk(x , visit , lambda));
    }

    /// <summary>
    /// 자기 파일의 최상위 코드만 쓰는 전역 변수: 함수, 람다, 다른 파일이 보지 않으므로 지역 변수로 둘수 있음
    /// </summary>
    /// <param name="visible">호스트 함수가 실행 중에 전역 변수를 볼수 있음 (<see cref="Script.GetGlobal"/>): 호스트를 부르면 지역 변수로 두지 않음</param>
    public static HashSet<VariableSymbol> PrivateGlobals(ScriptProgram program , IEnumerable<UnitInfo> units , bool visible = false)
    {
        bool hidden = false;
        var owner = new Dictionary<VariableSymbol , UnitInfo>();
        var shared = new HashSet<VariableSymbol>();
        var globals = new HashSet<VariableSymbol>(program.Globals);
        void see(BExpr e , UnitInfo? unit , bool lambda)
        {
            if (visible && e is BCall { Overload.Host: true } or BProperty { Symbol.IsConstant: false } or BFuncValue { Overload.Host: true })
                hidden = true;
            if (e is not BVar { Symbol: var v } || !globals.Contains(v))
                return;
            if (unit is null || lambda || owner.TryGetValue(v , out var u) && u != unit)
                shared.Add(v);
            else
                owner[v] = unit;
        }
        foreach (var unit in units)
            if (unit.Block is not null)
                Walk(unit.Block , (e , lambda) => see(e , unit , lambda));
        foreach (var f in program.Instances)
            Walk(f.Block , (e , _) => see(e , null , false));
        if (hidden)
            return new HashSet<VariableSymbol>();
        return new HashSet<VariableSymbol>(owner.Where(p => p.Key.Unit == p.Value && !shared.Contains(p.Key)).Select(p => p.Key));
    }
}
