using System.Numerics;
using Jyuno.Execution;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

/// <summary>
/// 이름을 찾고 타입을 추론하며 <see cref="BStmt"/>/<see cref="BExpr"/> 트리를 만듭니다.
/// 파일의 문장을 위에서부터 차례로 검사하고, 함수는 처음 쓰이는 곳에서 그 인자 타입으로 검사합니다 (auto 함수는 인자 타입마다 따로).
/// </summary>
sealed partial class Checker
{
    readonly ScriptProgram program;
    List<Diagnostic> errors => program.Errors;

    public Checker(ScriptProgram program) => this.program = program;

    sealed class Scope
    {
        public Scope(Scope? parent , BodyInfo body)
        {
            Parent = parent;
            Body = body;
        }
        public readonly Scope? Parent;
        public readonly BodyInfo Body;
        public readonly Dictionary<string , VariableSymbol> Vars = new();
        /// <summary>
        /// 이 영역의 뒤쪽에서 선언하는(<c>auto x</c>, <c>int x</c>) 지역 변수의 이름과 자리.
        /// 그 앞에서 써도 같은 이름의 전역 변수나 필드가 아님 (전역 변수가 있는지에 따라 함수의 뜻이 바뀌지 않도록)
        /// </summary>
        public Dictionary<string , SourcePos>? Later;
    }

    /// <summary>검사 중인 본문 하나의 상태</summary>
    sealed class Ctx
    {
        public BodyInfo Body = null!;
        public Scope Scope = null!;
        /// <summary>함수 수준의 영역 (첫 대입으로 만드는 지역 변수가 들어감)</summary>
        public Scope BodyScope = null!;
        public NamespaceSymbol Namespace = null!;
        public UnitInfo Unit = null!;
        public int Loops;
        public bool InFinally;
        /// <summary>컴파일할 때 계산하는 곳: constexpr 함수의 본문, 네임스페이스의 상수와 enum의 값 (<see cref="ConstantOnly"/>)</summary>
        public bool Constexpr;
        public bool ConstantOnly;
        public bool HasValueReturn;
        /// <summary><c>unchecked { }</c> 안 (안에서 만든 람다도): 정수 계산이 넘치면 순환</summary>
        public bool Unchecked;
        public VariableSymbol? CatchVariable;
        /// <summary>null 검사 뒤의 좁힌 타입</summary>
        public Dictionary<Place , JType>? Narrowed;
        /// <summary>좁혔지만 뒤에서 다시 대입하는 변수: 나중에 부를수 있는 람다 안에서는 좁히지 않음</summary>
        public HashSet<Place>? Reassigned;
        /// <summary>둘러싼 if나 while의 조건이 null인지 확인한 자리: 그 안에서 null이 아닌 값을 대입하면 그때부터 좁힘</summary>
        public HashSet<Place>? NullChecked;
        /// <summary>REPL: 값만 있는 문장 허용</summary>
        public bool Interactive;
        /// <summary>메서드나 생성자를 검사 중: 그 타입 (필드와 메서드를 이름으로 찾음)</summary>
        public TypeSymbol? Owner;
        /// <summary>생성자 (클래스 본문)를 검사 중</summary>
        public bool InCtor;
        /// <summary>private 멤버를 쓸수 있는 타입 (그 타입의 메서드, 생성자, 프로퍼티, 본문의 연산자 오버로드 안)</summary>
        public TypeSymbol? Access;

        public Ctx Copy() => (Ctx)MemberwiseClone();
    }

    void error(UnitInfo? unit , SourcePos pos , string message , JyunoErrorCode code = JyunoErrorCode.Compile) => errors.Add(new Diagnostic(unit?.File , pos , message , code));
    void error(Ctx c , SourcePos pos , string message , JyunoErrorCode code = JyunoErrorCode.Compile) => error(c.Unit , pos , message , code);
    /// <summary>경고 (컴파일은 됨). auto 함수는 타입마다 본문을 다시 검사하므로 같은 자리의 같은 경고는 한번만</summary>
    void warning(Ctx c , SourcePos pos , string message , JyunoErrorCode code)
    {
        if (!program.Warnings.Exists(d => d.Pos.Equals(pos) && d.File == c.Unit?.File && d.Message == message))
            program.Warnings.Add(new Diagnostic(c.Unit?.File , pos , message , code , DiagnosticSeverity.Warning));
    }

    // ================= 파일 =================

    /// <summary>파일 하나를 검사 (import한 파일은 그 자리에서 재귀로)</summary>
    public void CheckUnit(UnitInfo unit , bool interactive = false)
    {
        unit.Checking = true;
        runaway.Clear();
        var top = new BodyInfo { IsTopLevel = true , Unit = unit , Return = PrimType.Object , Name = unit.File ?? "(코드)" };
        unit.TopLevel = top;
        var scope = new Scope(null , top);
        var c = new Ctx {
            Body = top , Scope = scope , BodyScope = scope , Namespace = program.Root , Unit = unit , Interactive = interactive
        };
        // 이전 조각(REPL)의 이름
        if (unit.Previous is UnitInfo prev)
        {
            foreach (var (name, sym) in prev.Root)
                unit.Root[name] = sym;
            unit.Usings.AddRange(prev.Usings);
        }
        declaring = true;
        declareTypes(unit , unit.Syntax.Statements , program.Root , topLevel: true);
        declare(unit , unit.Syntax.Statements , program.Root , topLevel: true);
        checkPendingConstraints(unit);
        collectGlobals(unit , unit.Syntax.Statements , c);
        declaring = false;
        deferConsts(unit , c);
        bindNamespaceConsts(unit , unit.Syntax.Statements , program.Root);
        resolveUsings(unit);
        collectLambdaDefinitions(unit , c);
        unit.Block = new BBlock { Line = 1 };
        int before = errors.Count;
        var (outer, made) = (created, created = new());
        bindStatements(unit.Syntax.Statements , unit.Block , c , topLevel: true);
        created = outer;
        if (errors.Count == before)
        {
            checkAssigned(unit.Block , unit , topLevel: true);
            warnMistypedVariables(unit.Block , made);
        }
        // 타입을 모두 적은 함수는 부르지 않아도 검사 (auto 함수는 부르는 곳의 타입으로 검사)
        foreach (var t in program.Types.Where(t => t.Unit == unit).ToList())
            ensureResolved(t);
        foreach (var f in program.Functions.Where(f => f.Unit == unit).Concat(program.Types.Where(t => t.IsInterface && t.Unit == unit).SelectMany(t => t.OwnMethods)).ToList())
            checkDefaults(f);
        // 확인하다 닫힌 제네릭 타입이 연산자를 더할수 있으므로 복사본으로
        foreach (var list in program.Operators.Values.ToList())
            foreach (var f in list.Where(f => f.Unit == unit).ToList())
                validOperator(f , list);
        foreach (var f in program.Functions.Where(f => f.Unit == unit && !f.Generic && f.Instances.Count == 0 && (f.Decl.Operator is null || operatorChecked.GetValueOrDefault(f))).ToList())
            getInstance(f , Array.Empty<JType>() , c , f.Decl.Pos);
        // 연산자와 메서드를 검사하다 새로 닫힌 제네릭 타입도 (다 찾을 때까지)
        for (int types = -1 ; types != program.Types.Count ;)
        {
            finishTypes(unit);
            types = program.Types.Count;
            bindObjectMethods(unit);
        }
        resolveUsings(unit);
        foreach (var (name, pos) in unit.PendingUsings)
            error(unit , pos , $"네임스페이스 '{string.Join("." , name)}'이(가) 없습니다." , JyunoErrorCode.UndefinedName);
        unit.PendingUsings.Clear();
        if (errors.Count == before)
            warnUnknownNames(unit);
        unit.Checking = false;
        unit.Checked = true;
        program.PendingUnits.Add(unit);
    }

