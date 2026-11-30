using Jyuno.Analysis;
using Jyuno.Language;

namespace Jyuno.Tests;

//함수 값 (1.10.0): 인자 자리의 함수 이름은 값, 식 맨 앞은 호출, '@이름'은 어디서든 값
public class FunctionValueTests
{
    static readonly string[] Common = {
        "func twice",
        "  param n",
        "  return n * 2",
        "endfunc",
        "func apply",
        "  param fn",
        "  param v",
        "  return fn v",
        "endfunc",
        "func hello",
        "  out 'hello'",
        "endfunc",
        "func bye",
        "  out 'bye'",
        "endfunc",
    };

    static (object? Result, List<object?> Output) Run(params string[] lines) => Script.Run(Common.Concat(lines).ToArray());

    static (object? Result, List<object?> Output) RunOptimized(bool escape , bool inline , params string[] lines)
    {
        Runtime runtime = Script.NewRuntime();
        List<object?> output = new();
        runtime.AddFunction("out" , args => { output.Add(args.Length > 0 ? args[0] : null); return null; });
        Interpreter interpreter = runtime.Create(Common.Concat(lines).ToArray());
        interpreter.EscapeAnalysis = escape;
        interpreter.Inlining = inline;
        return (interpreter.Run() , output);
    }

    static JyunoException Error(params string[] lines) => Assert.ThrowsAny<JyunoException>(() => Run(lines));

    //──────── 인자 자리와 식 맨 앞 ────────

    [Fact]
    public void ArgumentPosition_PassesFunction()
    {
        var r = Run("out (apply twice 3)" , "out (apply twice (twice 3))");
        Assert.Equal(new object?[] { 6L , 12L } , r.Output);
    }

    [Fact]
    public void HeadPosition_StillCalls()
    {
        //인자가 없어도 식 맨 앞이라면 지금까지처럼 호출 (1.9.x와 같음)
        var r = Run(
            "func seven" , "  return 7" , "endfunc" ,
            "x = seven" , "out x" ,
            "l = list" , "out (length l)" ,
            "y = twice 4" , "out y" ,
            "if seven == 7" , "  out 'head'" , "end" ,
            "return seven");
        Assert.Equal(new object?[] { 7L , 0L , 8L , "head" } , r.Output);
        Assert.Equal(7L , r.Result);
    }

    [Fact]
    public void At_ReadsFunctionValueAtHead()
    {
        var r = Run("f = @twice" , "out (f 5)" , "g = @f" , "out (g 6)" , "return @twice");
        Assert.Equal(new object?[] { 10L , 12L } , r.Output);
        FunctionInterface function = Assert.IsAssignableFrom<FunctionInterface>(r.Result);
        Assert.Equal("func twice" , function.ToString());
        Assert.Equal(42L , function.Execute(21L));
    }

    [Fact]
    public void At_OnVariable_ReadsValue()
    {
        var r = Run("x = 5" , "y = @x" , "out y" , "out (@x + 1)");
        Assert.Equal(new object?[] { 5L , 6L } , r.Output);
    }

    [Fact]
    public void VariableHoldingFunction_IsCalledAtHead()
    {
        var r = Run(
            "f = @hello" ,
            "f" ,
            "handlers = list hello bye" ,
            "for h handlers" , "  h" , "end" ,
            "first = handlers 0" ,
            "first" ,
            "g = @twice" ,
            "out (g 4)");
        Assert.Equal(new object?[] { "hello" , "hello" , "bye" , "hello" , 8L } , r.Output);
    }

    [Fact]
    public void ParameterHoldingFunction_CalledWithoutArguments()
    {
        var r = Run("func call0" , "  param fn" , "  return fn" , "endfunc" , "func seven" , "  return 7" , "endfunc" ,
            "out (call0 seven)" , "out (call0 @seven)" , "out (call0 5)");
        Assert.Equal(new object?[] { 7L , 7L , 5L } , r.Output);
    }

