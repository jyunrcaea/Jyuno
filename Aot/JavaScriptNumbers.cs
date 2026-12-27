using System.Numerics;
using Jyuno.Semantics;
using Jyuno.Syntax;

namespace Jyuno.Aot;

/// <summary>
/// long/ulong 값의 크기 어림. JavaScript의 number는 2^53까지만 정확하므로 Native JS는 그보다 큰 값을 BigInt로 둠:
/// 크기가 2^53보다 작다고 알수 있는 계산은 넘침 확인과 BigInt 확인 없이 만들수 있음
/// </summary>
sealed class JavaScriptNumbers
{
    public const double Max = 9007199254740991;
    // 작은 수를 더하고 빼기만 하는 변수의 크기: 16씩 2^48번 더해야 2^52에 닿음 (1나노초에 한번씩 더해도 3일이 넘게 걸림)
    const double Step = 16, Counter = 4503599627370496;

    readonly Dictionary<VariableSymbol , List<BExpr?>> values = new();
    readonly Dictionary<VariableSymbol , double> bounds = new();

    public JavaScriptNumbers(IEnumerable<BBlock?> blocks , IEnumerable<VariableSymbol> parameters)
    {
        foreach (var p in parameters)
            add(p , null);
        foreach (var b in blocks)
            if (b is not null)
                statement(b);
    }

    void add(VariableSymbol v , BExpr? value)
    {
        if (!values.TryGetValue(v , out var list))
            values[v] = list = new();
        list.Add(value);
    }

    void statement(BStmt s)
    {
        switch (s)
        {
            case BAssign { Target: BVar v } a: add(v.Symbol , a.Value); break;
            case BFor f: add(f.Variable , null); break;
            case BTry { CatchVariable: VariableSymbol c }: add(c , null); break;
        }
        BoundTree.Children(s , expression , statement);
    }

    void expression(BExpr e)
    {
        if (e is BLet l)
            add(l.Symbol , l.Value);
        BoundTree.Children(e , expression , l => {
            foreach (var p in l.Params)
                add(p , null);
            statement(l.Block);
        });
    }

    /// <summary>값이 언제나 number (BigInt가 아님)</summary>
    public bool Safe(BExpr e) => Bound(e) <= Max;