    // ---------- 선언 모으기 ----------
    void declare(UnitInfo unit , IReadOnlyList<Stmt> statements , NamespaceSymbol ns , bool topLevel)
    {
        bool usingsAllowed = topLevel;
        foreach (var stmt in statements)
        {
            switch (stmt)
            {
                case UsingStmt u:
                    if (!usingsAllowed)
                    {
                        error(unit , u.Pos , "using은 파일 맨 위(다른 문장보다 앞)에만 쓸수 있습니다.");
                        break;
                    }
                    unit.PendingUsings.Add((u.Name, u.Pos));
                    continue;
                case FuncDecl { Operator: not null } op:
                    declareOperator(unit , op , ns);
                    break;
                case FuncDecl f:
                    declareFunction(unit , f , ns , topLevel);
                    break;
                case TypeDecl td:
                {
                    // 타입은 declareTypes에서 등록함. 타입 안의 연산자 오버로드는 여기서 (메서드가 아님, 그 타입의 private 멤버를 씀)
                    var owner = (topLevel ? unit.Root : ns.Members).TryGetValue(td.Name , out var ts) && ts is TypeSymbol { Decl: var dd } t && dd == td ? t : null;
                    foreach (var inner in td.Body.Statements)
                        if (inner is FuncDecl { Operator: not null } op)
                        {
                            // 제네릭 타입 안의 연산자는 타입을 닫을 때 등록함 (close). 여기서는 모양만 확인
                            if (td.TypeParams.Count == 0)
                                declareOperator(unit , op , ns , owner);
                            else if (!op.Params.Any(p => p.Type is TypeSyntax pt && isSelfType(pt , td)))
                                error(unit , op.Pos , $"제네릭 타입 안의 operator{op.Operator}는 매개변수 하나가 그 타입 자신({td.Name}<{string.Join(", " , td.TypeParams.Select(tp => tp.Name))}>)이어야 합니다.");
                        }
                    break;
                }
                case NamespaceDecl n:
                {
                    var inner = ns;
                    bool ok = true;
                    foreach (var part in n.Name)
                    {
                        if (inner == program.Root && part == "Jyuno" && !program.DeclaringPrelude)
                        {
                            error(unit , n.Pos , "Jyuno 네임스페이스에는 선언할수 없습니다. (Jyuno가 제공하는 이름에 쓰임)");
                            ok = false;
                            break;
                        }
                        if (inner.Members.TryGetValue(part , out var existing))
                        {
                            if (existing is NamespaceSymbol { Enum: null } nsym)
                            {
                                inner = nsym;
                                continue;
                            }
                            error(unit , n.Pos , $"'{part}'은(는) 이미 네임스페이스가 아닌 이름입니다." , JyunoErrorCode.DuplicateName);
                            ok = false;
                            break;
                        }
                        var created = new NamespaceSymbol { Name = part , Parent = inner };
                        inner.Members[part] = created;
                        inner = created;
                    }
                    if (ok)
                    {
                        if (inner.Reserved && !program.DeclaringPrelude)
                            error(unit , n.Pos , $"{inner.FullName} 네임스페이스에는 선언할수 없습니다.");
                        else
                            declare(unit , n.Body.Statements , inner , topLevel: false);
                    }
                    break;
                }
                case VarDeclStmt { Const: true } when !topLevel:
                    // 네임스페이스의 const
                    if (ns.Members.ContainsKey(((VarDeclStmt)stmt).Name))
                        error(unit , stmt.Pos , $"'{((VarDeclStmt)stmt).Name}'이(가) 이미 있습니다." , JyunoErrorCode.DuplicateName);
                    else
                        declareNamespaceConst(unit , (VarDeclStmt)stmt , ns);
                    break;
                case VarDeclStmt d when !topLevel:
                    // 네임스페이스의 변수 (전역 변수처럼 쓰고, 밖에서는 'Ns.x')
                    declareNamespaceVariable(unit , d.Name , d.Pos , d.Type , ns , declaration: true , d.Private);
                    break;
                case AssignStmt { Target: NameExpr { Global: false } n , Op: null } a when !topLevel:
                    declareNamespaceVariable(unit , n.Name , n.Pos , null , ns , declaration: false , a.Private);
                    break;
                case EnumDecl e:
                    declareEnum(unit , e , ns , topLevel);
                    break;
                default:
                    if (!topLevel)
                        error(unit , stmt.Pos , "네임스페이스 안에는 함수, 타입, enum, 네임스페이스, 변수 선언과 대입(x = 값), const, constexpr만 쓸수 있습니다.");
                    break;
            }
            usingsAllowed = false;
        }
    }

    // 네임스페이스의 const와 enum의 값 (상수만 쓸수 있으므로 constexpr 함수처럼 검사)
    void bindNamespaceConsts(UnitInfo unit , IReadOnlyList<Stmt> statements , NamespaceSymbol ns)
    {
        foreach (var stmt in statements)
        {
            if (stmt is NamespaceDecl n)
            {
                NamespaceSymbol? inner = ns;
                foreach (var part in n.Name)
                    inner = inner is not null && inner.Members.TryGetValue(part , out var m) ? m as NamespaceSymbol : null;
                if (inner is not null)
                    bindNamespaceConsts(unit , n.Body.Statements , inner);
            }
            else if (stmt is VarDeclStmt { Const: true } d && ns != program.Root && ns.Members.TryGetValue(d.Name , out var s) && s is VariableSymbol v)
                ensureConst(v);
            // 최상위의 enum은 선언한 곳에서 (위에서 import한 이름도 쓸수 있게)
            else if (stmt is EnumDecl e && ns != program.Root && ns.Members.TryGetValue(e.Name , out var es) && es is NamespaceSymbol { Enum: EnumDecl decl } sym && decl == e)
                bindEnum(sym , unit);
        }
    }

    void resolveUsings(UnitInfo unit)
    {
        for (int i = 0 ; i < unit.PendingUsings.Count ; i++)
        {
            if (findNamespace(unit.PendingUsings[i].name) is NamespaceSymbol target)
            {
                if (!unit.Usings.Contains(target))
                    unit.Usings.Add(target);
                unit.PendingUsings.RemoveAt(i--);
            }
        }
    }

    NamespaceSymbol? findNamespace(IReadOnlyList<string> name)
    {
        NamespaceSymbol ns = program.Root;
        foreach (var part in name)
        {
            if (!ns.Members.TryGetValue(part , out var m) || m is not NamespaceSymbol inner)
                return null;
            ns = inner;
        }
        return ns;
    }

