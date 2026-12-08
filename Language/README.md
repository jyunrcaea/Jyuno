# Jyuno 2.0 언어 (프리뷰)

`next` 분기의 Jyuno 2.0 언어 문서입니다. 1.x 문법과 호환되지 않습니다. (1.x 문서는 `master` 분기에 있습니다)
실행 방식은 Interpret와 JIT이고, 스크립트를 C# 코드(AOT)나 JavaScript 파일(Native JS)로 바꿀 수도 있습니다. 결과(출력, 오류, 줄 번호)는 모두 같습니다. (Native JS에서는 스레드와 decimal을 쓸 수 없습니다)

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
- 점(`.`)은 C#처럼 네임스페이스와 멤버를 잇는 연산자이고, 이름의 일부가 아닙니다 (1.x와 다름).
  - 점 왼쪽이 값(변수, 필드, `this`, 호출 결과)이면 그 값의 멤버이고, 네임스페이스면 그 안의 이름입니다. 변수는 같은 이름의 네임스페이스를 가립니다.
  - `a.b = 3`은 `a.b`라는 변수를 만들지 않습니다. 변수, 함수, `for` 변수, 상수의 이름에는 점을 쓸 수 없습니다.
  - 타입 이름 뒤에는 점을 쓸 수 없습니다 (`Point.X`는 오류, 정적 멤버는 없음). 객체를 변수에 넣은 뒤 `p.X`처럼 씁니다.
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
| `bigint` | `BigInteger` | 크기 제한 없는 정수. `10n` |
| `T?` | null 가능 타입 | `int?`는 `Nullable<int>` |
| `Dictionary<K, V>`, `HashSet<T>`, `Queue<T>`, `Stack<T>`, `PriorityQueue<T, P>` | 컬렉션 | `["a": 1]`은 Dictionary, `[:]`는 빈 Dictionary ([9장](#컬렉션)) |
| `DateTime`, `TimeSpan`, `Stopwatch` | 날짜와 시간 | [9장](#날짜와-시간) |
| `JsonValue`, `StringBuilder`, `Random` | 라이브러리 타입 | [9장](#json) |
| `Error` | catch의 오류 값 | `e.Message`, `e.Value`, `e.Line` |
| 클래스, 구조체, 인터페이스 | 스크립트가 선언한 타입 | [11장](#11-클래스-구조체-인터페이스) |

- 정수 `10`, `0xFF`, `0b1010`, `1_000_000`. 실수 `1.5`, `1e3`.
- 접미사로 타입을 정합니다: `10u`(uint), `10L`(long), `10UL`(ulong), `10n`(bigint), `1.5f`(float), `1.5d`(double), `1.5m`(decimal).
- 접미사가 없는 숫자는 쓰이는 곳에서 타입이 정해집니다. 정해진 타입에 들어가지 않으면 컴파일 오류입니다 (`byte b = 300`).
- 값 없이 선언한 변수의 처음 값은 `string`이면 `""`, 리스트는 빈 리스트, 배열은 빈 배열, 컬렉션과 `StringBuilder`, `Stopwatch`는 빈 것, `DateTime`은 `0001-01-01 00:00:00`, `TimeSpan`은 0, 구조체는 필드가 모두 처음 값인 구조체, 그 외는 0/false/null입니다.
- `bigint`는 `+ - * / % & | ^ ~ << >>`와 비교를 씁니다. 나눗셈은 0 쪽으로 버립니다. 정수와 섞으면 `bigint`가 되고, 다른 타입으로는 `(long)b`, `(double)b`처럼 형변환합니다 (범위를 넘으면 오류). 크기는 `Runtime.MaxBigIntegerBits`(기본 262144비트)까지입니다.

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
| `x -> T` | 클래스와 인터페이스로 바꿈 (실패하면 null) |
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
- `if x != null`, `x != null && ...`, `x == null ? ... : ...` 안에서는 `?`가 빠진 타입으로 봅니다 (그 블록에서 x에 대입하지 않을 때. 블록 안의 람다가 x에 대입해도 좁히지 않습니다).
- 조건 연산자의 한쪽이 null이면 결과는 다른쪽의 null 가능 타입입니다 (`c ? null : n`에서 n이 int면 `int?`, string이면 `string?`).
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

### 멤버 호출

```
s = "  Hello  "
Console.WriteLine s.Trim                   // String.Trim s
Console.WriteLine s.Trim.ToUpper           // 이어 쓰기
t = s.Replace "l" "L"                      // String.Replace s "l" "L"
xs = [3, 1, 2]
xs.Add 4                                   // List.Add xs 4
xs.Sort
n = xs.Count { x => x > 1 }                // 인자가 있으면 함수 List.Count
parts = "a,b".Split ","                    // 상수에도 씀
Console.WriteLine (s.Substring 1 2)        // 인자로 넘길 때는 괄호
```

- `x.F a b`는 값 `x`의 타입에 묶인 네임스페이스의 함수 `F x a b`입니다. 문자열은 `Jyuno.String`, 문자는 `Jyuno.Char`, 리스트는 `Jyuno.List`, 배열은 `Jyuno.Array`, 스레드는 `Jyuno.Threading`입니다. `using`이 없어도 됩니다.
- 첫 매개변수로 그 값을 받는 함수만 멤버로 부를 수 있습니다 (`s.FromChars`는 안 됨).
- 인자 없이 쓰면 값의 멤버(`s.Length`, `list.Count`)가 먼저이고, 없으면 함수입니다. 인자가 있으면 함수입니다.
- 호스트는 정적 클래스에 `[JyunoExtends(typeof(Player))]`를 붙여서 자기 타입에 멤버 호출을 더할 수 있습니다. 같은 이름이 여러 네임스페이스에 있으면 오버로드로 합쳐집니다.
- `s?.Trim`처럼 `?.`로는 부를 수 없습니다. null을 먼저 확인하세요.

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
- 네임스페이스 안에 선언한 타입의 짧은 이름(`Point`)은 그 네임스페이스 안(안쪽 네임스페이스 포함)이나 `using`한 파일에서만 타입입니다. 그 밖의 `Point n`은 함수 `Point`의 호출이고, 타입은 `Geo.Point n`처럼 씁니다.
- 같은 이름의 네임스페이스는 합쳐집니다. `Jyuno` 네임스페이스에는 스크립트가 선언할 수 없습니다.
- 네임스페이스 안에는 함수, 네임스페이스, `const`만 둡니다.
- `import`의 상대 경로는 import하는 파일의 폴더 기준입니다. 같은 파일을 여러번 import해도 처음 한번만 실행합니다. 순환 import는 오류입니다.
- 경로가 상수(또는 constexpr 호출)면 컴파일할 때 불러와서 그 파일의 함수와 전역 변수를 import 줄 뒤에서 씁니다. 불러온 파일은 그 파일 단위로 타입을 정합니다.
- 경로에 변수를 쓰면(`import path`) 실행이 그 줄에 왔을 때 불러와 실행합니다. 이때는 컴파일할 때 이름을 모르므로 그 파일의 이름은 쓸 수 없고, 실행만 됩니다.
- import는 프로그램이 허용해야 합니다 (기본값은 허용 안 함). README의 "import 허용 설정"을 보세요.

## 9. 라이브러리

이름은 .NET을 따릅니다. `using Jyuno`를 쓰면 앞의 `Jyuno.`를 생략합니다. 라이브러리 타입의 값은 멤버로 부를 수 있습니다 (`s.Trim`, `d.ContainsKey "a"`).

| 네임스페이스 | 함수 | 기본 포함 |
|---|---|---|
| `Jyuno` | `Add`, `Sub` | 항상 |
| `Jyuno.String` | `Trim`, `Split`, `Join`, `Repeat`, `Contains`, `StartsWith`, `EndsWith`, `IndexOf`, `Replace`, `Substring`, `ToUpper`, `ToLower`, `Reverse`, `Compare`, `PadLeft`, `PadRight`, `ToCharArray`, `IsNullOrWhiteSpace`, `Insert`, `Remove`, `EqualsIgnoreCase`, `Format` 등 | 항상 |
| `Jyuno.Char` | `IsDigit`, `IsLetter`, `IsWhiteSpace`, `ToUpper` 등 | 항상 |
| `Jyuno.Convert` | `ToInt32`, `ToInt64`, `ToDouble`, `ToDecimal`, `ToBoolean`, `ToString`, `TryToInt32`, `TryToInt64`, `TryToDouble`, `TryToBoolean` | 항상 |
| `Jyuno.List` | `New`, `Add`, `Insert`, `RemoveAt`, `Remove`, `Contains`, `IndexOf`, `Sort`, `Reverse`, `Copy`, `Concat`, `Except`, `ForEach`, `Any`, `All`, `Count`, `Where`, `Select`, `Aggregate`, `FindIndex`, `Find`, `First`, `Last`, `Sum`, `Max`, `Min`, `Average`, `ToArray`, `Slice`, `Take`, `Skip`, `Distinct`, `OrderBy`, `OrderByDescending`, `GroupBy`, `ToDictionary`, `ToHashSet`, `RemoveAll`, `Pop`, `Zip`, `BinarySearch`, `Shuffle` | 항상 |
| `Jyuno.Array` | `Range`, `New`, `Sort`, `Reverse`, `IndexOf`, `ToList`, `Fill`, `Copy`, `Slice`, `Contains`, `BinarySearch` | 항상 |
| `Jyuno.Dictionary`, `HashSet`, `Queue`, `Stack`, `PriorityQueue` | [컬렉션](#컬렉션) | 항상 |
| `Jyuno.BigInt` | `Pow`, `ModPow`, `Gcd`, `Sqrt`, `BitLength`, `Parse`, `TryParse`, `ToString` | 항상 |
| `Jyuno.Json` | `Parse`, `Stringify`, `Deserialize` ([Json](#json)) | 항상 |
| `Jyuno.DateTime`, `TimeSpan` | [날짜와 시간](#날짜와-시간) (`DateTime.Now`, `UtcNow`, `Today`는 `JyunoLibrary.Time`) | 항상 |
| `Jyuno.StringBuilder`, `Base64`, `Hash` | [문자열 서식과 유틸](#문자열-서식과-유틸) | 항상 |
| `Jyuno.Random` | `New` (시드를 정한 난수) | 항상 |
| `Jyuno.Console` | `Write`, `WriteLine`, `ReadLine` | `JyunoLibrary.Console` |
| `Jyuno.Math` | `Abs`, `Max`, `Min`, `Sign`, `Clamp`, `Sqrt`, `Cbrt`, `Pow`, `Hypot`, 삼각함수, `Sinh`, `Cosh`, `Tanh`, `Log`, `Log2`, `Log10`, `Exp`, `Floor`, `Ceiling`, `Round`, `Truncate`, `IsNaN`, `IsInfinity`, `IsFinite`, `Lerp`, `Gcd`, `Lcm`, `PI`, `E`, `Tau` | `JyunoLibrary.Math` |
| `Jyuno.Random` | `Next`, `NextDouble`, `Secure`, `Guid.New`, `xs.Shuffle` (실행마다 다른 것) | `JyunoLibrary.Random` |
| `Jyuno` | `Wait` (밀리초), `DateTime.Now`, `Stopwatch` | `JyunoLibrary.Time` |
| `Jyuno` | `Thread` | `JyunoLibrary.Thread` |
| `Jyuno.Threading` | `Run`, `Pause`, `Resume`, `Stop`, `Join`, `State`, `IsAlive` | `JyunoLibrary.Thread` |

- 길이는 `s.Length`, `array.Length`, `list.Count`로 읽습니다.
- `Wait 500`은 0.5초 동안 기다립니다. 실행이 취소되거나 바깥 `ttl`의 시간이 되면 끝까지 기다리지 않고 바로 깨어납니다. 음수는 오류입니다. 스레드의 `yield` 안에서는 중지 요청에도 바로 깹니다.
- `Array.Sort`와 `List.Sort`는 안정 정렬이고, 문자열은 서수 비교입니다. 비교 함수 `{ a, b => a < b }`를 넘길 수 있습니다.
- 문자열 길이와 원소 개수에는 상한이 있습니다 (`Runtime.MaxStringLength`, `MaxCollectionCount`, 기본 2^26). 넘으면 스크립트가 잡을 수 없는 오류입니다.

### 컬렉션

```
using Jyuno
ages = ["mimi": 3, "bo": 5]        // Dictionary<string, long>
ages["ro"] = 9
ages["mimi"] += 1
for p in ages {
    Console.WriteLine (p.Key + "=" + p.Value)
}
Dictionary<string, List<int>> groups = [:]
HashSet<int> seen
seen.Add 3
q = Queue.New
q.Enqueue "a"
PriorityQueue<string, int> jobs
jobs.Enqueue "low" 9
jobs.Enqueue "high" 1
Console.WriteLine jobs.Dequeue      // high
```

- `Dictionary`: `d[k]`(없으면 오류), `d[k] = v`, `Add`(이미 있으면 오류), `TryAdd`, `Remove`, `ContainsKey`, `ContainsValue`, `GetOrDefault k 기본값`, `Count`, `Keys`, `Values`, `Clear`, `Copy`, `FromLists`. `for p in d`는 넣은 순서로 `KeyValuePair`(`p.Key`, `p.Value`)를 돕니다.
- `HashSet`: `Add`(새로 넣었으면 true), `Remove`, `Contains`, `Count`, `UnionWith`, `IntersectWith`, `ExceptWith`, `IsSubsetOf`, `IsSupersetOf`, `Overlaps`, `SetEquals`.
- `Queue`(`Enqueue`, `Dequeue`, `Peek`), `Stack`(`Push`, `Pop`, `Peek`), `PriorityQueue`(`Enqueue 값 우선순위`, `Dequeue`, `Peek`, `PeekPriority`, 우선순위가 작은 것부터). 모두 `Count`, `Contains`, `Clear`, `Copy`, `ToList`, `for`가 됩니다.
- 키는 값으로 비교합니다 (문자열은 내용, 구조체는 필드). 키가 null이면 오류입니다. 구조체의 실수 필드는 `==`로 비교하므로 NaN이 든 구조체 키는 자신과도 다릅니다 (.NET과 같음).
- 자기 자신을 (안에) 담은 컬렉션을 출력하면 다시 만난 자리는 `[...]`입니다 (`xs.Add xs` 뒤의 `xs`는 `[1, 2, [...]]`).

### Json

```
using Jyuno
class Pet { name, age =>
    string Name = name
    int Age = age
    List<string> Tags = []
}
p = Pet "Mimi" 3
text = Json.Stringify p              // {"Name":"Mimi","Age":3,"Tags":[]}
Console.WriteLine (Json.Stringify p 2)   // 들여쓰기 2칸
Pet q = Json.Deserialize text        // 받는 자리의 타입으로 읽음
List<int> nums = Json.Deserialize "[1, 2, 3]"

j = Json.Parse "{\"items\": [{\"id\": 7}], \"ok\": true}"
Console.WriteLine j["items"][0]["id"].Int    // 7
Console.WriteLine (j.Has "ok")
for item in j["items"] { Console.WriteLine item }
```

- `Json.Stringify`는 숫자, 문자열, bool, null, 리스트, 배열, `Dictionary`(키는 문자열로), `HashSet`, 클래스와 구조체(필드 이름 순서), `DateTime`(`2024-01-02T03:04:05`), `TimeSpan`, `JsonValue`를 바꿉니다. NaN과 무한대, 함수는 오류입니다.
- `Json.Deserialize`는 받는 자리의 타입(변수 선언, 함수 인자, 반환값)으로 읽습니다. 클래스와 구조체는 생성자를 실행하지 않고 필드를 이름으로 채우고, 없는 필드는 처음 값, 모르는 키는 건너뜁니다. 타입이 맞지 않으면 `$.Items[2]: Json의 문자열을 'int'(으)로 바꿀수 없습니다.`처럼 자리를 알려주는 오류입니다. 인터페이스, 함수, `object` 키의 Dictionary 같은 타입은 컴파일 오류입니다.
- `Json.Parse`는 `JsonValue`를 돌려줍니다: `j.Kind`(`"object"`, `"array"`, `"string"`, `"number"`, `"bool"`, `"null"`), `j.IsNull`, `j["키"]`, `j[0]`, `j.Get "키"`(없으면 null), `j.Has`, `j.Count`, `j.Keys`, `for x in j`, `j.String`, `j.Bool`, `j.Int`, `j.Long`, `j.Double`, `j.BigInt`.
- 읽기는 RFC 8259를 엄격하게 따릅니다 (주석, 끝의 쉼표, 작은따옴표는 오류). 깊이는 `Runtime.MaxJsonDepth`(기본 64)까지입니다.

### 날짜와 시간

```
using Jyuno
d = DateTime.New 2024 2 29 13 5 9
Console.WriteLine d                          // 2024-02-29 13:05:09
Console.WriteLine (d.AddMonths 1)
Console.WriteLine (d.ToString "yyyy/MM/dd ddd HH:mm")
span = (DateTime.New 2025 1 1) - d           // TimeSpan
Console.WriteLine span.TotalDays
t = TimeSpan.FromMinutes 90
Console.WriteLine (d + t)
w = Stopwatch.StartNew
Console.WriteLine w.ElapsedMilliseconds
```

- `DateTime`: `New 년 월 일 [시 분 초 [밀리초]]`, `Parse`/`TryParse`(`2024-03-01`, `2024-03-01T10:20:30.5`, 끝에 `Z`나 `+09:00`이면 UTC로 바꿈), `Year`…`Millisecond`, `DayOfWeek`(일요일 0), `DayOfYear`, `Ticks`, `Date`, `TimeOfDay`, `AddYears`…`AddMilliseconds`, `Add`, `ToString 형식`, `IsLeapYear`, `DaysInMonth`. `+ - == < >`를 씁니다. 시간대는 없습니다 (`Now`는 컴퓨터의 시간, `UtcNow`는 UTC).
- `TimeSpan`: `New 시 분 초`/`New 일 시 분 초 [밀리초]`, `FromDays`…`FromMilliseconds`, `Parse`(`1.02:03:04.5`), `Days`…`Milliseconds`, `TotalDays`…`TotalMilliseconds`, `Duration`, `Negate`, `+ - == <`, 단항 `-`.
- `Stopwatch`(`JyunoLibrary.Time`): `New`, `StartNew`, `Start`, `Stop`, `Reset`, `Restart`, `IsRunning`, `Elapsed`, `ElapsedMilliseconds`.
- 형식 문자열: `yyyy yy MM M MMM MMMM dd d ddd dddd HH H hh h mm m ss s f~fffffff tt t`, `'글자'`, `\x`.

### 문자열 서식과 유틸

```
using Jyuno
Console.WriteLine (String.Format "{0} + {1} = {2:F2}" 1 2 3.14159)   // 1 + 2 = 3.14
Console.WriteLine ("[{0,5}] [{0,-5}] {1:X4} {2:N0}".Format 42 255 1234567)
Console.WriteLine (Convert.ToString 0.256 "0.0%")      // 25.6%
Console.WriteLine (Convert.ToString 255L 2)            // 11111111
n = Convert.TryToInt32 "12a"                          // null
sb = StringBuilder.New
sb.Append "a"
sb.AppendLine 1
Console.Write sb.ToString
rng = Random.New 42                                   // 같은 시드는 어디서나 같은 수열
xs = [1, 2, 3, 4]
xs.Shuffle rng
Console.WriteLine (Base64.Encode "안녕")
Console.WriteLine (Hash.Sha256 "abc")
```

- `String.Format`(인자 5개까지)과 `Convert.ToString 값 서식`: `{번호[,너비][:서식]}`, `{{`와 `}}`는 괄호 하나. 서식은 `D`(정수, 자릿수), `X`/`x`(16진수, 음수는 2의 보수), `F`(소수 자리, 기본 2), `N`(천 단위 쉼표), `E`(지수), `P`(백분율), 그리고 `0 # , . %`와 `'글자'`로 만든 사용자 지정 서식입니다. 날짜는 날짜 형식을 씁니다. 반올림은 값의 정확한 십진수에서 0.5를 0에서 먼 쪽으로 합니다 (`2.675`는 실제로 `2.67499…`이므로 `2.67`). 반올림해서 0이 되면 `-`를 붙이지 않습니다.
- 문자열: `IsNullOrWhiteSpace`, `PadLeft 너비 문자`, `PadRight 너비 문자`, `IndexOf 값 시작`, `Insert 위치 값`, `Remove 시작 [개수]`, `EqualsIgnoreCase`.
- `Convert`: `TryToInt32`, `TryToInt64`, `TryToDouble`, `TryToBoolean`은 읽지 못하면 null입니다. `ToString 정수 진법`과 `ToInt64 문자열 진법`은 2~36진법이고 음수는 앞에 `-`입니다.
- `StringBuilder`: `New`, `Append`, `AppendLine`, `Insert`, `Remove`, `Clear`, `Length`, `ToString`.
- `Random.New 시드`: `Next`, `Next 최대`, `Next 최소 최대`, `NextDouble`. xoshiro128**라서 Interpret, JIT, AOT, Native JS가 같은 수열을 만듭니다. `xs.Shuffle rng`도 같은 순서입니다. 시드 없는 `xs.Shuffle`, `Guid.New`는 `JyunoLibrary.Random`입니다.
- `Base64.Encode`/`Decode`는 UTF-8 문자열을 다룹니다 (형식이나 UTF-8이 틀리면 오류). `Hash.Sha256`은 소문자 16진수, `Hash.Crc32`는 `uint`입니다.
- `Math.Cbrt`는 네 방식이 같은 값입니다. 다른 삼각함수, 로그, 거듭제곱은 Native JS에서 마지막 자리가 다를 수 있습니다.

## 10. 스레드, yield, lock

```
using Jyuno
t = Thread {                               // 만들기만 함 (JyunoLibrary.Thread)
    Console.Write "Hello,"
    yield {                                // 여기부터 일시정지와 중지를 받음
        Wait 1000
        Console.Write " World"
    }
}
t.Run                                      // 시작
t.Pause                                    // 일시정지 요청 ("Hello,"만 쓰고 멈춤)
```

스레드는 같은 프로그램의 전역 변수와 람다가 붙잡은 변수를 함께 씁니다.

| 쓰는 법 | 동작 |
|---|---|
| `Thread { ... }` | 스레드를 만듦 (아직 실행하지 않음) |
| `t.Run` | 시작. 두번 부르면 오류 |
| `t.Pause`, `t.Resume` | 일시정지 요청과 풀기. 기다리지 않고 바로 돌아옴 |
| `t.Stop` | 중지 요청. 멈춰 있거나 yield 안에서 `Wait` 중이면 바로 깸 |
| `t.Join` | 끝날 때까지 기다림. 스레드가 오류로 끝났으면 그 오류를 다시 던짐 (줄 번호는 스레드의 것) |
| `t.Join 500` | 0.5초까지 기다림. 끝났으면 `true` |
| `t.State` | `Created`, `Running`, `Paused`, `Stopped`, `Finished`, `Failed` |
| `t.IsAlive` | 시작했고 아직 끝나지 않음 |

**yield**
- `yield { }`에 들어가는 순간부터 블록이 끝날 때까지, 그 안에서 부른 Jyuno 함수 안까지 일시정지와 중지를 받습니다. 들어가는 곳도 확인 지점이라서 yield 밖에서 미리 온 요청은 들어가자마자 처리됩니다.
- 확인 지점은 yield 블록 안에서는 문장마다, 거기서 부른 함수 안에서는 함수에 들어갈 때와 반복 한 바퀴마다입니다.
- 호스트(.NET) 함수 하나는 원자적입니다. 실행하는 동안에는 멈추지 않고, 끝난 다음 확인 지점에서 멈춥니다. (`Wait`는 중지에만 일찍 깹니다)
- 중지는 스크립트의 `catch`로 잡을 수 없고 `finally`는 돕니다.
- yield 밖에서는 요청이 쌓이기만 하고 코드는 그대로 돕니다. 스레드가 없으면 `yield`는 아무 일도 하지 않습니다.

**lock**
- `lock x { }`는 참조 값 `x`(리스트, 배열, 문자열, 클래스 객체 등)로, `lock { }`은 프로그램 하나의 잠금으로 잠급니다. 같은 스레드는 다시 들어갈 수 있습니다. 값 타입이면 컴파일 오류, null이면 실행 오류입니다.
- lock 안에서는 일시정지와 중지를 미루고 lock이 끝난 다음 확인 지점에서 처리하므로, 멈춘 스레드가 잠금을 쥐고 있지 않습니다.
- `count += 1`은 원자적이지 않습니다. 여러 스레드가 함께 고치는 값과 리스트는 lock으로 감싸세요.

**메인이 끝날 때**
- 메인 코드가 끝나면 남은 스레드에 중지를 요청하고 끝나길 기다립니다. yield 밖을 실행중인 스레드는 yield에 오거나 끝날 때까지 돕니다. 끝까지 돌게 하려면 `t.Join`을 씁니다.
- `Join`하지 않은 스레드가 오류로 끝났으면, 메인이 오류 없이 끝난 뒤 실행이 그 오류로 끝납니다 (처음 실패한 것 하나).
- 한번에 실행할 수 있는 스레드 수는 프로그램이 정합니다 (기본 16, 넘으면 잡을 수 없는 오류).
- `import`한 파일은 여러 스레드가 함께 불러도 한번만 실행되고, 다른 스레드는 실행이 끝날 때까지 기다립니다.
- 웹 플레이그라운드(Blazor WebAssembly)에서는 스레드를 쓸 수 없습니다.

## 11. 클래스, 구조체, 인터페이스

```
using Jyuno

class Animal { sound =>              // 본문이 곧 생성자: 첫 줄의 '매개변수 =>'가 생성자의 매개변수
    string Sound = sound             // 생성자에서 선언하거나 대입한 이름이 필드
    void Play { Console.WriteLine Sound }
    string Describe { return "Animal " + Sound }
}

class Cat {
    base = Animal "meow"             // 상속: 본문의 첫 문장, 부모 생성자의 인자
    Lives = 9
    void Play {                      // 같은 이름과 매개변수면 다시 정의 (가상 함수)
        Console.WriteLine "Cat: " + base.Sound
        base.Play                    // 부모의 것
    }
}

c = Cat                              // 객체 만들기: 생성자 호출과 같음 (Animal "woof")
Animal a = c                         // 업캐스팅은 암묵적
a.Play                               // Cat의 Play
Cat? back = a -> Cat                 // 다운캐스팅: 실패하면 null
Console.WriteLine c                  // Cat { Sound = meow, Lives = 9 }
```

| | 클래스 `class` | 구조체 `struct` | 인터페이스 `interface` |
|---|---|---|---|
| 값 | 객체를 가리킴 (참조) | 넣을 때마다 복사 (값) | 구현한 클래스의 객체를 가리킴 |
| `==` | 같은 객체인지 | 필드를 모두 비교 | 같은 객체인지 |
| 상속 | 클래스 하나 (`base =`) | 구조체 하나 (`base =`) | 인터페이스 여러개 (`this IA IB`) |
| 메서드 다시 정의 | 됨 (모든 메서드가 가상 함수) | 안 됨 | 선언만 (본문 없음) |
| 바꾸기 | 업캐스팅은 암묵적, 다운캐스팅은 `x -> T` | 업캐스팅만 (부모 필드만 복사) | 업캐스팅은 암묵적, `x -> T` |
| 인터페이스 구현 | `this IA IB` | 안 됨 | |

**선언과 생성자**
- 클래스, 구조체, 인터페이스는 파일 최상위나 네임스페이스에 선언하고, 선언 위치와 관계없이 씁니다. `import`한 파일의 타입도 씁니다.
- 본문은 생성자입니다. 생성자의 매개변수는 여는 줄에 `{ x, int y =>`처럼 씁니다 (람다와 같음). 타입을 적지 않은 매개변수는 `auto` 함수처럼 인자 타입으로 정해집니다.
- 본문(생성자)에서 선언하거나 처음 대입한 이름이 필드입니다. 타입을 적지 않은 필드는 변수처럼 처음 정해지는 타입이 됩니다. 매개변수 이름은 필드가 될 수 없습니다.
- 본문의 함수 선언은 메서드입니다. 메서드와 생성자 안에서는 필드와 메서드를 이름으로 쓰고, `this`는 그 객체입니다 (`this.Count`, `return this`).
- 만들기는 생성자 호출 `Animal "woof"`, 인자가 없으면 이름만 씁니다. `Point p`처럼 값 없이 선언하면 구조체는 필드가 모두 처음 값인 구조체 (생성자는 부르지 않음), 클래스는 null입니다.
- 객체를 출력하면 `Cat { Sound = meow, Lives = 9 }`처럼 타입 이름과 필드를 보입니다.
- 값 없는 선언 `Point p`와 매개변수 없는 함수 `Point Make { }`는 같은 파일이 선언한 타입만 됩니다 (아니면 `Point p`는 인자 하나인 호출). `import`한 타입은 `Shape s = Circle 2.0`처럼 값과 함께 선언합니다.
  점으로 이은 이름은 `Geo.Vec v`처럼 전체가 이 파일이 네임스페이스 안에 선언한 타입일 때만 선언입니다. `m.Circle r`은 `Circle` 타입이 있어도 값 `m`의 메서드 `Circle`을 `r`로 부르는 호출입니다.

**상속**
- `base = 부모 인자...`는 생성자의 첫 문장입니다. 부모의 생성자를 같은 객체로 먼저 부릅니다. 자식은 자기 생성자의 매개변수만 받습니다.
- 부모의 필드와 메서드는 이름으로 쓰거나 `base.Sound`, `base.Play`로 씁니다. `base.Play`는 다시 정의한 것이 아니라 부모의 메서드를 부릅니다.
- 클래스의 메서드는 모두 가상 함수입니다. 부모에 같은 이름이 있으면 매개변수 타입과 반환 타입이 같아야 하고 (다시 정의), 다르면 컴파일 오류입니다. 다시 정의하는 메서드는 두 메서드 모두 매개변수의 타입을 적습니다. 이름이 같은 메서드를 여러개 둘 수는 없습니다.
- 구조체는 구조체만, 클래스는 클래스만 상속합니다. 구조체는 부모의 메서드를 다시 정의할 수 없습니다.

**인터페이스**
```
interface IShow { string Show }
interface IPlayable {
    this IShow                            // 부모 인터페이스 (여러개는 'this IA IB')
    void Play, int times                  // 메서드 선언: 반환 타입과 매개변수 타입을 모두 적음
}
class Piano { name =>
    this IPlayable                        // 구현 (부모 인터페이스의 메서드도 모두)
    Name = name
    void Play, int times { repeat times { Console.WriteLine Name } }
    string Show { return "Piano " + Name }
}
IShow s = Piano "Y"
Console.WriteLine s.Show
```
- 클래스는 구현한 인터페이스의 메서드를 모두 같은 이름, 매개변수 타입, 반환 타입으로 가져야 합니다 (부모 클래스의 것도 됨). 필드는 인터페이스의 메서드가 되지 않습니다.
- 인터페이스는 만들 수 없고, 구조체는 인터페이스를 구현할 수 없습니다.

**바꾸기 `->`**
- 자식 → 부모, 클래스 → 구현한 인터페이스, 인터페이스 → 부모 인터페이스는 암묵적입니다 (`Animal a = c`, 매개변수, 리스트).
- 그 밖은 `x -> T`로 바꿉니다. 결과는 `T?`이고, 실제 타입이 T(나 그 자식)가 아니면 null입니다. `object`에서도 바꿀 수 있습니다.
- 구조체는 다운캐스팅할 수 없습니다. 자식 구조체를 부모 구조체에 넣으면 부모의 필드만 복사합니다 (잘라냄).
- 관계없는 클래스끼리(어느 쪽도 다른 쪽의 자식이 아님)의 `->`와 `==`는 컴파일 오류입니다.

**구조체는 값**
- 변수, 필드, 인자, 리스트, 반환값에 넣을 때 복사합니다 (C#과 같음). `q = p` 뒤에 `q.X = 5`는 `p`를 바꾸지 않습니다. `for`의 변수도 복사본입니다.
- 복사는 얕습니다: 안의 구조체는 복사하고, 리스트와 클래스 객체는 같은 것을 가리킵니다.
- 메서드는 그 변수나 필드의 값을 바꿉니다 (`p.Move 1 1`). 리스트의 원소나 함수의 결과처럼 변수가 아닌 값의 필드에는 대입할 수 없습니다 (`xs[0].X = 1`은 오류: 꺼내서 바꾼 뒤 다시 넣음).
- 구조체의 메서드 안의 람다는 `this`(필드와 메서드 포함)를 쓸 수 없습니다. 지역 변수에 넣어서 씁니다.
- 구조체가 null 가능이 아닌 자기 자신을 필드로 가질 수 없습니다 (`T?`로 선언하거나 클래스를 씁니다).

**그 밖**
- null은 `T?`에만 넣습니다. `x?.Field`는 쓸 수 있고, `?.`로 메서드를 부를 수는 없습니다. null인 객체의 필드와 메서드를 쓰면 실행 오류 `null을 처리할수 없습니다.`입니다.
- 클래스 객체로 `lock`할 수 있습니다 (구조체는 오류).
- 모든 멤버는 public입니다. 연산자 오버로딩은 아직 없습니다.
- 메서드는 함수 값(`:M`)으로 쓸 수 없습니다. 람다 `{ x => obj.M x }`를 씁니다.
- 호스트(.NET)에는 `Jyuno.Execution.ScriptObject`로 넘어갑니다 (`TypeName`, `FieldNames`, `o["Sound"]`). AOT(Native C#)도 같은 모양이고, C#의 클래스나 구조체로 바꾸지는 않습니다.

## 12. 아직 없는 것

연산자 오버로딩, private 멤버, 파일 라이브러리, 정규식, 메모리 한도, 1.x 변환기(`jyuno migrate`)는 다음 단계에서 정합니다.
