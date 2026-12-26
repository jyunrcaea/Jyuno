using System.Diagnostics.CodeAnalysis;
using Jyuno.Execution;
using Jyuno.Library;
using Jyuno.Semantics;

namespace Jyuno;

/// <summary>스크립트를 실행하는 방식</summary>
public enum ExecutionMode
{
    /// <summary>
    /// 트리를 타입별 노드로 바꿔서 실행합니다. IL을 만들지 않으므로 JIT를 쓸수 없는 곳(iOS, Unity IL2CPP 등)에서도 돌고, 컴파일이 빠릅니다.
    /// </summary>
    Interpret,
    /// <summary>
    /// 파일과 함수를 .NET의 Expression 트리로 바꾸고 JIT로 컴파일합니다. 처음 컴파일은 느리지만 실행은 빠릅니다.
    /// 결과는 <see cref="Interpret"/>와 같습니다.
    /// </summary>
    Jit,
}

/// <summary>
/// 숫자, <c>char</c>, <c>bool</c> 사이의 암묵적 형변환과 null일수 있는 값(<c>T?</c>)을 <c>T</c>에 넣는 것을 어디까지 허용할지 (<see cref="Runtime.Conversion"/>).
/// 컴파일할 때 정해지므로 Interpret, JIT, AOT(Native C#), Native JS가 같은 규칙을 씁니다.
/// </summary>
public enum ConversionMode
{
    /// <summary>
    /// 엄격: 타입이 다른 숫자끼리는 넓어지든 좁아지든 형변환(<c>(long)x</c>)을 적어야 합니다.
    /// 연산의 두 값도 같은 타입이어야 합니다 (<c>int + long</c>은 오류). 타입이 정해지지 않은 상수는 상대 타입을 따릅니다.
    /// null을 확인하지 않은 <c>T?</c>를 <c>T</c>에 넣으면 오류입니다.
    /// </summary>
    Strict,
    /// <summary>
    /// 기본값: C#처럼 넓어지는 변환만 암묵적입니다 (<c>int</c> → <c>long</c>, <c>int</c> → <c>double</c>, <c>char</c> → <c>int</c> 등).
    /// 좁아지는 변환과 숫자 ↔ <c>bool</c>은 형변환이나 비교를 적습니다.
    /// null을 확인하지 않은 <c>T?</c>를 <c>T</c>에 넣으면 경고(<see cref="Script.Warnings"/>, <see cref="Runtime.OnWarning"/>)하고 바꿉니다 (정말 null이면 실행 오류).
    /// </summary>
    Widening,
    /// <summary>
    /// 관대: C 계열처럼 숫자와 <c>char</c>끼리는 좁아지는 쪽도(잘림), 숫자와 <c>bool</c> 사이도(0이 아니면 true, true는 1) 자동으로 바뀝니다.
    /// null을 확인하지 않은 <c>T?</c>도 경고 없이 <c>T</c>로 바뀝니다 (정말 null이면 실행 오류).
    /// </summary>
    Lenient,
}

/// <summary>
/// Jyuno의 기본 라이브러리 묶음 (<see cref="Runtime.AddLibrary"/>로 넣음).
/// <c>new Runtime()</c>에는 계산만 하는 묶음(문자열, 문자, 변환, 리스트, 배열)과 <c>Jyuno.Add</c>/<c>Jyuno.Sub</c>만 있습니다.
/// </summary>
public sealed class JyunoLibrary
{
    JyunoLibrary(string name , params Type[] types)
    {
        Name = name;
        Types = types;
    }
    public string Name { get; }
    internal Type[] Types { get; }

    /// <summary>Jyuno.Console (Write, WriteLine, ReadLine)</summary>
    public static JyunoLibrary Console { get; } = new("Console" , typeof(ConsoleLibrary));
    /// <summary>Jyuno.Math (Abs, Max, Pow, Sqrt, PI 등)</summary>
    public static JyunoLibrary Math { get; } = new("Math" , typeof(MathLibrary));
    /// <summary>Jyuno.Random (Next, NextDouble, Secure), Guid.New, xs.Shuffle() (시드 없는 것)</summary>
    public static JyunoLibrary Random { get; } = new("Random" , typeof(RandomLibrary) , typeof(ShuffleLibrary) , typeof(ArrayRandomLibrary) , typeof(GuidLibrary));
    /// <summary>Jyuno.Wait (밀리초 동안 기다림. 취소와 ttl의 시간이 되면 바로 깨어남), DateTime.Now/UtcNow/Today, Stopwatch</summary>
    public static JyunoLibrary Time { get; } = new("Time" , typeof(TimeLibrary) , typeof(ClockLibrary) , typeof(StopwatchLibrary));
    /// <summary>
    /// 스레드: <c>Jyuno.Thread { }</c>와 <c>Jyuno.Threading</c> (t.Run, t.Pause, t.Resume, t.Stop, t.Join, t.State).
    /// 스크립트가 OS 스레드를 만들므로 <see cref="Default"/>에 없습니다. 메인 스레드에서만 API를 부를수 있는 호스트는 넣지 마세요.
    /// </summary>
    public static JyunoLibrary Thread { get; } = new("Thread" , typeof(ThreadLibrary) , typeof(ThreadingLibrary));
    /// <summary>Console, Math, Random, Time</summary>
    public static JyunoLibrary Default { get; } = new("Default" , typeof(ConsoleLibrary) , typeof(MathLibrary) , typeof(RandomLibrary) , typeof(ShuffleLibrary) , typeof(ArrayRandomLibrary) , typeof(GuidLibrary) , typeof(TimeLibrary) , typeof(ClockLibrary) , typeof(StopwatchLibrary));

