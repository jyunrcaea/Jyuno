using Jyuno.Syntax;

namespace Jyuno.Semantics;

sealed partial class Checker
{
    static string opText(BinaryOp op) => op switch {
        BinaryOp.Add => "+", BinaryOp.Sub => "-", BinaryOp.Mul => "*", BinaryOp.Div => "/", BinaryOp.Rem => "%",
        BinaryOp.Shl => "<<", BinaryOp.Shr => ">>", BinaryOp.Lt => "<", BinaryOp.Gt => ">", BinaryOp.Le => "<=",
        BinaryOp.Ge => ">=", BinaryOp.Eq => "==", BinaryOp.Ne => "!=", BinaryOp.And => "&", BinaryOp.Or => "|",
        BinaryOp.Xor => "^", BinaryOp.AndAlso => "&&", BinaryOp.OrElse => "||", BinaryOp.Coalesce => "??", _ => "?"
    };

    /// <summary>
    /// <c>Even n &amp;&amp; n > 2</c>는 <c>Even (n &amp;&amp; n > 2)</c>: 연산자가 인자 안에 들어가서 타입이 맞지 않으면 호출을 괄호로 묶으라고 알림
    /// </summary>
    void hintLoose(CallExpr call , int before)
    {
        int at = errors.FindIndex(before , e => e.Message.Contains("바꿀수 없습니다") || e.Message.Contains("맞지 않습니다") || e.Message.Contains("넣을수 없습니다") || e.Message.Contains("쓸수 없습니다"));
        if (at < 0 || errors[at].Message.Contains("괄호로 감싸세요"))
            return;
        // 'F a || b && c'에서 바깥쪽 연산자
        string op = call.Loose is BinaryExpr b ? opText(b.Op) : "?";
        string name = call.Callee switch { NameExpr n => n.Name , MemberExpr m => m.Name , _ => "F" };
        errors[at] = errors[at].With($" ('{op}'까지 '{name}'의 인자로 읽었습니다. 호출 결과에 연산하려면 '({name} x) {op} ...'처럼 호출을 괄호로 감싸세요)");
    }

    static string unaryKey(UnaryOp op) => op switch { UnaryOp.Negate => "-x" , UnaryOp.Complement => "~x" , UnaryOp.Not => "!x" , _ => "+x" };

