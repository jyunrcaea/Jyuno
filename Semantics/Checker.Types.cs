using Jyuno.Syntax;

namespace Jyuno.Semantics;

// 클래스, 구조체, 인터페이스: 선언, 부모와 멤버 정하기, 객체 만들기, 필드와 메서드, 형변환
sealed partial class Checker
{
    static string kindName(TypeSymbol t) => t.Kind switch {
        TypeDeclKind.Class => "클래스",
        TypeDeclKind.Struct => "구조체",
        _ => "인터페이스"
    };

    // ================= 선언 =================

    /// <summary>타입 이름만 먼저 등록 (함수의 매개변수 타입에 쓸수 있도록). 부모와 멤버는 처음 쓸 때 정함</summary>
    void declareTypes(UnitInfo unit , IReadOnlyList<Stmt> statements , NamespaceSymbol ns , bool topLevel)
    {
        foreach (var stmt in statements)
        {
            switch (stmt)
            {
                case TypeDecl d:
                    declareType(unit , d , ns , topLevel);
                    break;
                case NamespaceDecl n:
                {
                    var inner = ns;
                    foreach (var part in n.Name)
                    {
                        if (inner == program.Root && part == "Jyuno" && !program.DeclaringPrelude)
                        {
                            inner = null;
                            break;
                        }
                        if (inner.Members.TryGetValue(part , out var existing))
                        {
                            inner = existing is NamespaceSymbol { Enum: null } same ? same : null;
                            if (inner is null)
                                break;
                            continue;
                        }
                        var created = new NamespaceSymbol { Name = part , Parent = inner };
                        inner.Members[part] = created;
                        inner = created;
                    }
                    if (inner is not null && !(inner.Reserved && !program.DeclaringPrelude))
                        declareTypes(unit , n.Body.Statements , inner , topLevel: false);
                    break;
                }
            }
        }
    }

    /// <summary>제네릭 메서드의 선언 확인 (타입을 쓰지 않아도, 닫힌 타입마다가 아니라 한 번): 타입 매개변수 이름과 제약, 매개변수 타입</summary>
    void checkGenericMethods(UnitInfo unit , TypeDecl d , NamespaceSymbol ns)
    {
        foreach (var f in d.Body.Statements.OfType<FuncDecl>().Where(f => f.TypeParams.Count > 0 && f.Operator is null))
        {
            foreach (var tp in f.TypeParams)
                if (d.TypeParams.Any(o => o.Name == tp.Name))
                    error(unit , tp.Pos , $"메서드 '{f.Name}'의 타입 매개변수 '{tp.Name}'이(가) 타입 '{d.Name}'의 타입 매개변수와 이름이 같습니다. 다른 이름을 쓰세요.");
            foreach (var p in f.Params)
                if (p.Type is null)
                    error(unit , p.Pos , $"제네릭 메서드의 매개변수에는 타입을 적어야 합니다. (예: 'T {p.Name}')");
            pendingConstraints.Add((unit, f.TypeParams, ns));
        }
    }

    void declareType(UnitInfo unit , TypeDecl d , NamespaceSymbol ns , bool topLevel)
    {
        var members = topLevel ? unit.Root : ns.Members;
        if (members.TryGetValue(d.Name , out var existing) && !(unit.Previous is not null && existing is TypeSymbol ts && ts.Unit != unit))
        {
            error(unit , d.Pos , $"'{d.Name}'이(가) 이미 있습니다." , JyunoErrorCode.DuplicateName);
            return;
        }
        var sym = new TypeSymbol {
            Name = d.Name , Decl = d , Kind = d.Kind , Namespace = ns , Unit = unit , Index = program.Types.Count , Resolve = ensureResolved
        };
        sym.Type = new UserType(sym);
        members[d.Name] = sym;
        if (topLevel)
            unit.Exports[d.Name] = sym;
        checkGenericMethods(unit , d , ns);
        if (d.TypeParams.Count > 0)
        {
            // 제네릭 타입의 틀: 타입 인자마다 닫힌 타입을 만들어서 씀 (틀은 실행 엔진에 넘기지 않음)
            sym.TypeParams = d.TypeParams;
            sym.Closed = new();
            sym.Index = -1;
            sym.Resolve = null;
            // 제약은 파일의 선언을 모두 모은 뒤에 확인 (뒤에 선언한 인터페이스, using과 import로 온 인터페이스)
            pendingConstraints.Add((unit, d.TypeParams, ns));
            return;
        }
        program.Types.Add(sym);
    }

    // ---------- 타입 이름 ----------

    /// <summary>이름(점으로 이은 이름 포함)이 가리키는 타입 (없으면 null)</summary>
    TypeSymbol? findType(IReadOnlyList<string> parts , UnitInfo unit , NamespaceSymbol ns) => findSymbol(parts , unit , ns) as TypeSymbol;

    /// <summary>타입을 적는 자리의 이름이 가리키는 것 (타입이나 enum. 없으면 null)</summary>
    Symbol? findSymbol(IReadOnlyList<string> parts , UnitInfo unit , NamespaceSymbol ns)
    {
        Symbol? sym = null;
        for (var n = ns ; n is not null && n != program.Root && sym is null ; n = n.Parent)
            n.Members.TryGetValue(parts[0] , out sym);
        if (sym is null)
            unit.Root.TryGetValue(parts[0] , out sym);
        if (sym is null)
            program.Root.Members.TryGetValue(parts[0] , out sym);
        if (sym is null)
        {
            if (unit.PendingUsings.Count > 0)
                resolveUsings(unit);
            foreach (var u in unit.Usings)
                if (u.Members.TryGetValue(parts[0] , out sym))
                    break;
        }
        for (int i = 1 ; i < parts.Count && sym is not null ; i++)
            sym = sym is NamespaceSymbol nsym && nsym.Members.TryGetValue(parts[i] , out var m) ? m : null;
        return sym;
    }

    static IReadOnlyList<string>? nameParts(Expr e)
    {
        switch (e)
        {
            case NameExpr n:
                return new[] { n.Name };
            case MemberExpr { NullConditional: false } m when nameParts(m.Target) is IReadOnlyList<string> left:
                return left.Append(m.Name).ToList();
            default:
                return null;
        }
    }

    // ================= 부모와 멤버 정하기 =================

    void ensureResolved(TypeSymbol t)
    {
        if (t.Resolved || t.Resolving || t.IsTemplate)
            return;
        t.Resolving = true;
        var saved = typeEnv;
        typeEnv = t.TypeEnv;
        try
        {
            resolve(t);
        }
        finally
        {
            typeEnv = saved;
            t.Resolving = false;
            t.Resolved = true;
        }
    }

