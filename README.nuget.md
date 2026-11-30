# Jyuno

Jyuno is a small, lightweight language.  
[Website & Playground](https://jyunrcaea.github.io/JyunoWeb) · [GitHub](https://github.com/jyunrcaea/Jyuno) · [Wiki](https://github.com/jyunrcaea/Jyuno/wiki)

## Purpose
Jyuno was made to make it easy to add plugin support to C# programs.<br>
Add this library to the C# program you are building, register a few functions, and you have a plugin system!

### Why a new language?
You could also run Python modules with IronPython, or run C#/F# modules directly.  
The problem with those approaches is that there is no way to make sure a script is safe: it could freely modify files or leak information.  
To solve this security problem, Jyuno lets you restrict which commands a script can use!  
If you never provide commands that can touch files in the first place, a script that tries to use them just fails with an error about a missing command, so you can build plugin support safely!

## Pros
- You can add C# native functions/variables to Jyuno and use them from scripts.  
- Scripts can be run safely with features such as command restrictions and preventing variables from being removed.

## Cons
- It is on the slow side. (It became much faster in 1.3.1, but simple loops are still about 2-4x slower than Python.)
- There are no classes. (Structs (since 1.5.0) and arrays/lists are supported instead.)

## Language
See [Jyuno Language](https://github.com/jyunrcaea/Jyuno/blob/master/Language/README.md) (in Korean).

## Installation
Install it from NuGet.
```
dotnet add package Jyuno
```
Since 1.8.1 it targets .NET Standard 2.1, so it runs on .NET Core 3.0 or later (including .NET 5 to 10), Mono 6.4 or later, Unity 2021.2 or later, and more. On .NET 11 or later the .NET 11 build is used. (1.8.0 required .NET 11 or later; up to 1.7.1, .NET 6 or later.)
.NET Framework does not support .NET Standard 2.1, so it cannot be used there.

On Mono (including Unity), numbers converted to text are shortened to 15 digits (`0.1 + 0.2` gives `0.3`), and `directory.copy` follows symbolic links to directories instead of copying them as links. Unity has not been tested yet.

## Usage
Reference this library and use it.

```cs
Runtime runtime = new();
runtime.AddCommands(JyunoCommandSetup.Default);
Interpreter interpreter = runtime.Create(File.ReadAllLines("code.txt"));
interpreter.Run();
```
Create a Runtime, add the commands the script may use, then create an Interpreter from it and run it.

### Runtime
The core execution manager of Jyuno. You add global functions/variables to it, and you create interpreters from it.<br>
If you only run one piece of code this may not seem necessary, but when you run several, the runtime groups them together<br>
so you don't have to add the same functions/variables to every interpreter. Functions/variables added here are available to every interpreter created from this runtime.

### Command setups (JyunoCommandSetup)
Since 1.9.0, ``new Runtime()`` has only the essential commands (``add``, ``length``, ``string.*``, ...), and other commands are added in setups with ``AddCommands``.<br>
``JyunoCommandSetup`` is a struct holding a list of functions, a list of properties and a list of other setups. Jyuno's commands come from ``JyunoCommandSetup.Console``, ``Math``, ``File``, ``Runtime`` and ``DateTime`` (and ``Default``, ``All``, which group them).<br>
``JyunoCommandSetup.DateTime`` has dates and times (``datetime``) and time intervals (``timespan``). (In ``Default`` and ``All``. See the [language document](https://github.com/jyunrcaea/Jyuno/blob/main/Language/README.md#시간datetime).)

```cs
Runtime runtime = new();
runtime.AddCommands(JyunoCommandSetup.Math , JyunoCommandSetup.Console);
runtime.AddCommands(new JyunoCommandSetup(
    functions: new[] { new JyunoCommandFunction("hello" , args => "hi") } ,
    properties: new[] { JyunoCommandProperty.Constant("version" , 3L) }));
```
If the same name comes in more than once, the last one added stays, without an error. (Setups inside a setup are added first.)<br>
The 1.8.x ``Runtime.AddJyunoCommandType`` flags and constructor are kept only through 1.9.x and will be removed in 2.0.0. The console and math commands that ``new Runtime()`` had up to 1.8.x are in ``JyunoCommandSetup.Default``. (Since 1.9.0 it also has the datetime commands.)<br>
See [Command Setups](https://github.com/jyunrcaea/Jyuno/wiki/Command-Setups) in the wiki for details.

### Interpreter
The executor that actually runs Jyuno code. You can also add functions/variables to an interpreter, but they are local, not global.<br>
(If they were global, the variable names would already have collided....)<br>

``Run()`` runs the script and returns the value returned with ``return``. When it reaches a line with a syntax error, it stops and returns a ``GrammarError``.<br>
You can also run code one line at a time with ``ExecuteLine()``, but keywords that move the execution position (``if``, ``while``, ``repeat``, ``goto``, etc.) can only be used when running with ``Run()``.<br>
Even if a script removes a global function/variable of the runtime, it is removed only in that interpreter and does not affect other interpreters of the same runtime.

### Function values (since 1.10.0)
A script can pass a function without calling it by writing its name in an argument position, as in ``apply twice 3``. (See the [language document](https://github.com/jyunrcaea/Jyuno/blob/main/Language/README.md#함수-값-1100부터).)<br>
A function your program adds receives such a value as a ``FunctionInterface`` and can call it with ``Execute``. A script function runs in the interpreter that created it.

```cs
runtime.AddFunction("repeat.call" , args => {
    FunctionInterface callback = (FunctionInterface)args[0]!;
    for (long i = 0 ; i < (long)args[1]! ; i++)
        callback.Execute(i);
    return null;
});
```
A script calls it as ``repeat.call hello 3``. Up to 1.9.x a function name in an argument position was an error, so scripts that worked before behave the same.

## More
Detailed documentation is in the [wiki](https://github.com/jyunrcaea/Jyuno/wiki).

| Page | Contents |
|---|---|
| [Command Setups](https://github.com/jyunrcaea/Jyuno/wiki/Command-Setups) | Adding the commands a script may use (``JyunoCommandSetup``, ``AddCommands``, since 1.9.0) and moving from 1.8.x |
| [Stopping Execution and Errors](https://github.com/jyunrcaea/Jyuno/wiki/Stopping-Execution-and-Errors) | Time limits (``CancellationToken``), call depth limit (``CallDepthLimit``), exception types (``JyunoException``, ``JyunoLimitException``, ``JyunoThrownException``) and the script's ``ttl``/``try`` (since 1.6.2) |
| [Memory Limit](https://github.com/jyunrcaea/Jyuno/wiki/Memory-Limit) | Limiting the memory a script holds (``DefaultMemoryLimit``, ``MemoryLimit``, since 1.7.0) |
| [Execution Model and Performance](https://github.com/jyunrcaea/Jyuno/wiki/Execution-Model-and-Performance) | Per-line compilation, constant folding, name caching |
| [Experimental Optimizations](https://github.com/jyunrcaea/Jyuno/wiki/Experimental-Optimizations) | ``EscapeAnalysis``, ``Inlining`` (since 1.5.2, off by default) |
| [Code Analysis](https://github.com/jyunrcaea/Jyuno/wiki/Code-Analysis) | Analyzing scripts without running them (``Jyuno.Analysis``, since 1.4.0) and Native JS restrictions |
| [Struct Values](https://github.com/jyunrcaea/Jyuno/wiki/Struct-Values) | Struct values received in C# (``StructValue``, since 1.5.0) |
| [Runtime Commands](https://github.com/jyunrcaea/Jyuno/wiki/Runtime-Commands) | Program-side setup for loading script files (``runtime.load``) and new interpreters (``interpret``) (``ScriptPath``, ``ReadScript``, ``Locate``, since 1.8.0) |

## License
MIT
