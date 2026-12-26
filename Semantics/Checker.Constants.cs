using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

// 컴파일할 때 정해지는 값: const와 constexpr 변수, constexpr 매개변수에 넘긴 상수, enum의 멤버
sealed partial class Checker
{
    // ---------- 상수 선언 ----------

    /// <summary>아직 검사하지 않은 상수 (뒤에 선언한 전역 상수, enum의 멤버)와 그 값을 검사하는 일</summary>
    readonly Dictionary<VariableSymbol , Action> pendingConsts = new();

    /// <summary>상수의 값이 지금 필요하면 (enum의 멤버를 읽거나 constexpr 매개변수에 넘길 때) 선언한 곳까지 가지 않았어도 검사</summary>
    void ensureConst(VariableSymbol v)
    {
        if (pendingConsts.Count == 0 || !pendingConsts.Remove(v , out var bind))
            return;
        // a = b + 1, b = c + 1, ... 처럼 아래의 상수를 끝없이 따라가다 스택이 넘치지 않게
        if (RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            var outer = chained;
            chained = v;
            constChain++;
            try
            {
                bind();
            }
            finally
            {
                constChain--;
                chained = outer;
            }
        }
        else
            error(v.Unit! , v.Pos , tooDeep(v.Name));
    }

    // 아래의 상수를 따라가는 중이면 그 상수와 지금까지 거친 수 (스택이 모자랄 때 까닭을 알림)
    VariableSymbol? chained;
    int constChain;
    internal const int LongChain = 20;

    internal static string tooDeep(string name) => $"상수 '{name}'의 값을 구하려면 다른 상수를 너무 많이 거쳐야 합니다. 먼저 쓰이는 상수를 위에 선언하세요.";

    /// <summary>파일 최상위의 상수: 타입 이름을 정하고 (선언을 모을 때는 몰랐던 enum), 값이 먼저 필요하면 검사할수 있게 해 둠</summary>
    void deferConsts(UnitInfo unit , Ctx top)
    {
        foreach (var stmt in unit.Syntax.Statements)
        {
            if (stmt is not VarDeclStmt d || !unit.Root.TryGetValue(d.Name , out var s) || s is not VariableSymbol v || v.Pos != d.Pos || v.Unit != unit)
                continue;
            if (d.Type is not null && v.Type.Find() is TypeVar pending && tryResolveType(d.Type , unit , program.Root) is JType t)
                Unifier.Unify(pending , t);
            // 타입이 아직도 없으면 (import로 받을 타입) 선언한 곳에서 검사
            if (d.Const && d.Init is not null && (d.Type is null || v.Type.Find() is not TypeVar))
                pendingConsts[v] = () => bindConst(v , d , top.Copy());
        }
    }

    readonly HashSet<VariableSymbol> boundConsts = new();

    /// <summary>const와 constexpr 변수의 값을 검사 (계산은 마무리 단계에서). 먼저 필요해서 이미 검사했으면 그대로 둠</summary>
    void bindConst(VariableSymbol v , VarDeclStmt d , Ctx c , bool settled = false)
    {
        if (!boundConsts.Add(v))
            return;
        var value = bindExpr(d.Init! , c , expected: d.Type is null ? null : v.Type);
        if (Unifier.IsVoid(value.Type))
        {
            error(c , d.Init!.Pos , "반환값이 없는 함수의 결과는 대입할수 없습니다." , JyunoErrorCode.TypeMismatch);
            return;
        }
        v.Const = true;
        v.Constexpr = d.Constexpr;
        v.AnyCollection = d.Constexpr && d.Type is null && value.Type.Find() is TypeVar { Kind: VarKind.Collection };
        if (settled)
            Unifier.Resolve(value.Type);
        v.ConstInit = coerce(value , v.Type , c , d.Init!.Pos , $"'{d.Name}'의 값");
        program.Consts.Add(v);
    }