    void declareFunction(UnitInfo unit , FuncDecl f , NamespaceSymbol ns , bool topLevel)
    {
        var members = topLevel ? unit.Root : ns.Members;
        if (members.TryGetValue(f.Name , out var existing) && !(unit.Previous is not null && existing is FunctionSymbol))
        {
            error(unit , f.Pos , $"'{f.Name}'이(가) 이미 있습니다. (2.0은 이름이 같은 함수를 여러개 둘수 없습니다)" , JyunoErrorCode.DuplicateName);
            return;
        }
        if (f.Params.Count > DelegateTypes.MaxParams)
        {
            error(unit , f.Pos , $"매개변수는 {DelegateTypes.MaxParams}개까지입니다.");
            return;
        }
        var sym = new FunctionSymbol { Name = f.Name , Decl = f , Namespace = ns , Unit = unit , Constexpr = f.Constexpr };
        if (f.TypeParams.Count > 0)
        {
            declareGenericFunction(sym , f , unit , ns);
            members[f.Name] = sym;
            if (topLevel)
                unit.Exports[f.Name] = sym;
            program.Functions.Add(sym);
            return;
        }
        // 타입 이름이 아직 없으면 (import로 받을 타입) 처음 쓸 때 정함
        bool known = f.Params.All(p => p.Type is null || tryResolveType(p.Type , unit , ns) is not null)
            && (f.ReturnType is null || tryResolveType(f.ReturnType , unit , ns) is not null);
        if (known)
            resolveSignature(sym);
        else
        {
            sym.SignaturePending = true;
            sym.DeclaredParams = new JType?[f.Params.Count];
        }
        var seen = new HashSet<string>();
        foreach (var p in f.Params)
            if (!seen.Add(p.Name))
                error(unit , p.Pos , $"매개변수 '{p.Name}'이(가) 두번 있습니다." , JyunoErrorCode.DuplicateName);
        sym.ConstParams = f.Params.Any(p => p.Constexpr);
        sym.Generic = f.ReturnType is null || sym.ConstParams || f.Params.Any(p => p.Type is null);
        members[f.Name] = sym;
        if (topLevel)
            unit.Exports[f.Name] = sym;
        program.Functions.Add(sym);
    }

    // 람다를 대입한 전역 변수 (auto f = { ... }): 함수 선언(auto f { ... })과 달리 호이스팅하지 않음.
    // 최상위 코드가 그 대입보다 먼저 쓰면 컴파일 오류 (함수 안에서 쓰는 것은 부를 때 대입했는지 모르므로 실행 때 null)
    readonly HashSet<VariableSymbol> lambdaPending = new();
    readonly Dictionary<Stmt , VariableSymbol> lambdaDefinitions = new();

    void collectLambdaDefinitions(UnitInfo unit , Ctx c)
    {
        foreach (var stmt in unit.Syntax.Statements)
        {
            string? name = stmt switch {
                VarDeclStmt { Init: LambdaExpr } d => d.Name,
                AssignStmt { Target: NameExpr { Global: false } n , Op: null , Value: LambdaExpr } => n.Name,
                _ => null
            };
            if (name is null || lookup(name , c , false , stmt.Pos , quiet: true) is not VariableSymbol { Scope: VarScope.Global } v || lambdaPending.Contains(v))
                continue;
            lambdaPending.Add(v);
            lambdaDefinitions[stmt] = v;
        }
    }

    void checkLambdaHoist(VariableSymbol v , Ctx c , SourcePos pos)
    {
        if (lambdaPending.Count > 0 && c.Body.IsTopLevel && lambdaPending.Remove(v))
            error(c , pos , $"'{v.Name}'은(는) 람다를 대입한 변수라서 대입하기 전에는 쓸수 없습니다. 먼저 쓰려면 함수로 선언하세요: 'auto {v.Name} {{ ... }}' (함수 선언은 호이스팅됨)" , JyunoErrorCode.UnassignedVariable);
    }

    /// <summary>
    /// <c>Vec2 operator+{ Vec2 a, Vec2 b => ... }</c>: 이름으로는 부를수 없고, 피연산자의 타입이 맞는 연산에 쓰임.
    /// 매개변수 하나는 단항 연산자 (-, +, ~, !)
    /// </summary>
    void declareOperator(UnitInfo unit , FuncDecl f , NamespaceSymbol ns , TypeSymbol? access = null)
    {
        string op = f.Operator!;
        int n = f.Params.Count;
        bool unary = op is "-" or "+" or "~" or "!";
        bool binary = op is not ("~" or "!");
        if (!(n == 1 && unary || n == 2 && binary))
        {
            error(unit , f.Pos , $"operator{op}의 매개변수는 {(unary && binary ? "1개(단항)나 2개" : unary ? "1개" : "2개")}여야 합니다.");
            return;
        }
        foreach (var p in f.Params)
            if (p.Type is null)
            {
                error(unit , p.Pos , $"연산자 오버로드의 매개변수에는 타입을 적어야 합니다. (예: 'Vec2 {p.Name}')");
                return;
            }
        if (f.Params.Count == 2 && f.Params[0].Name == f.Params[1].Name)
        {
            error(unit , f.Params[1].Pos , $"매개변수 '{f.Params[1].Name}'이(가) 두번 있습니다." , JyunoErrorCode.DuplicateName);
            return;
        }
        rejectConstParams(unit , f.Params , "연산자 오버로드");
        var sym = new FunctionSymbol { Name = "operator" + op , Decl = f , Namespace = ns , Unit = unit , AccessType = access };
        bool known = f.Params.All(p => tryResolveType(p.Type! , unit , ns) is not null)
            && (f.ReturnType is null || tryResolveType(f.ReturnType , unit , ns) is not null);
        if (known)
            resolveSignature(sym);
        else
        {
            sym.SignaturePending = true;
            sym.DeclaredParams = new JType?[n];
        }
        sym.Generic = f.ReturnType is null;
        string key = n == 1 ? op + "x" : op;
        if (!program.Operators.TryGetValue(key , out var list))
            program.Operators[key] = list = new();
        list.Add(sym);
        program.Functions.Add(sym);
    }

    /// <summary>제네릭 타입 <c>Vec&lt;T&gt;</c> 안에서 그 타입 자신을 적은 표기인지 (<c>Vec&lt;T&gt;</c>, 타입 매개변수를 그 순서로)</summary>
    static bool isSelfType(TypeSyntax t , TypeDecl d) =>
        t.Name == d.Name && !t.Nullable && t.ArrayRank == 0 && t.Args.Count == d.TypeParams.Count
        && t.Args.Select((a , i) => a.Args.Count == 0 && !a.Nullable && a.ArrayRank == 0 && a.Name == d.TypeParams[i].Name).All(x => x);

    readonly Dictionary<FunctionSymbol , bool> operatorChecked = new();

