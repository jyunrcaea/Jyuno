using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Jyuno.Tests;

/// <summary>Native JS로 만든 코드를 Node.js로 실행하는 도우미 (Node.js가 없으면 건너뜀)</summary>
static class JsRunner
{
    public sealed record Result(string Output , string Status , string? Text , string? Message , int Line , string? File , long Memory = 0 , string? Code = null);

    static readonly Lazy<string?> node = new(find);
    static readonly string dir = Path.Combine(Path.GetTempPath() , "jyuno-js-tests-" + Environment.ProcessId);

    /// <summary>Node.js 실행 파일 (JYUNO_NODE 환경 변수, 아니면 PATH의 node). JYUNO_NODE를 정했는데 실행할수 없으면 테스트 실패</summary>
    public static string? Node => node.Value;

    static string? find()
    {
        var env = Environment.GetEnvironmentVariable("JYUNO_NODE");
        if (!string.IsNullOrEmpty(env))
            return run(env) ? env : throw new InvalidOperationException($"JYUNO_NODE의 '{env}'을(를) 실행할수 없습니다.");
        foreach (var candidate in new[] { "node" , "/opt/node22/bin/node" })
            if (run(candidate))
                return candidate;
        return null;
    }

    static bool run(string candidate)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(candidate , "--version") { RedirectStandardOutput = true , UseShellExecute = false });
            if (p is null)
                return false;
            p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // 만든 파일을 require로 읽고 입력을 StringReader처럼 줄씩 넘김
    const string driver = """
        const fs = require('fs');
        const P = require(process.argv[2]);
        const input = fs.readFileSync(process.argv[3], 'utf8');
        let pos = 0, out = '';
        const readLine = () => {
            if (pos >= input.length) return null;
            let i = pos;
            while (i < input.length && input[i] !== '\n' && input[i] !== '\r') i++;
            const line = input.slice(pos, i);
            pos = i < input.length && input[i] === '\r' && input[i + 1] === '\n' ? i + 2 : i + 1;
            return line;
        };
        const r = P.run({ write: (t) => { out += t; }, readLine });
        process.stdout.write(JSON.stringify({ output: out, status: r.status, text: r.text ?? null, message: r.message ?? null, line: r.line ?? 0, file: r.file ?? null, memory: r.memory ?? 0, code: r.code ?? null }));
        """;

    /// <summary>JavaScript로 만들 수 있으면 만듦 (Native JS가 지원하지 않는 기능이나 호스트 함수를 쓰면 null)</summary>
    public static string? Generate(Runtime runtime , string code , string? file)
    {
        if (Node is null)
            return null;
        string js;
        try
        {
            js = runtime.GenerateJavaScript(code , file , new JavaScriptOptions { Node = false });
        }
        catch (JyunoException e) when (e.Message.StartsWith("Native JS에서는" , StringComparison.Ordinal))
        {
            trace("skip: " + e.Message);
            return null;
        }
        trace(js.Contains("$.host(" , StringComparison.Ordinal) ? "skip: host" : "run");
        return js.Contains("$.host(" , StringComparison.Ordinal) ? null : js;
    }

    // 테스트가 동시에 돌므로 한번만 씀
    static readonly Lazy<string> driverPath = new(() => {
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir , "driver.js");
        File.WriteAllText(path , driver);
        return path;
    });

    /// <summary>호스트 함수를 넣어서 실행하고 출력을 돌려줌 (Node.js가 없으면 null)</summary>
    /// <param name="js"><see cref="JavaScriptOptions.Node"/>를 끄고 만든 코드</param>
    /// <param name="host">host에 넣을 JavaScript 객체</param>
    public static string? RunWithHost(string js , string host)
    {
        if (Node is null)
            return null;
        var folder = Path.Combine(Path.GetTempPath() , "jyuno-js-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder , "p.js") , js);
            File.WriteAllText(Path.Combine(folder , "main.js") , "const P = require('./p.js');\nlet out = '';\nconst r = P.run({ write: (t) => { out += t; }, readLine: () => null, host: "
                + host + " });\nprocess.stdout.write(r.status === 'ok' ? out : r.status + ': ' + r.message + '\\n' + out);\n");
            var psi = new ProcessStartInfo(Node , "main.js") { WorkingDirectory = folder , RedirectStandardOutput = true , UseShellExecute = false , StandardOutputEncoding = Encoding.UTF8 };
            using var p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return output;
        }
        finally
        {
            Directory.Delete(folder , true);
        }
    }

    public static Result Run(string js , string input = "")
    {
        string driverFile = driverPath.Value;
        string id = Guid.NewGuid().ToString("N");
        string script = Path.Combine(dir , id + ".js"), inputFile = Path.Combine(dir , id + ".txt");
        File.WriteAllText(script , js);
        File.WriteAllText(inputFile , input);
        try
        {
            var psi = new ProcessStartInfo(Node! , $"\"{driverFile}\" \"{script}\" \"{inputFile}\"") {
                RedirectStandardOutput = true , RedirectStandardError = true , UseShellExecute = false ,
                StandardOutputEncoding = Encoding.UTF8 , StandardErrorEncoding = Encoding.UTF8
            };
            using var p = Process.Start(psi)!;
            var stderr = p.StandardError.ReadToEndAsync();
            string stdout = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            if (p.ExitCode != 0)
                throw new InvalidOperationException($"node가 실패했습니다 ({p.ExitCode}):\n{stderr.Result}\n\n{numbered(js)}");
            var doc = JsonDocument.Parse(stdout).RootElement;
            string? str(string name) => doc.GetProperty(name).ValueKind == JsonValueKind.Null ? null : doc.GetProperty(name).GetString();
            return new Result(str("output")! , str("status")! , str("text") , str("message") , doc.GetProperty("line").GetInt32() , str("file") , doc.GetProperty("memory").GetInt64() , str("code"));
        }
        finally
        {
            File.Delete(script);
            File.Delete(inputFile);
        }
    }

    static void trace(string what)
    {
        if (Environment.GetEnvironmentVariable("JYUNO_JS_TRACE") is string f && f.Length > 0)
            lock (dir)
                File.AppendAllText(f , what + "\n");
    }

    static string numbered(string js)
    {
        var lines = js.Split('\n');
        int start = Array.FindIndex(lines , l => l.StartsWith("const $c" , StringComparison.Ordinal));
        return string.Join("\n" , lines.Select((l , i) => $"{i + 1,5}: {l}").Skip(Math.Max(0 , start)));
    }
}