    static double typeBound(Type t)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        if (t == typeof(int)) return 2147483648;
        if (t == typeof(uint)) return 4294967295;
        if (t == typeof(short)) return 32768;
        if (t == typeof(ushort) || t == typeof(char)) return 65535;
        if (t == typeof(sbyte)) return 128;
        if (t == typeof(byte)) return 255;
        return double.PositiveInfinity;
    }

    static bool unsigned(Type t) => t == typeof(byte) || t == typeof(ushort) || t == typeof(uint) || t == typeof(ulong) || t == typeof(char);

    static double? literal(BExpr e) => e switch {
        BLiteral { Value: sbyte or byte or short or ushort or int or uint or long or ulong } l => (double)Convert.ToDecimal(l.Value),
        BVar { Symbol: { Const: true, ConstReady: true, ConstValue: sbyte or byte or short or ushort or int or uint or long or ulong } v } => (double)Convert.ToDecimal(v.ConstValue),
        BConvert { Kind: ConvKind.Numeric or ConvKind.Identity } c when !double.IsInfinity(typeBound(c.Operand.Clr)) && (c.Clr == typeof(long) || c.Clr == typeof(ulong)) => literal(c.Operand),
        _ => null
    };

    /// <summary>상수면 그 값 (정수만)</summary>
    public static double? Constant(BExpr e) => literal(e);

    /// <summary>절댓값의 상한 (모르면 무한대)</summary>
    public double Bound(BExpr e)
    {
        if (literal(e) is double v)
            return Math.Abs(v);
        return Math.Min(typeBound(e.Clr) , compute(e));
    }

    double compute(BExpr e)
    {
        const double unknown = double.PositiveInfinity;
        switch (e)
        {
            case BVar x:
                return variable(x.Symbol);
            case BDefault:
                return 0;
            case BUnary { Op: UnaryOp.Negate or UnaryOp.Plus } u:
                return u.Op == UnaryOp.Negate && unsigned(u.Clr) ? unknown : Bound(u.Operand);
            case BConditional c:
                return Math.Max(Bound(c.WhenTrue) , Bound(c.WhenFalse));
            case BLet l:
                return Bound(l.Body);
            case BConvert c:
            {
                if (c.Operand.Clr == c.Clr)
                    return Bound(c.Operand);
                if (Nullable.GetUnderlyingType(c.Clr) is not null || Nullable.GetUnderlyingType(c.Operand.Clr) is not null)
                    return unknown;
                double b = Bound(c.Operand);
                var s = c.Operand.Clr;
                if (s == typeof(double) || s == typeof(float) || s == typeof(decimal) || s == typeof(BigInteger))
                    return unknown;
                // 음수일수 있는 값 → 부호 없는 정수는 큰 수가 됨
                if (unsigned(c.Clr) && !unsigned(s))
                    return literal(c.Operand) is >= 0 ? b : unknown;
                return b;
            }
            case BMember { Property.Name: "Length" or "Count" }:
                return 2147483648;
            case BBinary b when !b.Lifted:
            {
                double l = Bound(b.Left) , r = Bound(b.Right);
                switch (b.Op)
                {
                    case BinaryOp.Add: return l + r;
                    // 부호 없는 정수는 0보다 작아지면 오류거나(커지지 않음) 아주 큰 수로 순환
                    case BinaryOp.Sub: return !unsigned(b.OpType) ? l + r : b.Unchecked ? unknown : l;
                    case BinaryOp.Mul: return l * r;
                    case BinaryOp.Div: return literal(b.Right) is double d && d != 0 ? l / Math.Abs(d) : l;
                    case BinaryOp.Rem: return Math.Min(l , literal(b.Right) is double m && m != 0 ? Math.Abs(m) : r);
                    case BinaryOp.And: return literal(b.Right) is >= 0 ? r : literal(b.Left) is >= 0 ? l : unknown;
                    case BinaryOp.Shr: return l;
                    default: return unknown;
                }
            }
            default:
                return unknown;
        }
    }

    double variable(VariableSymbol v)
    {
        if (bounds.TryGetValue(v , out double known))
            return known;
        if (!values.TryGetValue(v , out var list))
            return 0;
        // 자기 자신을 거쳐서 정해지는 크기는 모르는 것으로 봄
        bounds[v] = double.PositiveInfinity;
        double bound = 0;
        bool counter = false;
        foreach (var value in list)
        {
            if (value is null)
            {
                bound = double.PositiveInfinity;
                break;
            }
            if (step(value , v) is double s && s <= Step)
                counter = true;
            else
                bound = Math.Max(bound , Bound(value));
        }
        if (counter)
            bound = bound <= 4294967296 ? Counter : double.PositiveInfinity;
        // ulong은 (unchecked에서) 빼면 0보다 작아져서 아주 큰 수가 될수 있음
        if (counter && v.Type.Find().Clr == typeof(ulong) && list.Any(x => x is BBinary { Op: BinaryOp.Sub , Unchecked: true }))
            bound = double.PositiveInfinity;
        return bounds[v] = bound;
    }

    /// <summary><c>v + e</c>, <c>v - e</c>면 e의 크기</summary>
    double? step(BExpr e , VariableSymbol v)
    {
        if (e is not BBinary { Op: BinaryOp.Add or BinaryOp.Sub, Lifted: false } b)
            return null;
        if (b.Left is BVar { Symbol: var l } && l == v)
            return Bound(b.Right);
        if (b.Op == BinaryOp.Add && b.Right is BVar { Symbol: var r } && r == v)
            return Bound(b.Left);
        return null;
    }
}
