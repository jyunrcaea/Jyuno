using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Jyuno.Execution;
using Jyuno.Library;
using Jyuno.Semantics;
using Jyuno.Syntax;

namespace Jyuno.Aot;

/// <summary>
/// Native JS: 검사와 마무리가 끝난 트리를 JavaScript 코드로 바꿉니다. 만든 파일에는 런타임(jyuno-runtime.js)이 들어 있어서
/// 다른 파일 없이 Node.js나 브라우저에서 돕니다. 결과(출력, 오류, 줄 번호)는 Interpret, JIT와 같게 만듭니다.
/// Native JS에는 스레드와 decimal이 없습니다.
/// </summary>
sealed class JavaScriptGenerator
{
    readonly ScriptProgram program;
    readonly UnitInfo main;
    readonly JavaScriptOptions options;

    readonly List<UnitInfo> units = new();
    readonly Dictionary<UnitInfo , int> unitIndex = new();
    readonly Dictionary<FunctionInstance , string> functions = new();
    readonly Dictionary<VariableSymbol , string> names = new();
    readonly HashSet<VariableSymbol> globals = new();
    readonly Dictionary<string , string> hosts = new();
    readonly Dictionary<string , string> typeDescriptors = new();
    readonly List<string> prelude = new();
    // 타입 정보 (nullable, 크기를 붙인 값 타입): 전역 변수의 처음 값이 쓸수 있으므로 맨 앞에
    readonly List<string> typePrelude = new();
    // 클래스, 구조체, 인터페이스의 타입 정보 (이름)
    readonly Dictionary<TypeSymbol , string> classes = new();
    int counter;

    JavaScriptGenerator(ScriptProgram program , UnitInfo main , JavaScriptOptions options)
    {
        this.program = program;
        this.main = main;
        this.options = options;
    }

    public static string Generate(ScriptProgram program , UnitInfo main , JavaScriptOptions options) =>
        new JavaScriptGenerator(program , main , options).generate();

    string fresh(string prefix) => prefix + (counter++).ToString(CultureInfo.InvariantCulture);

    static string Safe(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' ? c : '_');
        return sb.ToString();
    }

    static JyunoException unsupported(string what) => new($"Native JS에서는 {what} 쓸수 없습니다.");

