using System.Numerics;
using System.Reflection;
using Jyuno.Execution;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

/// <summary>식을 계산할 때 일어날수 있는 일 (코드를 만드는 쪽이 필요 없는 일을 빼려고 봄)</summary>
[Flags]
internal enum Effect : byte
{
    None = 0,
    /// <summary>계산해 둠</summary>
    Known = 1,
    /// <summary>오류가 날수 있거나 실행 위치를 보는 일이 있음 (앞에 실행 위치를 써야 함)</summary>
    Throws = 2,
    /// <summary>스크립트 함수를 바로 불러서 실행 위치가 바뀌어 있을수 있음</summary>
    Moves = 4,
    /// <summary>스크립트의 함수를 부를수 있음 (호출 깊이를 세어야 함)</summary>
    Calls = 8,
}

/// <summary>
/// 마무리가 끝난 트리의 효과 분석. JIT, AOT, Native JS가 같이 씀.
/// 실행 위치(줄)는 오류가 났을 때만 보이므로 오류가 날수 없는 문장에는 쓰지 않고,
/// 다른 함수를 부르지 않는 함수는 호출 깊이를 세지 않고 한도만 확인함
/// </summary>
static class Effects
{
    public static bool Throws(BExpr? e) => e is not null && (Of(e) & Effect.Throws) != 0;
    public static bool Moves(BExpr? e) => e is not null && (Of(e) & Effect.Moves) != 0;

    /// <summary>원소마다 그 뒤에 오류가 날수 있는 원소가 있는지 (뒤에서부터 한번만 훑음: 원소마다 뒤를 다시 보면 긴 목록의 컴파일 시간이 제곱으로 늘어남)</summary>
    public static bool[] ThrowsAfter(IReadOnlyList<BExpr> items)
    {
        var after = new bool[items.Count];
        for (int i = items.Count - 2 ; i >= 0 ; i--)
            after[i] = after[i + 1] || Throws(items[i + 1]);
        return after;
    }

    public static Effect Of(BExpr e)
    {
        if ((e.Effect & Effect.Known) == 0)
            e.Effect = compute(e) | Effect.Known;
        return e.Effect & ~Effect.Known;
    }

    static Effect all(IEnumerable<BExpr> list)
    {
        var r = Effect.None;
        foreach (var e in list)
            r |= Of(e);
        return r;
    }

    static Effect compute(BExpr e)
    {
        ExecContext.EnsureStack();
        switch (e)
        {
            case BLiteral or BDefault or BShape or BVar or BConstList or BFuncValue or BLambda:
                return Effect.None;
            case BProperty p:
                return p.Symbol.IsConstant ? Effect.None : Effect.Throws | Effect.Calls;
            case BUnary u:
                return Of(u.Operand) | (checkedType(u.Clr) || Overflows(u) ? Effect.Throws : 0);
            case BBinary b:
                return Of(b.Left) | Of(b.Right) | (OperatorThrows(b) ? Effect.Throws : 0) | (CallsObjects(b) ? Effect.Calls : 0);
            case BConditional c:
                return Of(c.Condition) | Of(c.WhenTrue) | Of(c.WhenFalse);
            case BThrowValue t:
                return Of(t.Value) | Effect.Throws;
            case BLet l:
                return Of(l.Value) | Of(l.Body);
            case BConvert c:
                return Of(c.Operand) | (ConvertThrows(c) ? Effect.Throws : 0);
            case BCopy c:
                return Of(c.Operand);
            case BSlice s:
                return Of(s.Operand);
            case BAs a:
                return Of(a.Operand);
            case BTrack t:
                return Of(t.Operand) | Effect.Throws;
            case BList l:
                return all(l.Items);
            case BField f:
                return Of(f.Target) | (FieldThrows(f) ? Effect.Throws : 0);
            case BIndex i:
                return Of(i.Target) | Of(i.Index) | Effect.Throws;
            case BMember m:
                return Of(m.Target) | Effect.Throws;
            case BNew n:
                return n.Ctor is null ? Effect.None : all(n.Args) | Effect.Throws | Effect.Moves | Effect.Calls;
            case BCall c:
            {
                var r = all(c.Args) | (c.Target is null ? 0 : Of(c.Target));
                return c.Kind switch {
                    CallKind.Library => r | library(c),
                    CallKind.Delegate => r | Effect.Throws | Effect.Calls,
                    CallKind.Script => r | Effect.Throws | Effect.Calls | (c.Function!.Summary.Throws ? Effect.Moves : 0),
                    _ => r | Effect.Throws | Effect.Calls | Effect.Moves
                };
            }
            default:
                return Effect.Throws | Effect.Moves | Effect.Calls;
        }
    }