    /// <summary>연산자 오버로드의 매개변수 확인 (처음 쓸 때): 하나 이상이 스크립트의 클래스나 구조체, 같은 모양이 둘이면 오류</summary>
    bool validOperator(FunctionSymbol f , List<FunctionSymbol> all)
    {
        if (operatorChecked.TryGetValue(f , out bool ok))
            return ok;
        operatorChecked[f] = false;
        ensureSignature(f);
        var ps = f.DeclaredParams.Select(p => p!.Find()).ToArray();
        if (!ps.Any(p => p is UserType))
        {
            error(f.Unit , f.Decl.Pos , $"'{f.Name}'의 매개변수 중 하나 이상은 스크립트의 클래스, 구조체, 인터페이스여야 합니다. ({string.Join(", " , ps.Select(p => p.Show()))})");
            return false;
        }
        foreach (var other in all)
        {
            if (other == f || other.Decl.Params.Count != f.Decl.Params.Count || !operatorChecked.TryGetValue(other , out bool otherOk) || !otherOk)
                continue;
            if (other.DeclaredParams.Zip(ps , (a , b) => Unifier.SameType(a! , b)).All(x => x))
            {
                error(f.Unit , f.Decl.Pos , $"'{f.Name}' ({string.Join(", " , ps.Select(p => p.Show()))})이(가) 이미 있습니다." , JyunoErrorCode.DuplicateName);
                return false;
            }
        }
        operatorChecked[f] = true;
        return true;
    }

    void resolveSignature(FunctionSymbol f)
    {
        f.SignaturePending = false;
        if (f.TypeParams is not null)
            return;
        var saved = typeEnv;
        typeEnv = f.Env;
        try
        {
            resolveSignatureCore(f);
        }
        finally
        {
            typeEnv = saved;
        }
    }

    void resolveSignatureCore(FunctionSymbol f)
    {
        f.DeclaredParams = f.Decl.Params.Select(p => p.Type is null ? null : resolveType(p.Type , f.Unit , f.Namespace)).ToArray();
        f.DeclaredReturn = f.Decl.ReturnType is null ? null : resolveType(f.Decl.ReturnType , f.Unit , f.Namespace);
        if (f.ConstParams)
            checkConstParams(f , f.DeclaredParams , 0);
    }

    /// <summary>매개변수 타입을 아직 정하지 않은 함수면 지금 정함</summary>
    void ensureSignature(FunctionSymbol f)
    {
        if (f.SignaturePending)
            resolveSignature(f);
    }

    // 최상위 코드가 대입하는 이름과 블록 밖에서 선언한 이름은 전역 변수 (함수가 선언 위치와 관계없이 쓸수 있도록 미리 만듦)
    // hidden: 둘러싼 블록의 지역 변수, for와 catch의 변수 (그 안의 어느 블록에서 대입해도 전역 변수가 아님)
    void collectGlobals(UnitInfo unit , IReadOnlyList<Stmt> statements , Ctx c , IReadOnlyCollection<string>? hidden = null)
    {
        if (statements != unit.Syntax.Statements)
            foreach (var stmt in statements)
                if (stmt is VarDeclStmt local)
                {
                    unit.BlockLocals.TryAdd(local.Name , local.Pos);
                    hidden = hide(hidden , local.Name);
                }
        foreach (var stmt in statements)
        {
            switch (stmt)
            {
                case VarDeclStmt when statements != unit.Syntax.Statements:
                    break; // 블록 안의 선언은 그 블록의 지역 변수
                case VarDeclStmt d:
                    addGlobal(unit , d.Name , d.Pos , d.Type is null ? null : tryResolveType(d.Type , unit , program.Root) , d.Const , declaration: true);
                    break;
                case AssignStmt { Target: NameExpr { Global: false } n , Op: null }:
                    if (hidden?.Contains(n.Name) != true && lookup(n.Name , c , false , n.Pos , quiet: true) is null)
                        addGlobal(unit , n.Name , n.Pos , null , false , declaration: false);
                    break;
                case IfStmt i:
                    collectGlobals(unit , i.Then.Statements , c , hidden);
                    if (i.Else is BlockStmt eb)
                        collectGlobals(unit , eb.Statements , c , hidden);
                    else if (i.Else is IfStmt ei)
                        collectGlobals(unit , new[] { ei } , c , hidden);
                    break;
                case WhileStmt w:
                    collectGlobals(unit , w.Body.Statements , c , hidden);
                    break;
                case RepeatStmt r:
                    collectGlobals(unit , r.Body.Statements , c , hidden);
                    break;
                case ForStmt f:
                    collectGlobals(unit , f.Body.Statements , c , hide(hidden , f.Variable));
                    break;
                case TtlStmt t:
                    collectGlobals(unit , t.Body.Statements , c , hidden);
                    break;
                case YieldStmt y:
                    collectGlobals(unit , y.Body.Statements , c , hidden);
                    break;
                case LockStmt l:
                    collectGlobals(unit , l.Body.Statements , c , hidden);
                    break;
                case TryStmt t:
                    collectGlobals(unit , t.Body.Statements , c , hidden);
                    if (t.Catch is not null)
                        collectGlobals(unit , t.Catch.Statements , c , hide(hidden , t.CatchVariable));
                    if (t.Finally is not null)
                        collectGlobals(unit , t.Finally.Statements , c , hidden);
                    break;
                case BlockStmt b:
                    collectGlobals(unit , b.Statements , c , hidden);
                    break;
                case ExprStmt { Expr: SwitchExpr s }:
                    foreach (var body in switchBodies(s))
                        collectGlobals(unit , body , c , hidden);
                    break;
            }
        }
    }

    /// <summary>
    /// 본문이나 블록이 선언하는 지역 변수를 <see cref="Scope.Later"/>에 모음 (람다 안은 빼고).
    /// 함수와 람다의 지역 변수는 본문 전체의 것이라 안쪽 블록까지 (<paramref name="nested"/>), 파일 최상위의 블록은 그 블록만
    /// </summary>
    static void collectLater(IReadOnlyList<Stmt> statements , Scope scope , bool nested , bool ctor = false)
    {
        foreach (var stmt in statements)
        {
            // 생성자 본문의 선언은 필드 (상수는 지역)
            if (stmt is VarDeclStmt d && (!ctor || d.Const))
                (scope.Later ??= new()).TryAdd(d.Name , d.Pos);
            if (nested)
                foreach (var block in innerBlocks(stmt))
                    collectLater(block , scope , nested , ctor);
        }
    }

    /// <summary>문장 바로 안의 블록들 (람다와 선언의 본문은 빼고)</summary>
    static IEnumerable<IReadOnlyList<Stmt>> innerBlocks(Stmt stmt) => stmt switch {
        IfStmt { Else: BlockStmt e } i => new[] { i.Then.Statements , e.Statements },
        IfStmt { Else: IfStmt e } i => new[] { i.Then.Statements , new Stmt[] { e } },
        IfStmt i => new[] { i.Then.Statements },
        WhileStmt w => new[] { w.Body.Statements },
        RepeatStmt r => new[] { r.Body.Statements },
        ForStmt f => new[] { f.Body.Statements },
        TtlStmt t => new[] { t.Body.Statements },
        YieldStmt y => new[] { y.Body.Statements },
        LockStmt l => new[] { l.Body.Statements },
        TryStmt t => new[] { t.Body , t.Catch , t.Finally }.Where(b => b is not null).Select(b => b!.Statements),
        BlockStmt b => new[] { b.Statements },
        ExprStmt { Expr: SwitchExpr s } => switchBodies(s),
        _ => Array.Empty<IReadOnlyList<Stmt>>()
    };

    /// <summary>안쪽 블록에서 전역 변수나 필드로 모으지 않을 이름에 for나 catch의 변수를 더함</summary>
    static IReadOnlyCollection<string>? hide(IReadOnlyCollection<string>? hidden , string? name)
    {
        if (name is null)
            return hidden;
        var set = hidden is null ? new HashSet<string>() : new HashSet<string>(hidden);
        set.Add(name);
        return set;
    }