    void declareNamespaceConst(UnitInfo unit , VarDeclStmt d , NamespaceSymbol ns)
    {
        // 타입을 아직 모르면 (뒤에 선언한 enum) 값을 검사할 때 정함
        var v = new VariableSymbol {
            Name = d.Name , Scope = VarScope.Global , Const = true , Constexpr = d.Constexpr , Pos = d.Pos , Unit = unit ,
            Type = (d.Type is null ? null : tryResolveType(d.Type , unit , ns)) ?? new TypeVar()
        };
        ns.Members[d.Name] = v;
        pendingConsts[v] = () => {
            if (d.Init is null)
            {
                error(unit , d.Pos , $"{(d.Constexpr ? "constexpr" : "const")} '{d.Name}'에는 값이 필요합니다.");
                return;
            }
            if (d.Type is not null && v.Type.Find() is TypeVar pending)
                Unifier.Unify(pending , resolveType(d.Type , unit , ns));
            bindConst(v , d , constexprCtx(unit , ns , ns.FullName) , settled: d.Type is null && !d.Auto);
        };
    }

    /// <summary>상수를 읽는 식</summary>
    BExpr readConst(VariableSymbol v , Ctx c , SourcePos pos)
    {
        if (enumMembers.Contains(v) && v.Inline is null)
        {
            // enum의 멤버는 읽을 때 값이 있어야 함 (const와 constexpr 변수는 마무리 단계에서 계산)
            ensureConst(v);
            if (v.Inline is null)
            {
                if (computing.Contains(v))
                    error(c , pos , $"enum의 '{v.Name}'의 값이 자기 자신을 씁니다." , JyunoErrorCode.NotConstant);
                broken++;
                return new BError { Type = new TypeVar() , Pos = pos };
            }
        }
        else if (!bindingPath && v.Type.Find() is TypeVar { Kind: VarKind.Any })
            // 아래에 선언한 상수: 타입을 알아야 하는 식(인덱스, 멤버)에도 쓸수 있게
            ensureConst(v);
        BExpr read;
        if (v.Inline is BLiteral lit)
            read = copyLiteral(lit , pos);
        else
        {
            var type = v.Type;
            // 타입을 적지 않은 컬렉션은 읽는 자리마다 리스트나 배열 (복사본이므로)
            if (v.AnyCollection)
                type = new TypeVar(VarKind.Collection) { Element = v.Type.Find() switch {
                    TypeVar { Element: JType e } => e,
                    ArrayType a => a.Element,
                    _ => new TypeVar()
                } };
            read = new BVar { Symbol = v , Type = type , Pos = pos };
        }
        if (c.Narrowed is not null && c.Narrowed.TryGetValue(new Place(v) , out var narrowed) && read.Type.Find() is NullableType)
            read = new BConvert { Operand = read , Type = narrowed , Explicit = true , Narrowed = true , Pos = pos };
        return read;
    }

    /// <summary>import의 경로를 검사하는 중 (아래에 선언한 상수는 쓸수 없음. 그 상수가 불러올 이름을 쓸수도 있으므로)</summary>
    bool bindingPath;

    /// <summary>값을 계산하는 중인 enum의 멤버 (자기 자신을 쓰는지 확인)</summary>
    readonly HashSet<VariableSymbol> computing = new();
    /// <summary>값이 없는 (이미 오류를 알린) enum의 멤버를 읽은 횟수</summary>
    int broken;

    /// <summary>같은 상수를 새 자리에 (타입을 적지 않은 숫자는 자리마다 타입이 따로 정해짐)</summary>
    static BLiteral copyLiteral(BLiteral lit , SourcePos pos) => new() {
        Value = lit.Value , Kind = lit.Kind , Suffix = lit.Suffix , Pos = pos , Clr = lit.Clr , Done = lit.Done ,
        Type = lit.Type.Find() is TypeVar v ? new TypeVar(v.Kind) { Min = v.Min , Max = v.Max , Nullable = v.Nullable } : lit.Type
    };

    static BLiteral untypedInteger(BigInteger value , SourcePos pos) => new() {
        Value = value , Kind = LiteralKind.Integer , Type = new TypeVar(VarKind.IntLit) { Min = value , Max = value } , Pos = pos
    };

    /// <summary>constexpr 컬렉션(이나 그 원소인 컬렉션)을 읽는 식인지: 그 원소에는 대입할수 없음</summary>
    static VariableSymbol? constantTarget(BExpr e) => e switch {
        BVar { Symbol.Const: true } v when v.Type.Find() is ListType or ArrayType or TypeVar { Kind: VarKind.Collection } => v.Symbol,
        BIndex ix => constantTarget(ix.Target),
        _ => null
    };