    // decimal과 bigint는 계산에서 오류(넘침, 크기 상한)가 날수 있음
    static bool checkedType(Type t) => t == typeof(decimal) || t == typeof(BigInteger) || Nullable.GetUnderlyingType(t) is Type i && checkedType(i);

    public static bool OperatorThrows(BBinary b)
    {
        switch (b.Op)
        {
            case BinaryOp.AndAlso or BinaryOp.OrElse or BinaryOp.Coalesce:
                return false;
            case BinaryOp.Eq or BinaryOp.Ne or BinaryOp.Lt or BinaryOp.Gt or BinaryOp.Le or BinaryOp.Ge:
                return !(simple(b.OpType) || b.OpType == typeof(string));
            case BinaryOp.Div or BinaryOp.Rem:
                if (b.OpType == typeof(double) || b.OpType == typeof(float))
                    return false;
                // 0도 -1도 아닌 상수로 나누면 오류가 없음
                return !(simple(b.OpType) && b.Right is BLiteral { Value: IConvertible v } && v is not (string or char or bool) && Convert.ToDecimal(v) is not (0 or -1));
            case BinaryOp.Add when b.Concat:
                return true;
            default:
                return !simple(b.OpType) || Overflows(b);
        }
    }

    // ---------- 정수 넘침 ----------

    /// <summary>정수 타입(char 포함)의 범위. 정수가 아니면 null</summary>
    static (BigInteger Min , BigInteger Max)? range(Type t) =>
        t == typeof(int) ? (int.MinValue, int.MaxValue) : t == typeof(long) ? (long.MinValue, long.MaxValue)
        : t == typeof(uint) ? (0, uint.MaxValue) : t == typeof(ulong) ? (0, ulong.MaxValue)
        : t == typeof(byte) ? (0, byte.MaxValue) : t == typeof(sbyte) ? (sbyte.MinValue, sbyte.MaxValue)
        : t == typeof(short) ? (short.MinValue, short.MaxValue) : t == typeof(ushort) || t == typeof(char) ? (0, ushort.MaxValue)
        : null;

    static Type plain(Type t) => Nullable.GetUnderlyingType(t) ?? t;

    /// <summary>값이 가질수 있는 범위 (작은 정수에서 넓힌 값이나 상수, 그런 값의 계산이면 타입의 범위보다 좁음)</summary>
    static (BigInteger Min , BigInteger Max)? valueRange(BExpr e , int depth = 0)
    {
        if (range(plain(e.Clr)) is not var (min, max))
            return null;
        switch (e)
        {
            case BLiteral { Value: IConvertible v } when v is not (string or bool or char):
            {
                var n = new BigInteger(Convert.ToDecimal(v));
                return (n, n);
            }
            case BConvert { Kind: ConvKind.Numeric or ConvKind.LiftedNumeric or ConvKind.Wrap } c when depth < 8 && valueRange(c.Operand , depth + 1) is var (l, h) && l >= min && h <= max:
                return (l, h);
            case BBinary { Op: BinaryOp.Add or BinaryOp.Sub or BinaryOp.Mul , Concat: false } b when depth < 8 && result(b , depth + 1) is var (l, h) && l >= min && h <= max:
                return (l, h);
            default:
                return (min, max);
        }
    }

    static (BigInteger Min , BigInteger Max)? result(BBinary b , int depth)
    {
        if (valueRange(b.Left , depth) is not var (a, c) || valueRange(b.Right , depth) is not var (d, e))
            return null;
        switch (b.Op)
        {
            case BinaryOp.Add: return (a + d, c + e);
            case BinaryOp.Sub: return (a - e, c - d);
            default:
            {
                BigInteger w = a * d, x = a * e, y = c * d, z = c * e;
                return (BigInteger.Min(BigInteger.Min(w , x) , BigInteger.Min(y , z)), BigInteger.Max(BigInteger.Max(w , x) , BigInteger.Max(y , z)));
            }
        }
    }

