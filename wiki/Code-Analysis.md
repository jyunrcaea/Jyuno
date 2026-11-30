With ``Jyuno.Analysis`` you can analyze a script without running it, using the same rules as the interpreter. (Since 1.4.0) This is used by editors, checking tools, and translators to other languages (for example, Native JS in [JyunoSdk](https://github.com/jyunrcaea/JyunoSdk)).

```cs
using Jyuno.Analysis;

ScriptAnalysis analysis = ScriptAnalysis.Analyze(File.ReadAllLines("code.jyuno"));
foreach (var error in analysis.StructureErrors)      // block structure errors, such as unmatched if/end
    Console.WriteLine(error);
foreach (Statement statement in analysis.Root!.Statements)  // syntax tree
    Console.WriteLine($"{statement.Line}: {statement.Kind}");
```

| API | Description |
|---|---|
| ``ScriptAnalysis.Analyze(lines)`` | Tokens, block structure, syntax tree (``Root``), variable scopes (``TopScope``, ``Scopes``), function list, goto targets |
| ``Statement`` / ``Expression`` | Statements (``IfStatement``, ``LoopStatement``, ``ForStatement``, ``FunctionStatement``, ``GotoStatement``, etc.) and expressions (``CallExpression``, ``AssignExpression``, ``RemoveExpression``, etc.), split by the same rules used to compile lines. Since 1.6.0, operators are ``BinaryExpression``, ``UnaryExpression``, ``ConditionalExpression`` and ``CompoundAssignExpression``, and a struct's operator function has its symbol in ``FunctionStatement.Operator``. Since 1.7.0, ``ttl`` ~ ``endttl`` is a ``TtlStatement`` (``Body``, with the time limit in ``Arguments[0]``), ``try`` ~ ``catch`` ~ ``tried`` is a ``TryStatement`` (``Body``, ``CatchLine``, ``CatchName``, ``CatchBody``), and ``throw`` is a ``ThrowStatement`` (``IsRethrow``). Since 1.6.1, ``CallExpression.IsKeywordArgument`` tells whether a name was written without parentheses in the operator expression of a keyword argument (``if``, ``return``, etc.), where a missing name gets a different error message. Since 1.10.0, a ``VariableExpression`` (a name read as a value, without calling it) is a name in an argument position or ``@name``, and ``IsReference`` tells whether it was written with ``@``. If the name is a function or struct, it is a function value. (Up to 1.9.x this was an error.) |
| ``Scope`` | For each scope (top level, one function call, one for iteration, one struct value), the names that can be created there and their kinds (variable/function/constant/struct) |
| ``GotoStatement.Targets`` | Execution positions when a goto jumps within the same block or to an outer block |
| ``ScriptAnalysis.CheckNativeJs(globals)`` | Checks the restrictions required for translating to JavaScript (Native JS) |
| ``ScriptAnalysis.HeaderLoads`` | Lines and paths (``ScriptLoad``, since 1.8.0) of ``runtime.load`` written with a single string constant at the top of the script: the files to translate along with it |
| ``Runtime.ResolveScriptPath(path, scriptPath)`` | The rule ``runtime.load``/``interpret`` use to resolve relative paths (since 1.8.0, see [Runtime Commands](Runtime-Commands)) |
| ``Runtime.GetGlobals()`` | Global names of the runtime (essential commands, console/math commands, functions/variables added by the program) and their kinds |

## Native JS restrictions
Native JS (translating Jyuno code to JavaScript and running it) requires the following. ``CheckNativeJs`` reports violations with line numbers before running.
1. Removing variables/functions (``name =``) is not allowed.
2. Built-in functions and global functions/constants (``add``, ``mul``, ``console.writeline``, ``math.pi``, ``true``, etc.) cannot be redefined (``func``, ``local``, ``param``, ``for``, labels, constants) or assigned to.
3. ``goto`` cannot jump into a block (``if``, ``while``, ``repeat``, ``for``, ``ttl``). (It can jump to lines in the same block or an outer block; computed targets are checked at run time.)
4. Block structure errors (a missing ``end``, etc.) are reported before running, before that line is reached.
5. Structs (``struct``, supported by Native JS since 1.5.1) can't be defined inside another struct.
6. (Since 1.8.0, in a runtime with the runtime commands (``JyunoCommandSetup.Runtime``)) ``runtime.load`` can only be used at the top of the script (lines from the first line with only blank lines and comments between them) with a single string constant, like ``runtime.load "path"``. Such lines are listed in ``HeaderLoads``, and the translator translates those files along with the script. ``interpret`` and ``runtime.interpreters``, which create or handle other interpreters, can't be used. (``runtime.exit`` and ``runtime.memorylimit`` can.)
7. (Since 1.10.0) Function values can't be used. A name in an argument position or written with ``@`` is an error if it is a function or struct visible on that line (a script ``func``/``struct``, or a built-in or global function). (``apply twice 3``, ``f = @twice``, ``array.map xs twice``) Native JS doesn't support function values yet.

The operators added in 1.6.0 (``+``, ``==``, ``&&``, etc.) and struct operator functions (``func +``) are supported by Native JS since JyunoSdk 0.5.0 (requires Jyuno 1.6.1).

The time-limit block (``ttl``), ``try``/``catch`` and ``throw`` added in 1.7.0 are supported by Native JS since JyunoSdk 0.7.0 (requires Jyuno 1.7.1). Jumping with ``goto`` into a ``try`` body or a ``catch`` body is a run-time error, as in the interpreter (it can be caught with ``catch``), so since 1.7.1 the analyzer leaves such lines out of ``GotoStatement.Targets`` and doesn't count them under restriction 3.
