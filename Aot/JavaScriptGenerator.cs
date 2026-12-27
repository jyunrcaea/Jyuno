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
    readonly List<string> hostPrelude = new();
    // 타입 정보 (nullable, 크기를 붙인 값 타입): 전역 변수의 처음 값이 쓸수 있으므로 맨 앞에
    readonly List<string> typePrelude = new();
    // 클래스와 구조체는 생성자 함수의 이름 (타입 정보는 이름 + $t, 처음 값으로 만드는 함수는 $n, 복사하는 함수는 $c), 인터페이스는 표시의 이름
    readonly Dictionary<TypeSymbol , string> classes = new();
    // 라이브러리의 함수를 담은 짧은 이름 (부르는 곳마다 $에서 찾지 않음)
    readonly SortedDictionary<string , string> helpers = new(StringComparer.Ordinal);
    // 함수 값으로 쓰는 함수 (호출 깊이를 $c.depth에서 받음)
    readonly Dictionary<FunctionInstance , string> values = new();
    readonly Code valueFunctions = new();
    readonly HashSet<string> locals = new();
    HashSet<VariableSymbol> topLocals = new();
    JavaScriptNumbers numbers = null!;
    int counter;

    JavaScriptGenerator(ScriptProgram program , UnitInfo main , JavaScriptOptions options)
    {
        this.program = program;
        this.main = main;
        this.options = options;
    }

    public static string Generate(ScriptProgram program , UnitInfo main , JavaScriptOptions options) =>
        new JavaScriptGenerator(program , main , options).generate();

    string fresh(string prefix)
    {
        string name = prefix + (counter++).ToString(CultureInfo.InvariantCulture);
        if (prefix is not ("$C" or "$I" or "$T" or "$S" or "$K" or "$h" or "f" or "g"))
            locals.Add(name);
        return name;
    }

    /// <summary>런타임($)의 함수를 부르는 이름: i64.add → $_i64_add</summary>
    string use(string path)
    {
        if (!helpers.TryGetValue(path , out var name))
            helpers[path] = name = "$_" + path.Replace('.' , '_');
        return name;
    }

    static string Safe(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' ? c : '_');
        return sb.ToString();
    }

    /// <summary>지금 만드는 문장이나 식, 변수의 위치 (unit.Base + 줄, 모르면 0)</summary>
    int here;

    JyunoException unsupported(string what)
    {
        var (unit , line) = here > 0 ? program.Locate(here) : (null, -1);
        return new(JyunoErrorCode.NotSupported , $"Native JS에서는 {what} 쓸수 없습니다.") { Line = line , File = unit?.File };
    }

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

        CopyElision.Apply(program , units);
        topLocals = BoundTree.PrivateGlobals(program , units);
        numbers = new JavaScriptNumbers(units.Select(u => u.Block).Concat(program.Instances.Select(i => i.Block)) , program.Instances.SelectMany(i => i.Params));

        foreach (var t in program.Types)
            classOf(t);

        var body = new Code();
        for (int i = 0 ; i < units.Count ; i++)
            unitFunction(body , units[i] , i);
        // 제네릭 함수는 타입을 지움: 타입 인자만 다르고 만든 코드가 같은 인스턴스는 처음 것 하나를 같이 씀
        var erased = new Dictionary<(FunctionSymbol, string) , string>();
        var aliases = new List<string>();
        foreach (var inst in program.Instances.ToList())
        {
            if (inst.TypeArgs is null)
            {
                functionBody(body , inst);
                continue;
            }
            int start = counter;
            var code = new Code();
            functionBody(code , inst);
            string text = code.ToString();
            var key = (inst.Symbol, erasedShape(text , start , counter , functions[inst]));
            if (erased.TryGetValue(key , out var first))
                aliases.Add($"const {functions[inst]} = {first}; // {inst}");
            else
            {
                erased[key] = functions[inst];
                body.Raw(text);
            }
        }
        var start0 = new Code { Indent = 1 };
        foreach (var g in program.Globals)
            if (!topLocals.Contains(g))
                start0.Line($"{names[g]} = {initial(g)};");
        foreach (var line in hostPrelude)
            start0.Line(line);

        var file = new Code();
        string name = options.GlobalName;
        file.Line("// Jyuno " + version() + "가 만든 코드입니다. (Native JS) 고치지 마세요.");
        file.Line($"var {name} = (function () {{");
        file.Line("'use strict';");
        // 만든 코드가 오류를 알리는 자리 (fail을 볼 것)
        file.Line("let $why;");
        file.Raw(runtimeSource());
        file.Line("var $c = $.c;");
        foreach (var (path , helper) in helpers)
            file.Line($"var {helper} = $.{path};");
        file.Line("var $files = [" + string.Join(", " , units.OrderBy(u => u.Base).Select(u => $"[{(fileName(u) is string f ? quote(f) : "null")}, {u.Base}]")) + "];");
        foreach (var line in aliases)
            file.Line(line);
        // 타입 정보는 전역 변수의 처음 값보다 먼저
        foreach (var line in typePrelude)
            file.Line(line);
        foreach (var line in prelude)
            file.Line(line);
        // 전역 변수와 호스트 함수는 실행할 때마다 다시 정함 (var: 쓸 때마다 초기화를 확인하지 않음)
        var variables = program.Globals.Where(g => !topLocals.Contains(g)).Select(g => names[g]).Concat(hosts.Values).ToList();
        if (variables.Count > 0)
            file.Line($"var {string.Join(", " , variables)};");
        file.Raw(body.ToString());
        file.Raw(valueFunctions.ToString());
        file.Line();
        file.Line("function $program() {");
        file.Raw(start0.ToString());
        file.Line("    return u0(0);");
        file.Line("}");
        file.Line("return {");
        file.Line($"    files: [{string.Join(", " , units.Select(u => fileName(u) is string f ? quote(f) : "null"))}],");
        file.Line("    /** io: { write(text), readLine() → string|null, host: { '전체 이름': 함수 }, callDepthLimit, memoryLimit (바이트, 없으면 만들 때의 값) } */");
        var rt = program.Runtime;
        string limits = string.Join(", " , new long[] { rt.MaxStringLength , rt.MaxCollectionCount , rt.MaxBigIntegerBits , rt.MaxJsonDepth , Math.Max(0 , rt.MemoryLimit) }.Select(n => n.ToString(CultureInfo.InvariantCulture)));
        file.Line($"    run(io) {{ return $.run(io, $files, $program, {rt.CallDepthLimit.ToString(CultureInfo.InvariantCulture)}, [{limits}]); }},");
        file.Line("    show: $.show,");
        file.Line("};");
        // 일부러 return 다음에 선언: 언제 읽어도 초기화 전이라 ReferenceError가 남
        file.Line("let $never;");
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
        public Body(int @base) => Base = @base;
        /// <summary>실행 위치의 처음 번호 (파일마다 다름)</summary>
        public readonly int Base;
        public bool HasResult;
        public int Yield;
        public readonly Dictionary<BExpr , string> Subst = new(RefEq.Instance);
        /// <summary>식 안에서 쓰는 임시 변수 (함수 맨 위에 선언)</summary>
        public readonly List<string> Temps = new();
        /// <summary>지금 $c.pos에 써 있는 위치 (-1: 모름), 지금 문장의 위치</summary>
        public int Position = -1, Current;
        /// <summary>지금 만드는 식을 계산한 다음에 같은 문장에서 오류가 날수 있음</summary>
        public bool After;
        /// <summary>안쪽 반복문의 break가 나갈 자리 (null이면 그냥 break)</summary>
        public string? Break;
        public bool BreakUsed;
        /// <summary>람다가 나가기 전에 할 일 (실행 위치와 호출 깊이를 되돌림)</summary>
        public string Exit = "";
        /// <summary>return이 값을 $r에 넣고 $ret으로 나감 (나가면서 finally를 거치는 람다)</summary>
        public bool ReturnByLabel;
    }

    string newLocal(VariableSymbol v) => names[v] = fresh("l") + "_" + Safe(v.Name);

    string temp(Body body)
    {
        string t = fresh("$t");
        body.Temps.Add(t);
        return t;
    }

    // 정수 계산의 결과를 확인하는 데 쓰는 임시 변수: 넣자마자 읽으므로 함수마다 하나
    static string checkTemp(Body body)
    {
        if (!body.Temps.Contains("$o"))
            body.Temps.Add("$o");
        return "$o";
    }

    void withTemps(Code c , Body body , Action<Code> make)
    {
        var inner = new Code { Indent = c.Indent };
        make(inner);
        if (body.Temps.Count > 0)
            c.Line($"let {string.Join(", " , body.Temps)};");
        c.Raw(inner.ToString());
    }

    void unitFunction(Code c , UnitInfo unit , int index)
    {
        var body = new Body(unit.Base) { HasResult = true };
        c.Line();
        c.Line($"// {fileName(unit) ?? "(코드)"}");
        open(c , $"function u{index}($d)");
        foreach (var v in unit.TopLevel.Locals)
            if (!v.BlockScoped)
                c.Line($"let {newLocal(v)} = {initial(v)};");
        foreach (var g in program.Globals)
            if (topLocals.Contains(g) && g.Unit == unit)
                c.Line($"let {names[g]} = {initial(g)};");
        withTemps(c , body , x => {
            if (unit.Block is not null)
                block(x , unit.Block , body);
        });
        c.Line("return null;");
        close(c);
    }

    // 프로그램 전체에서 쓰는 이름 (클래스, 타입 정보, 호스트 함수, 함수, 전역 변수): 본문 안에서 만들었어도 그대로 비교
    static readonly Regex freshName = new(@"(?<![A-Za-z0-9_$])(\$?[A-Za-z]+)([0-9]+)(?![0-9])" , RegexOptions.CultureInvariant);

    /// <summary>
    /// 함수 본문의 모양 (주석 빼고, 이 본문을 만드는 동안 새로 지은 지역 이름 [start, end)은 나온 순서대로 바꿈):
    /// 같으면 타입 인자만 다르고 실행하는 코드가 같음
    /// </summary>
    string erasedShape(string text , int start , int end , string self)
    {
        var lines = text.Split('\n').Where(l => !l.TrimStart().StartsWith("//" , StringComparison.Ordinal));
        string joined = string.Join("\n" , lines).Replace(self , "$self");
        var order = new Dictionary<string , int>();
        return freshName.Replace(joined , m => {
            string prefix = m.Groups[1].Value;
            if (!locals.Contains(m.Value) || !int.TryParse(m.Groups[2].Value , NumberStyles.None , CultureInfo.InvariantCulture , out int n) || n < start || n >= end)
                return m.Value;
            if (!order.TryGetValue(m.Value , out int k))
                order[m.Value] = k = order.Count;
            return prefix + "#" + k.ToString(CultureInfo.InvariantCulture);
        });
    }

    // 함수의 마지막 매개변수 $d는 호출 깊이
    void functionBody(Code c , FunctionInstance inst)
    {
        var body = new Body(inst.Body.Unit.Base) { HasResult = inst.ReturnType.Clr != typeof(void) };
        c.Line();
        c.Line($"// {inst}");
        open(c , $"function {functions[inst]}({string.Join(", " , inst.Params.Select(newLocal).Append("$d"))})");
        // 반복문이 없는 재귀도 ttl에 멈추도록 (한도는 부르는 쪽이 확인)
        if (recursive(inst))
            c.Line($"if ($c.checks !== 0) {use("slowTick")}();");
        declare(c , inst.Body , inst.Params);
        withTemps(c , body , x => block(x , inst.Block , body));
        close(c);
    }

    void declare(Code c , BodyInfo info , List<VariableSymbol> parameters)
    {
        foreach (var v in info.Locals)
            if (!v.BlockScoped && !parameters.Contains(v))
                c.Line($"let {newLocal(v)} = {initial(v)};");
    }

    /// <summary>
    /// 함수 값으로 쓰는 함수 (라이브러리가 부를수 있음): 호출 깊이를 $c.depth에서 받고, 돌아갈 때 깊이와 실행 위치를 되돌림
    /// (오류로 나가면 되돌리지 않음: 깊이는 함수 값을 부르기 전에 언제나 다시 쓰고, 실행 위치는 오류를 잡은 문장이 다시 씀)
    /// </summary>
    string valueFunction(FunctionInstance inst)
    {
        if (values.TryGetValue(inst , out var name))
            return name;
        values[inst] = name = functions[inst] + "$v";
        var c = valueFunctions;
        string ps = string.Join("" , inst.Params.Select((_ , i) => "a" + i + ", "));
        string passed = string.Join("" , inst.Params.Select((p , i) => (inst.CopyParams?[i] == true ? copied(Unifier.StructOf(p.Type)! , "a" + i) : "a" + i) + ", "));
        c.Line();
        open(c , $"function {name}({ps.TrimEnd(' ' , ',')})");
        c.Line("const depth = $c.depth;");
        c.Line($"if (depth >= $c.limit || $c.checks !== 0) {use("enter")}(depth + 1);");
        if (inst.Summary.Leaf && !inst.Summary.Throws)
            c.Line($"return {functions[inst]}({passed}depth + 1);");
        else
        {
            c.Line("const pos = $c.pos;");
            c.Line($"const r = {functions[inst]}({passed}depth + 1);");
            c.Line("$c.pos = pos; $c.depth = depth;");
            c.Line("return r;");
        }
        close(c);
        return name;
    }

    readonly Dictionary<FunctionInstance , bool> recursion = new();

    /// <summary>자기 자신을 다시 부를수 있는 함수: 부르는 함수를 따라가면 자신이 나오거나, 무엇을 부를지 모르는 호출(가상, 함수 값)이 있음</summary>
    bool recursive(FunctionInstance inst)
    {
        if (recursion.TryGetValue(inst , out bool known))
            return known;
        var seen = new HashSet<FunctionInstance>();
        bool found = false;
        void visit(FunctionInstance f)
        {
            BoundTree.Walk(f.Block , (e , _) => {
                if (found)
                    return;
                var next = e switch { BCall { Kind: CallKind.Script } c => c.Function , BNew n => n.Ctor , _ => null };
                if (next == inst || next is null && e is BCall && callsScript(e))
                    found = true;
                else if (next is not null && seen.Add(next))
                    visit(next);
            });
        }
        visit(inst);
        return recursion[inst] = found;
    }

    static bool hasFinally(BStmt s)
    {
        bool found = s is BTry { Finally: not null };
        BoundTree.Children(s , _ => { } , x => found |= hasFinally(x));
        return found;
    }

    /// <summary>람다의 본문: 호출 깊이를 $c.depth에서 받음</summary>
    void lambdaBody(Code c , BLambda l , bool hasValue)
    {
        var summary = new FunctionSummary(l.Block);
        var body = new Body(l.Body.Unit.Base) { HasResult = hasValue };
        c.Line("const $d = $c.depth + 1;");
        c.Line($"if ($d > $c.limit || $c.checks !== 0) {use("enter")}($d);");
        if (summary.Throws)
        {
            c.Line("const $pos = $c.pos;");
            body.Exit = "$c.pos = $pos;";
        }
        if (!summary.Leaf)
            body.Exit += " $c.depth = $d - 1;";
        body.Exit = body.Exit.Trim();
        body.ReturnByLabel = body.Exit.Length > 0 && hasFinally(l.Block);
        declare(c , l.Body , l.Params);
        if (body.ReturnByLabel)
        {
            if (hasValue)
                c.Line("let $r;");
            open(c , "$ret:");
        }
        withTemps(c , body , x => block(x , l.Block , body));
        if (body.ReturnByLabel)
            close(c);
        if (body.Exit.Length > 0 && (body.ReturnByLabel || !hasValue))
            c.Line(body.Exit);
        if (body.ReturnByLabel && hasValue)
            c.Line("return $r;");
    }

    // ---------- 실행 위치 ----------

    /// <summary>오류가 날수 있는 문장 앞에 실행 위치를 씀 (이미 그 위치면 쓰지 않음)</summary>
    void at(Code c , Body body , int line , bool throws)
    {
        body.Current = body.Base + line;
        if (!throws || body.Position == body.Current)
            return;
        c.Line($"$c.pos = {body.Current};");
        body.Position = body.Current;
    }

    /// <summary>식 하나를 만들고, 그 식이 실행 위치를 바꿀수 있으면 잊음. after: 이 식 다음에 같은 문장에서 오류가 날수 있음</summary>
    string root(BExpr e , Body body , bool after = false)
    {
        bool saved = body.After;
        body.After = after;
        string x = expr(e , body);
        body.After = saved;
        if (Effects.Moves(e))
            body.Position = -1;
        return x;
    }

    /// <summary>식의 한 부분: after면 이 부분 다음에 오류가 날수 있음</summary>
    string part(BExpr e , Body body , bool after)
    {
        bool saved = body.After;
        body.After |= after;
        string x = expr(e , body);
        body.After = saved;
        return x;
    }

    // ================= 문장 =================

    string tick(int position) => $"if ($c.checks !== 0) {use("tick")}({position});";

    void block(Code c , BBlock b , Body body)
    {
        foreach (var s in b.Statements)
        {
            if (body.Yield > 0)
                c.Line(tick(body.Base + s.Line));
            at(c , body , s.Line , Effects.StatementThrows(s));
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

    static bool hasLoop(BStmt s)
    {
        bool found = s is BWhile or BRepeat or BFor;
        BoundTree.Children(s , _ => { } , x => found |= hasLoop(x));
        return found;
    }

    /// <summary>
    /// 반복문: 확인 지점 (ttl)이 있으면 한번 돌 때마다, 없으면 처음 한번만 바깥으로 나옴.
    /// V8은 부른 적이 없는 함수를 부르는 코드가 안에 있으면 반복문을 덜 최적화하므로, 가장 안쪽 반복문은 확인하는 코드를 안쪽 반복 밖에 둠
    /// </summary>
    /// <param name="test">조건 (한번 돌 때마다 한번 계산)</param>
    /// <param name="next">한번 돈 다음의 조건 (다음 원소로 넘어가는 일 포함)</param>
    void loop(Code c , Body body , BBlock b , int line , string test , string next , Action<Code> make)
    {
        var (outer , used) = (body.Break , body.BreakUsed);
        int position = body.Base + line;
        body.Position = -1;
        if (!hasLoop(b) && test.Length <= 80)
        {
            string go = temp(body) , label = fresh("$b");
            (body.Break , body.BreakUsed) = (label , false);
            var inner = new Code { Indent = c.Indent + 1 };
            make(inner);
            c.Line($"{go} = {test};");
            open(c , (body.BreakUsed ? label + ": " : "") + $"while ({go})");
            c.Line(tick(position));
            c.Line("do {");
            c.Raw(inner.ToString());
            c.Line($"}} while (({go} = {next}) && $c.checks === 0);");
            close(c);
        }
        else
        {
            (body.Break , body.BreakUsed) = (null , false);
            // 처음과 다음 조건이 같으면 while, 아니면 for
            open(c , test == next ? $"while ({test})" : $"for (let $go = {test}; $go; $go = {next})");
            c.Line(tick(position));
            make(c);
            close(c);
        }
        (body.Break , body.BreakUsed) = (outer , used);
        body.Position = -1;
    }

    void stmt(Code c , BStmt s , Body body)
    {
        ExecContext.EnsureStack();
        if (s.Line > 0)
            here = body.Base + s.Line;
        switch (s)
        {
            case BBlock b:
                nested(c , b , body);
                break;
            case BExprStmt e:
                c.Line(root(e.Expr , body) + ";");
                break;
            case BAssign a:
                assign(c , a , body);
                break;
            case BIf i:
            {
                open(c , $"if ({root(i.Condition , body , Effects.ConditionsThrow(i.Else))})");
                int before = body.Position;
                block(c , i.Then , body);
                int then = body.Position;
                body.Position = before;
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
                if (body.Position != then)
                    body.Position = -1;
                break;
            }
            case BWhile w:
            {
                body.Current = body.Base + w.Line;
                body.Position = -1;
                string test = root(w.Condition , body);
                if (Effects.Throws(w.Condition))
                    test = $"($c.pos = {body.Base + w.Line}, {test})";
                loop(c , body , w.Body , w.Line , test , test , x => block(x , w.Body , body));
                break;
            }
            case BRepeat r:
            {
                string n = fresh("$n"), i = fresh("$i");
                open(c , "");
                c.Line($"const {n} = {root(r.Count , body)};");
                c.Line($"let {i} = 0;");
                loop(c , body , r.Body , r.Line , $"{i} < {n}" , $"++{i} < {n}" , x => block(x , r.Body , body));
                close(c);
                break;
            }
            case BFor f:
            {
                string source = fresh("$s"), i = fresh("$i");
                open(c , "");
                c.Line($"const {source} = {root(f.Source , body , true)};");
                c.Line($"let {i} = 0;");
                loop(c , body , f.Body , f.Line , $"{i} < {source}.length" , $"++{i} < {source}.length" , x => {
                    string item = $"{source}[{i}]";
                    x.Line($"let {newLocal(f.Variable)} = {(f.CopyElement ? copied(Unifier.StructOf(f.Variable.Type)! , item) : item)};");
                    nested(x , f.Body , body);
                });
                close(c);
                break;
            }
            case BBreak:
                body.BreakUsed = true;
                c.Line(body.Break is null ? "break;" : $"break {body.Break};");
                break;
            case BContinue:
                c.Line("continue;");
                break;
            case BReturn ret:
            {
                string? value = ret.Value is not null && body.HasResult ? root(ret.Value , body) : null;
                if (body.ReturnByLabel)
                {
                    if (value is not null)
                        c.Line($"$r = {value};");
                    c.Line("break $ret;");
                }
                else if (body.Exit.Length == 0)
                    c.Line(value is null ? "return;" : $"return {value};");
                else if (value is null)
                    c.Line($"{{ {body.Exit} return; }}");
                else
                    c.Line($"{{ const $r = {value}; {body.Exit} return $r; }}");
                break;
            }
            case BThrow th:
                if (th.Rethrow)
                    c.Line($"throw {root(th.Value! , body)}.$src;");
                else
                    c.Line($"throw {use("thrown")}({root(th.Value! , body , true)});");
                break;
            case BTry t:
                tryStmt(c , t , body);
                break;
            case BTtl t:
            {
                string frame = fresh("$ttl"), ex = fresh("$e");
                open(c , "");
                c.Line($"const {frame} = {use("pushTtl")}({root(t.Seconds , body)});");
                open(c , $"if ({frame} !== null)");
                open(c , "try");
                block(c , t.Body , body);
                c.Indent--;
                c.Line($"}} catch ({ex}) {{ if (!{use("isTtlOf")}({ex}, {frame})) throw {ex}; }} finally {{ {use("popTtl")}({frame}); }}");
                close(c);
                close(c);
                body.Position = -1;
                break;
            }
            case BYield y:
                body.Yield++;
                nested(c , y.Body , body);
                body.Yield--;
                break;
            case BLock l:
                if (l.Target is not null)
                    c.Line($"if (({root(l.Target , body , true)}) === null) throw {use("err")}('lock의 대상이 null입니다.', 'NullValue');");
                nested(c , l.Body , body);
                break;
            case BImport imp:
                if (imp.Unit is null)
                    throw unsupported("경로를 실행 중에 정하는 import를");
                c.Line($"{use("importUnit")}({addUnit(imp.Unit)}, u{addUnit(imp.Unit)}, $d);");
                body.Position = -1;
                break;
            default:
                throw new InvalidOperationException("알수 없는 문장: " + s.GetType().Name);
        }
    }

    void tryStmt(Code c , BTry t , Body body)
    {
        // 호출 깊이나 스택의 한도 오류로 나가면 finally를 건너뜀 (ExecContext.SkipFinally와 같음)
        string? skip = t.Finally is null ? null : fresh("$s");
        if (skip is not null)
            c.Line($"let {skip} = false;");
        if (skip is not null && t.Catch is not null)
            open(c , "try");
        open(c , "try");
        block(c , t.Body , body);
        c.Indent--;
        string ex = fresh("$e");
        body.Position = -1;
        if (t.Catch is not null)
        {
            c.Line($"}} catch ({ex}) {{");
            c.Indent++;
            c.Line($"let {newLocal(t.CatchVariable!)} = {use("catchValue")}({ex});");
            nested(c , t.Catch , body);
            c.Indent--;
            if (skip is not null)
            {
                c.Line("}");
                c.Indent--;
            }
        }
        if (t.Finally is not null)
        {
            // JavaScript의 오류 (null의 필드 등)는 finally가 실행 위치를 바꾸기 전에 위치를 담음
            c.Line($"}} catch ({ex}) {{ {ex} = {use("failure")}({ex}); {skip} = {ex}.deep; throw {ex};");
            c.Line($"}} finally {{ if (!{skip}) {{");
            c.Indent++;
            body.Position = -1;
            nested(c , t.Finally , body);
            c.Indent--;
            c.Line("}");
        }
        c.Line("}");
        body.Position = -1;
    }

    /// <summary>오류 말고는 바깥을 바꾸지 않는 식 (리스트의 크기와 변수가 그대로임)</summary>
    static bool pure(BExpr e)
    {
        if (e is BNew or BLet or BLambda or BCall && Effects.Of(e) != Effect.None)
            return false;
        bool ok = true;
        BoundTree.Children(e , x => ok &= pure(x));
        return ok;
    }

    void assign(Code c , BAssign a , Body body)
    {
        switch (a.Target)
        {
            case BVar v:
                c.Line($"{variable(v.Symbol)} = {root(a.Value , body)};");
                break;
            case BProperty:
                throw unsupported("호스트가 넣은 값(속성)을");
            case BIndex ix:
            {
                string target = fresh("$t"), index = fresh("$x"), value = fresh("$v");
                open(c , "");
                c.Line($"const {target} = {root(ix.Target , body , true)};");
                c.Line($"const {index} = {root(ix.Index , body , true)};");
                if (a.Compound)
                {
                    body.Subst[ix.Target] = target;
                    body.Subst[ix.Index] = index;
                }
                string text = root(a.Value , body , true);
                body.Subst.Remove(ix.Target);
                body.Subst.Remove(ix.Index);
                // 복합 대입: 값을 계산하면서 이미 그 자리를 읽었음
                if (a.Compound && pure(a.Value))
                    c.Line($"{target}[{index}] = {text};");
                else
                {
                    c.Line($"const {value} = {text};");
                    c.Line($"if ({index} >>> 0 < {target}.length) {target}[{index}] = {value}; else {fail("'index'")};");
                }
                close(c);
                break;
            }
            case BField fl:
            {
                bool after = Effects.StoreThrows(fl);
                // 받는 객체가 변수고 값이 그 변수를 바꾸지 않으면 바로 씀
                if (fl.Target is BVar tv && pure(a.Value))
                {
                    c.Line($"{variable(tv.Symbol)}.{fieldName(fl.Field)} = {root(a.Value , body , after)};");
                    break;
                }
                string target = fresh("$t"), value = fresh("$v");
                open(c , "");
                c.Line($"const {target} = {root(fl.Target , body , after || Effects.Throws(a.Value))};");
                if (a.Compound)
                    body.Subst[fl.Target] = target;
                c.Line($"const {value} = {root(a.Value , body , after)};");
                body.Subst.Remove(fl.Target);
                c.Line($"{target}.{fieldName(fl.Field)} = {value};");
                close(c);
                break;
            }
            default:
                throw new InvalidOperationException("대입할수 없는 대상");
        }
    }

    static string fieldName(FieldSymbol f) => $"f{f.Index}_{Safe(f.Name)}";

    /// <summary>구조체의 복사본 (null이면 null)</summary>
    string copied(TypeSymbol t , string value) => $"{classOf(t)}$c({value})";

    // 필드의 처음 값 (구조체는 필드가 모두 처음 값인 구조체)
    string initial(VariableSymbol v)
    {
        here = v.Unit is UnitInfo unit && v.Pos.Line > 0 ? unit.Base + v.Pos.Line : 0;
        return defaultValue(v.Type.Find().Clr);
    }

    string initial(FieldSymbol f)
    {
        here = f.Owner.Unit.Base + f.Pos.Line;
        var ft = Unifier.Resolve(f.Type);
        return ft is UserType { Symbol.IsStruct: true } st ? $"{classOf(st.Symbol)}$n()" : defaultValue(ft.Clr);
    }

    /// <summary>
    /// 스크립트의 타입마다 필드를 모두 받는 생성자 함수를 만듦: V8이 객체의 모양을 하나로 보고, 메서드는 prototype에서 찾음.
    /// 가상 함수는 v번호, 인터페이스의 함수는 인터페이스 이름_번호이고 모두 받는 객체를 첫 인자로 받음
    /// </summary>
    string classOf(TypeSymbol t)
    {
        if (classes.TryGetValue(t , out var name))
            return name;
        string baseName = t.Base is null ? "null" : classOf(t.Base);
        var itfs = t.AllInterfaces.OrderBy(i => i.Index).Select(classOf).ToList();
        name = fresh(t.IsInterface ? "$I" : "$C") + "_" + Safe(t.Name);
        classes[t] = name;
        var fields = t.Fields.ToList();
        string info(string make , string copy) => $"new $.JClass({quote(t.FullName)}, {(t.IsStruct ? 1 : t.IsInterface ? 2 : 0)}, {(t.Base is null ? "null" : baseName + "$t")}, "
            + $"[{string.Join(", " , fields.Select(f => quote(f.Name)))}], [{string.Join(", " , fields.Select(f => quote(fieldName(f))))}], "
            + $"[{string.Join(", " , fields.Select(f => { var ft = Unifier.Resolve(f.Type).Clr; return (Nullable.GetUnderlyingType(ft) ?? ft) == typeof(float) ? "1" : "0"; }))}], "
            + $"[{string.Join(", " , itfs.Select(i => i + "$t"))}], {make}, {copy})";
        if (t.IsInterface)
        {
            prelude.Add($"var {name}$t = {info("null" , "null")};");
            own(t , name);
            return name;
        }
        string list(Func<FieldSymbol , string> of) => string.Join(", " , fields.Select(of));
        prelude.Add($"function {name}({list(fieldName)}) {{ {string.Join(" " , fields.Select(f => $"this.{fieldName(f)} = {fieldName(f)};"))} }}");
        prelude.Add($"function {name}$n() {{ return new {name}({list(initial)}); }}");
        if (t.IsStruct)
        {
            string copy(FieldSymbol f)
            {
                var ft = Unifier.Resolve(f.Type);
                string x = "o." + fieldName(f);
                return Unifier.StructOf(ft) is TypeSymbol fs ? copied(fs , x) : ft.Clr == typeof(object) ? $"{use("copyValue")}({x})" : x;
            }
            prelude.Add($"function {name}$c(o) {{ return o === null ? null : new {name}({list(copy)}); }}");
        }
        var methods = new List<string>();
        for (int slot = 0 ; slot < t.Slots.Count ; slot++)
        {
            var m = program.Implementation(t , slot);
            if (functions.TryGetValue(m , out var fn) && !(t.Base is not null && slot < t.Base.Slots.Count && program.Implementation(t.Base , slot) == m))
                methods.Add($"v{slot}: {fn}");
        }
        foreach (var (itf , map) in t.InterfaceSlots.OrderBy(p => p.Key.Index))
        {
            methods.Add($"{classOf(itf)}: true");
            for (int i = 0 ; i < map.Length ; i++)
                if (functions.TryGetValue(program.Implementation(t , map[i]) , out var fn))
                    methods.Add($"{classOf(itf)}_{i}: {fn}");
        }
        foreach (var itf in itfs.Where(i => !methods.Contains(i + ": true")))
            methods.Add($"{itf}: true");
        prelude.Add($"var {name}$t = $.define({name}, {baseName}, {info(name + "$n" , t.IsStruct ? name + "$c" : "null")}, {{ {string.Join(", " , methods)} }});");
        own(t , name);
        return name;
    }

    /// <summary>라이브러리가 부르는 연산자와 메서드 (== < GetHashCode ToString)</summary>
    void own(TypeSymbol t , string name)
    {
        string f(FunctionInstance? inst) => inst is null ? "null" : valueFunction(inst);
        if ((t.Equality ?? t.Less ?? t.Hash ?? t.Text) is not null)
            prelude.Add($"{name}$t.own({f(t.Equality)}, {f(t.Less)}, {f(t.Hash)}, {f(t.Text)});");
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
            case UserType u: kind = "class"; cls = classOf(u.Symbol) + "$t"; break;
            default: kind = "unsupported"; break;
        }
        name = fresh("$S");
        shapes[key] = name;
        prelude.Add($"var {name} = $.S({quote(kind)}, {quote(key)}, {element}, {keyShape}, {cls}, {(kind == "unsupported" ? "null" : descriptor(t.Clr))});");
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

    void check(Type t)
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
            return elementIsFloat(t) ? use("floats") + "([])" : "[]";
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
                typePrelude.Add($"var {name} = $.T.nullable({descriptor(inner)});");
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
                typePrelude.Add($"var {name} = $.T.sized($.T.val, {bytes});");
            }
            return name;
        }
        return "$.T." + k;
    }

    // ================= 식 =================

    string expr(BExpr e , Body body)
    {
        ExecContext.EnsureStack();
        if (body.Subst.Count > 0 && body.Subst.TryGetValue(e , out var sub))
            return sub;
        // 이 식을 계산한 다음에 같은 문장에서 오류가 날수 있는지 (부분은 이 식 자신의 오류도 봐야 함)
        bool after = body.After;
        body.After = Effects.PartsBefore(e , after);
        int outer = here;
        if (e.Pos.Line > 0)
            here = body.Base + e.Pos.Line;
        string text = build(e , body , after);
        here = outer;
        body.After = after;
        return text;
    }

    static readonly Regex simpleText = new(@"^[A-Za-z0-9_$]+$|^\(-[0-9]+\)$" , RegexOptions.CultureInvariant);

    /// <summary>
    /// 식을 두번 이상 쓸수 있게 이름으로: 변수나 상수면 그대로, 아니면 임시 변수에 담는 코드를 setup에 더함.
    /// changes: 이름을 쓰기 전에 스크립트 함수를 불러서 변수가 바뀔수 있음
    /// </summary>
    string named(string text , BExpr e , bool changes , List<string> setup , Body body)
    {
        if (simpleText.IsMatch(text) && (!changes || e is BLiteral))
            return text;
        string t = temp(body);
        setup.Add($"{t} = {text}");
        return t;
    }

    /// <summary>
    /// 드물게 나는 오류를 알리는 식: 까닭을 $why에 쓰고, 초기화하지 않는 변수를 읽어서 ReferenceError를 냄 (런타임의 failure가 Jyuno의 오류로 바꿈).
    /// V8은 부른 적이 없는 함수 호출을 deoptimize로 바꾸는데, 반복문에서 그렇게 나가는 길이 있으면 loop peeling을 하지 않아서
    /// (변수가 태그가 붙은 값으로 남아서) 몇 배 느려짐. 이 모양은 throw와 같이 다룸
    /// </summary>
    static string fail(string why , Type? value = null) => $"($why = {why}, $never, {(value is null ? "0" : value == typeof(bool) ? "false" : value.IsValueType && Nullable.GetUnderlyingType(value) is null ? "0" : "null")})";

    /// <summary>부르는 함수에 넘기는 호출 깊이 (한도를 넘으면 오류)</summary>
    const string next = "$d < $c.limit ? $d + 1 : ($why = 'deep', $never, 0)";

    static string sequence(List<string> setup , string value) => setup.Count == 0 ? value : $"({string.Join(", " , setup)}, {value})";

    static bool callsScript(BExpr e) => (Effects.Of(e) & Effect.Calls) != 0;

    string build(BExpr e , Body body , bool after)
    {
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
                return $"({part(cd.Condition , body , Effects.Throws(cd.WhenTrue) || Effects.Throws(cd.WhenFalse))} ? {expr(cd.WhenTrue , body)} : {expr(cd.WhenFalse , body)})";
            case BConstList cl:
                return constantList(cl);
            case BThrowValue th:
                return $"{use("raise")}({expr(th.Value , body)})";
            case BLet l:
                return $"({variable(l.Symbol)} = {part(l.Value , body , Effects.Throws(l.Body))}, {expr(l.Body , body)})";
            case BConvert cv:
                return convert(cv , body);
            case BCall call:
                return this.call(call , body , after);
            case BFuncValue fv:
                return functionValue(fv);
            case BLambda l:
                return lambda(l);
            case BMember m:
                return member(m , body);
            case BIndex ix:
            {
                var setup = new List<string>();
                string target = named(expr(ix.Target , body) , ix.Target , callsScript(ix.Index) , setup , body);
                string index = named(expr(ix.Index , body) , ix.Index , false , setup , body);
                return sequence(setup , $"({index} >>> 0 < {target}.length ? {target}[{index}] : {fail("'index'" , ix.Clr)})");
            }
            case BList list:
            {
                check(list.Clr);
                var throwsAfter = Effects.ThrowsAfter(list.Items);
                string items = "[" + string.Join(", " , list.Items.Select((x , i) => part(x , body , throwsAfter[i]))) + "]";
                return elementIsFloat(list.Clr) ? $"{use("floats")}({items})" : items;
            }
            case BNew n:
            {
                string create = $"{classOf(n.Class)}$n()";
                if (n.Ctor is null)
                    return create;
                // 객체를 만든 뒤 생성자의 인자를 계산 (Interpret, JIT와 같은 순서)
                string o = temp(body);
                var list = args(n.Args , body);
                list.Insert(0 , o);
                list.Add(next);
                return $"({o} = {create}, {moved($"{functions[n.Ctor]}({string.Join(", " , list)})" , after && n.Ctor.Summary.Throws , body)}, {o})";
            }
            case BField fl:
                return fl.NullConditional
                    ? $"(({expr(fl.Target , body)})?.{fieldName(fl.Field)} ?? null)"
                    : $"{expr(fl.Target , body)}.{fieldName(fl.Field)}";
            case BCopy cp:
                return copied(Unifier.StructOf(cp.Type)! , expr(cp.Operand , body));
            case BTrack tr:
                return $"{use("track")}({expr(tr.Operand , body)}, {tr.Shape}, {tr.Unit})";
            case BSlice sl:
                return copied(sl.Target , expr(sl.Operand , body));
            case BAs a:
            {
                var setup = new List<string>();
                string x = named(expr(a.Operand , body) , a.Operand , false , setup , body);
                string cls = classOf(a.Target);
                return sequence(setup , a.Target.IsInterface ? $"({x}?.{cls} === true ? {x} : null)"
                    : a.Target.IsStruct ? $"({x} instanceof {cls} ? {copied(a.Target , x)} : null)" : $"({x} instanceof {cls} ? {x} : null)");
            }
            default:
                throw new InvalidOperationException("알수 없는 식: " + e.GetType().Name);
        }
    }

    /// <summary>실행 위치를 바꿀수 있는 함수를 불렀는데 같은 문장에서 오류가 더 날수 있으면 위치를 다시 씀</summary>
    string moved(string call , bool needed , Body body) => needed ? $"{use("back")}({call}, {body.Current})" : call;

    /// <summary>인자들 (왼쪽부터 계산)</summary>
    List<string> args(IReadOnlyList<BExpr> list , Body body) => list.Select(a => expr(a , body)).ToList();

    /// <summary>함수 값을 부르거나 함수 값을 받는 라이브러리 함수를 부르기 전에 (인자를 모두 계산한 다음) 호출 깊이를 $c.depth에 씀</summary>
    string withDepth(List<string> args , IReadOnlyList<BExpr> sources , Func<string , string> call)
    {
        if (args.Count == 0 || !callsScript(sources[sources.Count - 1]))
        {
            // 인자를 계산하는 동안 스크립트를 부르지 않으면 앞에 써도 됨
            if (!sources.Any(callsScript))
                return $"($c.depth = $d, {call(string.Join(", " , args))})";
            args[args.Count - 1] = $"($c.depth = $d, {args[args.Count - 1]})";
        }
        else
            args[args.Count - 1] = $"{use("deep")}({args[args.Count - 1]}, $d)";
        return call(string.Join(", " , args));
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
            return elementIsFloat(clr) ? $"{use("floats")}({items})" : items;
        }
        if (constantLists.TryGetValue((cl.Value, cl.Clr) , out var name))
            return name;
        constantLists[(cl.Value, cl.Clr)] = name = fresh("$K");
        prelude.Add($"var {name} = {build(cl.Value , cl.Clr)};");
        return name;
    }

    // null 가능 값의 연산: 하나라도 null이면 null
    string lift1(BExpr e , string x , Func<string , string> op , Body body)
    {
        var setup = new List<string>();
        string v = named(x , e , false , setup , body);
        return setup.Count == 0 ? $"({v} === null ? null : {op(v)})" : $"(({setup[0]}) === null ? null : {op(v)})";
    }

    string lift2(BBinary b , string l , string r , Func<string , string , string> op , Body body , string whenNull = "null")
    {
        var setup = new List<string>();
        l = named(l , b.Left , callsScript(b.Right) , setup , body);
        r = named(r , b.Right , false , setup , body);
        return sequence(setup , $"({l} === null || {r} === null ? {whenNull} : {op(l , r)})");
    }

    string unary(BUnary u , Body body)
    {
        string x = expr(u.Operand , body);
        var t = Nullable.GetUnderlyingType(u.Clr) ?? u.Clr;
        bool lifted = Nullable.GetUnderlyingType(u.Clr) is not null;
        K k = kind(t);
        check(t);
        bool safe = numbers.Safe(u.Operand);
        bool check_ = Effects.Overflows(u);
        Func<string , string> op = u.Op switch {
            UnaryOp.Not => v => $"(!{v})",
            UnaryOp.Plus => v => v,
            UnaryOp.Negate => k switch {
                K.I32 when check_ => v => $"(({checkTemp(body)} = 0 - {v}) <= 2147483647 ? $o : {fail("1")})",
                K.I32 => v => $"((-{v}) | 0)",
                K.I64 => v => safe ? $"(0 - {v})" : $"{use(check_ ? "i64.negc" : "i64.neg")}({v})",
                K.U32 => v => $"((-{v}) >>> 0)",
                K.U64 => v => $"{use("u64.sub")}(0, {v})",
                _ => v => $"(-{v})"
            },
            _ => k switch {
                K.U32 => v => $"(~{v} >>> 0)",
                K.I64 => v => $"{use("i64.not")}({v})",
                K.U64 => v => $"{use("u64.not")}({v})",
                _ => v => $"(~{v})"
            }
        };
        return lifted ? lift1(u.Operand , x , op , body) : op(x);
    }

    string binary(BBinary b , Body body)
    {
        bool throws = Effects.OperatorThrows(b);
        string l = part(b.Left , body , throws || Effects.Throws(b.Right));
        string r = part(b.Right , body , throws);
        switch (b.Op)
        {
            case BinaryOp.AndAlso: return $"({l} && {r})";
            case BinaryOp.OrElse: return $"({l} || {r})";
            case BinaryOp.Coalesce: return $"({l} ?? {r})";
            case BinaryOp.Add when b.Concat:
                if (b.OpType == typeof(string))
                    return $"{use("concatStrings")}({l}, {r})";
                return objects(a => $"{use("concat")}({a})");
        }
        var opType = Nullable.GetUnderlyingType(b.OpType) ?? b.OpType;
        bool lifted = b.Lifted || Nullable.GetUnderlyingType(b.OpType) is not null;
        check(opType);
        K k = kind(opType);
        switch (b.Op)
        {
            case BinaryOp.Eq:
            case BinaryOp.Ne:
                if (k == K.Object)
                    return $"{(b.Op == BinaryOp.Eq ? "" : "!")}{objects(a => $"{use("objectEquals")}({a})")}";
                return $"({l} {(b.Op == BinaryOp.Eq ? "===" : "!==")} {r})";
            case BinaryOp.Lt:
            case BinaryOp.Gt:
            case BinaryOp.Le:
            case BinaryOp.Ge:
            {
                string op = b.Op switch { BinaryOp.Lt => "<" , BinaryOp.Gt => ">" , BinaryOp.Le => "<=" , _ => ">=" };
                return lifted ? lift2(b , l , r , (x , y) => $"{x} {op} {y}" , body , "false") : $"({l} {op} {r})";
            }
        }
        if (!lifted)
        {
            if (k is K.I32 or K.U32 && b.Op is BinaryOp.Div or BinaryOp.Rem && JavaScriptNumbers.Constant(b.Right) is double d && d != 0 && d != -1)
                return $"(({l} {(b.Op == BinaryOp.Div ? "/" : "%")} {r}) {(k == K.I32 ? "|" : ">>>")} 0)";
            if (k is K.I32 or K.U32 && b.Op is BinaryOp.Div or BinaryOp.Rem)
            {
                // 나누는 수가 0이면 0, 넘치면 -1이 오류의 까닭
                var setup = new List<string>();
                l = named(l , b.Left , callsScript(b.Right) , setup , body);
                r = named(r , b.Right , false , setup , body);
                string safe = k == K.I32 ? $"{r} !== 0 && ({l} !== -2147483648 | {r} !== -1)" : $"{r} !== 0";
                return sequence(setup , $"({safe} ? ({l} {(b.Op == BinaryOp.Div ? "/" : "%")} {r}) {(k == K.I32 ? "|" : ">>>")} 0 : {fail(r)})");
            }
            if (k is K.I64 or K.U64 && fastLong(b , l , r) is string fast)
                return fast;
        }
        var f = Effects.Overflows(b) ? checkedArithmetic(b , k , body) : arithmetic(b.Op , k);
        return lifted ? lift2(b , l , r , f , body) : f(l , r);

        // 객체의 ==나 ToString을 부를수 있으면 호출 깊이를 넘김
        string objects(Func<string , string> call) =>
            objectCalls && Effects.CallsObjects(b) ? withDepth(new List<string> { l , r } , new[] { b.Left , b.Right } , call) : call($"{l}, {r}");
    }

    /// <summary>long 계산: 두 값과 결과가 2^53보다 작다고 알면 number의 연산을 그대로 씀 (모르면 null: 런타임의 함수가 확인)</summary>
    string? fastLong(BBinary b , string l , string r)
    {
        if (!numbers.Safe(b.Left) || !numbers.Safe(b.Right))
            return null;
        double? right = JavaScriptNumbers.Constant(b.Right);
        switch (b.Op)
        {
            // ulong의 뺄셈은 0보다 작아졌는지 확인
            case BinaryOp.Sub when kind(b.OpType) == K.U64 && Effects.Overflows(b):
                return null;
            case BinaryOp.Add or BinaryOp.Sub or BinaryOp.Mul when numbers.Bound(b) <= JavaScriptNumbers.Max:
                // 0에 음수를 곱하면 -0
                return b.Op == BinaryOp.Mul ? $"({l} * {r}{(right is > 0 || JavaScriptNumbers.Constant(b.Left) is > 0 ? "" : " + 0")})" : $"({l} {(b.Op == BinaryOp.Add ? "+" : "-")} {r})";
            case BinaryOp.And when right is >= 0 and <= 2147483647:
                return $"({l} & {r})";
            case BinaryOp.Div when right is double d && d != 0 && d != -1:
                return $"(Math.trunc({l} / {r}) + 0)";
            case BinaryOp.Rem when right is double m && m != 0 && m != -1:
                return $"({l} % {r} + 0)";
            default:
                return null;
        }
    }

    /// <summary>정수의 + - *: 넘치면 오류. int와 uint의 계산은 number로 해도 정확하거나(+ -) 범위를 넘은 것을 알수 있음(*)</summary>
    Func<string , string , string> checkedArithmetic(BBinary b , K k , Body body)
    {
        string sym = b.Op switch { BinaryOp.Add => "+" , BinaryOp.Sub => "-" , _ => "*" };
        if (k is K.I64 or K.U64)
        {
            string name = $"{(k == K.I64 ? "i64" : "u64")}.{(b.Op switch { BinaryOp.Add => "addc" , BinaryOp.Sub => "subc" , _ => "mulc" })}";
            return (x , y) => $"{use(name)}({x}, {y})";
        }
        string fix = k == K.I32 ? "| 0" : ">>> 0";
        // 0에 음수를 곱하면 -0
        string result = b.Op == BinaryOp.Mul && k == K.I32 ? "$o | 0" : "$o";
        return (x , y) => $"(({checkTemp(body)} = {x} {sym} {y}) === ($o {fix}) ? {result} : {fail("1")})";
    }

    Func<string , string , string> arithmetic(BinaryOp op , K k)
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
                    ? (a , b) => $"{use("bi." + name)}({a}, {b})"
                    : (a , b) => $"({a} {sym} {b})";
            case K.I64:
                return (a , b) => $"{use("i64." + name)}({a}, {b})";
            case K.U64:
                return (a , b) => $"{use("u64." + name)}({a}, {b})";
            case K.F64:
                return (a , b) => $"({a} {sym} {b})";
            case K.F32:
                return (a , b) => $"Math.fround({a} {sym} {b})";
            case K.Bool:
                return (a , b) => $"(!!({a} {sym} {b}))";
            case K.U32:
                return op switch {
                    BinaryOp.Mul => (a , b) => $"(Math.imul({a}, {b}) >>> 0)",
                    BinaryOp.Div or BinaryOp.Rem => (a , b) => $"{use("u32." + name)}({a}, {b})",
                    BinaryOp.Shr => (a , b) => $"({a} >>> {b})",
                    _ => (a , b) => $"(({a} {sym} {b}) >>> 0)"
                };
            default:
                // int (그보다 작은 정수는 검사기가 int로 바꿔 둠)
                return op switch {
                    BinaryOp.Mul => (a , b) => $"Math.imul({a}, {b})",
                    BinaryOp.Div or BinaryOp.Rem => (a , b) => $"{use("i32." + name)}({a}, {b})",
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
        if (cv.Kind == ConvKind.NonNull)
            return $"{use("unwrap")}({x})";
        if (s == t)
            return x;
        check(s);
        check(t);
        if (Effects.Overflows(cv))
        {
            var (min, max) = kind(Nullable.GetUnderlyingType(t) ?? t) switch {
                K.I8 => ("-128", "127"), K.U8 => ("0", "255"), K.I16 => ("-32768", "32767"), K.U16 or K.Char => ("0", "65535"),
                K.I32 => ("-2147483648", "2147483647"), K.U32 => ("0", "4294967295"),
                K.I64 => ("-9223372036854775808n", "9223372036854775807n"), _ => ("0", "18446744073709551615n")
            };
            string fit(string v) => kind(Nullable.GetUnderlyingType(t) ?? t) == K.Char ? $"{use("cv.char")}({use("fit")}({v}, {min}, {max}))" : $"{use("fit")}({v}, {min}, {max})";
            return Nullable.GetUnderlyingType(s) is null ? fit(x) : lift1(cv.Operand , x , fit , body);
        }
        switch (cv.Kind)
        {
            case ConvKind.Identity:
            case ConvKind.Wrap:
                return x;
            case ConvKind.Reference:
                return s == typeof(object) ? castFromObject(x , t) : x;
            case ConvKind.Unwrap:
                return $"{use("unwrap")}({x})";
            case ConvKind.Box:
                return box(x , s);
            case ConvKind.Unbox:
            {
                var inner = Nullable.GetUnderlyingType(t);
                return inner is null ? $"{use("unbox")}({x}, {descriptor(t)})" : $"{use("unboxn")}({x}, {descriptor(inner)})";
            }
            case ConvKind.ToInt32Checked:
                if (kind(s) is K.I64 or K.U64 or K.U32)
                    return numbers.Bound(cv.Operand) <= 2147483647 ? x : $"{use("toIndex")}({x})";
                return numeric(x , kind(s) , K.I32);
            case ConvKind.LiftedNumeric:
            {
                var si = Nullable.GetUnderlyingType(s) ?? s;
                var ti = Nullable.GetUnderlyingType(t) ?? t;
                return Nullable.GetUnderlyingType(s) is null ? numeric(x , kind(si) , kind(ti)) : lift1(cv.Operand , x , v => numeric(v , kind(si) , kind(ti)) , body);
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
                    return lift1(cv.Operand , x , v => numeric(v , kind(a) , kind(b)) , body);
                }
                if (!s.IsValueType || !t.IsValueType)
                    return x;
                // number로 담겨 있다고 알면 BigInt인지 확인하지 않음
                if (kind(s) is K.I64 or K.U64 && numbers.Safe(cv.Operand))
                {
                    if (kind(t) is K.F64)
                        return x;
                    if (kind(t) is K.I32)
                        return $"({x} | 0)";
                }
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
        return inner is null ? $"{use("box")}({x}, {descriptor(t)})" : $"{use("boxn")}({x}, {descriptor(t)})";
    }

    string castFromObject(string x , Type t)
    {
        if (t == typeof(string))
            return $"{use("cast")}({x}, 'string')";
        if (t.IsArray || t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
            return $"{use("cast")}({x}, 'list')";
        if (typeof(Delegate).IsAssignableFrom(t))
            return $"{use("cast")}({x}, 'function')";
        if (t == typeof(JyunoError))
            return $"{use("cast")}({x}, 'error')";
        return x;
    }

    static string descriptorName(K k) => "$.T." + k switch {
        K.I8 => "i8", K.U8 => "u8", K.I16 => "i16", K.U16 => "u16", K.I32 => "i32", K.U32 => "u32",
        K.I64 => "i64", K.U64 => "u64", _ => throw new InvalidOperationException("bigint를 " + k + "(으)로 바꿀수 없습니다.")
    };

    /// <summary>숫자 변환 (unchecked, 실수 → 정수는 범위에 맞춤)</summary>
    string numeric(string x , K s , K t)
    {
        if (s == t)
            return x;
        // bigint ↔ 숫자 (bigint → 정수는 범위를 넘으면 오류)
        if (s == K.Big)
            return t switch {
                K.F64 => $"Number({x})",
                K.F32 => $"Math.fround(Number({x}))",
                _ => $"{use("bi.to")}({x}, {descriptorName(t)})"
            };
        if (t == K.Big)
            return isReal(s) ? $"{use("bi.fromReal")}({x})" : $"BigInt({x})";
        if (s == K.Char)
            return numeric($"{use("cv.code")}({x})" , K.U16 , t);
        if (isReal(s))
        {
            return t switch {
                K.F64 => x,
                K.F32 => $"Math.fround({x})",
                K.I32 => $"{use("cv.d2i32")}({x})",
                K.U32 => $"{use("cv.d2u32")}({x})",
                K.I16 => $"{use("cv.d2i16")}({x})",
                K.U16 => $"{use("cv.d2u16")}({x})",
                K.I8 => $"{use("cv.d2i8")}({x})",
                K.U8 => $"{use("cv.d2u8")}({x})",
                K.I64 => $"{use("cv.d2i64")}({x})",
                K.U64 => $"{use("cv.d2u64")}({x})",
                K.Char => $"{use("cv.d2char")}({x})",
                _ => x
            };
        }
        if (!isInt(s))
            return x;
        switch (t)
        {
            case K.F64:
                return s is K.I64 or K.U64 ? $"{use("cv.real")}({x})" : x;
            case K.F32:
                return $"Math.fround({(s is K.I64 or K.U64 ? $"{use("cv.real")}({x})" : x)})";
            case K.Char:
                return $"{use("cv.char")}({x})";
            case K.I64:
                return s == K.U64 ? $"{use("cv.i64")}({x})" : x;
            case K.U64:
                return s is K.U8 or K.U16 or K.U32 ? x : $"{use("cv.u64")}({x})";
            case K.I32:
                if (s is K.I8 or K.U8 or K.I16 or K.U16)
                    return x;
                return s == K.U32 ? $"({x} | 0)" : $"{use("cv.i32")}({x})";
            case K.U32:
                if (s is K.U8 or K.U16)
                    return x;
                return s is K.I64 or K.U64 ? $"{use("cv.u32")}({x})" : $"({x} >>> 0)";
            case K.I16: return $"{use("cv.i16")}({x})";
            case K.U16: return $"{use("cv.u16")}({x})";
            case K.I8: return $"{use("cv.i8")}({x})";
            case K.U8: return $"{use("cv.u8")}({x})";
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
            hostPrelude.Add($"{name} = $.host({quote(full)});");
        }
        return name;
    }

    string call(BCall c , Body body , bool after)
    {
        switch (c.Kind)
        {
            case CallKind.Script:
            {
                var list = args(c.Args , body);
                // 받는 객체가 null이면 오류 (this와 새 객체는 null이 아님)
                if (c.NullCheck && c.Args[0] is not (BNew or BVar { Symbol.Name: "this" }))
                    list[0] = $"({list[0]} ?? {fail("'null'" , typeof(object))})";
                list.Add(next);
                return moved($"{functions[c.Function!]}({string.Join(", " , list)})" , after && c.Function!.Summary.Throws , body);
            }
            case CallKind.Virtual:
            case CallKind.Interface:
            {
                // 받는 객체 → null 확인 (null에서 메서드를 찾으면 오류) → 인자 → 실제 타입의 메서드
                var setup = new List<string>();
                string o = named(expr(c.Args[0] , body) , c.Args[0] , c.Args.Skip(1).Any(callsScript) , setup , body);
                var list = args(c.Args.Skip(1).ToList() , body);
                list.Insert(0 , o);
                list.Add(next);
                string method = c.Kind == CallKind.Virtual ? "v" + c.Slot : $"{classOf(c.Interface!)}_{c.Slot}";
                string receiver = setup.Count == 0 ? o : $"({setup[0]})";
                return moved($"{receiver}.{method}({string.Join(", " , list)})" , after , body);
            }
            case CallKind.Library:
            {
                var o = c.Overload!;
                var m = c.Method!;
                var list = args(c.Args , body);
                string make(string name , string types = "") =>
                    (Effects.Of(c) & Effect.Calls) == 0 || !(takesFunction(o , m) || objectCalls) ? $"{name}({types}{string.Join(", " , list)})" : withDepth(list , c.Args , a => $"{name}({types}{a})");
                if (o.Variadic)
                    return $"($c.depth = $d, {hostFunction(c.Library!)}([{string.Join(", " , list)}]))";
                if (o.Instance)
                {
                    // 호스트 객체의 멤버: 호스트가 준 JavaScript 객체의 같은 이름
                    string receiver = c.NullCheck ? $"({list[0]} ?? {fail("'null'" , typeof(object))})" : list[0];
                    list.RemoveAt(0);
                    if (m.IsSpecialName)
                        return m.ReturnType == typeof(void) ? $"({receiver}.{m.Name.Substring(4)} = {list[0]})" : $"{receiver}.{m.Name.Substring(4)}";
                    return withDepth(list , c.Args.Skip(1).ToList() , a => $"{receiver}.{m.Name}({a})");
                }
                if (o.Host || o.Target is not null || !standard(m))
                    return make(hostFunction(c.Library!));
                if (m.DeclaringType == typeof(ThreadLibrary) || m.DeclaringType == typeof(ThreadingLibrary))
                    throw unsupported("스레드를");
                check(m.ReturnType);
                return make(libraryName(m , o) , typeArgs(m));
            }
            default:
            {
                string target = expr(c.Target! , body);
                var list = args(c.Args , body);
                if (list.Count == 0 && callsScript(c.Target!))
                    return $"{use("deep")}({target}, $d)()";
                return withDepth(list , c.Args.Prepend(c.Target!).ToList() , a => $"({target})({a})");
            }
        }
    }

    // ==, <, GetHashCode, ToString을 선언한 타입이 있음: 객체를 받는 라이브러리 함수와 문자열로 바꾸기도 스크립트의 함수를 부를수 있음
    bool objectCalls => own_ ??= program.Types.Exists(t => (t.Equality ?? t.Less ?? t.Hash ?? t.Text) is not null);
    bool? own_;

    // 함수 값을 받는 라이브러리 함수 (부르는 동안 스크립트의 함수를 부를수 있음)
    static bool takesFunction(LibraryOverload o , MethodInfo m) => o.Host || m.GetParameters().Any(p => holdsFunction(p.ParameterType));
    static bool holdsFunction(Type t) => typeof(Delegate).IsAssignableFrom(t) || t.HasElementType && holdsFunction(t.GetElementType()!) || t.IsGenericType && t.GetGenericArguments().Any(holdsFunction);

    string functionValue(BFuncValue fv)
    {
        if (fv.Function is not null)
            return valueFunction(fv.Function);
        var o = fv.Overload!;
        var m = fv.Method!;
        if (o.Host || o.Target is not null || !standard(m))
            return hostFunction(fv.Library!);
        if (m.DeclaringType == typeof(ThreadLibrary) || m.DeclaringType == typeof(ThreadingLibrary))
            throw unsupported("스레드를");
        int count = m.GetParameters().Length - (o.NeedsContext ? 1 : 0);
        string list = string.Join(", " , Enumerable.Range(0 , count).Select(_ => fresh("$p")));
        return $"(({list}) => {libraryName(m , o)}({typeArgs(m)}{list}))";
    }

    string lambda(BLambda l)
    {
        var ps = l.Params.Select(newLocal).ToList();
        var c = new Code();
        c.Line($"(({string.Join(", " , ps)}) => {{");
        c.Indent++;
        lambdaBody(c , l , l.Return.Find().Clr != typeof(void));
        c.Indent--;
        c.Line("})");
        return c.ToString().TrimEnd();
    }

    string member(BMember m , Body body)
    {
        string target = expr(m.Target , body);
        if (m.Property is null)
            return $"{use("unwrap")}({target})";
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
        return $"{(simpleText.IsMatch(target) && !target.StartsWith("(" , StringComparison.Ordinal) ? target : $"({target})")}.{access}";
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