    void addGlobal(UnitInfo unit , string name , SourcePos pos , JType? type , bool isConst , bool declaration)
    {
        if (unit.Root.TryGetValue(name , out var existing))
        {
            // REPL: 이전 조각의 변수는 그대로 쓰고, 다시 선언하면 새 변수로 가림
            bool replace = declaration && unit.Previous is not null && existing is VariableSymbol ev && ev.Unit != unit;
            if (!replace)
                return; // 같은 파일에서 두번째: 검사할 때 오류
        }
        var sym = new VariableSymbol {
            Name = name , Scope = VarScope.Global , Type = type ?? new TypeVar() , Pos = pos , Unit = unit , Const = isConst
        };
        unit.Root[name] = sym;
        unit.Exports[name] = sym;
        unit.Globals.Add(sym);
        program.Globals.Add(sym);
    }

    /// <summary>
    /// 네임스페이스 안의 변수 (<c>namespace Game { int score = 0 }</c>): 전역 변수와 같이 프로그램에 하나이고,
    /// 네임스페이스 안(안쪽 네임스페이스 포함)에서는 짧은 이름, 밖에서는 <c>Game.score</c>로 씀.
    /// 값은 실행이 그 네임스페이스 블록에 왔을 때 위에서부터 넣음 (그 전에는 타입의 기본값).
    /// 네임스페이스 안의 <c>x = 값</c>은 바깥 이름에 대입하지 않고 그 네임스페이스의 변수를 만듦 (이미 있으면 대입)
    /// </summary>
    void declareNamespaceVariable(UnitInfo unit , string name , SourcePos pos , TypeSyntax? typeSyntax , NamespaceSymbol ns , bool declaration , bool isPrivate)
    {
        if (isPrivate)
        {
            error(unit , pos , "네임스페이스의 변수에는 private을 쓸수 없습니다. (private은 클래스와 구조체의 필드에만)");
            return;
        }
        if (ns.Members.TryGetValue(name , out var existing))
        {
            if (existing is VariableSymbol { Const: false , Scope: VarScope.Global } ev)
            {
                // REPL: 이전 조각의 변수를 다시 선언하면 새 변수로 가림
                bool replace = declaration && unit.Previous is not null && ev.Unit != unit;
                if (!replace)
                {
                    // 대입이면 그 변수에 대입 (검사할 때), 같은 파일의 두번째 선언은 검사할 때 오류
                    if (declaration && ev.Unit != unit)
                        error(unit , pos , $"'{ns.FullName}.{name}'이(가) 이미 있습니다." , JyunoErrorCode.DuplicateName);
                    return;
                }
            }
            else
            {
                error(unit , pos , $"'{name}'이(가) 이미 있습니다." , JyunoErrorCode.DuplicateName);
                return;
            }
        }
        var sym = new VariableSymbol {
            Name = name , Scope = VarScope.Global , Pos = pos , Unit = unit ,
            Type = (typeSyntax is null ? null : tryResolveType(typeSyntax , unit , ns)) ?? new TypeVar()
        };
        ns.Members[name] = sym;
        unit.Globals.Add(sym);
        program.Globals.Add(sym);
    }

    // ---------- 타입 표기 ----------

    /// <summary>타입 표기 (없는 타입 이름이 있으면 오류 없이 null)</summary>
    JType? tryResolveType(TypeSyntax t , UnitInfo unit , NamespaceSymbol ns)
    {
        if (!knownTypeNames(t , unit , ns))
            return null;
        return resolveType(t , unit , ns);
    }

    bool knownTypeNames(TypeSyntax t , UnitInfo unit , NamespaceSymbol ns)
    {
        if (PrimType.FromName(t.Name) is null && t.Name is not ("List" or "Func" or "Action" or "Error") && typeEnv?.ContainsKey(t.Name) != true && findSymbol(t.Name.Split('.') , unit , ns) is not (TypeSymbol or NamespaceSymbol { Enum: not null })
            && !program.Runtime.Registry.Names.ContainsKey(t.Name))
            return false;
        // 선언을 모으는 중에는 base를 적지 않은 enum의 타입(값의 타입)을 아직 모름
        if (declaring && findSymbol(t.Name.Split('.') , unit , ns) is NamespaceSymbol { Enum.Base: null , EnumType: null })
            return false;
        return t.Args.All(a => knownTypeNames(a , unit , ns));
    }

    JType resolveType(TypeSyntax t , UnitInfo unit , NamespaceSymbol? ns = null)
    {
        ns ??= program.Root;
        JType result;
        if (PrimType.FromName(t.Name) is PrimType p)
        {
            if (t.Args.Count > 0)
                error(unit , t.Pos , $"{t.Name}에는 타입 인자를 쓸수 없습니다.");
            result = p;
        }
        else if (t.Args.Count == 0 && typeEnv is not null && typeEnv.TryGetValue(t.Name , out var param))
            result = param;
        else
        {
            switch (t.Name)
            {
                case "List" when t.Args.Count == 1:
                    result = new ListType(resolveType(t.Args[0] , unit , ns));
                    break;
                case "Func" when t.Args.Count >= 1:
                    result = new FuncType(t.Args.Take(t.Args.Count - 1).Select(a => resolveType(a , unit , ns)).ToList() , resolveType(t.Args[^1] , unit , ns));
                    break;
                case "Action":
                    result = new FuncType(t.Args.Select(a => resolveType(a , unit , ns)).ToList() , PrimType.Void);
                    break;
                case "Error":
                    result = ErrorType.Instance;
                    break;
                default:
                    if (enumTypeName(t , unit , ns) is JType enumValue)
                    {
                        result = enumValue;
                        break;
                    }
                    if (findType(t.Name.Split('.') , unit , ns) is TypeSymbol user && (t.Args.Count == 0 || user.IsTemplate))
                    {
                        if (user.IsTemplate)
                        {
                            if (t.Args.Count == 0)
                            {
                                error(unit , t.Pos , $"'{user.Name}'은(는) 제네릭 타입이라서 타입 인자가 필요합니다. (예: {user.Name}<{string.Join(", " , user.TypeParams!.Select(_ => "int"))}>)" , JyunoErrorCode.ArgumentCount);
                                result = PrimType.Object;
                            }
                            else
                                result = close(user , t.Args.Select(a => resolveType(a , unit , ns)).ToArray() , unit , t.Pos);
                            break;
                        }
                        result = user.Type;
                        break;
                    }
                    if (program.Runtime.Registry.Names.TryGetValue(t.Name , out var lib))
                    {
                        // Tuple<A, B, C>: 이름 하나로 두 크기
                        if (lib == typeof(ValueTuple<,>) && t.Args.Count == 3)
                            lib = typeof(ValueTuple<,,>);
                        int arity = lib.IsGenericTypeDefinition ? lib.GetGenericArguments().Length : 0;
                        if (t.Args.Count != arity)
                        {
                            error(unit , t.Pos , arity == 0 ? $"{t.Name}에는 타입 인자를 쓸수 없습니다." : $"{t.Name}에는 타입 인자 {arity}개가 필요합니다." , JyunoErrorCode.ArgumentCount);
                            result = PrimType.Object;
                            break;
                        }
                        result = new ClrType(lib , t.Args.Select(a => resolveType(a , unit , ns)).ToArray());
                        break;
                    }
                    error(unit , t.Pos , $"알수 없는 타입 '{t}'입니다." , JyunoErrorCode.UndefinedName);
                    result = PrimType.Object;
                    break;
            }
        }
        if (t.Nullable)
        {
            if (result is PrimType { Kind: Prim.Void })
                error(unit , t.Pos , "void?는 쓸수 없습니다.");
            else
                result = new NullableType(result);
        }
        for (int i = 0 ; i < t.ArrayRank ; i++)
            result = new ArrayType(result);
        return result;
    }

