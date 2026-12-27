using System.Diagnostics.CodeAnalysis;
using System.Collections;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Text;
using Jyuno.Execution;
using Jyuno.Semantics;

namespace Jyuno.Library;

/// <summary><see cref="TypeShape"/>의 종류 (앞쪽은 기본 타입과 같은 순서)</summary>
[Experimental("JYUNO002")]
public enum ShapeKind
{
    SByte, Byte, Short, UShort, Int, UInt, Long, ULong, Float, Double, Decimal, Char, Bool, String, Object, BigInt,
    Nullable, List, Array, Dictionary, HashSet, Class, Json, DateTime, TimeSpan, Unsupported
}

/// <summary>
/// 스크립트 타입의 모양 (Json.Deserialize가 받음). .NET 타입만으로는 스크립트의 클래스를 알수 없어서
/// 검사기가 정한 타입을 실행 엔진이 이 모양으로 넘깁니다. AOT로 만든 C# 코드가 직접 만들어 쓰므로 public입니다.
/// </summary>
[Experimental("JYUNO002")]
public sealed class TypeShape
{
    public TypeShape(ShapeKind kind , Type clr , string name , TypeShape? element = null , TypeShape? key = null , ScriptClass? cls = null)
    {
        Kind = kind;
        Clr = clr;
        Name = name;
        Element = element;
        Key = key;
        Class = cls;
    }

    public ShapeKind Kind { get; }
    /// <summary>값의 .NET 타입</summary>
    public Type Clr { get; }
    /// <summary>스크립트의 타입 이름 (오류 메시지)</summary>
    public string Name { get; }
    /// <summary>T?의 T, 리스트/배열/HashSet의 원소, Dictionary의 값</summary>
    public TypeShape? Element { get; }
    /// <summary>Dictionary의 키</summary>
    public TypeShape? Key { get; }
    /// <summary>클래스와 구조체</summary>
    public ScriptClass? Class { get; }

    MethodInfo? adder;
    internal MethodInfo Adder => adder ??= Clr.GetMethod("Add" , new[] { Element!.Clr })!;

    /// <summary>
    /// 빈 리스트/배열/HashSet/Dictionary를 만드는 함수 (인자: 원소 수). AOT로 만든 코드가 타입을 알고 채우므로
    /// NativeAOT에서도 생성자가 트리밍되지 않음. 없으면 리플렉션으로 만듦 (Interpret, JIT)
    /// </summary>
    public Func<int , object>? Create { get; set; }
    /// <summary>HashSet에 원소를 넣는 함수 (AOT로 만든 코드가 채움, 없으면 리플렉션)</summary>
    public Action<object , object?>? AddItem { get; set; }

    // AOT로 만든 코드가 Create, AddItem에 넣는 함수 (제네릭 인자를 코드에 쓰므로 미리 컴파일됨)
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static object NewList<T>(int count) => new List<T>(count);
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static object NewArray<T>(int count) => new T[count];
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static object NewSet<T>(int count) => new HashSet<T>();
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static void AddToSet<T>(object set , object? item) => ((HashSet<T>)set).Add((T)item!);
    [System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
    public static object NewDictionary<TKey , TValue>(int count) where TKey : notnull => new Dictionary<TKey , TValue>(count);

    internal static readonly TypeShape IntShape = new(ShapeKind.Int , typeof(int) , "int");
    internal static readonly TypeShape LongShape = new(ShapeKind.Long , typeof(long) , "long");
    internal static readonly TypeShape DoubleShape = new(ShapeKind.Double , typeof(double) , "double");
    internal static readonly TypeShape BoolShape = new(ShapeKind.Bool , typeof(bool) , "bool");
    internal static readonly TypeShape StringShape = new(ShapeKind.String , typeof(string) , "string");
    internal static readonly TypeShape BigIntShape = new(ShapeKind.BigInt , typeof(BigInteger) , "bigint");

    /// <summary>검사기의 타입 → 모양 (클래스는 실행 정보로)</summary>
    internal static TypeShape From(JType type , Func<TypeSymbol , ScriptClass> classOf)
    {
        var t = type.Find();
        string name = t.Show();
        switch (t)
        {
            case NullableType n:
                return new TypeShape(ShapeKind.Nullable , t.Clr , name , From(n.Inner , classOf));
            case PrimType p when p.Kind != Prim.Void:
                return new TypeShape(p.Kind == Prim.BigInt ? ShapeKind.BigInt : (ShapeKind)(int)p.Kind , t.Clr , name);
            case ListType l:
                return new TypeShape(ShapeKind.List , t.Clr , name , From(l.Element , classOf));
            case ArrayType a:
                return new TypeShape(ShapeKind.Array , t.Clr , name , From(a.Element , classOf));
            case ClrType c when c.Definition == typeof(Dictionary<,>):
                return new TypeShape(ShapeKind.Dictionary , t.Clr , name , From(c.Args[1] , classOf) , From(c.Args[0] , classOf));
            case ClrType c when c.Definition == typeof(HashSet<>):
                return new TypeShape(ShapeKind.HashSet , t.Clr , name , From(c.Args[0] , classOf));
            case ClrType c when c.Definition == typeof(JsonValue):
                return new TypeShape(ShapeKind.Json , t.Clr , name);
            case ClrType c when c.Definition == typeof(DateTime):
                return new TypeShape(ShapeKind.DateTime , t.Clr , name);
            case ClrType c when c.Definition == typeof(TimeSpan):
                return new TypeShape(ShapeKind.TimeSpan , t.Clr , name);
            case UserType u:
                return new TypeShape(ShapeKind.Class , t.Clr , name , cls: classOf(u.Symbol));
            default:
                return new TypeShape(ShapeKind.Unsupported , typeof(object) , name);
        }
    }

    /// <summary>Json에서 읽을수 없는 타입이면 그 이유 (컴파일 오류)</summary>
    internal static string? Problem(JType type) => problem(type , new HashSet<TypeSymbol>());

    static string? problem(JType type , HashSet<TypeSymbol> seen)
    {
        var t = Unifier.Resolve(type);
        switch (t)
        {
            case NullableType n:
                return problem(n.Inner , seen);
            case PrimType p:
                return p.Kind == Prim.Void ? unsupported(t) : null;
            case ListType l:
                return problem(l.Element , seen);
            case ArrayType a:
                return problem(a.Element , seen);
            case ClrType c when c.Definition == typeof(Dictionary<,>):
            {
                var k = Unifier.Resolve(c.Args[0]);
                if (k is not PrimType { Kind: not (Prim.Object or Prim.Decimal or Prim.Void) })
                    return $"'{t.Show()}'의 키 타입 '{k.Show()}'은(는) Json에서 읽을수 없습니다. (문자열, 숫자, 문자, bool만)";
                return problem(c.Args[1] , seen);
            }
            case ClrType c when c.Definition == typeof(HashSet<>):
                return problem(c.Args[0] , seen);
            case ClrType c when c.Definition == typeof(JsonValue) || c.Definition == typeof(DateTime) || c.Definition == typeof(TimeSpan):
                return null;
            case UserType u:
            {
                if (u.Symbol.IsInterface)
                    return $"인터페이스 '{t.Show()}'은(는) Json에서 만들수 없습니다.";
                if (!seen.Add(u.Symbol))
                    return null;
                foreach (var f in u.Symbol.Fields)
                    if (problem(f.Type , seen) is string inner)
                        return inner;
                return null;
            }
            default:
                return unsupported(t);
        }
    }

    static string unsupported(JType t) => $"'{t.Show()}'은(는) Json에서 읽을수 없습니다.";

    public override string ToString() => Name;
}

/// <summary>Json 값 (Json.Parse의 결과). 바뀌지 않습니다.</summary>
public sealed class JsonValue : IShowable
{
    internal enum Kinds { Null, Bool, Number, String, Array, Object }