    /// <summary>리스트나 배열을 바꾸는 라이브러리 함수면 바뀌는 인자의 자리 (아니면 null)</summary>
    static int? changedArg(LibraryFunctionSymbol lf , LibraryOverload o)
    {
        if (o.Host || o.Pure || !(lf.FullName.StartsWith("Jyuno.List." , StringComparison.Ordinal) || lf.FullName.StartsWith("Jyuno.Array." , StringComparison.Ordinal)))
            return null;
        if (lf.Name is "Remove" or "RemoveAll" or "Pop")
            return 0;
        if (o.Method.ReturnType != typeof(void) || lf.Name is "ForEach" or "Iter" or "Iteri" or "Iter2" or "Iteri2")
            return null;
        return lf.Name == "Blit" ? 2 : 0;
    }

    // ---------- 상수 계산 ----------

    /// <summary>컴파일할 때 정해지는 값이면 그 상수(<see cref="BLiteral"/>이나 <see cref="BConstList"/>), 아니면 오류를 넣고 null</summary>
    BExpr? constant(BExpr x , Ctx c , SourcePos pos , string what)
    {
        if (x is BError)
            return null;
        // 타입이 아직 정해지지 않은 숫자: 그대로 둠 (쓰는 자리에서 타입이 정해짐)
        if (untyped(x , pos) is BLiteral free)
            return free;
        int before = errors.Count;
        bindConstants(x);
        bool number = Unifier.NumericVar(x.Type);
        var value = evaluate(x is BLiteral lit ? copyLiteral(lit , pos) : x , c);
        if (value is null)
        {
            if (errors.Count == before)
                error(c , pos , $"{what}은 컴파일할 때 정해지는 값이어야 합니다. (상수, const, constexpr, enum의 멤버, 상수로 계산한 식)" , JyunoErrorCode.NotConstant);
            return null;
        }
        if (number && value is BLiteral { Value: object v } result)
        {
            if (integerValue(result) is BigInteger n)
                return untypedInteger(n , pos);
            if (v is double d)
                return new BLiteral { Value = d.ToString("R" , CultureInfo.InvariantCulture) , Kind = LiteralKind.Real , Type = new TypeVar(VarKind.RealLit) , Pos = pos };
        }
        return value;
    }

    BExpr? evaluate(BExpr x , Ctx c)
    {
        var saved = program.BindConst;
        program.BindConst = ensureConst;
        try
        {
            return Finalizer.Constant(program , x , c.Unit);
        }
        finally
        {
            program.BindConst = saved;
        }
    }

    /// <summary>식에 쓰인 상수 중 아직 검사하지 않은 것 (아래에 선언한 상수)을 검사</summary>
    void bindConstants(BExpr? x)
    {
        switch (x)
        {
            case BVar { Symbol.Const: true } v:
                ensureConst(v.Symbol);
                break;
            case BUnary u:
                bindConstants(u.Operand);
                break;
            case BConvert cv:
                bindConstants(cv.Operand);
                break;
            case BMember m:
                bindConstants(m.Target);
                break;
            case BBinary b:
                bindConstants(b.Left);
                bindConstants(b.Right);
                break;
            case BIndex ix:
                bindConstants(ix.Target);
                bindConstants(ix.Index);
                break;
            case BConditional c:
                bindConstants(c.Condition);
                bindConstants(c.WhenTrue);
                bindConstants(c.WhenFalse);
                break;
            case BLet l:
                bindConstants(l.Value);
                bindConstants(l.Body);
                break;
            case BSwitchValue s:
                bindConstants(s.Operand);
                break;
            case BCall call:
                foreach (var a in call.Args)
                    bindConstants(a);
                break;
            case BList list:
                foreach (var item in list.Items)
                    bindConstants(item);
                break;
        }
    }

    /// <summary>타입을 적지 않은 상수 (숫자, null)나 그런 상수끼리의 간단한 정수 계산. 아니면 null</summary>
    BLiteral? untyped(BExpr x , SourcePos pos)
    {
        if (x.Type.Find() is not TypeVar)
            return null;
        if (x is BLiteral lit)
            return copyLiteral(lit , pos);
        if (integerExpr(x , 0) is BigInteger n && n >= long.MinValue && n <= long.MaxValue)
            return untypedInteger(n , pos);
        if (x is BVar { Symbol: { Const: true } s })
        {
            ensureConst(s);
            if (s.ConstInit is BLiteral init && init.Type.Find() is TypeVar)
                return copyLiteral(init , pos);
        }
        return null;
    }