    void resolve(TypeSymbol t)
    {
        var unit = t.Unit;
        var d = t.Decl;
        var ns = t.Namespace;
        if (t.IsInterface)
        {
            foreach (var line in d.Bases)
                foreach (var ty in line.Types)
                    addInterface(t , ty , line.Pos);
            foreach (var parent in t.Interfaces)
                foreach (var m in parent.Slots)
                {
                    if (t.Methods.TryGetValue(m.Name , out var same))
                    {
                        if (same != m)
                            error(unit , d.Pos , $"부모 인터페이스들에 이름이 같은 메서드 '{m.Name}'이(가) 있습니다." , JyunoErrorCode.DuplicateName);
                        continue;
                    }
                    t.Methods[m.Name] = m;
                    t.Slots.Add(m);
                }
            foreach (var parent in t.Interfaces)
                foreach (var (name, p) in parent.Properties)
                    if (!t.Properties.TryGetValue(name , out var same))
                        t.Properties[name] = p;
                    else if (same != p)
                        error(unit , d.Pos , $"부모 인터페이스들에 이름이 같은 프로퍼티 '{name}'이(가) 있습니다." , JyunoErrorCode.DuplicateName);
            foreach (var sig in d.Signatures)
                declareSignature(t , sig);
            return;
        }

        // 부모 (base = 는 본문의 첫 문장)
        var statements = d.Body.Statements;
        var code = statements.Where(s => s is not (FuncDecl or ImplementsStmt or PropertyDecl)).ToList();
        for (int i = 0 ; i < code.Count ; i++)
        {
            if (code[i] is not BaseStmt b)
                continue;
            if (i != 0)
            {
                error(unit , b.Pos , "base = 는 본문의 첫 문장이어야 합니다.");
                continue;
            }
            var parts = nameParts(b.Type);
            var parent = parts is null ? null : findType(parts , unit , ns);
            var typeArgs = typeArgsOf(b.Type);
            if (parent is not null && (parent.IsTemplate || typeArgs is not null))
            {
                // 제네릭 부모 (base = Box<T> v, base = Box<int> 1): 부모를 먼저 닫음
                if (!parent.IsTemplate)
                {
                    error(unit , b.Type.Pos , $"'{parent.FullName}'은(는) 제네릭 타입이 아니라서 타입 인자를 쓸수 없습니다.");
                    continue;
                }
                if (typeArgs is null)
                {
                    error(unit , b.Type.Pos , $"'{parent.Name}'은(는) 제네릭 타입이라서 부모로 쓸 때 타입 인자를 적어야 합니다. (예: base = {parent.Name}<{string.Join(", " , parent.TypeParams!.Select(tp => typeEnv?.ContainsKey(tp.Name) == true ? tp.Name : "int"))}> ...)" , JyunoErrorCode.ArgumentCount);
                    continue;
                }
                if (!closingEnds(parent , unit , b.Pos))
                    continue;
                var closedParent = close(parent , typeArgs.Select(a => resolveType(a , unit , ns)).ToArray() , unit , b.Type.Pos);
                if (closedParent is not UserType { Symbol: var cp })
                    continue;
                parent = cp;
            }
            if (parent is null)
            {
                error(unit , b.Type.Pos , parts is null ? "base = 뒤에는 부모 타입의 이름이 필요합니다." : $"타입 '{string.Join("." , parts)}'이(가) 없습니다." , JyunoErrorCode.UndefinedName);
                continue;
            }
            if (parent.IsInterface)
            {
                error(unit , b.Pos , $"'{parent.FullName}'은(는) 인터페이스입니다. 인터페이스는 'this {parent.Name}'로 구현합니다.");
                continue;
            }
            if (parent.Kind != t.Kind)
            {
                error(unit , b.Pos , t.IsStruct
                    ? $"구조체는 구조체만 상속할수 있습니다. ('{parent.FullName}'은(는) 클래스)"
                    : $"클래스는 클래스만 상속할수 있습니다. ('{parent.FullName}'은(는) 구조체)");
                continue;
            }
            ensureResolved(parent);
            if (parent == t || parent.IsA(t) || parent.Resolving)
            {
                error(unit , b.Pos , $"'{t.FullName}'의 상속이 자기 자신으로 돌아옵니다.");
                continue;
            }
            t.Base = parent;
            t.BaseDecl = b;
        }
        if (t.Base is TypeSymbol bt)
        {
            foreach (var f in bt.Fields)
            {
                t.Fields.Add(f);
                t.FieldMap[f.Name] = f;
            }
            foreach (var (name, m) in bt.Methods)
                t.Methods[name] = m;
            foreach (var (name, p) in bt.Properties)
                t.Properties[name] = p;
            t.Indexer = bt.Indexer;
            t.Slots.AddRange(bt.Slots);
            t.AllInterfaces.UnionWith(bt.AllInterfaces);
        }
        // 인터페이스 (this IA IB)
        foreach (var s in statements)
        {
            if (s is not ImplementsStmt im)
                continue;
            foreach (var ty in im.Types)
                addInterface(t , ty , im.Pos);
        }
        // 프로퍼티와 인덱서 (필드보다 먼저: 생성자의 'Day = 1'은 필드를 만들지 않고 프로퍼티에 대입)
        foreach (var s in statements)
            if (s is PropertyDecl p)
                declareProperty(t , p);
        // 필드 (생성자 본문에서 만든 변수)
        var ctorParams = new HashSet<string>(d.Params.Select(p => p.Name));
        collectFields(t , statements , ctorParams);
        // 메서드
        foreach (var s in statements)
            if (s is FuncDecl { Operator: null } f)
                declareMethod(t , f);
        // 생성자
        var ctorDecl = new FuncDecl {
            Name = t.Name , Params = d.Params , Pos = d.Pos ,
            Body = new BlockStmt { Statements = statements.Where(s => s is not (FuncDecl or ImplementsStmt or PropertyDecl)).ToList() , Pos = d.Body.Pos , End = d.Body.End }
        };
        var seen = new HashSet<string>();
        foreach (var p in d.Params)
            if (!seen.Add(p.Name))
                error(unit , p.Pos , $"매개변수 '{p.Name}'이(가) 두번 있습니다." , JyunoErrorCode.DuplicateName);
        if (d.Params.Count + 1 > DelegateTypes.MaxParams)
            error(unit , d.Pos , $"생성자의 매개변수는 {DelegateTypes.MaxParams - 1}개까지입니다.");
        rejectConstParams(unit , d.Params , "생성자");
        var ctor = new FunctionSymbol {
            Name = t.Name , Decl = ctorDecl , Namespace = ns , Unit = unit , Owner = t , IsCtor = true ,
            DeclaredReturn = PrimType.Void ,
        };
        ctor.DeclaredParams = new JType?[] { t.Type }.Concat(d.Params.Select(p => p.Type is null ? null : resolveType(p.Type , unit , ns))).ToArray();
        ctor.Generic = ctor.DeclaredParams.Any(p => p is null);
        t.Ctor = ctor;
        program.Functions.Add(ctor);
    }

    void addInterface(TypeSymbol t , TypeSyntax ty , SourcePos pos)
    {
        var itf = findType(ty.Name.Split('.') , t.Unit , t.Namespace);
        if (itf is null)
        {
            error(t.Unit , pos , $"인터페이스 '{ty.Name}'이(가) 없습니다." , JyunoErrorCode.UndefinedName);
            return;
        }
        if (!itf.IsInterface)
        {
            error(t.Unit , pos , $"'{itf.FullName}'은(는) 인터페이스가 아닙니다." + (t.IsClass && itf.IsClass ? " 클래스는 'base = 부모'로 상속합니다." : ""));
            return;
        }
        if (itf.IsTemplate || ty.Args.Count > 0)
        {
            // 제네릭 인터페이스: 타입 인자마다 닫은 인터페이스 (IBox<int>)
            if (!itf.IsTemplate)
            {
                error(t.Unit , ty.Pos , $"'{itf.FullName}'은(는) 제네릭 인터페이스가 아니라서 타입 인자를 쓸수 없습니다.");
                return;
            }
            if (!closingEnds(itf , t.Unit , pos) || resolveType(ty , t.Unit , t.Namespace) is not UserType { Symbol: var closed })
                return;
            itf = closed;
        }
        ensureResolved(itf);
        if (itf == t || itf.AllInterfaces.Contains(t) || itf.Resolving)
        {
            error(t.Unit , pos , $"'{t.FullName}'의 상속이 자기 자신으로 돌아옵니다.");
            return;
        }
        if (t.Interfaces.Contains(itf))
            return;
        t.Interfaces.Add(itf);
        t.AllInterfaces.Add(itf);
        t.AllInterfaces.UnionWith(itf.AllInterfaces);
    }

    /// <summary>
    /// 부모로 쓰는 제네릭 타입을 닫다가 끝나지 않는지 (<c>interface IA&lt;T&gt; { this IA&lt;List&lt;T&gt;&gt; }</c>): 같은 틀의 닫힌 타입을 정하는 중첩이 너무 깊으면 오류.
    /// 괜찮으면 true
    /// </summary>
    bool closingEnds(TypeSymbol template , UnitInfo unit , SourcePos pos)
    {
        if (template.Closed!.Values.Count(x => x.Resolving) < MaxInstanceNesting)
            return true;
        error(unit , pos , $"'{template.Name}'의 타입 인자가 상속할 때마다 바뀌어서 끝나지 않습니다.");
        return false;
    }

    // 생성자 본문에서 대입하거나 선언한 이름 (매개변수, for와 catch의 변수 빼고)
    // hidden: 둘러싼 for와 catch의 변수 (그 안의 어느 블록에서 대입해도 필드가 아님)
    void collectFields(TypeSymbol t , IReadOnlyList<Stmt> statements , HashSet<string> ctorParams , IReadOnlyCollection<string>? hidden = null)
    {
        foreach (var stmt in statements)
        {
            switch (stmt)
            {
                case VarDeclStmt { Const: false } d:
                    if (!newFieldName(t , d.Name , d.Pos , ctorParams))
                        break;
                    addField(t , d.Name , d.Type is null ? new TypeVar() : resolveType(d.Type , t.Unit , t.Namespace) , d.Pos , d).Private = d.Private;
                    break;
                case AssignStmt { Target: NameExpr { Global: false } n , Op: null , Private: true }:
                    // 'private data = 값': 여기서 처음 만드는 필드여야 함
                    if (newFieldName(t , n.Name , n.Pos , ctorParams))
                        addField(t , n.Name , new TypeVar() , n.Pos , null).Private = true;
                    break;
                case AssignStmt { Target: NameExpr { Global: false } n , Op: null }:
                    if (!t.FieldMap.ContainsKey(n.Name) && !t.Properties.ContainsKey(n.Name) && !ctorParams.Contains(n.Name) && hidden?.Contains(n.Name) != true)
                        addField(t , n.Name , new TypeVar() , n.Pos , null);
                    break;
                case IfStmt i:
                    collectFields(t , i.Then.Statements , ctorParams , hidden);
                    if (i.Else is BlockStmt eb)
                        collectFields(t , eb.Statements , ctorParams , hidden);
                    else if (i.Else is IfStmt ei)
                        collectFields(t , new[] { ei } , ctorParams , hidden);
                    break;
                case WhileStmt w:
                    collectFields(t , w.Body.Statements , ctorParams , hidden);
                    break;
                case RepeatStmt r:
                    collectFields(t , r.Body.Statements , ctorParams , hidden);
                    break;
                case ForStmt f:
                    collectFields(t , f.Body.Statements , ctorParams , hide(hidden , f.Variable));
                    break;
                case TtlStmt tt:
                    collectFields(t , tt.Body.Statements , ctorParams , hidden);
                    break;
                case YieldStmt y:
                    collectFields(t , y.Body.Statements , ctorParams , hidden);
                    break;
                case LockStmt l:
                    collectFields(t , l.Body.Statements , ctorParams , hidden);
                    break;
                case TryStmt tr:
                    collectFields(t , tr.Body.Statements , ctorParams , hidden);
                    if (tr.Catch is not null)
                        collectFields(t , tr.Catch.Statements , ctorParams , hide(hidden , tr.CatchVariable));
                    if (tr.Finally is not null)
                        collectFields(t , tr.Finally.Statements , ctorParams , hidden);
                    break;
                case BlockStmt b:
                    collectFields(t , b.Statements , ctorParams , hidden);
                    break;
                case ExprStmt { Expr: SwitchExpr s }:
                    foreach (var body in switchBodies(s))
                        collectFields(t , body , ctorParams , hidden);
                    break;
            }
        }
    }