    internal readonly Kinds Kind;
    internal readonly bool Bool;
    /// <summary>숫자는 원문, 문자열은 내용</summary>
    internal readonly string? Text;
    internal readonly List<JsonValue>? Items;
    internal readonly List<string>? Keys;
    internal readonly Dictionary<string , int>? Index;

    JsonValue(Kinds kind , bool b = false , string? text = null , List<JsonValue>? items = null , List<string>? keys = null , Dictionary<string , int>? index = null)
    {
        Kind = kind;
        Bool = b;
        Text = text;
        Items = items;
        Keys = keys;
        Index = index;
    }

    internal static readonly JsonValue Null = new(Kinds.Null);
    internal static readonly JsonValue True = new(Kinds.Bool , true);
    internal static readonly JsonValue False = new(Kinds.Bool , false);
    internal static JsonValue Number(string text) => new(Kinds.Number , text: text);
    internal static JsonValue String(string text) => new(Kinds.String , text: text);
    internal static JsonValue Array(List<JsonValue> items) => new(Kinds.Array , items: items);
    internal static JsonValue Object(List<string> keys , List<JsonValue> values , Dictionary<string , int> index) =>
        new(Kinds.Object , items: values , keys: keys , index: index);

    /// <summary>종류: null, bool, number, string, array, object</summary>
    public string KindName => Kind switch {
        Kinds.Null => "null", Kinds.Bool => "bool", Kinds.Number => "number", Kinds.String => "string", Kinds.Array => "array", _ => "object"
    };

    /// <summary>줄바꿈 없는 Json 문자열</summary>
    public string Show() => JsonWriter.Write(this , 0 , typeof(JsonValue));

    public override string ToString() => Show();
}

/// <summary>Json 문자열 → <see cref="JsonValue"/> (RFC 8259, Native JS 런타임과 같은 규칙과 오류 메시지)</summary>
sealed class JsonParser
{
    readonly string s;
    int i;
    readonly int maxDepth = Limits.MaxJsonDepth;
    int depth;

    JsonParser(string text) => s = text;

    public static JsonValue Parse(string? text)
    {
        if (text is null)
            throw new NullReferenceException();
        var p = new JsonParser(text);
        p.skip();
        var v = p.value();
        p.skip();
        if (p.i < p.s.Length)
            throw p.fail("Json 값 뒤에 다른 내용이 있습니다" , p.i);
        return v;
    }

    JyunoException fail(string reason , int at)
    {
        int line = 1, col = 1;
        for (int k = 0 ; k < at && k < s.Length ; k++)
        {
            if (s[k] == '\n')
            {
                line++;
                col = 1;
            }
            else
                col++;
        }
        return new JyunoException(JyunoErrorCode.InvalidFormat , $"Json 형식이 올바르지 않습니다: {reason} ({line}줄 {col}칸)");
    }