    [Theory]
    [InlineData(false , false)]
    [InlineData(true , false)]
    [InlineData(false , true)]
    [InlineData(true , true)]
    public void Optimizations_KeepFunctionValueBehavior(bool escape , bool inline)
    {
        var r = RunOptimized(escape , inline ,
            "func call0" , "  param fn" , "  return fn" , "endfunc" ,
            "func seven" , "  return 7" , "endfunc" ,
            "func apply2" , "  param fn" , "  param a" , "  param b" , "  return fn (fn a b) b" , "endfunc" ,
            "func add_pair" , "  param a" , "  param b" , "  return a + b" , "endfunc" ,
            "out (call0 seven)" , "out (call0 5)" , "out (apply2 add_pair 1 2)" , "out (apply twice 21)");
        Assert.Equal(new object?[] { 7L , 5L , 5L , 42L } , r.Output);
    }

    [Fact]
    public void WritingToVariable_StillWorksWithFunctionValue()
    {
        //함수 값을 담은 변수에 다른 값을 대입하거나 다시 함수 값을 대입
        var r = Run("f = @twice" , "f = 3" , "out f" , "f = @hello" , "f");
        Assert.Equal(new object?[] { 3L , "hello" } , r.Output);
    }

    //──────── 비교, 문자열, 연산 ────────

    [Fact]
    public void Equality_ComparesFunctionIdentity()
    {
        var r = Run("f = @twice" ,
            "out (@twice == @twice)" , "out (@twice == @apply)" , "out (equal f twice)" , "out (@f == @twice)" , "out (@f != @apply)" ,
            "l = list twice hello" , "out ((l 0) == @twice)");
        Assert.Equal(new object?[] { true , false , true , true , true , true } , r.Output);
    }

    [Fact]
    public void ToString_ShowsName()
    {
        var r = Run("struct person" , "  param name" , "endstruct" ,
            "out (string twice)" , "out (string @out)" , "out (string person)" , "out (string (list twice person))" , "out (string @string.toupper)");
        Assert.Equal(new object?[] { "func twice" , "func out" , "struct person" , "[func twice, struct person]" , "func string.toupper" } , r.Output);
    }

    [Fact]
    public void Arithmetic_OnFunctionValue_IsError()
    {
        Assert.Contains("숫자끼리만" , Error("x = @twice + 1").Message);
        Error("x = less @twice @apply");
        Error("x = @twice < @apply");
    }

    [Fact]
    public void Condition_IsTrue()
    {
        var r = Run("f = @twice" , "if @f" , "  out 'yes'" , "end" , "out (!@f)");
        Assert.Equal(new object?[] { "yes" , false } , r.Output);
    }

    [Fact]
    public void RemovingOrRedefiningFunction_KeepsValue()
    {
        var r = Run("f = @twice" , "twice =" , "out (f 4)" , "func twice" , "  param n" , "  return n * 3" , "endfunc" , "out (f 4)" , "out (twice 4)");
        Assert.Equal(new object?[] { 8L , 8L , 12L } , r.Output);
    }

    [Fact]
    public void UnknownName_IsStillError()
    {
        Assert.Contains("missing" , Error("apply missing 1").Message);
        Assert.Contains("missing" , Error("f = @missing").Message);
    }

    [Fact]
    public void Throw_FunctionValue()
    {
        var r = Run("func thrower" , "  throw @thrower" , "endfunc" ,
            "try" , "  thrower" , "catch e" , "  out (@e == @thrower)" , "tried");
        Assert.Equal(new object?[] { true } , r.Output);
    }

    //──────── 클로저와 구조체 ────────

    [Fact]
    public void Closure_KeepsDefiningScope()
    {
        var r = Run(
            "func make_adder" , "  param n" , "  func add_n" , "    param x" , "    return x + n" , "  endfunc" , "  return @add_n" , "endfunc" ,
            "add5 = make_adder 5" , "add7 = make_adder 7" ,
            "out (add5 10)" , "out (add7 10)" , "out (add5 1)" , "out (@add5 == @add7)");
        Assert.Equal(new object?[] { 15L , 17L , 6L , false } , r.Output);
    }

