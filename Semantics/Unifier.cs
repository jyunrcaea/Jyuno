using System.Numerics;

namespace Jyuno.Semantics;

/// <summary>타입 합치기(unify), 암시적 변환 규칙, 기본 타입</summary>
static class Unifier
{
    public static readonly PrimType[] NumericOrder = {
        PrimType.SByte, PrimType.Byte, PrimType.Short, PrimType.UShort, PrimType.Int, PrimType.UInt,
        PrimType.Long, PrimType.ULong, PrimType.Float, PrimType.Double, PrimType.Decimal
    };

    public static bool IsVoid(JType t) => t.Find() is PrimType { Kind: Prim.Void };
    public static bool IsString(JType t) => t.Find() is PrimType { Kind: Prim.String };
    public static bool IsObject(JType t) => t.Find() is PrimType { Kind: Prim.Object };
    public static bool IsBool(JType t) => t.Find() is PrimType { Kind: Prim.Bool };

    public static bool IsNumeric(JType t) => t.Find() is PrimType p && p.IsNumeric;
    public static bool IsIntegral(JType t) => t.Find() is PrimType p && p.IsIntegral;

    /// <summary>null을 담을수 있는 타입 (T?, object)</summary>
    public static bool AcceptsNull(JType t) => t.Find() switch {
        NullableType => true,
        PrimType { Kind: Prim.Object } => true,
        _ => false
    };

    /// <summary>값 타입인지 (.NET 기준)</summary>
    public static bool IsValueType(JType t) => t.Find() switch {
        PrimType p => p.IsValueType,
        ClrType ct => ct.Definition.IsValueType,
        _ => false
    };

    static VarKind? merge(VarKind a , VarKind b)
    {
        if (a == b)
            return a;
        if (a == VarKind.Any)
            return b;
        if (b == VarKind.Any)
            return a;
        // 순서를 맞춤 (Numeric < IntLit < RealLit, Integral)
        return (a, b) switch {
            (VarKind.Numeric, var k) => k,
            (var k, VarKind.Numeric) => k,
            (VarKind.IntLit, VarKind.RealLit) or (VarKind.RealLit, VarKind.IntLit) => VarKind.RealLit,
            (VarKind.IntLit, VarKind.Integral) or (VarKind.Integral, VarKind.IntLit) => VarKind.Integral,
            _ => null
        };
    }

    /// <summary>타입 변수의 종류가 이 타입을 받을수 있는지 (null 가능 타입이면 안쪽 타입으로 확인)</summary>
    public static bool KindAccepts(TypeVar v , JType t)
    {
        t = t.Find();
        if (t is NullableType n)
            return KindAccepts(v.Kind , n.Inner.Find());
        if (v.Nullable && !AcceptsNull(t))
            return false;
        return KindAccepts(v.Kind , t);
    }

    static bool KindAccepts(VarKind kind , JType t) => kind switch {
        VarKind.Any => true,
        VarKind.Numeric => t is PrimType p && (p.IsNumeric || p.Kind == Prim.Char),
        VarKind.IntLit => t is PrimType p && p.IsNumeric,
        VarKind.RealLit => t is PrimType p && p.IsFloating,
        VarKind.Integral => t is PrimType p && p.IsIntegral,
        VarKind.Collection => t is ListType or ArrayType,
        _ => false
    };

    static bool occurs(TypeVar v , JType t)
    {
        t = t.Find();
        return t switch {
            TypeVar tv => tv == v || tv.Kind == VarKind.Collection && tv.Element is not null && occurs(v , tv.Element),
            NullableType n => occurs(v , n.Inner),
            ListType l => occurs(v , l.Element),
            ArrayType a => occurs(v , a.Element),
            FuncType f => f.Params.Any(p => occurs(v , p)) || occurs(v , f.Return),
            ClrType ct => ct.Args.Any(a => occurs(v , a)),
            _ => false
        };
    }