    BigInteger? integerExpr(BExpr x , int depth)
    {
        if (depth > 64 || x.Type.Find() is not TypeVar { Kind: VarKind.IntLit or VarKind.Integral or VarKind.Numeric , Nullable: false })
            return null;
        switch (x)
        {
            case BLiteral { Value: BigInteger v }:
                return v;
            case BVar { Symbol: { Const: true } s }:
                ensureConst(s);
                return s.ConstInit is BExpr init ? integerExpr(init , depth + 1) : null;
            case BUnary { Op: UnaryOp.Negate or UnaryOp.Plus } u when integerExpr(u.Operand , depth + 1) is BigInteger o:
                return u.Op == UnaryOp.Negate ? -o : o;
            case BBinary { Op: BinaryOp.Add or BinaryOp.Sub or BinaryOp.Mul or BinaryOp.Div or BinaryOp.Rem } b
                when integerExpr(b.Left , depth + 1) is BigInteger l && integerExpr(b.Right , depth + 1) is BigInteger r:
                return b.Op switch {
                    BinaryOp.Add => l + r,
                    BinaryOp.Sub => l - r,
                    BinaryOp.Mul => l * r,
                    _ => r.IsZero ? null : b.Op == BinaryOp.Div ? BigInteger.Divide(l , r) : BigInteger.Remainder(l , r)
                };
            default:
                return null;
        }
    }

    /// <summary>정수 상수의 값 (정수가 아니면 null)</summary>
    static BigInteger? integerValue(BLiteral lit) => lit.Value switch {
        BigInteger b => b,
        sbyte v => v, byte v => v, short v => v, ushort v => v, int v => v, uint v => v, long v => v, ulong v => v,
        _ => null
    };

    // ---------- constexpr 매개변수 ----------

    /// <summary>constexpr 매개변수의 타입: 바꿀수 없는 값이거나 그런 값의 리스트, 배열</summary>
    internal static bool constantType(JType t) => Immutable(t) || t.Find() switch {
        ListType l => constantType(l.Element),
        ArrayType a => constantType(a.Element),
        TypeVar => true,
        _ => false
    };

    void checkConstParams(FunctionSymbol f , IReadOnlyList<JType?> types , int first)
    {
        for (int i = 0 ; i < f.Decl.Params.Count ; i++)
            if (f.Decl.Params[i] is { Constexpr: true } p && types[i + first] is JType t && !constantType(t))
                error(f.Unit , p.Pos , $"constexpr 매개변수 '{p.Name}'의 타입은 숫자, char, bool, string이나 그 리스트, 배열이어야 합니다. ('{t.Show()}')" , JyunoErrorCode.TypeMismatch);
    }

    /// <summary>constexpr 매개변수를 쓸수 없는 선언 (생성자, 연산자, 람다, 프로퍼티)</summary>
    void rejectConstParams(UnitInfo? unit , IReadOnlyList<Param> ps , string what)
    {
        foreach (var p in ps)
            if (p.Constexpr)
                error(unit , p.Pos , $"{what}에는 constexpr 매개변수를 쓸수 없습니다. (함수와 메서드에만)");
    }

    /// <summary>constexpr 매개변수가 있는 함수를 함수 값으로 쓰면 오류 (함수 값으로 부르면 상수인지 알수 없음)</summary>
    bool constParamValue(FunctionSymbol f , Ctx c , SourcePos pos)
    {
        if (!f.ConstParams)
            return false;
        error(c , pos , $"'{f.Name}'에는 constexpr 매개변수가 있어서 함수 값으로 쓸수 없습니다. 상수를 넣어 부르는 람다를 쓰세요. (예: '{{ => {f.Name}{string.Concat(f.Decl.Params.Select(p => p.Constexpr ? " 1" : " " + p.Name))} }}')");
        return true;
    }

    static string endlessConstants(FunctionSymbol f) =>
        $"'{f.Name}'의 재귀 호출마다 constexpr 매개변수의 값이 바뀌어서 끝나지 않습니다. 바뀌는 값은 constexpr이 아닌 매개변수로 받거나 constexpr 함수를 쓰세요.";