    JyunoException unexpected(int at) => at >= s.Length
        ? fail("Json이 중간에 끝났습니다" , at)
        : fail($"'{display(s[at])}'을(를) 예상하지 못했습니다" , at);

    static string display(char c) => c < 0x20 ? "\\u" + ((int)c).ToString("X4") : c.ToString();

    void skip()
    {
        while (i < s.Length && s[i] is ' ' or '\t' or '\n' or '\r')
            i++;
    }

    JsonValue value()
    {
        if (i >= s.Length)
            throw unexpected(i);
        char c = s[i];
        switch (c)
        {
            case 'n': word("null"); return JsonValue.Null;
            case 't': word("true"); return JsonValue.True;
            case 'f': word("false"); return JsonValue.False;
            case '"': return JsonValue.String(str());
            case '[': return array();
            case '{': return obj();
        }
        if (c == '-' || c is >= '0' and <= '9')
            return JsonValue.Number(number());
        throw unexpected(i);
    }

    void word(string w)
    {
        for (int k = 0 ; k < w.Length ; k++)
        {
            if (i + k >= s.Length || s[i + k] != w[k])
                throw unexpected(i + k);
        }
        i += w.Length;
    }

    string number()
    {
        int start = i;
        if (s[i] == '-')
            i++;
        if (i < s.Length && s[i] == '0')
            i++;
        else if (i < s.Length && s[i] is >= '1' and <= '9')
            digits();
        else
            throw fail("숫자 형식이 잘못되었습니다" , i);
        if (i < s.Length && s[i] == '.')
        {
            i++;
            if (!(i < s.Length && s[i] is >= '0' and <= '9'))
                throw fail("숫자 형식이 잘못되었습니다" , i);
            digits();
        }
        if (i < s.Length && s[i] is 'e' or 'E')
        {
            i++;
            if (i < s.Length && s[i] is '+' or '-')
                i++;
            if (!(i < s.Length && s[i] is >= '0' and <= '9'))
                throw fail("숫자 형식이 잘못되었습니다" , i);
            digits();
        }
        return s.Substring(start , i - start);
    }

    void digits()
    {
        while (i < s.Length && s[i] is >= '0' and <= '9')
            i++;
    }

    string str()
    {
        i++; // "
        int start = i;
        // 이스케이프가 없으면 그대로 자름
        while (i < s.Length && s[i] != '"' && s[i] != '\\' && s[i] >= 0x20)
            i++;
        if (i < s.Length && s[i] == '"')
            return s.Substring(start , i++ - start);
        var sb = new StringBuilder();
        sb.Append(s , start , i - start);
        while (true)
        {
            if (i >= s.Length)
                throw unexpected(i);
            char c = s[i];
            if (c == '"')
            {
                i++;
                return sb.ToString();
            }
            if (c < 0x20)
                throw fail("문자열 안에 제어 문자가 있습니다" , i);
            if (c != '\\')
            {
                sb.Append(c);
                i++;
                continue;
            }
            int at = i;
            if (i + 1 >= s.Length)
                throw unexpected(i + 1);
            char e = s[i + 1];
            i += 2;
            switch (e)
            {
                case '"': sb.Append('"'); break;
                case '\\': sb.Append('\\'); break;
                case '/': sb.Append('/'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case 'u':
                {
                    int code = 0;
                    for (int k = 0 ; k < 4 ; k++)
                    {
                        if (i >= s.Length)
                            throw unexpected(i);
                        int h = hex(s[i]);
                        if (h < 0)
                            throw fail("잘못된 이스케이프입니다" , at);
                        code = code * 16 + h;
                        i++;
                    }
                    sb.Append((char)code);
                    break;
                }
                default:
                    throw fail("잘못된 이스케이프입니다" , at);
            }
        }
    }

    static int hex(char c) => c switch {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1
    };

    void enter()
    {
        if (++depth > maxDepth)
            throw new JyunoException(JyunoErrorCode.InvalidArgument , $"Json이 너무 깊습니다. (최대 {maxDepth}단계)");
        if ((depth & 15) == 0)
            Limits.Poll();
    }

    JsonValue array()
    {
        enter();
        i++; // [
        var items = new List<JsonValue>();
        skip();
        if (i < s.Length && s[i] == ']')
        {
            i++;
            depth--;
            return JsonValue.Array(items);
        }
        while (true)
        {
            skip();
            items.Add(value());
            skip();
            if (i < s.Length && s[i] == ',')
            {
                i++;
                continue;
            }
            if (i < s.Length && s[i] == ']')
            {
                i++;
                depth--;
                return JsonValue.Array(items);
            }
            throw unexpected(i);
        }
    }

    JsonValue obj()
    {
        enter();
        i++; // {
        var keys = new List<string>();
        var values = new List<JsonValue>();
        var index = new Dictionary<string , int>(StringComparer.Ordinal);
        skip();
        if (i < s.Length && s[i] == '}')
        {
            i++;
            depth--;
            return JsonValue.Object(keys , values , index);
        }
        while (true)
        {
            skip();
            if (!(i < s.Length && s[i] == '"'))
                throw unexpected(i);
            string key = str();
            skip();
            if (!(i < s.Length && s[i] == ':'))
                throw unexpected(i);
            i++;
            skip();
            var v = value();
            // 같은 키가 또 나오면 처음 자리에 나중 값
            if (index.TryGetValue(key , out int at))
                values[at] = v;
            else
            {
                index[key] = keys.Count;
                keys.Add(key);
                values.Add(v);
            }
            skip();
            if (i < s.Length && s[i] == ',')
            {
                i++;
                continue;
            }
            if (i < s.Length && s[i] == '}')
            {
                i++;
                depth--;
                return JsonValue.Object(keys , values , index);
            }
            throw unexpected(i);
        }
    }
}

/// <summary>값 → Json 문자열 (JSON.stringify와 같은 모양, 숫자는 출력과 같은 모양)</summary>
sealed class JsonWriter
{
    readonly StringBuilder sb = new();
    readonly int indent;
    readonly int maxDepth = Limits.MaxJsonDepth;
    readonly int maxLength = Limits.MaxStringLength;
    int count;