    /// <summary>계산한 값이 타입의 범위를 넘을수 있어서 확인해야 하는지: 정수의 <c>+ - *</c> (<c>unchecked { }</c> 안은 순환하므로 빼고)</summary>
    public static bool Overflows(BBinary b) =>
        b is { Unchecked: false , Concat: false , Op: BinaryOp.Add or BinaryOp.Sub or BinaryOp.Mul } && range(plain(b.OpType)) is var (min, max)
        && !(result(b , 0) is var (l, h) && l >= min && h <= max);

    /// <summary><see cref="Overflows(BBinary)"/>와 같음: 가장 작은 정수의 부호를 바꾸면 넘침</summary>
    public static bool Overflows(BUnary u) =>
        u is { Unchecked: false , Op: UnaryOp.Negate } && range(plain(u.Clr)) is var (_, max) && !(valueRange(u.Operand) is var (l, _) && -l <= max);

    /// <summary>복합 대입의 결과를 줄일 때 범위를 확인해야 하는지</summary>
    public static bool Overflows(BConvert c) =>
        c.Checked && range(plain(c.Clr)) is var (min, max) && !(valueRange(c.Operand) is var (l, h) && l >= min && h <= max);

    static bool simple(Type t) => (Nullable.GetUnderlyingType(t) ?? t) is { IsPrimitive: true };

    public static bool ConvertThrows(BConvert c) => Overflows(c) || c.Kind switch {
        ConvKind.Identity or ConvKind.Box or ConvKind.Wrap => false,
        ConvKind.Numeric or ConvKind.LiftedNumeric => !(simple(c.Clr) && simple(c.Operand.Clr)),
        ConvKind.ToInt32Checked => c.Operand.Clr == typeof(long) || c.Operand.Clr == typeof(ulong) || c.Operand.Clr == typeof(uint) || !simple(c.Operand.Clr),
        // 부모 클래스나 인터페이스로 바꾸는 것은 .NET 타입이 같음
        ConvKind.Reference => c.Clr != c.Operand.Clr && c.Clr != typeof(object),
        _ => true
    };

    /// <summary>받는 객체가 null일수 없는 필드: this, 구조체 값</summary>
    public static bool FieldThrows(BField f) =>
        !(f.NullConditional || f.Field.Owner.IsStruct || f.Target is BVar { Symbol.Name: "this" });

    // 오류를 내지 않는 라이브러리 함수
    static readonly HashSet<string> quietMath = new() {
        "Sqrt", "Sin", "Cos", "Tan", "Asin", "Acos", "Atan", "Atan2", "Sinh", "Cosh", "Tanh", "Exp", "Log", "Log2", "Log10",
        "Pow", "Floor", "Ceiling", "Truncate", "Min", "Max", "Cbrt"
    };

    static Effect library(BCall c)
    {
        var m = c.Method!;
        var o = c.Overload!;
        if (!o.Host && quietMath.Contains(m.Name) && simple(m.ReturnType) && m.GetParameters().All(p => simple(p.ParameterType)))
            return Effect.None;
        return Effect.Throws | (o.Host || m.GetParameters().Any(p => p.ParameterType != typeof(ExecContext) && callsBack(p.ParameterType)) ? Effect.Calls : 0);
    }

    /// <summary>객체의 <c>==</c>(object, 튜플 안의 것)나 문자열로 바꾸기: 스크립트가 선언한 <c>==</c>와 <c>ToString</c>을 부를수 있음</summary>
    public static bool CallsObjects(BBinary b) =>
        (b.Concat || b.Op is BinaryOp.Eq or BinaryOp.Ne) && (holds(b.Left) || holds(b.Right));

    // object로 바꾸기 전의 타입으로 봄
    static bool holds(BExpr e)
    {
        while (e is BConvert { Kind: not ConvKind.ToInt32Checked } c && c.Clr == typeof(object))
            e = c.Operand;
        return callsBack(e.Clr);
    }

