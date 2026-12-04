# Jyuno

Jyuno is a small, lightweight language for adding safe plugin (scripting) support to C# programs.  
[Website & Playground](https://jyunrcaea.github.io/JyunoWeb) · [GitHub](https://github.com/jyunrcaea/Jyuno)

> **Jyuno 2.0 (preview).** The syntax and the C# API differ from 1.x. Use the 1.x versions for 1.x scripts.

## Why a new language?
Running Python (IronPython) or C# modules from your program gives scripts full access to files and the network.
A Jyuno script can only call the functions your program gives it, so if you never give it file functions, it cannot touch files.
Imports are disabled unless the host allows them.

## The language
Braces, namespaces, .NET primitive types and .NET-style library names, with type inference: you may omit types,
but type errors are reported before the script runs.

```
using Jyuno

auto Add2, x, y {
    return x + y
}

int total = 0
for i in Array.Range 10 {
    if i % 2 == 0 {
        total += Add2 i 1
    }
}
Console.WriteLine total
```

Calls are `F a b` (no parentheses or commas), a function value is `:F`, and a lambda is `{ x => x * 2 }`.
Library functions can be called as members: `s.Trim`, `xs.Add 4`. Scripts can start threads with `Jyuno.Thread { }`
(opt-in through `JyunoLibrary.Thread`), and `yield { }` / `lock { }` mark where a thread may be paused or stopped and what runs under a lock.
See the [language document](https://github.com/jyunrcaea/Jyuno/blob/next/Language/README.md) (in Korean).

## Usage
```cs
using Jyuno;

var runtime = new Runtime();
runtime.AddLibrary(JyunoLibrary.Default);                 // Console, Math, Random, Time (Jyuno.Wait)
runtime.AddFunction("Game.Spawn" , (string name , int count) => world.Spawn(name , count));
runtime.AddProperty("Game.Score" , () => score , v => score = v);

Script script = runtime.CompileFile("main.uno");           // JyunoCompileException on syntax/name/type errors
object? result = script.Run(cancellationToken);
```

- Execution modes: `ExecutionMode.Interpret` (default; no IL generation, works where JIT is unavailable) and
  `ExecutionMode.Jit` (compiles to .NET through expression trees). Both give the same output, values, errors and line numbers.
- Errors: `JyunoCompileException`, `JyunoException` (catchable by the script), `JyunoThrownException`,
  `JyunoLimitException` (call depth; not catchable). Exceptions thrown by host functions are not catchable by the script
  and come out unchanged. Cancellation is checked in loops and calls, including inside `finally`.
- Imports: `runtime.Import = ImportPolicy.Disabled` (default), `AllowAll`, `Directories(...)`, `Custom(...)` or `Loader(...)`.
- `Script.GetFunction<TDelegate>`, `GetGlobal`, `SetGlobal`, and `Runtime.CreateRepl()` for line-by-line execution.
- Threads: `runtime.AddLibrary(JyunoLibrary.Thread)` and `runtime.MaxThreads` (default 16). When the main code ends, the remaining
  threads are asked to stop and `Run` waits for them; an error from a thread nobody joined is thrown from `Run`.
- Host types can get member calls with `[JyunoExtends(typeof(Player))]` on a static class added with `AddType`.

## Installation
```
dotnet add package Jyuno --prerelease
```
Targets .NET Standard 2.1 (.NET Core 3.0+, .NET 5-10, Mono, Unity 2021.2+) and .NET 11+.