    JsonWriter(int indent) => this.indent = indent;

    public static string Write(object? value , int indent , Type? staticType = null)
    {
        if (indent < 0 || indent > 10)
            throw new JyunoException(JyunoErrorCode.InvalidArgument , "들여쓰기는 0부터 10까지입니다.");
        var w = new JsonWriter(indent);
        w.write(value , 0);
        return w.sb.ToString();
    }

    void check()
    {
        if (sb.Length > maxLength)
            throw new JyunoLimitException(JyunoErrorCode.StringLength , $"문자열이 너무 깁니다. (최대 {maxLength}자)");
        if ((++count & 255) == 0)
            Limits.Poll();
    }

    static JyunoException cannot(string what) => new(JyunoErrorCode.InvalidArgument , what);

    void write(object? v , int depth)
    {
        check();
        switch (v)
        {
            case null: sb.Append("null"); return;
            case bool b: sb.Append(b ? "true" : "false"); return;
            case string s: quote(s); return;
            case char c: quote(c.ToString()); return;
            case double d:
                if (double.IsNaN(d) || double.IsInfinity(d))
                    throw cannot("Json에는 NaN과 Infinity를 쓸수 없습니다.");
                sb.Append(Values.Show(d));
                return;
            case float f:
                if (float.IsNaN(f) || float.IsInfinity(f))
                    throw cannot("Json에는 NaN과 Infinity를 쓸수 없습니다.");
                sb.Append(Values.Show(f));
                return;
            case sbyte or byte or short or ushort or int or uint or long or ulong or decimal or BigInteger:
                sb.Append(Values.Show(v));
                return;
            case JsonValue j: json(j , depth); return;
            case DateTime dt: quote(TimeOps.Show(dt , 'T')); return;
            case TimeSpan ts: quote(TimeOps.Show(ts)); return;
            case ScriptObject o:
            {
                open('{' , depth);
                int count = o.Class.FieldNames.Length;
                for (int k = 0 ; k < count ; k++)
                    member(k , o.Class.FieldNames[k] , o.GetField(k) , depth + 1);
                close('}' , count , depth);
                return;
            }
            case IDictionary dict:
            {
                open('{' , depth);
                int k = 0;
                foreach (DictionaryEntry e in dict)
                    member(k++ , Values.Show(e.Key) , e.Value , depth + 1);
                close('}' , k , depth);
                return;
            }
            case IList list:
            {
                open('[' , depth);
                for (int k = 0 ; k < list.Count ; k++)
                    item(k , list[k] , depth + 1);
                close(']' , list.Count , depth);
                return;
            }
            case IItemList items:
                write(items.ItemList() , depth);
                return;
            case JyunoError e: quote(e.Message); return;
            case Delegate: throw cannot("함수는 Json으로 바꿀수 없습니다.");
        }
        var type = v.GetType();
        if (type.IsGenericType)
        {
            var def = type.GetGenericTypeDefinition();
            if (def == typeof(KeyValuePair<,>))
            {
                open('{' , depth);
                var (key , value) = Values.KeyValue(v);
                member(0 , "Key" , key , depth + 1);
                member(1 , "Value" , value , depth + 1);
                close('}' , 2 , depth);
                return;
            }
            if (def == typeof(HashSet<>) || def == typeof(Queue<>) || def == typeof(Stack<>))
            {
                open('[' , depth);
                int k = 0;
                foreach (var x in (IEnumerable)v)
                    item(k++ , x , depth + 1);
                close(']' , k , depth);
                return;
            }
        }
        throw cannot("이 값은 Json으로 바꿀수 없습니다.");
    }

    void json(JsonValue j , int depth)
    {
        switch (j.Kind)
        {
            case JsonValue.Kinds.Null: sb.Append("null"); return;
            case JsonValue.Kinds.Bool: sb.Append(j.Bool ? "true" : "false"); return;
            case JsonValue.Kinds.Number: sb.Append(j.Text); return;
            case JsonValue.Kinds.String: quote(j.Text!); return;
            case JsonValue.Kinds.Array:
                open('[' , depth);
                for (int k = 0 ; k < j.Items!.Count ; k++)
                    item(k , j.Items[k] , depth + 1);
                close(']' , j.Items.Count , depth);
                return;
            default:
                open('{' , depth);
                for (int k = 0 ; k < j.Keys!.Count ; k++)
                    member(k , j.Keys[k] , j.Items![k] , depth + 1);
                close('}' , j.Keys.Count , depth);
                return;
        }
    }