    /// <summary>선언하는 필드의 이름이 새 이름인지 (아니면 오류)</summary>
    bool newFieldName(TypeSymbol t , string name , SourcePos pos , HashSet<string> ctorParams)
    {
        if (t.FieldMap.TryGetValue(name , out var existing))
        {
            error(t.Unit , pos , existing.Owner == t
                ? $"필드 '{name}'이(가) 이미 있습니다."
                : $"'{name}'은(는) 부모 '{existing.Owner.FullName}'에 이미 있는 필드입니다." , JyunoErrorCode.DuplicateName);
            return false;
        }
        if (t.Properties.TryGetValue(name , out var property))
        {
            error(t.Unit , pos , property.Owner == t
                ? $"'{name}'은(는) 이미 프로퍼티 이름입니다."
                : $"'{name}'은(는) 부모 '{property.Owner.FullName}'에 이미 있는 프로퍼티입니다." , JyunoErrorCode.DuplicateName);
            return false;
        }
        if (ctorParams.Contains(name))
        {
            error(t.Unit , pos , $"'{name}'은(는) 생성자의 매개변수라서 필드 이름으로 쓸수 없습니다." , JyunoErrorCode.DuplicateName);
            return false;
        }
        return true;
    }

    FieldSymbol addField(TypeSymbol t , string name , JType type , SourcePos pos , Stmt? decl)
    {
        if (Unifier.IsVoid(type))
        {
            error(t.Unit , pos , "필드의 타입은 void일수 없습니다.");
            type = PrimType.Object;
        }
        var f = new FieldSymbol { Name = name , Type = type , Index = t.Fields.Count , Owner = t , Pos = pos , Decl = decl };
        t.Fields.Add(f);
        t.FieldMap[name] = f;
        return f;
    }

    void declareMethod(TypeSymbol t , FuncDecl f)
    {
        var unit = t.Unit;
        if (f.Constexpr)
            error(unit , f.Pos , "메서드는 constexpr일수 없습니다.");
        if (t.FieldMap.ContainsKey(f.Name))
        {
            error(unit , f.Pos , $"'{f.Name}'은(는) 이미 필드 이름입니다." , JyunoErrorCode.DuplicateName);
            return;
        }
        if (t.Properties.TryGetValue(f.Name , out var property))
        {
            error(unit , f.Pos , property.Owner == t ? $"'{f.Name}'은(는) 이미 프로퍼티 이름입니다." : $"'{f.Name}'은(는) 부모 '{property.Owner.FullName}'에 있는 프로퍼티입니다." , JyunoErrorCode.DuplicateName);
            return;
        }
        if (t.OwnMethods.Any(m => m.Name == f.Name))
        {
            error(unit , f.Pos , $"메서드 '{f.Name}'이(가) 이미 있습니다. (이름이 같은 메서드를 여러개 둘수 없습니다)" , JyunoErrorCode.DuplicateName);
            return;
        }
        if (f.Params.Count + 1 > DelegateTypes.MaxParams)
        {
            error(unit , f.Pos , $"메서드의 매개변수는 {DelegateTypes.MaxParams - 1}개까지입니다.");
            return;
        }
        var seen = new HashSet<string>();
        foreach (var p in f.Params)
            if (!seen.Add(p.Name))
                error(unit , p.Pos , $"매개변수 '{p.Name}'이(가) 두번 있습니다." , JyunoErrorCode.DuplicateName);
        if (f.TypeParams.Count > 0)
        {
            declareGenericMethod(t , f);
            return;
        }
        var declaredParams = new JType?[] { t.Type }.Concat(f.Params.Select(p => p.Type is null ? null : resolveType(p.Type , unit , t.Namespace))).ToArray();
        var declaredReturn = f.ReturnType is null ? null : resolveType(f.ReturnType , unit , t.Namespace);
        if (addMethod(t , f , declaredParams , declaredReturn , f.Private , null , false) is { ConstParams: true } m)
            checkConstParams(m , declaredParams , 1);
    }

    /// <summary>
    /// 제네릭 메서드 <c>U Map&lt;U&gt; { Func&lt;T, U&gt; f =&gt; ... }</c>: 닫힌 타입과 메서드의 타입 인자마다 인스턴스를 만듦 (바깥의 제네릭 함수와 같음).
    /// 가상 함수가 아니라서 자식이 다시 정의하거나 인터페이스의 메서드가 될수 없음
    /// </summary>
    void declareGenericMethod(TypeSymbol t , FuncDecl f)
    {
        var m = addMethod(t , f , new JType?[] { t.Type }.Concat(f.Params.Select(_ => (JType?)null)).ToArray() , null , f.Private , null , false);
        if (m is null)
            return;
        m.TypeParams = f.TypeParams;
        m.SignaturePending = false;
    }

    /// <summary>
    /// 메서드 (프로퍼티의 get/set 포함)를 타입에 더함. 부모에 같은 이름이 있으면 다시 정의 (가상 함수 자리를 이어받음).
    /// private 메서드는 가상 함수가 아니고, 부모의 private 메서드와 이름이 같아도 다시 정의가 아닌 새 메서드
    /// </summary>
    FunctionSymbol? addMethod(TypeSymbol t , FuncDecl f , JType?[] declaredParams , JType? declaredReturn , bool isPrivate , ScriptPropertySymbol? property , bool setter)
    {
        var unit = t.Unit;
        var m = new FunctionSymbol {
            Name = f.Name , Decl = f , Namespace = t.Namespace , Unit = unit , Owner = t ,
            DeclaredReturn = declaredReturn , DeclaredParams = declaredParams , Private = isPrivate , Property = property , IsSetter = setter ,
        };
        // constexpr 매개변수가 있으면 넘긴 상수마다 인스턴스가 있어서 가상 함수가 될수 없음
        m.ConstParams = property is null && f.Params.Any(p => p.Constexpr);
        // 반환 타입은 auto여도 됨 (매개변수 타입이 모두 있으면 인스턴스가 하나)
        m.Generic = f.TypeParams.Count > 0 || m.ConstParams || m.DeclaredParams.Any(p => p is null);
        string title = m.Title;
        if (t.Methods.TryGetValue(f.Name , out var inherited) && !inherited.Private)
        {
            if (isPrivate)
            {
                error(unit , f.Pos , $"{title}은(는) 부모 '{inherited.Owner!.FullName}'에 있는 public {(property is null ? "메서드" : "접근자")}라서 private으로 다시 정의할수 없습니다.");
                return null;
            }
            if (f.TypeParams.Count > 0 || inherited.TypeParams is not null)
            {
                error(unit , f.Pos , $"'{f.Name}'은(는) 부모 '{inherited.Owner!.FullName}'에 있는 메서드입니다. 제네릭 메서드는 가상 함수가 아니라서 다시 정의할수 없습니다. 다른 이름을 쓰세요.");
                return null;
            }
            if (m.ConstParams || inherited.ConstParams)
            {
                error(unit , f.Pos , $"'{f.Name}'은(는) 부모 '{inherited.Owner!.FullName}'에 있는 메서드입니다. constexpr 매개변수가 있는 메서드는 가상 함수가 아니라서 다시 정의할수 없습니다.");
                return null;
            }
            if (t.IsStruct)
            {
                error(unit , f.Pos , property is null
                    ? $"구조체는 부모 '{inherited.Owner!.FullName}'의 메서드 '{f.Name}'을(를) 다시 정의할수 없습니다."
                    : $"구조체는 부모 '{inherited.Owner!.FullName}'의 {(property.Indexer ? "인덱서" : $"프로퍼티 '{property.Name}'")}를 다시 정의할수 없습니다.");
                return null;
            }
            if (m.Generic || inherited.Generic)
            {
                error(unit , f.Pos , property is null
                    ? $"'{f.Name}'은(는) 부모 '{inherited.Owner!.FullName}'에 있는 메서드입니다. 다시 정의하려면 두 메서드 모두 매개변수의 타입을 적어야 합니다."
                    : $"{title}은(는) 부모 '{inherited.Owner!.FullName}'에 있습니다. 다시 정의하려면 두 쪽 모두 인덱스의 타입을 적어야 합니다.");
                return null;
            }
            if (!sameParams(m , inherited))
            {
                error(unit , f.Pos , $"{(property is null ? $"'{f.Name}'" : title)}의 매개변수가 부모 '{inherited.Owner!.FullName}'의 것과 다릅니다. ({signature(inherited)})");
                return null;
            }
            if (m.DeclaredReturn is JType r1 && inherited.DeclaredReturn is JType r2 && !Unifier.SameType(r1 , r2))
            {
                error(unit , f.Pos , $"{(property is null ? $"'{f.Name}'" : title)}의 반환 타입 '{r1.Show()}'이(가) 부모 '{inherited.Owner!.FullName}'의 메서드('{r2.Show()}')와 다릅니다.");
                return null;
            }
            m.Overrides = inherited;
            m.Slot = inherited.Slot;
            t.Slots[m.Slot] = m;
        }
        else if (!t.IsInterface && !m.Generic && !isPrivate)
        {
            m.Slot = t.Slots.Count;
            t.Slots.Add(m);
        }
        t.Methods[f.Name] = m;
        t.OwnMethods.Add(m);
        program.Functions.Add(m);
        return m;
    }

