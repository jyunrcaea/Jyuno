# Jyuno 2.0 언어 (프리뷰)

`next` 분기의 Jyuno 2.0 언어 문서입니다. 1.x 문법과 호환되지 않습니다. (1.x 문서는 `master` 분기에 있습니다)
실행 방식은 Interpret와 JIT 두 가지이고, 결과(출력, 오류, 줄 번호)는 같습니다. AOT와 Native JS는 아직 없습니다.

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

## 1. 기본 문법

- 한 줄에 문장 하나입니다. `;`로 한 줄에 여러 문장을 쓸 수도 있습니다.
- 주석은 `//`부터 줄 끝까지, 또는 `/* ... */`입니다.
- 블록은 `{ }`입니다. `{`는 여는 줄의 끝에 씁니다. 한 줄짜리 본문은 `if x == y { return 1 }`처럼 씁니다.
- 줄이 연산자, `,`, `(`, `[`, `.`, `=>`로 끝나거나 괄호가 열려 있으면 다음 줄에 이어집니다.
- 점(`.`)은 네임스페이스와 멤버를 잇는 연산자입니다. `a.b = 3`은 `a.b`라는 변수를 만들지 않습니다.
- 값만 있는 문장(`x + 1`)은 쓸 수 없습니다. 문장은 호출, 대입, 선언, 제어문입니다. (REPL에서는 값만 있는 문장을 쓰면 그 값을 돌려줍니다)

## 2. 자료형과 상수

| Jyuno | .NET | |
|---|---|---|
| `sbyte` `byte` `short` `ushort` `int` `uint` `long` `ulong` | 정수 | 타입이 정해지지 않은 정수의 기본은 `long` |
| `float` `double` `decimal` | 실수 | 타입이 정해지지 않은 실수의 기본은 `double` |
| `char` | `Char` | `'a'` |
| `bool` | `Boolean` | `true`, `false` |
| `string` | `String` | `"a"` (이스케이프 `\n \t \r \0 \\ \" \' \uXXXX`) |
| `object` | `Object` | 아무 값 |
| `List<T>`, `T[]` | 리스트, 배열 | `[1, 2, 3]`은 리스트 |
| `Func<...>`, `Action<...>` | 함수 값 | |
| `T?` | null 가능 타입 | `int?`는 `Nullable<int>` |
| `Error` | catch의 오류 값 | `e.Message`, `e.Value`, `e.Line` |

- 정수 `10`, `0xFF`, `0b1010`, `1_000_000`. 실수 `1.5`, `1e3`.
- 접미사로 타입을 정합니다: `10u`(uint), `10L`(long), `10UL`(ulong), `1.5f`(float), `1.5d`(double), `1.5m`(decimal).
- 접미사가 없는 숫자는 쓰이는 곳에서 타입이 정해집니다. 정해진 타입에 들어가지 않으면 컴파일 오류입니다 (`byte b = 300`).
- 값 없이 선언한 변수의 처음 값은 `string`이면 `""`, 리스트는 빈 리스트, 배열은 빈 배열, 그 외는 0/false/null입니다.

## 3. 변수와 타입 추론

```
int x = 10          // 타입을 적은 변수
y = 20              // 타입이 아직 미정
Console.Write x+y   // y는 int가 됨

ulong a = 30
b = 40
Console.Write a+b   // b는 ulong

c = 5
Console.Write c     // 정해주는 곳이 없으므로 long

auto d = 1.5f       // auto는 오른쪽 값의 타입으로 바로 정함: float
const long K = 42   // 상수 (컴파일할 때 값이 정해져야 함)
```

