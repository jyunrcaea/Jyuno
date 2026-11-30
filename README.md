# Jyuno

작고 가벼운 언어 Jyuno 입니다.  
[소개 사이트 & 플레이그라운드](https://jyunrcaea.github.io/JyunoWeb) · [위키](https://github.com/jyunrcaea/Jyuno/wiki)

## 목적
C# 프로그램에 플러그인 기능을 쉽게 추가할수 있도록 하기위해 만들었습니다.<br>
개발하고 있는 C# 프로그램에 이 라이브러리를 추가해서 함수 몇몇개만 추가해주면, 쉽게 플러그인 기능을 만들수 있습니다!

### 왜 새로운 언어인가?
ironpython을 사용한 python 모듈을 실행하거나, C#/F# 모듈을 직접 실행하는 방법도 있습니다.  
하지만 이런 방법의 문제점은 해당 스크립트가 파일을 임의로 조작하거나, 정보를 유출하는 등, 안전한 스크립트인지 확인할 방도가 없다는겁니다.  
그래서 Jyuno라는 언어에서는 이러한 보안 문제를 해결하기 위해, 임의의 명령어를 제한하는 기능을 만들었습니다!  
처음부터 파일을 조작할수 있는 명령어를 제공하지 않으면 스크립트는 없는 명령어로 인해 오류만 띄우고 끝나므로, 플러그인 기능을 안전하게 구현할수 있습니다!

## 장점
- C# 네이티브 함수/변수를 Jyuno에 추가하여 조작할수 있습니다.  
- 명령어 제한이나 변수 제거 금지 등의 기능을 통해 스크립트를 안전하게 실행할수 있습니다.

## 단점
- 느린 편입니다. (1.3.1부터 크게 빨라졌지만, 단순 반복문에서 아직 파이썬보다 약 2~4배 느립니다.)
- 클래스가 없습니다. (대신 구조체(1.5.0부터)와 배열/리스트는 지원합니다.)

## 언어
[Jyuno Language](/Language/README.md) 를 참고하세요.

## 설치
NuGet에서 설치할수 있습니다.
```
dotnet add package Jyuno
```
1.8.1부터 .NET Standard 2.1을 지원합니다. .NET Core 3.0 이상(.NET 5~10 포함), Mono 6.4 이상, Unity 2021.2 이상 등에서 쓸수 있고, .NET 11 이상에서는 .NET 11용 빌드를 씁니다. (1.8.0은 .NET 11 이상, 1.7.1까지는 .NET 6 이상)
.NET Framework는 .NET Standard 2.1을 지원하지 않으므로 쓸수 없습니다.

Mono(Unity 포함)에서는 실수를 문자열로 바꾼 결과가 15자리로 줄어들고(`0.1 + 0.2`가 `0.3`), `directory.copy`가 디렉토리를 가리키는 심볼릭 링크를 링크로 복사하지 않고 따라가서 복사합니다. Unity에서는 아직 시험하지 않았습니다.

## 실행
해당 라이브러리를 포함하여 사용하면 됩니다.

```cs
Runtime runtime = new();
runtime.AddCommands(JyunoCommandSetup.Default);
Interpreter interpreter = runtime.Create(File.ReadAllLines("code.txt"));
interpreter.Run();
```
그리고 Runtime 변수를 만들고 스크립트가 쓸 명령어를 추가한뒤, 다시 Interpreter 변수를 만들어서 실행하면 됩니다.

### 런타임(Runtime)
핵심이 되는 Jyuno의 실행 관리자입니다. 이 변수에서 전역 함수/변수를 추가할수 있고, 여기서 인터프리터를 생성합니다.<br>
코드를 하나만 실행한다면 별 필요성이 없어보일수 있지만, 만약 여러 코드를 실행할 경우 각 인터프리터마다 필요한 함수/변수를 추가하는 과정을 생략하기 위해<br>
런타임을 따로 만들어서 묶는겁니다. 이 안에서 함수/변수를 추가하면, 이 런타임에서 생성된 모든 인터프리터가 사용할수 있습니다.

### 명령어 묶음(JyunoCommandSetup)
1.9.0부터 ``new Runtime()``에는 필수 명령어(``add``, ``length``, ``string.*`` 등)만 있고, 다른 명령어는 ``AddCommands``로 묶음 단위로 추가합니다.<br>
``JyunoCommandSetup``은 함수, 프로퍼티, 다른 묶음을 각각 목록으로 담은 구조체이며, Jyuno의 명령어는 ``JyunoCommandSetup.Console``, ``Math``, ``File``, ``Runtime``, ``DateTime``(묶음을 묶은 ``Default``, ``All``)으로 꺼내 씁니다.<br>
``JyunoCommandSetup.DateTime``은 날짜와 시각(``datetime``), 시간 간격(``timespan``)을 다루는 명령어입니다. (``Default``와 ``All``에 들어있음, [언어 문서](/Language/README.md#시간datetime) 참고)

```cs
Runtime runtime = new();
runtime.AddCommands(JyunoCommandSetup.Math , JyunoCommandSetup.Console);
runtime.AddCommands(new JyunoCommandSetup(
    functions: new[] { new JyunoCommandFunction("hello" , args => "hi") } ,
    properties: new[] { JyunoCommandProperty.Constant("version" , 3L) }));
```
같은 이름이 여러번 들어오면 오류 없이 마지막에 추가한 것이 남습니다. (묶음 안의 묶음이 먼저 추가됨)<br>
1.8.x의 ``Runtime.AddJyunoCommandType`` 플래그와 생성자는 1.9.x까지만 유지되고 2.0.0에서 제거됩니다. 1.8.x까지 ``new Runtime()``에 들어있던 콘솔, 수학 명령어는 ``JyunoCommandSetup.Default``에 들어있습니다. (1.9.0부터 시간 명령어도 함께)<br>
자세한 내용은 위키의 [명령어 묶음](https://github.com/jyunrcaea/Jyuno/wiki/명령어-묶음)을 참고하세요.

### 인터프리터(Interpreter)
Jyuno의 코드를 직접 실행하는 실행기입니다. 인터프리터 내에서도 함수/변수를 추가할수 있으나, 전역이 아닌 지역(로컬) 함수/변수 입니다.<br>
(만약 전역이였다면, 이미 변수 이름이 충돌했겠죠....?)<br>

``Run()``은 스크립트를 실행하고, ``return``으로 반환된 값을 돌려줍니다. 문법 오류가 있는 줄을 만나면 실행을 멈추고 ``GrammarError``를 반환합니다.<br>
``ExecuteLine()``으로 한 줄씩 실행할수도 있지만, 실행 위치를 옮기는 키워드(``if``, ``while``, ``repeat``, ``goto`` 등)는 ``Run()``으로 실행할 때만 사용할수 있습니다.<br>
스크립트가 런타임의 전역 함수/변수를 삭제하더라도 해당 인터프리터에서만 삭제되며, 같은 런타임의 다른 인터프리터에는 영향을 주지 않습니다.

### 함수 값 (1.10.0부터)
스크립트는 ``apply twice 3``처럼 인자 자리에 함수 이름을 써서 함수를 호출하지 않고 값으로 넘길수 있습니다. ([언어 문서](/Language/README.md#함수-값-1100부터) 참고)<br>
C# 프로그램이 추가한 함수는 이 값을 ``FunctionInterface``로 받아서 ``Execute``로 호출할수 있습니다. 스크립트의 함수라면 그 함수를 만든 인터프리터에서 실행합니다.

```cs
runtime.AddFunction("repeat.call" , args => {
    FunctionInterface callback = (FunctionInterface)args[0]!;
    for (long i = 0 ; i < (long)args[1]! ; i++)
        callback.Execute(i);
    return null;
});
```
스크립트에서는 ``repeat.call hello 3``처럼 씁니다. 1.9.x까지는 인자 자리의 함수 이름이 오류였으므로, 이전에 동작하던 스크립트의 결과는 바뀌지 않습니다.

## 더 알아보기
자세한 설명은 [위키](https://github.com/jyunrcaea/Jyuno/wiki)에 있습니다.  
위키 문서는 이 저장소의 [``wiki``](wiki) 폴더에서 고치며, master에 들어가면 ``Wiki`` 워크플로우가 자동으로 위키에 올립니다.

| 문서 | 내용 |
|---|---|
| [명령어 묶음](https://github.com/jyunrcaea/Jyuno/wiki/명령어-묶음) | 스크립트가 쓸 명령어 추가하기 (``JyunoCommandSetup``, ``AddCommands``, 1.9.0부터)와 1.8.x에서 옮기기 |
| [실행 중단과 오류](https://github.com/jyunrcaea/Jyuno/wiki/실행-중단과-오류) | 시간 제한(``CancellationToken``), 호출 깊이 제한(``CallDepthLimit``), 예외 종류(``JyunoException``, ``JyunoLimitException``, ``JyunoThrownException``)와 스크립트의 ``ttl``/``try`` (1.6.2부터) |
| [메모리 한도](https://github.com/jyunrcaea/Jyuno/wiki/메모리-한도) | 스크립트가 붙잡는 메모리 제한 (``DefaultMemoryLimit``, ``MemoryLimit``, 1.7.0부터) |
| [실행 방식과 성능](https://github.com/jyunrcaea/Jyuno/wiki/실행-방식과-성능) | 줄 단위 컴파일, 상수 미리 계산, 이름 캐싱 |
| [실험적 최적화](https://github.com/jyunrcaea/Jyuno/wiki/실험적-최적화) | ``EscapeAnalysis``, ``Inlining`` (1.5.2부터, 기본값은 꺼짐) |
| [코드 분석](https://github.com/jyunrcaea/Jyuno/wiki/코드-분석) | 실행하지 않고 스크립트 분석하기 (``Jyuno.Analysis``, 1.4.0부터)와 Native JS 제약 |
| [구조체 값](https://github.com/jyunrcaea/Jyuno/wiki/구조체-값) | C#에서 받은 구조체 값 다루기 (``StructValue``, 1.5.0부터) |
| [런타임 명령어](https://github.com/jyunrcaea/Jyuno/wiki/런타임-명령어) | 스크립트 파일 불러오기(``runtime.load``)와 새 인터프리터(``interpret``)를 쓸 때 프로그램 쪽 설정 (``ScriptPath``, ``ReadScript``, ``Locate``, 1.8.0부터) |

## 테스트
```
dotnet test Jyuno.Tests
```

## 릴리즈
``v1.2.3`` 형식의 태그를 푸시하면 GitHub Actions가 테스트 후 NuGet에 배포하고 GitHub 릴리즈를 만듭니다. (``v1.2.3-beta.1`` 처럼 ``-``가 붙으면 프리릴리즈)
```
git tag v1.0.0
git push origin v1.0.0
```
태그를 푸시하는 대신 Actions 탭의 ``Release`` 워크플로우를 직접 실행(``Run workflow``)하고 버전을 입력해도 됩니다. (선택한 브랜치의 커밋에 ``v(버전)`` 태그와 릴리즈를 만듭니다)
NuGet 배포는 API 키 대신 [Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)을 사용합니다.  
nuget.org의 Trusted Publishing 정책(저장소 ``jyunrcaea/Jyuno``, 워크플로우 ``release.yml``, 환경 ``production``)이 워크플로우와 일치해야 합니다.
