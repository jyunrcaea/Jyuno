using Jyuno.Syntax;

namespace Jyuno.Semantics;

// switch: 값을 임시 변수에 한번만 계산하고 케이스의 상수와 차례로 비교 (문장이면 if, 값이면 조건 연산자의 사슬)
sealed partial class Checker
{
    static bool hasDefault(SwitchExpr s) => s.Cases[^1].Constant is null;

    /// <summary>케이스가 모두 식 하나이고 기본값이 있어서 값으로 쓸수 있는 모양인지</summary>
    static bool valueShaped(SwitchExpr s) => hasDefault(s) && s.Cases.Any(k => armValue(k) is not null)
        && s.Cases.All(k => k.Body is null || armThrow(k) is not null || armValue(k) is Expr e && (e is not SwitchExpr inner || valueShaped(inner)));

    /// <summary>케이스의 식 (<c>1 => 식</c>, <c>1 { 식 }</c>). 식 하나가 아니면 null</summary>
    static Expr? armValue(SwitchCase k) => k.Body switch {
        ExprStmt e => e.Expr,
        BlockStmt { Statements: [ExprStmt e] } => e.Expr,
        _ => null
    };

    /// <summary>케이스가 던지는 값 (<c>1 => throw 값</c>). throw가 아니면 null</summary>
    static Expr? armThrow(SwitchCase k) => k.Body switch {
        ThrowStmt t => t.Value,
        BlockStmt { Statements: [ThrowStmt t] } => t.Value,
        _ => null
    };

    /// <summary>케이스들의 본문 (다음 케이스로 이어지는 것은 빼고)</summary>
    static IEnumerable<IReadOnlyList<Stmt>> switchBodies(SwitchExpr s) =>
        s.Cases.Where(k => k.Body is not null).Select(k => k.Body is BlockStmt b ? b.Statements : new[] { k.Body! });

    /// <summary>검사 중인 switch: 값을 담은 임시 변수와 본문이 같은 케이스끼리 묶은 것</summary>
    sealed class SwitchArms
    {
        public VariableSymbol Value = null!;
        public BSwitchValue Init = null!;
        /// <summary>본문마다 하나: 고르는 조건 (기본 케이스는 null), 그 안에서 null이 아닌 변수</summary>
        public readonly List<(BExpr? condition, SwitchCase body, List<Place> notNull)> Arms = new();
    }

    SwitchArms bindCases(SwitchExpr s , Ctx c)
    {
        var operand = bindExpr(s.Value , c);
        if (s.Cases.Any(k => k.Constant is LiteralExpr { Kind: LiteralKind.Null }))
            operand = unnarrow(operand);
        if (Unifier.IsVoid(operand.Type))
        {
            error(c , s.Value.Pos , "반환값이 없는 함수의 결과는 switch의 값으로 쓸수 없습니다." , JyunoErrorCode.TypeMismatch);
            operand = bad(s.Value);
        }
        settle(operand.Type);
        var v = new VariableSymbol { Name = "tmp" , Type = operand.Type , Scope = VarScope.Local , Owner = c.Body , Pos = s.Value.Pos , Unit = c.Unit };
        c.Body.Locals.Add(v);
        var result = new SwitchArms { Value = v , Init = new BSwitchValue { Operand = operand , Type = operand.Type , Pos = s.Value.Pos } };
        // null일수 있는 변수: 앞의 null 케이스에 맞지 않았거나 null이 아닌 상수와 같으면 null이 아님
        Place? subject = placeOf(s.Value , c);
        bool nullTaken = false, groupNull = false, groupNullable = false;
        var tests = new List<BExpr>();
        foreach (var k in s.Cases)
        {
            if (k.Constant is not null)
            {
                var known = operand.Type.Find();
                var x = bindExpr(k.Constant , c , expected: known is TypeVar ? null : known);
                if (Unifier.IsVoid(x.Type))
                {
                    error(c , k.Constant.Pos , "switch의 케이스는 컴파일할 때 정해지는 상수여야 합니다. (반환값이 없는 함수의 결과는 쓸수 없습니다)" , JyunoErrorCode.NotConstant);
                    x = bad(k.Constant);
                }
                bool isNull = x is BLiteral { Kind: LiteralKind.Null };
                groupNull |= isNull;
                groupNullable |= isNull || x.Type.Find() is NullableType;
                result.Init.Cases.Add(x);
                BExpr test = operand is BError || x is BError
                    ? new BError { Type = PrimType.Bool , Pos = k.Constant.Pos }
                    : binaryOp(BinaryOp.Eq , new BVar { Symbol = v , Type = v.Type , Pos = s.Value.Pos } , x , c , k.Constant.Pos);
                tests.Add(test);
            }
            if (k.Body is null)
                continue; // 다음 케이스로 이어짐
            bool matched = k.Constant is not null;
            var notNull = new List<Place>();
            if (subject is Place checkedPlace && (nullTaken || matched && !groupNullable))
                notNull.Add(checkedPlace);
            result.Arms.Add((matched ? any(tests , 0 , tests.Count) : null, k, notNull));
            nullTaken |= groupNull;
            groupNull = groupNullable = false;
            tests.Clear();
        }
        return result;
    }