- 타입이 미정인 변수는 처음 "타입을 정해주는 곳"(정해진 타입과의 연산, 타입이 있는 변수/매개변수에 넣기, 반환)에서 타입이 정해지고, 그 뒤로 바뀌지 않습니다.
- 파일 끝까지 정해지지 않으면 정수는 `long`, 실수는 `double`, null만 들어온 변수는 `object?`, 그 외는 `object`입니다.
- 숫자 타입끼리는 C#처럼 값을 잃지 않는 쪽으로만 자동 변환합니다. `ulong + long`처럼 값을 잃을 수 있는 조합은 오류이고 `(long)x`처럼 형변환을 적습니다.
- 정수 계산의 넘침은 순환합니다 (C#의 unchecked). 정수 `/`는 버림, `0`으로 나누면 오류입니다.

### 변수 영역

- 파일 최상위에서 대입한 이름은 전역 변수입니다. 함수는 선언 위치와 관계없이 전역 변수를 씁니다.
- 함수 안에서 처음 대입한 이름은 그 함수 전체의 지역 변수입니다. 이미 있는 전역 변수에 대입하면 전역 변수가 바뀝니다.
- 함수 안에서 `타입 이름 = 값`이나 `auto 이름 = 값`으로 선언하면 같은 이름의 전역 변수가 있어도 새 지역 변수입니다.
- `for`의 변수와 `catch`의 변수는 그 블록에만 있고, 반복마다 새 변수입니다 (람다가 따로 붙잡음).

## 4. 연산자

우선순위와 계산 규칙은 C#과 같습니다.

| 우선순위 (높은 것부터) | |
|---|---|
| `x.y` `x?.y` `x[i]` `F a b` `:F` | 멤버, 인덱스, 호출, 함수 값 |
| `-x` `+x` `!x` `~x` `(int)x` | 단항, 형변환 |
| `*` `/` `%` | |
| `+` `-` | 한쪽이 string이면 이어붙이기 |
| `<<` `>>` | |
| `<` `>` `<=` `>=` | |
| `==` `!=` | 문자열은 서수 비교 |
| `&` `^` `\|` | 비트 (bool이면 논리) |
| `&&` `\|\|` | |
| `??` | |
| `c ? a : b` | |
| `=` `+=` `-=` `*=` `/=` `%=` `&=` `\|=` `^=` `<<=` `>>=` `??=` | 대입 (문장) |

## 5. null 가능 타입

```
int? count = null
string? name = null

if count != null {
    Console.WriteLine count + 1     // 여기서 count는 int
}
total = count ?? 0
length = name?.Length               // name이 null이면 null
name ??= "기본"
```

- 물음표가 없는 타입에는 null을 넣을 수 없습니다 (`string`도).
- `x = null` 뒤에 `x = 5`가 오면 x는 `long?`입니다.
- `if x != null`, `x != null && ...`, `x == null ? ... : ...` 안에서는 `?`가 빠진 타입으로 봅니다 (그 블록에서 x에 대입하지 않을 때).
- null 가능 숫자의 연산은 C#처럼 하나라도 null이면 null, 비교는 false입니다.

## 6. 함수

```
auto Add, x, y {                         // 매개변수와 반환 타입은 호출마다 정해짐
    return x + y
}
long Mul, int x, long y {                // 타입을 적은 매개변수
    return x * y
}
void PrintError, message, int line {     // 섞어 써도 됨
    Console.WriteLine message + " (line " + line + ")"
}
void Hello {                             // 매개변수 없음
    Console.WriteLine "hi"
}

PrintError "파일을 찾을 수 없음" 12        // 호출: 인자는 공백으로 나눔
Hello                                    // 인자 없는 호출은 이름만
```

- 함수는 파일 최상위나 네임스페이스에 선언하고, 선언 위치와 관계없이 부를 수 있습니다.
- `auto` 함수는 인자 타입마다 따로 검사합니다 (C#의 제네릭 메서드처럼). 본문이 그 타입으로 성립하지 않으면 그 호출이 컴파일 오류입니다. 재귀 함수는 타입을 적는 것이 좋습니다.
- 타입을 모두 적은 함수는 부르지 않아도 검사합니다.
- 인자 하나는 연산자를 포함한 식입니다: `F x - 1`은 `F(x - 1)`, 인자가 둘이면 `F x (y - 1)`. 음수 인자는 `F (-1)`처럼 괄호로 씁니다. 다른 호출의 결과를 인자로 넘기려면 `F (G 1) 2`처럼 괄호로 감쌉니다.
- 호출 결과에 연산하려면 `(F x) + 1`처럼 괄호로 감쌉니다.

### 함수 값과 람다

| 쓴 모양 | 뜻 |
|---|---|
| `Add 1 2` | 호출 |
| `Console.ReadLine` | 인자 없는 호출 |
| `:Add`, `:Jyuno.Console.ReadLine` | 함수 값 |
| `rdln` (함수가 담긴 변수) | 호출 |
| `:rdln` | 변수에 담긴 함수 값 그대로 |
| `{ x => x * 2 }` | 람다 |

```
f = :Add
Console.WriteLine (f 3 4)

bool ByLength, string a, string b { return a.Length < b.Length }
Array.Sort words :ByLength
Array.Sort words { a, b => a.Length < b.Length }

total = 0
List.ForEach prices { p =>
    total += p                    // 바깥 변수를 붙잡음 (값 복사가 아님)
}
greet = { Console.WriteLine "hi" }
greet
```

- 람다 본문이 식 하나면 그 값을 반환하고, 여러 문장이면 `return`을 씁니다.
- 매개변수 타입은 넘기는 자리가 정해 줍니다. `{ int a, int b => a + b }`처럼 적을 수도 있습니다.
- 제어문 머리의 `{`는 항상 본문입니다. 조건 안의 람다는 괄호로 감쌉니다: `if (List.Any xs { x => x > 3 }) { ... }`.
- 함수 값은 .NET의 `Func<...>`/`Action<...>`이라서 호스트(C#)에 그대로 넘길 수 있습니다.
- 함수가 담긴 변수를 타입이 정해지기 전에 이름만 써서 읽으면 오류입니다. 값은 `:이름`으로 꺼냅니다.

### constexpr과 const

```
constexpr string Concat, string a, string b {
    return a + b
}
name = Concat "Park" "JinYoung"          // 컴파일할 때 "ParkJinYoung"
line = Concat Console.ReadLine "!"       // 인자가 상수가 아니면 실행할 때 보통 호출
const string Full = Concat "Park" "JinYoung"
```

- `constexpr` 함수를 상수 인자로 부르면 항상 컴파일할 때 계산합니다. 계산하다 오류가 나거나 너무 오래 걸리면 컴파일 오류입니다.
- 본문에는 매개변수, 지역 변수, 연산자, 제어문, 다른 constexpr 함수, 순수 라이브러리 함수만 쓸 수 있습니다 (Console, Random, 전역 변수, 람다, import, ttl은 안 됨).
- 반환 타입은 숫자, char, bool, string(과 그 `?`)만 됩니다.
- `Jyuno.Add`, `Jyuno.Sub`는 constexpr 함수라서 `:Add`처럼 함수 값으로 넘길 수 있고, 상수 인자면 미리 계산됩니다.
- 순수 라이브러리 함수(`Math.Abs 3` 등)와 상수끼리의 연산도 미리 계산합니다. 이건 요청하지 않은 최적화라서 오류가 나면 실행할 때로 미룹니다.

## 7. 제어문

```
if x == y {
} else if x > y {
} else {
}

while i < 10 { i += 1 }
repeat 3 { Console.WriteLine "hi" }        // 정수 횟수
for item in items { }                      // 리스트, 배열, 문자열
break / continue

try {
    Risky
} catch e {
    Console.WriteLine e.Message            // e.Value는 throw로 던진 값
    throw                                  // 같은 오류를 다시 던짐
} finally {
    Cleanup
}
throw "값"                                  // 아무 값이나 던짐

ttl 0.5 {                                  // 0.5초가 지나면 블록을 빠져나감
    HeavyWork
}
```

- `catch`와 `finally`는 하나만 있어도 됩니다. `finally` 안에서는 `return`, `break`, `continue`를 쓸 수 없습니다.
- 프로그램이 정한 한도(호출 깊이, 취소, ttl의 시간)와 호스트 함수가 던진 예외는 스크립트의 `catch`로 잡을 수 없습니다. 취소와 ttl 확인은 `finally` 안에서도 계속됩니다.
- `goto`는 없습니다.

## 8. 네임스페이스, using, import

```
using Jyuno                                // 파일 맨 위에만
import "library.uno"                       // 그 줄에서 불러와 실행 (한 파일은 한번만)

namespace Game {
    namespace Items {
        void Spawn, name { ... }
    }
    void Start {
        Items.Spawn "sword"                // 바깥 네임스페이스 기준의 이름
    }
    void Log, msg {
        ::Jyuno.Console.WriteLine msg      // ::는 전역부터 찾음
    }
}
Game.Items.Spawn "shield"
```

- 이름을 찾는 순서: 지역 변수 → 지금 네임스페이스 → 바깥 네임스페이스 → 파일의 전역 이름(전역 변수, 함수, import한 이름) → 전역 네임스페이스 → `using`. 앞에서 찾으면 뒤는 보지 않습니다.
- 두 `using`에 같은 이름이 있으면 그 이름을 쓸 때 오류이고, 전체 이름으로 씁니다.
- 같은 이름의 네임스페이스는 합쳐집니다. `Jyuno` 네임스페이스에는 스크립트가 선언할 수 없습니다.
- 네임스페이스 안에는 함수, 네임스페이스, `const`만 둡니다.
- `import`의 상대 경로는 import하는 파일의 폴더 기준입니다. 같은 파일을 여러번 import해도 처음 한번만 실행합니다. 순환 import는 오류입니다.
- 경로가 상수(또는 constexpr 호출)면 컴파일할 때 불러와서 그 파일의 함수와 전역 변수를 import 줄 뒤에서 씁니다. 불러온 파일은 그 파일 단위로 타입을 정합니다.
- 경로에 변수를 쓰면(`import path`) 실행이 그 줄에 왔을 때 불러와 실행합니다. 이때는 컴파일할 때 이름을 모르므로 그 파일의 이름은 쓸 수 없고, 실행만 됩니다.
- import는 프로그램이 허용해야 합니다 (기본값은 허용 안 함). README의 "import 허용 설정"을 보세요.

## 9. 라이브러리

이름은 .NET을 따릅니다. `using Jyuno`를 쓰면 앞의 `Jyuno.`를 생략합니다.

| 네임스페이스 | 함수 | 기본 포함 |
|---|---|---|
| `Jyuno` | `Add`, `Sub` | 항상 |
| `Jyuno.String` | `Trim`, `Split`, `Join`, `Repeat`, `Contains`, `StartsWith`, `EndsWith`, `IndexOf`, `Replace`, `Substring`, `ToUpper`, `ToLower`, `Reverse`, `Compare`, `PadLeft`, `ToCharArray` 등 | 항상 |
| `Jyuno.Char` | `IsDigit`, `IsLetter`, `IsWhiteSpace`, `ToUpper` 등 | 항상 |
| `Jyuno.Convert` | `ToInt32`, `ToInt64`, `ToDouble`, `ToDecimal`, `ToBoolean`, `ToString` | 항상 |
| `Jyuno.List` | `New`, `Add`, `Insert`, `RemoveAt`, `Remove`, `Contains`, `IndexOf`, `Sort`, `Reverse`, `Copy`, `Concat`, `Except`, `ForEach`, `Any`, `All`, `Count`, `Where`, `Select`, `Aggregate`, `FindIndex`, `First`, `Last`, `Sum`, `Max`, `Min`, `ToArray` | 항상 |
| `Jyuno.Array` | `Range`, `New`, `Sort`, `Reverse`, `IndexOf`, `ToList` | 항상 |
| `Jyuno.Console` | `Write`, `WriteLine`, `ReadLine` | `JyunoLibrary.Console` |
| `Jyuno.Math` | `Abs`, `Max`, `Min`, `Sign`, `Clamp`, `Sqrt`, `Pow`, 삼각함수, `Log`, `Exp`, `Floor`, `Ceiling`, `Round`, `Truncate`, `PI`, `E`, `Tau` | `JyunoLibrary.Math` |
| `Jyuno.Random` | `Next`, `NextDouble`, `Secure` | `JyunoLibrary.Random` |
| `Jyuno` | `Wait` (밀리초) | `JyunoLibrary.Time` |

- 길이는 `s.Length`, `array.Length`, `list.Count`로 읽습니다.
- `Wait 500`은 0.5초 동안 기다립니다. 실행이 취소되거나 바깥 `ttl`의 시간이 되면 끝까지 기다리지 않고 바로 깨어납니다. 음수는 오류입니다.
- `Array.Sort`와 `List.Sort`는 안정 정렬이고, 문자열은 서수 비교입니다. 비교 함수 `{ a, b => a < b }`를 넘길 수 있습니다.

## 10. 아직 없는 것

구조체와 클래스, 딕셔너리, 확장 메서드(`s.Trim`), 날짜와 파일 라이브러리, 메모리 한도, AOT와 Native JS, 1.x 변환기(`jyuno migrate`)는 다음 단계에서 정합니다.
