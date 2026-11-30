How to add the commands (functions and properties) a script can use to a runtime. (Since 1.9.0)

```cs
Runtime runtime = new();                          // only the essential commands (add, length, string.*, ...)
runtime.AddCommands(JyunoCommandSetup.Default);   // add console, math and datetime
Interpreter interpreter = runtime.Create(File.ReadAllLines("code.txt"));
interpreter.Run();
```

## Command setups (JyunoCommandSetup)
``JyunoCommandSetup`` is a struct that holds a list of functions (``Functions``), a list of properties (``Properties``) and a list of other setups (``Setups``). Setups can contain setups, so you pick only what you need and put it together.

The commands Jyuno provides come from static properties.

| Setup | Contents |
|---|---|
| ``JyunoCommandSetup.Essential`` | The essential commands (``null``, ``true``, ``int``, ``add``, ``length``, ``string.*``, ``array.*``, ``list.*``, ...). Every runtime has them from the start. |
| ``JyunoCommandSetup.Console`` | Console input/output (``console.*``) |
| ``JyunoCommandSetup.Math`` | Math (``math.*``) |
| ``JyunoCommandSetup.File`` | Files, directories and paths (``file.*``, ``directory.*``, ``path.*``). **Scripts can change the user's files.** |
| ``JyunoCommandSetup.Runtime`` | Runtime commands (``runtime.*``, ``interpret``). **Scripts can read script files and create threads.** ([Runtime Commands](Runtime-Commands)) |
| ``JyunoCommandSetup.DateTime`` | Dates, times and time intervals (``datetime``, ``timespan``, ``datetime.*``, ``timespan.*``) ([language document](https://github.com/jyunrcaea/Jyuno/blob/main/Language/README.md#시간datetime)) |
| ``JyunoCommandSetup.Default`` | A setup containing ``Console``, ``Math`` and ``DateTime`` (the basic features that don't harm the user's security) |
| ``JyunoCommandSetup.All`` | A setup containing ``Console``, ``Math``, ``File``, ``Runtime`` and ``DateTime`` |

## Grouping the program's commands
Functions and properties made by the program are grouped and added the same way.

```cs
long score = 0;
JyunoCommandSetup game = new(
    functions: new[] {
        new JyunoCommandFunction("game.add" , args => score += (long)args[0]!)
    } ,
    properties: new[] {
        new JyunoCommandProperty("game.score" , () => score , value => score = (long)value!) , // read and write
        new JyunoCommandProperty("game.name" , () => "jyuno") ,                               // read-only without set
        JyunoCommandProperty.Constant("game.version" , 3L)                                   // constant
    } ,
    setups: new[] { JyunoCommandSetup.Math });   // other setups too

Runtime runtime = new();
runtime.AddCommands(game , JyunoCommandSetup.Console);
```

- A ``JyunoCommandFunction`` behaves like a function added with ``Runtime.AddFunction``. (Large values it returns count toward the memory limit, see [Memory Limit](Memory-Limit).)
- Assigning to a read-only property or a constant is an error the script can ``catch``.
- Put only values that never change (``null``, ``bool``, ``long``, ``double``, ``string``) in constants. They can be folded at compile time, and code analysis (``GetGlobals``) can see the value.
- A setup copies its lists when it is created, so changing the collections you passed later doesn't change the setup.

You can also take only part of a Jyuno setup.

```cs
// only the path commands (path.*), without the commands that read and write files
JyunoCommandSetup paths = new(
    JyunoCommandSetup.File.Functions.Where(f => f.Name.StartsWith("path.")) ,
    JyunoCommandSetup.File.Properties.Where(p => p.Name.StartsWith("path.")));
```

## Order and duplicate names
- ``AddCommands`` adds the setups in the order given. For each setup, the setups inside it (``Setups``) are added first, then its functions, then its properties.
- If a name already exists it is overwritten without an error, so **the last one added stays.** A setup that comes in more than once (passed directly and also inside another setup, for example) is simply added again; it is not an error.
- So a setup can contain another setup and replace one of its commands. (``new JyunoCommandSetup(functions: new[] { my math.random }, setups: new[] { JyunoCommandSetup.Math })``)
- Essential commands can be overwritten too. An overwritten name has ``Builtin`` set to ``false`` in ``GetGlobals()`` (Native JS calls it as a program function), and adding ``JyunoCommandSetup.Essential`` again restores it.
- ``Runtime.AddFunction`` and ``AddVariable`` still don't replace an existing name and return ``false``.
- You can add setups after creating interpreters. An overwritten name points to the new command from the next time that interpreter starts ``Run()``/``ExecuteLine()``, or when a C# function called by the script returns. (If the script made a variable/function with the same name or deleted the name, that stays visible.)

## C# 12 and earlier
The parameter of ``AddCommands`` is ``params IEnumerable<JyunoCommandSetup>`` (a C# 13 params collection). On C# 12 or earlier (Unity, etc.), pass an array or a list.

```cs
runtime.AddCommands(new[] { JyunoCommandSetup.Console , JyunoCommandSetup.Math });
```

## Moving from 1.8.x
The 1.8.x ``Runtime.AddJyunoCommandType`` flags, the constructor that takes them, and ``JyunoCommands.AddDefault``/``AddConsole``/``AddMath``/``AddFile`` are ``[Obsolete]``. **They are kept only through 1.9.x and will be removed in 2.0.0.**

**Note**: ``new Runtime()`` (no arguments) had the console and math commands up to 1.8.x, but since 1.9.0 it has only the essential commands. Add ``runtime.AddCommands(JyunoCommandSetup.Default)`` to keep the old behavior.<br>
The 1.9.0 ``Default`` also has the datetime commands (``DateTime``). If you need exactly the 1.8.x names, use ``AddCommands(JyunoCommandSetup.Console , JyunoCommandSetup.Math)``.

| 1.8.x | Since 1.9.0 |
|---|---|
| ``new Runtime()`` | ``new Runtime()`` + ``AddCommands(JyunoCommandSetup.Default)`` (also includes ``DateTime``, new in 1.9.0) |
| ``new Runtime(AddJyunoCommandType.Essential)`` | ``new Runtime()`` |
| ``new Runtime(AddJyunoCommandType.Math)`` | ``new Runtime()`` + ``AddCommands(JyunoCommandSetup.Math)`` |
| ``new Runtime(AddJyunoCommandType.Default \| AddJyunoCommandType.Runtime)`` | ``new Runtime()`` + ``AddCommands(JyunoCommandSetup.Default , JyunoCommandSetup.Runtime)`` (also includes ``DateTime``) |
| ``new Runtime(AddJyunoCommandType.All)`` | ``new Runtime()`` + ``AddCommands(JyunoCommandSetup.All)`` (also includes ``DateTime``, new in 1.9.0) |
| ``JyunoCommands.AddMath(dict)`` (to get the names) | ``Name`` of ``JyunoCommandSetup.Math.Functions`` and ``Properties`` (or ``GetGlobals()`` of a runtime with only that setup) |