    BExpr bindUnary(UnaryExpr u , Ctx c)
    {
        if (u.Op == UnaryOp.Not)
        {
            // !x: 스크립트의 operator!가 있고 x가 클래스나 구조체일 때만
            if (program.Operators.ContainsKey("!x"))
            {
                var operand = bindExpr(u.Operand , c);
                if (operand.Type.Find() is UserType && scriptOperator("!x" , new[] { operand } , c , u.Pos) is BExpr notOp)
                    return notOp;
                return new BUnary { Op = u.Op , Operand = coerce(operand , PrimType.Bool , c , u.Operand.Pos , "'!'의 피연산자") , Type = PrimType.Bool };
            }
            return new BUnary { Op = u.Op , Operand = condition(u.Operand , c) , Type = PrimType.Bool };
        }
        var x = bindExpr(u.Operand , c);
        var t = x.Type.Find();
        if (t is UserType && scriptOperator(unaryKey(u.Op) , new[] { x } , c , u.Pos) is BExpr scriptOp)
            return scriptOp;
        if (t is ClrType && libraryOperator(u.Op switch { UnaryOp.Negate => "-x" , UnaryOp.Complement => "~x" , _ => "+x" } , new[] { x } , c , u.Pos) is BExpr userOp)
            return userOp;
        // C처럼 bool은 int로 (-true 는 -1, ~true 는 -2, 관대)
        if (lenient && t is PrimType { Kind: Prim.Bool })
        {
            x = boolToInt(x , x.Pos);
            t = PrimType.Int;
        }
        var inner = Unifier.Underlying(t);
        bool lifted = t is NullableType;
        if (inner is TypeVar v)
        {
            var kind = u.Op == UnaryOp.Complement ? VarKind.Integral : VarKind.Numeric;
            if (!Unifier.Unify(v , new TypeVar(kind)))
                error(c , u.Pos , $"'{v.Show()}'에는 이 연산자를 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
            return new BUnary { Op = u.Op , Operand = x , Type = t , Unchecked = c.Unchecked };
        }
        if (inner is PrimType p && Unifier.PromoteUnary(p) is PrimType r)
        {
            if (u.Op == UnaryOp.Negate && p.Kind == Prim.ULong)
                error(c , u.Pos , "ulong에는 단항 -를 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
            else if (u.Op == UnaryOp.Complement && !r.IsIntegral && !r.IsBigInt)
                error(c , u.Pos , $"'{p.Show()}'에는 ~를 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
            if (u.Op == UnaryOp.Negate && r.Kind == Prim.UInt)
                r = PrimType.Long;
            return new BUnary { Op = u.Op , Operand = x , Type = lifted ? new NullableType(r) : r , Unchecked = c.Unchecked };
        }
        if (x is not BError)
            error(c , u.Pos , $"'{t.Show()}'에는 이 연산자를 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
        return new BUnary { Op = u.Op , Operand = x , Type = t };
    }

    BExpr bindBinary(BinaryExpr b , Ctx c , JType? expected = null)
    {
        switch (b.Op)
        {
            case BinaryOp.AndAlso:
            case BinaryOp.OrElse:
            {
                var left = condition(b.Left , c);
                // a != null && a.X: 오른쪽에서는 a가 null이 아님
                var (wt, wf) = nullChecks(b.Left , c);
                var right = condition(b.Right , narrowExpr(c , b.Op == BinaryOp.AndAlso ? wt : wf));
                return new BBinary { Op = b.Op , Left = left , Right = right , Type = PrimType.Bool , Pos = b.Pos };
            }
            case BinaryOp.Coalesce:
                return bindCoalesce(bindExpr(b.Left , c) , bindExpr(b.Right , c) , c , b.Pos , wider: true , expected);
        }
        var l = bindExpr(b.Left , c);
        var r = bindExpr(b.Right , c);
        if (isNullLiteral(r))
            l = unnarrow(l);
        else if (isNullLiteral(l))
            r = unnarrow(r);
        return binaryOp(b.Op , l , r , c , b.Pos);
    }

    static bool isNullLiteral(BExpr e) => e is BLiteral { Kind: LiteralKind.Null };

    BExpr binaryOp(BinaryOp op , BExpr l , BExpr r , Ctx c , SourcePos pos)
    {
        var node = new BBinary { Op = op , Left = l , Right = r , Pos = pos , Unchecked = c.Unchecked };
        if (l is BError || r is BError)
        {
            node.Type = op is BinaryOp.Lt or BinaryOp.Gt or BinaryOp.Le or BinaryOp.Ge or BinaryOp.Eq or BinaryOp.Ne ? PrimType.Bool : new TypeVar();
            return node;
        }
        if (Unifier.IsVoid(l.Type) || Unifier.IsVoid(r.Type))
        {
            string hint = Unifier.IsVoid(l.Type) && l is BCall && op == BinaryOp.Sub
                ? " (음수를 인자로 넘기려면 'F -1'처럼 '-'를 숫자에 붙여 쓰세요. 'F - 1'은 뺄셈입니다)" : "";
            error(c , pos , "반환값이 없는 함수의 결과에는 연산자를 쓸수 없습니다." + hint , JyunoErrorCode.InvalidOperator);
            node.Type = new TypeVar();
            return node;
        }
        var lt = l.Type.Find();
        var rt = r.Type.Find();
        // 스크립트가 선언한 연산자 (Vec2 operator+). != 만 없으면 ==의 반대
        if ((lt is UserType || rt is UserType) && program.Operators.Count > 0 && !isNullLiteral(l) && !isNullLiteral(r))
        {
            if (scriptOperator(opText(op) , new[] { l , r } , c , pos) is BExpr scriptOp)
                return scriptOp;
            if (op == BinaryOp.Ne && scriptOperator("==" , new[] { l , r } , c , pos) is BExpr eqOp)
                return new BUnary { Op = UnaryOp.Not , Operand = coerce(eqOp , PrimType.Bool , c , pos , "'=='의 결과") , Type = PrimType.Bool , Pos = pos };
        }
        // 라이브러리 타입의 연산자 (TimeSpan + TimeSpan 등). 문자열 잇기가 먼저
        if ((lt is ClrType || rt is ClrType) && !(op == BinaryOp.Add && (Unifier.IsString(lt) || Unifier.IsString(rt)))
            && libraryOperator(opText(op) , new[] { l , r } , c , pos) is BExpr userOp)
            return userOp;
        switch (op)
        {
            case BinaryOp.Add when Unifier.IsString(lt) || Unifier.IsString(rt):
                node.Type = PrimType.String;
                return node;
            case BinaryOp.Add:
            case BinaryOp.Sub:
            case BinaryOp.Mul:
            case BinaryOp.Div:
            case BinaryOp.Rem:
                arithmeticOperands(node , bools: true);
                node.Type = numeric(op , node.Left , node.Right , c , pos);
                return node;
            case BinaryOp.Lt:
            case BinaryOp.Gt:
            case BinaryOp.Le:
            case BinaryOp.Ge:
                arithmeticOperands(node , bools: true);
                numeric(op , node.Left , node.Right , c , pos);
                node.Type = PrimType.Bool;
                return node;
            case BinaryOp.Eq:
            case BinaryOp.Ne:
                arithmeticOperands(node , bools: false);
                equality(node.Left , node.Right , c , pos);
                node.Type = PrimType.Bool;
                return node;
            case BinaryOp.And:
            case BinaryOp.Or:
            case BinaryOp.Xor:
                // bool과 숫자가 섞이면 C처럼 bool을 int로 바꿔 비트 연산 (true & 2 는 0)
                if (arithmeticOperands(node , bools: false))
                {
                    node.Type = numeric(op , node.Left , node.Right , c , pos , integral: true);
                    return node;
                }
                if (Unifier.IsBool(lt) || Unifier.IsBool(rt) || Unifier.Underlying(lt) is PrimType { Kind: Prim.Bool } || Unifier.Underlying(rt) is PrimType { Kind: Prim.Bool })
                {
                    node.Left = coerce(l , Unifier.Underlying(lt) is PrimType { Kind: Prim.Bool } && lt is NullableType ? lt : PrimType.Bool , c , pos , $"'{opText(op)}'의 왼쪽");
                    node.Right = coerce(r , Unifier.Underlying(rt) is PrimType { Kind: Prim.Bool } && rt is NullableType ? rt : PrimType.Bool , c , pos , $"'{opText(op)}'의 오른쪽");
                    node.Type = lt is NullableType || rt is NullableType ? new NullableType(PrimType.Bool) : PrimType.Bool;
                    return node;
                }
                node.Type = numeric(op , node.Left , node.Right , c , pos , integral: true);
                return node;
            case BinaryOp.Shl:
            case BinaryOp.Shr:
            {
                if (lenient && lt is PrimType { Kind: Prim.Bool })
                {
                    node.Left = boolToInt(l , l.Pos);
                    lt = PrimType.Int;
                }
                var lu = Unifier.Underlying(lt);
                if (lu is TypeVar lv)
                {
                    if (!Unifier.Unify(lv , new TypeVar(VarKind.Integral)))
                        error(c , pos , "비트 이동의 왼쪽은 정수여야 합니다." , JyunoErrorCode.InvalidOperator);
                    node.Type = lt;
                }
                else if (lu is PrimType p && (p.IsIntegral || p.IsBigInt) || lu is PrimType { Kind: Prim.Char })
                {
                    if (lt is NullableType && ((PrimType)lu).IsBigInt)
                        error(c , pos , "null일수 있는 bigint에는 비트 이동을 쓸수 없습니다. null을 먼저 확인하세요." , JyunoErrorCode.NullableValue);
                    var promoted = Unifier.PromoteUnary((PrimType)lu)!;
                    node.Type = lt is NullableType ? new NullableType(promoted) : promoted;
                }
                else
                {
                    error(c , pos , $"'{lt.Show()}'에는 비트 이동을 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
                    node.Type = lt;
                }
                node.Right = coerce(r , PrimType.Int , c , pos , "비트 이동의 칸 수");
                return node;
            }
        }
        error(c , pos , "알수 없는 연산자입니다.");
        node.Type = new TypeVar();
        return node;
    }

    /// <summary>
    /// 스크립트의 연산자 오버로드 중 피연산자의 타입에 맞는 것 (같은 타입이 암시적 변환보다 먼저). 없으면 null
    /// </summary>
    BExpr? scriptOperator(string key , BExpr[] operands , Ctx c , SourcePos pos)
    {
        var best = pickOperator(key , operands.Select(o => o.Type.Find()).ToArray() , out bool ambiguous);
        if (best is null)
            return null;
        if (ambiguous)
            error(c , pos , $"'{best.Name}' 중 ({string.Join(", " , operands.Select(o => o.Type.Find().Show()))})에 맞는 것이 여럿입니다." , JyunoErrorCode.Ambiguous);
        return callScript(best , operands.Select(o => (Expr)new PreboundExpr { Bound = o , Pos = o.Pos }).ToList() , c , pos , null);
    }

    /// <summary>피연산자의 타입에 가장 맞는 연산자 오버로드 (없으면 null)</summary>
    FunctionSymbol? pickOperator(string key , JType[] operands , out bool ambiguous)
    {
        ambiguous = false;
        if (!program.Operators.TryGetValue(key , out var list))
            return null;
        FunctionSymbol? best = null;
        int bestScore = -1;
        foreach (var f in list.ToList())
        {
            if (f.Decl.Params.Count != operands.Length || !validOperator(f , list))
                continue;
            int score = 0;
            for (int i = 0 ; i < operands.Length && score >= 0 ; i++)
            {
                var a = operands[i];
                var p = f.DeclaredParams[i]!;
                score = Unifier.SameType(a , p) ? score + 2
                    : a is TypeVar tv ? (Unifier.KindAccepts(tv , p) ? score + 1 : -1)
                    : implicitConversion(a , p) ? score + 1 : -1;
            }
            if (score < 0)
                continue;
            if (score > bestScore)
            {
                best = f;
                bestScore = score;
                ambiguous = false;
            }
            else if (score == bestScore)
                ambiguous = true;
        }
        return best;
    }

    /// <summary>
    /// 라이브러리가 객체를 비교하고 글로 바꿀 때 쓰는 연산자와 메서드를 타입마다 찾아 둠.
    /// 연산자는 타입보다 나중에 선언할수도 있으므로 (REPL, import) 파일을 검사할 때마다 다시 찾음
    /// </summary>
    void bindObjectMethods(UnitInfo unit)
    {
        for (int i = 0 ; i < program.Types.Count ; i++)
        {
            var t = program.Types[i];
            // 이 파일을 import한 파일의 타입은 아직 정할수 없음 (그 파일을 다 검사한 뒤에)
            if (t.IsTemplate || t.Unit != unit && !t.Unit.Checked)
                continue;
            ensureResolved(t);
            t.Equality = between("==" , t);
            t.Less = between("<" , t);
            if (t.IsInterface)
                continue;
            t.Hash = own(t , "GetHashCode" , PrimType.Int);
            t.Text = own(t , "ToString" , PrimType.String);
        }

        // 이 타입의 값 두개를 받고 bool을 돌려주는 연산자
        FunctionInstance? between(string op , TypeSymbol t)
        {
            var f = pickOperator(op , new JType[] { t.Type , t.Type } , out bool ambiguous);
            if (f is null || ambiguous || f.DeclaredReturn?.Find() is not PrimType { Kind: Prim.Bool })
                return null;
            return f.Instances.Count > 0 ? f.Instances[0] : getInstance(f , Array.Empty<JType>() , rootCtx(unit) , f.Decl.Pos);
        }

        // 인자가 없는 public 메서드 (부모 것이나 다시 정의한 것)
        FunctionInstance? own(TypeSymbol t , string name , PrimType returns)
        {
            if (!t.Methods.TryGetValue(name , out var m) || m.Private || m.Generic || m.Slot < 0 || m.Property is not null || m.Decl.Params.Count > 0
                || m.DeclaredReturn is null || !Unifier.SameType(m.DeclaredReturn , returns))
                return null;
            return m.Instances.Count > 0 ? m.Instances[0] : getInstance(m , Array.Empty<JType>() , rootCtx(unit) , m.Decl.Pos);
        }
    }

    /// <summary>
    /// 라이브러리 타입(<see cref="ClrType"/>) 값의 연산자 (<see cref="Library.JyunoOperatorAttribute"/>나 호스트 타입의 .NET 연산자).
    /// 없으면 null. != 만 없으면 ==의 반대
    /// </summary>
    BExpr? libraryOperator(string op , BExpr[] operands , Ctx c , SourcePos pos)
    {
        var table = program.Runtime.Registry.Operators;
        if (table.Count == 0)
            return null;
        var args = operands.Select(o => (Expr)new PreboundExpr { Bound = o , Pos = o.Pos }).ToList();
        // 받을수 있는 오버로드가 없으면 기본 연산 (object == DateTime 등)
        bool usable(LibraryFunctionSymbol f) =>
            f.Overloads.Any(o => !o.Variadic && o.Parameters.Length == operands.Length && applicable(o , operands , args) >= 0);
        LibraryFunctionSymbol? found = find(op);
        if (found is not null && !usable(found))
            found = null;
        if (found is null && op == "!=" && find("==") is LibraryFunctionSymbol eq && usable(eq))
        {
            var call = callLibrary(eq , args , c , pos , null);
            return new BUnary { Op = UnaryOp.Not , Operand = call , Type = PrimType.Bool , Pos = pos };
        }
        if (found is null)
            return null;
        return callLibrary(found , args , c , pos , null);

        LibraryFunctionSymbol? find(string op)
        {
            LibraryFunctionSymbol? result = null;
            foreach (var x in operands)
            {
                var t = x.Type.Find();
                if (t is not ClrType)
                    continue;
                foreach (var key in extensionKeys(t))
                {
                    if (!table.TryGetValue((key, op) , out var sym))
                        continue;
                    result ??= new LibraryFunctionSymbol { Name = sym.Name , FullName = sym.FullName };
                    foreach (var o in sym.Overloads)
                        if (!result.Overloads.Any(e => e.Method == o.Method))
                            result.Overloads.Add(o);
                }
            }
            return result;
        }
    }

    /// <summary>
    /// C처럼 숫자 연산의 피연산자를 맞춤: bool은 int로 (관대만, <paramref name="bools"/>가 false면 상대가 숫자일 때만),
    /// bigint와 섞인 char는 int로 (엄격은 빼고). bool을 바꿨으면 true
    /// </summary>
    bool arithmeticOperands(BBinary node , bool bools)
    {
        var lt = node.Left.Type.Find();
        var rt = node.Right.Type.Find();
        bool lb = lenient && lt is PrimType { Kind: Prim.Bool };
        bool rb = lenient && rt is PrimType { Kind: Prim.Bool };
        bool changed = false;
        if (lb && (bools || numberish(rt)))
        {
            node.Left = boolToInt(node.Left , node.Left.Pos);
            lt = PrimType.Int;
            changed = true;
        }
        if (rb && (bools || numberish(lt)))
        {
            node.Right = boolToInt(node.Right , node.Right.Pos);
            rt = PrimType.Int;
            changed = true;
        }
        if (strict)
            return changed;
        if (Unifier.Underlying(lt) is PrimType { Kind: Prim.Char } && Unifier.Underlying(rt) is PrimType { IsBigInt: true })
            node.Left = charToInt(node.Left , lt);
        else if (Unifier.Underlying(rt) is PrimType { Kind: Prim.Char } && Unifier.Underlying(lt) is PrimType { IsBigInt: true })
            node.Right = charToInt(node.Right , rt);
        return changed;

        static BExpr charToInt(BExpr x , JType t) =>
            new BConvert { Operand = x , Type = t is NullableType ? new NullableType(PrimType.Int) : PrimType.Int , Pos = x.Pos };
    }

    /// <summary>숫자 연산: 정해지지 않은 쪽은 상대 타입을 따르고, 둘 다 정해졌으면 C 계열의 숫자 승격</summary>
    JType numeric(BinaryOp op , BExpr l , BExpr r , Ctx c , SourcePos pos , bool integral = false)
    {
        var lt = l.Type.Find();
        var rt = r.Type.Find();
        bool lifted = lt is NullableType || rt is NullableType;
        var lu = Unifier.Underlying(lt);
        var ru = Unifier.Underlying(rt);
        var want = integral ? VarKind.Integral : VarKind.Numeric;
        if (lu is TypeVar lv && ru is TypeVar rv)
        {
            if (!Unifier.Unify(lv , new TypeVar(want)) || !Unifier.Unify(lv , rv))
            {
                error(c , pos , $"'{lt.Show()}'와(과) '{rt.Show()}'에는 '{opText(op)}'를 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
                return lt;
            }
            return lifted ? new NullableType(lv) : lv;
        }
        // 정수만 되는 값(인덱스, 범위 등)과 bigint: 그 값은 기본 타입(long)으로 정하고 bigint로 승격
        if (lu is TypeVar { Kind: VarKind.Integral } iv && ru is PrimType { IsBigInt: true })
            lu = Unifier.Resolve(iv);
        else if (ru is TypeVar { Kind: VarKind.Integral } iv2 && lu is PrimType { IsBigInt: true })
            ru = Unifier.Resolve(iv2);
        if (lu is TypeVar v1)
        {
            if (ru is PrimType p1 && Unifier.NumberLike(p1) && Unifier.Unify(v1 , ru))
                lu = ru;
            // 상대 타입이 될수 없는 숫자 상수 (n + 1.5, c + 1): 기본 타입(long/double)으로 정하고 승격 (엄격은 오류)
            else if (ru is PrimType p1b && Unifier.NumberLike(p1b) && Unifier.NumericVar(v1) && !strict)
                lu = settle(v1 , p1b);
            else
            {
                error(c , pos , mismatch(op , lt , rt) , JyunoErrorCode.InvalidOperator);
                return ru;
            }
        }
        else if (ru is TypeVar v2)
        {
            if (lu is PrimType p2 && Unifier.NumberLike(p2) && Unifier.Unify(v2 , lu))
                ru = lu;
            else if (lu is PrimType p2b && Unifier.NumberLike(p2b) && Unifier.NumericVar(v2) && !strict)
                ru = settle(v2 , p2b);
            else
            {
                error(c , pos , mismatch(op , rt , lt) , JyunoErrorCode.InvalidOperator);
                return lu;
            }
        }
        if (lu is PrimType a && ru is PrimType b && Unifier.Promote(a , b) is PrimType p)
        {
            if (!promotable(a , b , p))
            {
                error(c , pos , $"'{lt.Show()}'와(과) '{rt.Show()}'에는 '{opText(op)}'를 쓸수 없습니다." + promoteHint(a , b) , JyunoErrorCode.InvalidOperator);
                return lifted ? new NullableType(p) : p;
            }
            if (lifted && p.IsBigInt && op is not (BinaryOp.Lt or BinaryOp.Gt or BinaryOp.Le or BinaryOp.Ge))
            {
                error(c , pos , $"null일수 있는 bigint에는 '{opText(op)}'를 쓸수 없습니다. null을 먼저 확인하세요." , JyunoErrorCode.NullableValue);
                return p;
            }
            if (integral && !p.IsIntegral && !p.IsBigInt)
            {
                error(c , pos , $"'{a.Show()}'와(과) '{b.Show()}'에는 '{opText(op)}'를 쓸수 없습니다. (정수만)" , JyunoErrorCode.InvalidOperator);
                return p;
            }
            return lifted ? new NullableType(p) : p;
        }
        error(c , pos , $"'{lt.Show()}'와(과) '{rt.Show()}'에는 '{opText(op)}'를 쓸수 없습니다." , JyunoErrorCode.InvalidOperator);
        return lu;
    }

    /// <summary>
    /// 상대 타입이 될수 없는 숫자 상수의 타입을 정함: char와는 C처럼 int, 그 외는 기본 타입 (정수 long, 실수 double)
    /// </summary>
    static JType settle(TypeVar v , PrimType other) =>
        other.Kind == Prim.Char && Unifier.KindAccepts(v , PrimType.Int) && Unifier.Unify(v , PrimType.Int) ? PrimType.Int : Unifier.Resolve(v);

    string mismatch(BinaryOp op , JType varSide , JType other) =>
        $"'{varSide.Show()}'와(과) '{other.Show()}'에는 '{opText(op)}'를 쓸수 없습니다."
        + (strict && Unifier.NumericVar(varSide) && Unifier.Underlying(other) is PrimType po && Unifier.NumberLike(po) ? $" 상수를 {po.Show()} 타입으로 쓰거나 형변환하세요." + conversionHint() : "");

    void equality(BExpr l , BExpr r , Ctx c , SourcePos pos)
    {
        // null과의 비교는 상대 타입을 바꾸지 않음
        if (isNullLiteral(l) || isNullLiteral(r))
            return;
        var lt = l.Type.Find();
        var rt = r.Type.Find();
        var lu = Unifier.Underlying(lt);
        var ru = Unifier.Underlying(rt);
        if (lu is TypeVar || ru is TypeVar)
        {
            if (lu is TypeVar lv && ru is TypeVar rv)
            {
                if (!Unifier.Unify(lv , rv))
                    error(c , pos , $"'{lt.Show()}'와(과) '{rt.Show()}'는 비교할수 없습니다." , JyunoErrorCode.InvalidOperator);
                return;
            }
            var (v, other) = lu is TypeVar x ? (x, ru) : ((TypeVar)ru, lu);
            if (other is PrimType { Kind: Prim.Object })
                return;
            if (Unifier.Unify(v , other))
                return;
            // 상대 타입이 될수 없는 숫자 상수 (n == 1.5, c == 65): 기본 타입으로 정하고 승격해서 비교
            if (other is PrimType po && Unifier.NumberLike(po) && Unifier.NumericVar(v) && !strict)
            {
                var settled = settle(v , po);
                if (settled is PrimType sp && Unifier.Promote(sp , po) is PrimType common && !promotable(sp , po , common))
                    error(c , pos , $"'{lt.Show()}'와(과) '{rt.Show()}'는 비교할수 없습니다." + promoteHint(sp , po) , JyunoErrorCode.InvalidOperator);
                return;
            }
            error(c , pos , $"'{lt.Show()}'와(과) '{rt.Show()}'는 비교할수 없습니다." , JyunoErrorCode.InvalidOperator);
            return;
        }
        if (Unifier.IsObject(lu) || Unifier.IsObject(ru))
            return;
        if (lu is UserType ua && ru is UserType ub)
        {
            // 구조체는 같은 타입끼리 필드를 비교, 클래스와 인터페이스는 같은 객체인지
            var (sa, sb) = (ua.Symbol, ub.Symbol);
            bool ok = sa.IsStruct || sb.IsStruct
                ? sa == sb
                : sa.IsA(sb) || sb.IsA(sa) || sa.IsInterface || sb.IsInterface;
            if (!ok)
                error(c , pos , $"'{lt.Show()}'와(과) '{rt.Show()}'는 비교할수 없습니다." , JyunoErrorCode.InvalidOperator);
            return;
        }
        if (lu is PrimType a && ru is PrimType b)
        {
            if (a == b)
                return;
            if (Unifier.Promote(a , b) is PrimType common)
            {
                if (!promotable(a , b , common))
                    error(c , pos , $"'{lt.Show()}'와(과) '{rt.Show()}'는 비교할수 없습니다." + promoteHint(a , b) , JyunoErrorCode.InvalidOperator);
                return;
            }
            error(c , pos , $"'{lt.Show()}'와(과) '{rt.Show()}'는 비교할수 없습니다." , JyunoErrorCode.InvalidOperator);
            return;
        }
        if (!Unifier.SameType(lu , ru) && !Unifier.Unify(lu , ru))
            error(c , pos , $"'{lt.Show()}'와(과) '{rt.Show()}'는 비교할수 없습니다." , JyunoErrorCode.InvalidOperator);
    }

    /// <param name="wider">오른쪽이 왼쪽의 타입이 아니면 둘을 함께 담는 타입(부모 클래스 등)으로 함 ('??='는 왼쪽의 타입 그대로)</param>
    BExpr bindCoalesce(BExpr l , BExpr r , Ctx c , SourcePos pos , bool wider = false , JType? expected = null)
    {
        l = unnarrow(l);
        // 이미 확인한 값 형식의 변수에 '??'를 써도 됨 (C#처럼)
        if (l is BConvert { Narrowed: true } checkedValue && Unifier.IsValueType(l.Type))
            l = checkedValue.Operand;
        var node = new BBinary { Op = BinaryOp.Coalesce , Left = l , Right = r , Pos = pos };
        var lt = l.Type.Find();
        JType? inner = lt is NullableType n ? n.Inner : lt is TypeVar { Nullable: true } ? nonNull(l.Type) : null;
        if (inner is not null)
        {
            lt = l.Type.Find();
            var rt = r.Type.Find();
            inner = inner.Find();
            if (wider && inner is UserType && Unifier.UserOf(rt) is not null && !implicitConversion(rt , lt)
                && (implicitConversion(inner , rt) ? rt : sharedType(inner , rt , expected)) is JType shared)
            {
                // a ?? b 에서 두 값이 부모가 같은 다른 클래스: 부모 타입으로
                var whole = Unifier.AcceptsNull(shared) ? shared : new NullableType(shared);
                node.Left = coerce(l , whole , c , pos , "'??'의 왼쪽");
                node.Right = coerce(r , rt is NullableType ? whole : Unifier.Underlying(shared) , c , pos , "'??'의 오른쪽");
                node.Type = node.Right.Type;
                return node;
            }
            if (rt is NullableType || rt is TypeVar { Nullable: true })
            {
                node.Right = coerce(r , lt , c , pos , "'??'의 오른쪽");
                node.Type = lt;
            }
            else
            {
                node.Right = coerce(r , inner , c , pos , "'??'의 오른쪽");
                node.Type = inner;
            }
            return node;
        }
        if (lt is TypeVar)
        {
            error(c , pos , "'??'의 왼쪽은 null 가능 타입(T?)이어야 합니다. 타입을 적어 주세요." , JyunoErrorCode.CannotInfer);
            node.Type = r.Type;
            return node;
        }
        if (Unifier.IsValueType(lt))
        {
            error(c , pos , $"'??'의 왼쪽 '{lt.Show()}'은(는) null이 될수 없습니다." , JyunoErrorCode.NullableValue);
            node.Type = lt;
            return node;
        }
        node.Right = coerce(r , lt , c , pos , "'??'의 오른쪽");
        node.Type = lt;
        return node;
    }
}