    static void setConstArgs(FunctionInstance inst , ConstArg?[]? consts)
    {
        if (consts is null)
            return;
        int first = inst.Symbol.Owner is null ? 0 : 1;
        inst.ConstArgs = consts;
        inst.AllParamTypes = inst.ParamTypes;
        inst.ParamTypes = runtimeOnly(inst.AllParamTypes , consts , first);
    }

    /// <summary>constexpr 매개변수에 넘긴 값들을 상수로 (상수가 아닌 것이 있으면 오류를 넣고 null)</summary>
    ConstArg?[]? constArgs(FunctionSymbol f , IReadOnlyList<BExpr> bound , IReadOnlyList<Expr> args , Ctx c)
    {
        var result = new ConstArg?[f.Decl.Params.Count];
        bool ok = true;
        for (int i = 0 ; i < result.Length ; i++)
            if (f.Decl.Params[i].Constexpr)
                ok &= (result[i] = constArg(f , bound[i] , f.Decl.Params[i] , c , args[i].Pos)) is not null;
        return ok ? result : null;
    }

    ConstArg? constArg(FunctionSymbol f , BExpr x , Param p , Ctx c , SourcePos pos , string? what = null)
    {
        var symbol = new VariableSymbol { Name = p.Name , Scope = VarScope.Param , Const = true , Constexpr = true , Pos = p.Pos , Unit = f.Unit , Type = x.Type };
        what ??= $"{f.Title}의 constexpr 매개변수 '{p.Name}'에 넘기는 값";
        if (x is BError)
            return null;
        // 컬렉션 상수나 타입이 아직 정해지지 않은 상수의 이름을 그대로 넘김: 같은 상수를 씀 (복사하지 않음)
        if (x is BVar { Symbol: { Const: true } source } && untyped(x , pos) is null && x.Type.Find() is TypeVar or ListType or ArrayType)
        {
            ensureConst(source);
            if (!constantType(x.Type))
            {
                error(c , pos , $"{what}은(는) 숫자, char, bool, string이나 그 리스트, 배열이어야 합니다. ('{x.Type.Find().Show()}')" , JyunoErrorCode.TypeMismatch);
                return null;
            }
            var root = source;
            for (int i = 0 ; i < 64 && root.ConstInit is BVar { Symbol: { Const: true } next } ; i++)
                root = next;
            root.ConstKey ??= "@" + Interlocked.Increment(ref lastConstKey).ToString(CultureInfo.InvariantCulture);
            symbol.AnyCollection = p.Type is null && source.AnyCollection;
            symbol.ConstInit = x;
            program.Consts.Add(symbol);
            return new ConstArg { Key = root.ConstKey + ":" + typeKey(x.Type) , Symbol = symbol };
        }
        bool anyCollection = p.Type is null && x.Type.Find() is TypeVar { Kind: VarKind.Collection };
        var value = constant(x , c , pos , what);
        switch (value)
        {
            case BLiteral lit:
                symbol.Inline = lit;
                symbol.ConstInit = copyLiteral(lit , pos);
                symbol.Type = symbol.ConstInit.Type;
                return new ConstArg { Key = literalKey(lit) , Symbol = symbol };
            case BConstList list:
            {
                symbol.ConstInit = list;
                symbol.AnyCollection = anyCollection;
                symbol.Type = anyCollection ? new TypeVar(VarKind.Collection) { Element = list.Value.Element } : list.Type;
                program.Consts.Add(symbol);
                symbol.ConstKey = listKey(list);
                return new ConstArg { Key = symbol.ConstKey + ":" + typeKey(symbol.Type) , Symbol = symbol };
            }
            default:
                return null;
        }
    }

    static int lastConstKey;

    static string typeKey(JType t) => t.Find() switch {
        TypeVar { Kind: VarKind.Collection } v => "*" + typeKey(v.Element!),
        // 아직 정해지지 않은 타입은 같은 변수일 때만 같음 (같은 상수를 넘겼을 때)
        TypeVar v => "?" + v.Id.ToString(CultureInfo.InvariantCulture),
        ListType l => "L" + typeKey(l.Element),
        ArrayType a => "A" + typeKey(a.Element),
        NullableType n => "N" + typeKey(n.Inner),
        var other => other.Show()
    };