    [Fact]
    public void Closure_SharesOuterVariable()
    {
        var r = Run(
            "func make_counter" , "  count = 0" , "  func next" , "    count += 1" , "    return count" , "  endfunc" , "  return @next" , "endfunc" ,
            "a = make_counter" , "b = make_counter" , "a" , "a" , "out (a)" , "out (b)");
        Assert.Equal(new object?[] { 3L , 1L } , r.Output);
    }

    static readonly string[] Counter = {
        "struct counter",
        "  n = 0",
        "  func inc",
        "    n += 1",
        "    return n",
        "  endfunc",
        "  handler = @inc",
        "  all = list @inc",
        "endstruct",
    };

    [Fact]
    public void StructMethodValue_IsBoundToInstance()
    {
        var r = Run(Counter.Concat(new[] {
            "c = counter" , "inc = @c.inc" , "inc" , "inc" , "out c.n" ,
            //꺼낸 값은 복사되지 않으므로 복사한 뒤에도 원래 c에 묶여 있음
            "d = c" , "inc" , "out c.n" , "out d.n" ,
        }).ToArray());
        Assert.Equal(new object?[] { 2L , 3L , 2L } , r.Output);
    }

    [Theory]
    [InlineData(false , false)]
    [InlineData(true , false)]
    [InlineData(false , true)]
    [InlineData(true , true)]
    public void StructCopy_RebindsSelfBoundFunctionValues(bool escape , bool inline)
    {
        var r = RunOptimized(escape , inline , Counter.Concat(new[] {
            "c = counter" , "c.handler" , "c.handler" , "out c.n" ,
            "h = c.all 0" , "h" , "out c.n" ,
            "d = c" , "d.handler" , "g = d.all 0" , "g" , "out c.n" , "out d.n" ,
            "out (@d.handler == @d.inc)" , "out (@d.handler == @c.inc)" ,
            "out (c == d)" , "d.n = c.n" , "out (c == d)" ,
        }).ToArray());
        Assert.Equal(new object?[] { 2L , 3L , 3L , 5L , true , false , false , true } , r.Output);
    }

    [Fact]
    public void StructField_HoldingOutsideFunction_IsNotRebound()
    {
        var r = Run("struct holder" , "  param f" , "endstruct" ,
            "x = holder twice" , "y = x" , "out (x == y)" , "out (@x.f == @y.f)" , "out (x.f 4)" , "out (string x)");
        Assert.Equal(new object?[] { true , true , 8L , "holder { f = func twice }" } , r.Output);
    }

    //──────── 함수를 받는 내장 함수 ────────

    static readonly string[] Words = {
        "words = list 'banana' 'kiwi' 'apple' 'fig' 'cherry'",
        "func by_length",
        "  param a",
        "  param b",
        "  return (length a) - (length b)",
        "endfunc",
        "func shorter",
        "  param a",
        "  param b",
        "  return (length a) < (length b)",
        "endfunc",
    };

    static object? Joined(string expression , params string[] lines) =>
        Run(Words.Concat(lines).Append($"out (list.join {expression} ',')").ToArray()).Output.Single();

    [Fact]
    public void Sort_WithNumberComparer_IsStable()
    {
        Assert.Equal("fig,kiwi,apple,banana,cherry" , Joined("words" , "array.sort words by_length"));
        Assert.Equal("banana,cherry,apple,kiwi,fig" , Joined("words" , "array.sort words by_length true"));
    }

    [Fact]
    public void Sort_WithBoolComparer()
    {
        Assert.Equal("fig,kiwi,apple,banana,cherry" , Joined("words" , "list.sort words shorter"));
        Assert.Equal("banana,cherry,apple,kiwi,fig" , Joined("words" , "list.sort words shorter true"));
    }

    [Fact]
    public void Sort_WithBuiltinComparer()
    {
        Assert.Equal("apple,banana,cherry,fig,kiwi" , Joined("words" , "array.sort words string.compare"));
    }