    // ================= 함수 인스턴스 =================

    /// <summary>제네릭 함수의 타입 인자를 정하지 못함 (오류는 이미 넣음)</summary>
    sealed class GenericGiveUp : Exception { }

    const int MaxInstanceNesting = 32;

    /// <summary>인자 타입에 맞는 함수 인스턴스 (없으면 만들고 검사)</summary>
    /// <param name="consts">constexpr 매개변수에 넘긴 상수 (선언한 매개변수마다, constexpr 매개변수가 없는 함수면 null)</param>
    FunctionInstance getInstance(FunctionSymbol f , IReadOnlyList<JType> argTypes , Ctx caller , SourcePos pos , ConstArg?[]? consts = null)
    {
        ensureSignature(f);
        if (f.TypeParams is not null)
            return genericInstanceFor(f , argTypes , caller , pos) ?? throw new GenericGiveUp();
        if (!f.Generic)
        {
            if (f.Instances.Count == 0)
                createInstance(f , f.DeclaredParams!.Select(p => p!).ToArray() , caller , pos);
            return f.Instances[0];
        }
        var keyTypes = new JType[f.DeclaredParams.Length];
        int first = f.Owner is null ? 0 : 1; // 메서드와 생성자의 this
        for (int i = 0 ; i < keyTypes.Length ; i++)
            keyTypes[i] = f.DeclaredParams[i] ?? argTypes[i];
        foreach (var inst in f.Instances)
        {
            bool same = true;
            for (int i = 0 ; i < keyTypes.Length && same ; i++)
                if (i >= first && consts?[i - first] is ConstArg constant)
                    same = inst.ConstArgs![i - first]!.Key == constant.Key;
                else if (f.DeclaredParams[i] is null && !Unifier.SameType(inst.AllParamTypes[i] , keyTypes[i]))
                    same = false;
            if (same)
                return inst;
        }
        if (f.Instances.Count(i => i.Checking) >= MaxInstanceNesting)
        {
            error(caller , pos , consts is not null
                ? endlessConstants(f)
                : $"'{f.Name}'의 타입을 정할수 없습니다. (재귀 호출마다 인자 타입이 바뀜) 매개변수와 반환 타입을 적어 주세요." , JyunoErrorCode.CannotInfer);
            return f.Instances.First(i => i.Checking);
        }
        return createInstance(f , keyTypes , caller , pos , consts);
    }

    /// <summary>호스트가 정한 함수 타입으로 인스턴스를 만듦</summary>
    public FunctionInstance? Instantiate(FunctionSymbol f , FuncType type)
    {
        ensureSignature(f);
        // constexpr 매개변수의 상수는 컴파일할 때 정해져야 해서 호스트가 넘길수 없음
        if (type.Params.Count != f.DeclaredParams.Length || f.ConstParams)
            return null;
        var body = new BodyInfo { Unit = f.Unit , Return = PrimType.Object , Name = "(host)" };
        var scope = new Scope(null , body);
        var c = new Ctx { Body = body , Scope = scope , BodyScope = scope , Namespace = f.Namespace , Unit = f.Unit };
        for (int i = 0 ; i < type.Params.Count ; i++)
            if (f.DeclaredParams[i] is JType declared && !Unifier.SameType(declared , type.Params[i]))
                return null;
        FunctionInstance inst;
        try
        {
            inst = getInstance(f , type.Params , c , f.Decl.Pos);
        }
        catch (GenericGiveUp)
        {
            return null;
        }
        if (!Unifier.Unify(inst.ReturnType , type.Return) && !Unifier.SameType(inst.ReturnType , type.Return))
            return null;
        return inst;
    }

    FunctionInstance createInstance(FunctionSymbol f , JType[] paramTypes , Ctx caller , SourcePos pos , ConstArg?[]? consts = null)
    {
        var inst = new FunctionInstance {
            Symbol = f , ParamTypes = paramTypes , ReturnType = f.DeclaredReturn ?? new TypeVar() , Index = program.Instances.Count
        };
        setConstArgs(inst , consts);
        if (f.Generic)
            limitInstances(f.Name , paramTypes , caller , pos);
        f.Instances.Add(inst);
        program.Instances.Add(inst);
        checkInstance(inst);
        return inst;
    }

    /// <summary>한 프로그램이 타입마다 만드는 함수와 타입의 개수</summary>
    const int MaxInstances = 5000;
    int instances;

    /// <summary>
    /// auto 함수와 제네릭을 타입마다 만들 때: 인자 타입이 너무 크거나 만든 것이 너무 많으면 오류를 넣고 컴파일을 끝냄
    /// (함수마다 다른 타입으로 두번씩 부르면 함수 수십 개로도 끝나지 않으므로)
    /// </summary>
    void limitInstances(string name , IReadOnlyList<JType> types , Ctx caller , SourcePos pos)
    {
        string? message = types.Any(tooBig) ? $"'{name}'에 넘긴 값의 타입이 너무 큽니다. (타입 안의 타입을 모두 세어 최대 {MaxValueTypeSize}개)"
            : ++instances > MaxInstances ? $"타입마다 만든 함수와 타입이 너무 많습니다. (최대 {MaxInstances}개) '{name}'의 매개변수와 반환 타입을 적어 주세요." : null;
        if (message is null)
            return;
        error(caller , pos , message);
        throw ExecContext.TooDeep();
    }

    void checkInstance(FunctionInstance inst)
    {
        var saved = typeEnv;
        typeEnv = inst.TypeEnv ?? inst.Symbol.Env;
        try
        {
            checkInstanceCore(inst);
        }
        finally
        {
            typeEnv = saved;
        }
    }