    /// <summary>두 타입을 같은 타입으로 합침. 합칠수 없으면 false (변수는 그대로)</summary>
    public static bool Unify(JType a , JType b)
    {
        a = a.Find();
        b = b.Find();
        if (ReferenceEquals(a , b))
            return true;
        if (a is TypeVar va)
        {
            if (b is TypeVar vb)
                return mergeVars(va , vb);
            return bind(va , b);
        }
        if (b is TypeVar vb2)
            return bind(vb2 , a);
        switch (a)
        {
            case PrimType:
                return false; // 같은 인스턴스가 아니면 다른 타입
            case NullableType na when b is NullableType nb:
                return Unify(na.Inner , nb.Inner);
            case ListType la when b is ListType lb:
                return Unify(la.Element , lb.Element);
            case ArrayType aa when b is ArrayType ab:
                return Unify(aa.Element , ab.Element);
            case FuncType fa when b is FuncType fb:
                if (fa.Params.Count != fb.Params.Count)
                    return false;
                for (int i = 0 ; i < fa.Params.Count ; i++)
                    if (!Unify(fa.Params[i] , fb.Params[i]))
                        return false;
                return Unify(fa.Return , fb.Return);
            case ErrorType when b is ErrorType:
                return true;
            case ClrType ca when b is ClrType cb:
                if (ca.Definition != cb.Definition || ca.Args.Count != cb.Args.Count)
                    return false;
                for (int i = 0 ; i < ca.Args.Count ; i++)
                    if (!Unify(ca.Args[i] , cb.Args[i]))
                        return false;
                return true;
            case UserType ua when b is UserType ub:
                return ua.Symbol == ub.Symbol;
        }
        return false;
    }

    static bool mergeVars(TypeVar a , TypeVar b)
    {
        var kind = merge(a.Kind , b.Kind);
        if (kind is null)
            return false;
        if (a.Kind == VarKind.Collection || b.Kind == VarKind.Collection)
        {
            if (a.Kind == VarKind.Collection && b.Kind == VarKind.Collection)
            {
                if (!Unify(a.Element! , b.Element!))
                    return false;
            }
            else if (a.Kind == VarKind.Collection)
            {
                if (occurs(b , a.Element!))
                    return false;
                b.Element = a.Element;
            }
        }
        b.Kind = kind.Value;
        b.Nullable |= a.Nullable;
        if (a.Min is BigInteger amin)
            b.Min = b.Min is BigInteger bmin ? BigInteger.Min(amin , bmin) : amin;
        if (a.Max is BigInteger amax)
            b.Max = b.Max is BigInteger bmax ? BigInteger.Max(amax , bmax) : amax;
        if (a.OnFunc is not null)
            (b.OnFunc ??= new()).AddRange(a.OnFunc);
        a.Bound = b;
        return true;
    }

    static bool bind(TypeVar v , JType t)
    {
        if (occurs(v , t))
            return false;
        if (!KindAccepts(v , t))
            return false;
        if (v.OnFunc is not null && t is not FuncType)
            return false;
        // 컬렉션 식: 리스트나 배열로 정해지면 원소도 합침
        if (v.Kind == VarKind.Collection)
        {
            var element = t is ListType l ? l.Element : ((ArrayType)t).Element;
            if (!Unify(v.Element! , element))
                return false;
        }
        v.Bound = t;
        if (v.OnFunc is not null && t is FuncType ft)
        {
            var callbacks = v.OnFunc;
            v.OnFunc = null;
            foreach (var callback in callbacks)
                callback(ft);
        }
        return true;
    }

    /// <summary>끝까지 정해지지 않은 변수의 기본 타입: 정수 상수 long(넘치면 ulong), 실수 double, 숫자 long, null만 object?, 그 외 object</summary>
    public static JType Default(TypeVar v)
    {
        JType t = v.Kind switch {
            VarKind.IntLit or VarKind.Integral or VarKind.Numeric =>
                v.Max is BigInteger max && max > long.MaxValue ? PrimType.ULong : PrimType.Long,
            VarKind.RealLit => PrimType.Double,
            VarKind.Collection => new ArrayType(v.Element!),
            _ => PrimType.Object
        };
        if (v.Nullable && t is PrimType p && p.IsValueType)
            return new NullableType(t);
        return t;
    }