    [Fact]
    public void Sort_ReturnsSameCollection_AndKeepsElementType()
    {
        var r = Run("func desc" , "  param a" , "  param b" , "  return b - a" , "endfunc" ,
            "a = array 3 1 2" , "b = array.sort a desc" , "out (list.join a ',')" , "out (@a == @b)" , "return a");
        Assert.Equal(new object?[] { "3,2,1" , true } , r.Output);
        Assert.IsType<long[]>(r.Result);
    }

    [Fact]
    public void Sort_WithoutFunction_IsUnchanged()
    {
        //두번째 인자가 함수가 아니라면 지금까지처럼 참/거짓 (내림차순)
        var r = Run("a = list 3 1 2" , "array.sort a 1" , "out (list.join a ',')" , "array.sort a false" , "out (list.join a ',')");
        Assert.Equal(new object?[] { "3,2,1" , "1,2,3" } , r.Output);
    }

    [Theory]
    [InlineData("return null")]
    [InlineData("return 'x'")]
    [InlineData("return math.nan")]
    public void Sort_InvalidComparerResult_IsCatchableError(string body)
    {
        var r = Run("func bad" , "  param a" , "  param b" , "  " + body , "endfunc" ,
            "try" , "  array.sort (list 2 1) bad" , "catch e" , "  out e" , "tried");
        Assert.Contains("비교 함수" , (string)r.Output.Single()!);
    }

    [Fact]
    public void Sort_ComparerChangingLength_IsError()
    {
        var r = Run("l = list 3 1 2" , "func grow" , "  param a" , "  param b" , "  list.push l 0" , "  return a - b" , "endfunc" ,
            "try" , "  array.sort l grow" , "catch e" , "  out e" , "tried");
        Assert.Contains("길이가 바뀌었습니다" , (string)r.Output.Single()!);
    }

    [Fact]
    public void Sort_ComparerError_Propagates()
    {
        var r = Run("func boom" , "  param a" , "  param b" , "  throw 'boom'" , "endfunc" ,
            "try" , "  array.sort (list 2 1) boom" , "catch e" , "  out e" , "tried");
        Assert.Equal(new object?[] { "boom" } , r.Output);
    }

    [Fact]
    public void Map_InfersElementType()
    {
        var r = Run("func sq" , "  param x" , "  return x * x" , "endfunc" ,
            "a = array.map (array 1 2 3) sq" , "b = array.map (array 1.5 2.5) int" , "c = list.map (list 'a' 'bb') length" ,
            "d = array.map (array 1 2) string" , "e = list.map (list) sq" ,
            "return list a b c d e");
        var results = Assert.IsType<List<object>>(r.Result);
        Assert.Equal(new long[] { 1 , 4 , 9 } , Assert.IsType<long[]>(results[0]));
        Assert.Equal(new long[] { 1 , 2 } , Assert.IsType<long[]>(results[1]));
        Assert.Equal(new List<long> { 1 , 2 } , Assert.IsType<List<long>>(results[2]));
        Assert.Equal(new[] { "1" , "2" } , Assert.IsType<string[]>(results[3]));
        Assert.Empty(Assert.IsType<List<object>>(results[4]));
    }

    [Fact]
    public void Map_WithStructConstructor()
    {
        var r = Run("struct pt" , "  param x" , "endstruct" , "ps = array.map (array 1 2) pt" , "out (string ps)" , "ps 0 (pt 9)" , "out (string ps)");
        Assert.Equal(new object?[] { "[pt { x = 1 }, pt { x = 2 }]" , "[pt { x = 9 }, pt { x = 2 }]" } , r.Output);
    }

    [Fact]
    public void Map_CallsInOrder_WithSnapshot()
    {
        //함수가 원래 리스트를 바꿔도 넘기는 원소는 바뀌지 않음 (for와 같음)
        var r = Run("l = list 1 2 3" , "func f" , "  param x" , "  out x" , "  list.push l 0" , "  return x" , "endfunc" ,
            "m = array.map l f" , "out (length l)" , "out (length m)");
        Assert.Equal(new object?[] { 1L , 2L , 3L , 6L , 3L } , r.Output);
    }