    /// <summary>
    /// 프로퍼티 <c>int Day, get { ... }, private set { x =&gt; ... }</c>와 인덱서 <c>bool this[], get { i =&gt; ... }, set { i, v =&gt; ... }</c>.
    /// get은 (인덱스를 받고) 프로퍼티 타입을 돌려주는 메서드, set은 (인덱스와) 값을 받는 void 메서드.
    /// 부모의 프로퍼티와 이름이 같으면 다시 정의 (적지 않은 get이나 set은 부모 것을 씀)
    /// </summary>
    void declareProperty(TypeSymbol t , PropertyDecl p)
    {
        var unit = t.Unit;
        string title = p.Indexer ? "인덱서" : $"프로퍼티 '{p.Name}'";
        if (!p.Indexer)
        {
            if (t.FieldMap.TryGetValue(p.Name , out var fs))
            {
                error(unit , p.Pos , fs.Owner == t ? $"'{p.Name}'은(는) 이미 필드 이름입니다." : $"'{p.Name}'은(는) 부모 '{fs.Owner.FullName}'에 있는 필드입니다." , JyunoErrorCode.DuplicateName);
                return;
            }
            if (t.Methods.TryGetValue(p.Name , out var ms))
            {
                error(unit , p.Pos , $"'{p.Name}'은(는) 부모 '{ms.Owner!.FullName}'에 있는 메서드입니다.");
                return;
            }
        }
        var inherited = p.Indexer ? t.Indexer : t.Properties.GetValueOrDefault(p.Name);
        if (inherited?.Owner == t)
        {
            error(unit , p.Pos , p.Indexer ? "인덱서가 이미 있습니다. (인덱서는 하나만 둘수 있습니다)" : $"프로퍼티 '{p.Name}'이(가) 이미 있습니다." , JyunoErrorCode.DuplicateName);
            return;
        }
        var type = resolveType(p.Type , unit , t.Namespace);
        if (inherited is not null && !inherited.Private && !Unifier.SameType(type , inherited.Type))
        {
            error(unit , p.Pos , $"{title}의 타입 '{type.Show()}'이(가) 부모 '{inherited.Owner.FullName}'의 것('{inherited.Type.Show()}')과 다릅니다.");
            return;
        }
        if (p.Private && (p.Getter?.Private == true || p.Setter?.Private == true))
            error(unit , p.Pos , $"{title}이(가) 이미 private입니다. get과 set에는 private을 따로 붙이지 않습니다.");
        else if (p.Getter?.Private == true && p.Setter?.Private == true)
            error(unit , p.Pos , $"get과 set이 모두 private이면 {title}에 private을 붙이세요. ('private {p.Type} {(p.Indexer ? "this[]" : p.Name)}, ...')");
        // 인덱스 개수: get의 매개변수 전부, set은 마지막(값)을 뺀 것
        int indexCount = p.Getter?.Params.Count ?? (p.Setter!.Params.Count - 1);
        if (p.Getter is AccessorDecl g)
        {
            if (!p.Indexer && g.Params.Count != 0)
                error(unit , g.Pos , $"{title}의 get에는 매개변수가 없습니다. ('get {{ return 값 }}')");
            else if (p.Indexer && g.Params.Count == 0)
                error(unit , g.Pos , "인덱서의 get은 인덱스를 매개변수로 받습니다. ('get { i => ... }')");
        }
        if (p.Setter is AccessorDecl s)
        {
            if (!p.Indexer && s.Params.Count != 1)
                error(unit , s.Pos , $"{title}의 set은 넣을 값 하나를 매개변수로 받습니다. ('set {{ value => ... }}')");
            else if (p.Indexer && (s.Params.Count < 2 || s.Params.Count != indexCount + 1))
                error(unit , s.Pos , p.Getter is null || s.Params.Count < 2
                    ? "인덱서의 set은 인덱스와 넣을 값을 매개변수로 받습니다. ('set { i, value => ... }')"
                    : $"인덱서의 set은 get의 인덱스 {indexCount}개와 넣을 값을 받습니다. (매개변수 {indexCount + 1}개)");
        }
        var prop = new ScriptPropertySymbol { Name = p.Name , Decl = p , Owner = t , Type = type , Private = p.Private , Indexer = p.Indexer };
        FunctionSymbol? accessor(AccessorDecl a , bool setter)
        {
            if (a.Params.Count + 1 > DelegateTypes.MaxParams)
            {
                error(unit , a.Pos , $"{title}의 매개변수는 {DelegateTypes.MaxParams - 1}개까지입니다.");
                return null;
            }
            rejectConstParams(unit , a.Params , title + "의 " + (setter ? "set" : "get"));
            var seen = new HashSet<string>();
            foreach (var ap in a.Params)
                if (!seen.Add(ap.Name))
                    error(unit , ap.Pos , $"매개변수 '{ap.Name}'이(가) 두번 있습니다." , JyunoErrorCode.DuplicateName);
            var ps = new List<JType?> { t.Type };
            for (int i = 0 ; i < a.Params.Count ; i++)
            {
                var ap = a.Params[i];
                var declared = ap.Type is null ? null : resolveType(ap.Type , unit , t.Namespace);
                // set의 마지막 매개변수는 넣을 값: 타입은 프로퍼티의 타입
                if (setter && i == a.Params.Count - 1)
                {
                    if (declared is not null && !Unifier.SameType(declared , type))
                        error(unit , ap.Pos , $"{title}의 set이 받는 값의 타입은 '{type.Show()}'입니다. ('{declared.Show()}'이(가) 아님)");
                    declared = type;
                }
                ps.Add(declared);
            }
            var decl = new FuncDecl {
                ReturnType = setter ? new TypeSyntax { Name = "void" , Pos = a.Pos } : p.Type , Name = p.Name + (setter ? ".set" : ".get") ,
                Params = a.Params , Body = a.Body , Pos = a.Pos
            };
            return addMethod(t , decl , ps.ToArray() , setter ? PrimType.Void : type , p.Private || a.Private , prop , setter);
        }
        var parentGetter = inherited is { Private: false } ? inherited.Getter : null;
        var parentSetter = inherited is { Private: false } ? inherited.Setter : null;
        prop.Getter = p.Getter is null ? parentGetter : accessor(p.Getter , setter: false);
        prop.Setter = p.Setter is null ? parentSetter : accessor(p.Setter , setter: true);
        if (p.Indexer)
            t.Indexer = prop;
        else
            t.Properties[p.Name] = prop;
    }

    static bool sameParams(FunctionSymbol a , FunctionSymbol b)
    {
        if (a.DeclaredParams.Length != b.DeclaredParams.Length)
            return false;
        for (int i = 1 ; i < a.DeclaredParams.Length ; i++)
            if (a.DeclaredParams[i] is not JType x || b.DeclaredParams[i] is not JType y || !Unifier.SameType(x , y))
                return false;
        return true;
    }

    static string signature(FunctionSymbol f) =>
        (f.DeclaredReturn?.Find().Show() ?? "auto") + " " + f.Name
        + (f.Decl.Params.Count == 0 ? "" : " { " + string.Join(", " , f.Decl.Params.Select((p , i) => (f.DeclaredParams[i + 1]?.Find().Show() ?? "auto") + " " + p.Name)) + " }");