    /// <summary>아직 정해지지 않은 변수를 기본 타입으로 정함</summary>
    public static JType Resolve(JType t)
    {
        t = t.Find();
        switch (t)
        {
            case TypeVar v:
                var d = Default(v);
                if (!Unify(v , d))
                    v.Bound = d;
                if (d is ArrayType da)
                    Resolve(da.Element);
                return d;
            case NullableType n:
                Resolve(n.Inner);
                return t;
            case ListType l:
                Resolve(l.Element);
                return t;
            case ArrayType a:
                Resolve(a.Element);
                return t;
            case FuncType f:
                foreach (var p in f.Params)
                    Resolve(p);
                Resolve(f.Return);
                return t;
            case ClrType ct:
                foreach (var a in ct.Args)
                    Resolve(a);
                return t;
            default:
                return t;
        }
    }

    // ---------- 숫자 변환 (C#과 같음) ----------

    /// <summary>C#의 암시적 숫자 변환</summary>
    public static bool ImplicitNumeric(Prim from , Prim to)
    {
        if (from == to)
            return true;
        // 정수 → bigint (bigint → 다른 타입은 명시적)
        if (to == Prim.BigInt)
            return from <= Prim.ULong;
        if (from == Prim.BigInt)
            return false;
        return from switch {
            Prim.SByte => to is Prim.Short or Prim.Int or Prim.Long or Prim.Float or Prim.Double or Prim.Decimal,
            Prim.Byte => to is Prim.Short or Prim.UShort or Prim.Int or Prim.UInt or Prim.Long or Prim.ULong or Prim.Float or Prim.Double or Prim.Decimal,
            Prim.Short => to is Prim.Int or Prim.Long or Prim.Float or Prim.Double or Prim.Decimal,
            Prim.UShort => to is Prim.Int or Prim.UInt or Prim.Long or Prim.ULong or Prim.Float or Prim.Double or Prim.Decimal,
            Prim.Int => to is Prim.Long or Prim.Float or Prim.Double or Prim.Decimal,
            Prim.UInt => to is Prim.Long or Prim.ULong or Prim.Float or Prim.Double or Prim.Decimal,
            Prim.Long or Prim.ULong => to is Prim.Float or Prim.Double or Prim.Decimal,
            Prim.Char => to is Prim.UShort or Prim.Int or Prim.UInt or Prim.Long or Prim.ULong or Prim.Float or Prim.Double or Prim.Decimal,
            Prim.Float => to is Prim.Double,
            _ => false
        };
    }

    /// <summary>C#의 명시적 숫자 변환 (모든 숫자와 char 사이)</summary>
    public static bool ExplicitNumeric(Prim from , Prim to) =>
        from == Prim.BigInt || to == Prim.BigInt
            ? (from <= Prim.Decimal || from == Prim.BigInt) && (to <= Prim.Decimal || to == Prim.BigInt)
            : (from <= Prim.Decimal || from == Prim.Char) && (to <= Prim.Decimal || to == Prim.Char);

    /// <summary>암시적 변환이 있는지 (둘 다 정해진 타입)</summary>
    public static bool Implicit(JType from , JType to)
    {
        from = from.Find();
        to = to.Find();
        if (SameType(from , to))
            return true;
        if (to is PrimType { Kind: Prim.Object })
            return !IsVoid(from);
        if (from is PrimType pf && to is PrimType pt)
            return ImplicitNumeric(pf.Kind , pt.Kind);
        if (to is NullableType nt)
        {
            if (from is NullableType nf)
                return Implicit(nf.Inner , nt.Inner) && (IsValueType(nf.Inner) == IsValueType(nt.Inner));
            return Implicit(from , nt.Inner);
        }
        // 자식 클래스 → 부모 클래스, 클래스 → 구현한 인터페이스, 자식 구조체 → 부모 구조체 (잘라낸 복사)
        if (from is UserType uf && to is UserType ut)
            return uf.Symbol.IsA(ut.Symbol);
        // 호스트의 .NET 클래스도 자식 → 부모 클래스, 클래스 → 구현한 인터페이스
        if (from is ClrType { Definition.IsValueType: false } cf && to is ClrType { Definition.IsValueType: false } ct && cf.Closed && ct.Closed)
            return ct.Clr.IsAssignableFrom(cf.Clr);
        return false;
    }

