Lets a script load other script files (``runtime.load``), create new interpreters on the same runtime and run them on other threads (``interpret``), and end an interpreter right away (``runtime.exit``). (Since 1.8.0)  
For how scripts use them, see [Runtime in Jyuno Language](https://github.com/jyunrcaea/Jyuno/blob/master/Language/README.md#런타임runtime). This page covers what the C# program needs to know.

```cs
Runtime runtime = new();
runtime.AddCommands(JyunoCommandSetup.Default , JyunoCommandSetup.Runtime);
string path = Path.GetFullPath("scripts/main.uno");
Interpreter interpreter = runtime.Create(File.ReadAllLines(path));
interpreter.ScriptPath = path;   // relative paths in the script are resolved from this file's directory
object? result = interpreter.Run();   // the value of runtime.exit also comes back here
```

## Enabling
- ``runtime.load``, ``runtime.exit``, ``runtime.memorylimit``, ``runtime.interpreters`` and ``interpret`` exist only in a runtime that added ``JyunoCommandSetup.Runtime`` with ``AddCommands`` (see [Command Setups](Command-Setups)). Without it they are errors, like any other missing command. (Up to 1.8.x, the ``Runtime.AddJyunoCommandType.Runtime`` flag.)
- ``JyunoCommandSetup.Default`` doesn't include it; ``JyunoCommandSetup.All`` does.
- **Security**: with these commands, a script can read and run any script file the process can read (unless ``ReadScript`` restricts it) and can create new threads. When running untrusted scripts, limit the readable files with ``ReadScript``.

## Paths (ScriptPath)
- ``Interpreter.ScriptPath`` is the path of the script file the interpreter runs. Relative paths in the script are resolved from the directory of this file, or from the current working directory when it is ``null`` (the default).
- On a line of a file loaded with ``runtime.load``, the base is that file's directory. (If ``lib/a.uno`` runs ``runtime.load "b.uno"``, it loads ``lib/b.uno``.)
- The ``ScriptPath`` of an interpreter created by ``interpret`` is the absolute path of the file it found.
- The same rule is available as ``Runtime.ResolveScriptPath(path, scriptPath)``. (An absolute path is used as is; a relative path is resolved from the directory of ``scriptPath``.)

## Replacing file reads (ReadScript)
When ``Runtime.ReadScript`` is set, ``runtime.load`` and ``interpret`` read scripts through this function instead of the file system. Its argument is the absolute path from ``ResolveScriptPath``, and it returns the lines of the file.
```cs
string root = Path.GetFullPath("plugins") + Path.DirectorySeparatorChar;
runtime.ReadScript = path =>
{
    if (!path.StartsWith(root , StringComparison.Ordinal))
        throw new JyunoException("Scripts outside the plugins folder can't be loaded.");
    return File.ReadAllLines(path);
};
```
- Throwing a ``JyunoException`` gives an error the script can catch with ``catch``. Exceptions from reading files, such as ``IOException`` and ``UnauthorizedAccessException``, also become catchable errors.
- It can also serve scripts from memory (look them up in a ``Dictionary<string, string[]>``, etc.).
- Several interpreters may call it at the same time from different threads, so it must be thread-safe.
- Comparing path strings alone can be bypassed by a symbolic link that points outside the directory. If you need a strict check, also check the real path after following links (``FileSystemInfo.ResolveLinkTarget``).

## Line numbers (Locate)
Lines of files loaded with ``runtime.load`` are appended to the end of the interpreter's script and run from there. So ``CurrentExecuteLine``, ``LastErrorLine``, ``JyunoException.Line`` and ``GrammarError.Line`` are line numbers in the combined script, and ``Interpreter.Locate(line)`` tells you which file and which line of it (from 0) a line is.
```cs
object? result = interpreter.Run();
if (result is GrammarError grammar)
{
    var (file, line) = interpreter.Locate(grammar.Line);
    Console.WriteLine($"{file}:{line + 1}: {grammar.Message}");
}
```
- For a line that isn't from a loaded file, it returns ``(ScriptPath, line)`` unchanged.
- Loading the same file again with the same contents reuses the lines already appended, so loading inside a loop doesn't keep growing the script.

## Ending right away (runtime.exit)
- ``runtime.exit (value)`` ends the interpreter right away, even inside a function or a loaded file, and ``Run()`` returns the value as if the top level had run ``return``. When run with ``ExecuteLine()``, ``ExecuteLine()`` returns the value.
- Internally, a ``JyunoExitException`` (``Interpreter``, ``Value``) travels up to the interpreter's ``Run()``. A script's ``catch`` can't catch it.
- **When writing C# functions (``AddFunction``)**: if a C# function calls a script function or runs ``ExecuteLine()`` and ``runtime.exit`` runs inside it, the ``JyunoExitException`` passes up through the C# function. Don't swallow it. (If you use ``catch (Exception)``, rethrow ``JyunoExitException``.)

## Interpreters on other threads (interpret)
- ``r.run`` runs the interpreter's ``Run()`` on a new background thread (named ``Jyuno interpret``). Because it is a background thread, the program doesn't wait for it when it exits.
- **Must be thread-safe**: new interpreters use the same runtime's global functions/variables, so C# functions (``AddFunction``) and variables (``AddVariable``) added by the program may be called from several threads at once.
- **Inherited settings**: a new interpreter inherits ``EnableRemoveVariable``, ``BlockSubstitute``, ``CallDepthLimit``, ``MemoryLimit``, ``EscapeAnalysis`` and ``Inlining`` from the interpreter that ran ``interpret``. It inherits the ``CancellationToken`` of the interpreter that ran ``r.run``, so when the program cancels its first interpreter, the interpreters it started stop too.
- **Errors**: errors of a new interpreter are not thrown to the program; they stay in ``r.error`` (a message string). This includes stopping at the memory limit (``JyunoLimitException``) or by cancellation.
- **List**: new interpreters are also in ``Runtime.Interpreters`` (in creation order). The program can read their ``ScriptPath`` and so on, but calling ``Run()`` on one that is running on another thread gives the error below.
- **No overall limit**: the memory limit is measured per interpreter, so a script that creates several interpreters can use that much more. The number of interpreters and threads it can create isn't limited either. For untrusted scripts, limit the time with a ``CancellationToken`` and use a process memory limit (``GCHeapHardLimit`` etc.) as well.

## One thread at a time per interpreter
Since 1.8.0, entering an interpreter that is running on one thread from another thread (``Run()``, ``ExecuteLine()``, calling one of its script functions) throws a ``JyunoException`` ("이 인터프리터는 다른 스레드에서 실행중입니다."). This check applies to every interpreter, with or without the runtime commands. (Before, this was undefined behavior.)
- Re-entering from the same thread (``ExecuteLine()`` of the same interpreter inside a C# function, etc.) works as before.
- An interpreter that has finished can be run again from another thread.
- Struct functions of a struct value received from ``r.return`` run in the interpreter that created the value. If that interpreter is running again on another thread, this error is thrown.

## Native JS translation (HeaderLoads)
Native JS needs to know which files to load before running, so only ``runtime.load "path"`` at the top of the script (lines from the first line with only blank lines and comments between them) is allowed. ``ScriptAnalysis.HeaderLoads`` lists those lines (``ScriptLoad``: ``Line``, ``Path``).
```cs
ScriptAnalysis analysis = ScriptAnalysis.Analyze(lines);
foreach (ScriptLoad load in analysis.HeaderLoads)
{
    string file = Runtime.ResolveScriptPath(load.Path , scriptPath);  // the same file as at run time
    // analyze and translate file as well, and put it in place of load.Line
}
var errors = analysis.CheckNativeJs(runtime.GetGlobals());  // other runtime.load, interpret and runtime.interpreters are errors
```
See [Code Analysis](Code-Analysis#native-js-restrictions) for the full list of restrictions.