    void declareSignature(TypeSymbol t , MethodSig sig)
    {
        var unit = t.Unit;
        if (sig.Property)
        {
            declareInterfaceProperty(t , sig);
            return;
        }
        if (t.Properties.ContainsKey(sig.Name))
        {
            error(unit , sig.Pos , $"'{sig.Name}'은(는) 이미 프로퍼티 이름입니다." , JyunoErrorCode.DuplicateName);
            return;
        }
        if (t.Methods.ContainsKey(sig.Name))
        {
            error(unit , sig.Pos , t.Slots.Any(m => m.Name == sig.Name && m.Owner == t)
                ? $"메서드 '{sig.Name}'이(가) 이미 있습니다."
                : $"'{sig.Name}'은(는) 부모 인터페이스에 이미 있는 메서드입니다." , JyunoErrorCode.DuplicateName);
            return;
        }
        foreach (var p in sig.Params.Where(p => p.Type is null))
            error(unit , p.Pos , $"인터페이스 메서드의 매개변수 '{p.Name}'에는 타입을 적어야 합니다.");
        if (sig.Params.Count + 1 > DelegateTypes.MaxParams)
            error(unit , sig.Pos , $"메서드의 매개변수는 {DelegateTypes.MaxParams - 1}개까지입니다.");
        var decl = new FuncDecl {
            ReturnType = sig.ReturnType , Name = sig.Name , Params = sig.Params , Pos = sig.Pos ,
            Body = new BlockStmt { Statements = Array.Empty<Stmt>() , Pos = sig.Pos , End = sig.Pos }
        };
        var m = new FunctionSymbol {
            Name = sig.Name , Decl = decl , Namespace = t.Namespace , Unit = unit , Owner = t , Abstract = true ,
            DeclaredReturn = resolveType(sig.ReturnType , unit , t.Namespace) , Slot = t.Slots.Count ,
        };
        m.DeclaredParams = new JType?[] { t.Type }.Concat(sig.Params.Select(p => p.Type is null ? PrimType.Object : resolveType(p.Type , unit , t.Namespace))).ToArray();
        m.Instances.Add(new FunctionInstance {
            Symbol = m , ParamTypes = m.DeclaredParams.Select(p => p!).ToArray() , ReturnType = m.DeclaredReturn , Checked = true , Index = -1
        });
        t.Methods[sig.Name] = m;
        t.Slots.Add(m);
        t.OwnMethods.Add(m);
    }

    /// <summary>인터페이스의 프로퍼티 <c>int Count, get, set</c>: get과 set을 본문 없는 메서드 <c>Count.get</c>, <c>Count.set</c>으로</summary>
    void declareInterfaceProperty(TypeSymbol t , MethodSig sig)
    {
        var unit = t.Unit;
        if (t.Properties.ContainsKey(sig.Name) || t.Methods.ContainsKey(sig.Name))
        {
            error(unit , sig.Pos , t.Properties.TryGetValue(sig.Name , out var same) && same.Owner != t
                ? $"'{sig.Name}'은(는) 부모 인터페이스에 이미 있는 프로퍼티입니다."
                : $"'{sig.Name}'이(가) 이미 있습니다." , JyunoErrorCode.DuplicateName);
            return;
        }
        if (!sig.Getter && !sig.Setter)
        {
            error(unit , sig.Pos , $"프로퍼티 '{sig.Name}'에는 get이나 set이 있어야 합니다. ('{sig.ReturnType} {sig.Name}, get, set')");
            return;
        }
        var type = resolveType(sig.ReturnType , unit , t.Namespace);
        var prop = new ScriptPropertySymbol {
            Name = sig.Name , Owner = t , Type = type ,
            Decl = new PropertyDecl { Type = sig.ReturnType , Name = sig.Name , Pos = sig.Pos } ,
        };
        FunctionSymbol accessor(bool setter)
        {
            var ps = setter ? new[] { new Param { Name = "value" , Type = sig.ReturnType , Pos = sig.Pos } } : Array.Empty<Param>();
            var decl = new FuncDecl {
                ReturnType = setter ? new TypeSyntax { Name = "void" , Pos = sig.Pos } : sig.ReturnType , Name = sig.Name + (setter ? ".set" : ".get") ,
                Params = ps , Pos = sig.Pos , Body = new BlockStmt { Statements = Array.Empty<Stmt>() , Pos = sig.Pos , End = sig.Pos }
            };
            var m = new FunctionSymbol {
                Name = decl.Name , Decl = decl , Namespace = t.Namespace , Unit = unit , Owner = t , Abstract = true ,
                DeclaredReturn = setter ? PrimType.Void : type , Slot = t.Slots.Count , Property = prop , IsSetter = setter ,
                DeclaredParams = setter ? new JType?[] { t.Type , type } : new JType?[] { t.Type } ,
            };
            m.Instances.Add(new FunctionInstance {
                Symbol = m , ParamTypes = m.DeclaredParams.Select(p => p!).ToArray() , ReturnType = m.DeclaredReturn , Checked = true , Index = -1
            });
            t.Methods[decl.Name] = m;
            t.Slots.Add(m);
            t.OwnMethods.Add(m);
            return m;
        }
        if (sig.Getter)
            prop.Getter = accessor(false);
        if (sig.Setter)
            prop.Setter = accessor(true);
        t.Properties[sig.Name] = prop;
    }

    /// <summary>파일 검사가 끝날 때: 다시 정의한 메서드의 반환 타입과 인터페이스 구현을 확인</summary>
    void finishTypes(UnitInfo unit)
    {
        // 닫힌 제네릭 타입 (Box<int>)은 만든 파일과 관계없이 아직 확인하지 않았으면. 확인하다 새로 닫힌 타입도
        while (program.Types.Where(t => !t.Finished && (t.Unit == unit || t.Template is not null)).ToList() is { Count: > 0 } todo)
            foreach (var t in todo)
                finishType(t , t.Template is null ? unit : t.Unit);
    }

    void finishType(TypeSymbol t , UnitInfo unit)
    {
        t.Finished = true;
        {
            ensureResolved(t);
            if (t.IsInterface)
                return;
            foreach (var m in t.OwnMethods)
            {
                if (m.Overrides is not FunctionSymbol bm || m.Instances.Count == 0 || bm.Instances.Count == 0)
                    continue;
                var r1 = m.Instances[0].ReturnType;
                var r2 = bm.Instances[0].ReturnType;
                if (!Unifier.SameType(r1 , r2) && !Unifier.Unify(r1 , r2))
                    error(unit , m.Decl.Pos , $"'{m.Name}'의 반환 타입 '{r1.Find().Show()}'이(가) 부모 '{bm.Owner!.FullName}'의 메서드('{r2.Find().Show()}')와 다릅니다.");
            }
            foreach (var itf in t.AllInterfaces.OrderBy(i => i.Index))
            {
                if (t.InterfaceSlots.ContainsKey(itf))
                    continue;
                var map = new int[itf.Slots.Count];
                bool ok = true;
                for (int k = 0 ; k < itf.Slots.Count ; k++)
                {
                    var im = itf.Slots[k];
                    if (!t.Methods.TryGetValue(im.Name , out var cm))
                    {
                        error(unit , t.Decl.Pos , im.Property is ScriptPropertySymbol ip
                            ? $"'{t.FullName}'에 인터페이스 '{itf.FullName}'의 프로퍼티 '{ip.Type.Show()} {ip.Name}'의 {(im.IsSetter ? "set" : "get")}이 없습니다."
                              + (t.FieldMap.ContainsKey(ip.Name) ? $" (필드가 아니라 프로퍼티 '{ip.Type.Show()} {ip.Name}, get {{ ... }}'로 선언하세요)" : "")
                            : $"'{t.FullName}'에 인터페이스 '{itf.FullName}'의 메서드 '{signature(im)}'이(가) 없습니다.");
                        ok = false;
                        continue;
                    }
                    if (cm.Private)
                    {
                        error(unit , cm.Decl.Pos , $"'{t.FullName}'의 '{cm.Name}'은(는) private이라서 인터페이스 '{itf.FullName}'의 메서드가 될수 없습니다." , JyunoErrorCode.Inaccessible);
                        ok = false;
                        continue;
                    }
                    if (cm.ConstParams)
                    {
                        error(unit , cm.Decl.Pos , $"'{t.FullName}'의 '{cm.Name}'은(는) constexpr 매개변수가 있어서 인터페이스 '{itf.FullName}'의 메서드가 될수 없습니다.");
                        ok = false;
                        continue;
                    }
                    if (cm.Generic || cm.Slot < 0 || !sameParams(cm , im))
                    {
                        error(unit , cm.Decl.Pos , $"'{t.FullName}'의 '{cm.Name}'이(가) 인터페이스 '{itf.FullName}'의 메서드 '{signature(im)}'와(과) 매개변수가 다릅니다.");
                        ok = false;
                        continue;
                    }
                    if (cm.Instances.Count == 0)
                        getInstance(cm , Array.Empty<JType>() , rootCtx(unit) , cm.Decl.Pos);
                    var r = cm.Instances[0].ReturnType;
                    if (!Unifier.SameType(r , im.DeclaredReturn!) && !Unifier.Unify(r , im.DeclaredReturn!))
                    {
                        error(unit , cm.Decl.Pos , $"'{t.FullName}'의 '{cm.Name}'의 반환 타입 '{r.Find().Show()}'이(가) 인터페이스 '{itf.FullName}'의 메서드('{im.DeclaredReturn!.Show()}')와 다릅니다.");
                        ok = false;
                        continue;
                    }
                    map[k] = cm.Slot;
                }
                if (ok)
                    t.InterfaceSlots[itf] = map;
            }
        }
    }

    Ctx rootCtx(UnitInfo unit)
    {
        var body = new BodyInfo { Unit = unit , Return = PrimType.Object , Name = "(type)" };
        var scope = new Scope(null , body);
        return new Ctx { Body = body , Scope = scope , BodyScope = scope , Namespace = program.Root , Unit = unit };
    }

    // ================= 식 =================