    /// <summary>스크립트가 선언한 타입 (null 가능 타입이면 안쪽)</summary>
    public static TypeSymbol? UserOf(JType t) => Underlying(t) is UserType u ? u.Symbol : null;

    /// <summary>구조체 타입 (null 가능 타입이면 안쪽)</summary>
    public static TypeSymbol? StructOf(JType t) => UserOf(t) is { IsStruct: true } s ? s : null;

    public static bool Explicit(JType from , JType to)
    {
        from = from.Find();
        to = to.Find();
        if (Implicit(from , to))
            return true;
        if (from is PrimType { Kind: Prim.Object })
            return !IsVoid(to);
        if (from is PrimType pf && to is PrimType pt)
            return ExplicitNumeric(pf.Kind , pt.Kind);
        if (from is NullableType nf)
            return Explicit(nf.Inner , to is NullableType n2 ? n2.Inner : to);
        if (to is NullableType nt)
            return Explicit(from , nt.Inner);
        return false;
    }

    /// <summary>정해진 타입끼리 같은지 (변수는 같은 변수일 때만)</summary>
    public static bool SameType(JType a , JType b)
    {
        a = a.Find();
        b = b.Find();
        if (ReferenceEquals(a , b))
            return true;
        return (a, b) switch {
            (NullableType x, NullableType y) => SameType(x.Inner , y.Inner),
            (ListType x, ListType y) => SameType(x.Element , y.Element),
            (ArrayType x, ArrayType y) => SameType(x.Element , y.Element),
            (FuncType x, FuncType y) => x.Params.Count == y.Params.Count
                && x.Params.Zip(y.Params , SameType).All(s => s) && SameType(x.Return , y.Return),
            (ErrorType, ErrorType) => true,
            (ClrType x, ClrType y) => x.Definition == y.Definition && x.Args.Count == y.Args.Count && x.Args.Zip(y.Args , SameType).All(s => s),
            (UserType x, UserType y) => x.Symbol == y.Symbol,
            _ => false
        };
    }

    /// <summary>
    /// 이항 숫자 승격: 두 피연산자를 바꿀 타입. 숫자(char 포함)가 아니면 null.
    /// C#과 같고, C#이 막는 조합은 C처럼 넓게: ulong과 부호 있는 정수는 ulong,
    /// decimal이나 bigint와 float/double은 double, bigint와 decimal은 decimal.
    /// </summary>
    public static PrimType? Promote(PrimType a , PrimType b)
    {
        if (!NumberLike(a) || !NumberLike(b))
            return null;
        static bool real(PrimType p) => p.Kind is Prim.Float or Prim.Double;
        if (a.IsBigInt || b.IsBigInt || a.Kind == Prim.Decimal || b.Kind == Prim.Decimal)
        {
            if (real(a) || real(b))
                return PrimType.Double;
            if (a.Kind == Prim.Decimal || b.Kind == Prim.Decimal)
                return PrimType.Decimal;
            // bigint와 정수, char는 bigint
            return PrimType.BigInt;
        }
        if (a.Kind == Prim.Double || b.Kind == Prim.Double)
            return PrimType.Double;
        if (a.Kind == Prim.Float || b.Kind == Prim.Float)
            return PrimType.Float;
        // ulong과 부호 있는 정수는 C처럼 ulong (같은 크기면 부호 없는 쪽)
        if (a.Kind == Prim.ULong || b.Kind == Prim.ULong)
            return PrimType.ULong;
        if (a.Kind == Prim.Long || b.Kind == Prim.Long)
            return PrimType.Long;
        if (a.Kind == Prim.UInt || b.Kind == Prim.UInt)
        {
            var other = a.Kind == Prim.UInt ? b : a;
            return other.Kind is Prim.SByte or Prim.Short or Prim.Int ? PrimType.Long : PrimType.UInt;
        }
        return PrimType.Int;
    }

    /// <summary>숫자나 char (C에서 산술 타입인 것, bool 제외)</summary>
    public static bool NumberLike(PrimType p) => p.IsNumeric || p.Kind == Prim.Char;