    [Fact]
    public void Filter_KeepsElementType()
    {
        var r = Run("func odd" , "  param x" , "  return x % 2 == 1" , "endfunc" ,
            "func short" , "  param s" , "  return (length s) < 2" , "endfunc" ,
            "a = array.filter (array.range 6) odd" , "b = list.filter (list 'a' 'bb' 'c') short" , "return list a b");
        var results = Assert.IsType<List<object>>(r.Result);
        Assert.Equal(new long[] { 1 , 3 , 5 } , Assert.IsType<long[]>(results[0]));
        Assert.Equal(new List<string> { "a" , "c" } , Assert.IsType<List<string>>(results[1]));
    }

    [Fact]
    public void MapFilter_RequireFunction()
    {
        Assert.Contains("함수가 아닙니다" , Error("array.map (array 1) 5").Message);
        Assert.Contains("함수가 필요합니다" , Error("array.filter (array 1)").Message);
        Assert.Contains("배열/리스트" , Error("array.map 5 twice").Message);
    }

    [Fact]
    public void NestedBuiltinCalls_UseFunctionValues()
    {
        var r = Run("func sum_lengths" , "  param l" , "  return array.sum (array.map l length)" , "endfunc" ,
            "out (array.map (list (list 'a' 'bb') (list 'ccc')) sum_lengths)");
        Assert.Equal(new List<long> { 3 , 3 } , Assert.IsType<List<long>>(r.Output.Single()));
    }

    //──────── C# 프로그램 ────────

    [Fact]
    public void Host_ReceivesFunctionValue_AndExecutes()
    {
        Runtime runtime = Script.NewRuntime();
        List<object?> output = new();
        runtime.AddFunction("out" , args => { output.Add(args[0]); return null; });
        runtime.AddFunction("repeat.call" , args => {
            FunctionInterface callback = (FunctionInterface)args[0]!;
            for (long i = 0 ; i < (long)args[1]! ; i++)
                callback.Execute(i);
            return null;
        });
        FunctionInterface? kept = null;
        runtime.AddFunction("keep" , args => { kept = (FunctionInterface)args[0]!; return null; });
        Interpreter interpreter = runtime.Create(new[] {
            "total = 0" ,
            "func add_total" , "  param i" , "  total += i" , "  out i" , "endfunc" ,
            "repeat.call add_total 3" ,
            "keep add_total" ,
            "return total" ,
        });
        Assert.Equal(3L , interpreter.Run());
        Assert.Equal(new object?[] { 0L , 1L , 2L } , output);
        //실행이 끝난 뒤에도 C#에서 호출할수 있음 (만든 인터프리터에서 실행)
        kept!.Execute(10L);
        Assert.Equal(13L , interpreter.ExecuteLine("total"));
        Assert.Equal(new object?[] { 0L , 1L , 2L , 10L } , output);
        Assert.Equal("func add_total" , kept.ToString());
    }

    [Fact]
    public void Host_NativeFunctionValue_HasName()
    {
        Runtime runtime = Script.NewRuntime();
        runtime.AddFunction("host.answer" , args => 42L);
        object? result = runtime.Create(new[] { "return @host.answer" }).Run();
        FunctionInterface function = Assert.IsAssignableFrom<FunctionInterface>(result);
        Assert.Equal("func host.answer" , function.ToString());
        Assert.Equal(42L , function.Execute());
    }

    //──────── 제한 ────────

    [Fact]
    public void RecursionThroughValues_HitsCallDepthLimit()
    {
        Assert.ThrowsAny<JyunoException>(() => Run("func rec" , "  param f" , "  return f f" , "endfunc" , "rec rec"));
        Assert.ThrowsAny<JyunoException>(() => Run("func cmp" , "  param a" , "  param b" , "  array.sort (list 2 1) cmp" , "  return a - b" , "endfunc" , "array.sort (list 2 1) cmp"));
    }