    // 함수 값을 받거나 스크립트의 객체를 받는 라이브러리 함수는 스크립트의 함수를 부를수 있음
    static bool callsBack(Type t) =>
        t == typeof(object) || t == typeof(ScriptObject) || typeof(Delegate).IsAssignableFrom(t)
        || t.HasElementType && callsBack(t.GetElementType()!)
        || t.IsGenericType && t.GetGenericArguments().Any(callsBack);

    // ---------- 문장 ----------

    /// <summary>if ... else if ...의 조건 가운데 오류를 낼수 있는 것이 있는지 (else if의 조건은 첫 if의 줄로 봄)</summary>
    public static bool ConditionsThrow(BStmt? s) => s is BIf i && (Throws(i.Condition) || ConditionsThrow(i.Else));

    /// <summary>문장이 (안쪽 블록의 문장을 빼고) 오류를 낼수 있는지</summary>
    public static bool StatementThrows(BStmt s) => s switch {
        BExprStmt e => Throws(e.Expr),
        BAssign a => Throws(a.Value) || a.Target is not BVar && (Throws(a.Target) || StoreThrows(a.Target)),
        BIf => ConditionsThrow(s),
        BReturn r => Throws(r.Value),
        BRepeat r => Throws(r.Count),
        BBlock or BBreak or BContinue or BWhile or BTry => false,
        _ => true
    };

    /// <summary>식의 부분을 계산한 다음에 같은 문장에서 오류가 날수 있는지 (두 부분 사이의 순서는 만드는 쪽이 따로 봄)</summary>
    public static bool PartsBefore(BExpr e , bool after) => e switch {
        BBinary or BConditional or BLet or BCopy or BSlice or BList => after,
        BConvert cv => after || ConvertThrows(cv),
        _ => true
    };

    // ---------- 함수 ----------

    /// <summary>함수나 람다의 본문 전체</summary>
    public static Effect Of(BStmt? s)
    {
        if (s is null)
            return Effect.None;
        ExecContext.EnsureStack();
        switch (s)
        {
            case BBlock b:
            {
                var r = Effect.None;
                foreach (var x in b.Statements)
                    r |= Of(x);
                return r;
            }
            case BExprStmt e: return Of(e.Expr);
            case BAssign a: return Of(a.Value) | target(a.Target);
            case BIf i: return Of(i.Condition) | Of(i.Then) | Of(i.Else);
            case BWhile w: return Of(w.Condition) | Of(w.Body);
            case BRepeat r: return Of(r.Count) | Of(r.Body);
            case BFor f: return Of(f.Source) | Of(f.Body) | Effect.Throws;
            case BBreak or BContinue: return Effect.None;
            case BReturn r: return r.Value is null ? Effect.None : Of(r.Value);
            case BThrow t: return Of(t.Value!) | Effect.Throws;
            // 오류를 잡는 함수와 yield, lock, import는 보통 함수로 다룸
            default: return Effect.Throws | Effect.Moves | Effect.Calls;
        }
    }

    static Effect target(BExpr t) => t is BVar ? Effect.None : Of(t) | (t is BProperty ? Effect.Throws | Effect.Calls : 0);

    /// <summary>대입하는 자리가 오류를 낼수 있는지 (값을 계산한 다음)</summary>
    public static bool StoreThrows(BExpr target) => target switch {
        BVar => false,
        BField f => FieldThrows(f),
        _ => true
    };
}

/// <summary>함수 본문의 효과</summary>
internal readonly struct FunctionSummary
{
    /// <summary>무엇이든 할수 있는 함수</summary>
    public static readonly FunctionSummary Any = new(true , false);
    FunctionSummary(bool throws , bool leaf) => (Throws , Leaf) = (throws , leaf);

    public FunctionSummary(BBlock block)
    {
        var e = Effects.Of(block);
        Throws = (e & Effect.Throws) != 0;
        Leaf = (e & Effect.Calls) == 0;
    }
    /// <summary>실행 위치를 쓰는 문장이 있음</summary>
    public readonly bool Throws;
    /// <summary>스크립트의 함수를 부르지 않음</summary>
    public readonly bool Leaf;
}
