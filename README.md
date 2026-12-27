# Jyuno

작고 가벼운 언어 Jyuno 입니다.  
[소개 사이트 & 플레이그라운드](https://jyunrcaea.github.io/JyunoWeb) · [위키](https://github.com/jyunrcaea/Jyuno/wiki)

> 이 분기(`next`)는 **Jyuno 2.0 프리뷰**입니다. 문법과 C# API가 1.x와 다릅니다.
> 1.x는 `master` 분기와 NuGet의 1.x 버전을 쓰세요. 위키 문서는 아직 1.x 기준입니다.

## 목적
C# 프로그램에 플러그인 기능을 쉽게 추가할수 있도록 하기위해 만들었습니다.<br>
개발하고 있는 C# 프로그램에 이 라이브러리를 추가해서 함수 몇몇개만 추가해주면, 쉽게 플러그인 기능을 만들수 있습니다!

### 왜 새로운 언어인가?
ironpython을 사용한 python 모듈을 실행하거나, C#/F# 모듈을 직접 실행하는 방법도 있습니다.  
하지만 이런 방법의 문제점은 해당 스크립트가 파일을 임의로 조작하거나, 정보를 유출하는 등, 안전한 스크립트인지 확인할 방도가 없다는겁니다.  
Jyuno 스크립트는 프로그램이 넣어준 함수만 쓸수 있으므로, 처음부터 파일을 다루는 함수를 넣지 않으면 스크립트는 파일을 건드릴수 없습니다.

## 2.0에서 바뀐 것
- 중괄호 블록, 네임스페이스, `using`, `import`, .NET 이름의 라이브러리 (`Console.WriteLine`, `List.Add`)
- .NET 기본 자료형 (`int`, `long`, `double`, `string`, `T?` 등)과 타입 추론: 타입을 적지 않아도 되지만, 타입 오류는 실행하기 전에 나옵니다.
- 함수 선언 `long Mul { int x, long y => ... }`(호이스팅됨), `auto` 함수, 함수 값 `:F`, 람다 `{ x => x * 2 }`, `constexpr`, 연산자 오버로드 `Vec2 operator+ { Vec2 a, Vec2 b => ... }` (preview.5)
- 배열 `int[]`, `int[10]`, `int[] n`, 컬렉션 식 `[1, 2, 3]`(받는 자리의 타입을 따름, 없으면 배열), 슬라이스 `xs[1..^2]`, 스프레드 `[1, ...xs]`, F#의 `Array` 모듈 전체(`Array.Map`, `Array.Fold` 등), 튜플 (preview.5)
- 컴파일할 때 정해지는 값: 상수만 받는 매개변수 `auto addconst { constexpr int x, constexpr y => x + y }`, 상수 컬렉션 `constexpr fibo = [0, 1, 1, 2]`(`fibo[3]`도 상수, 변수에 넣으면 복사), 상수 묶음 `enum Num { One = 1, 4 = Four }`, `switch x [ 1 => "one", "more" ]`. `enum`과 `switch`는 이제 키워드라서 이름으로 쓸수 없습니다 (preview.7)
- 실행 방식 두 가지 (Interpret, JIT). 결과는 같고, JIT가 더 빠릅니다.
- 멤버 호출 `s.Trim`, `xs.Add 4`와 스레드 `Jyuno.Thread { }`, `yield { }`, `lock { }` (프리뷰)
- AOT(Native C#)와 Native JS: 스크립트를 C# 코드나 JavaScript 파일 하나로 바꿈 (프리뷰)
- 최적화: 측정 프로그램 24개의 평균으로 preview.7보다 JIT는 4.6배, AOT는 5.3배, Native JS는 3.9배 빠름. AOT는 상수 계산이 모두 올바를 때만 빌드하고(`5 / 0`은 컴파일 오류), 이전 버전으로 만든 C# 코드는 다시 만들어야 합니다 (preview.8)
- 클래스, 구조체, 인터페이스: 상속 `base = Animal "meow"`, 가상 함수, 형변환 `a -> Cat`, `this` (프리뷰)
- 구조체의 인터페이스 구현 (인터페이스에 넣으면 C#처럼 복사본), 인터페이스의 프로퍼티 `int Count, get, set`, 메서드를 함수 값으로 `:p.Move` (만든 순간의 값을 붙잡음)
- 사용자 제네릭 `T Max<INumber T> { T a, T b => ... }`, `class Box<T> { ... }`, `interface ISource<T> { ... }`: 타입 인자는 부를 때 추론하고 못 하면 `Max<int> a b`. 제약은 꺾쇠 안에 `<IEnumerable T, struct U, class V>` (`where` 없음). .NET 7+ generic math 인터페이스(`INumberBase`, `INumber` 등)는 netstandard2.1 빌드에서도 Jyuno가 대신 제공
- `private` 멤버, 프로퍼티 `int Day, get { day }, private set { x => day = x }`, 인덱서 `bool this[], get { i => ... }`, 식 하나인 본문의 `return` 생략 `auto Twice { x => x * 2 }` (preview.5)
- 형변환 옵션 `Runtime.Conversion`: 기본(`Widening`)은 C#처럼 넓어지는 변환만 자동(`int` → `long`, `int` → `double`, `char` → `int`), 엄격(`Strict`)은 타입이 다른 숫자끼리 모두 형변환을 적음, 관대(`Lenient`)는 C 계열처럼 좁아지는 쪽(`int i = someLong`)과 숫자 ↔ `bool`(`bool on = 2`, `if count { }`, `true + 1`)도 자동. AOT와 Native JS를 만들 때도 같은 옵션
- null을 확인하지 않은 값을 null이 아닌 타입에 넣기 (`string s = Console.ReadLine`): 엄격은 오류, 기본은 경고(`Script.Warnings`, `Runtime.OnWarning`)하고 변환, 관대는 그냥 변환. 정말 null이면 그 줄에서 실행 오류. 필드(`a.Next`)도 null을 확인한 뒤에는 `?`가 빠진 타입
- 선언(`auto x`, `int x`)은 언제나 지역 변수: 같은 이름의 전역 변수가 있어도 바뀌지 않고, 최상위의 `if`, `for` 블록 안에서 선언한 변수는 그 블록에만 있음. 선언하지 않은 `x = 값`은 전처럼 같은 이름의 전역 변수를 바꿈
- 정수 계산이 넘치면 오류이고 순환은 `unchecked { }`에서만, 값을 넣지 않았을 수 있는 변수를 읽으면 컴파일 오류, 직접 정의한 `==`·`<`·`ToString`을 라이브러리와 출력도 씀, 나중에 문법이 될 단어(`is`, `as`, `static`, `async` 등)는 예약어 (preview.8 이후)
- 문자열 보간 `$"{name}: {x:F2}"`, 기본값 매개변수 `int Area { int w 1, int h 2 => w * h }` (preview.8 이후)
- 호스트 API: 믿지 못하는 코드를 위한 `Runtime.CreateSandboxed`와 `TimeLimit`, 동시에 실행하는 `Script.CreateInstance`, 콜백마다 토큰과 한도를 주는 `Script.Call`, 호스트 객체의 멤버 `[JyunoMember]`, 오류를 구분하는 `JyunoErrorCode`, [호환을 보장하는 범위](#호환을-보장하는-범위) (preview.8 이후)
- 표준 API: Dictionary 리터럴 `["a": 1]`과 HashSet, Queue, Stack, PriorityQueue, 크기 제한 없는 정수 `bigint`(`10n`), Json(`Parse`, `Stringify`, 타입으로 읽는 `Deserialize`), `DateTime`/`TimeSpan`/`Stopwatch`, `String.Format`과 `StringBuilder`, 시드를 정한 `Random.New 42`, Base64, SHA-256 (프리뷰)

언어 문법은 [Language/README.md](Language/README.md)를 보세요.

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

## 설치
NuGet에서 설치할수 있습니다. (2.0은 프리뷰입니다)
```
dotnet add package Jyuno --prerelease
```
.NET Standard 2.1(.NET Core 3.0 이상, .NET 5~10, Mono, Unity 2021.2 이상)과 .NET 11 이상을 지원합니다.

## 실행

```cs
using Jyuno;

var runtime = Runtime.CreateSandboxed();             // 플러그인처럼 믿지 못하는 코드: 실행 한 번에 메모리 64MB, 5초
runtime.AddLibrary(JyunoLibrary.Default);           // Console, Math, Random, Time(Wait)

Script script = runtime.CompileFile("main.uno");     // 문법, 이름, 타입 오류는 JyunoCompileException
object? result = script.Run();                       // 최상위의 return 값, 실행 오류는 JyunoException
```
- `Runtime.CreateSandboxed()`는 `new Runtime()`에 `MemoryLimit` 64MB, `TimeLimit` 5초, 빈 `In`을 정한 것입니다. 값은 만든 뒤에 바꿀수 있습니다.
- `new Runtime()`은 메모리와 시간에 한도가 없습니다. 직접 쓴 스크립트에 쓰세요. 호출 깊이의 한도와 import 막기는 둘 다 같습니다.
- 스크립트가 할수 있는 일은 넣은 라이브러리와 호스트 함수가 정합니다. 호스트 함수가 하는 일(파일, 네트워크, 오래 걸리는 계산)은 한도가 막지 못하고, 프로세스를 나눈 것과 같은 격리는 아닙니다.

### 런타임(Runtime)
스크립트가 쓸 함수와 값, 실행 설정을 담습니다. 여기서 컴파일한 스크립트는 런타임의 이름을 쓰고, 스크립트가 선언한 이름은 다른 스크립트에 보이지 않습니다.

| 멤버 | |
|---|---|
| `AddLibrary(JyunoLibrary...)` | Jyuno의 라이브러리 묶음. `new Runtime()`에는 계산만 하는 묶음(String, Char, Convert, List, Array, 컬렉션, BigInt, Json, DateTime/TimeSpan 계산, StringBuilder, Base64, Hash, 시드 Random)과 `Jyuno.Add`/`Jyuno.Sub`만 있고, `JyunoLibrary.Console`, `Math`, `Random`(시드 없는 난수, Guid), `Time`(Wait, `DateTime.Now`, Stopwatch, 묶은 것 `Default`)은 넣어야 씁니다. 스레드 `JyunoLibrary.Thread`는 `Default`에 없습니다 (아래). |
| `AddFunction(name, delegate, pure)` | 호스트 함수. `"Game.Spawn"`처럼 점이 있으면 `Game` 네임스페이스에 들어갑니다. 같은 이름에 여러번 넣으면 오버로드가 됩니다. |
| `AddVariadicFunction(name, Func<object?[], object?>)` | 인자 개수와 타입을 검사하지 않는 함수 |
| `AddProperty<T>(name, getter, setter)` | 스크립트가 읽고(쓰는) 값 |
| `AddConstant<T>(name, value)` | 상수 |
| `AddType(typeof(정적 클래스))` | 정적 클래스의 public static 메서드, 상수, 프로퍼티. 네임스페이스는 `[JyunoNamespace("Game")]`. 호스트의 타입은 `[JyunoType(typeof(Player))]`로 이름을 넣고, `[JyunoExtends(typeof(Player))]`를 붙이면 `Player` 값에 `p.Heal 5`처럼 멤버로 부름 ([호스트 객체](#호스트-객체-jyunomember)) |
| `Out`, `In` | Console 함수가 쓰는 곳 (`In`이 끝나면 `Console.ReadLine`은 null) |
| `CallDepthLimit` | 함수 호출 깊이의 상한 (기본 1000) |
| `MaxThreads` | 스크립트가 한번에 실행할수 있는 스레드 수 (기본 16) |
| `MaxStringLength`, `MaxCollectionCount` | 스크립트와 라이브러리가 만드는 문자열(값을 글로 바꾼 것 포함)의 길이와 컬렉션 원소 수의 상한 (기본 2^26). 넘으면 `JyunoLimitException` |
| `MaxBigIntegerBits`, `MaxJsonDepth` | `bigint`의 비트 수 (기본 262144)와 Json 깊이 (기본 64)의 상한 |
| `MemoryLimit` | 실행 한 번이 만드는 값의 어림 크기 합계 상한 (바이트, 기본 0 = 끔). 넘으면 `JyunoLimitException` (아래) |
| `TimeLimit` | 실행 한 번(`Run`이나 `Call`)의 시간 (기본 null = 끔). 지나면 취소처럼 멈추고 `JyunoLimitException`(`Code`는 `Time`). 호스트 함수 안에서는 멈추지 못하고, 만든 JavaScript에는 적용하지 않음 |
| `Import`, `ImportBase` | import 허용 설정 (아래) |
| `DefaultMode` | 실행 방식의 기본값 (Interpret) |
| `Conversion` | 숫자, `char`, `bool` 사이와 `T?` → `T`의 암묵적 형변환 규칙 (아래) |
| `OnWarning` | 컴파일 경고마다 부르는 함수 (`Action<Diagnostic>`, 기본 null) |
| `Compile(source, file, mode)`, `CompileFile(path, mode)`, `Run(source)` | 컴파일과 실행 |
| `CreateRepl(mode)` | 대화형 실행 (아래) |
| `Runtime.CreateSandboxed()` | 믿지 못하는 코드를 위한 설정의 런타임 (위) |
| `Runtime.Show(value)` | 값을 스크립트의 출력과 같은 모양의 글자로 (`[1, 2, 3]`, `Point { X = 1 }`) |

```cs
runtime.AddFunction("Game.Spawn" , (string name , int count) => world.Spawn(name , count));
runtime.AddFunction("Game.Distance" , (double x , double y) => Math.Sqrt(x * x + y * y) , pure: true);
runtime.AddProperty("Game.Score" , () => score , v => score = v);
```
```
using Game
Spawn "slime" 3
Score += 10
```

- 호스트 함수의 매개변수와 반환 타입은 .NET 타입 그대로입니다 (`int`, `string`, `List<T>`, `Func<...>` 등). `string?` 같은 매개변수는 null을 받지만, `string?`로 돌려주는 값은 스크립트에 `string`으로 보입니다. 스크립트의 람다와 함수 값은 `Func`/`Action`으로 받습니다.
- C#의 기본값이 있는 매개변수(`int count = 1`)는 스크립트에서 뺄 수 있습니다.
- .NET의 enum(`DayOfWeek` 등)은 스크립트에서 그 안의 정수 타입입니다. 매개변수에는 정수를 넘기고, 돌려준 값은 정수로 읽습니다. (`List<DayOfWeek>`처럼 원소가 enum인 컬렉션은 쓸 수 없습니다)
- 첫 매개변수가 `ExecContext`면 스크립트는 그 매개변수를 보지 않고 실행 문맥(`Out`, `In`, `Token`, `Runtime`)이 들어갑니다. `ctx.Token`은 실행이 취소되거나 `TimeLimit`이 지나면 취소되므로, 오래 걸리는 호스트 함수는 이 토큰을 보거나 넘기세요.
- `pure: true`(또는 `[Pure]`)인 함수는 상수 인자면 컴파일할 때 미리 계산하고, `constexpr` 함수 안에서 쓸수 있습니다.

### 호스트 객체 (JyunoMember)
호스트의 클래스를 스크립트에 넘길 때는 `[JyunoMember]`를 붙인 속성과 메서드만 보입니다.

```cs
public class Player
{
    [JyunoMember] public int Hp { get; set; } = 100;
    [JyunoMember] public string Name { get; init; } = "지윤";
    [JyunoMember] public void Heal(int amount) => Hp += amount;
    public void Delete() { /* 표시하지 않았으므로 스크립트에 보이지 않음 */ }
}

[JyunoNamespace("Game"), JyunoType(typeof(Player))]
public static class GameApi
{
    public static Player Me { get; } = new();
}

runtime.AddType(typeof(GameApi));
```
```
using Game
Player p = Me
p.Heal 10
p.Hp -= 3
Console.WriteLine $"{p.Name} {p.Hp}"       // 지윤 107
```
- 부모 클래스와 인터페이스에 붙인 것도 이어받습니다. 오버로드, 기본값 매개변수, 제네릭 메서드도 됩니다. 필드, 인덱서, `ref`/`out` 매개변수는 쓸수 없습니다.
- public인 set이 없으면(`init`, `private set`) 읽기만 됩니다. 구조체의 속성은 복사본이라서 읽기만 됩니다.
- C#의 `?`를 그대로 읽습니다: `Player? Target`은 스크립트에서도 `Player?`이고, `p.Target?.Hp`처럼 씁니다. null인 객체의 멤버를 쓰면 스크립트의 실행 오류(`NullValue`)입니다.
- 호스트의 자식 클래스는 부모 클래스나 인터페이스가 필요한 자리에 그대로 넣습니다.
- 고칠수 없는 타입(다른 라이브러리의 것)에는 `[JyunoExtends(typeof(Vector2))]`를 붙인 정적 클래스의 함수(`static float X(Vector2 v) => v.X`)로 멤버를 더합니다.
- Native JS에서는 호스트 함수가 돌려준 JavaScript 객체의 같은 이름의 속성과 메서드를 씁니다.

### 형변환 옵션 (ConversionMode)
```cs
runtime.Conversion = ConversionMode.Widening;   // 기본값: C#처럼 넓어지는 변환만 자동 (int → long, int → double, char → int), T? → T는 경고하고 변환
runtime.Conversion = ConversionMode.Strict;     // 엄격: 타입이 다른 숫자는 넓어지든 좁아지든 (long)x 처럼 형변환, T? → T는 오류
runtime.Conversion = ConversionMode.Lenient;    // 관대: C 계열처럼 좁아지는 쪽(잘림)과 숫자 ↔ bool, T? → T도 자동
```
- 컴파일할 때 쓰는 규칙이라서 Interpret, JIT, AOT, Native JS의 결과가 같습니다. 바꾼 뒤에 컴파일한 스크립트부터 적용됩니다.
- `GenerateCSharp`와 `GenerateJavaScript`도 런타임의 옵션을 쓰고, `CSharpOptions.Conversion`, `JavaScriptOptions.Conversion`으로 따로 정할 수도 있습니다.
- 규칙은 [Language/README.md](Language/README.md#암묵적-형변환)에 있습니다.

### 스크립트(Script)
| 멤버 | |
|---|---|
| `Run(CancellationToken)` | 전역 변수를 처음 상태로 두고 처음부터 실행. 최상위의 `return` 값을 돌려줌 |
| `Call(() => f(...), CancellationToken)` | `Run`이 끝난 뒤에 스크립트 함수를 부름. 부를 때마다 토큰과 한도를 새로 받음 (아래) |
| `CreateInstance()` | 다시 컴파일하지 않고 전역 변수와 실행 상태를 따로 가지는 새 `Script` (아래) |
| `GetFunction<TDelegate>(name)` | 스크립트 함수를 델리게이트로 (`auto` 함수는 그 타입으로 새로 만듦). 없거나 타입이 다르면 `ArgumentException` |
| `TryGetFunction<TDelegate>(name, out f)` | 같지만 없거나 타입이 다르면 `false`. 스크립트에 있을 때만 부르는 `OnStart` 같은 함수에 씀 |
| `Functions` | 스크립트가 선언한 함수의 목록 (`Name`, `Parameters`, `ReturnType`, `TypeParameters`) |
| `GetGlobal(name)`, `SetGlobal(name, value)` | 전역 변수 (네임스페이스의 변수는 `"Game.score"`처럼 점이 있는 이름) |
| `Mode` | 실행 방식 |
| `Warnings` | 컴파일 경고 (`Diagnostic`마다 파일, 줄, 칸, 메시지, 코드) |

**이벤트마다 스크립트 함수 부르기**
```cs
script.Run();
var onTick = script.GetFunction<Action<double>>("OnTick");
// 프레임마다
script.Call(() => onTick(dt) , token);
```
- `Call`은 `Run`처럼 부를 때마다 취소 토큰과 한도(`TimeLimit`, `MemoryLimit`, `CallDepthLimit`)를 새로 받습니다. 전역 변수는 그대로 이어 씁니다. 값을 돌려받으려면 `int n = script.Call(() => count())`처럼 씁니다.
- 함수를 `Call` 없이 바로 부르면 끝난 `Run`의 토큰을 쓰지 않으므로, 무한 반복을 멈출 방법이 없고 만든 값도 세지 않습니다. 믿지 못하는 코드에는 `Call`을 쓰세요.
- 스크립트가 부른 호스트 함수 안에서 콜백을 부를 때는 그 실행의 토큰과 한도를 쓰므로 `Call` 없이 바로 부릅니다.

**동시에 실행하기**
```cs
var script = runtime.Compile(code);                  // 한번만 컴파일
Parallel.ForEach(rooms , room => {
    var instance = script.CreateInstance();          // 전역 변수가 따로
    instance.Run(token);
    instance.SetGlobal("room" , room.Id);
    instance.Call(instance.GetFunction<Action>("Update") , token);
});
```
- 한 `Script`(인스턴스)는 한번에 한 실행만 됩니다. 실행 중에 `Run`이나 `Call`을 또 부르면 `InvalidOperationException`입니다. 동시에 실행하려면 `CreateInstance`로 나누세요. 스크립트가 `Jyuno.Thread`로 만든 스레드는 괜찮습니다.
- 인스턴스끼리는 컴파일한 코드와 런타임(호스트 함수, 출력)을 함께 쓰므로, 호스트 함수는 여러 스레드에서 불려도 되게 만드세요.

### 스크립트의 스레드 (JyunoLibrary.Thread)
```cs
runtime.AddLibrary(JyunoLibrary.Thread);   // Jyuno.Thread { }, t.Run, t.Pause, t.Stop, t.Join ...
runtime.MaxThreads = 4;
```
- 스크립트가 OS 스레드를 만들므로 `Default`에 없습니다. Unity처럼 메인 스레드에서만 API를 부를수 있는 호스트는 넣지 마세요. 스레드가 호스트 함수를 부르면 그 스레드에서 불립니다.
- `yield`와 `lock`은 키워드라서 항상 있고, 스레드가 없으면 아무 일도 하지 않습니다. yield 밖의 코드에는 비용이 없습니다.
- `Run`이 돌아올 때는 스크립트의 스레드가 모두 끝나 있습니다. 메인이 끝나면 남은 스레드에 중지를 요청하고 기다립니다. `Join`하지 않은 스레드가 오류로 끝났으면 `Run`이 그 오류를 던집니다 (메인의 오류가 먼저).
- `Console` 출력과 입력은 스레드를 처음 만들 때 `TextWriter.Synchronized`로 감쌉니다.
- 호스트가 `GetFunction`으로 받은 함수가 스레드를 시작했으면, 그 스레드는 다음 `Run`이 시작할 때 정리됩니다.

### 실행 방식 (ExecutionMode)
| 방식 | 동작 | 쓰는 곳 |
|---|---|---|
| `Interpret` (기본) | 트리를 타입별 노드로 한번 바꿔 두고 실행. IL을 만들지 않음 | 컴파일이 빨라야 할 때, JIT를 쓸수 없는 곳 (iOS, Unity IL2CPP) |
| `Jit` | 파일과 함수를 Expression 트리로 바꾸고 .NET JIT로 컴파일 | 오래 도는 스크립트 |

두 방식의 결과(출력, 값, 오류 메시지, 줄 번호)는 같고, 테스트가 모든 예제를 두 방식으로 돌려서 비교합니다. 함수는 처음 불릴 때 바꾸거나 컴파일합니다.
실행 중에 컴파일하지 않는 방식으로 [AOT(Native C#)](#aot-native-c)와 [Native JS](#native-js)가 있습니다.

### AOT (Native C#)
스크립트를 C# 코드로 바꿔서 프로그램과 함께 컴파일합니다. 실행할 때 파싱, 타입 검사, IL 생성이 없으므로 시작이 빠르고,
NativeAOT, iOS, Unity IL2CPP처럼 실행 중에 코드를 만들수 없는 곳에서도 컴파일한 코드의 속도로 돕니다.

```cs
// 코드 만들기 (빌드 단계나 도구에서)
var runtime = new Runtime().AddLibrary(JyunoLibrary.Default);
string code = runtime.GenerateCSharpFile("main.uno" , new CSharpOptions { Namespace = "Game" , ClassName = "MainScript" });
File.WriteAllText("MainScript.g.cs" , code);
```
```cs
// 프로그램에서 (만든 파일을 프로젝트에 넣고)
var runtime = new Runtime().AddLibrary(JyunoLibrary.Default);    // 만들 때와 같은 라이브러리와 호스트 함수
object? result = Game.MainScript.Run(runtime , token);
```
- 만든 코드는 같은 버전의 Jyuno 패키지를 참조합니다. 호스트 함수는 실행할 때 넘긴 `Runtime`에서 이름과 매개변수 타입으로 찾고, 없거나 타입이 다르면 오류입니다. public이 아닌 호스트 클래스의 함수도 됩니다.
- 결과(출력, 값, 오류 메시지, 줄 번호)는 Interpret, JIT와 같습니다. 오류의 `File`은 메인 파일 기준의 상대 경로라서 만든 컴퓨터의 경로가 코드에 남지 않습니다.
- 상수 계산이 모두 올바를 때만 만듭니다. `5 / 0`이나 `n / 0`처럼 언제나 오류가 나는 계산이 있으면 `JyunoCompileException`입니다. ([언어 문서](Language/README.md#aot의-상수-계산))
- `Run`마다 전역 변수가 처음 상태입니다. 스레드, ttl, 취소, 호출 깊이 제한이 그대로 됩니다.
- `import`는 C/C++의 include처럼 만들 때 그 파일을 함께 넣습니다. 그래서 경로가 상수(또는 constexpr 호출)이고 파일 최상위에 있어야 하며, 경로를 실행 중에 정하거나 함수·블록 안에 쓴 `import`는 만들 때 오류입니다. (실행 파일 안에서 컴파일하지 않음)
- NativeAOT로 게시하는 프로그램에서 씁니다. 만든 코드를 실행하는 쪽에는 컴파일러가 들어가지 않고, Jyuno에서 나오는 트리밍/AOT 경고가 없습니다. 호스트 클래스는 `AddType(typeof(Api))`처럼 타입을 바로 넘기면 트리밍이 그 멤버를 지우지 않고, public 클래스의 정적 필드와 프로퍼티는 만든 코드가 이름으로 찾지 않고 바로 읽고 씁니다. Interpret, JIT 방식은 실행 중에 코드를 만들어서 NativeAOT 실행 파일에서는 동작하지 않으므로 AOT 방식을 쓰세요.
- 제네릭 함수와 타입은 타입 인자마다 C# 메서드와 클래스를 하나씩 만듭니다 (Interpret, JIT처럼 타입 인자마다 검사한 코드).
- 테스트는 모든 예제를 AOT로도 만들고 Roslyn으로 컴파일해서 실행해 비교합니다. CI는 `Jyuno.AotSmoke`를 6개 RID(win-x64, win-arm64, linux-x64, linux-arm64, osx-x64, osx-arm64)에서 NativeAOT로 게시하고 실행해서 확인합니다. [JyunoSdk](https://github.com/jyunrcaea/JyunoSdk)의 `jyuno build main.uno --aot`는 이 코드로 NativeAOT 실행 파일을 만듭니다.

### Native JS
스크립트를 JavaScript 파일 하나로 바꿉니다. 런타임이 파일 안에 들어 있어서 Node.js나 브라우저에서 따로 설치할 것 없이 돕니다.

```cs
string js = runtime.GenerateJavaScriptFile("main.uno");     // new JavaScriptOptions { GlobalName = "JyunoProgram" , Node = true }
File.WriteAllText("main.js" , js);
```
```
node main.js        # 표준 입출력으로 실행, 오류는 jyuno 명령어와 같은 모양, 정수 return은 종료 코드
```
```js
// 브라우저(<script src="main.js">)나 require('./main.js')
const r = JyunoProgram.run({
    write: (text) => { output.textContent += text; },
    readLine: () => null,                          // 입력이 없으면 null
    host: { 'Game.Score': (x) => x * 2 },          // 호스트 함수 (전체 이름)
});
// r.status: 'ok' | 'error' | 'throw' | 'limit' | 'host', r.value, r.text, r.code, r.message, r.line, r.file
```
- 출력, 오류 메시지, 줄 번호를 Interpret, JIT와 같게 맞췄습니다 (숫자 표시, 정수 넘침, 실수를 정수로 바꾸기, 문자열과 리스트 함수). 테스트가 예제를 Node.js로도 실행해서 비교합니다.
- `long`과 `ulong`은 2^53 미만이면 number, 그보다 크면 BigInt입니다. `object`에 담은 숫자와 문자는 .NET처럼 타입을 기억합니다 (`object`에 담은 `1`과 `1.0`은 같지 않음). 호스트 함수에는 그냥 값(number, BigInt, string, boolean, 배열)이 넘어갑니다.
- 만들 때 오류(`JyunoException`, 줄 번호 포함)가 나는 것: 스레드(`Jyuno.Thread`), `decimal`, 실행 중에 경로를 정하는 `import`, 호스트 속성(`AddProperty`). 호스트 상수(`AddConstant`)는 만들 때 값이 들어갑니다. 경로가 상수인 `import`는 그 파일을 함께 넣습니다.
- 시드 없는 `Random`은 `Math.random`(`Secure`는 `crypto`)을 씁니다. `Random.New 시드`는 .NET과 같은 수열입니다. 삼각함수, 로그, 거듭제곱은 JavaScript 엔진의 결과라서 마지막 자리가 다를 수 있습니다. .NET 버전마다 다른 동작(실수를 `byte`로 바꾸기, `Math.Round`의 자릿수 반올림)은 .NET 11을 따릅니다.
- 제네릭 함수는 타입을 지웁니다: 타입 인자만 다르고 만든 코드가 같은 인스턴스(`Id<string>`, `Id<long>`)는 함수 하나를 같이 씁니다.
- `ttl`과 호출 깊이 제한(만들 때 `Runtime.CallDepthLimit`, `run`의 `callDepthLimit`)이 됩니다. `Wait`는 Node.js와 웹 워커에서는 `Atomics.wait`로, 브라우저의 메인 스레드에서는 바쁜 대기로 기다립니다.

### 메모리 한도 (MemoryLimit)

`runtime.MemoryLimit`(바이트)을 켜면 `Run` 한 번이 만든 문자열, 배열, 리스트, 컬렉션, 객체의 크기를 더하고, 한도를 넘는 순간 `JyunoLimitException`(`메모리 한도를 넘었습니다. (한도 N바이트)`)으로 멈춥니다. 기본값은 0(끔)이고, 꺼져 있으면 세는 코드가 들어가지 않아 비용이 없습니다.

```cs
runtime.MemoryLimit = 64 * 1024 * 1024;   // 실행 한 번에 64MB
var script = runtime.Compile(code);       // 컴파일할 때 켜져 있어야 함
script.Run();
Console.WriteLine(script.MemoryUsed);     // 마지막 실행이 만든 값의 어림 크기
```

- 세는 것: 문자열 이어붙이기, 문자열·배열·리스트·컬렉션·`StringBuilder`를 돌려주는 Jyuno 라이브러리 함수, 리스트 식(`[1, 2, 3]`), 객체와 구조체 값(생성, 복사), `List.Add`·`Insert`·`AddRange`, `Dictionary`·`HashSet`·`Queue`·`Stack`·`PriorityQueue`에 넣기, `StringBuilder.Append`, `Json.Parse`·`Deserialize`(글자 하나에 8바이트로 어림).
- 크기는 64비트 .NET의 배치로 어림합니다: 문자열 `22 + 2×길이`, 배열 `24 + 원소 수×원소 크기`(`int` 4, `long`·`double`·참조 8, `bigint`·`decimal` 16 …), 리스트는 32바이트를 더함, 객체는 머리와 필드 배열과 값 필드의 상자. 모두 8바이트 단위로 올림.
- 합계는 만든 크기의 누적입니다. 쓰레기 수집으로 돌려받은 메모리는 빼지 않습니다 (실행 한 번의 할당량 제한).
- 실행할 때마다 0부터 다시 셉니다 (REPL은 조각마다). 스크립트의 스레드는 메인과 같은 한도를 함께 씁니다.
- 어림 한도라서 넘는 순간을 셉니다: `List.Add`, `StringBuilder.Append`, `Json.Parse`처럼 늘리는 함수는 늘리기 전에 세지만, 값 하나를 통째로 만드는 함수(`Array.New 10_000_000`, `"ab".Repeat n`, 리스트 식)는 만든 직후에 세어서 그 값의 메모리는 이미 잡힌 뒤 멈춥니다. 값 하나의 크기는 `MaxCollectionCount`, `MaxStringLength`가 먼저 막습니다.
- 호스트가 `GetFunction`으로 받은 함수를 `Run` 밖에서 직접 부르면 세지 않습니다 (실행 문맥 밖이라 마지막 `Run`의 합계도 그대로). 한도를 걸려면 `script.Call(() => f())`로 부르세요.
- 세지 않는 것: 소스의 문자열 상수, 호스트 함수가 돌려준 값, 람다와 클로저, 숫자 값.
- Interpret, JIT, AOT(Native C#), Native JS가 같은 계산을 씁니다. 한도는 컴파일(AOT, Native JS는 생성)할 때 켜져 있어야 세는 코드가 들어갑니다. AOT 코드는 실행하는 런타임의 `MemoryLimit`를, Native JS는 만들 때의 값을 쓰고 `run({ memoryLimit })`으로 바꿀수 있으며 결과의 `memory`가 쓴 양입니다.

### 실행 중단과 오류
- 컴파일 오류: `JyunoCompileException` (`Errors`에 오류마다 파일, 줄, 칸, 코드)
- 컴파일 경고: 컴파일과 실행은 그대로 됩니다. `Script.Warnings`(REPL은 마지막 조각의 `ReplSession.Warnings`)로 보거나 `runtime.OnWarning = w => Console.Error.WriteLine(w)`처럼 받습니다. `OnWarning`은 실행 중의 `import`와 AOT, Native JS 코드를 만들 때의 경고도 받습니다. 경고는 세 가지입니다: 확인하지 않은 null(`PossibleNull`), 오타로 새로 만든 것 같은 변수(`MistypedVariable`), 부르는 곳이 없어서 검사하지 않은 `auto` 함수나 제네릭 함수가 쓴 없는 이름(`UncheckedName`).
- 스크립트의 실행 오류: `JyunoException` (`Line`, `File`). 스크립트의 `catch`로 잡을수 있음
- 잡지 않은 `throw`: `JyunoThrownException` (`Value`)
- 한도(호출 깊이, 스택, 스레드 수, 문자열 길이, 원소 수, bigint 비트 수, Json 깊이, 메모리, 시간): `JyunoLimitException`. 스크립트가 잡을수 없음
- 호출 깊이, 스택, 메모리의 한도를 넘으면 스크립트의 `finally`도 건너뜁니다. 다른 한도와 취소에서는 `finally`가 돕니다.
- **오류의 종류는 `Code`로 구분하세요.** `Diagnostic.Code`와 `JyunoException.Code`는 `JyunoErrorCode`이고(스크립트에서는 이름인 `e.Code`), 심각도는 `Diagnostic.Severity`입니다. 코드의 이름과 숫자는 바뀌지 않지만 새 코드가 더해질수 있습니다.
  ```cs
  try { script.Run(token); }
  catch (JyunoException e) when (e.Code == JyunoErrorCode.Time) { log.Warn("스크립트가 너무 오래 걸립니다."); }
  ```
- **메시지는 사람이 읽는 글이고 2.0에서는 한국어입니다.** 문장은 버전마다 바뀔수 있으니 프로그램이 비교하지 마세요. 영어 메시지는 2.1에서 더할 계획입니다.
- 취소: `Run(token)`의 토큰이 취소되면 `OperationCanceledException`. 반복과 함수 호출마다 확인하며 `finally` 안에서도 확인함
- 컴파일도 한도가 있어서, 믿을 수 없는 코드를 넣어도 프로세스가 죽거나 컴파일이 끝나지 않는 일이 없게 합니다. 넘으면 `JyunoCompileException`입니다.
  - 괄호와 블록의 중첩 200번, 한 식에 이어 쓴 연산자와 `else if` 600개. 호출한 스레드의 스택이 작으면 그보다 먼저 멈출 수 있습니다.
  - 추론한 타입 하나의 크기 (타입 안의 타입을 모두 세어 200개), 타입마다 만드는 `auto` 함수와 제네릭 5000개
  - 컴파일할 때 하는 계산: 하나에 1000만 단계, 모두 합쳐 1억 단계와 10초. `MemoryLimit`도 따릅니다. `constexpr`가 아니면 오류 대신 실행할 때 계산합니다.
- 호스트 함수가 던진 예외는 스크립트가 잡을수 없고, 실행 밖으로 원래 예외 그대로 나옵니다.

### import 허용 설정 (샌드박스)
스크립트의 `import`는 프로그램이 허용해야 합니다. 기본값은 허용 안 함입니다.

```cs
runtime.Import = ImportPolicy.Disabled;                          // 허용 안 함 (기본값)
runtime.Import = ImportPolicy.AllowAll;                          // 모든 경로
runtime.Import = ImportPolicy.Directories("/game/scripts" , "/game/mods");   // 등록한 디렉토리와 그 하위만
runtime.Import = ImportPolicy.Custom(req => req.FullPath.EndsWith(".uno"));  // 경로마다 허용할지
runtime.Import = ImportPolicy.Loader(req => zip.Read(req.FullPath));        // 내용을 직접 줌 (null이면 거부)
```
- 디렉토리 검사는 정규화하고 심볼릭 링크를 따라간 전체 경로로, 경로 구분자 단위로 비교합니다 (`/game/scripts-evil`은 `/game/scripts`에 들지 않음, 심볼릭 링크는 .NET 6 이상에서 따라감). 링크가 40개보다 많이 이어지거나 서로를 가리켜서 실제 경로를 알 수 없으면 거부합니다.
- 거부되면 어떤 경로가 어떤 규칙에 막혔는지 담은 오류입니다. 파일이 있는지는 알려주지 않습니다.
- 문자열로 넘긴 코드(파일 경로 없음)의 상대 경로는 `ImportBase`(없으면 현재 디렉토리) 기준입니다.

### 대화형 실행 (REPL)
```cs
var repl = runtime.CreateRepl();
repl.Execute("x = 20");
repl.Execute("x + 1");     // 21 (마지막 문장이 값이면 그 값)
```
조각마다 컴파일하고 실행하며, 앞 조각의 변수와 함수를 뒤 조각에서 씁니다 (C# Interactive와 같음). 조각이 끝날 때 타입이 미정인 변수는 기본 타입(long/double)이 됩니다. 컴파일 오류가 난 조각은 없던 것이 됩니다. 조각이 끝나면 그 조각이 시작한 스레드는 `Run`처럼 정리됩니다.

## 호환을 보장하는 범위
2.0부터 2.x에서는 `Jyuno`와 `Jyuno.Library` 네임스페이스의 public API가 그대로 있습니다 (새 멤버는 더해질수 있음). 목록은 [Jyuno.Tests/PublicApi.txt](Jyuno.Tests/PublicApi.txt)에 있고, 바뀌면 테스트가 실패합니다.

보장하지 않는 것은 C#의 `[Experimental]`로 표시해서, 쓰면 컴파일 오류가 납니다. 알고 쓸 때는 그 번호를 끕니다 (`<NoWarn>$(NoWarn);JYUNO001</NoWarn>`).

| 번호 | |
|---|---|
| `JYUNO001` | `Jyuno.Syntax`: 토큰, 파서, 구문 트리. 편집기 같은 도구([JyunoSdk](https://github.com/jyunrcaea/JyunoSdk))가 씀 |
| `JYUNO002` | AOT로 만든 C# 코드만 쓰는 것 (`Jyuno.Execution`, `NativeProgram` 등). 만든 코드에는 끄는 줄이 들어 있음 |

- AOT로 만든 C# 코드는 만든 버전의 Jyuno와 함께 씁니다. Jyuno를 올리면 다시 만드세요.
- 오류 메시지의 문장, 메모리의 어림 크기, 만든 C#과 JavaScript 코드의 모양은 바뀔수 있습니다.

## 구조
| 폴더 | |
|---|---|
| `Syntax` | 토큰, 파서, 구문 트리 |
| `Semantics` | 이름 찾기와 타입 추론(`Checker`), 마무리(기본 타입, 변환, const/constexpr 미리 계산, `Finalizer`), 프로그램과 import |
| `Interpret` | Interpret 엔진 (`generate.py`가 타입별 연산표와 호출 코드 `Generated.g.cs`를 만듦) |
| `Jit` | JIT 엔진 (Expression 트리) |
| `Execution` | 두 엔진이 함께 쓰는 실행 문맥, 값 출력, 오류 |
| `Aot` | AOT(C# 생성기 `CSharpGenerator`, 만든 코드가 쓰는 `NativeProgram`)와 Native JS(`JavaScriptGenerator`, 런타임 `jyuno-runtime.js`) |
| `Library` | 기본 라이브러리와 .NET 메서드를 스크립트 함수로 넣는 코드 |

## 테스트
```
dotnet test Jyuno.Tests
```
언어 테스트와 `Jyuno.Tests/Scripts`의 `.uno` 파일은 Interpret, JIT, AOT(만든 C#을 Roslyn으로 컴파일), Native JS(Node.js가 있으면)로 실행해서 결과를 비교하고, `Scripts`는 같은 이름의 `.out`과도 비교합니다.
Node.js는 `PATH`의 `node`를 쓰고, `JYUNO_NODE` 환경 변수로 정할 수 있습니다 (정하면 없을 때 테스트가 실패).

NativeAOT 스모크 테스트(`Jyuno.AotSmoke`)는 같은 예제와 스모크 전용 스크립트(호스트 클래스, Json)를 AOT로 만들고 NativeAOT로 게시해서 실행합니다. 출력이 `.out`과 모두 같으면 종료 코드 0입니다. (.NET SDK와 네이티브 도구(clang 또는 MSVC)가 필요)
```
dotnet run -c Release --project Jyuno.AotSmoke/Generator
dotnet publish Jyuno.AotSmoke -c Release -r linux-x64 -o smoke-out
./smoke-out/Jyuno.AotSmoke
```

## 벤치마크
`Jyuno.Benchmarks`는 1.x의 벤치마크 세트를 2.0 문법으로 옮긴 것입니다 (Interpret, JIT, AOT). 1.10.2와 비교한 결과는 [Jyuno.Benchmarks/README.md](Jyuno.Benchmarks/README.md)에 있습니다.
```
dotnet build Jyuno.Benchmarks -c Release
dotnet Jyuno.Benchmarks/bin/Release/net11.0/Jyuno.Benchmarks.dll --mode interpret,jit,aot
```

## 릴리즈
``v1.2.3`` 형식의 태그를 푸시하면 GitHub Actions가 테스트 후 NuGet에 배포하고 GitHub 릴리즈를 만듭니다. (``v2.0.0-preview.2`` 처럼 ``-``가 붙으면 프리릴리즈)
```
git tag v2.0.0-preview.2
git push origin v2.0.0-preview.2
```
태그를 푸시하는 대신 Actions 탭의 ``Release`` 워크플로우를 직접 실행(``Run workflow``)하고 버전을 입력해도 됩니다. (선택한 브랜치의 커밋에 ``v(버전)`` 태그와 릴리즈를 만듭니다)
NuGet 배포는 API 키 대신 [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)을 사용합니다.  
nuget.org의 Trusted Publishing 정책(저장소 ``jyunrcaea/Jyuno``, 워크플로우 ``release.yml``, 환경 ``production``)이 워크플로우와 일치해야 합니다.
