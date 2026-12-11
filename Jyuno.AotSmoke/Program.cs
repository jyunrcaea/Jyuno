using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Jyuno.AotSmoke;

// NativeAOT 스모크 테스트: Generator가 만든 C#(Generated/)을 실행해서 기대 출력(.out)과 비교
// 실패한 스크립트가 있으면 종료 코드 1
Console.WriteLine($"{RuntimeInformation.RuntimeIdentifier}, 동적 코드 {(RuntimeFeature.IsDynamicCodeSupported ? "지원 (NativeAOT가 아님)" : "없음 (NativeAOT)")}");
int failed = 0;
foreach (var (name , run) in Table.All.OrderBy(p => p.Key , StringComparer.Ordinal))
{
    string expected = read(name);
    var output = new StringWriter();
    string actual;
    try
    {
        run(SmokeHost.NewRuntime(output) , CancellationToken.None);
        actual = normalize(output.ToString());
    }
    catch (Exception e)
    {
        actual = normalize(output.ToString()) + "\n[예외] " + e;
    }
    if (actual == expected)
    {
        Console.WriteLine($"ok   {name}");
        continue;
    }
    failed++;
    Console.WriteLine($"FAIL {name}");
    var a = actual.Split('\n');
    var b = expected.Split('\n');
    int line = Enumerable.Range(0 , Math.Max(a.Length , b.Length)).First(i => i >= a.Length || i >= b.Length || a[i] != b[i]);
    Console.WriteLine($"     {line + 1}번째 줄부터 다름");
    Console.WriteLine($"     기대: {(line < b.Length ? b[line] : "(끝)")}");
    Console.WriteLine($"     실제: {string.Join("\n           " , a.Skip(line).Take(5))}");
}
Console.WriteLine($"{Table.All.Count - failed}/{Table.All.Count} 통과");
return failed == 0 && Table.All.Count > 0 ? 0 : 1;

static string normalize(string s) => s.Replace("\r\n" , "\n");

static string read(string name)
{
    using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name + ".out")
        ?? throw new InvalidOperationException($"기대 출력 {name}.out이 없습니다.");
    return normalize(new StreamReader(stream).ReadToEnd());
}