    void open(char c , int depth)
    {
        if (depth + 1 > maxDepth)
            throw new JyunoException(JyunoErrorCode.InvalidArgument , $"Json이 너무 깊습니다. (최대 {maxDepth}단계)");
        sb.Append(c);
    }

    void close(char c , int n , int depth)
    {
        if (n > 0 && indent > 0)
            newline(depth);
        sb.Append(c);
    }

    void newline(int depth) => sb.Append('\n').Append(' ' , depth * indent);

    void item(int k , object? v , int depth)
    {
        if (k > 0)
            sb.Append(',');
        if (indent > 0)
            newline(depth);
        write(v , depth);
    }

    void member(int k , string key , object? v , int depth)
    {
        if (k > 0)
            sb.Append(',');
        if (indent > 0)
            newline(depth);
        quote(key);
        sb.Append(indent > 0 ? ": " : ":");
        write(v , depth);
    }

    // JSON.stringify와 같은 이스케이프 (짝 없는 서로게이트는 \udxxx)
    void quote(string s)
    {
        sb.Append('"');
        for (int k = 0 ; k < s.Length ; k++)
        {
            char c = s[k];
            switch (c)
            {
                case '"': sb.Append("\\\""); continue;
                case '\\': sb.Append("\\\\"); continue;
                case '\b': sb.Append("\\b"); continue;
                case '\f': sb.Append("\\f"); continue;
                case '\n': sb.Append("\\n"); continue;
                case '\r': sb.Append("\\r"); continue;
                case '\t': sb.Append("\\t"); continue;
            }
            if (c < 0x20)
                sb.Append("\\u").Append(((int)c).ToString("x4"));
            else if (char.IsHighSurrogate(c))
            {
                if (k + 1 < s.Length && char.IsLowSurrogate(s[k + 1]))
                {
                    sb.Append(c).Append(s[k + 1]);
                    k++;
                }
                else
                    sb.Append("\\u").Append(((int)c).ToString("x4"));
            }
            else if (char.IsLowSurrogate(c))
                sb.Append("\\u").Append(((int)c).ToString("x4"));
            else
                sb.Append(c);
        }
        sb.Append('"');
        if (sb.Length > maxLength)
            throw new JyunoLimitException(JyunoErrorCode.StringLength , $"문자열이 너무 깁니다. (최대 {maxLength}자)");
    }
}

/// <summary>원소 목록으로 Json에 쓰는 값 (PriorityQueue)</summary>
interface IItemList
{
    IList ItemList();
}

/// <summary><see cref="JsonValue"/> → 스크립트 값 (모양을 따라)</summary>
sealed class JsonReader
{
    // 빈 컬렉션: AOT로 만든 코드는 TypeShape.Create를 채우므로 리플렉션을 쓰지 않음.
    // NativeAOT에서는 RuntimeFeature.IsDynamicCodeSupported가 상수 false라서 아래의 리플렉션 코드가 실행 파일에서 빠짐
    object create(TypeShape s , int count)
    {
        if (s.Create is { } make)
            return make(count);
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            throw fail($"'{s.Name}'을(를) 만들수 없습니다. (NativeAOT에서는 AOT로 만든 코드의 Json.Deserialize만 됨)");
        return s.Kind switch {
            ShapeKind.List => Activator.CreateInstance(s.Clr , count)!,
            ShapeKind.Array => System.Array.CreateInstance(s.Element!.Clr , count),
            _ => Activator.CreateInstance(s.Clr)!,
        };
    }

    Action<object , object?> reflectionAdder(TypeShape s)
    {
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
            throw fail($"'{s.Name}'에 원소를 넣을수 없습니다. (NativeAOT에서는 AOT로 만든 코드의 Json.Deserialize만 됨)");
        var add = s.Adder;
        return (set , item) => add.Invoke(set , new[] { item });
    }

    // 지금 읽는 자리 ($.Items[2]처럼 오류 메시지에 넣음)
    readonly List<string> path = new();

    public static object? Read(JsonValue j , TypeShape s) => new JsonReader().read(j , s);

    JyunoException fail(string message) => new(JyunoErrorCode.InvalidFormat , path.Count == 0 ? message : "$" + string.Concat(path) + ": " + message);

    object? at(string part , JsonValue j , TypeShape s)
    {
        path.Add(part);
        var v = read(j , s);
        path.RemoveAt(path.Count - 1);
        return v;
    }

    static string index(int k) => "[" + k.ToString(CultureInfo.InvariantCulture) + "]";