    static string literalKey(BLiteral lit)
    {
        string type = lit.Type.Find() is TypeVar v ? "?" + v.Kind : typeKey(lit.Type);
        string text = lit.Value switch {
            null => "null",
            string s => "\"" + s,
            char ch => "'" + ch,
            bool b => b ? "true" : "false",
            double d => BitConverter.DoubleToInt64Bits(d).ToString(CultureInfo.InvariantCulture),
            float d => BitConverter.DoubleToInt64Bits(d).ToString(CultureInfo.InvariantCulture),
            IFormattable n => n.ToString(null , CultureInfo.InvariantCulture),
            var other => other.ToString()!
        };
        return type + ":" + text;
    }

    static string listKey(BConstList list)
    {
        var sb = new StringBuilder("[");
        foreach (var item in list.Value.Items)
        {
            string key = item is BConstList inner ? listKey(inner) : literalKey((BLiteral)item);
            sb.Append(key.Length.ToString(CultureInfo.InvariantCulture)).Append('#').Append(key);
        }
        return sb.Append(']').ToString();
    }

    /// <summary>실행할 때 넘기는 매개변수만 (constexpr 매개변수는 빼고). <paramref name="first"/>: 앞의 this</summary>
    static T[] runtimeOnly<T>(IReadOnlyList<T> all , ConstArg?[] consts , int first) =>
        all.Where((_ , i) => i < first || consts[i - first] is null).ToArray();

    // ---------- enum ----------

    /// <summary>이 파일들이 선언한 enum의 멤버</summary>
    readonly HashSet<VariableSymbol> enumMembers = new();
    /// <summary>선언을 모으는 중 (enum의 값에 쓴 이름이 아직 없을수 있음)</summary>
    bool declaring;

    /// <summary>
    /// <c>enum Num { One = 1, 4 = Four }</c>: 멤버가 모두 상수인 네임스페이스. 값은 쓰일 때나 선언한 곳에서 계산
    /// </summary>
    void declareEnum(UnitInfo unit , EnumDecl e , NamespaceSymbol ns , bool topLevel)
    {
        var members = topLevel ? unit.Root : ns.Members;
        if (members.TryGetValue(e.Name , out var existing) && !(topLevel && unit.Previous is not null && existing is NamespaceSymbol { Enum: EnumDecl old } && !unit.Syntax.Statements.Contains(old)))
        {
            error(unit , e.Pos , $"'{e.Name}'이(가) 이미 있습니다." , JyunoErrorCode.DuplicateName);
            return;
        }
        if (topLevel && unit.Syntax.Statements.Any(s => s is NamespaceDecl n && n.Name[0] == e.Name))
        {
            error(unit , e.Pos , $"'{e.Name}'은(는) 이미 네임스페이스 이름입니다." , JyunoErrorCode.DuplicateName);
            return;
        }
        var sym = new NamespaceSymbol { Name = e.Name , Parent = ns , Enum = e };
        members[e.Name] = sym;
        if (topLevel)
            unit.Exports[e.Name] = sym;
        VariableSymbol? previous = null;
        foreach (var m in e.Members)
        {
            if (sym.Members.ContainsKey(m.Name))
            {
                error(unit , m.Pos , $"enum '{e.Name}'에 '{m.Name}'이(가) 두번 있습니다." , JyunoErrorCode.DuplicateName);
                continue;
            }
            var v = new VariableSymbol { Name = m.Name , Scope = VarScope.Global , Const = true , Pos = m.Pos , Unit = unit , Type = new TypeVar() };
            sym.Members[m.Name] = v;
            enumMembers.Add(v);
            var before = previous;
            pendingConsts[v] = () => {
                computing.Add(v);
                bindEnumMember(sym , v , m , before , unit);
                computing.Remove(v);
            };
            previous = v;
        }
    }

    /// <summary>enum의 값을 모두 계산 (쓰지 않아도 오류를 알림)</summary>
    void bindEnum(NamespaceSymbol sym , UnitInfo unit)
    {
        if (sym.Enum!.Base is not null)
            enumType(sym , unit);
        foreach (var m in sym.Members.Values.OfType<VariableSymbol>().ToList())
            ensureConst(m);
    }