    /// <summary>조건 중 하나라도 맞는지 (반씩 묶어서 많아도 식이 깊지 않게)</summary>
    static BExpr any(IReadOnlyList<BExpr> tests , int from , int to)
    {
        if (to - from == 1)
            return tests[from];
        int middle = (from + to) / 2;
        return new BBinary { Op = BinaryOp.OrElse , Left = any(tests , from , middle) , Right = any(tests , middle , to) , Type = PrimType.Bool , Pos = tests[from].Pos };
    }

    /// <summary>if나 조건 연산자를 이만큼까지만 겹침. 케이스가 더 많으면 앞의 반에 맞는 것이 있는지부터 확인해서 반으로 나눔</summary>
    const int MaxChain = 64;

    // ---------- 문장 ----------

    /// <summary>문장인 switch: 고른 케이스의 본문을 실행 (맞는 케이스가 없고 기본 케이스도 없으면 아무것도 하지 않음)</summary>
    BStmt bindSwitch(SwitchExpr s , Ctx c)
    {
        var arms = bindCases(s , c);
        bool warned = false;
        var bodies = new List<BBlock>();
        foreach (var (_, k, notNull) in arms.Arms)
        {
            var body = k.Body!;
            // 값만 적은 케이스 (1 => "one"): 값을 쓰는 곳이 없음
            if (body is ExprStmt { Expr: LiteralExpr or InterpolatedExpr or BinaryExpr or UnaryExpr or ConditionalExpr or ListExpr or DictExpr or CastExpr or LambdaExpr } value && value.Expr.AsCall is null && !c.Interactive)
            {
                if (!warned)
                    error(c , body.Pos , value.Expr is LambdaExpr
                        ? "'=>' 뒤의 { }는 함수 값(람다)입니다. 케이스의 본문은 '=>' 없이 쓰세요. (switch x [ 1 { 본문 } ])"
                        : hasDefault(s)
                        ? "값만 있는 케이스는 문장인 switch에 쓸수 없습니다. switch의 값을 쓰려면 변수에 넣거나 return, 인자 자리에 쓰세요. (x = switch ...)"
                        : "값만 있는 케이스는 문장인 switch에 쓸수 없습니다. switch를 값으로 쓰려면 마지막에 기본값도 필요합니다. (switch x [ 1 => \"one\", \"more\" ])");
                warned = true;
                bodies.Add(new BBlock());
                continue;
            }
            var ac = narrow(c , notNull , body);
            bodies.Add(bindBlock(body as BlockStmt ?? new BlockStmt { Statements = new[] { body } , Pos = body.Pos , End = body.Pos } , ac));
            c.HasValueReturn |= ac.HasValueReturn;
        }
        return chain(s , arms , bodies);
    }