    /// <summary>메서드와 생성자의 this (람다 안이면 붙잡음)</summary>
    BExpr? thisRead(Ctx c , SourcePos pos , bool quiet = false)
    {
        if (c.Owner is null || lookupLocal("this" , c) is null)
        {
            if (!quiet)
                error(c , pos , "this는 클래스와 구조체의 메서드와 생성자 안에서만 쓸수 있습니다.");
            return null;
        }
        if (lookupLocal("this" , c)!.Owner != c.Body && c.Owner.IsStruct)
        {
            // C#처럼: 구조체의 this는 부른 쪽의 값이라 람다가 붙잡을수 없음
            if (!quiet)
                error(c , pos , "구조체의 메서드 안의 람다에서는 this(필드와 메서드 포함)를 쓸수 없습니다. 값을 지역 변수에 넣어서 쓰세요.");
            return null;
        }
        var v = (VariableSymbol)lookup("this" , c , false , pos)!;
        return new BVar { Symbol = v , Type = v.Type , Pos = pos };
    }

    /// <summary>객체 만들기 <c>Cat "meow"</c></summary>
    BExpr bindNew(TypeSymbol t , IReadOnlyList<Expr> args , Ctx c , SourcePos pos)
    {
        ensureResolved(t);
        if (t.IsInterface)
        {
            error(c , pos , $"'{t.FullName}'은(는) 인터페이스라서 만들수 없습니다.");
            foreach (var a in args)
                bindExpr(a , c);
            return bad(new NameExpr { Name = t.Name , Pos = pos });
        }
        if (c.Constexpr)
            error(c , pos , $"{constantPlace(c)}에서는 객체를 만들수 없습니다." , JyunoErrorCode.NotConstant);
        var ctor = t.Ctor!;
        var bound = bindArgs(ctor , ref args , c , pos , $"'{t.Name}'의 생성자");
        if (bound is null)
            return bad(new NameExpr { Name = t.Name , Pos = pos });
        var inst = getInstance(ctor , new JType[] { t.Type }.Concat(bound.Select(b => b.Type)).ToList() , c , pos);
        for (int i = 0 ; i < bound.Count ; i++)
            if (ctor.DeclaredParams[i + 1] is null)
                bound[i] = coerce(bound[i] , inst.ParamTypes[i + 1] , c , args[i].Pos , $"'{t.Name}'의 생성자의 {i + 1}번째 인자");
        return new BNew { Class = t , Ctor = inst , Args = bound , Type = t.Type , Pos = pos };
    }

    // 메서드와 생성자의 인자 (this 빼고): 타입을 적은 매개변수는 그 타입으로. 빠진 인자는 기본값으로 채움
    List<BExpr>? bindArgs(FunctionSymbol f , ref IReadOnlyList<Expr> args , Ctx c , SourcePos pos , string what)
    {
        int n = f.DeclaredParams.Length - 1;
        if (withDefaults(f , args , c , pos) is not IReadOnlyList<Expr> all)
        {
            error(c , pos , $"{what}은(는) 인자 {arity(f.Decl.Params)}개를 받는데 {args.Count}개를 넣었습니다." , JyunoErrorCode.ArgumentCount);
            foreach (var a in args)
                bindExpr(a , c);
            return null;
        }
        args = all;
        var bound = new BExpr[n];
        for (int i = 0 ; i < n ; i++)
            if (!deferred(args[i]))
                bound[i] = bindExpr(args[i] , c , expected: f.DeclaredParams[i + 1]);
        for (int i = 0 ; i < n ; i++)
            if (deferred(args[i]))
                bound[i] = bindExpr(args[i] , c , expected: f.DeclaredParams[i + 1]);
        for (int i = 0 ; i < n ; i++)
        {
            if (f.DeclaredParams[i + 1] is JType declared)
                bound[i] = coerce(bound[i] , declared , c , args[i].Pos , $"{what}의 {i + 1}번째 인자");
            else if (Unifier.IsVoid(bound[i].Type))
                error(c , args[i].Pos , "반환값이 없는 함수의 결과는 인자로 넘길수 없습니다." , JyunoErrorCode.TypeMismatch);
        }
        return bound.ToList();
    }

    /// <summary>
    /// 메서드 호출. 클래스의 메서드는 가상 함수(실행할 때의 타입의 것), 구조체와 base.M은 그 메서드를 바로 부름.
    /// 구조체 값이 변수나 필드가 아니면 복사본에서 부름
    /// </summary>
    BExpr callMethod(BExpr receiver , FunctionSymbol m , IReadOnlyList<Expr> args , Ctx c , SourcePos pos , bool direct = false , IReadOnlyList<TypeSyntax>? typeArgs = null)
    {
        if (c.Constexpr)
            error(c , pos , $"{constantPlace(c)}에서는 메서드를 부를수 없습니다." , JyunoErrorCode.NotConstant);
        var owner = m.Owner!;
        if (typeArgs is not null && m.TypeParams is null)
        {
            error(c , pos , $"'{m.Name}'은(는) 제네릭 메서드가 아니라서 타입 인자를 쓸수 없습니다.");
            return bindAll(args , c , pos , m.Name);
        }
        if (m.TypeParams is not null)
        {
            // 제네릭 메서드: 닫힌 타입과 메서드의 타입 인자마다 인스턴스 (가상 함수가 아님)
            if (Unifier.StructOf(receiver.Type) is not null && !isPlace(receiver) && !isFresh(receiver))
                receiver = new BCopy { Operand = receiver , Type = receiver.Type , Pos = receiver.Pos };
            return callGeneric(m , args , typeArgs , c , pos , receiver);
        }
        var bound = bindArgs(m , ref args , c , pos , m.Title);
        if (bound is null)
            return bad(new NameExpr { Name = m.Name , Pos = pos });
        if (Unifier.StructOf(receiver.Type) is not null && !isPlace(receiver) && !isFresh(receiver))
            receiver = new BCopy { Operand = receiver , Type = receiver.Type , Pos = receiver.Pos };
        var all = new List<BExpr> { receiver };
        all.AddRange(bound);
        if (m.Abstract)
        {
            var sig = m.Instances[0];
            return new BCall {
                Kind = CallKind.Interface , Interface = owner , Slot = m.Slot , Function = sig , Args = all , Receiver = true ,
                Type = sig.ReturnType , Pos = pos
            };
        }
        ConstArg?[]? consts = null;
        if (m.ConstParams && (consts = constArgs(m , bound , args , c)) is null)
            return bad(new NameExpr { Name = m.Name , Pos = pos });
        var inst = getInstance(m , new JType[] { owner.Type }.Concat(bound.Select(b => b.Type)).ToList() , c , pos , consts);
        for (int i = 0 ; i < bound.Count ; i++)
            if (m.DeclaredParams[i + 1] is null && consts?[i] is null)
                all[i + 1] = coerce(all[i + 1] , inst.AllParamTypes[i + 1] , c , args[i].Pos , $"{m.Title}의 {i + 1}번째 인자");
        if (consts is not null)
            all = runtimeOnly(all , consts , 1).ToList();
        bool isVirtual = !direct && owner.IsClass && m.Slot >= 0;
        return new BCall {
            Kind = isVirtual ? CallKind.Virtual : CallKind.Script , Function = inst , Slot = m.Slot , Args = all , Receiver = true ,
            Type = inst.ReturnType , Pos = pos
        };
    }

    /// <summary>바뀌면 원래 값이 바뀌는 자리 (변수, this, 변수나 클래스 객체의 필드)</summary>
    static bool isPlace(BExpr e) => e switch {
        BVar v => !v.Symbol.Const,
        BConvert { Explicit: true , Operand: BVar } => true,
        BField f => !f.NullConditional && (Unifier.UserOf(f.Target.Type) is { IsStruct: false } || isPlace(f.Target)),
        _ => false
    };

    /// <summary>방금 만든 값 (다른 곳에서 보지 않으므로 복사하지 않아도 됨)</summary>
    static bool isFresh(BExpr e) => e switch {
        BNew or BCopy or BSlice or BDefault => true,
        // 인터페이스나 object에서 꺼낸 구조체는 그 상자와 같은 값이라서 C#처럼 복사본을 씀
        BAs a => !a.Target.IsStruct,
        BCall { Kind: not CallKind.Library } => true,
        BLiteral { Kind: LiteralKind.Null } => true,
        BConvert cv => isFresh(cv.Operand),
        BConditional cd => isFresh(cd.WhenTrue) && isFresh(cd.WhenFalse),
        BLet l => isFresh(l.Body),
        BThrowValue => true,
        _ => false
    };