    void checkInstanceCore(FunctionInstance inst)
    {
        var f = inst.Symbol;
        inst.Checking = true;
        var body = new BodyInfo {
            Function = inst , Unit = f.Unit , Return = inst.ReturnType , Constexpr = f.Constexpr , Name = f.FullName
        };
        inst.Body = body;
        var scope = new Scope(null , body);
        var c = new Ctx { Body = body , Scope = scope , BodyScope = scope , Namespace = f.Namespace , Unit = f.Unit , Constexpr = f.Constexpr };
        c.Access = f.Owner ?? f.AccessType;
        int first = 0;
        if (f.Owner is TypeSymbol owner)
        {
            // 메서드와 생성자: 첫 매개변수가 this
            c.Owner = owner;
            c.InCtor = f.IsCtor;
            var self = new VariableSymbol { Name = "this" , Scope = VarScope.Param , Type = inst.ParamTypes[0] , Owner = body , Pos = f.Decl.Pos , Unit = f.Unit };
            scope.Vars["this"] = self;
            body.Locals.Add(self);
            inst.Params.Add(self);
            first = 1;
        }
        for (int i = 0 ; i < f.Decl.Params.Count ; i++)
        {
            var p = f.Decl.Params[i];
            if (inst.ConstArgs?[i] is ConstArg constant)
            {
                // constexpr 매개변수: 실행할 때 받는 변수가 아니라 상수의 이름
                scope.Vars[p.Name] = constant.Symbol;
                continue;
            }
            var v = new VariableSymbol { Name = p.Name , Scope = VarScope.Param , Type = inst.AllParamTypes[i + first] , Owner = body , Pos = p.Pos , Unit = f.Unit };
            scope.Vars[p.Name] = v;
            body.Locals.Add(v);
            inst.Params.Add(v);
        }
        var block = new BBlock { Line = f.Decl.Pos.Line };
        int before = errors.Count;
        var (outer, made) = (created, created = new());
        string what = f.IsCtor ? $"'{f.Name}'의 생성자" : f.Property is not null ? f.Title : f.Owner is not null ? $"메서드 '{f.FullName}'" : $"함수 '{f.Name}'";
        // 본문이 식 하나면 그 값을 반환 ('{ x => x * 2 }', 'get { => day }'). void 함수와 생성자는 그냥 문장
        // 제네릭 함수의 반환 타입은 타입 인자마다 정함 (적었으면 auto가 아님)
        var declaredReturn = f.DeclaredReturn ?? (inst.TypeArgs is not null && f.Decl.ReturnType is not null ? inst.ReturnType : null);
        if (!f.IsCtor && !(declaredReturn is JType dr && Unifier.IsVoid(dr)) && expressionBody(f.Decl.Body) is ExprStmt es)
            bindExpressionBody(es , block , c , what);
        else
        {
            collectLater(f.Decl.Body.Statements , scope , nested: true , ctor: f.IsCtor);
            bindStatements(f.Decl.Body.Statements , block , c , topLevel: false);
            finishReturns(c , f.Decl.Body , declaredReturn is null , f.Decl.Pos , what);
        }
        inst.Block = block;
        created = outer;
        if (errors.Count == before)
        {
            checkAssigned(block , f.Unit , topLevel: false);
            warnMistypedVariables(block , made);
        }
        if (f.Constexpr)
        {
            var ret = inst.ReturnType.Find();
            if (ret is not TypeVar && !Immutable(ret))
                error(c , f.Decl.Pos , $"constexpr 함수는 바꿀수 없는 값(숫자, char, bool, string)만 반환할수 있습니다. ('{ret.Show()}')");
            else if (ret is TypeVar rv && rv.Kind == VarKind.Any)
                rv.Kind = VarKind.Any; // 나중에 마무리 단계에서 확인
        }
        inst.Checking = false;
        inst.Checked = true;
        program.PendingInstances.Add(inst);
    }

    /// <summary>본문이 식 문장 하나뿐이면 그 문장 (그 값을 return 없이 반환). switch는 케이스가 모두 식이고 기본값이 있을 때만</summary>
    static ExprStmt? expressionBody(BlockStmt body) => body.Statements is [ExprStmt es] && (es.Expr is not SwitchExpr s || valueShaped(s)) ? es : null;

    /// <summary>
    /// 식 하나인 본문: 값이 있으면 반환하고, 값이 없는 호출(void)이면 그냥 문장 (반환 타입이 auto면 void가 됨).
    /// 람다, 함수, 메서드, 연산자 오버로드, 프로퍼티의 get/set에 모두 씀
    /// </summary>
    void bindExpressionBody(ExprStmt es , BBlock block , Ctx c , string what)
    {
        var ret = c.Body.Return;
        var known = ret.Find();
        BStmt? stmt = null;
        // 케이스에 값이 없는 호출이 있는 switch는 그냥 문장
        var x = es.Expr is SwitchExpr s && (known is TypeVar || Unifier.IsVoid(known))
            ? bindSwitchValue(s , c , null , out stmt)
            : bindExpr(es.Expr , c , expected: known is TypeVar || Unifier.IsVoid(known) ? null : known);
        if (stmt is not null || Unifier.IsVoid(x.Type) || Unifier.IsVoid(known))
        {
            if (!Unifier.IsVoid(known) && !Unifier.Unify(ret , PrimType.Void))
                error(c , es.Pos , $"{(what == "람다" ? "람다가" : what + "이(가)")} 값을 반환해야 합니다. (반환 타입 {known.Show()})" , JyunoErrorCode.MissingReturn);
            stmt ??= new BExprStmt { Expr = x };
        }
        else
        {
            c.HasValueReturn = true;
            stmt = new BReturn { Value = coerce(x , ret , c , es.Pos , $"{what}의 반환값") };
        }
        stmt.Line = es.Pos.Line;
        block.Statements.Add(stmt);
    }

    internal static bool Immutable(JType t) => t.Find() switch {
        PrimType p => p.Kind != Prim.Object && p.Kind != Prim.Void,
        NullableType n => Immutable(n.Inner),
        _ => false
    };

    // 반환값이 없는 auto 함수는 void, 반환 타입이 있는데 끝까지 반환하지 않는 경로가 있으면 오류
    void finishReturns(Ctx c , BlockStmt body , bool auto , SourcePos pos , string what)
    {
        var ret = c.Body.Return;
        if (auto && !c.HasValueReturn)
        {
            if (!Unifier.Unify(ret , PrimType.Void))
                error(c , pos , $"{what}이(가) 값을 반환하지 않습니다." , JyunoErrorCode.MissingReturn);
            return;
        }
        if (Unifier.IsVoid(ret))
            return;
        if (!alwaysExits(body.Statements))
            error(c , body.End , $"{what}의 끝까지 return이 없는 경로가 있습니다. (반환 타입 {ret.Find().Show()})" , JyunoErrorCode.MissingReturn);
    }

    static bool alwaysExits(IReadOnlyList<Stmt> statements)
    {
        foreach (var s in statements)
            if (exits(s))
                return true;
        return false;
    }

    static bool exits(Stmt s) => s switch {
        ReturnStmt or ThrowStmt => true,
        IfStmt i => i.Else is not null && alwaysExits(i.Then.Statements) && exits(i.Else),
        ExprStmt { Expr: SwitchExpr sw } => hasDefault(sw) && switchBodies(sw).All(alwaysExits),
        BlockStmt b => alwaysExits(b.Statements),
        YieldStmt y => alwaysExits(y.Body.Statements),
        LockStmt l => alwaysExits(l.Body.Statements),
        TryStmt t => (alwaysExits(t.Body.Statements) && (t.Catch is null || alwaysExits(t.Catch.Statements)))
                     || (t.Finally is not null && alwaysExits(t.Finally.Statements)),
        WhileStmt w => w.Condition is LiteralExpr { Kind: LiteralKind.Bool, Text: "true" } && !hasBreak(w.Body.Statements),
        _ => false
    };

