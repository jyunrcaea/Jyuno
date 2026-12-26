namespace Jyuno.Tests;

/// <summary>스크립트를 네 실행 방식(Interpret, JIT, AOT, Native JS)으로 돌려서 결과가 같은지 확인하는 도우미</summary>
static class J
{
    public static readonly ExecutionMode[] Modes = { ExecutionMode.Interpret , ExecutionMode.Jit };

    public static TheoryData<ExecutionMode> ModeData => new() { ExecutionMode.Interpret , ExecutionMode.Jit };

    public static Runtime NewRuntime(TextWriter? output = null , string input = "")
    {
        var rt = new Runtime().AddLibrary(JyunoLibrary.Default);
        rt.Out = output ?? new StringWriter();
        rt.In = new StringReader(input);
        return rt;
    }

    public static string Normalize(string s) => s.Replace("\r\n" , "\n");

    public static (string output, object? result) Run(string code , ExecutionMode mode , Action<Runtime>? setup = null , string? file = null , string input = "")
    {
        var sw = new StringWriter();
        var rt = NewRuntime(sw , input);
        setup?.Invoke(rt);
        var result = rt.Compile(code , file , mode).Run();
        return (Normalize(sw.ToString()), result);
    }

    /// <summary>AOT(Native C#): C# 코드로 바꾸고 컴파일해서 실행</summary>
    public static (string output, object? result) RunAot(string code , Action<Runtime>? setup = null , string? file = null , string input = "")
    {
        var sw = new StringWriter();
        var rt = NewRuntime(sw , input);
        setup?.Invoke(rt);
        var result = AotCompiler.Run(rt , code , file);
        return (Normalize(sw.ToString()), result);
    }

    /// <summary>Native JS: JavaScript로 바꿔서 Node.js로 실행 (만들수 없거나 Node.js가 없으면 null)</summary>
    public static JsRunner.Result? RunJs(string code , Action<Runtime>? setup = null , string? file = null , string input = "")
    {
        var rt = NewRuntime();
        setup?.Invoke(rt);
        var js = JsRunner.Generate(rt , code , file);
        return js is null ? null : JsRunner.Run(js , input);
    }

    /// <summary>Native JS의 출력과 결과(보이는 모양)가 Interpret와 같은지</summary>
    static void sameJs((string output, object? result) a , string code , Action<Runtime>? setup , string? file , string input)
    {
        var js = RunJs(code , setup , file , input);
        if (js is null)
            return;
        Assert.Equal("ok" , js.Status + (js.Status == "ok" ? "" : ": " + js.Message + " (" + js.Line + ")"));
        Assert.Equal(a.output , js.Output);
        Assert.Equal(Execution.Values.Show(a.result) , js.Text);
    }

    /// <summary>네 방식의 출력과 결과가 같으면 그 출력</summary>
    public static string Output(string code , Action<Runtime>? setup = null , string? file = null , string input = "")
    {
        var a = Run(code , ExecutionMode.Interpret , setup , file , input);
        var b = Run(code , ExecutionMode.Jit , setup , file , input);
        Assert.Equal(a.output , b.output);
        Assert.Equal(a.result , b.result);
        var c = RunAot(code , setup , file , input);
        Assert.Equal(a.output , c.output);
        Assert.Equal(a.result , c.result);
        sameJs(a , code , setup , file , input);
        return a.output;
    }

    public static void Prints(string expected , string code , Action<Runtime>? setup = null) =>
        Assert.Equal(Normalize(expected) , Output(code , setup));

    /// <summary>한 줄씩 출력한 것 (줄 끝 없이 이어붙임)</summary>
    public static void Lines(string code , params string[] lines) =>
        Assert.Equal(string.Concat(lines.Select(l => l + "\n")) , Output(code));

    /// <summary>런타임 설정을 바꾸고 한 줄씩 출력한 것</summary>
    public static void LinesWith(Action<Runtime> setup , string code , params string[] lines) =>
        Assert.Equal(string.Concat(lines.Select(l => l + "\n")) , Output(code , setup));

    /// <summary>형변환 옵션: 관대 (C 계열의 넓은 암묵적 형변환)</summary>
    public static readonly Action<Runtime> Lenient = rt => rt.Conversion = ConversionMode.Lenient;
    /// <summary>형변환 옵션: 엄격 (타입이 다른 숫자는 형변환을 적음)</summary>
    public static readonly Action<Runtime> Strict = rt => rt.Conversion = ConversionMode.Strict;

    /// <summary>런타임 설정을 바꾸고 컴파일 오류 메시지에 이 글이 들어있음</summary>
    public static void CompileErrorContains(Action<Runtime> setup , string code , string text)
    {
        var e = CompileError(code , setup);
        Assert.Contains(text , e.Message);
    }

    public static object? Result(string code , Action<Runtime>? setup = null)
    {
        var a = Run(code , ExecutionMode.Interpret , setup);
        var b = Run(code , ExecutionMode.Jit , setup);
        Assert.Equal(a.result , b.result);
        Assert.Equal(a.output , b.output);
        var c = RunAot(code , setup);
        Assert.Equal(a.result , c.result);
        Assert.Equal(a.output , c.output);
        sameJs(a , code , setup , null , "");
        return a.result;
    }

    public static JyunoCompileException CompileError(string code , Action<Runtime>? setup = null)
    {
        var rt = NewRuntime();
        setup?.Invoke(rt);
        return Assert.Throws<JyunoCompileException>(() => rt.Compile(code));
    }

    /// <summary>컴파일 오류 메시지에 이 글이 들어있음</summary>
    public static void CompileErrorContains(string code , string text)
    {
        var e = CompileError(code);
        Assert.Contains(text , e.Message);
    }

    /// <summary>AOT(Native C#)를 만들 때의 컴파일 오류</summary>
    public static JyunoCompileException AotCompileError(string code , Action<Runtime>? setup = null)
    {
        var rt = NewRuntime();
        setup?.Invoke(rt);
        return Assert.Throws<JyunoCompileException>(() => rt.GenerateCSharp(code));
    }

    /// <summary>네 방식 모두 같은 예외 (메시지와 줄도 같음)</summary>
    /// <param name="aot">AOT에서도 실행 (잘못된 상수 계산은 AOT에서 컴파일 오류라서 실행할수 없음)</param>
    public static TException Throws<TException>(string code , Action<Runtime>? setup = null , bool aot = true) where TException : Exception
    {
        TException? first = null;
        var runs = Modes.Select(mode => (Func<object>)(() => Run(code , mode , setup)));
        if (aot)
            runs = runs.Append(() => RunAot(code , setup));
        foreach (var run in runs)
        {
            var e = Assert.Throws<TException>(run);
            if (first is null)
                first = e;
            else
            {
                Assert.Equal(first.Message , e.Message);
                if (first is JyunoException a && e is JyunoException b)
                {
                    Assert.Equal(a.Line , b.Line);
                    Assert.Equal(a.Code , b.Code);
                }
            }
        }
        if (first is JyunoException j && RunJs(code , setup) is { } js)
        {
            Assert.NotEqual("ok" , js.Status);
            Assert.Equal(first.Message , js.Message);
            Assert.Equal(j.Line , js.Line);
            Assert.Equal(j.Code.ToString() , js.Code);
        }
        return first!;
    }
}