    static string runtimeSource()
    {
        using var stream = typeof(JavaScriptGenerator).Assembly.GetManifestResourceStream("Jyuno.Aot.jyuno-runtime.js")
            ?? throw new InvalidOperationException("Native JS 런타임을 찾을수 없습니다.");
        using var reader = new StreamReader(stream , Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // ================= 전체 =================

    string generate()
    {
        addUnit(main);
        foreach (var inst in program.Instances)
            program.EnsureFinalized(inst);
        foreach (var inst in program.Instances.ToList())
        {
            functions[inst] = fresh("f") + "_" + Safe(inst.Symbol.Name);
            addUnit(inst.Symbol.Unit);
        }
        foreach (var g in program.Globals)
        {
            globals.Add(g);
            names[g] = fresh("g") + "_" + Safe(g.Name);
        }

        foreach (var t in program.Types)
            classOf(t);

        var body = new Code();
        body.Indent = 2;
        for (int i = 0 ; i < units.Count ; i++)
            unitFunction(body , units[i] , i);
        // 제네릭 함수는 타입을 지움: 타입 인자만 다르고 만든 코드가 같은 인스턴스는 처음 것 하나를 같이 씀
        var erased = new Dictionary<(FunctionSymbol, string) , string>();
        foreach (var inst in program.Instances.ToList())
        {
            if (inst.TypeArgs is null)
            {
                functionBody(body , inst);
                continue;
            }
            int start = counter;
            var code = new Code { Indent = body.Indent };
            functionBody(code , inst);
            string text = code.ToString();
            var key = (inst.Symbol, erasedShape(text , start , counter , functions[inst]));
            if (erased.TryGetValue(key , out var first))
            {
                body.Line($"// {inst}");
                body.Line($"const {functions[inst]} = {first};");
            }
            else
            {
                erased[key] = functions[inst];
                body.Raw(text);
            }
        }

        var file = new Code();
        string name = options.GlobalName;
        file.Line("// Jyuno " + version() + "가 만든 코드입니다. (Native JS) 고치지 마세요.");
        file.Line($"var {name} = (function () {{");
        file.Line("'use strict';");
        file.Raw(runtimeSource());
        file.Line("const $c = $.c;");
        file.Line("const $files = [" + string.Join(", " , units.Select(u => fileName(u) is string f ? quote(f) : "null")) + "];");
        file.Line("function $program() {");
        file.Indent = 1;
        var globalLines = program.Globals.Select(g => $"let {names[g]} = {defaultValue(g.Type.Find().Clr)};").ToList();
        // 타입 정보는 전역 변수의 처음 값보다 먼저
        foreach (var line in typePrelude)
            file.Line(line);
        foreach (var line in globalLines)
            file.Line(line);
        foreach (var line in prelude)
            file.Line(line);
        file.Indent = 0;
        file.Raw(body.ToString());
        file.Line("    return u0;");
        file.Line("}");
        file.Line("return {");
        file.Line("    files: $files,");
        file.Line("    /** io: { write(text), readLine() → string|null, host: { '전체 이름': 함수 }, callDepthLimit, memoryLimit (바이트, 없으면 만들 때의 값) } */");
        var rt = program.Runtime;
        string limits = string.Join(", " , new long[] { rt.MaxStringLength , rt.MaxCollectionCount , rt.MaxBigIntegerBits , rt.MaxJsonDepth , Math.Max(0 , rt.MemoryLimit) }.Select(n => n.ToString(CultureInfo.InvariantCulture)));
        file.Line($"    run(io) {{ return $.run(io, $files, $program, {rt.CallDepthLimit.ToString(CultureInfo.InvariantCulture)}, [{limits}]); }},");
        file.Line("    show: $.show,");
        file.Line("};");
        file.Line("})();");
        file.Line($"if (typeof module !== 'undefined' && module.exports) module.exports = {name};");
        if (options.Node)
            file.Raw(nodeRunner(name));
        return file.ToString();
    }

    static string version() =>
        typeof(Runtime).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? typeof(Runtime).Assembly.GetName().Version?.ToString() ?? "";

    // Node.js로 이 파일을 바로 실행하면 표준 입출력으로 실행하고, 오류는 jyuno 명령어와 같은 모양으로 알림
    static string nodeRunner(string name) => $$"""
        if (typeof require !== 'undefined' && typeof module !== 'undefined' && require.main === module) {
            const fs = require('fs');
            const { StringDecoder } = require('string_decoder');
            let buffer = '';
            const flush = () => { if (buffer.length > 0) { fs.writeSync(1, buffer); buffer = ''; } };
            const chunk = Buffer.alloc(65536), decoder = new StringDecoder('utf8');
            let pending = '', eof = false;
            const readLine = () => {
                flush();
                while (true) {
                    const i = pending.indexOf('\n');
                    if (i >= 0) {
                        let line = pending.slice(0, i);
                        pending = pending.slice(i + 1);
                        return line.endsWith('\r') ? line.slice(0, -1) : line;
                    }
                    if (eof) {
                        if (pending.length === 0) return null;
                        const rest = pending;
                        pending = '';
                        return rest;
                    }
                    let n = 0;
                    try { n = fs.readSync(0, chunk, 0, chunk.length, null); }
                    catch (e) { if (e.code === 'EAGAIN') continue; if (e.code !== 'EOF') throw e; }
                    if (n === 0) eof = true; else pending += decoder.write(chunk.subarray(0, n));
                }
            };
            const r = {{name}}.run({ write: (text) => { buffer += text; if (buffer.length > 8192) flush(); }, readLine });
            flush();
            if (r.status === 'ok') {
                // 최상위 return의 값이 정수면 종료 코드 (jyuno 명령어와 같음)
                const v = r.value;
                if (['sbyte', 'byte', 'short', 'ushort', 'int', 'uint', 'long', 'ulong'].includes(r.type))
                    process.exitCode = typeof v === 'bigint' ? (v > 2147483647n ? 2147483647 : v < -2147483648n ? -2147483648 : Number(v)) : Math.max(-2147483648, Math.min(2147483647, v));
            }
            else {
                const where = (r.file ?? 'script') + (r.line > 0 ? ':' + r.line : '');
                const message = r.status === 'throw' ? '잡지 않은 throw: ' + {{name}}.show(r.value) : r.message;
                fs.writeSync(2, where + ': 오류: ' + message + '\n');
                process.exitCode = 1;
            }
        }

        """;

    string? fileName(UnitInfo unit)
    {
        if (unit.File is not string f)
            return null;
        if (main.File is not string m || f == m)
            return Path.GetFileName(f);
        string baseDir = Path.GetDirectoryName(Path.GetFullPath(m)) ?? "";
        string full = Path.GetFullPath(f);
#if NETSTANDARD2_1
        return full.StartsWith(baseDir , StringComparison.Ordinal) ? full.Substring(baseDir.Length).TrimStart('/' , '\\').Replace('\\' , '/') : Path.GetFileName(f);
#else
        return Path.GetRelativePath(baseDir , full).Replace('\\' , '/');
#endif
    }

    int addUnit(UnitInfo unit)
    {
        if (unitIndex.TryGetValue(unit , out int i))
            return i;
        i = units.Count;
        units.Add(unit);
        unitIndex[unit] = i;
        return i;
    }

    // ================= 본문 =================

    sealed class Body
    {
        public Body(int unit , bool hasResult) { Unit = unit; HasResult = hasResult; }
        public readonly int Unit;
        public readonly bool HasResult;
        public int Yield;
        public readonly Dictionary<BExpr , string> Subst = new(RefEq.Instance);
    }

    string newLocal(VariableSymbol v) => names[v] = fresh("l") + "_" + Safe(v.Name);

    void unitFunction(Code c , UnitInfo unit , int index)
    {
        var body = new Body(index , true);
        c.Line();
        c.Line($"// {fileName(unit) ?? "(코드)"}");
        c.Line($"function u{index}() {{");
        c.Indent++;
        c.Line("let $r = null;");
        foreach (var v in unit.TopLevel.Locals)
            if (!v.BlockScoped)
                c.Line($"let {newLocal(v)} = {defaultValue(v.Type.Find().Clr)};");
        c.Line("$ret: {");
        c.Indent++;
        if (unit.Block is not null)
            block(c , unit.Block , body);
        c.Indent--;
        c.Line("}");
        c.Line("return $r;");
        c.Indent--;
        c.Line("}");
    }

    // 프로그램 전체에서 쓰는 이름 (클래스, 타입 정보, 호스트 함수, 함수, 전역 변수): 본문 안에서 만들었어도 그대로 비교
    static readonly Regex freshName = new(@"(?<![A-Za-z0-9_$])(\$?[A-Za-z]+)([0-9]+)(?![0-9])" , RegexOptions.CultureInvariant);

    /// <summary>
    /// 함수 본문의 모양 (주석 빼고, 이 본문을 만드는 동안 새로 지은 지역 이름 [start, end)은 나온 순서대로 바꿈):
    /// 같으면 타입 인자만 다르고 실행하는 코드가 같음
    /// </summary>
    static string erasedShape(string text , int start , int end , string self)
    {
        // 반환값의 처음 값은 비교하지 않음 (값을 반환하는 함수는 모든 경로가 return하므로 보이지 않음)
        var lines = text.Split('\n').Where(l => !l.TrimStart().StartsWith("//" , StringComparison.Ordinal) && !l.TrimStart().StartsWith("let $r = " , StringComparison.Ordinal));
        string joined = string.Join("\n" , lines).Replace(self , "$self");
        var order = new Dictionary<string , int>();
        return freshName.Replace(joined , m => {
            string prefix = m.Groups[1].Value;
            if (prefix is "$C" or "$T" or "$S" or "$K" or "$h" or "f" or "g" || !int.TryParse(m.Groups[2].Value , NumberStyles.None , CultureInfo.InvariantCulture , out int n) || n < start || n >= end)
                return m.Value;
            if (!order.TryGetValue(m.Value , out int k))
                order[m.Value] = k = order.Count;
            return prefix + "#" + k.ToString(CultureInfo.InvariantCulture);
        });
    }

    void functionBody(Code c , FunctionInstance inst)
    {
        var ps = inst.Params.Select(newLocal);
        c.Line();
        c.Line($"// {inst}");
        c.Line($"function {functions[inst]}({string.Join(", " , ps)}) {{");
        c.Indent++;
        function(c , inst.Body , inst.Block , inst.ReturnType.Clr , unitIndex[inst.Symbol.Unit] , inst.Params);
        c.Indent--;
        c.Line("}");
    }

    /// <summary>함수와 람다의 본문: 호출 깊이 확인, 줄과 파일 되돌리기, return (JIT의 function과 같음)</summary>
    void function(Code c , BodyInfo info , BBlock block , Type ret , int unit , List<VariableSymbol> parameters)
    {
        bool hasValue = ret != typeof(void);
        var body = new Body(unit , hasValue);
        if (hasValue)
            c.Line($"let $r = {defaultValue(ret)};");
        c.Line("const $line = $c.line, $unit = $c.unit;");
        c.Line("$.enter();");
        c.Line("try {");
        c.Indent++;
        c.Line($"$c.unit = {unit};");
        foreach (var v in info.Locals)
            if (!v.BlockScoped && !parameters.Contains(v))
                c.Line($"let {newLocal(v)} = {defaultValue(v.Type.Find().Clr)};");
        c.Line("$ret: {");
        c.Indent++;
        this.block(c , block , body);
        c.Indent--;
        c.Line("}");
        c.Indent--;
        c.Line("} finally { $c.depth--; }");
        c.Line("$c.line = $line; $c.unit = $unit;");
        if (hasValue)
            c.Line("return $r;");
    }

    // ================= 문장 =================

    const string tick = "if ($c.checks) $.slowTick();";

    void block(Code c , BBlock b , Body body)
    {
        foreach (var s in b.Statements)
        {
            c.Line($"$c.line = {s.Line};");
            if (body.Yield > 0)
                c.Line(tick);
            stmt(c , s , body);
        }
    }

    void nested(Code c , BBlock b , Body body)
    {
        c.Line("{");
        c.Indent++;
        block(c , b , body);
        c.Indent--;
        c.Line("}");
    }

    void open(Code c , string head)
    {
        c.Line(head + " {");
        c.Indent++;
    }

    void close(Code c , string tail = "}")
    {
        c.Indent--;
        c.Line(tail);
    }

    void stmt(Code c , BStmt s , Body body)
    {
        switch (s)
        {
            case BBlock b:
                nested(c , b , body);
                break;
            case BExprStmt e:
                c.Line(expr(e.Expr , body) + ";");
                break;
            case BAssign a:
                assign(c , a , body);
                break;
            case BIf i:
                open(c , $"if ({expr(i.Condition , body)})");
                block(c , i.Then , body);
                if (i.Else is null)
                    close(c);
                else
                {
                    c.Indent--;
                    c.Line("} else {");
                    c.Indent++;
                    if (i.Else is BBlock eb)
                        block(c , eb , body);
                    else
                        stmt(c , i.Else , body);
                    close(c);
                }
                break;
            case BWhile w:
                open(c , "while (true)");
                c.Line($"$c.line = {w.Line};");
                c.Line($"if (!({expr(w.Condition , body)})) break;");
                c.Line(tick);
                nested(c , w.Body , body);
                close(c);
                break;
            case BRepeat r:
            {
                string n = fresh("$n"), i = fresh("$i");
                open(c , "");
                c.Line($"const {n} = {expr(r.Count , body)};");
                open(c , $"for (let {i} = 0; {i} < {n}; {i}++)");
                c.Line(tick);
                nested(c , r.Body , body);
                close(c);
                close(c);
                break;
            }
            case BFor f:
            {
                string source = fresh("$s"), i = fresh("$i");
                open(c , "");
                c.Line($"const {source} = {expr(f.Source , body)};");
                open(c , $"for (let {i} = 0; {i} < {source}.length; {i}++)");
                c.Line(tick);
                c.Line($"let {newLocal(f.Variable)} = {(f.CopyElement ? $"$.copy({source}[{i}])" : $"{source}[{i}]")};");
                nested(c , f.Body , body);
                close(c);
                close(c);
                break;
            }
            case BBreak:
                c.Line("break;");
                break;
            case BContinue:
                c.Line("continue;");
                break;
            case BReturn ret:
                if (ret.Value is not null && body.HasResult)
                    c.Line($"$r = {expr(ret.Value , body)};");
                c.Line("break $ret;");
                break;
            case BThrow th:
                if (th.Rethrow)
                    c.Line($"throw {expr(th.Value! , body)}.$src;");
                else
                    c.Line($"throw $.thrown({expr(th.Value! , body)});");
                break;
            case BTry t:
                tryStmt(c , t , body);
                break;
            case BTtl t:
            {
                string frame = fresh("$ttl"), ex = fresh("$e");
                open(c , "");
                c.Line($"const {frame} = $.pushTtl({expr(t.Seconds , body)});");
                open(c , $"if ({frame} !== null)");
                open(c , "try");
                block(c , t.Body , body);
                c.Indent--;
                c.Line($"}} catch ({ex}) {{ if (!$.isTtlOf({ex}, {frame})) throw {ex}; }} finally {{ $.popTtl({frame}); }}");
                close(c);
                close(c);
                break;
            }
            case BYield y:
                body.Yield++;
                nested(c , y.Body , body);
                body.Yield--;
                break;
            case BLock l:
                if (l.Target is not null)
                    c.Line($"if (({expr(l.Target , body)}) === null) throw $.err('lock의 대상이 null입니다.');");
                nested(c , l.Body , body);
                break;
            case BImport imp:
                if (imp.Unit is null)
                    throw unsupported("경로를 실행 중에 정하는 import를");
                c.Line($"$.importUnit({addUnit(imp.Unit)}, u{addUnit(imp.Unit)});");
                break;
            default:
                throw new InvalidOperationException("알수 없는 문장: " + s.GetType().Name);
        }
    }

    void tryStmt(Code c , BTry t , Body body)
    {
        open(c , "try");
        block(c , t.Body , body);
        c.Indent--;
        if (t.Catch is not null)
        {
            string ex = fresh("$e");
            c.Line($"}} catch ({ex}) {{");
            c.Indent++;
            c.Line($"let {newLocal(t.CatchVariable!)} = $.catchValue({ex});");
            c.Line($"$c.unit = {body.Unit};");
            nested(c , t.Catch , body);
            c.Indent--;
        }
        if (t.Finally is not null)
        {
            c.Line("} finally {");
            c.Indent++;
            c.Line($"$c.unit = {body.Unit};");
            nested(c , t.Finally , body);
            c.Indent--;
        }
        c.Line("}");
    }

    void assign(Code c , BAssign a , Body body)
    {
        switch (a.Target)
        {
            case BVar v:
                c.Line($"{variable(v.Symbol)} = {expr(a.Value , body)};");
                break;
            case BProperty:
                throw unsupported("호스트가 넣은 값(속성)을");
            case BIndex ix:
            {
                string target = fresh("$t"), index = fresh("$x");
                open(c , "");
                c.Line($"const {target} = {expr(ix.Target , body)};");
                c.Line($"const {index} = {expr(ix.Index , body)};");
                if (a.Compound)
                {
                    body.Subst[ix.Target] = target;
                    body.Subst[ix.Index] = index;
                }
                string value = expr(a.Value , body);
                body.Subst.Remove(ix.Target);
                body.Subst.Remove(ix.Index);
                c.Line($"$.set({target}, {index}, {value});");
                close(c);
                break;
            }
            case BField fl:
            {
                string target = fresh("$t");
                open(c , "");
                c.Line($"const {target} = {expr(fl.Target , body)};");
                if (a.Compound)
                    body.Subst[fl.Target] = target;
                string value = expr(a.Value , body);
                body.Subst.Remove(fl.Target);
                c.Line($"$.fset({target}, {fl.Field.Index}, {value});");
                close(c);
                break;
            }
            default:
                throw new InvalidOperationException("대입할수 없는 대상");
        }
    }

    /// <summary>타입 정보를 담은 상수 (부모와 인터페이스 다음에 만듦, 메서드 표는 함수 선언이라 앞에서 써도 됨)</summary>
    string classOf(TypeSymbol t)
    {
        if (classes.TryGetValue(t , out var name))
            return name;
        string baseName = t.Base is null ? "null" : classOf(t.Base);
        var itfs = t.AllInterfaces.OrderBy(i => i.Index).Select(classOf).ToList();
        name = fresh("$C") + "_" + Safe(t.Name);
        classes[t] = name;
        var defaults = new List<string>();
        var floats = new List<string>();
        foreach (var f in t.Fields)
        {
            var ft = Unifier.Resolve(f.Type);
            // 구조체 필드의 처음 값은 필드가 모두 처음 값인 구조체
            defaults.Add(ft is UserType { Symbol.IsStruct: true } st ? $"() => {classOf(st.Symbol)}.make()" : $"() => {defaultValue(ft.Clr)}");
            floats.Add((Nullable.GetUnderlyingType(ft.Clr) ?? ft.Clr) == typeof(float) ? "1" : "0");
        }
        int kind = t.IsStruct ? 1 : t.IsInterface ? 2 : 0;
        prelude.Add($"const {name} = new $.JClass({quote(t.FullName)}, {kind}, {baseName}, "
            + $"[{string.Join(", " , t.Fields.Select(f => quote(f.Name)))}], [{string.Join(", " , defaults)}], [{string.Join(", " , floats)}], [{string.Join(", " , itfs)}]);");
        if (!t.IsInterface)
        {
            var table = new List<string>();
            for (int slot = 0 ; slot < t.Slots.Count ; slot++)
                table.Add(functions.TryGetValue(program.Implementation(t , slot) , out var fn) ? fn : "null");
            prelude.Add($"{name}.table = [{string.Join(", " , table)}];");
            foreach (var (itf, map) in t.InterfaceSlots.OrderBy(p => p.Key.Index))
                prelude.Add($"{name}.islots.set({classOf(itf)}, [{string.Join(", " , map)}]);");
        }
        return name;
    }

    readonly Dictionary<string , string> shapes = new();
    readonly HashSet<TypeSymbol> classShapes = new();

    /// <summary>타입의 모양 상수 (Json.Deserialize가 받음, 원소의 모양이 먼저)</summary>
    string shape(JType of)
    {
        var t = of.Find();
        string key = t.Show();
        if (shapes.TryGetValue(key , out var name))
            return name;
        string kind;
        string element = "null", keyShape = "null", cls = "null";
        switch (t)
        {
            case NullableType n: kind = "nullable"; element = shape(n.Inner); break;
            case PrimType p when p.Kind != Prim.Void:
                check(t.Clr);
                kind = p.Kind == Prim.BigInt ? "bigint" : p.Kind.ToString().ToLowerInvariant();
                break;
            case ListType l: kind = "list"; element = shape(l.Element); break;
            case ArrayType a: kind = "array"; element = shape(a.Element); break;
            case ClrType c when c.Definition == typeof(Dictionary<,>):
                kind = "dict";
                element = shape(c.Args[1]);
                keyShape = shape(c.Args[0]);
                break;
            case ClrType c when c.Definition == typeof(HashSet<>): kind = "set"; element = shape(c.Args[0]); break;
            case ClrType c when c.Definition == typeof(Library.JsonValue): kind = "json"; break;
            case ClrType c when c.Definition == typeof(DateTime): kind = "datetime"; break;
            case ClrType c when c.Definition == typeof(TimeSpan): kind = "timespan"; break;
            case UserType u: kind = "class"; cls = classOf(u.Symbol); break;
            default: kind = "unsupported"; break;
        }
        name = fresh("$S");
        shapes[key] = name;
        prelude.Add($"const {name} = $.S({quote(kind)}, {quote(key)}, {element}, {keyShape}, {cls}, {(kind == "unsupported" ? "null" : descriptor(t.Clr))});");
        if (t is UserType ut && classShapes.Add(ut.Symbol))
        {
            var parts = ut.Symbol.Fields.Select(f => shape(Unifier.Resolve(f.Type))).ToList();
            prelude.Add($"{cls}.shapes = () => [{string.Join(", " , parts)}];");
        }
        return name;
    }

    string variable(VariableSymbol v) =>
        names.TryGetValue(v , out var n) ? n : throw new InvalidOperationException($"변수 '{v.Name}'의 자리가 없습니다.");

    // ================= 타입 =================

    enum K { I8, U8, I16, U16, I32, U32, I64, U64, F32, F64, Char, Bool, String, Decimal, Object, Ref, Big }

    static K kind(Type t)
    {
        if (t == typeof(sbyte)) return K.I8;
        if (t == typeof(byte)) return K.U8;
        if (t == typeof(short)) return K.I16;
        if (t == typeof(ushort)) return K.U16;
        if (t == typeof(int)) return K.I32;
        if (t == typeof(uint)) return K.U32;
        if (t == typeof(long)) return K.I64;
        if (t == typeof(ulong)) return K.U64;
        if (t == typeof(float)) return K.F32;
        if (t == typeof(double)) return K.F64;
        if (t == typeof(char)) return K.Char;
        if (t == typeof(bool)) return K.Bool;
        if (t == typeof(string)) return K.String;
        if (t == typeof(decimal)) return K.Decimal;
        if (t == typeof(object)) return K.Object;
        if (t == typeof(System.Numerics.BigInteger)) return K.Big;
        return K.Ref;
    }

    static bool isSmallInt(K k) => k is K.I8 or K.U8 or K.I16 or K.U16 or K.I32 or K.U32;
    static bool isInt(K k) => isSmallInt(k) || k is K.I64 or K.U64;
    static bool isReal(K k) => k is K.F32 or K.F64;

    static void check(Type t)
    {
        var inner = Nullable.GetUnderlyingType(t) ?? t;
        if (inner == typeof(decimal))
            throw unsupported("decimal을");
        if (inner == typeof(JyunoThread))
            throw unsupported("스레드를");
    }

    /// <summary>값 없이 선언한 변수의 처음 값 (Values.Default와 같음)</summary>
    string defaultValue(Type t)
    {
        check(t);
        if (Nullable.GetUnderlyingType(t) is not null)
            return "null";
        if (t.IsArray || t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            return elementIsFloat(t) ? "$.floats([])" : "[]";
        // 빈 것을 만드는 라이브러리 타입 (Dictionary 등): 그 라이브러리의 New
        if (Values.CreatesDefault(t))
        {
            var lib = t.IsGenericType ? t.GetGenericTypeDefinition() : t;
            string name = defaultLibraries.TryGetValue(lib , out var n) ? n : throw unsupported($"{t.Name} 타입을");
            var args = t.IsGenericType ? t.GetGenericArguments().Select(descriptor) : Enumerable.Empty<string>();
            return $"$.L.{name}.New_0({string.Join(", " , args)})";
        }
        if (t == typeof(DateTime))
            return "$.T.date.def";
        if (t == typeof(TimeSpan))
            return "$.T.span.def";
        return kind(t) switch {
            K.Bool => "false",
            K.Char => "'\\0'",
            K.String => "''",
            K.Object or K.Ref => "null",
            K.Big => "0n",
            _ => "0"
        };
    }

    static readonly Dictionary<Type , string> defaultLibraries = new() {
        [typeof(Dictionary<,>)] = nameof(DictionaryLibrary), [typeof(HashSet<>)] = nameof(HashSetLibrary),
        [typeof(Queue<>)] = nameof(QueueLibrary), [typeof(Stack<>)] = nameof(StackLibrary),
        [typeof(Library.PriorityQueue<,>)] = nameof(PriorityQueueLibrary), [typeof(System.Text.StringBuilder)] = "StringBuilderLibrary", [typeof(System.Diagnostics.Stopwatch)] = nameof(StopwatchLibrary),
    };

    static bool elementIsFloat(Type t)
    {
        var e = t.IsArray ? t.GetElementType() : t.IsGenericType ? t.GetGenericArguments()[0] : null;
        return e is not null && (Nullable.GetUnderlyingType(e) ?? e) == typeof(float);
    }

    /// <summary>제네릭 라이브러리 함수에 넘기는 타입 (비교, 기본값, 숫자 연산)</summary>
    string descriptor(Type t)
    {
        check(t);
        if (Nullable.GetUnderlyingType(t) is Type inner)
        {
            string key = "nullable:" + inner.FullName;
            if (!typeDescriptors.TryGetValue(key , out var name))
            {
                name = fresh("$T");
                typeDescriptors[key] = name;
                typePrelude.Add($"const {name} = $.T.nullable({descriptor(inner)});");
            }
            return name;
        }
        if (t == typeof(ScriptObject))
            return "$.T.user";
        if (t == typeof(DateTime))
            return "$.T.date";
        if (t == typeof(TimeSpan))
            return "$.T.span";
        string k = kind(t) switch {
            K.I8 => "i8", K.U8 => "u8", K.I16 => "i16", K.U16 => "u16", K.I32 => "i32", K.U32 => "u32",
            K.I64 => "i64", K.U64 => "u64", K.F32 => "f32", K.F64 => "f64", K.Char => "char", K.Bool => "bool",
            K.String => "string", K.Object => "obj", K.Big => "big",
            _ => t.IsValueType ? "val" : "ref"
        };
        // 튜플 같은 값 타입: 메모리 한도가 쓰는 원소 크기를 붙임
        if (k == "val" && Memory.ElementSize(t) is long bytes && bytes != 8)
        {
            string key = "sized:" + t.FullName;
            if (!typeDescriptors.TryGetValue(key , out var name))
            {
                name = fresh("$T");
                typeDescriptors[key] = name;
                typePrelude.Add($"const {name} = $.T.sized($.T.val, {bytes});");
            }
            return name;
        }
        return "$.T." + k;
    }

    // ================= 식 =================

    string expr(BExpr e , Body body)
    {
        if (body.Subst.Count > 0 && body.Subst.TryGetValue(e , out var sub))
            return sub;
        switch (e)
        {
            case BLiteral lit:
                return literal(lit.Value , lit.Clr);
            case BDefault:
                return defaultValue(e.Clr);
            case BShape sh:
                return shape(sh.Of);
            case BVar v:
                if (v.Symbol.Const && v.Symbol.ConstReady)
                    return literal(v.Symbol.ConstValue , v.Clr);
                return variable(v.Symbol);
            case BProperty p:
                if (p.Symbol.IsConstant)
                    return literal(p.Symbol.Constant , p.Clr);
                throw unsupported("호스트가 넣은 값(속성)을");
            case BUnary u:
                return unary(u , body);
            case BBinary b:
                return binary(b , body);
            case BConditional cd:
                return $"({expr(cd.Condition , body)} ? {expr(cd.WhenTrue , body)} : {expr(cd.WhenFalse , body)})";
            case BConstList cl:
                return constantList(cl);
            case BThrowValue th:
                return $"(() => {{ throw $.thrown({expr(th.Value , body)}); }})()";
            case BLet l:
                return $"({variable(l.Symbol)} = {expr(l.Value , body)}, {expr(l.Body , body)})";
            case BConvert cv:
                return convert(cv , body);
            case BCall call:
                return this.call(call , body);
            case BFuncValue fv:
                return functionValue(fv);
            case BLambda l:
                return lambda(l , body);
            case BMember m:
                return member(m , body);
            case BIndex ix:
                return ix.Target.Clr == typeof(string)
                    ? $"$.ch({expr(ix.Target , body)}, {expr(ix.Index , body)})"
                    : $"$.at({expr(ix.Target , body)}, {expr(ix.Index , body)})";
            case BList list:
            {
                check(list.Clr);
                string items = "[" + string.Join(", " , list.Items.Select(i => expr(i , body))) + "]";
                return elementIsFloat(list.Clr) ? $"$.floats({items})" : items;
            }
            case BNew n:
            {
                string create = $"{classOf(n.Class)}.make()";
                if (n.Ctor is null)
                    return create;
                // 객체를 만든 뒤 생성자의 인자를 계산 (Interpret, JIT와 같은 순서)
                string o = fresh("$o");
                var list = new List<string> { o };
                list.AddRange(n.Args.Select(a => expr(a , body)));
                return $"(({o}) => ({functions[n.Ctor]}({string.Join(", " , list)}), {o}))({create})";
            }
            case BField fl:
                return fl.NullConditional
                    ? $"(({expr(fl.Target , body)})?.f[{fl.Field.Index}] ?? null)"
                    : $"({expr(fl.Target , body)}).f[{fl.Field.Index}]";
            case BCopy cp:
                return $"$.copy({expr(cp.Operand , body)})";
            case BTrack tr:
                return $"$.track({expr(tr.Operand , body)}, {tr.Shape}, {tr.Unit})";
            case BSlice sl:
                return $"$.slice({expr(sl.Operand , body)}, {classOf(sl.Target)})";
            case BAs a:
                return $"$.as({expr(a.Operand , body)}, {classOf(a.Target)})";
            default:
                throw new InvalidOperationException("알수 없는 식: " + e.GetType().Name);
        }
    }

    readonly Dictionary<(ConstantList, Type) , string> constantLists = new();

    /// <summary>constexpr 컬렉션을 복사하지 않고 읽는 곳에서 같이 쓰는 배열</summary>
    string constantList(BConstList cl)
    {
        string build(ConstantList list , Type clr)
        {
            check(clr);
            var element = clr.IsArray ? clr.GetElementType()! : clr.GetGenericArguments()[0];
            string items = "[" + string.Join(", " , list.Items.Select(i => i is BConstList inner ? build(inner.Value , element) : literal(((BLiteral)i).Value , element))) + "]";
            return elementIsFloat(clr) ? $"$.floats({items})" : items;
        }
        if (constantLists.TryGetValue((cl.Value, cl.Clr) , out var name))
            return name;
        constantLists[(cl.Value, cl.Clr)] = name = fresh("$K");
        prelude.Add($"const {name} = {build(cl.Value , cl.Clr)};");
        return name;
    }

    // null 가능 값의 연산: 하나라도 null이면 null
    static string lift1(string x , Func<string , string> op) => $"((v) => v === null ? null : {op("v")})({x})";
    static string lift2(string l , string r , Func<string , string , string> op , string whenNull = "null") =>
        $"((a, b) => a === null || b === null ? {whenNull} : {op("a" , "b")})({l}, {r})";

    string unary(BUnary u , Body body)
    {
        string x = expr(u.Operand , body);
        var t = Nullable.GetUnderlyingType(u.Clr) ?? u.Clr;
        bool lifted = Nullable.GetUnderlyingType(u.Clr) is not null;
        K k = kind(t);
        check(t);
        Func<string , string> op = u.Op switch {
            UnaryOp.Not => v => $"(!{v})",
            UnaryOp.Plus => v => v,
            UnaryOp.Negate => k switch {
                K.I32 => v => $"((-{v}) | 0)",
                K.I64 => v => $"$.i64.neg({v})",
                K.U32 => v => $"((-{v}) >>> 0)",
                K.U64 => v => $"$.u64.sub(0, {v})",
                _ => v => $"(-{v})"
            },
            _ => k switch {
                K.U32 => v => $"(~{v} >>> 0)",
                K.I64 => v => $"$.i64.not({v})",
                K.U64 => v => $"$.u64.not({v})",
                _ => v => $"(~{v})"
            }
        };
        return lifted ? lift1(x , op) : op(x);
    }

    string binary(BBinary b , Body body)
    {
        string l = expr(b.Left , body);
        string r = expr(b.Right , body);
        switch (b.Op)
        {
            case BinaryOp.AndAlso: return $"({l} && {r})";
            case BinaryOp.OrElse: return $"({l} || {r})";
            case BinaryOp.Coalesce: return $"({l} ?? {r})";
            case BinaryOp.Add when b.Concat:
                return b.OpType == typeof(string) ? $"$.concatStrings({l}, {r})" : $"$.concat({l}, {r})";
        }
        var opType = Nullable.GetUnderlyingType(b.OpType) ?? b.OpType;
        bool lifted = b.Lifted || Nullable.GetUnderlyingType(b.OpType) is not null;
        check(opType);
        K k = kind(opType);
        switch (b.Op)
        {
            case BinaryOp.Eq:
            case BinaryOp.Ne:
            {
                string eq = k == K.Object ? $"$.objectEquals({l}, {r})" : $"({l} === {r})";
                return b.Op == BinaryOp.Eq ? eq : $"(!{eq})";
            }
            case BinaryOp.Lt:
            case BinaryOp.Gt:
            case BinaryOp.Le:
            case BinaryOp.Ge:
            {
                string op = b.Op switch { BinaryOp.Lt => "<" , BinaryOp.Gt => ">" , BinaryOp.Le => "<=" , _ => ">=" };
                return lifted ? lift2(l , r , (x , y) => $"{x} {op} {y}" , "false") : $"({l} {op} {r})";
            }
        }
        Func<string , string , string> f = arithmetic(b.Op , k);
        return lifted ? lift2(l , r , f) : f(l , r);
    }

    static Func<string , string , string> arithmetic(BinaryOp op , K k)
    {
        string name = op switch {
            BinaryOp.Add => "add", BinaryOp.Sub => "sub", BinaryOp.Mul => "mul", BinaryOp.Div => "div", BinaryOp.Rem => "rem",
            BinaryOp.And => "and", BinaryOp.Or => "or", BinaryOp.Xor => "xor", BinaryOp.Shl => "shl", BinaryOp.Shr => "shr",
            _ => throw new InvalidOperationException("알수 없는 연산자: " + op)
        };
        string sym = op switch {
            BinaryOp.Add => "+", BinaryOp.Sub => "-", BinaryOp.Mul => "*", BinaryOp.Div => "/", BinaryOp.Rem => "%",
            BinaryOp.And => "&", BinaryOp.Or => "|", BinaryOp.Xor => "^", BinaryOp.Shl => "<<", _ => ">>"
        };
        switch (k)
        {
            case K.Big:
                return op is BinaryOp.Mul or BinaryOp.Div or BinaryOp.Rem or BinaryOp.Shl or BinaryOp.Shr
                    ? (a , b) => $"$.bi.{name}({a}, {b})"
                    : (a , b) => $"({a} {sym} {b})";
            case K.I64:
                return (a , b) => $"$.i64.{name}({a}, {b})";
            case K.U64:
                return (a , b) => $"$.u64.{name}({a}, {b})";
            case K.F64:
                return (a , b) => $"({a} {sym} {b})";
            case K.F32:
                return (a , b) => $"Math.fround({a} {sym} {b})";
            case K.Bool:
                return (a , b) => $"(!!({a} {sym} {b}))";
            case K.U32:
                return op switch {
                    BinaryOp.Mul => (a , b) => $"(Math.imul({a}, {b}) >>> 0)",
                    BinaryOp.Div or BinaryOp.Rem => (a , b) => $"$.u32.{name}({a}, {b})",
                    BinaryOp.Shr => (a , b) => $"({a} >>> {b})",
                    _ => (a , b) => $"(({a} {sym} {b}) >>> 0)"
                };
            default:
                // int (그보다 작은 정수는 검사기가 int로 바꿔 둠)
                return op switch {
                    BinaryOp.Mul => (a , b) => $"Math.imul({a}, {b})",
                    BinaryOp.Div or BinaryOp.Rem => (a , b) => $"$.i32.{name}({a}, {b})",
                    BinaryOp.Add or BinaryOp.Sub => (a , b) => $"(({a} {sym} {b}) | 0)",
                    _ => (a , b) => $"({a} {sym} {b})"
                };
        }
    }

    string convert(BConvert cv , Body body)
    {
        string x = expr(cv.Operand , body);
        var s = cv.Operand.Clr;
        var t = cv.Clr;
        if (s == t)
            return x;
        check(s);
        check(t);
        switch (cv.Kind)
        {
            case ConvKind.Identity:
            case ConvKind.Wrap:
                return x;
            case ConvKind.Reference:
                return s == typeof(object) ? castFromObject(x , t) : x;
            case ConvKind.Unwrap:
                return $"$.unwrap({x})";
            case ConvKind.Box:
                return box(x , s);
            case ConvKind.Unbox:
            {
                var inner = Nullable.GetUnderlyingType(t);
                return inner is null ? $"$.unbox({x}, {descriptor(t)})" : $"$.unboxn({x}, {descriptor(inner)})";
            }
            case ConvKind.ToInt32Checked:
                return kind(s) is K.I64 or K.U64 or K.U32 ? $"$.toIndex({x})" : numeric(x , kind(s) , K.I32);
            case ConvKind.LiftedNumeric:
            {
                var si = Nullable.GetUnderlyingType(s) ?? s;
                var ti = Nullable.GetUnderlyingType(t) ?? t;
                return Nullable.GetUnderlyingType(s) is null ? numeric(x , kind(si) , kind(ti)) : lift1(x , v => numeric(v , kind(si) , kind(ti)));
            }
            default:
            {
                var si = Nullable.GetUnderlyingType(s);
                var ti = Nullable.GetUnderlyingType(t);
                if (si is not null || ti is not null)
                {
                    var a = si ?? s;
                    var b = ti ?? t;
                    if (si is null)
                        return numeric(x , kind(a) , kind(b));
                    return lift1(x , v => numeric(v , kind(a) , kind(b)));
                }
                if (!s.IsValueType || !t.IsValueType)
                    return x;
                return numeric(x , kind(s) , kind(t));
            }
        }
    }

    /// <summary>값 타입을 object로: 숫자와 문자는 타입을 기억하는 상자에 담음 (bool은 그대로)</summary>
    string box(string x , Type s)
    {
        var inner = Nullable.GetUnderlyingType(s);
        var t = inner ?? s;
        if (!t.IsValueType || t == typeof(bool))
            return x;
        return inner is null ? $"$.box({x}, {descriptor(t)})" : $"$.boxn({x}, {descriptor(t)})";
    }

    static string castFromObject(string x , Type t)
    {
        if (t == typeof(string))
            return $"$.cast({x}, 'string')";
        if (t.IsArray || t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            return $"$.cast({x}, 'list')";
        if (typeof(Delegate).IsAssignableFrom(t))
            return $"$.cast({x}, 'function')";
        if (t == typeof(JyunoError))
            return $"$.cast({x}, 'error')";
        return x;
    }

    static string descriptorName(K k) => "$.T." + k switch {
        K.I8 => "i8", K.U8 => "u8", K.I16 => "i16", K.U16 => "u16", K.I32 => "i32", K.U32 => "u32",
        K.I64 => "i64", K.U64 => "u64", _ => throw new InvalidOperationException("bigint를 " + k + "(으)로 바꿀수 없습니다.")
    };

    /// <summary>숫자 변환 (unchecked, 실수 → 정수는 범위에 맞춤)</summary>
    static string numeric(string x , K s , K t)
    {
        if (s == t)
            return x;
        // bigint ↔ 숫자 (bigint → 정수는 범위를 넘으면 오류)
        if (s == K.Big)
            return t switch {
                K.F64 => $"Number({x})",
                K.F32 => $"Math.fround(Number({x}))",
                _ => $"$.bi.to({x}, {descriptorName(t)})"
            };
        if (t == K.Big)
            return isReal(s) ? $"$.bi.fromReal({x})" : $"BigInt({x})";
        if (s == K.Char)
            return numeric($"$.cv.code({x})" , K.U16 , t);
        if (isReal(s))
        {
            return t switch {
                K.F64 => x,
                K.F32 => $"Math.fround({x})",
                K.I32 => $"$.cv.d2i32({x})",
                K.U32 => $"$.cv.d2u32({x})",
                K.I16 => $"$.cv.d2i16({x})",
                K.U16 => $"$.cv.d2u16({x})",
                K.I8 => $"$.cv.d2i8({x})",
                K.U8 => $"$.cv.d2u8({x})",
                K.I64 => $"$.cv.d2i64({x})",
                K.U64 => $"$.cv.d2u64({x})",
                K.Char => $"$.cv.d2char({x})",
                _ => x
            };
        }
        if (!isInt(s))
            return x;
        switch (t)
        {
            case K.F64:
                return s is K.I64 or K.U64 ? $"$.cv.real({x})" : x;
            case K.F32:
                return $"Math.fround({(s is K.I64 or K.U64 ? $"$.cv.real({x})" : x)})";
            case K.Char:
                return $"$.cv.char({x})";
            case K.I64:
                return s == K.U64 ? $"$.cv.i64({x})" : x;
            case K.U64:
                return s is K.U8 or K.U16 or K.U32 ? x : $"$.cv.u64({x})";
            case K.I32:
                if (s is K.I8 or K.U8 or K.I16 or K.U16)
                    return x;
                return s == K.U32 ? $"({x} | 0)" : $"$.cv.i32({x})";
            case K.U32:
                if (s is K.U8 or K.U16)
                    return x;
                return s is K.I64 or K.U64 ? $"$.cv.u32({x})" : $"({x} >>> 0)";
            case K.I16: return $"$.cv.i16({x})";
            case K.U16: return $"$.cv.u16({x})";
            case K.I8: return $"$.cv.i8({x})";
            case K.U8: return $"$.cv.u8({x})";
            default:
                return x;
        }
    }

    // ---------- 호출 ----------

    static string libraryName(MethodInfo m , LibraryOverload o)
    {
        int count = m.GetParameters().Length - (o.NeedsContext ? 1 : 0);
        return $"$.L.{m.DeclaringType!.Name}.{m.Name}_{count}";
    }

    string typeArgs(MethodInfo m) =>
        m.IsGenericMethod ? string.Concat(m.GetGenericArguments().Select(t => descriptor(t) + ", ")) : "";

    static bool standard(MethodInfo m) => m.DeclaringType?.Namespace == "Jyuno.Library" && m.DeclaringType.Assembly == typeof(Runtime).Assembly;

    string hostFunction(LibraryFunctionSymbol f)
    {
        string full = f.FullName.TrimStart('.');
        if (!hosts.TryGetValue(full , out var name))
        {
            name = fresh("$h");
            hosts[full] = name;
            prelude.Add($"const {name} = $.host({quote(full)});");
        }
        return name;
    }

    string call(BCall c , Body body)
    {
        switch (c.Kind)
        {
            case CallKind.Script:
                return $"{functions[c.Function!]}({string.Join(", " , c.Args.Select((a , i) => i == 0 && c.NullCheck ? $"$.nn({expr(a , body)})" : expr(a , body)))})";
            case CallKind.Virtual:
            case CallKind.Interface:
            {
                // 받는 객체 → null 확인 → 실제 타입의 메서드 → 인자
                string o = fresh("$o");
                var list = new List<string> { o };
                list.AddRange(c.Args.Skip(1).Select(a => expr(a , body)));
                string method = c.Kind == CallKind.Virtual ? $"{o}.$c.table[{c.Slot}]" : $"{o}.$c.im({classOf(c.Interface!)}, {c.Slot})";
                return $"(({o}) => {method}({string.Join(", " , list)}))($.nn({expr(c.Args[0] , body)}))";
            }
            case CallKind.Library:
            {
                var o = c.Overload!;
                var m = c.Method!;
                var args = c.Args.Select(a => expr(a , body)).ToList();
                if (o.Variadic)
                    return $"{hostFunction(c.Library!)}([{string.Join(", " , args)}])";
                if (o.Host || o.Target is not null || !standard(m))
                    return $"{hostFunction(c.Library!)}({string.Join(", " , args)})";
                if (m.DeclaringType == typeof(ThreadLibrary) || m.DeclaringType == typeof(ThreadingLibrary))
                    throw unsupported("스레드를");
                check(m.ReturnType);
                return $"{libraryName(m , o)}({typeArgs(m)}{string.Join(", " , args)})";
            }
            default:
                return $"({expr(c.Target! , body)})({string.Join(", " , c.Args.Select(a => expr(a , body)))})";
        }
    }

    string functionValue(BFuncValue fv)
    {
        if (fv.Function is not null)
            return functions[fv.Function];
        var o = fv.Overload!;
        var m = fv.Method!;
        if (o.Host || o.Target is not null || !standard(m))
            return hostFunction(fv.Library!);
        if (m.DeclaringType == typeof(ThreadLibrary) || m.DeclaringType == typeof(ThreadingLibrary))
            throw unsupported("스레드를");
        int count = m.GetParameters().Length - (o.NeedsContext ? 1 : 0);
        var ps = Enumerable.Range(0 , count).Select(_ => fresh("$p")).ToList();
        string list = string.Join(", " , ps);
        return $"(({list}) => {libraryName(m , o)}({typeArgs(m)}{list}))";
    }

    string lambda(BLambda l , Body outer)
    {
        var ret = l.Return.Find().Clr;
        var ps = l.Params.Select(newLocal).ToList();
        var c = new Code();
        c.Line($"(({string.Join(", " , ps)}) => {{");
        c.Indent++;
        function(c , l.Body , l.Block , ret , unitIndex[l.Body.Unit] , l.Params);
        c.Indent--;
        c.Line("})");
        return c.ToString().TrimEnd();
    }

    string member(BMember m , Body body)
    {
        string target = expr(m.Target , body);
        if (m.Property is null)
            return $"$.unwrap({target})";
        var tt = Nullable.GetUnderlyingType(m.Target.Clr) ?? m.Target.Clr;
        string name = m.Property.Name;
        string access;
        if ((name == "Length" && (tt == typeof(string) || tt.IsArray)) || (name == "Count" && tt.IsGenericType && tt.GetGenericTypeDefinition() == typeof(List<>)))
            access = "length";
        else if (tt == typeof(JyunoThread))
            throw unsupported("스레드를");
        else if (name == "HasValue" && Nullable.GetUnderlyingType(m.Target.Clr) is not null)
            return m.NullConditional ? $"({target} !== null)" : $"({target} !== null)";
        else
            access = name;
        if (m.NullConditional)
            return $"(({target})?.{access} ?? null)";
        return $"({target}).{access}";
    }

    // ================= 값 =================

    string literal(object? value , Type t)
    {
        check(t);
        string text = value switch {
            null => "null",
            bool b => b ? "true" : "false",
            string s => quote(s),
            char ch => quote(ch.ToString()),
            sbyte or byte or short or ushort or int or uint => Convert.ToInt64(value , CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            long v => Math.Abs((double)v) <= 9007199254740991 && v != long.MinValue ? v.ToString(CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture) + "n",
            ulong v => v <= 9007199254740991 ? v.ToString(CultureInfo.InvariantCulture) : v.ToString(CultureInfo.InvariantCulture) + "n",
            float f => real(f),
            double d => real(d),
            decimal => throw unsupported("decimal을"),
            System.Numerics.BigInteger v => v.ToString(CultureInfo.InvariantCulture) + "n",
            _ => throw unsupported(value.GetType().Name + " 상수를")
        };
        if (text.StartsWith("-" , StringComparison.Ordinal))
            text = "(" + text + ")";
        if (value is not null && value is not bool && value.GetType().IsValueType && t == typeof(object))
            text = box(text , value.GetType());
        return text;
    }

    static string real(double v)
    {
        if (double.IsNaN(v))
            return "NaN";
        if (double.IsPositiveInfinity(v))
            return "Infinity";
        if (double.IsNegativeInfinity(v))
            return "-Infinity";
        if (v == 0 && BitConverter.DoubleToInt64Bits(v) != 0)
            return "-0";
        return v.ToString("R" , CultureInfo.InvariantCulture);
    }

    static string quote(string s)
    {
        var sb = new StringBuilder("'");
        foreach (char c in s)
        {
            sb.Append(c switch {
                '\\' => "\\\\",
                '\'' => "\\'",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                _ when c < ' ' || c > '~' => "\\u" + ((int)c).ToString("x4" , CultureInfo.InvariantCulture),
                _ => c.ToString()
            });
        }
        return sb.Append('\'').ToString();
    }

    // ================= 코드 쓰기 =================

    sealed class Code
    {
        readonly StringBuilder sb = new();
        public int Indent;

        public void Line(string text = "")
        {
            if (text.Length == 0)
            {
                sb.Append('\n');
                return;
            }
            foreach (var l in text.Split('\n'))
                sb.Append(' ' , Indent * 4).Append(l.TrimEnd('\r')).Append('\n');
        }

        public void Raw(string text)
        {
            sb.Append(text);
            if (!text.EndsWith("\n" , StringComparison.Ordinal))
                sb.Append('\n');
        }

        public override string ToString() => sb.ToString();
    }
}
