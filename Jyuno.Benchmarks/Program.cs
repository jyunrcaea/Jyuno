using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Jyuno;
using Jyuno.Benchmarks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

// 사용법: Jyuno.Benchmarks [--iterations N] [--mode interpret,jit,aot] [--filter name1,name2,...] [--json] [--file a.uno,b.uno] [--memory MB] [--conversion strict|widening|lenient]
// --mode: 잴 실행 방식 (쉼표로 여럿, 기본 interpret,jit). aot는 만든 C# 코드를 Roslyn으로 미리 컴파일하고 실행만 잼
// --file: 벤치마크 세트 대신 파일들을 실행, --memory: Runtime.MemoryLimit (MB, 생략하거나 0이면 끔)
// --filter: 이름에 포함된 벤치마크만, 적은 순서대로 실행
// 각 반복마다 새 Runtime을 만들고 컴파일해서 실행한 시간(Runtime 만들기와 컴파일 포함)과, 한 번 컴파일한 Script를 다시 실행한 시간(실행만)을 잼.
// aot는 Runtime 만들기 + 실행, 실행만
int iterations = 30;
string? filter = null;
bool json = false;
string? files = null;
long memory = 0;
var conversion = ConversionMode.Widening;
string[] modes = { "interpret" , "jit" };
for (int i = 0 ; i < args.Length ; i++)
{
    // 값을 받는 옵션 뒤에 값이 없으면 사용법을 알리고 끝냄
    string value(string option)
    {
        if (i + 1 >= args.Length)
            fail($"{option} 뒤에 값이 필요합니다.");
        return args[++i];
    }
    switch (args[i])
    {
        case "--iterations":
            if (!int.TryParse(value("--iterations") , out iterations) || iterations < 1)
                fail("--iterations는 1 이상의 정수여야 합니다.");
            break;
        case "--filter": filter = value("--filter"); break;
        case "--json": json = true; break;
        case "--file": files = value("--file"); break;
        case "--memory":
            if (!long.TryParse(value("--memory") , out memory) || memory < 0)
                fail("--memory는 0 이상의 정수(MB)여야 합니다.");
            memory *= 1024 * 1024;
            break;
        case "--mode":
            modes = value("--mode").Split(',');
            if (modes.FirstOrDefault(m => m is not ("interpret" or "jit" or "aot")) is string bad)
                fail($"알수 없는 실행 방식 '{bad}'입니다. (interpret, jit, aot)");
            break;
        case "--conversion":
            if (!Enum.TryParse(value("--conversion") , ignoreCase: true , out conversion))
                fail("--conversion은 strict, widening, lenient 중 하나입니다.");
            break;
        default:
            fail($"알수 없는 옵션 '{args[i]}'입니다.");
            break;
    }
}

string config = string.Join(" " , Environment.GetEnvironmentVariables().Keys.Cast<string>()
    .Where(k => k.StartsWith("DOTNET_") && !k.StartsWith("DOTNET_CLI") && k != "DOTNET_NOLOGO" && k != "DOTNET_ROOT")
    .OrderBy(k => k).Select(k => $"{k}={Environment.GetEnvironmentVariable(k)}"));
string version = typeof(Runtime).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "";
if (!json)
    Console.WriteLine($".NET {Environment.Version}, Jyuno {version}, {(config.Length > 0 ? config : "기본 설정")}, 형변환 {conversion}, 메모리 한도 {(memory > 0 ? $"{memory / 1048576}MB" : "없음")}");

var selected = files is not null ? files.Split(',').Select(f => new Benchmarks.Bench(Path.GetFileNameWithoutExtension(f) , File.ReadAllText(f))).ToArray()
    : filter is null ? Benchmarks.All
    : filter.Split(',').SelectMany(f => Benchmarks.All.Where(b => b.Name.Contains(f))).ToArray();

Runtime newRuntime()
{
    var rt = new Runtime().AddLibrary(JyunoLibrary.Default);
    rt.MemoryLimit = memory;
    rt.Conversion = conversion;
    return rt;
}

