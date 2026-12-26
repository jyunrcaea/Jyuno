using Jyuno.Library;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

// 인자를 읽는 규칙: 'F -5'가 호출인지 뺄셈인지, 뺀 인자의 기본값
sealed partial class Checker
{
    /// <summary>
    /// <c>F -5</c>를 호출로 읽을지 정하면서 이미 검사한 식 (멤버의 왼쪽이나 호출할 값). 고른 쪽을 검사할 때 한번 꺼내 씀 (두번 검사하지 않음)
    /// </summary>
    readonly Dictionary<Expr , BExpr> probed = new();

    /// <summary>
    /// 앞을 띄우고 뒤를 붙여 쓴 '-' (<c>F -5</c>): 앞이 인자를 받는 함수면 그 인자, 아니면 (변수, 프로퍼티, 인자 없는 함수) 뺄셈
    /// </summary>
    BExpr bindMinusCall(Expr e , MinusCall minus , Ctx c , JType? expected)
    {
        var callee = minus.Inner.Callee;
        minus.Chosen = false;
        try
        {
            minus.Chosen = takesArguments(callee , c);
            if (minus.Chosen)
                return bindExprCore(minus.Call , c , expected);
            if (minus.Extra is Token extra)
            {
                int before = errors.Count;
                var left = bindExpr(callee , c);
                if (left is not BError && errors.Count == before)
                    error(c , extra.Pos , $"식이 끝난 뒤에 {extra}이(가) 남아 있습니다. ('{calleeName(callee)}'은(는) 인자를 받는 함수가 아니라서 '-'를 뺄셈으로 읽었습니다)");
                return bad(e);
            }
            return bindOperators(e , c , expected);
        }
        finally
        {
            probed.Remove(callee);
            if (callee is MemberExpr m)
                probed.Remove(m.Target);
        }
    }

    /// <summary>검사기가 호출로 읽은 식 (연산자 모양의 식을 보고 null을 확인했는지 판단하면 안 됨)</summary>
    static bool readAsCall(Expr e) => e.AsCall is { Chosen: true };

    static string calleeName(Expr e) => e switch { NameExpr n => n.Name , MemberExpr m => m.Name , _ => "F" };

    /// <summary>이름 뒤에 온 음수를 인자로 받을수 있는지 (인자를 하나 이상 받는 함수, 메서드, 생성자, 함수 값)</summary>
    bool takesArguments(Expr callee , Ctx c)
    {
        static bool func(JType? t) => t?.Find() switch {
            FuncType f => f.Params.Count > 0,
            NullableType { Inner: var inner } => inner.Find() is FuncType { Params.Count: > 0 },
            TypeVar v => v.OnFunc is not null,
            _ => false
        };
        if (callee is MemberExpr { Target: BaseExpr } bm)
        {
            if (c.Owner?.Base is not TypeSymbol parent)
                return false;
            return parent.Methods.TryGetValue(bm.Name , out var inherited) ? inherited.Decl.Params.Count > 0
                : func(parent.FieldMap.TryGetValue(bm.Name , out var pf) ? pf.Type : parent.Properties.TryGetValue(bm.Name , out var pp) ? pp.Type : null);
        }
        if (callee is NameExpr or MemberExpr)
        {
            // 없는 이름의 오류는 뺄셈으로 검사할 때
            int before = errors.Count;
            var sym = tryResolveSymbol(callee , c);
            if (resolveFailed)
            {
                resolveFailed = false;
                errors.RemoveRange(before , errors.Count - before);
                return false;
            }
            switch (sym)
            {
                case FunctionSymbol f:
                    return f.Decl.Params.Count > 0;
                case TypeSymbol t:
                    return t.Decl.Params.Count > 0;
                case LibraryFunctionSymbol lf:
                    return takesNumber(lf , 0);
                case VariableSymbol v:
                    return func(v.Type);
                case FieldSymbol f:
                    return func(f.Type);
                case ScriptPropertySymbol p:
                    return func(p.Type);
                case PropertySymbol p:
                    return func(p.Type);
                case not null:
                    return false;
            }
        }
        if (callee is not MemberExpr m)
            return func((probed[callee] = bindExpr(callee , c)).Type);
        if (m.NullConditional)
            return false;
        // 값의 멤버: 왼쪽의 타입에 있는 메서드나 멤버 호출
        var target = probed[m.Target] = bindExpr(m.Target , c);
        if (target is BError)
            return false;
        settle(target.Type);
        if (Unifier.UserOf(target.Type) is TypeSymbol owner)
        {
            ensureResolved(owner);
            return owner.Methods.TryGetValue(m.Name , out var method) ? method.Decl.Params.Count > 0
                : func(owner.FieldMap.TryGetValue(m.Name , out var field) ? field.Type : owner.Properties.TryGetValue(m.Name , out var prop) ? prop.Type : null);
        }
        // 'xs.Count -1'은 값의 멤버가 먼저
        return memberType(target.Type.Find() , m.Name) is null && extension(target , m.Name) is LibraryFunctionSymbol ext && takesNumber(ext , 1);
    }

