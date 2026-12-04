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
- 함수 선언 `long Mul, int x, long y { ... }`, `auto` 함수, 함수 값 `:F`, 람다 `{ x => x * 2 }`, `constexpr`
- 실행 방식 두 가지 (Interpret, JIT). 결과는 같고, JIT가 더 빠릅니다.
- 멤버 호출 `s.Trim`, `xs.Add 4`와 스레드 `Jyuno.Thread { }`, `yield { }`, `lock { }` (프리뷰)

언어 문법은 [Language/README.md](Language/README.md)를 보세요.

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

## 설치
NuGet에서 설치할수 있습니다. (2.0은 프리뷰로 올라갈 예정입니다)
```
dotnet add package Jyuno --prerelease
```
.NET Standard 2.1(.NET Core 3.0 이상, .NET 5~10, Mono, Unity 2021.2 이상)과 .NET 11 이상을 지원합니다.

## 실행

```cs
using Jyuno;

var runtime = new Runtime();
runtime.AddLibrary(JyunoLibrary.Default);           // Console, Math, Random, Time(Wait)

Script script = runtime.CompileFile("main.uno");     // 문법, 이름, 타입 오류는 JyunoCompileException
object? result = script.Run();                       // 최상위의 return 값
```

### 런타임(Runtime)
스크립트가 쓸 함수와 값, 실행 설정을 담습니다. 여기서 컴파일한 스크립트는 런타임의 이름을 쓰고, 스크립트가 선언한 이름은 다른 스크립트에 보이지 않습니다.

| 멤버 | |
|---|---|
| `AddLibrary(JyunoLibrary...)` | Jyuno의 라이브러리 묶음. `new Runtime()`에는 계산만 하는 묶음(String, Char, Convert, List, Array)과 `Jyuno.Add`/`Jyuno.Sub`만 있고, `JyunoLibrary.Console`, `Math`, `Random`, `Time`(묶은 것 `Default`)은 넣어야 씁니다. 스레드 `JyunoLibrary.Thread`는 `Default`에 없습니다 (아래). |
| `AddFunction(name, delegate, pure)` | 호스트 함수. `"Game.Spawn"`처럼 점이 있으면 `Game` 네임스페이스에 들어갑니다. 같은 이름에 여러번 넣으면 오버로드가 됩니다. |
| `AddVariadicFunction(name, Func<object?[], object?>)` | 인자 개수와 타입을 검사하지 않는 함수 |
| `AddProperty<T>(name, getter, setter)` | 스크립트가 읽고(쓰는) 값 |
| `AddConstant<T>(name, value)` | 상수 |
| `AddType(typeof(정적 클래스))` | 정적 클래스의 public static 메서드, 상수, 프로퍼티. 네임스페이스는 `[JyunoNamespace("Game")]`. `[JyunoExtends(typeof(Player))]`를 붙이면 `Player` 값에 `p.Heal 5`처럼 멤버로 부름 |
| `Out`, `In` | Console 함수가 쓰는 곳 |
| `CallDepthLimit` | 함수 호출 깊이의 상한 (기본 1000) |
| `MaxThreads` | 스크립트가 한번에 실행할수 있는 스레드 수 (기본 16) |
| `Import`, `ImportBase` | import 허용 설정 (아래) |
| `DefaultMode` | 실행 방식의 기본값 (Interpret) |
| `Compile(source, file, mode)`, `CompileFile(path, mode)`, `Run(source)` | 컴파일과 실행 |
| `CreateRepl(mode)` | 대화형 실행 (아래) |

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

- 호스트 함수의 매개변수와 반환 타입은 .NET 타입 그대로입니다 (`int`, `string`, `List<T>`, `Func<...>` 등). 스크립트의 람다와 함수 값은 `Func`/`Action`으로 받습니다.
- 첫 매개변수가 `ExecContext`면 스크립트는 그 매개변수를 보지 않고 실행 문맥(출력, 취소 등)이 들어갑니다.
- `pure: true`(또는 `[Pure]`)인 함수는 상수 인자면 컴파일할 때 미리 계산하고, `constexpr` 함수 안에서 쓸수 있습니다.