    /// <summary>값의 멤버 <c>x.Name</c> (필드, 아니면 인자 없는 메서드 호출)</summary>
    BExpr bindUserMember(BExpr target , TypeSymbol t , string name , bool nullConditional , Ctx c , SourcePos pos , IReadOnlyList<TypeSyntax>? typeArgs = null)
    {
        ensureResolved(t);
        if ((t.FieldMap.ContainsKey(name) || t.Properties.ContainsKey(name)) && !noTypeArgs(typeArgs , name , c , pos))
            return bad(new NameExpr { Name = name , Pos = pos });
        if (t.FieldMap.TryGetValue(name , out var f))
            return checkAccess(f , c , pos) ? field(target , f , nullConditional , pos) : bad(new NameExpr { Name = name , Pos = pos });
        if (t.Methods.TryGetValue(name , out var m))
        {
            if (nullConditional)
            {
                error(c , pos , $"'?.{name}'처럼 null일수 있는 값의 메서드는 부를수 없습니다. null을 먼저 확인하세요." , JyunoErrorCode.NullableValue);
                return bad(new NameExpr { Name = name , Pos = pos });
            }
            if (!checkAccess(m , c , pos))
                return bad(new NameExpr { Name = name , Pos = pos });
            return callMethod(target , m , Array.Empty<Expr>() , c , pos , typeArgs: typeArgs);
        }
        if (t.Properties.TryGetValue(name , out var p))
            return nullConditional ? nullConditionalProperty(target , name , c , pos) : readProperty(target , p , Array.Empty<Expr>() , c , pos);
        error(c , pos , $"'{t.FullName}'에는 '{name}'이(가) 없습니다." , JyunoErrorCode.UndefinedName);
        return bad(new NameExpr { Name = name , Pos = pos });
    }

    // ================= private, 프로퍼티, 인덱서 =================

    /// <summary>private 멤버를 여기서 쓸수 있는지 (선언한 타입의 메서드, 생성자, 프로퍼티, 본문의 연산자 오버로드 안)</summary>
    static bool accessible(TypeSymbol owner , bool isPrivate , Ctx c) => !isPrivate || c.Access == owner;

    bool checkAccess(FieldSymbol f , Ctx c , SourcePos pos)
    {
        if (accessible(f.Owner , f.Private , c))
            return true;
        error(c , pos , $"'{f.Name}'은(는) '{f.Owner.FullName}'의 private 필드라서 여기서 쓸수 없습니다." , JyunoErrorCode.Inaccessible);
        return false;
    }

    bool checkAccess(FunctionSymbol m , Ctx c , SourcePos pos)
    {
        if (accessible(m.Owner! , m.Private , c))
            return true;
        if (m.Property is not ScriptPropertySymbol p)
            error(c , pos , $"'{m.Name}'은(는) '{m.Owner!.FullName}'의 private 메서드라서 여기서 부를수 없습니다." , JyunoErrorCode.Inaccessible);
        else if (p.Private)
            error(c , pos , p.Indexer ? $"'{p.Owner.FullName}'의 인덱서는 private이라서 여기서 쓸수 없습니다." : $"'{p.Name}'은(는) '{p.Owner.FullName}'의 private 프로퍼티라서 여기서 쓸수 없습니다." , JyunoErrorCode.Inaccessible);
        else
            error(c , pos , $"{m.Title}은(는) private이라서 여기서 {(m.IsSetter ? "대입할수" : "읽을수")} 없습니다." , JyunoErrorCode.Inaccessible);
        return false;
    }

    /// <summary>프로퍼티 읽기: get 메서드를 부름 (인덱서는 인덱스가 인자)</summary>
    BExpr readProperty(BExpr receiver , ScriptPropertySymbol p , IReadOnlyList<Expr> index , Ctx c , SourcePos pos , bool direct = false)
    {
        if (p.Getter is not FunctionSymbol getter || !checkAccess(getter , c , pos))
        {
            if (p.Getter is null)
                error(c , pos , $"{p.Title}에는 get이 없어서 읽을수 없습니다.");
            foreach (var a in index)
                bindExpr(a , c);
            return bad(new NameExpr { Name = p.Name , Pos = pos });
        }
        return callMethod(receiver , getter , index , c , pos , direct);
    }

    /// <summary><c>x?.Day</c>: x가 null이면 null, 아니면 x.Day (x는 변수여야 함: 두번 읽음)</summary>
    BExpr nullConditionalProperty(BExpr target , string name , Ctx c , SourcePos pos)
    {
        if (!rereadable(target))
        {
            error(c , pos , $"'?.{name}'로 프로퍼티를 읽으려면 값을 먼저 변수에 넣으세요.");
            return bad(new NameExpr { Name = name , Pos = pos });
        }
        var inner = target.Type.Find() is NullableType n ? n.Inner : target.Type;
        var nonNullTarget = new BConvert { Operand = reread(target) , Type = inner , Explicit = true , Pos = target.Pos };
        var lowered = new ConditionalExpr {
            Condition = new BinaryExpr { Op = BinaryOp.Eq , Left = new PreboundExpr { Bound = reread(target) , Pos = pos } , Right = new LiteralExpr { Kind = LiteralKind.Null , Text = "null" , Pos = pos } , Pos = pos } ,
            WhenTrue = new LiteralExpr { Kind = LiteralKind.Null , Text = "null" , Pos = pos } ,
            WhenFalse = new MemberExpr { Target = new PreboundExpr { Bound = nonNullTarget , Pos = pos } , Name = name , Pos = pos } ,
            Pos = pos
        };
        return bindExpr(lowered , c);
    }

    /// <summary>인덱서 읽기 <c>bits[3]</c>, <c>grid[x, y]</c></summary>
    BExpr bindUserIndex(BExpr target , TypeSymbol t , IndexExpr ix , Ctx c)
    {
        ensureResolved(t);
        if (!userIndexItems(target , t , ix , c))
            return bad(ix);
        return readProperty(target , t.Indexer! , ix.Items , c , ix.Pos);
    }

    /// <summary>인덱서의 인덱스 확인: 인덱서가 있고, 범위(a..b), 끝에서 센 인덱스(^), 스프레드가 없음</summary>
    bool userIndexItems(BExpr target , TypeSymbol t , IndexExpr ix , Ctx c)
    {
        string? problem = null;
        if (target.Type.Find() is NullableType)
            problem = $"null일수 있는 값('{target.Type.Find().Show()}')에는 인덱스를 쓸수 없습니다. null을 먼저 확인하세요.";
        else if (t.Indexer is null)
            problem = $"'{t.FullName}'에는 인덱서가 없습니다. ('T this[], get {{ i => ... }}'로 선언합니다)";
        else if (ix.Items.FirstOrDefault(i => i is RangeExpr or FromEndExpr or SpreadExpr) is Expr bad)
            problem = $"인덱서에는 {(bad is RangeExpr ? "범위(a..b)" : bad is FromEndExpr ? "끝에서 센 인덱스(^)" : "'...'")}를 쓸수 없습니다.";
        if (problem is null)
            return true;
        error(c , ix.Pos , problem , target.Type.Find() is NullableType ? JyunoErrorCode.NullableValue : JyunoErrorCode.TypeMismatch);
        foreach (var item in ix.Items)
            if (item is not (RangeExpr or FromEndExpr or SpreadExpr))
                bindExpr(item , c);
        return false;
    }

    /// <summary>
    /// 프로퍼티와 인덱서에 대입: set 메서드를 부름. 복합 대입(<c>+=</c> 등)은 get으로 읽고 set으로 쓰며,
    /// 받는 객체와 인덱스는 한번만 계산 (임시 변수). 구조체는 변수나 필드여야 함 (복사본에 쓰면 사라지므로)
    /// </summary>
    BStmt? assignProperty(AssignStmt a , BExpr receiver , ScriptPropertySymbol p , IReadOnlyList<Expr> index , Ctx c , SourcePos pos , bool direct = false)
    {
        void skip()
        {
            foreach (var x in index)
                bindExpr(x , c);
            bindExpr(a.Value , c);
        }
        if (p.Setter is not FunctionSymbol setter)
        {
            error(c , a.Pos , $"{p.Title}은(는) 읽기 전용입니다. (set이 없음)" , JyunoErrorCode.ReadOnly);
            skip();
            return null;
        }
        if (!checkAccess(setter , c , pos))
        {
            skip();
            return null;
        }
        if (Unifier.StructOf(receiver.Type) is not null && !isPlace(receiver))
        {
            error(c , a.Pos , receiver is BIndex
                ? "리스트나 배열 안의 구조체 값은 프로퍼티에 바로 대입할수 없습니다. 변수에 꺼내서 바꾼 뒤 다시 넣으세요."
                : "변수가 아닌 구조체 값(함수의 결과 등)의 프로퍼티에는 대입할수 없습니다. 변수에 넣은 뒤 바꾸세요." , JyunoErrorCode.ReadOnly);
            skip();
            return null;
        }
        static Expr pre(BExpr e) => new PreboundExpr { Bound = e , Pos = e.Pos };
        if (a.Op is not BinaryOp op)
            return new BExprStmt { Expr = callMethod(receiver , setter , index.Append(a.Value).ToList() , c , a.Pos , direct) , Line = a.Pos.Line };
        if (p.Getter is not FunctionSymbol getter || !checkAccess(getter , c , pos))
        {
            if (p.Getter is null)
                error(c , a.Pos , $"{p.Title}에는 get이 없어서 복합 대입을 쓸수 없습니다.");
            skip();
            return null;
        }
        var block = new BBlock { Line = a.Pos.Line };
        BVar temp(BExpr value)
        {
            var v = new VariableSymbol { Name = "tmp" , Type = value.Type , Scope = VarScope.Local , Owner = c.Body , Pos = value.Pos , Unit = c.Unit };
            c.Body.Locals.Add(v);
            block.Statements.Add(new BAssign { Target = new BVar { Symbol = v , Type = v.Type , Pos = value.Pos } , Value = value , Line = a.Pos.Line });
            return new BVar { Symbol = v , Type = v.Type , Pos = value.Pos };
        }
        var recv = stablePlace(receiver , temp , c);
        var idx = new List<BExpr>();
        for (int i = 0 ; i < index.Count ; i++)
        {
            var declared = i + 1 < getter.DeclaredParams.Length ? getter.DeclaredParams[i + 1] : null;
            var x = bindExpr(index[i] , c , expected: declared);
            if (declared is not null)
                x = coerce(x , declared , c , index[i].Pos , $"{p.Title}의 {i + 1}번째 인덱스");
            idx.Add(temp(x));
        }
        var current = callMethod(recv , getter , idx.Select(x => pre(dup(x))).ToList() , c , pos , direct);
        var right = bindExpr(a.Value , c);
        var value = op == BinaryOp.Coalesce ? bindCoalesce(current , right , c , a.Pos) : binaryOp(op , current , right , c , a.Pos);
        value = compoundResult(op , value , right , current.Type , c , a.Pos);
        var args = idx.Select(x => pre(dup(x))).ToList();
        args.Add(pre(value));
        block.Statements.Add(new BExprStmt { Expr = callMethod(dup(recv) , setter , args , c , a.Pos , direct) , Line = a.Pos.Line });
        return block;
    }