    /// <summary>enum의 값의 타입: <c>base = 타입</c>, 없으면 값들의 타입 (여러 타입이 섞였으면 null)</summary>
    JType? enumType(NamespaceSymbol sym , UnitInfo unit)
    {
        if (sym.EnumType is not null)
            return sym.EnumType;
        if (sym.Enum!.Base is TypeSyntax b)
        {
            var t = resolveType(b , unit , sym.Parent);
            if (!Immutable(t))
            {
                error(unit , b.Pos , $"enum의 base는 숫자, char, bool, string이어야 합니다. ('{t.Show()}')" , JyunoErrorCode.TypeMismatch);
                t = PrimType.Long;
            }
            return sym.EnumType = t;
        }
        var values = new List<BLiteral>();
        foreach (var v in sym.Members.Values.OfType<VariableSymbol>().ToList())
        {
            ensureConst(v);
            if (v.Inline is BLiteral lit)
                values.Add(lit);
        }
        // 타입이 정해진 값들의 타입. 타입을 적지 않은 숫자는 그 타입이 될수 있으면 그 타입, 없으면 기본 타입 (정수만 있으면 long, 실수가 있으면 double)
        JType? common = null;
        foreach (var lit in values)
            if (lit.Type.Find() is var t and not TypeVar)
            {
                if (common is not null && !Unifier.SameType(common , t))
                    return null;
                common = t;
            }
        var free = values.Where(l => l.Type.Find() is TypeVar).ToList();
        if (free.Count > 0)
            common ??= free.Any(l => l.Kind == LiteralKind.Null) ? PrimType.Object
                : free.Any(l => l.Kind == LiteralKind.Real) ? PrimType.Double
                : free.All(l => integerValue(l) <= long.MaxValue) ? PrimType.Long : PrimType.ULong;
        foreach (var lit in free)
            if (!(lit.Kind == LiteralKind.Null ? Unifier.AcceptsNull(common!)
                : Unifier.Underlying(common!) is PrimType { IsNumeric: true } p && (integerValue(lit) is BigInteger n ? inRange(n , p) : !p.IsIntegral && !p.IsBigInt)))
                return null;
        return sym.EnumType = common;
    }

    /// <summary>타입 이름이 enum이면 그 값의 타입 (enum이 아니면 null)</summary>
    JType? enumTypeName(TypeSyntax t , UnitInfo unit , NamespaceSymbol ns)
    {
        if (t.Args.Count > 0 || findSymbol(t.Name.Split('.') , unit , ns) is not NamespaceSymbol { Enum: EnumDecl e } sym)
            return null;
        if (enumType(sym , unit) is JType found)
            return found;
        error(unit , t.Pos , $"enum '{e.Name}'의 값은 타입이 여러가지라서 타입 이름으로 쓸수 없습니다. enum 안에 'base = 타입'을 적거나 object를 쓰세요.");
        return PrimType.Object;
    }

    void bindEnumMember(NamespaceSymbol sym , VariableSymbol v , EnumMember m , VariableSymbol? previous , UnitInfo unit)
    {
        var e = sym.Enum!;
        var c = constexprCtx(unit , sym , sym.FullName);
        string title = $"enum '{e.Name}'의 '{m.Name}'";
        var want = m.Type is TypeSyntax mt ? resolveType(mt , unit , sym.Parent) : e.Base is not null ? enumType(sym , unit) : null;
        BLiteral? value = null;
        if (m.Value is null)
        {
            // C처럼 앞의 값 + 1 (처음이면 0)
            BigInteger next = 0;
            if (previous is not null)
            {
                ensureConst(previous);
                if (previous.Inline is null)
                    return; // 앞의 멤버에서 이미 오류
                if (integerValue(previous.Inline) is not BigInteger n)
                {
                    error(unit , m.Pos , $"{title}에는 값을 적어야 합니다. (앞의 '{previous.Name}'이(가) 정수가 아니라서 이어서 셀수 없습니다)");
                    return;
                }
                next = n + 1;
                if (previous.Inline.Type.Find() is not TypeVar)
                    want ??= previous.Inline.Type.Find();
            }
            value = untypedInteger(next , m.Pos);
        }
        else
        {
            int before = errors.Count, brokenBefore = broken;
            var x = bindExpr(m.Value , c , expected: want);
            if (errors.Count > before || broken > brokenBefore)
                return;
            value = constant(x , c , m.Value.Pos , title + "의 값") as BLiteral;
            if (value is null)
            {
                if (errors.Count == before)
                    error(unit , m.Pos , $"{title}의 값은 값 하나여야 합니다. (숫자, char, bool, string)");
                return;
            }
        }
        if (want is not null)
        {
            if (enumValue(value , want , c , title , e.Base is not null && m.Type is null) is not BLiteral fitted)
                return;
            // 멤버에 적은 타입도 base의 범위 안이어야 함
            if (m.Type is not null && e.Base is not null && enumType(sym , unit) is JType baseType)
            {
                if (enumValue(fitted , baseType , c , title , true) is not BLiteral inner)
                    return;
                fitted = inner;
            }
            value = fitted;
        }
        v.Inline = value;
        v.Type = value.Type;
    }