    /// <summary>
    /// 라이브러리와 호스트 함수가 (멤버 호출의 받는 값 <paramref name="given"/>개 다음에) 숫자를 받는지.
    /// 더 받지 않는 오버로드의 결과로 뺄셈을 할수 있으면(<c>xs.First -1</c>) 숫자를 받는 오버로드가 있을 때만
    /// </summary>
    static bool takesNumber(LibraryFunctionSymbol lf , int given)
    {
        bool value = lf.Overloads.Exists(o => !o.Variadic && o.Accepts(given) && o.Method.ReturnType != typeof(void));
        return lf.Overloads.Exists(o => o.Variadic || o.Parameters is var ps && ps.Length > given && (!value || number(ps[given].ParameterType)));

        static bool number(Type t)
        {
            t = Nullable.GetUnderlyingType(t) ?? t;
            return t == typeof(object) || t.IsGenericParameter || t == typeof(System.Numerics.BigInteger) || t == typeof(TimeSpan)
                || Type.GetTypeCode(t) is >= TypeCode.SByte and <= TypeCode.Decimal && !t.IsEnum;
        }
    }

    /// <summary>인자 개수나 타입이 맞지 않는 호출에서, 붙여 쓴 '-'나 괄호 없이 쓴 함수 이름 때문이면 그 뜻을 덧붙임</summary>
    void hintArguments(CallExpr call , int before)
    {
        string name = calleeName(call.Callee);
        // 'Console.WriteLine Add 1 2': 인자 자리의 함수 이름은 인자 없는 호출
        for (int i = 0 ; i < call.Args.Count - 1 ; i++)
        {
            if (call.Args[i] is not (NameExpr or MemberExpr))
                continue;
            int at = errors.FindIndex(before , e => e.Pos.Equals(call.Args[i].Pos) && e.Message.Contains("0개를 넣었습니다"));
            if (at < 0)
                continue;
            string inner = calleeName(call.Args[i]);
            extend(at , $" 앞의 '{name}'이(가) 함수라서 뒤는 모두 '{name}'의 인자입니다. '{inner}'에 넘기려면 괄호로 묶으세요: '{name} ({inner} ...)'");
            return;
        }
        if (call.Minus is null)
            return;
        int count = errors.FindIndex(before , e => e.Pos.Equals(call.Pos) && (e.Message.Contains("개를 넣었습니다") || e.Message.Contains("오버로드가 없습니다")));
        if (count >= 0)
            extend(count , " ('x -1'처럼 '-'를 뒤에만 붙여 쓰면 새 인자입니다. 뺄셈은 'x - 1'로 쓰세요)");

        void extend(int at , string hint)
        {
            if (!errors[at].Message.EndsWith(hint , StringComparison.Ordinal))
                errors[at] = new Diagnostic(errors[at].File , errors[at].Pos , errors[at].Message + hint);
        }
    }

    // ---------- 매개변수의 기본값 ----------