    /// <summary>
    /// 두번 계산해도 같은 값인 받는 객체: 클래스 객체는 임시 변수(this는 그대로), 구조체는 그 자리
    /// (변수, 필드. 필드를 가진 클래스 객체는 임시 변수)
    /// </summary>
    BExpr stablePlace(BExpr e , Func<BExpr , BVar> temp , Ctx c)
    {
        if (Unifier.StructOf(e.Type) is null)
            return e is BVar { Symbol.Name: "this" , Symbol.Scope: VarScope.Param } ? e : temp(e);
        return e switch {
            BVar => e,
            BConvert { Explicit: true , Operand: BVar } => e,
            BField f => new BField { Target = stablePlace(f.Target , temp , c) , Field = f.Field , NullConditional = f.NullConditional , Type = f.Type , Pos = f.Pos },
            _ => temp(e)
        };
    }

    /// <summary>두번 쓰는 식의 새 노드 (같은 노드를 트리의 두 곳에 두지 않음)</summary>
    static BExpr dup(BExpr e) => e switch {
        BVar v => new BVar { Symbol = v.Symbol , Type = v.Type , Pos = v.Pos },
        BConvert cv => new BConvert { Operand = dup(cv.Operand) , Type = cv.Type , Explicit = cv.Explicit , Kind = cv.Kind , Pos = cv.Pos },
        BField f => new BField { Target = dup(f.Target) , Field = f.Field , NullConditional = f.NullConditional , Type = f.Type , Pos = f.Pos },
        _ => e
    };

    static BExpr field(BExpr target , FieldSymbol f , bool nullConditional , SourcePos pos)
    {
        JType type = f.Type;
        if (nullConditional && !Unifier.AcceptsNull(type))
            type = new NullableType(type);
        return new BField { Target = target , Field = f , NullConditional = nullConditional , Type = type , Pos = pos };
    }

    /// <summary><c>base.Name</c>: 필드는 this의 필드, 메서드는 부모의 것을 바로 부름</summary>
    BExpr bindBaseMember(string name , IReadOnlyList<Expr>? args , Ctx c , SourcePos pos , IReadOnlyList<TypeSyntax>? typeArgs = null)
    {
        var self = thisRead(c , pos , quiet: true);
        var parent = c.Owner?.Base;
        if (self is null || parent is null)
        {
            error(c , pos , self is null ? "base는 클래스와 구조체의 메서드와 생성자 안에서만 쓸수 있습니다." : $"'{c.Owner!.FullName}'에는 부모(base =)가 없습니다.");
            if (args is not null)
                foreach (var a in args)
                    bindExpr(a , c);
            return bad(new NameExpr { Name = name , Pos = pos });
        }
        if ((parent.FieldMap.ContainsKey(name) || parent.Properties.ContainsKey(name)) && !noTypeArgs(typeArgs , name , c , pos))
            return bindAll(args ?? Array.Empty<Expr>() , c , pos , name);
        if (parent.FieldMap.TryGetValue(name , out var f))
        {
            if (!checkAccess(f , c , pos))
                return bad(new NameExpr { Name = name , Pos = pos });
            var read = field(self , f , false , pos);
            return args is null || args.Count == 0 ? read : invokeDelegate(read , args , c , pos);
        }
        if (parent.Methods.TryGetValue(name , out var m))
        {
            if (!checkAccess(m , c , pos))
            {
                if (args is not null)
                    foreach (var a in args)
                        bindExpr(a , c);
                return bad(new NameExpr { Name = name , Pos = pos });
            }
            return callMethod(self , m , args ?? Array.Empty<Expr>() , c , pos , direct: true , typeArgs: typeArgs);
        }
        if (parent.Properties.TryGetValue(name , out var p))
        {
            var read = readProperty(self , p , Array.Empty<Expr>() , c , pos , direct: true);
            return args is null || args.Count == 0 || read is BError ? read : invokeDelegate(read , args , c , pos);
        }
        error(c , pos , $"부모 '{parent.FullName}'에는 '{name}'이(가) 없습니다." , JyunoErrorCode.UndefinedName);
        return bad(new NameExpr { Name = name , Pos = pos });
    }

    /// <summary><c>a -&gt; T</c></summary>
    BExpr bindAs(AsExpr e , Ctx c)
    {
        var operand = bindExpr(e.Operand , c);
        var target = resolveType(e.Type , c.Unit , c.Namespace);
        if (operand is BError)
            return operand;
        if (Unifier.Underlying(target) is not UserType tu)
        {
            error(c , e.Pos , $"'->'는 클래스, 구조체, 인터페이스로 바꿀 때 씁니다. ('{target.Show()}'은(는) (타입)x 처럼 형변환하세요)");
            return bad(e);
        }
        var tt = tu.Symbol;
        ensureResolved(tt);
        var st = operand.Type.Find();
        bool nullable = st is NullableType;
        var su = Unifier.Underlying(st);
        switch (su)
        {
            case TypeVar:
                error(c , e.Pos , "타입을 모르는 값은 바꿀수 없습니다. 변수에 타입을 적어 주세요." , JyunoErrorCode.CannotInfer);
                return bad(e);
            case UserType s when s.Symbol.IsA(tt):
                // 업캐스팅: 항상 됨 (구조체는 잘라낸 복사)
                return coerce(operand , nullable ? new NullableType(tu) : tu , c , e.Pos , "'->'의 값");
            case UserType s when s.Symbol.IsStruct:
                error(c , e.Pos , tt.IsStruct && tt.IsA(s.Symbol)
                    ? $"구조체는 자식 타입으로 바꿀수 없습니다. ('{s.Symbol.FullName}' -> '{tt.FullName}')"
                    : $"'{s.Symbol.FullName}'을(를) '{tt.FullName}'(으)로 바꿀수 없습니다." , JyunoErrorCode.TypeMismatch);
                return bad(e);
            case UserType s:
                // 인터페이스 → 그 인터페이스를 구현한 구조체는 꺼낸 복사본
                if (tt.IsStruct && !(s.Symbol.IsInterface && tt.IsA(s.Symbol)) || s.Symbol.IsClass && tt.IsClass && !tt.IsA(s.Symbol))
                {
                    error(c , e.Pos , $"'{s.Symbol.FullName}'을(를) '{tt.FullName}'(으)로 바꿀수 없습니다." , JyunoErrorCode.TypeMismatch);
                    return bad(e);
                }
                break;
            case PrimType { Kind: Prim.Object }:
                break;
            default:
                error(c , e.Pos , $"'{st.Show()}'을(를) '{tt.FullName}'(으)로 바꿀수 없습니다." , JyunoErrorCode.TypeMismatch);
                return bad(e);
        }
        return new BAs { Operand = operand , Target = tt , Type = new NullableType(tu) , Pos = e.Pos };
    }

    /// <summary>구조체의 필드에 대입하려면 그 구조체가 변수나 필드여야 함 (리스트의 원소나 반환값은 복사본이라 안 됨)</summary>
    bool checkFieldTarget(BField f , Ctx c , SourcePos pos)
    {
        if (f.NullConditional)
        {
            error(c , pos , "'?.'에는 대입할수 없습니다." , JyunoErrorCode.ReadOnly);
            return false;
        }
        if (Unifier.UserOf(f.Target.Type) is { IsStruct: true } && !isPlace(f.Target))
        {
            error(c , pos , f.Target is BIndex
                ? "리스트나 배열 안의 구조체 값은 필드를 바로 바꿀수 없습니다. 변수에 꺼내서 바꾼 뒤 다시 넣으세요."
                : "변수가 아닌 구조체 값(함수의 결과 등)은 필드를 바꿀수 없습니다. 변수에 넣은 뒤 바꾸세요." , JyunoErrorCode.ReadOnly);
            return false;
        }
        return true;
    }
}