    /// <summary>
    /// C 계열의 넓은 암묵적 변환이 되는지 (C#의 암시적 변환은 아님): 숫자(char 포함)끼리는 좁아지는 쪽도,
    /// 숫자와 bool 사이도 (0이 아니면 true, true는 1). null 가능 값은 null 가능 숫자 타입으로만
    /// </summary>
    public static bool Arithmetic(JType from , JType to)
    {
        from = from.Find();
        to = to.Find();
        if (from is NullableType nf)
            return to is NullableType nt && nf.Inner.Find() is PrimType a && nt.Inner.Find() is PrimType b && NumberLike(a) && NumberLike(b);
        if (to is NullableType n)
            to = n.Inner.Find();
        return from is PrimType p && to is PrimType q
            && (NumberLike(p) || p.Kind == Prim.Bool) && (NumberLike(q) || q.Kind == Prim.Bool)
            && !(p.Kind == Prim.Bool && q.Kind == Prim.Bool);
    }

    /// <summary>숫자 상수나 숫자 연산에 쓰인, 아직 정해지지 않은 타입</summary>
    public static bool NumericVar(JType t) => t.Find() is TypeVar { Nullable: false , Kind: VarKind.Numeric or VarKind.IntLit or VarKind.RealLit or VarKind.Integral };

    /// <summary>단항 승격 (+x, -x, ~x): 작은 정수와 char는 int</summary>
    public static PrimType? PromoteUnary(PrimType a) => a.Kind switch {
        Prim.SByte or Prim.Byte or Prim.Short or Prim.UShort or Prim.Char => PrimType.Int,
        _ when a.IsNumeric => a,
        _ => null
    };

    public static JType Underlying(JType t)
    {
        t = t.Find();
        return t is NullableType n ? n.Inner.Find() : t;
    }

    public static PrimType? FromClr(Type t) => Type.GetTypeCode(t) switch {
        TypeCode.SByte => PrimType.SByte,
        TypeCode.Byte => PrimType.Byte,
        TypeCode.Int16 => PrimType.Short,
        TypeCode.UInt16 => PrimType.UShort,
        TypeCode.Int32 => PrimType.Int,
        TypeCode.UInt32 => PrimType.UInt,
        TypeCode.Int64 => PrimType.Long,
        TypeCode.UInt64 => PrimType.ULong,
        TypeCode.Single => PrimType.Float,
        TypeCode.Double => PrimType.Double,
        TypeCode.Decimal => PrimType.Decimal,
        TypeCode.Char => PrimType.Char,
        TypeCode.Boolean => PrimType.Bool,
        TypeCode.String => PrimType.String,
        _ => t == typeof(object) ? PrimType.Object : t == typeof(void) ? PrimType.Void : t == typeof(BigInteger) ? PrimType.BigInt : null
    };

    /// <summary>
    /// .NET 타입을 Jyuno 타입으로. 제네릭 매개변수는 <paramref name="generics"/>의 변수로.
    /// </summary>
    public static JType FromClr(Type t , IReadOnlyDictionary<Type , JType>? generics = null)
    {
        if (t.IsGenericParameter)
            return generics is not null && generics.TryGetValue(t , out var g) ? g : PrimType.Object;
        if (FromClr(t) is PrimType p)
            return p;
        if (t.IsArray)
            return new ArrayType(FromClr(t.GetElementType()! , generics));
        if (t == typeof(JyunoError))
            return ErrorType.Instance;
        if (t.IsGenericType)
        {
            var def = t.GetGenericTypeDefinition();
            var args = t.GetGenericArguments();
            if (def == typeof(Nullable<>))
                return new NullableType(FromClr(args[0] , generics));
            if (def == typeof(List<>))
                return new ListType(FromClr(args[0] , generics));
            if (DelegateTypes.IsFunc(t))
                return new FuncType(args.Take(args.Length - 1).Select(a => FromClr(a , generics)).ToList() , FromClr(args[^1] , generics));
            if (DelegateTypes.IsAction(t))
                return new FuncType(args.Select(a => FromClr(a , generics)).ToList() , PrimType.Void);
            return new ClrType(def , args.Select(a => FromClr(a , generics)).ToArray());
        }
        if (t == typeof(Action))
            return new FuncType(Array.Empty<JType>() , PrimType.Void);
        return new ClrType(t);
    }
}