    /// <summary>이 문장이 끝나면 (return, throw, break, continue) 같은 블록의 다음 문장으로 오지 않는지</summary>
    static bool leaves(Stmt s) => s switch {
        BreakStmt or ContinueStmt => true,
        IfStmt i => i.Else is not null && leaves(i.Then) && leaves(i.Else),
        ExprStmt { Expr: SwitchExpr sw } => hasDefault(sw) && switchBodies(sw).All(b => b.Any(leaves)),
        BlockStmt b => b.Statements.Any(leaves),
        YieldStmt y => leaves(y.Body),
        LockStmt l => leaves(l.Body),
        _ => exits(s)
    };

    static bool hasBreak(IReadOnlyList<Stmt> statements)
    {
        foreach (var s in statements)
        {
            switch (s)
            {
                case BreakStmt:
                    return true;
                case IfStmt i:
                    if (hasBreak(i.Then.Statements) || (i.Else is BlockStmt b && hasBreak(b.Statements)) || (i.Else is IfStmt ei && hasBreak(new[] { ei })))
                        return true;
                    break;
                case BlockStmt b2:
                    if (hasBreak(b2.Statements))
                        return true;
                    break;
                case TryStmt t:
                    if (hasBreak(t.Body.Statements) || (t.Catch is not null && hasBreak(t.Catch.Statements)) || (t.Finally is not null && hasBreak(t.Finally.Statements)))
                        return true;
                    break;
                case TtlStmt tt:
                    if (hasBreak(tt.Body.Statements))
                        return true;
                    break;
                case YieldStmt ys:
                    if (hasBreak(ys.Body.Statements))
                        return true;
                    break;
                case LockStmt ls:
                    if (hasBreak(ls.Body.Statements))
                        return true;
                    break;
                case ExprStmt { Expr: SwitchExpr sw }:
                    if (switchBodies(sw).Any(hasBreak))
                        return true;
                    break;
            }
        }
        return false;
    }

    // ================= 이름 찾기 =================

    /// <summary>
    /// 이름 찾기: 지역(람다 바깥 포함) → 지금 네임스페이스 → 바깥 네임스페이스 → 파일 최상위(전역 변수, 함수, import한 이름) → 전역 네임스페이스 → using.
    /// <paramref name="global"/>(<c>::</c>)이면 최상위부터.
    /// </summary>
    /// <summary>지금 첫 값을 검사하는 지역 변수: 'int x = x + 1'의 오른쪽 x는 아직 값이 없음 (나중에 부르는 람다 안에서는 됨)</summary>
    VariableSymbol? initializing;

    // outer: 지역 변수를 건너뛰고 찾음
    Symbol? lookup(string name , Ctx c , bool global , SourcePos pos , bool quiet = false , bool outer = false)
    {
        if (!global)
        {
            for (var s = outer ? null : c.Scope ; s is not null ; s = s.Parent)
            {
                if (s.Vars.TryGetValue(name , out var v))
                {
                    if (s.Body != c.Body && !v.Const)
                        capture(v , c.Body , s.Body);
                    if (v == initializing && s.Body == c.Body && !quiet)
                    {
                        initializing = null; // 한번만 알림
                        error(c , pos , $"'{name}'을(를) 선언하는 첫 값에는 '{name}'을(를) 쓸수 없습니다. (아직 값이 없습니다.{outerHint(name , c)})" , JyunoErrorCode.UnassignedVariable);
                    }
                    return v;
                }
                if (s.Later?.ContainsKey(name) == true)
                    return null;
            }
            // 메서드와 생성자 안: 자기 타입의 필드, 메서드, 프로퍼티 (부모 것 포함)
            if (c.Owner is TypeSymbol owner)
            {
                ensureResolved(owner);
                if (owner.FieldMap.TryGetValue(name , out var field))
                    return field;
                if (owner.Methods.TryGetValue(name , out var method))
                    return method;
                if (owner.Properties.TryGetValue(name , out var property))
                    return property;
            }
            for (var ns = c.Namespace ; ns is not null && ns != program.Root ; ns = ns.Parent)
                if (ns.Members.TryGetValue(name , out var m))
                    return m;
        }
        if (c.Unit.Root.TryGetValue(name , out var r))
            return r;
        if (program.Root.Members.TryGetValue(name , out var g))
            return g;
        if (global)
            return null;
        Symbol? found = null;
        NamespaceSymbol? from = null;
        if (c.Unit.PendingUsings.Count > 0)
            resolveUsings(c.Unit);
        foreach (var u in c.Unit.Usings)
        {
            if (u.Members.TryGetValue(name , out var m) && m != found)
            {
                if (found is not null)
                {
                    if (!quiet)
                        error(c , pos , $"'{name}'이(가) {from!.FullName}과(와) {u.FullName}에 모두 있습니다. 전체 이름으로 쓰세요." , JyunoErrorCode.Ambiguous);
                    return found;
                }
                found = m;
                from = u;
            }
        }
        return found;
    }

    /// <summary>찾지 못한 이름의 오류에 덧붙이는 설명: 뒤에서 선언하는 지역 변수이거나, 최상위의 블록 안에서만 쓰는 변수</summary>
    string missingHint(string name , bool global , Ctx c)
    {
        if (!global)
            for (var s = c.Scope ; s is not null ; s = s.Parent)
                if (s.Later is not null && s.Later.TryGetValue(name , out var at))
                    return $" ({at.Line}번째 줄에서 선언하는 지역 변수라서 그 뒤에서만 쓸수 있습니다.{outerHint(name , c)})";
        return c.Unit.BlockLocals.TryGetValue(name , out var inner)
            ? $" ({inner.Line}번째 줄의 블록 안에서 선언한 지역 변수라서 그 블록 안에서만 쓸수 있습니다)"
            : "";
    }

    /// <summary>지역 변수와 이름이 같은 전역 변수나 필드를 쓰는 방법 (없으면 빈 글)</summary>
    string outerHint(string name , Ctx c)
    {
        switch (lookup(name , c , false , default , quiet: true , outer: true))
        {
            case FieldSymbol:
                return $" 같은 이름의 필드는 'this.{name}'로 씁니다.";
            case VariableSymbol v:
                for (var ns = c.Namespace ; ns is not null && ns != program.Root ; ns = ns.Parent)
                    if (ns.Members.TryGetValue(name , out var m) && m == v)
                        return $" 네임스페이스의 변수는 '{ns.FullName}.{name}'로 씁니다.";
                return $" 같은 이름의 전역 변수는 '::{name}'로 씁니다.";
            default:
                return "";
        }
    }

    // 람다가 바깥 본문의 변수를 붙잡음
    static void capture(VariableSymbol v , BodyInfo inner , BodyInfo owner)
    {
        v.Captured = true;
        for (var b = inner ; b is not null && b != owner ; b = b.Parent)
            if (!b.Captures.Contains(v))
                b.Captures.Add(v);
    }

    // ownScope: 이름이 지금 블록 안에서만 보임. blockScoped: 거기에 더해 블록에 들어올 때마다 새 변수
    VariableSymbol declareLocal(string name , JType type , Ctx c , SourcePos pos , bool blockScoped = false , bool ownScope = false)
    {
        var scope = blockScoped || ownScope ? c.Scope : c.BodyScope;
        var v = new VariableSymbol { Name = name , Type = type , Scope = VarScope.Local , Owner = c.Body , BlockScoped = blockScoped , Pos = pos , Unit = c.Unit };
        scope.Vars[name] = v;
        c.Body.Locals.Add(v);
        return v;
    }
}
