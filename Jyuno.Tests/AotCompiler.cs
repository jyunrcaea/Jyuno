using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Jyuno.Tests;

/// <summary>AOT(Native C#)로 만든 코드를 Roslyn으로 컴파일해서 실행하는 도우미</summary>
static class AotCompiler
{
    static readonly Lazy<MetadataReference[]> references = new(() => {
        var paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).ToList();
        paths.Add(typeof(Runtime).Assembly.Location);
        paths.Add(typeof(AotCompiler).Assembly.Location);
        return paths.Distinct().Where(File.Exists).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)).ToArray();
    });

    static readonly ConcurrentDictionary<string , MethodInfo> cache = new();
    static int count;

    /// <summary>C# 코드를 컴파일해서 Gen.Script.Run 메서드</summary>
    public static MethodInfo Compile(string source , string className = "Script")
    {
        return cache.GetOrAdd(source , cs => {
            var tree = CSharpSyntaxTree.ParseText(cs , new CSharpParseOptions(LanguageVersion.Latest));
            var compilation = CSharpCompilation.Create("JyunoAot" + Interlocked.Increment(ref count) , new[] { tree } , references.Value ,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary , optimizationLevel: OptimizationLevel.Release));
            using var ms = new MemoryStream();
            var result = compilation.Emit(ms);
            if (!result.Success)
            {
                var errors = result.Diagnostics.Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).Take(10);
                var numbered = string.Join("\n" , cs.Split('\n').Select((l , i) => $"{i + 1,4}: {l}"));
                throw new InvalidOperationException("만든 C# 코드를 컴파일할수 없습니다:\n" + string.Join("\n" , errors) + "\n\n" + numbered);
            }
            var assembly = Assembly.Load(ms.ToArray());
            return assembly.GetType("Gen." + className)!.GetMethod("Run")!;
        });
    }

    public static string Generate(Runtime runtime , string code , string? file = null) =>
        runtime.GenerateCSharp(code , file , new CSharpOptions { Namespace = "Gen" , ClassName = "Script" });

    /// <summary>만들고 컴파일해서 실행 (예외는 그대로)</summary>
    public static object? Run(Runtime runtime , string code , string? file = null , CancellationToken token = default)
    {
        var run = Compile(Generate(runtime , code , file));
        try
        {
            return run.Invoke(null , new object?[] { runtime , token });
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }
}