    [Fact]
    public void Map_RespectsMemoryLimit()
    {
        Interpreter interpreter = new Runtime().Create(new[] {
            "func big" , "  param i" , "  return mul 'x' 100000" , "endfunc" ,
            "r = array.map (array.range 2000) big" ,
        });
        interpreter.MemoryLimit = 32 * 1024 * 1024;
        JyunoException error = Assert.ThrowsAny<JyunoException>(() => interpreter.Run());
        Assert.Contains("메모리 한도" , error.Message);
    }

    [Fact]
    public void Ttl_StopsComparer()
    {
        var r = Run("func slow" , "  param a" , "  param b" , "  while true" , "  end" , "endfunc" ,
            "ttl 0.1" , "  array.sort (list 2 1) slow" , "  out 'unreachable'" , "endttl" , "out 'after'");
        Assert.Equal(new object?[] { "after" } , r.Output);
    }

    //──────── 코드 분석 ────────

    [Fact]
    public void Analysis_MarksReferences()
    {
        var a = ScriptAnalysis.Analyze(new[] { "apply twice 3" , "f = @twice" , "g = apply @f 1" });
        var s = a.Root!.Statements;
        var call = Assert.IsType<CallExpression>(Assert.IsType<ExpressionStatement>(s[0]).Expression);
        var plain = Assert.IsType<VariableExpression>(call.Arguments[0]);
        Assert.Equal(("twice" , false) , (plain.Name , plain.IsReference));
        var assign = Assert.IsType<AssignExpression>(Assert.IsType<ExpressionStatement>(s[1]).Expression);
        var at = Assert.IsType<VariableExpression>(assign.Value);
        Assert.Equal(("twice" , true) , (at.Name , at.IsReference));
        var inner = Assert.IsType<CallExpression>(Assert.IsType<AssignExpression>(Assert.IsType<ExpressionStatement>(s[2]).Expression).Value);
        Assert.Equal(2 , inner.Arguments.Count);
        Assert.True(Assert.IsType<VariableExpression>(inner.Arguments[0]).IsReference);
        Assert.Equal(1L , Assert.IsType<ConstantExpression>(inner.Arguments[1]).Value);
    }

    [Fact]
    public void Analysis_ReferenceInOperatorAndKeyword()
    {
        var a = ScriptAnalysis.Analyze(new[] { "x = @f == @g" , "return @f" , "if @f" , "end" });
        var s = a.Root!.Statements;
        var equal = Assert.IsType<BinaryExpression>(Assert.IsType<AssignExpression>(Assert.IsType<ExpressionStatement>(s[0]).Expression).Value);
        Assert.True(Assert.IsType<VariableExpression>(equal.Left).IsReference);
        Assert.True(Assert.IsType<VariableExpression>(equal.Right).IsReference);
        Assert.True(Assert.IsType<VariableExpression>(Assert.Single(s[1].Arguments)).IsReference);
        Assert.True(Assert.IsType<VariableExpression>(Assert.Single(s[2].Arguments)).IsReference);
    }

    [Fact]
    public void NativeJs_ReportsFunctionValues()
    {
        var globals = Script.NewRuntime().GetGlobals();
        var errors = ScriptAnalysis.Analyze(Common.Concat(new[] {
            "x = 5" ,
            "apply twice 3" ,        //함수 이름을 인자로
            "f = @twice" ,           //@함수
            "y = @x" ,               //@변수는 괜찮음
            "out x" ,                //변수는 괜찮음
            "l = array.map (list 1) string" , //내장 함수
            "func g" , "  param twice" , "  out twice" , "endfunc" , //파라미터가 가린 이름은 변수
        }).ToArray()).CheckNativeJs(globals);
        int line(string code) => Common.Length + Array.IndexOf(new[] { "x = 5" , "apply twice 3" , "f = @twice" , "y = @x" , "out x" , "l = array.map (list 1) string" } , code);
        Assert.Equal(new[] { line("apply twice 3") , line("f = @twice") , line("l = array.map (list 1) string") } , errors.Select(e => e.Line).ToArray());
        Assert.All(errors , e => Assert.Contains("값으로 쓸수 없습니다" , e.Message));
    }
}