foreach (var mode in modes)
{
    foreach (var bench in selected)
    {
        double[] total = new double[iterations];
        double[] run = new double[iterations];
        object? result = null;
        if (mode == "aot")
        {
            // 컴파일(코드 만들기 + Roslyn)은 빌드 단계에서 하는 일이므로 재지 않음: 실행만
            var main = Aot.Compile(newRuntime().GenerateCSharp(bench.Code , null , new CSharpOptions { Namespace = "Gen" , ClassName = "Script" }));
            for (int it = 0 ; it < iterations ; it++)
            {
                var sw = Stopwatch.StartNew();
                var rt = newRuntime();
                long created = sw.ElapsedTicks;
                result = main(rt , default);
                sw.Stop();
                total[it] = sw.Elapsed.TotalMilliseconds;
                run[it] = (sw.ElapsedTicks - created) * 1000.0 / Stopwatch.Frequency;
            }
        }
        else
        {
            var em = mode == "jit" ? ExecutionMode.Jit : ExecutionMode.Interpret;
            for (int it = 0 ; it < iterations ; it++)
            {
                var sw = Stopwatch.StartNew();
                var script = newRuntime().Compile(bench.Code , null , em);
                result = script.Run();
                sw.Stop();
                total[it] = sw.Elapsed.TotalMilliseconds;
            }
            var once = newRuntime().Compile(bench.Code , null , em);
            for (int it = 0 ; it < iterations ; it++)
            {
                var sw = Stopwatch.StartNew();
                result = once.Run();
                sw.Stop();
                run[it] = sw.Elapsed.TotalMilliseconds;
            }
        }
        if (json)
        {
            Console.WriteLine(JsonSerializer.Serialize(new {
                bench = bench.Name , mode , runtime = Environment.Version.ToString() , config ,
                result = result?.ToString() , total , run
            }));
            continue;
        }
        Console.WriteLine($"{mode,-9} {bench.Name,-26} 첫 실행 {total[0],8:F1} ms | 안정 상태 중앙값 {Steady(total),7:F2} ms | 실행만 {Steady(run),7:F2} ms | 결과 {result}");
    }
}

static void fail(string message)
{
    Console.Error.WriteLine(message);
    Console.Error.WriteLine("사용법: Jyuno.Benchmarks [--iterations N] [--mode interpret,jit,aot] [--filter 이름,...] [--json] [--file a.uno,b.uno] [--memory MB] [--conversion strict|widening|lenient]");
    Environment.Exit(2);
}

static double Steady(double[] times)
{
    var steady = times.Skip(Math.Min(10 , times.Length / 2)).OrderBy(t => t).ToArray();
    return steady[steady.Length / 2];
}

/// <summary>AOT(Native C#)로 만든 코드를 Roslyn으로 컴파일 (테스트의 AotCompiler와 같음)</summary>
static class Aot
{
    static int count;

    public static Func<Runtime , CancellationToken , object?> Compile(string source)
    {
        var paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).ToList();
        paths.Add(typeof(Runtime).Assembly.Location);
        var references = paths.Distinct().Where(File.Exists).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToArray();
        var tree = CSharpSyntaxTree.ParseText(source , new CSharpParseOptions(LanguageVersion.Latest));
        var compilation = CSharpCompilation.Create("JyunoBench" + Interlocked.Increment(ref count) , new[] { tree } , references ,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary , optimizationLevel: OptimizationLevel.Release));
        using var ms = new MemoryStream();
        var emitted = compilation.Emit(ms);
        if (!emitted.Success)
            throw new InvalidOperationException("만든 C# 코드를 컴파일할수 없습니다:\n" + string.Join("\n" , emitted.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(10)));
        var method = Assembly.Load(ms.ToArray()).GetType("Gen.Script")!.GetMethod("Run")!;
        return method.CreateDelegate<Func<Runtime , CancellationToken , object?>>();
    }
}
