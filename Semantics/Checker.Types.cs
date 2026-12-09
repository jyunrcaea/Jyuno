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
                            inner = existing as NamespaceSymbol;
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

    void declareType(UnitInfo unit , TypeDecl d , NamespaceSymbol ns , bool topLevel)
    {
        var members = topLevel ? unit.Root : ns.Members;
        if (members.TryGetValue(d.Name , out var existing) && !(unit.Previous is not null && existing is TypeSymbol ts && ts.Unit != unit))
        {
            error(unit , d.Pos , $"'{d.Name}'이(가) 이미 있습니다.");
            return;
        }
        var sym = new TypeSymbol {
            Name = d.Name , Decl = d , Kind = d.Kind , Namespace = ns , Unit = unit , Index = program.Types.Count , Resolve = ensureResolved
        };
        sym.Type = new UserType(sym);
        members[d.Name] = sym;
        if (topLevel)
            unit.Exports[d.Name] = sym;
        program.Types.Add(sym);
    }

    // ---------- 타입 이름 ----------

    /// <summary>이름(점으로 이은 이름 포함)이 가리키는 타입 (없으면 null)</summary>
    TypeSymbol? findType(IReadOnlyList<string> parts , UnitInfo unit , NamespaceSymbol ns)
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
        return sym as TypeSymbol;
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
        if (t.Resolved || t.Resolving)
            return;
        t.Resolving = true;
        try
        {
            resolve(t);
        }
        finally
        {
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
                foreach (var name in line.Names)
                    addInterface(t , name , line.Pos);
            foreach (var parent in t.Interfaces)
                foreach (var m in parent.Slots)
                {
                    if (t.Methods.TryGetValue(m.Name , out var same))
                    {
                        if (same != m)
                            error(unit , d.Pos , $"부모 인터페이스들에 이름이 같은 메서드 '{m.Name}'이(가) 있습니다.");
                        continue;
                    }
                    t.Methods[m.Name] = m;
                    t.Slots.Add(m);
                }
            foreach (var sig in d.Signatures)
                declareSignature(t , sig);
            return;
        }

        // 부모 (base = 는 본문의 첫 문장)
        var statements = d.Body.Statements;
        var code = statements.Where(s => s is not (FuncDecl or ImplementsStmt)).ToList();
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
            if (parent is null)
            {
                error(unit , b.Type.Pos , parts is null ? "base = 뒤에는 부모 타입의 이름이 필요합니다." : $"타입 '{string.Join("." , parts)}'이(가) 없습니다.");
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
            t.Slots.AddRange(bt.Slots);
            t.AllInterfaces.UnionWith(bt.AllInterfaces);
        }
        // 인터페이스 (this IA IB)
        foreach (var s in statements)
        {
            if (s is not ImplementsStmt im)
                continue;
            if (t.IsStruct)
            {
                error(unit , im.Pos , "구조체는 인터페이스를 구현할수 없습니다.");
                continue;
            }
            foreach (var name in im.Names)
                addInterface(t , name , im.Pos);
        }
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
            Body = new BlockStmt { Statements = statements.Where(s => s is not (FuncDecl or ImplementsStmt)).ToList() , Pos = d.Body.Pos , End = d.Body.End }
        };
        var seen = new HashSet<string>();
        foreach (var p in d.Params)
            if (!seen.Add(p.Name))
                error(unit , p.Pos , $"매개변수 '{p.Name}'이(가) 두번 있습니다.");
        if (d.Params.Count + 1 > DelegateTypes.MaxParams)
            error(unit , d.Pos , $"생성자의 매개변수는 {DelegateTypes.MaxParams - 1}개까지입니다.");
        var ctor = new FunctionSymbol {
            Name = t.Name , Decl = ctorDecl , Namespace = ns , Unit = unit , Owner = t , IsCtor = true ,
            DeclaredReturn = PrimType.Void ,
        };
        ctor.DeclaredParams = new JType?[] { t.Type }.Concat(d.Params.Select(p => p.Type is null ? null : resolveType(p.Type , unit , ns))).ToArray();
        ctor.Generic = ctor.DeclaredParams.Any(p => p is null);
        t.Ctor = ctor;
        program.Functions.Add(ctor);
    }

    void addInterface(TypeSymbol t , IReadOnlyList<string> name , SourcePos pos)
    {
        var itf = findType(name , t.Unit , t.Namespace);
        if (itf is null)
        {
            error(t.Unit , pos , $"인터페이스 '{string.Join("." , name)}'이(가) 없습니다.");
            return;
        }
        if (!itf.IsInterface)
        {
            error(t.Unit , pos , $"'{itf.FullName}'은(는) 인터페이스가 아닙니다." + (t.IsClass && itf.IsClass ? " 클래스는 'base = 부모'로 상속합니다." : ""));
            return;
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

    // 생성자 본문에서 대입하거나 선언한 이름 (매개변수, for와 catch의 변수 빼고)
    // hidden: 둘러싼 for와 catch의 변수 (그 안의 어느 블록에서 대입해도 필드가 아님)
    void collectFields(TypeSymbol t , IReadOnlyList<Stmt> statements , HashSet<string> ctorParams , IReadOnlyCollection<string>? hidden = null)
    {
        foreach (var stmt in statements)
        {
            switch (stmt)
            {
                case VarDeclStmt { Const: false } d:
                    if (t.FieldMap.TryGetValue(d.Name , out var existing))
                    {
                        error(t.Unit , d.Pos , existing.Owner == t
                            ? $"필드 '{d.Name}'이(가) 이미 있습니다."
                            : $"'{d.Name}'은(는) 부모 '{existing.Owner.FullName}'에 이미 있는 필드입니다.");
                        break;
                    }
                    if (ctorParams.Contains(d.Name))
                    {
                        error(t.Unit , d.Pos , $"'{d.Name}'은(는) 생성자의 매개변수라서 필드 이름으로 쓸수 없습니다.");
                        break;
                    }
                    addField(t , d.Name , d.Type is null ? new TypeVar() : resolveType(d.Type , t.Unit , t.Namespace) , d.Pos , d);
                    break;
                case AssignStmt { Target: NameExpr { Global: false } n , Op: null }:
                    if (!t.FieldMap.ContainsKey(n.Name) && !ctorParams.Contains(n.Name) && hidden?.Contains(n.Name) != true)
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
            }
        }
    }

    void addField(TypeSymbol t , string name , JType type , SourcePos pos , Stmt? decl)
    {
        if (Unifier.IsVoid(type))
        {
            error(t.Unit , pos , "필드의 타입은 void일수 없습니다.");
            type = PrimType.Object;
        }
        var f = new FieldSymbol { Name = name , Type = type , Index = t.Fields.Count , Owner = t , Pos = pos , Decl = decl };
        t.Fields.Add(f);
        t.FieldMap[name] = f;
    }

    void declareMethod(TypeSymbol t , FuncDecl f)
    {
        var unit = t.Unit;
        if (f.Constexpr)
            error(unit , f.Pos , "메서드는 constexpr일수 없습니다.");
        if (t.FieldMap.ContainsKey(f.Name))
        {
            error(unit , f.Pos , $"'{f.Name}'은(는) 이미 필드 이름입니다.");
            return;
        }
        if (t.OwnMethods.Any(m => m.Name == f.Name))
        {
            error(unit , f.Pos , $"메서드 '{f.Name}'이(가) 이미 있습니다. (이름이 같은 메서드를 여러개 둘수 없습니다)");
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
                error(unit , p.Pos , $"매개변수 '{p.Name}'이(가) 두번 있습니다.");
        var m = new FunctionSymbol {
            Name = f.Name , Decl = f , Namespace = t.Namespace , Unit = unit , Owner = t ,
            DeclaredReturn = f.ReturnType is null ? null : resolveType(f.ReturnType , unit , t.Namespace),
        };
        m.DeclaredParams = new JType?[] { t.Type }.Concat(f.Params.Select(p => p.Type is null ? null : resolveType(p.Type , unit , t.Namespace))).ToArray();
        // 반환 타입은 auto여도 됨 (매개변수 타입이 모두 있으면 인스턴스가 하나)
        m.Generic = m.DeclaredParams.Any(p => p is null);
        if (t.Methods.TryGetValue(f.Name , out var inherited))
        {
            if (t.IsStruct)
            {
                error(unit , f.Pos , $"구조체는 부모 '{inherited.Owner!.FullName}'의 메서드 '{f.Name}'을(를) 다시 정의할수 없습니다.");
                return;
            }
            if (m.Generic || inherited.Generic)
            {
                error(unit , f.Pos , $"'{f.Name}'은(는) 부모 '{inherited.Owner!.FullName}'에 있는 메서드입니다. 다시 정의하려면 두 메서드 모두 매개변수의 타입을 적어야 합니다.");
                return;
            }
            if (!sameParams(m , inherited))
            {
                error(unit , f.Pos , $"'{f.Name}'의 매개변수가 부모 '{inherited.Owner!.FullName}'의 메서드와 다릅니다. ({signature(inherited)})");
                return;
            }
            if (m.DeclaredReturn is JType r1 && inherited.DeclaredReturn is JType r2 && !Unifier.SameType(r1 , r2))
            {
                error(unit , f.Pos , $"'{f.Name}'의 반환 타입 '{r1.Show()}'이(가) 부모 '{inherited.Owner!.FullName}'의 메서드('{r2.Show()}')와 다릅니다.");
                return;
            }
            m.Overrides = inherited;
            m.Slot = inherited.Slot;
            t.Slots[m.Slot] = m;
        }
        else if (t.IsClass && !m.Generic)
        {
            m.Slot = t.Slots.Count;
            t.Slots.Add(m);
        }
        t.Methods[f.Name] = m;
        t.OwnMethods.Add(m);
        program.Functions.Add(m);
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
        if (t.Methods.ContainsKey(sig.Name))
        {
            error(unit , sig.Pos , t.Slots.Any(m => m.Name == sig.Name && m.Owner == t)
                ? $"메서드 '{sig.Name}'이(가) 이미 있습니다."
                : $"'{sig.Name}'은(는) 부모 인터페이스에 이미 있는 메서드입니다.");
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

    /// <summary>파일 검사가 끝날 때: 다시 정의한 메서드의 반환 타입과 인터페이스 구현을 확인</summary>
    void finishTypes(UnitInfo unit)
    {
        foreach (var t in program.Types.Where(t => t.Unit == unit).ToList())
        {
            ensureResolved(t);
            if (!t.IsClass)
                continue;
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
                        error(unit , t.Decl.Pos , $"'{t.FullName}'에 인터페이스 '{itf.FullName}'의 메서드 '{signature(im)}'이(가) 없습니다.");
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
            error(c , pos , "constexpr 함수에서는 객체를 만들수 없습니다.");
        var ctor = t.Ctor!;
        var bound = bindArgs(ctor , args , c , pos , $"'{t.Name}'의 생성자");
        if (bound is null)
            return bad(new NameExpr { Name = t.Name , Pos = pos });
        var inst = getInstance(ctor , new JType[] { t.Type }.Concat(bound.Select(b => b.Type)).ToList() , c , pos);
        for (int i = 0 ; i < bound.Count ; i++)
            if (ctor.DeclaredParams[i + 1] is null)
                bound[i] = coerce(bound[i] , inst.ParamTypes[i + 1] , c , args[i].Pos , $"'{t.Name}'의 생성자의 {i + 1}번째 인자");
        return new BNew { Class = t , Ctor = inst , Args = bound , Type = t.Type , Pos = pos };
    }

    // 메서드와 생성자의 인자 (this 빼고): 타입을 적은 매개변수는 그 타입으로
    List<BExpr>? bindArgs(FunctionSymbol f , IReadOnlyList<Expr> args , Ctx c , SourcePos pos , string what)
    {
        int n = f.DeclaredParams.Length - 1;
        if (args.Count != n)
        {
            error(c , pos , $"{what}은(는) 인자 {n}개를 받는데 {args.Count}개를 넣었습니다.");
            foreach (var a in args)
                bindExpr(a , c);
            return null;
        }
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
                error(c , args[i].Pos , "반환값이 없는 함수의 결과는 인자로 넘길수 없습니다.");
        }
        return bound.ToList();
    }

    /// <summary>
    /// 메서드 호출. 클래스의 메서드는 가상 함수(실행할 때의 타입의 것), 구조체와 base.M은 그 메서드를 바로 부름.
    /// 구조체 값이 변수나 필드가 아니면 복사본에서 부름
    /// </summary>
    BExpr callMethod(BExpr receiver , FunctionSymbol m , IReadOnlyList<Expr> args , Ctx c , SourcePos pos , bool direct = false)
    {
        if (c.Constexpr)
            error(c , pos , "constexpr 함수에서는 메서드를 부를수 없습니다.");
        var owner = m.Owner!;
        var bound = bindArgs(m , args , c , pos , $"'{owner.Name}.{m.Name}'");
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
        var inst = getInstance(m , new JType[] { owner.Type }.Concat(bound.Select(b => b.Type)).ToList() , c , pos);
        for (int i = 0 ; i < bound.Count ; i++)
            if (m.DeclaredParams[i + 1] is null)
                all[i + 1] = coerce(all[i + 1] , inst.ParamTypes[i + 1] , c , args[i].Pos , $"'{owner.Name}.{m.Name}'의 {i + 1}번째 인자");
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
        BNew or BCopy or BSlice or BAs or BDefault => true,
        BCall { Kind: not CallKind.Library } => true,
        BLiteral { Kind: LiteralKind.Null } => true,
        BConvert cv => isFresh(cv.Operand),
        BConditional cd => isFresh(cd.WhenTrue) && isFresh(cd.WhenFalse),
        _ => false
    };

    /// <summary>값의 멤버 <c>x.Name</c> (필드, 아니면 인자 없는 메서드 호출)</summary>
    BExpr bindUserMember(BExpr target , TypeSymbol t , string name , bool nullConditional , Ctx c , SourcePos pos)
    {
        ensureResolved(t);
        if (t.FieldMap.TryGetValue(name , out var f))
            return field(target , f , nullConditional , pos);
        if (t.Methods.TryGetValue(name , out var m))
        {
            if (nullConditional)
            {
                error(c , pos , $"'?.{name}'처럼 null일수 있는 값의 메서드는 부를수 없습니다. null을 먼저 확인하세요.");
                return bad(new NameExpr { Name = name , Pos = pos });
            }
            return callMethod(target , m , Array.Empty<Expr>() , c , pos);
        }
        error(c , pos , $"'{t.FullName}'에는 '{name}'이(가) 없습니다.");
        return bad(new NameExpr { Name = name , Pos = pos });
    }

    static BExpr field(BExpr target , FieldSymbol f , bool nullConditional , SourcePos pos)
    {
        JType type = f.Type;
        if (nullConditional && !Unifier.AcceptsNull(type))
            type = new NullableType(type);
        return new BField { Target = target , Field = f , NullConditional = nullConditional , Type = type , Pos = pos };
    }

    /// <summary><c>base.Name</c>: 필드는 this의 필드, 메서드는 부모의 것을 바로 부름</summary>
    BExpr bindBaseMember(string name , IReadOnlyList<Expr>? args , Ctx c , SourcePos pos)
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
        if (parent.FieldMap.TryGetValue(name , out var f))
        {
            var read = field(self , f , false , pos);
            return args is null || args.Count == 0 ? read : invokeDelegate(read , args , c , pos);
        }
        if (parent.Methods.TryGetValue(name , out var m))
            return callMethod(self , m , args ?? Array.Empty<Expr>() , c , pos , direct: true);
        error(c , pos , $"부모 '{parent.FullName}'에는 '{name}'이(가) 없습니다.");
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
                error(c , e.Pos , "타입을 모르는 값은 바꿀수 없습니다. 변수에 타입을 적어 주세요.");
                return bad(e);
            case UserType s when s.Symbol.IsA(tt):
                // 업캐스팅: 항상 됨 (구조체는 잘라낸 복사)
                return coerce(operand , nullable ? new NullableType(tu) : tu , c , e.Pos , "'->'의 값");
            case UserType s when s.Symbol.IsStruct:
                error(c , e.Pos , tt.IsStruct && tt.IsA(s.Symbol)
                    ? $"구조체는 자식 타입으로 바꿀수 없습니다. ('{s.Symbol.FullName}' -> '{tt.FullName}')"
                    : $"'{s.Symbol.FullName}'을(를) '{tt.FullName}'(으)로 바꿀수 없습니다.");
                return bad(e);
            case UserType s:
                if (tt.IsStruct || s.Symbol.IsClass && tt.IsClass && !tt.IsA(s.Symbol))
                {
                    error(c , e.Pos , $"'{s.Symbol.FullName}'을(를) '{tt.FullName}'(으)로 바꿀수 없습니다.");
                    return bad(e);
                }
                break;
            case PrimType { Kind: Prim.Object }:
                break;
            default:
                error(c , e.Pos , $"'{st.Show()}'을(를) '{tt.FullName}'(으)로 바꿀수 없습니다.");
                return bad(e);
        }
        return new BAs { Operand = operand , Target = tt , Type = new NullableType(tu) , Pos = e.Pos };
    }

    /// <summary>구조체의 필드에 대입하려면 그 구조체가 변수나 필드여야 함 (리스트의 원소나 반환값은 복사본이라 안 됨)</summary>
    bool checkFieldTarget(BField f , Ctx c , SourcePos pos)
    {
        if (f.NullConditional)
        {
            error(c , pos , "'?.'에는 대입할수 없습니다.");
            return false;
        }
        if (Unifier.UserOf(f.Target.Type) is { IsStruct: true } && !isPlace(f.Target))
        {
            error(c , pos , f.Target is BIndex
                ? "리스트나 배열 안의 구조체 값은 필드를 바로 바꿀수 없습니다. 변수에 꺼내서 바꾼 뒤 다시 넣으세요."
                : "변수가 아닌 구조체 값(함수의 결과 등)은 필드를 바꿀수 없습니다. 변수에 넣은 뒤 바꾸세요.");
            return false;
        }
        return true;
    }
}