    object? read(JsonValue j , TypeShape s)
    {
        switch (s.Kind)
        {
            case ShapeKind.Json:
                return j;
            case ShapeKind.Object:
                return natural(j);
            case ShapeKind.Nullable:
                return j.Kind == JsonValue.Kinds.Null ? null : read(j , s.Element!);
        }
        if (j.Kind == JsonValue.Kinds.Null)
            throw fail($"Json의 null을 '{s.Name}'에 넣을수 없습니다.");
        switch (s.Kind)
        {
            case ShapeKind.Bool:
                return j.Kind == JsonValue.Kinds.Bool ? j.Bool : throw mismatch(j , s);
            case ShapeKind.String:
                return j.Kind == JsonValue.Kinds.String ? j.Text : throw mismatch(j , s);
            case ShapeKind.Char:
                return j.Kind == JsonValue.Kinds.String && j.Text!.Length == 1 ? j.Text[0] : throw mismatch(j , s);
            case ShapeKind.SByte or ShapeKind.Byte or ShapeKind.Short or ShapeKind.UShort or ShapeKind.Int or ShapeKind.UInt or ShapeKind.Long or ShapeKind.ULong:
                return j.Kind == JsonValue.Kinds.Number ? Integer(j.Text! , s) ?? throw mismatch(j , s) : throw mismatch(j , s);
            case ShapeKind.BigInt:
                return j.Kind == JsonValue.Kinds.Number && isInteger(j.Text!) ? Big(j.Text!) : throw mismatch(j , s);
            case ShapeKind.Double:
                return j.Kind == JsonValue.Kinds.Number ? double.Parse(j.Text! , NumberStyles.Float , CultureInfo.InvariantCulture) : throw mismatch(j , s);
            case ShapeKind.Float:
                return j.Kind == JsonValue.Kinds.Number ? (float)double.Parse(j.Text! , NumberStyles.Float , CultureInfo.InvariantCulture) : throw mismatch(j , s);
            case ShapeKind.Decimal:
                if (j.Kind == JsonValue.Kinds.Number && decimal.TryParse(j.Text! , NumberStyles.Float , CultureInfo.InvariantCulture , out var m))
                    return m;
                throw mismatch(j , s);
            case ShapeKind.DateTime:
                return j.Kind == JsonValue.Kinds.String ? TimeOps.ParseDate(j.Text!) ?? throw mismatch(j , s) : throw mismatch(j , s);
            case ShapeKind.TimeSpan:
                return j.Kind == JsonValue.Kinds.String ? TimeOps.ParseSpan(j.Text!) ?? throw mismatch(j , s) : throw mismatch(j , s);
            case ShapeKind.List:
            {
                if (j.Kind != JsonValue.Kinds.Array)
                    throw mismatch(j , s);
                var list = (IList)create(s , j.Items!.Count);
                for (int k = 0 ; k < j.Items.Count ; k++)
                    list.Add(at(index(k) , j.Items[k] , s.Element!));
                return list;
            }
            case ShapeKind.Array:
            {
                if (j.Kind != JsonValue.Kinds.Array)
                    throw mismatch(j , s);
                var array = (System.Array)create(s , j.Items!.Count);
                for (int k = 0 ; k < j.Items.Count ; k++)
                    array.SetValue(at(index(k) , j.Items[k] , s.Element!) , k);
                return array;
            }
            case ShapeKind.HashSet:
            {
                if (j.Kind != JsonValue.Kinds.Array)
                    throw mismatch(j , s);
                var set = create(s , j.Items!.Count);
                var addItem = s.AddItem ?? reflectionAdder(s);
                for (int k = 0 ; k < j.Items!.Count ; k++)
                    addItem(set , at(index(k) , j.Items[k] , s.Element!));
                return set;
            }
            case ShapeKind.Dictionary:
            {
                if (j.Kind != JsonValue.Kinds.Object)
                    throw mismatch(j , s);
                var dict = (IDictionary)create(s , j.Keys!.Count);
                for (int k = 0 ; k < j.Keys!.Count ; k++)
                {
                    path.Add("." + j.Keys[k]);
                    var key = Key(j.Keys[k] , s.Key!) ?? throw fail($"Json 키 '{j.Keys[k]}'을(를) '{s.Key!.Name}'(으)로 바꿀수 없습니다.");
                    dict[key] = read(j.Items![k] , s.Element!);
                    path.RemoveAt(path.Count - 1);
                }
                return dict;
            }
            case ShapeKind.Class:
            {
                var cls = s.Class!;
                if (cls.IsInterface)
                    throw fail($"인터페이스 '{s.Name}'은(는) Json에서 만들수 없습니다.");
                if (j.Kind != JsonValue.Kinds.Object)
                    throw mismatch(j , s);
                var o = cls.New();
                var shapes = cls.FieldShapes;
                for (int k = 0 ; k < j.Keys!.Count ; k++)
                {
                    int f = System.Array.IndexOf(cls.FieldNames , j.Keys[k]);
                    if (f >= 0)
                        o.SetField(f , at("." + j.Keys[k] , j.Items![k] , shapes[f]));
                }
                return o;
            }
        }
        throw fail($"'{s.Name}'은(는) Json에서 읽을수 없습니다.");
    }

    static string describe(JsonValue j) => j.Kind switch {
        JsonValue.Kinds.Null => "null",
        JsonValue.Kinds.Bool => j.Bool ? "true" : "false",
        JsonValue.Kinds.Number => "숫자 " + j.Text,
        JsonValue.Kinds.String => "문자열",
        JsonValue.Kinds.Array => "배열",
        _ => "객체"
    };

    JyunoException mismatch(JsonValue j , TypeShape s) => fail($"Json의 {describe(j)}을(를) '{s.Name}'(으)로 바꿀수 없습니다.");

    /// <summary>-?(0|[1-9][0-9]*)</summary>
    static bool isInteger(string t)
    {
        int k = t.Length > 0 && t[0] == '-' ? 1 : 0;
        if (k >= t.Length)
            return false;
        if (t[k] == '0')
            return k + 1 == t.Length;
        for (; k < t.Length ; k++)
            if (t[k] is < '0' or > '9')
                return false;
        return true;
    }