    // 임시 변수에 값을 넣고 if를 차례로
    static BBlock chain(SwitchExpr s , SwitchArms arms , List<BBlock> bodies)
    {
        for (int i = 0 ; i < bodies.Count ; i++)
            bodies[i].Line = arms.Arms[i].body.Body!.Pos.Line;
        var conditions = arms.Arms.Where(a => a.condition is not null).Select(a => a.condition!).ToList();
        var rest = ifs(0 , bodies.Count , certain: false);
        var block = new BBlock { Line = s.Pos.Line };
        block.Statements.Add(new BAssign {
            Target = new BVar { Symbol = arms.Value , Type = arms.Value.Type , Pos = s.Value.Pos } , Value = arms.Init , Line = s.Pos.Line
        });
        if (rest is not null)
            block.Statements.Add(rest);
        return block;

        // certain: 이 중에 맞는 케이스가 있는 것이 확실함
        BStmt? ifs(int from , int to , bool certain)
        {
            if (to - from > MaxChain)
            {
                int middle = (from + to) / 2;
                var first = ifs(from , middle , certain: true)!;
                return new BIf {
                    Condition = any(conditions , from , middle) , Then = first as BBlock ?? new BBlock { Statements = { first } , Line = first.Line } ,
                    Else = ifs(middle , to , certain) , Line = arms.Arms[from].body.Pos.Line
                };
            }
            BStmt? rest = null;
            for (int i = to - 1 ; i >= from ; i--)
                rest = i == to - 1 && certain || arms.Arms[i].condition is null
                    ? bodies[i]
                    : new BIf { Condition = arms.Arms[i].condition! , Then = bodies[i] , Else = rest , Line = arms.Arms[i].body.Pos.Line };
            return rest;
        }
    }

    // ---------- 값 ----------