    internal static readonly Type[] Essentials = {
        typeof(StringLibrary), typeof(CharLibrary), typeof(ConvertLibrary), typeof(ListLibrary), typeof(ArrayLibrary), typeof(ArrayRefLibrary), typeof(TupleLibrary),
        typeof(DictionaryLibrary), typeof(KeyValuePairLibrary), typeof(HashSetLibrary), typeof(QueueLibrary), typeof(StackLibrary),
        typeof(PriorityQueueLibrary), typeof(BigIntLibrary), typeof(JsonLibrary), typeof(JsonValueLibrary), typeof(DateTimeLibrary), typeof(TimeSpanLibrary),
        typeof(StringBuilderLibrary), typeof(Base64Library), typeof(HashLibrary), typeof(SeededRandomLibrary),
    };
}

/// <summary>
/// 스크립트가 쓸 함수와 값, 실행 설정을 담는 곳. 여기서 <see cref="Compile"/>한 스크립트는 이 런타임의 이름을 씁니다.
/// </summary>
public sealed class Runtime
{
    internal readonly NamespaceSymbol Root = new() { Name = "" };
    /// <summary>값의 타입에 묶인 것: 멤버 호출(<c>x.F</c>), 타입 이름, 연산자, 인덱서, for</summary>
    internal readonly TypeRegistry Registry = new();
    internal Dictionary<Type , List<string>> Extensions => Registry.Extensions;

