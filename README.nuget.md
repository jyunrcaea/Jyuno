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

auto Add2 { x, y =>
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
Everything after a function name is an argument, so `F -5` passes -5 and `F x -1` passes two arguments (`F x - 1` subtracts).
Interpolated strings are `$"{name}: {x:F2}"`, and a constant after a parameter name is its default value: `int Area { int w 1, int h 2 => w * h }`.
A function is declared as `long Mul { int x, long y => ... }` and is hoisted; `auto f = { ... }` assigns a lambda and is not.
Scripts can overload operators for their own types: `Vec2 operator+ { Vec2 a, Vec2 b => ... }`. The library uses them too: `Contains`, `IndexOf` and dictionary
keys call a declared `==` (keys also need `int GetHashCode { => ... }`), sorting calls `<`, and printing calls `string ToString { => ... }`.
Integer overflow is an error unless the code is inside `unchecked { }`, and reading a variable that may not have a value yet is a compile error.
Arrays are written `int[]`: `int[10]` or `int[] n` creates one, `[1, 2, 3]` is a collection expression (an array unless the target type is a list or set),
`xs[1..^2]` slices, `[1, ...xs]` spreads, and the `Array` module has every F# `Array` function in PascalCase (`Array.Map`, `Array.Fold`, `xs.SortBy f`).
Library functions can be called as members: `s.Trim`, `xs.Add 4`. Scripts can start threads with `Jyuno.Thread { }`
(opt-in through `JyunoLibrary.Thread`), and `yield { }` / `lock { }` mark where a thread may be paused or stopped and what runs under a lock.
Scripts can declare classes, structs and interfaces: the body is the constructor (`class Animal { sound => ... }`), `base = Animal "meow"` inherits,
class methods are virtual, structs are copied like C# structs, and `a -> Cat` casts (null on failure).
Members are public unless marked `private`; properties are `int Day, get { day }, private set { x => day = x }` and an indexer is `bool this[], get { i => ... }, set { i, v => ... }`.
A body that is a single expression returns it without `return`: `auto Twice { x => x * 2 }`.
Values fixed at compile time: a parameter marked `constexpr` only accepts constants (`auto addconst { constexpr int x, constexpr y => x + y }`),
`constexpr fibo = [0, 1, 1, 2]` is a constant collection (`fibo[3]` is a constant too, and storing it in a variable copies it),
and `enum Num { One = 1, 4 = Four }` groups named constants of any primitive type (`base = int` restricts them).
`switch x [ 1 => "one", 2 => "two", "more" ]` is an expression or a statement (`1 { ... }` for a block, `1 => continue` to share the next case).
Functions and types can be generic: `T Max<INumber T> { T a, T b => a > b ? a : b }`, `class Box<T> { ... }`. Type arguments are inferred at the call
(`Max 1 2.5` is `double`) or written after the name (`Max<int> a b`), and constraints go inside the angle brackets (`<IEnumerable T, struct U, class V>`, no `where`).
The .NET 7+ generic math interfaces (`INumberBase`, `INumber`, `IBinaryInteger`, ...) work as constraints in the netstandard2.1 build too.
Each type argument is checked separately, like `auto` functions; AOT generates one method or class per type argument and Native JS shares the code of instances that differ only in type.
Implicit numeric conversions follow `runtime.Conversion`: `Widening` (default) allows only C#'s widening conversions (`int` → `long`, `int` → `double`, `char` → `int`),
`Strict` requires a cast for every conversion between different numeric types (`(long)i + l`), and `Lenient` converts like the C family
(`int i = someLong` truncates, `bool on = 2` is true, `if count { }` tests `count != 0`, `true + 1` is 2). The same option is used when generating AOT and Native JS code.
The standard library has dictionaries (`["a": 1]`), sets, queues, stacks and priority queues, an unbounded `bigint` (`10n`),
Json (`Json.Parse`, `Json.Stringify`, and `Json.Deserialize` that reads into the declared type), `DateTime`/`TimeSpan`/`Stopwatch`,
`String.Format`, `StringBuilder`, a seeded `Random.New 42` that gives the same sequence in every mode, Base64 and SHA-256.
See the [language document](https://github.com/jyunrcaea/Jyuno/blob/next/Language/README.md) (in Korean).

## Usage
```cs
using Jyuno;

var runtime = Runtime.CreateSandboxed();                  // for untrusted code: 64 MB and 5 seconds per run
runtime.AddLibrary(JyunoLibrary.Default);                 // Console, Math, Random, Time (Jyuno.Wait)
runtime.AddFunction("Game.Spawn" , (string name , int count) => world.Spawn(name , count));
runtime.AddProperty("Game.Score" , () => score , v => score = v);

Script script = runtime.CompileFile("main.uno");           // JyunoCompileException on syntax/name/type errors
object? result = script.Run(cancellationToken);
```

- `Runtime.CreateSandboxed()` is `new Runtime()` with `MemoryLimit`, `TimeLimit` and an empty `In` already set; a plain `new Runtime()` has no memory or
  time limit. Neither limits what your host functions do, and this is not process isolation.
- Execution modes: `ExecutionMode.Interpret` (default; no IL generation, works where JIT is unavailable) and
  `ExecutionMode.Jit` (compiles to .NET through expression trees). Both give the same output, values, errors and line numbers.
- Errors: `JyunoCompileException`, `JyunoException` (catchable by the script), `JyunoThrownException`,
  `JyunoLimitException` (call depth, memory, time; not catchable). Exceptions thrown by host functions are not catchable by the script
  and come out unchanged. Cancellation is checked in loops and calls, including inside `finally`.
  Script `finally` blocks are skipped only when the call depth, stack or memory limit is exceeded.
- Tell errors apart by `Code` (`JyunoErrorCode`, on both exceptions and `Diagnostic`; `e.Code` in scripts), not by message. The codes are stable.
  In 2.0 the messages are in Korean and their wording may change; English messages are planned for 2.1.
- Compilation is bounded too (nesting depth, inferred type size, compile-time evaluation), so untrusted code ends in a
  `JyunoCompileException`.
- One `Script` runs one `Run` at a time; an overlapping `Run` throws `InvalidOperationException`. To run the same script concurrently, give each thread
  its own `script.CreateInstance()`: it shares the compiled code and has its own global variables.
- After `Run`, call script functions through `script.Call(() => onTick(dt) , token)`. Each `Call` gets a fresh token, time limit and memory limit.
  A delegate from `GetFunction` that is invoked directly has none of them.
- Memory limit: `runtime.MemoryLimit = bytes` (default 0 = off) estimates the size of strings, arrays, collections and objects
  that one `Run` creates (64-bit .NET layout, cumulative) and stops with `JyunoLimitException` past the limit; `Script.MemoryUsed`
  reports the total. Set it before compiling. Interpret, JIT, AOT and Native JS count the same way.
- Time limit: `runtime.TimeLimit` (default null = off) stops each `Run` or `Call` like a cancellation and throws `JyunoLimitException`.
  A host function is not interrupted; take an `ExecContext` as its first parameter and watch `ctx.Token`. It does not apply to generated JavaScript.
- Imports: `runtime.Import = ImportPolicy.Disabled` (default), `AllowAll`, `Directories(...)`, `Custom(...)` or `Loader(...)`.
- `Script.GetFunction<TDelegate>`, `TryGetFunction<TDelegate>` (false when the script has no such function), `Functions` (names, parameters
  and return types), `GetGlobal`, `SetGlobal`, and `Runtime.CreateRepl()` for line-by-line execution.
- Threads: `runtime.AddLibrary(JyunoLibrary.Thread)` and `runtime.MaxThreads` (default 16). When the main code ends, the remaining
  threads are asked to stop and `Run` waits for them; an error from a thread nobody joined is thrown from `Run`.
- Host objects: only properties and methods marked `[JyunoMember]` are visible to scripts (`player.Hp -= 3`, `player.Heal 10`). For types you cannot
  change, put `[JyunoExtends(typeof(Player))]` on a static class added with `AddType`; its functions become member calls.
- Compatibility: throughout 2.x the public API in the `Jyuno` and `Jyuno.Library` namespaces stays. Everything else that is public is marked `[Experimental]`:
  `JYUNO001` (the syntax tree, for tools) and `JYUNO002` (used by generated C# code).

## AOT (Native C#) and Native JS (preview)
Scripts can also be turned into code ahead of time. Both give the same output, values, error messages and line numbers
as the interpreter and the JIT (the tests run every example in all four ways and compare).

```cs
// AOT: C# source to compile into your program (works with NativeAOT, iOS, Unity IL2CPP)
string cs = runtime.GenerateCSharpFile("main.uno" , new CSharpOptions { Namespace = "Game" , ClassName = "MainScript" });
object? result = Game.MainScript.Run(runtime , token);    // in the program: host functions are looked up in this runtime

// Native JS: one JavaScript file with the runtime inside (Node.js or browsers)
string js = runtime.GenerateJavaScriptFile("main.uno");   // `node main.js`, or JyunoProgram.run({ write, readLine, host })
```

- AOT supports threads, ttl and cancellation. Imports work like C/C++ includes: the path must be constant and the import must be at the top level of a file
  (imports with run-time paths or inside functions/blocks are rejected when generating, so nothing is compiled at run time).
  The generated code references the same Jyuno package version (regenerate it when you update Jyuno; code generated by an earlier version may not compile);
  error file names are relative to the main file.
- AOT builds only when every constant computation is valid: `5 / 0`, `n / 0` or `Convert.ToInt32 "abc"` is a compile error when generating
  (the other modes report it when the line runs).
- Use AOT for NativeAOT apps (the interpreter and JIT generate code at run time and do not work there). The compiler is not linked into the executable and Jyuno produces no trimming/AOT warnings there.
  Pass host classes as `AddType(typeof(Api))` so trimming keeps their members; public static fields and properties are accessed directly by the generated code.
- Native JS: `long`/`ulong` are numbers below 2^53 and BigInt above; boxed numbers remember their type.
  Threads, `decimal`, imports with run-time paths and host properties are rejected when generating.
  Host functions are passed in `run({ host: { 'Game.Score': (x) => x * 2 } })`.

## Installation
```
dotnet add package Jyuno --prerelease
```
Targets .NET Standard 2.1 (.NET Core 3.0+, .NET 5-10, Mono, Unity 2021.2+) and .NET 11+.