    /// <summary>enum의 값을 정한 타입으로 (정수는 범위 안에서만, 정보를 잃는 변환은 오류)</summary>
    BLiteral? enumValue(BLiteral value , JType want , Ctx c , string title , bool isBase)
    {
        want = want.Find();
        string rule = isBase ? $"base가 '{want.Show()}'라서 " : "";
        var target = Unifier.Underlying(want) as PrimType;
        if (value.Kind == LiteralKind.Null)
        {
            if (want is NullableType)
                return new BLiteral { Kind = LiteralKind.Null , Type = want , Pos = value.Pos , Clr = want.Clr , Done = true };
            error(c , value.Pos , $"{title}: {rule}null을 쓸수 없습니다." , JyunoErrorCode.TypeMismatch);
            return null;
        }
        if (value.Type.Find() is not TypeVar && Unifier.SameType(value.Type , want))
            return value;
        BExpr? converted = null;
        if (integerValue(value) is BigInteger n && target is { IsNumeric: true })
        {
            if (!inRange(n , target))
            {
                error(c , value.Pos , $"{title}: {n}이(가) '{target.Show()}'의 범위를 벗어났습니다." , JyunoErrorCode.ConstantOutOfRange);
                return null;
            }
            converted = new BLiteral { Value = n , Kind = LiteralKind.Integer , Type = target , Pos = value.Pos };
        }
        else if (value.Kind == LiteralKind.Real && target is { IsNumeric: true , IsIntegral: false , IsBigInt: false }
            && (value.Type.Find() is TypeVar || Unifier.Implicit(value.Type , target)))
            converted = value.Type.Find() is TypeVar
                ? new BLiteral { Value = value.Value , Kind = LiteralKind.Real , Type = target , Pos = value.Pos }
                : new BConvert { Operand = value , Type = target , Pos = value.Pos };
        else if (target is not null && Unifier.SameType(value.Type , target))
            converted = value;
        if (converted is null)
        {
            var actual = value.Type.Find() is TypeVar free ? Unifier.Default(free) : value.Type.Find();
            error(c , value.Pos , $"{title}: {rule}'{actual.Show()}' 값을 쓸수 없습니다." , JyunoErrorCode.TypeMismatch);
            return null;
        }
        if (want is NullableType)
            converted = new BConvert { Operand = converted , Type = want , Pos = value.Pos };
        return evaluate(converted , c) as BLiteral;
    }

    internal static bool inRange(BigInteger v , PrimType p) => p.Kind switch {
        Prim.SByte => v >= sbyte.MinValue && v <= sbyte.MaxValue,
        Prim.Byte => v >= byte.MinValue && v <= byte.MaxValue,
        Prim.Short => v >= short.MinValue && v <= short.MaxValue,
        Prim.UShort => v >= ushort.MinValue && v <= ushort.MaxValue,
        Prim.Int => v >= int.MinValue && v <= int.MaxValue,
        Prim.UInt => v >= uint.MinValue && v <= uint.MaxValue,
        Prim.Long => v >= long.MinValue && v <= long.MaxValue,
        Prim.ULong => v >= ulong.MinValue && v <= ulong.MaxValue,
        _ => true
    };

    /// <summary>네임스페이스의 상수와 enum의 값을 검사하는 문맥 (constexpr 함수처럼)</summary>
    static Ctx constexprCtx(UnitInfo unit , NamespaceSymbol ns , string name)
    {
        var body = new BodyInfo { Unit = unit , Return = PrimType.Object , Constexpr = true , Name = name };
        var scope = new Scope(null , body);
        return new Ctx { Body = body , Scope = scope , BodyScope = scope , Namespace = ns , Unit = unit , Constexpr = true , ConstantOnly = true };
    }

    static string constantPlace(Ctx c) => c.ConstantOnly ? "상수의 값" : "constexpr 함수";
}