    // 기본 라이브러리 클래스의 멤버는 리플렉션으로 읽으므로 트리밍되지 않게 보존 (NativeAOT)
    [DynamicDependency(LibraryLoader.Members , typeof(StringLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(CharLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(ConvertLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(ListLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(ArrayLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(ArrayRefLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(TupleLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(DictionaryLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(KeyValuePairLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(HashSetLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(QueueLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(StackLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(PriorityQueueLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(BigIntLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(JsonLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(JsonValueLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(DateTimeLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(TimeSpanLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(StringBuilderLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(Base64Library))]
    [DynamicDependency(LibraryLoader.Members , typeof(HashLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(SeededRandomLibrary))]
    [UnconditionalSuppressMessage("Trimming" , "IL2062" , Justification = "라이브러리 클래스의 멤버는 [DynamicDependency]로 보존됨")]
    [UnconditionalSuppressMessage("Trimming" , "IL2072" , Justification = "라이브러리 클래스의 멤버는 [DynamicDependency]로 보존됨")]
    public Runtime()
    {
        foreach (var t in JyunoLibrary.Essentials)
            LibraryLoader.AddType(Root , t , host: false , Registry);
    }

    /// <summary>
    /// 믿지 못하는 스크립트(플러그인, 사용자가 쓴 코드)를 위한 런타임: 실행 한 번에 <see cref="MemoryLimit"/> 64MB, <see cref="TimeLimit"/> 5초.
    /// 함수 호출 깊이, import, 파일은 <c>new Runtime()</c>처럼 막혀 있고 <see cref="In"/>은 비어 있습니다 (표준 입력을 기다리며 멈추지 않게).
    /// 값은 만든 뒤에 바꿀수 있습니다
    /// </summary>
    /// <remarks>
    /// 스크립트가 할수 있는 일은 넣은 라이브러리와 호스트 함수가 정합니다. 호스트 함수가 하는 일(파일, 네트워크, 오래 걸리는 계산)은 한도가 막지 못하고,
    /// 메모리는 스크립트가 만든 값의 어림 크기입니다. 프로세스를 나눈 것과 같은 격리는 아닙니다
    /// </remarks>
    public static Runtime CreateSandboxed() => new() {
        MemoryLimit = 64L << 20,
        TimeLimit = TimeSpan.FromSeconds(5),
        In = TextReader.Null,
    };

    /// <summary>Console.Write가 쓰는 곳 (기본값 <see cref="System.Console.Out"/>)</summary>
    public TextWriter Out { get; set; } = System.Console.Out;
    /// <summary>Console.ReadLine이 읽는 곳 (기본값 <see cref="System.Console.In"/>)</summary>
    public TextReader In { get; set; } = System.Console.In;
    /// <summary>함수 호출 깊이의 상한 (넘으면 <see cref="JyunoLimitException"/>)</summary>
    public int CallDepthLimit { get; set; } = 1000;
    /// <summary>스크립트가 한번에 실행할수 있는 스레드 수 (<see cref="JyunoLibrary.Thread"/>, 넘으면 <see cref="JyunoLimitException"/>)</summary>
    public int MaxThreads { get; set; } = 16;
    /// <summary>라이브러리 함수가 만드는 문자열의 최대 길이 (String.Repeat, StringBuilder 등, 넘으면 <see cref="JyunoLimitException"/>)</summary>
    public int MaxStringLength
    {
        get => maxStringLength;
        set => Limits.Shorten(maxStringLength = value);
    }
    int maxStringLength = Limits.DefaultMaxStringLength;
    /// <summary>라이브러리 함수가 한번에 만드는 리스트, 배열, 컬렉션의 최대 원소 수 (넘으면 <see cref="JyunoLimitException"/>)</summary>
    public int MaxCollectionCount { get; set; } = Limits.DefaultMaxCollectionCount;
    /// <summary>bigint 값의 최대 비트 수 (곱셈, 거듭제곱, 비트 이동의 결과, 넘으면 <see cref="JyunoLimitException"/>)</summary>
    public int MaxBigIntegerBits { get; set; } = Limits.DefaultMaxBigIntegerBits;
    /// <summary>Json으로 읽고 쓰는 값의 최대 깊이 (넘으면 잡을수 있는 오류)</summary>
    public int MaxJsonDepth { get; set; } = Limits.DefaultMaxJsonDepth;
    /// <summary>
    /// 실행 한 번(<c>Run</c>)이 만들수 있는 문자열, 배열, 컬렉션, 객체의 크기 합계 상한 (바이트, 0 이하면 끔: 기본값).
    /// 넘으면 잡을수 없는 <see cref="JyunoLimitException"/>. 크기는 64비트 .NET의 배치로 어림하고, 돌려받은 메모리는 빼지 않습니다.
    /// 컴파일할 때 켜져 있어야 값을 만드는 식마다 세는 코드가 들어갑니다 (AOT, Native JS 생성도 같음)
    /// </summary>
    public long MemoryLimit { get; set; }
    /// <summary>
    /// 실행 한 번(<see cref="Script.Run"/>, <see cref="Script.Call(Action, CancellationToken)"/>)에 쓸수 있는 시간 (null이면 제한 없음: 기본값).
    /// 넘으면 취소한 것처럼 멈추고 <see cref="JyunoLimitException"/> (<see cref="JyunoErrorCode.Time"/>). 부르는 쪽의 취소 토큰과 함께 쓸수 있습니다.
    /// 호스트 함수 안에서 보낸 시간도 세지만, 호스트 함수를 중간에 멈추지는 못합니다. 만든 JavaScript 코드에는 적용되지 않습니다
    /// </summary>
    public TimeSpan? TimeLimit
    {
        get => timeLimit;
        set => timeLimit = value is null || value > TimeSpan.Zero && value.Value.TotalMilliseconds <= int.MaxValue - 1
            ? value : throw new ArgumentOutOfRangeException(nameof(value) , "0보다 크고 24일보다 짧아야 합니다. 제한을 끄려면 null을 넣으세요.");
    }
    TimeSpan? timeLimit;
    /// <summary>import를 어디까지 허용할지 (기본값 <see cref="ImportPolicy.Disabled"/>)</summary>
    public ImportPolicy Import { get; set; } = ImportPolicy.Disabled;
    /// <summary>문자열로 넘긴 코드의 import가 상대 경로를 찾는 기준 디렉토리 (null이면 현재 디렉토리)</summary>
    public string? ImportBase { get; set; }
    /// <summary>실행 방식을 정하지 않고 컴파일할 때 쓰는 방식</summary>
    public ExecutionMode DefaultMode { get; set; } = ExecutionMode.Interpret;
    /// <summary>
    /// 숫자, char, bool 사이와 <c>T?</c> → <c>T</c>의 암묵적 형변환 규칙 (기본값 <see cref="ConversionMode.Widening"/>: C#처럼 넓어지는 것만).
    /// 컴파일할 때 쓰므로 바꾼 뒤에 컴파일한 스크립트부터 적용됩니다. AOT와 Native JS 코드를 만들 때도 씁니다
    /// (<see cref="CSharpOptions.Conversion"/>, <see cref="JavaScriptOptions.Conversion"/>로 따로 정할 수도 있음).
    /// </summary>
    public ConversionMode Conversion { get; set; } = ConversionMode.Widening;
    /// <summary>
    /// 컴파일이 끝날 때 경고마다 한번 부름 (<see cref="Compile"/>, <see cref="ReplSession"/>, 실행 중의 import, AOT와 Native JS 생성 모두).
    /// null이면 알리지 않습니다 (<see cref="Script.Warnings"/>로 볼수 있음). 컴파일 오류가 있으면 경고 없이 오류만 납니다
    /// </summary>
    public Action<Diagnostic>? OnWarning { get; set; }

    // ---------- 이름 넣기 ----------

    /// <summary>Jyuno의 라이브러리 묶음을 넣음</summary>
    [DynamicDependency(LibraryLoader.Members , typeof(ConsoleLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(MathLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(RandomLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(ShuffleLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(ArrayRandomLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(GuidLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(TimeLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(ClockLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(StopwatchLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(ThreadLibrary))]
    [DynamicDependency(LibraryLoader.Members , typeof(ThreadingLibrary))]
    [UnconditionalSuppressMessage("Trimming" , "IL2062" , Justification = "라이브러리 클래스의 멤버는 [DynamicDependency]로 보존됨")]
    [UnconditionalSuppressMessage("Trimming" , "IL2072" , Justification = "라이브러리 클래스의 멤버는 [DynamicDependency]로 보존됨")]
    public Runtime AddLibrary(params JyunoLibrary[] libraries)
    {
        foreach (var lib in libraries)
            foreach (var t in lib.Types)
                LibraryLoader.AddType(Root , t , host: false , Registry);
        return this;
    }

    /// <summary>
    /// 정적 클래스의 public static 메서드, 상수, 프로퍼티를 넣음. 네임스페이스는 <see cref="JyunoNamespaceAttribute"/>(없으면 클래스 이름).
    /// 첫 매개변수가 <see cref="ExecContext"/>인 메서드는 실행 문맥을 받습니다. <see cref="PureAttribute"/>가 붙은 메서드는 미리 계산할수 있습니다.
    /// <remarks>
    /// NativeAOT로 게시할 때 트리밍이 이 클래스의 public 메서드, 필드, 프로퍼티를 지우지 않도록 표시되어 있습니다
    /// (<c>AddType(typeof(Api))</c>처럼 타입을 바로 넘기면 됨).
    /// </remarks>
    public Runtime AddType([DynamicallyAccessedMembers(LibraryLoader.Members)] Type staticClass)
    {
        LibraryLoader.AddType(Root , staticClass , host: true , Registry);
        return this;
    }

    /// <summary>
    /// 함수를 넣음. 이름에 점이 있으면 그 네임스페이스에 들어갑니다 (<c>"Game.Spawn"</c>은 <c>Game</c> 네임스페이스).
    /// 같은 이름에 여러번 넣으면 오버로드가 됩니다 (매개변수가 같으면 바꿈).
    /// </summary>
    /// <param name="pure">같은 인자면 같은 결과이고 밖에 영향이 없음 (상수 인자면 미리 계산, constexpr에서 쓸수 있음)</param>
    public Runtime AddFunction(string name , Delegate function , bool pure = false)
    {
        LibraryLoader.AddFunction(Root , name , function ?? throw new ArgumentNullException(nameof(function)) , pure);
        return this;
    }

    /// <summary>인자를 object?[]로 받는 함수 (인자 개수와 타입을 검사하지 않고, 결과는 object?)</summary>
    public Runtime AddVariadicFunction(string name , Func<object?[] , object?> function)
    {
        LibraryLoader.AddVariadic(Root , name , function ?? throw new ArgumentNullException(nameof(function)));
        return this;
    }

    /// <summary>스크립트가 읽고(쓰는) 값. setter가 없으면 읽기 전용</summary>
    public Runtime AddProperty<T>(string name , Func<T> getter , Action<T>? setter = null)
    {
        LibraryLoader.AddProperty(Root , name , getter ?? throw new ArgumentNullException(nameof(getter)) , setter);
        return this;
    }

    /// <summary>상수 (숫자, 문자열 등은 컴파일할 때 값이 들어감)</summary>
    public Runtime AddConstant<T>(string name , T value)
    {
        LibraryLoader.AddConstant(Root , name , value);
        return this;
    }

    // ---------- 컴파일과 실행 ----------

    /// <summary>코드를 컴파일 (문법, 이름, 타입 오류는 <see cref="JyunoCompileException"/>)</summary>
    /// <param name="file">오류 메시지와 import의 기준이 되는 파일 경로 (없으면 null)</param>
    public Script Compile(string source , string? file = null , ExecutionMode? mode = null)
    {
        var program = new ScriptProgram(this , mode ?? DefaultMode);
        program.Backend = Script.CreateBackend(program);
        var unit = program.CompileUnit(source ?? throw new ArgumentNullException(nameof(source)) , file);
        return new Script(program , unit);
    }

    /// <summary>파일을 읽어서 컴파일 (이 파일은 <see cref="Import"/> 설정과 관계없이 읽음)</summary>
    public Script CompileFile(string path , ExecutionMode? mode = null) => Compile(File.ReadAllText(path) , Path.GetFullPath(path) , mode);

    /// <summary>컴파일하고 바로 실행 (최상위의 return 값)</summary>
    public object? Run(string source , ExecutionMode? mode = null , CancellationToken token = default) => Compile(source , null , mode).Run(token);

    /// <summary>값을 스크립트의 <c>Console.WriteLine</c>이 출력하는 모양의 글자로 (<c>true</c>, <c>null</c>, <c>[1, 2, 3]</c>, <c>Point { X = 1 }</c>). 문화권과 관계없이 같음</summary>
    public static string Show(object? value) => Values.Show(value);

    /// <summary>
    /// AOT(Native C#): 코드를 컴파일해서 같은 일을 하는 C# 코드로 바꿈 (문법, 이름, 타입 오류는 <see cref="JyunoCompileException"/>).
    /// 만든 클래스의 <c>Run(runtime)</c>은 실행할 때 컴파일하지 않으므로 NativeAOT, IL2CPP처럼 JIT가 없는 곳에서도 빠르게 돕니다.
    /// 호스트 함수(<see cref="AddFunction"/> 등)는 실행할 때 넘긴 런타임에서 이름으로 찾습니다.
    /// 상수 계산은 모두 올발라야 합니다: <c>5 / 0</c>처럼 언제나 오류가 나는 계산은 실행할 때로 미루지 않고 컴파일 오류입니다.
    /// </summary>
    /// <param name="file">오류 메시지와 import의 기준이 되는 파일 경로 (없으면 null)</param>
    public string GenerateCSharp(string source , string? file = null , CSharpOptions? options = null)
    {
        var program = new ScriptProgram(this , ExecutionMode.Interpret);
        program.Backend = Script.CreateBackend(program);
        program.Conversion = options?.Conversion ?? Conversion;
        program.ValidConstantsOnly = true;
        var unit = program.CompileUnit(source ?? throw new ArgumentNullException(nameof(source)) , file);
        return Aot.CSharpGenerator.Generate(program , unit , options ?? new CSharpOptions());
    }

    /// <summary>파일을 읽어서 C# 코드로 바꿈 (<see cref="GenerateCSharp"/>)</summary>
    public string GenerateCSharpFile(string path , CSharpOptions? options = null) =>
        GenerateCSharp(File.ReadAllText(path) , Path.GetFullPath(path) , options);

    /// <summary>
    /// Native JS: 코드를 컴파일해서 JavaScript 파일 하나로 바꿈. 런타임이 들어 있어서 Node.js나 브라우저에서 따로 설치할 것 없이 돕니다.
    /// 만든 파일은 <c>JyunoProgram.run({ write, readLine, host })</c>로 실행하고, Node.js로 바로 실행하면 표준 입출력을 씁니다.
    /// 스레드, decimal, 실행 중에 경로를 정하는 import, 호스트가 넣은 값(속성)은 쓸수 없습니다 (<see cref="JyunoException"/>).
    /// 호스트 함수는 실행할 때 <c>host</c>에 전체 이름(예: <c>Game.Score</c>)으로 넣어 줍니다.
    /// </summary>
    public string GenerateJavaScript(string source , string? file = null , JavaScriptOptions? options = null)
    {
        var program = new ScriptProgram(this , ExecutionMode.Interpret);
        program.Backend = Script.CreateBackend(program);
        program.Conversion = options?.Conversion ?? Conversion;
        var unit = program.CompileUnit(source ?? throw new ArgumentNullException(nameof(source)) , file);
        return Aot.JavaScriptGenerator.Generate(program , unit , options ?? new JavaScriptOptions());
    }

    /// <summary>파일을 읽어서 JavaScript 코드로 바꿈 (<see cref="GenerateJavaScript"/>)</summary>
    public string GenerateJavaScriptFile(string path , JavaScriptOptions? options = null) =>
        GenerateJavaScript(File.ReadAllText(path) , Path.GetFullPath(path) , options);

    /// <summary>한 줄(조각)씩 실행하는 대화형 세션</summary>
    public ReplSession CreateRepl(ExecutionMode? mode = null) => new(this , mode ?? DefaultMode);
}

/// <summary>컴파일한 스크립트. <see cref="Run"/>할 때마다 전역 변수를 처음 상태로 두고 처음부터 실행합니다.</summary>
/// <remarks>
/// 한 Script는 한번에 한 실행만 됨 (전역 변수와 실행 상태가 하나). 같은 스크립트를 여러 개 띄우거나 동시에 실행하려면
/// <see cref="CreateInstance"/>로 상태를 따로 만드세요. 다시 컴파일하지 않습니다.
/// </remarks>
public sealed class Script
{
    internal Script(ScriptProgram program , UnitInfo unit) : this(program , unit , program.Context) { }

    Script(ScriptProgram program , UnitInfo unit , ExecContext state)
    {
        this.program = program;
        this.unit = unit;
        this.state = state;
    }

    readonly ScriptProgram program;
    readonly UnitInfo unit;
    // 이 인스턴스의 전역 변수, 함수 값, 실행 상태
    readonly ExecContext state;

    /// <summary>
    /// 컴파일한 코드는 함께 쓰고 실행 상태(전역 변수, 함수 값, import한 파일의 실행, 토큰과 한도)는 따로 가지는 새 인스턴스.
    /// 전역 변수는 처음 값으로 시작하고, 서로 다른 인스턴스는 다른 스레드에서 동시에 실행할수 있습니다
    /// </summary>
    /// <remarks>
    /// 호스트 함수와 출력은 같은 <see cref="Runtime"/>의 것을 함께 씀.
    /// 스크립트가 직접 정의한 <c>ToString</c>이나 <c>==</c>를 호스트가 실행 밖에서 부르면 처음 인스턴스의 전역 변수를 봄 (<see cref="Call(Action, CancellationToken)"/> 안에서는 그 인스턴스의 것)
    /// </remarks>
    public Script CreateInstance() => new(program , unit , program.NewContext());

    public ExecutionMode Mode => program.Mode;

    /// <summary>컴파일 경고 (null일수 있는 값을 null이 아닌 타입에 넣는 등). 실행 중에 불러온 import의 경고는 불러온 뒤에 들어옵니다</summary>
    public IReadOnlyList<Diagnostic> Warnings => program.WarningsFrom(0);

    /// <summary>마지막 실행이 만든 문자열, 배열, 컬렉션, 객체의 어림 크기 합계 (바이트, <see cref="Runtime.MemoryLimit"/>이 꺼져 있으면 0)</summary>
    public long MemoryUsed => state.MemoryUsed;

    internal static Backend CreateBackend(ScriptProgram program) => program.Mode == ExecutionMode.Jit
        ? new Jit.JitCompiler(program)
        : new Interpret.Interpreter(program , program.Context);

    /// <summary>실행하고 최상위의 return 값을 돌려줌</summary>
    /// <exception cref="InvalidOperationException">이 Script가 아직 실행 중 (다른 스레드나, 이 스크립트가 부른 호스트 함수에서)</exception>
    public object? Run(CancellationToken token = default)
    {
        return Start(state , token , fresh: true , () => {
            state.Executed.Add(unit);
            return program.Backend.RunUnit(state , unit);
        });
    }

    /// <summary>
    /// 실행이 끝난 뒤에 스크립트 함수를 부름: <c>script.Call(() => onTick(dt) , token)</c>.
    /// <see cref="Run"/>처럼 부를 때마다 취소 토큰과 한도(<see cref="Runtime.TimeLimit"/>, <see cref="Runtime.MemoryLimit"/>, <see cref="Runtime.CallDepthLimit"/>)를 새로 받고,
    /// 오류의 모양과 줄 번호도 <see cref="Run"/>과 같습니다. 전역 변수는 그대로 이어 씁니다
    /// </summary>
    /// <param name="body"><see cref="GetFunction"/>이나 호스트 함수로 받은 스크립트 함수를 부르는 코드</param>
    /// <param name="token">취소하면 <paramref name="body"/>가 부른 스크립트가 멈추고 <see cref="OperationCanceledException"/></param>
    /// <remarks>
    /// 스크립트 함수를 그냥 부르면 끝난 실행의 토큰을 쓰지 않으므로 무한 반복을 멈출 방법이 없고 만든 값도 세지 않습니다.
    /// 실행 중에 호스트 함수 안에서 부르는 콜백은 그 실행의 토큰과 한도를 쓰므로 Call 없이 바로 부르세요.
    /// </remarks>
    /// <exception cref="InvalidOperationException">이 Script가 아직 실행 중</exception>
    public void Call(Action body , CancellationToken token = default)
    {
        if (body is null)
            throw new ArgumentNullException(nameof(body));
        Start(state , token , fresh: false , () => {
            body();
            return null;
        });
    }

    /// <summary><see cref="Call(Action, CancellationToken)"/>과 같고 <paramref name="body"/>의 값을 돌려줌</summary>
    public T Call<T>(Func<T> body , CancellationToken token = default)
    {
        if (body is null)
            throw new ArgumentNullException(nameof(body));
        T result = default!;
        Start(state , token , fresh: false , () => {
            result = body();
            return null;
        });
        return result;
    }

    /// <summary>
    /// 인스턴스 하나의 실행 한 번. 이미 실행 중이면 전역 변수와 실행 상태가 섞여서 틀린 값이 나오므로 오류.
    /// 메인이 끝나면 남은 스레드는 중지 (yield 밖을 실행중이면 yield에 오거나 끝날 때까지 기다림).
    /// 메인이 오류 없이 끝났는데 Join하지 않은 스레드가 오류로 끝났으면 그 오류를 던짐 (메인의 오류가 먼저)
    /// </summary>
    /// <param name="ctx">인스턴스의 메인 문맥</param>
    /// <param name="fresh">처음부터 (전역 변수를 처음 값으로 두고 import를 다시 실행)</param>
    internal static object? Start(ExecContext ctx , CancellationToken token , bool fresh , Func<object?> main)
    {
        if (Interlocked.CompareExchange(ref ctx.Running , 1 , 0) != 0)
            throw new InvalidOperationException("이미 실행 중입니다. 같은 스크립트를 동시에 실행하려면 CreateInstance로 인스턴스를 따로 만드세요.");
        try
        {
            ctx.Begin(token , fresh);
            if (fresh)
                ctx.ResetGlobals();
            object? result;
            try
            {
                result = execute(ctx , main);
            }
            catch (Exception e)
            {
                ctx.FinishThreads(abort: e is JyunoLimitException);
                throw;
            }
            if (ctx.FinishThreads() is Exception failure)
                Errors.Throw(failure);
            return result;
        }
        catch (OperationCanceledException e) when (ctx.TimedOut)
        {
            throw ctx.TimeError(e);
        }
        finally
        {
            ctx.End();
            Volatile.Write(ref ctx.Running , 0);
        }
    }

    static object? execute(ExecContext ctx , Func<object?> run)
    {
        int depth = ctx.Depth;
        var outer = ExecContext.Current;
        ExecContext.Current = ctx;
        try
        {
            return run();
        }
        catch (Exception e) when (ctx.CaptureFilter(e))
        {
            ctx.Depth = depth;
            var finished = Errors.Finish(e , ctx);
            if (finished == e)
                throw;
            Errors.Throw(finished);
            throw;
        }
        finally
        {
            ExecContext.Current = outer;
        }
    }

    /// <summary>전역 변수의 값 (실행한 뒤에 읽음)</summary>
    public object? GetGlobal(string name) => global(name).Get();

    /// <summary>전역 변수에 값을 넣음 (타입이 맞아야 함)</summary>
    public void SetGlobal(string name , object? value) => global(name).Set(value);

    Cell global(string name) =>
        findName(name) is VariableSymbol { Scope: VarScope.Global , Const: false } v
            ? state.GlobalCell(program.SlotOf(v) , v.Type.Find().Clr)
            : throw new ArgumentException($"전역 변수 '{name}'이(가) 없습니다.");

    // 다른 인스턴스가 실행 중에 import를 컴파일하고 있을수 있음
    Symbol? findName(string name)
    {
        lock (program.CompileLock)
            return program.FindName(unit , name);
    }

    /// <summary>
    /// 스크립트 함수를 델리게이트로 (호스트가 콜백으로 부름, 토큰과 한도를 주려면 <see cref="Call(Action, CancellationToken)"/> 안에서). 타입을 적지 않은 함수는 <typeparamref name="TDelegate"/>의 타입으로 만듭니다.
    /// </summary>
    /// <exception cref="ArgumentException">함수가 없거나 그 델리게이트로 쓸수 없음 (예외 없이 확인하려면 <see cref="TryGetFunction"/>)</exception>
    public TDelegate GetFunction<TDelegate>(string name) where TDelegate : Delegate =>
        find<TDelegate>(name , out bool exists) ?? throw new ArgumentException(exists
            ? $"함수 '{name}'을(를) {typeof(TDelegate).Name}(으)로 쓸수 없습니다." : $"함수 '{name}'이(가) 없습니다.");

    /// <summary>
    /// <see cref="GetFunction"/>과 같지만 함수가 없거나 매개변수와 반환 타입이 맞지 않으면 예외 대신 false.
    /// 스크립트가 선택해서 만드는 콜백(<c>OnStart</c> 등)을 찾을 때 씁니다
    /// </summary>
    public bool TryGetFunction<TDelegate>(string name , [NotNullWhen(true)] out TDelegate? function) where TDelegate : Delegate
    {
        function = find<TDelegate>(name , out _);
        return function is not null;
    }

    TDelegate? find<TDelegate>(string name , out bool exists) where TDelegate : Delegate
    {
        var ft = Unifier.FromClr(typeof(TDelegate) , null) as FuncType
            ?? throw new ArgumentException("Func<...> 또는 Action<...>이어야 합니다.");
        var f = findName(name ?? throw new ArgumentNullException(nameof(name))) as FunctionSymbol;
        exists = f is not null;
        if (f is null)
            return null;
        // 이 타입의 인스턴스가 없으면 새로 만듦
        FunctionInstance? inst;
        lock (program.CompileLock)
            inst = f.Instances.FirstOrDefault(i => i.FuncType.Clr == typeof(TDelegate)) ?? program.InstantiateForHost(f , ft);
        return inst is null ? null : (TDelegate)program.Backend.GetValue(inst , state);
    }

    /// <summary>
    /// 스크립트가 선언한 함수 (선언한 순서). 네임스페이스 안의 것과 import한 파일의 것도 있고, 클래스의 메서드와 연산자 오버로드는 없습니다.
    /// 실행 중에 불러온 import의 함수는 불러온 뒤에 들어옵니다
    /// </summary>
    public IReadOnlyList<ScriptFunction> Functions => program.FunctionsOf(unit);
}

/// <summary>스크립트가 선언한 함수의 모양 (<see cref="Script.Functions"/>)</summary>
public sealed class ScriptFunction
{
    internal ScriptFunction(FunctionSymbol f)
    {
        Name = f.FullName;
        Parameters = f.Decl.Params.Select((p , i) => new ScriptParameter(p.Name , (f.DeclaredParams[i]?.Find().Show() ?? p.Type?.ToString()) ?? "auto" , p.Default is not null)).ToArray();
        ReturnType = (f.DeclaredReturn?.Find().Show() ?? f.Decl.ReturnType?.ToString()) ?? "auto";
        TypeParameters = f.Decl.TypeParams.Select(t => t.Name).ToArray();
    }

    /// <summary><see cref="Script.GetFunction"/>에 넣는 이름 (네임스페이스 안이면 <c>Geo.Area</c>)</summary>
    public string Name { get; }
    public IReadOnlyList<ScriptParameter> Parameters { get; }
    /// <summary>반환 타입 (스크립트의 표기, 적지 않았으면 auto)</summary>
    public string ReturnType { get; }
    /// <summary>제네릭 함수의 타입 매개변수 이름 (제네릭이 아니면 비어 있음)</summary>
    public IReadOnlyList<string> TypeParameters { get; }

    /// <summary>스크립트의 선언 모양: <c>int Add { int a, int b }</c></summary>
    public override string ToString() => $"{ReturnType} {Name}{(TypeParameters.Count > 0 ? $"<{string.Join(", " , TypeParameters)}>" : "")}"
        + (Parameters.Count > 0 ? $" {{ {string.Join(", " , Parameters)} }}" : "");
}

/// <summary><see cref="ScriptFunction"/>의 매개변수</summary>
public sealed class ScriptParameter
{
    internal ScriptParameter(string name , string type , bool optional)
    {
        Name = name;
        Type = type;
        IsOptional = optional;
    }

    public string Name { get; }
    /// <summary>타입 (스크립트의 표기, 적지 않았으면 auto)</summary>
    public string Type { get; }
    /// <summary>기본값이 있어서 스크립트에서 부를 때 뺄수 있음 (호스트의 델리게이트는 모든 인자를 넘김)</summary>
    public bool IsOptional { get; }

    public override string ToString() => $"{Type} {Name}";
}

/// <summary>
/// 대화형 실행: 조각(한 줄이나 여러 줄)마다 컴파일하고 실행합니다. 앞 조각의 변수와 함수를 뒤 조각에서 씁니다 (C# Interactive와 같음).
/// 조각이 끝날 때 타입이 정해지지 않은 변수는 기본 타입(long/double)이 됩니다.
/// </summary>
public sealed class ReplSession
{
    internal ReplSession(Runtime runtime , ExecutionMode mode)
    {
        program = new ScriptProgram(runtime , mode) { Interactive = true };
        program.Backend = Script.CreateBackend(program);
    }

    readonly ScriptProgram program;
    UnitInfo? last;
    int warnings;

    public ExecutionMode Mode => program.Mode;

    /// <summary>마지막 조각의 컴파일 경고</summary>
    public IReadOnlyList<Diagnostic> Warnings => program.WarningsFrom(warnings);

    /// <summary>마지막 실행이 만든 문자열, 배열, 컬렉션, 객체의 어림 크기 합계 (바이트, <see cref="Runtime.MemoryLimit"/>이 꺼져 있으면 0)</summary>
    public long MemoryUsed => program.Context.MemoryUsed;

    /// <summary>조각을 실행. 마지막 문장이 값이면 그 값을 돌려줌 (컴파일 오류면 이 조각은 없던 것이 됨)</summary>
    /// <exception cref="InvalidOperationException">앞 조각이 아직 실행 중</exception>
    public object? Execute(string code , CancellationToken token = default)
    {
        var ctx = program.Context;
        // 실행 중에 컴파일하면 앞 조각이 쓰는 이름이 바뀜 (실행을 시작할 때도 확인함)
        if (Volatile.Read(ref ctx.Running) != 0)
            throw new InvalidOperationException("앞 조각이 아직 실행 중입니다.");
        warnings = program.Warnings.Count;
        var unit = program.CompileUnit(code , null , interactive: true , previous: last);
        last = unit;
        return Script.Start(ctx , token , fresh: false , () => {
            ctx.Executed.Add(unit);
            return program.Backend.RunUnit(ctx , unit);
        });
    }
}