    /// <summary>계산한 기본값 (이름 없는 상수). 계산하는 중이거나 오류였으면 null</summary>
    readonly Dictionary<(FunctionSymbol, int) , VariableSymbol?> defaults = new();

    /// <summary>빠진 인자를 매개변수의 기본값으로 채움 (부르는 자리에 그 상수를 적은 것과 같음). 개수가 맞지 않으면 null</summary>
    IReadOnlyList<Expr>? withDefaults(FunctionSymbol f , IReadOnlyList<Expr> args , Ctx c , SourcePos pos)
    {
        var ps = f.Decl.Params;
        if (args.Count == ps.Count)
            return args;
        if (args.Count > ps.Count || ps[args.Count].Default is null)
            return null;
        var all = new List<Expr>(args);
        for (int i = args.Count ; i < ps.Count ; i++)
            all.Add(new PreboundExpr {
                Bound = defaultOf(f , i) is VariableSymbol v ? readConst(v , c , pos) : new BError { Type = new TypeVar() , Pos = pos } , Pos = pos
            });
        return all;
    }

    /// <summary>받을수 있는 인자의 개수 ("2", 기본값이 있으면 "1~2")</summary>
    static string arity(IReadOnlyList<Param> ps)
    {
        int required = ps.TakeWhile(p => p.Default is null).Count();
        return required == ps.Count ? $"{required}" : $"{required}~{ps.Count}";
    }

    /// <summary>기본값을 선언한 곳에서 계산 (그 네임스페이스의 상수를 쓸수 있음). 타입을 적은 매개변수는 그 타입의 값</summary>
    VariableSymbol? defaultOf(FunctionSymbol f , int index)
    {
        var p = f.Decl.Params[index];
        if (defaults.TryGetValue((f, index) , out var known))
            return known;
        defaults[(f, index)] = null;
        var c = constexprCtx(f.Unit , f.Namespace , f.FullName);
        int before = errors.Count;
        // 제네릭 함수의 'T x'는 부르는 곳에서 타입이 정해짐
        var type = f.TypeParams is null ? f.DeclaredParams[index + (f.Owner is null ? 0 : 1)] : null;
        string what = $"{f.Title}의 매개변수 '{p.Name}'의 기본값";
        var x = bindExpr(p.Default! , c , expected: type);
        if (Unifier.IsVoid(x.Type))
            error(c , p.Default!.Pos , "반환값이 없는 함수의 결과는 기본값이 될수 없습니다.");
        else if (type is not null)
            x = coerce(x , type , c , p.Default!.Pos , what);
        if (errors.Count == before && x is not BError)
            defaults[(f, index)] = constArg(f , x , p , c , p.Default!.Pos , what)?.Symbol;
        return defaults[(f, index)];
    }

    /// <summary>부르지 않아도 기본값이 올바른지 확인. 제네릭 타입을 닫은 것은 쓰는 곳에서 (타입마다 다름)</summary>
    void checkDefaults(FunctionSymbol f)
    {
        if (f.Owner?.Template is not null || !f.Decl.Params.Any(p => p.Default is not null))
            return;
        ensureSignature(f);
        for (int i = 0 ; i < f.Decl.Params.Count ; i++)
            if (f.Decl.Params[i].Default is not null)
                defaultOf(f , i);
    }

    /// <summary>C#의 기본값 (<c>int count = 1</c>)을 빠진 인자로: 호스트 함수의 매개변수</summary>
    static BExpr hostDefault(System.Reflection.ParameterInfo p , JType type , SourcePos pos) => p.DefaultValue is object value
        ? new BProperty { Symbol = new PropertySymbol { Name = p.Name ?? "" , FullName = p.Name ?? "" , Type = type , IsConstant = true , Constant = value } , Type = type , Pos = pos }
        : p.ParameterType.IsValueType && Nullable.GetUnderlyingType(p.ParameterType) is null
            ? new BDefault { Type = type , Pos = pos }
            : new BLiteral { Kind = LiteralKind.Null , Type = type , Clr = p.ParameterType , Pos = pos , Done = true };
}