### 스크립트(Script)
| 멤버 | |
|---|---|
| `Run(CancellationToken)` | 전역 변수를 처음 상태로 두고 처음부터 실행. 최상위의 `return` 값을 돌려줌 |
| `GetFunction<TDelegate>(name)` | 스크립트 함수를 델리게이트로 (`auto` 함수는 그 타입으로 새로 만듦) |
| `GetGlobal(name)`, `SetGlobal(name, value)` | 전역 변수 |
| `Mode` | 실행 방식 |

한 `Script`를 여러 스레드에서 동시에 실행하지 마세요. (전역 변수와 실행 상태를 함께 씁니다) 스크립트가 `Jyuno.Thread`로 만든 스레드는 괜찮습니다.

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

### 실행 중단과 오류
- 컴파일 오류: `JyunoCompileException` (`Errors`에 오류마다 파일, 줄, 칸)
- 스크립트의 실행 오류: `JyunoException` (`Line`, `File`). 스크립트의 `catch`로 잡을수 있음
- 잡지 않은 `throw`: `JyunoThrownException` (`Value`)
- 한도(호출 깊이, 스택, 스레드 수): `JyunoLimitException`. 스크립트가 잡을수 없음
- 취소: `Run(token)`의 토큰이 취소되면 `OperationCanceledException`. 반복과 함수 호출마다 확인하며 `finally` 안에서도 확인함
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
- 디렉토리 검사는 정규화하고 심볼릭 링크를 따라간 전체 경로로, 경로 구분자 단위로 비교합니다 (`/game/scripts-evil`은 `/game/scripts`에 들지 않음, 심볼릭 링크는 .NET 6 이상에서 따라감).
- 거부되면 어떤 경로가 어떤 규칙에 막혔는지 담은 오류입니다. 파일이 있는지는 알려주지 않습니다.
- 문자열로 넘긴 코드(파일 경로 없음)의 상대 경로는 `ImportBase`(없으면 현재 디렉토리) 기준입니다.

### 대화형 실행 (REPL)
```cs
var repl = runtime.CreateRepl();
repl.Execute("x = 20");
repl.Execute("x + 1");     // 21 (마지막 문장이 값이면 그 값)
```
조각마다 컴파일하고 실행하며, 앞 조각의 변수와 함수를 뒤 조각에서 씁니다 (C# Interactive와 같음). 조각이 끝날 때 타입이 미정인 변수는 기본 타입(long/double)이 됩니다. 컴파일 오류가 난 조각은 없던 것이 됩니다. 조각이 끝나면 그 조각이 시작한 스레드는 `Run`처럼 정리됩니다.

## 구조
| 폴더 | |
|---|---|
| `Syntax` | 토큰, 파서, 구문 트리 |
| `Semantics` | 이름 찾기와 타입 추론(`Checker`), 마무리(기본 타입, 변환, const/constexpr 미리 계산, `Finalizer`), 프로그램과 import |
| `Interpret` | Interpret 엔진 (`generate.py`가 타입별 연산표와 호출 코드 `Generated.g.cs`를 만듦) |
| `Jit` | JIT 엔진 (Expression 트리) |
| `Execution` | 두 엔진이 함께 쓰는 실행 문맥, 값 출력, 오류 |
| `Library` | 기본 라이브러리와 .NET 메서드를 스크립트 함수로 넣는 코드 |

## 테스트
```
dotnet test Jyuno.Tests
```
`Jyuno.Tests/Scripts`의 `.uno` 파일은 두 방식으로 실행해서 같은 이름의 `.out`과 비교합니다.

## 릴리즈
``v1.2.3`` 형식의 태그를 푸시하면 GitHub Actions가 테스트 후 NuGet에 배포하고 GitHub 릴리즈를 만듭니다. (``v2.0.0-preview.2`` 처럼 ``-``가 붙으면 프리릴리즈)
```
git tag v2.0.0-preview.2
git push origin v2.0.0-preview.2
```
태그를 푸시하는 대신 Actions 탭의 ``Release`` 워크플로우를 직접 실행(``Run workflow``)하고 버전을 입력해도 됩니다. (선택한 브랜치의 커밋에 ``v(버전)`` 태그와 릴리즈를 만듭니다)
NuGet 배포는 API 키 대신 [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)을 사용합니다.  
nuget.org의 Trusted Publishing 정책(저장소 ``jyunrcaea/Jyuno``, 워크플로우 ``release.yml``, 환경 ``production``)이 워크플로우와 일치해야 합니다.