    /// <summary>값인 switch: 고른 케이스의 값</summary>
    /// <param name="statement">문장이어도 되는 자리 (함수의 본문 전체): 케이스에 값이 없는 호출이 있으면 <paramref name="asStatement"/>로 돌려줌</param>
    BExpr bindSwitchValue(SwitchExpr s , Ctx c , JType? expected , out BStmt? asStatement , bool statement = true)
    {
        asStatement = null;
        int before = errors.Count;
        var arms = bindCases(s , c);
        if (!hasDefault(s))
            error(c , s.Pos , "값으로 쓰는 switch에는 어느 케이스에도 맞지 않을 때의 기본값이 필요합니다. 마지막에 값만 적으세요. (switch x [ 1 => \"one\", \"more\" ])");
        // 받는 자리의 타입을 알면 케이스마다 그 타입으로 (없으면 케이스들의 공통 타입)
        var target = expected?.Find() is JType t and not TypeVar && !Unifier.IsVoid(t) ? t : null;
        var values = new List<BExpr>();
        var statements = new List<BStmt?>(); // 안쪽 switch가 문장이면 그 문장
        foreach (var (_, k, notNull) in arms.Arms)
        {
            var body = k.Body!;
            if (armThrow(k) is Expr thrown)
            {
                var x = bindExpr(thrown , narrow(c , notNull , body));
                values.Add(new BThrowValue { Value = coerce(x , PrimType.Object , c , thrown.Pos , "던질 값") , Type = new TypeVar() , Pos = body.Pos });
                statements.Add(null);
                continue;
            }
            if (armValue(k) is not Expr e)
            {
                error(c , body.Pos , body is BlockStmt
                    ? "값으로 쓰는 switch의 케이스 '{ }'에는 식 하나만 쓸수 있습니다. 여러 문장이 필요하면 switch를 문장으로 쓰고 변수에 넣으세요."
                    : "값으로 쓰는 switch의 케이스에는 값이 있어야 합니다.");
                bindBlock(body as BlockStmt ?? new BlockStmt { Statements = new[] { body } , Pos = body.Pos , End = body.Pos } , narrow(c , notNull , body));
                values.Add(new BError { Type = new TypeVar() , Pos = body.Pos });
                statements.Add(null);
                continue;
            }
            BStmt? nested = null;
            values.Add(statement && e is SwitchExpr inner
                ? bindSwitchValue(inner , narrow(c , notNull , body) , target , out nested)
                : bindExpr(e , narrow(c , notNull , body) , expected: target));
            statements.Add(nested);
        }
        if (statement && errors.Count == before && (statements.Any(x => x is not null) || values.Any(x => Unifier.IsVoid(x.Type))))
        {
            // 값이 없는 호출: 문장으로
            var bodies = new List<BBlock>();
            for (int i = 0 ; i < values.Count ; i++)
            {
                var x = values[i];
                if (x is not (BCall or BNew or BError or BThrowValue))
                    error(c , x.Pos , "값만 있는 케이스는 쓸수 없습니다. (다른 케이스가 값이 없는 호출이라 이 switch는 문장입니다)");
                var body = new BBlock();
                body.Statements.Add(statements[i] ?? (x is BThrowValue th
                    ? new BThrow { Value = th.Value , Line = x.Pos.Line }
                    : new BExprStmt { Expr = x , Line = x.Pos.Line }));
                bodies.Add(body);
            }
            asStatement = chain(s , arms , bodies);
            return bad(s);
        }
        for (int i = 0 ; i < values.Count ; i++)
            if (Unifier.IsVoid(values[i].Type))
            {
                error(c , values[i].Pos , "값으로 쓰는 switch의 케이스에는 값이 있어야 합니다. (반환값이 없는 함수의 결과입니다)" , JyunoErrorCode.TypeMismatch);
                values[i] = new BError { Type = new TypeVar() , Pos = values[i].Pos };
            }
        if (values.All(x => x is BThrowValue))
            error(c , s.Pos , "값으로 쓰는 switch의 케이스가 모두 throw입니다. 값이 있는 케이스가 하나는 있어야 합니다.");
        if (errors.Count > before)
            return bad(s);
        // throw는 어느 타입의 자리에도 쓸수 있음
        for (int i = 0 ; i < values.Count ; i++)
            if (target is not null)
                values[i] = values[i] is BThrowValue th ? typed(th , target) : coerce(values[i] , target , c , values[i].Pos , "switch의 값");
        var conditions = arms.Arms.Where(a => a.condition is not null).Select(a => a.condition!).ToList();
        var result = choose(0 , values.Count);
        return new BLet { Symbol = arms.Value , Value = arms.Init , Body = result , Type = target ?? result.Type , Pos = s.Pos };

        // 이 중에 맞는 케이스가 있는 것이 확실하므로 마지막 케이스는 비교하지 않음 (전체의 마지막은 기본 케이스)
        BExpr choose(int from , int to)
        {
            if (to - from > MaxChain)
            {
                int middle = (from + to) / 2;
                var second = choose(middle , to);
                return either(any(conditions , from , middle) , choose(from , middle) , second , values[middle].Pos);
            }
            var rest = values[to - 1];
            for (int i = to - 2 ; i >= from ; i--)
                rest = either(arms.Arms[i].condition! , values[i] , rest , values[i + 1].Pos);
            return rest;
        }

        BExpr either(BExpr condition , BExpr value , BExpr rest , SourcePos pos)
        {
            JType type;
            if (target is not null)
                type = target;
            else if (value is BThrowValue tv)
                (value, type) = (typed(tv , rest.Type), rest.Type);
            else if (rest is BThrowValue tr)
                (rest, type) = (typed(tr , value.Type), value.Type);
            else
                type = commonType(value , rest , c , pos , out value , out rest , "switch");
            return new BConditional { Condition = condition , WhenTrue = value , WhenFalse = rest , Type = type , Pos = s.Pos };
        }

        static BExpr typed(BThrowValue th , JType type) => new BThrowValue { Value = th.Value , Type = type , Pos = th.Pos };
    }
}