    /// <summary>정수 모양의 원문 → 그 타입의 값 (범위를 벗어나거나 정수가 아니면 null)</summary>
    internal static object? Integer(string text , TypeShape s)
    {
        if (!isInteger(text) || text.Length > 21)
            return null;
        var v = BigInteger.Parse(text , CultureInfo.InvariantCulture);
        (BigInteger min, BigInteger max) = s.Kind switch {
            ShapeKind.SByte => (sbyte.MinValue, sbyte.MaxValue),
            ShapeKind.Byte => (byte.MinValue, byte.MaxValue),
            ShapeKind.Short => (short.MinValue, short.MaxValue),
            ShapeKind.UShort => (ushort.MinValue, ushort.MaxValue),
            ShapeKind.Int => (int.MinValue, int.MaxValue),
            ShapeKind.UInt => (uint.MinValue, uint.MaxValue),
            ShapeKind.Long => (long.MinValue, long.MaxValue),
            _ => ((BigInteger)ulong.MinValue, (BigInteger)ulong.MaxValue),
        };
        if (v < min || v > max)
            return null;
        return s.Kind switch {
            ShapeKind.SByte => (sbyte)v,
            ShapeKind.Byte => (byte)v,
            ShapeKind.Short => (short)v,
            ShapeKind.UShort => (ushort)v,
            ShapeKind.Int => (int)v,
            ShapeKind.UInt => (uint)v,
            ShapeKind.Long => (long)v,
            _ => (object)(ulong)v,
        };
    }

    internal static BigInteger Big(string text)
    {
        // 자릿수로 먼저 거름 (아주 긴 숫자를 바꾸지 않음)
        long max = Limits.MaxBigIntegerBits;
        int digits = text.Length - (text[0] == '-' ? 1 : 0);
        if (digits > max * 30103 / 100000 + 2)
            throw new JyunoLimitException(JyunoErrorCode.BigIntSize , $"bigint가 너무 큽니다. (최대 {max}비트)");
        return Limits.Bits(BigInteger.Parse(text , CultureInfo.InvariantCulture));
    }

    // Dictionary의 키 (Json 객체의 키는 문자열, 바꿀수 없으면 null)
    static object? Key(string key , TypeShape s) =>
        s.Kind switch {
            ShapeKind.String => key,
            ShapeKind.Char => key.Length == 1 ? key[0] : null,
            ShapeKind.Bool => key == "true" ? true : key == "false" ? false : null,
            ShapeKind.BigInt => isInteger(key) ? Big(key) : null,
            ShapeKind.Double => isNumber(key) ? double.Parse(key , NumberStyles.Float , CultureInfo.InvariantCulture) : null,
            ShapeKind.Float => isNumber(key) ? (float)double.Parse(key , NumberStyles.Float , CultureInfo.InvariantCulture) : null,
            ShapeKind.Nullable => Key(key , s.Element!),
            _ => s.Kind <= ShapeKind.ULong ? Integer(key , s) : null,
        };

    // Json 숫자 문법
    static bool isNumber(string t)
    {
        int k = 0, n = t.Length;
        if (k < n && t[k] == '-')
            k++;
        if (k < n && t[k] == '0')
            k++;
        else if (k < n && t[k] is >= '1' and <= '9')
            while (k < n && t[k] is >= '0' and <= '9')
                k++;
        else
            return false;
        if (k < n && t[k] == '.')
        {
            k++;
            if (!(k < n && t[k] is >= '0' and <= '9'))
                return false;
            while (k < n && t[k] is >= '0' and <= '9')
                k++;
        }
        if (k < n && t[k] is 'e' or 'E')
        {
            k++;
            if (k < n && t[k] is '+' or '-')
                k++;
            if (!(k < n && t[k] is >= '0' and <= '9'))
                return false;
            while (k < n && t[k] is >= '0' and <= '9')
                k++;
        }
        return k == n;
    }

    // object로 읽을 때: 정수 모양이고 long에 들어가면 long, 아니면 double, 배열은 List<object?>, 객체는 Dictionary<string, object?>
    static object? natural(JsonValue j)
    {
        switch (j.Kind)
        {
            case JsonValue.Kinds.Null: return null;
            case JsonValue.Kinds.Bool: return j.Bool;
            case JsonValue.Kinds.String: return j.Text;
            case JsonValue.Kinds.Number:
                return Integer(j.Text! , TypeShape.LongShape) ?? double.Parse(j.Text! , NumberStyles.Float , CultureInfo.InvariantCulture);
            case JsonValue.Kinds.Array:
            {
                var list = new List<object?>(j.Items!.Count);
                foreach (var x in j.Items)
                    list.Add(natural(x));
                return list;
            }
            default:
            {
                var dict = new Dictionary<string , object?>();
                for (int k = 0 ; k < j.Keys!.Count ; k++)
                    dict[j.Keys[k]] = natural(j.Items![k]);
                return dict;
            }
        }
    }
}

/// <summary>Json 문자열 읽고 쓰기</summary>
[JyunoNamespace("Jyuno.Json")]
public static class JsonLibrary
{
    /// <summary>Json 문자열 → JsonValue (형식이 틀리면 오류)</summary>
    public static JsonValue Parse(string text) => JsonParser.Parse(parsing(text));

    /// <summary>값 → 줄바꿈 없는 Json 문자열</summary>
    public static string Stringify<T>(T value) => JsonWriter.Write(value , 0);

    /// <summary>값 → 들여쓴 Json 문자열 (들여쓰기 0~10칸, 0이면 줄바꿈 없음)</summary>
    public static string Stringify<T>(T value , int indent) => JsonWriter.Write(value , indent);

    /// <summary>Json 문자열 → 받는 자리의 타입 (클래스는 생성자를 부르지 않고 이름이 같은 필드를 채움, 없는 필드는 처음 값)</summary>
    [Experimental("JYUNO002")]
    public static T Deserialize<T>(TypeShape shape , string text) => (T)JsonReader.Read(JsonParser.Parse(parsing(text)) , shape)!;

    // 메모리 한도: 읽은 값의 크기는 글자 하나에 8바이트로 어림
    static string parsing(string text)
    {
        if (text is not null)
            Memory.Charge(8L * text.Length + 32);
        return text!;
    }

    /// <summary>JsonValue → 받는 자리의 타입</summary>
    [Experimental("JYUNO002")]
    public static T Deserialize<T>(TypeShape shape , JsonValue json) => (T)JsonReader.Read(json ?? throw new NullReferenceException() , shape)!;
}

/// <summary>Json 값 읽기 (j["키"], j[0], j.Get "키", j.Int 등)</summary>
[JyunoNamespace("Jyuno.JsonValue")]
[JyunoType(typeof(JsonValue) , "JsonValue")]
[JyunoExtends(typeof(JsonValue))]
public static class JsonValueLibrary
{
    static JsonValue nn(JsonValue j) => j ?? throw new NullReferenceException();

    static JsonValue obj(JsonValue j) => nn(j).Kind == JsonValue.Kinds.Object ? j : throw new JyunoException(JyunoErrorCode.InvalidCast , "Json 값이 객체가 아닙니다.");

    /// <summary>종류: "null", "bool", "number", "string", "array", "object"</summary>
    [NoTrack] public static string Kind(JsonValue j) => nn(j).KindName;

    public static bool IsNull(JsonValue j) => nn(j).Kind == JsonValue.Kinds.Null;

    /// <summary>j["키"]: 객체의 값 (키가 없으면 오류)</summary>
    [Hidden, JyunoIndexer]
    public static JsonValue Item(JsonValue j , string key) =>
        obj(j).Index!.TryGetValue(key ?? throw CollectionErrors.NullKey() , out int at) ? j.Items![at] : throw CollectionErrors.NoKey(key);

    /// <summary>j[0]: 배열의 원소</summary>
    [Hidden, JyunoIndexer]
    public static JsonValue Item(JsonValue j , int index)
    {
        if (nn(j).Kind != JsonValue.Kinds.Array)
            throw new JyunoException(JyunoErrorCode.InvalidCast , "Json 값이 배열이 아닙니다.");
        if (index < 0 || index >= j.Items!.Count)
            throw new IndexOutOfRangeException();
        return j.Items[index];
    }

    /// <summary>객체의 값 (키가 없으면 null)</summary>
    public static JsonValue? Get(JsonValue j , string key) =>
        obj(j).Index!.TryGetValue(key ?? throw CollectionErrors.NullKey() , out int at) ? j.Items![at] : null;

    /// <summary>객체에 키가 있는지</summary>
    public static bool Has(JsonValue j , string key) => obj(j).Index!.ContainsKey(key ?? throw CollectionErrors.NullKey());

    /// <summary>배열의 원소 수나 객체의 키 수</summary>
    public static int Count(JsonValue j) => nn(j).Kind switch {
        JsonValue.Kinds.Array or JsonValue.Kinds.Object => j.Items!.Count,
        _ => throw new JyunoException(JyunoErrorCode.InvalidCast , "Json 값이 배열이나 객체가 아닙니다.")
    };

    /// <summary>객체의 키 (나온 순서)</summary>
    public static List<string> Keys(JsonValue j) => new(obj(j).Keys!);

    /// <summary>배열의 원소나 객체의 값 (for x in j)</summary>
    [JyunoForEach]
    public static List<JsonValue> Items(JsonValue j) => nn(j).Kind switch {
        JsonValue.Kinds.Array or JsonValue.Kinds.Object => new(j.Items!),
        _ => throw new JyunoException(JyunoErrorCode.InvalidCast , "Json 값이 배열이나 객체가 아닙니다.")
    };

    // 값 꺼내기 (j.Int 등): 종류가 다르거나 범위를 벗어나면 오류
    [NoTrack] public static string String(JsonValue j) => (string)JsonReader.Read(nn(j) , TypeShape.StringShape)!;
    public static bool Bool(JsonValue j) => (bool)JsonReader.Read(nn(j) , TypeShape.BoolShape)!;
    public static int Int(JsonValue j) => (int)JsonReader.Read(nn(j) , TypeShape.IntShape)!;
    public static long Long(JsonValue j) => (long)JsonReader.Read(nn(j) , TypeShape.LongShape)!;
    public static double Double(JsonValue j) => (double)JsonReader.Read(nn(j) , TypeShape.DoubleShape)!;
    public static BigInteger BigInt(JsonValue j) => (BigInteger)JsonReader.Read(nn(j) , TypeShape.BigIntShape)!;
}
