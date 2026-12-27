# Jyuno 2.0 언어 (프리뷰)

`next` 분기의 Jyuno 2.0 언어 문서입니다. 1.x 문법과 호환되지 않습니다. (1.x 문서는 `master` 분기에 있습니다)
실행 방식은 Interpret와 JIT이고, 스크립트를 C# 코드(AOT)나 JavaScript 파일(Native JS)로 바꿀 수도 있습니다. 결과(출력, 오류, 줄 번호)는 모두 같습니다. (Native JS에서는 스레드와 decimal을 쓸 수 없고, AOT는 [상수 계산이 모두 올바를 때만](#aot의-상수-계산) 빌드합니다)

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
- 대소문자를 구분합니다. 키워드와 기본 타입의 이름은 이름으로 쓸 수 없습니다.
- 나중에 문법이 될 수 있는 단어도 예약어라서 이름으로 쓸 수 없습니다: `is` `as` `static` `abstract` `async` `await` `do` `when` `where` `public` `protected` `override` `params` `ref` `out` `record` `event`. (호스트가 넣는 함수와 상수의 이름도 같음)

## 2. 자료형과 상수

| Jyuno | .NET | |
|---|---|---|
| `sbyte` `byte` `short` `ushort` `int` `uint` `long` `ulong` | 정수 | 타입이 정해지지 않은 정수의 기본은 `long` |
| `float` `double` `decimal` | 실수 | 타입이 정해지지 않은 실수의 기본은 `double` |
| `char` | `Char` | `'a'` |
| `bool` | `Boolean` | `true`, `false` |
| `string` | `String` | `"a"` (이스케이프 `\n \t \r \0 \\ \" \' \uXXXX`), 값을 넣는 `$"{name}님"` ([문자열 보간](#문자열-보간)) |
| `object` | `Object` | 아무 값 |
| `T[]`, `List<T>` | 배열, 리스트 | `[1, 2, 3]`은 배열, `List<long> xs = [1, 2, 3]`은 리스트 ([9장](#배열)) |
| `Tuple<A, B>`, `Tuple<A, B, C>` | 튜플 (`ValueTuple`) | `Tuple.Create 1 "a"`, `t.Item1` |
| `Func<...>`, `Action<...>` | 함수 값 | |
| `bigint` | `BigInteger` | 크기 제한 없는 정수. `10n` |
| `T?` | null 가능 타입 | `int?`는 `Nullable<int>` |
| `Dictionary<K, V>`, `HashSet<T>`, `Queue<T>`, `Stack<T>`, `PriorityQueue<T, P>` | 컬렉션 | `["a": 1]`은 Dictionary, `[:]`는 빈 Dictionary ([9장](#컬렉션)) |
| `DateTime`, `TimeSpan`, `Stopwatch` | 날짜와 시간 | [9장](#날짜와-시간) |
| `JsonValue`, `StringBuilder`, `Random` | 라이브러리 타입 | [9장](#json) |
| `Error` | catch의 오류 값 | `e.Message`, `e.Value`, `e.Line`, `e.Code` ([7장](#오류의-종류)) |
| 클래스, 구조체, 인터페이스 | 스크립트가 선언한 타입 | [11장](#11-클래스-구조체-인터페이스) |
| `Box<int>`, `Pair<int, string>` | 스크립트가 선언한 제네릭 타입의 닫힌 타입 | [12장](#12-제네릭) |

- 정수 `10`, `0xFF`, `0b1010`, `1_000_000`. 실수 `1.5`, `1e3`.
- 접미사로 타입을 정합니다: `10u`(uint), `10L`(long), `10UL`(ulong), `10n`(bigint), `1.5f`(float), `1.5d`(double), `1.5m`(decimal).
- 접미사가 없는 숫자는 쓰이는 곳에서 타입이 정해집니다. 정수 상수가 그 타입의 범위를 넘으면 컴파일 오류입니다 (`byte b = 300`). 실수 상수는 정수 자리에 쓸수 없습니다 (`int x = 3.9`는 오류, 형변환 옵션이 관대면 0 쪽으로 버려서 3, [암묵적 형변환](#암묵적-형변환)).
- 값 없이 선언한 변수의 처음 값은 `string`이면 `""`, 리스트는 빈 리스트, 배열은 빈 배열, 컬렉션과 `StringBuilder`, `Stopwatch`는 빈 것, `DateTime`은 `0001-01-01 00:00:00`, `TimeSpan`은 0, 구조체는 필드가 모두 처음 값인 구조체, 그 외는 0/false/null입니다.
- `bigint`는 `+ - * / % & | ^ ~ << >>`와 비교를 씁니다. 나눗셈은 0 쪽으로 버립니다. 정수나 `char`와 섞으면 `bigint`, `decimal`과는 `decimal`, `float`/`double`과는 `double`이 됩니다. 작은 타입에 넣을 때(`long x = b`, `(long)b`) 범위를 넘으면 오류입니다. 크기는 `Runtime.MaxBigIntegerBits`(기본 262144비트)까지입니다.

### 문자열 보간

```
name = "지윤"
n = 7
Console.WriteLine $"{name}님, {n + 1}번째입니다"     // 지윤님, 8번째입니다
Console.WriteLine $"[{3.14159:F2}] [{n,4}] [{n,-4}]" // [3.14] [   7] [7   ]
Console.WriteLine $"{n > 5 ? "크다" : "작다"} {{그대로}}"  // 크다 {그대로}
```

- `$"..."`의 `{ }` 안에는 식을 씁니다. 호출(`{Math.Abs -n}`), 조건 연산자, 람다, 다른 문자열과 보간 문자열도 됩니다. 값이 없는 호출(`void`)은 컴파일 오류입니다.
- 값은 `"" + x`와 같은 모양으로 들어갑니다 (null은 `null`, 컬렉션은 `[1, 2]`).
- `{값,너비}`는 자리 맞춤(음수면 왼쪽), `{값:서식}`은 서식이고 `{값,너비:서식}`처럼 함께 씁니다. 서식은 `String.Format`과 같습니다 ([9장](#문자열-서식과-유틸)).
- 중괄호를 그대로 쓰려면 `{{`, `}}`입니다. 보간 문자열도 한 줄 안에서 닫아야 합니다.
- 넣은 값이 모두 상수면 보간 문자열도 상수입니다 (`const`, `constexpr`에 쓸 수 있음).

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
constexpr primes = [2, 3, 5]   // 상수 컬렉션
```

- 타입이 미정인 변수는 처음 "타입을 정해주는 곳"(정해진 타입과의 연산, 타입이 있는 변수/매개변수에 넣기, 반환)에서 타입이 정해지고, 그 뒤로 바뀌지 않습니다.
- 파일 끝까지 정해지지 않으면 정수는 `long`, 실수는 `double`, null만 들어온 변수는 `object?`, 그 외는 `object`입니다.
- 숫자, `char` 사이는 C#처럼 넓어지는 쪽만 자동으로 바뀝니다 (`int` → `long`). 프로그램이 형변환 옵션으로 더 엄격하게나 C 계열처럼 넓게 정할수 있습니다 ([암묵적 형변환](#암묵적-형변환)).
- 정수 계산의 결과가 타입의 범위를 넘으면 오류입니다. 순환하게 하려면 [`unchecked { }`](#정수-넘침)로 감쌉니다. 정수 `/`는 버림, `0`으로 나누면 오류입니다.

### 정수 넘침

```
int x = 2147483647
try { x += 1 } catch e { Console.WriteLine e.Message }   // 값이 타입의 범위를 벗어났습니다.

int Hash { string s =>
    int h = 17
    for c in s {
        unchecked { h = h * 31 + (int)c }                // 넘치는 비트를 버림
    }
    return h
}
```

- `int`, `uint`, `long`, `ulong`의 `+`, `-`, `*`, 단항 `-`와 복합 대입(`+=` 등)이 범위를 넘으면 실행 오류입니다 (`e.Code`는 `Overflow`). 상수끼리의 계산이 넘치면 컴파일 오류입니다.
- 작은 정수의 복합 대입은 결과가 그 변수에 들어가야 합니다: 255인 `byte b`의 `b += 1`은 오류입니다. (`b + 1`은 `int`라서 256)
- `unchecked { }` 안에서는 넘치는 비트를 버립니다. 안에 쓴 람다도 같고, 안에서 부른 다른 함수에는 해당하지 않습니다.
- 형변환(`(int)x`, `(byte)n`)과 비트 연산(`<<`, `&`, `~` 등)은 어디서나 넘치는 비트를 버립니다. 실수는 넘치지 않고 `Infinity`가 됩니다.
- `Sum`이나 `Array.Range`처럼 정수를 더하는 라이브러리 함수도 넘치면 오류입니다. 크기 제한 없는 계산에는 `bigint`를 씁니다.

### constexpr 컬렉션

```
constexpr fibo = [ 0, 1, 1, 2, 3, 5 ]
constexpr List<string> names = ["a", "b"]

a = fibo[5]              // 컴파일한 코드에는 a = 5
n = fibo.Length          // 6
b = fibo[i]              // i가 변수면 실행할 때 읽음 (복사하지 않음)
xs = fibo                // 변수에 넣을 때 복사
xs[0] = 100              // fibo는 그대로
```

- 원소는 모두 상수여야 합니다 (숫자, char, bool, string, null과 그 컬렉션, 상수로 계산한 식). 타입을 적지 않으면 읽는 자리에 따라 배열이나 리스트가 됩니다 (`List<int> ys = fibo`).
- 상수 인덱스로 읽은 원소와 `Length`, `Count`는 상수입니다. 다른 상수, `constexpr` 매개변수, `enum`의 값, `switch`의 케이스에 쓸 수 있습니다. 상수 인덱스가 범위를 벗어나면 컴파일 오류입니다.
- 실행할 때의 변수, 필드, 보통 매개변수에 넣거나 반환하면 그때마다 새 복사본입니다. `fibo[i]`로 읽기, `for`, 순수 라이브러리 함수의 인자(`String.Join "," names`), `constexpr` 매개변수로 넘기기는 복사하지 않습니다.
- 상수의 원소에 대입하거나(`fibo[0] = 1`) `Add`, `Sort`처럼 바꾸는 함수를 부르면 컴파일 오류입니다.
- 숫자나 문자열 하나는 `const`와 `constexpr`이 같습니다. 컬렉션은 `constexpr`로만 선언합니다.

### enum

```
enum Num {
    One = 1
    Two = 2
    4 = Four             // 값을 앞에 써도 됨
    Five                 // 값이 없으면 앞의 값 + 1 (처음이면 0)
}
enum Op { base = string, Add = "+", Sub = "-" }

Console.WriteLine Num.One + Num.Four    // 5
Op op = Op.Add                          // 타입 이름: string과 같음
```

- 이름이 붙은 상수의 묶음입니다. 본문의 선언은 모두 enum의 멤버이고, 줄바꿈이나 쉼표로 나눕니다. `const int Six = 6`, `int Seven = 7`처럼 선언의 모양으로 써도 같습니다.
- 값은 컴파일할 때 정해지는 숫자, char, bool, string입니다. 한 enum에 여러 타입을 섞을 수 있습니다. 같은 enum의 다른 멤버는 이름만으로 씁니다 (`Both = One + Two`). 앞의 값이 정수가 아니면 다음 멤버의 값은 생략할 수 없습니다.
- `base = 타입`을 적으면 그 타입의 값만 넣을 수 있습니다. `base = int`면 int 범위를 벗어난 값이나 문자열은 컴파일 오류입니다. 적지 않은 정수는 쓰는 자리에서 타입이 정해집니다 (`byte b = Num.One`).
- **enum은 새 타입이 아니라 상수의 이름과 타입의 별칭입니다.** 읽은 값은 그 타입의 상수 그대로입니다 (`Num.One`은 `1`). enum의 이름을 타입으로 쓰면 `base`의 타입, `base`가 없으면 멤버들의 타입과 같습니다. 멤버의 타입이 여러 가지면 타입으로 쓸 수 없습니다.
- 그래서 C#의 enum과 다른 점이 있습니다: 멤버가 아닌 값도 들어가고(`Num n = 100`), 다른 enum의 값과도 비교되고, 출력하면 이름이 아니라 값이 나오고(`Console.WriteLine Num.One`은 `1`), 타입만 다른 오버로드로 나눌 수 없습니다. 이름이 필요하면 `switch`로 적습니다. 2.x에서는 이 규칙이 바뀌지 않습니다.
- 파일 최상위나 네임스페이스에 선언하고, 선언하기 전의 줄에서도 쓸 수 있습니다.

### 암묵적 형변환

숫자, `char`, `bool` 사이의 암묵적 형변환은 프로그램이 정하는 형변환 옵션(`Runtime.Conversion`)을 따릅니다. 컴파일할 때 정해지므로 Interpret, JIT, AOT, Native JS가 같은 규칙입니다.

| 옵션 | 넓어지는 변환 (`int` → `long`) | 좁아지는 변환 (`long` → `int`) | 숫자 ↔ `bool` | 다른 타입끼리의 연산 (`int + long`) | null일수 있는 값 (`T?` → `T`) |
|---|---|---|---|---|---|
| 엄격 (`Strict`) | 형변환을 적음 | 형변환을 적음 | 안 됨 (`x != 0`) | 형변환을 적음 | 오류 |
| 기본 (`Widening`, 기본값) | 자동 (C#과 같음) | 형변환을 적음 | 안 됨 (`x != 0`) | C#처럼 넓은 쪽으로 | 경고하고 자동 |
| 관대 (`Lenient`) | 자동 | 자동 (잘림) | 자동 (C처럼) | C처럼 넓게 | 자동 |

```
int i = 7
long l = i             // 기본: 넓어지므로 자동. 엄격: (long)i
double d = i / 2.0     // 기본: 3.5. 엄격: (double)i / 2
int back = (int)l      // 좁아지는 쪽은 형변환 (관대는 int back = l)
int code = 'a'         // 기본: char → int는 넓어짐. 엄격: (int)'a'
if i != 0 { ... }      // 기본과 엄격: 조건은 bool. 관대는 if i { ... }
```

**기본 (Widening)**
- C#의 암시적 숫자 변환만 자동입니다: 작은 정수 → 큰 정수, 정수와 `char` → 실수와 `decimal`, `char` → `ushort`/`int`/`long` 등, `float` → `double`, 정수 → `bigint`, `T` → `T?`.
- 두 숫자의 계산은 C#의 승격을 따릅니다 (`int + long`은 `long`, `uint + int`는 `long`, `'a' + 1`은 `int`인 98, `n / 2.0`은 `double`). C#이 막는 조합(`ulong`과 부호 있는 정수, `decimal`이나 `bigint`와 `float`/`double`, `bigint`와 `decimal`)은 오류이고 형변환을 적습니다.
- 타입이 정해지지 않은 상수는 쓰이는 곳의 타입이 됩니다 (`byte b = 3`, `double d = 1`). 상대 타입이 될수 없으면 기본 타입(`long`/`double`)으로 정하고 승격합니다 (`n`이 int일 때 `n / 2.0`은 double, `c ? n : 2.5`는 double).
- 조건(`if`, `while`, `!`, `&&`, `||`, `? :`)은 `bool`이어야 합니다. 숫자는 `x != 0`처럼 비교합니다.
- 라이브러리 함수는 C#의 규칙으로 오버로드를 고릅니다 (`long n`이면 `s.Substring (int)n`).

**엄격 (Strict)**
- 타입이 다른 숫자(`char` 포함)끼리는 넓어지든 좁아지든 형변환을 적습니다: `long l = (long)i`, `Math.Sqrt (double)n`, `xs.Add (long)i`.
- 연산의 두 값은 같은 타입이어야 합니다 (`(long)i + l`). 같은 타입의 계산 결과는 C#과 같습니다 (`byte + byte`는 `int`).
- 타입이 정해지지 않은 상수는 형변환이 아니므로 상대 타입을 따릅니다 (`l + 1`, `d * 2`, `float f = 2`). 상대 타입이 될수 없는 상수는 오류입니다 (`i / 2.0`은 `(double)i / 2.0`처럼).
- `T` → `T?`, 값 → `object`, 자식 → 부모는 그대로 자동입니다.

**관대 (Lenient)**: C 계열처럼 넓게 자동으로 바뀝니다. 형변환(`(int)x`)을 적지 않아도 됩니다.

```
long big = 5000000000
int i = big            // 705032704 (넘치는 비트는 버림)
int t = 3.9            // 3 (0 쪽으로 버림)
char c = 66            // 'B'
bool on = 2            // true (0이 아니면 true)
int one = true         // 1
while count { ... }    // count != 0
odd = n % 2 ? "홀" : "짝"
```

- 숫자 타입(정수, 실수, `decimal`, `bigint`)과 `char` 사이는 어느 쪽으로든 바뀝니다. 작은 타입으로 갈 때는 형변환을 적은 것과 같습니다: 정수는 넘치는 비트를 버리고, 실수 → 정수는 0 쪽으로 버리고, `bigint`와 `decimal`은 범위를 넘으면 오류입니다.
- 숫자와 `char`는 `bool`이 필요한 곳(조건, `!`, `&&`, `||`, `? :`의 조건, `bool` 변수, 매개변수, 반환값)에서 `x != 0`입니다. 실수의 NaN은 true입니다.
- `bool`은 숫자가 필요한 곳에서 `true`가 1, `false`가 0입니다. 산술(`true + 1`은 2), 비교, 비트 이동, 단항 `-` `~`에서 `bool`은 `int`로 계산합니다. `bool`끼리의 `& | ^ == !=`는 논리 연산이고, 숫자와 섞이면 정수 연산입니다 (`true & 2`는 0).
- 두 숫자의 계산은 C#의 승격을 따르고, C#이 막는 조합은 C처럼 계산합니다: `ulong`과 부호 있는 정수는 `ulong`(`int n = -1`이면 `n < 5UL`은 false, 이 조합의 계산은 넘쳐도 오류 없이 순환), `decimal`이나 `bigint`와 `float`/`double`은 `double`, `bigint`와 `decimal`은 `decimal`입니다.
- 라이브러리 함수는 먼저 C#의 규칙으로 맞는 오버로드를 고르고, 맞는 것이 없을 때만 넓은 변환으로 고릅니다 (`long n`이어도 `s.Substring n`, `xs.Add n`).

**모든 옵션에서**
- 형변환 `(T)x`는 숫자와 `char` 사이 어디로든 됩니다 (정수는 넘치는 비트를 버리고, 실수 → 정수는 0 쪽으로 버림).
- null일수 있는 값을 null이 아닌 타입에 넣는 것은 [아래](#null일수-있는-값을-넣기)의 규칙을 따릅니다. `T?`끼리는 `T`끼리 되는 변환만 됩니다 (기본은 `int?` → `long?`, 관대는 `long?` → `int?`도).
- 문자열, 객체, 컬렉션은 숫자나 `bool`로 바뀌지 않습니다 (`if "text"`는 오류).
- 복합 대입은 C#처럼 결과를 대상 타입으로 바꿉니다 (`byte b`의 `b += 10`). 결과가 대상 타입의 범위를 넘으면 [오류](#정수-넘침)입니다. 오른쪽 값은 대상 타입으로 암묵적으로 바뀌어야 합니다.
- 원소 타입을 적은 배열의 정수 상수는 형변환 옵션과 관계없이 `char`가 됩니다 (`char[26, 'b']`, 범위 0~65535). 배열을 쓰는 편의를 위한 예외이고, 변수에는 `char c = 66`이 아니라 `char c = (char)66`으로 씁니다.

#### null일수 있는 값을 넣기

`T?` 값을 `T`가 필요한 곳(변수, 매개변수, 반환값, 조건, 컬렉션의 원소, 인덱스 등)에 넣을 때입니다. null인지 [확인한 값](#5-null-가능-타입)은 이미 `T`이므로 어느 옵션에서나 그대로 넣습니다.

```
string s = Console.ReadLine            // 엄격: 오류, 기본: 경고, 관대: 그대로 됨. 입력이 끝나서 정말 null이면 이 줄에서 실행 오류
string t = Console.ReadLine ?? ""      // 어느 옵션에서나 경고 없음
```

- 엄격은 컴파일 오류, 기본은 경고하고 바꾸고, 관대는 null이 아닌 것으로 보고 경고 없이 바꿉니다. 경고는 컴파일을 막지 않으며 호스트가 `Script.Warnings`나 `Runtime.OnWarning`으로 받습니다.
- 바꾼 값은 `x!`와 같습니다: 실행할 때 정말 null이면 그 자리에서 `null인 값을 썼습니다.` 오류입니다. 그래서 `?`가 없는 타입의 변수에는 어느 옵션에서도 null이 들어가지 않습니다.
- 안쪽 타입끼리는 옵션의 다른 규칙을 그대로 따릅니다 (기본에서 `int?` → `long`은 경고하고 되고, `long?` → `int`는 `(int)x`를 적음).
- 라이브러리 함수는 먼저 `T?`를 그대로 받는 오버로드를 고르고, 없을 때만 null이 아닌 것으로 보고 고릅니다.
- null뿐인 값(`string s = null`)은 어느 옵션에서나 오류입니다. `T?`의 멤버를 읽거나 부르는 것(`s.Length`)은 형변환이 아니므로 null을 먼저 확인하거나 `s?.Length`, `s!.Length`로 씁니다.

### 변수 영역

- **선언은 언제나 지역 변수입니다.** 함수와 람다 안에서 `타입 이름 = 값`이나 `auto 이름 = 값`으로 선언하면, 같은 이름의 전역 변수나 필드가 있어도 새 지역 변수이고 바깥의 값은 바뀌지 않습니다.
- 선언하지 않고 대입하면(`이름 = 값`) 같은 이름의 전역 변수가 있을 때는 그 전역 변수가 바뀌고, 없으면 그 함수 전체의 지역 변수를 새로 만듭니다.
- 파일 최상위에서 대입하거나 선언한 이름은 전역 변수입니다. 함수는 선언 위치와 관계없이 전역 변수를 씁니다. 최상위의 `if`, `for`, `while`, `try` 같은 블록 안에서 **선언한** 변수는 그 블록의 지역 변수입니다 (선언하지 않고 대입한 이름은 전역 변수).
- 선언은 그 함수(최상위의 블록이면 그 블록) 전체에서 이름의 주인을 정합니다. 선언보다 앞에서 그 이름을 쓰거나 대입하면, 같은 이름의 전역 변수가 있어도 오류입니다. 처음 값에 자기 자신을 쓰는 것(`int total = total + 1`)도 오류입니다.
- 지역 변수에 가려진 이름은 전역 변수면 `::total`, 필드면 `this.hp`, 네임스페이스의 변수면 `Game.score`로 씁니다.
- `for`의 변수와 `catch`의 변수는 그 블록에만 있고, 반복마다 새 변수입니다 (람다가 따로 붙잡음).
- 새로 만든 지역 변수를 읽는 곳이 없고 이름이 다른 변수나 필드와 비슷하면(`cuont = 5`, `count`가 있을 때) 경고입니다. 일부러 쓰지 않는 변수는 `_`로 시작하는 이름을 씁니다.

```
total = 100
int Count { int[] xs =>
    int total = 0              // 새 지역 변수
    for x in xs { total += x }
    ::total += 1               // 전역 변수
    return total
}
void Reset { total = 0 }       // 선언이 없으므로 전역 변수가 바뀜
if total > 1 {
    int total = 5              // 이 블록에만 있는 변수
}
```

### 값을 넣기 전에 읽기

```
if c { x = 5 }
Console.WriteLine x            // 컴파일 오류: 'x'에 값이 없을수 있습니다 (c가 false일 때)

if c { y = 5 } else { y = 6 }
Console.WriteLine y            // 모든 경로에서 넣었으므로 됨

int z                          // 값 없이 선언하면 처음 값(0)이 들어감
if c { z = 5 }
Console.WriteLine z
```

- 변수는 읽는 곳까지 오는 모든 경로에서 값을 넣은 뒤에 읽습니다. `if`, 반복문, `switch`, `try`, `ttl`의 안에서만 넣은 변수는 밖에서 값이 없을 수 있으므로 컴파일 오류입니다 (C#과 같음). 복합 대입, 원소에 대입, 멤버 호출도 읽는 것입니다.
- `return`, `throw`, `break`, `continue`로 나가는 쪽은 세지 않고, 조건이 상수 `true`, `false`이거나 기본 케이스가 있는 `switch`도 그대로 따집니다.
- 처음 값으로 시작하려면 `int z`, `string s`처럼 타입을 적어 선언합니다.
- 최상위에서도 같습니다. 함수와 람다 안에서 전역 변수를 읽는 것은 언제 불릴지 모르므로 확인하지 않습니다. 대입하기 전에 불리면 그 타입의 처음 값입니다.

## 4. 연산자

우선순위는 C#과 같고, 타입이 다른 숫자의 계산은 [암묵적 형변환](#암묵적-형변환)을 따릅니다.

| 우선순위 (높은 것부터) | |
|---|---|
| `x.y` `x?.y` `x[i]` `x[a..b]` `F a b` `:F` | 멤버, 인덱스, 슬라이스, 호출, 함수 값 |
| `-x` `+x` `!x` `~x` `(int)x` | 단항, 형변환. 호출 앞에 붙이면 호출 결과에 적용: `!d.ContainsKey w`, `(int)Math.Sqrt x`, `-F x` |
| `x -> T` | 클래스와 인터페이스로 바꿈 (실패하면 null) |
| `*` `/` `%` | |
| `+` `-` | 한쪽이 string이면 이어붙이기 |
| `<<` `>>` | |
| `<` `>` `<=` `>=` | |
| `==` `!=` | 문자열은 서수 비교, 클래스와 구조체는 [직접 정의한 `==`](#연산자-오버로드) |
| `&` `^` `\|` | 비트 (둘 다 bool이면 논리) |
| `&&` `\|\|` | |
| `??` | |
| `c ? a : b` | |
| `=` `+=` `-=` `*=` `/=` `%=` `&=` `\|=` `^=` `<<=` `>>=` `??=` | 대입 (문장) |

- `xs[^1]`은 끝에서 첫째 원소, `xs[1..^1]`은 처음과 끝을 뺀 슬라이스입니다. `[1, ...xs]`는 스프레드입니다 ([9장](#배열)).
- 클래스와 구조체에는 `+`, `==` 같은 연산자를 선언할 수 있습니다 ([6장](#연산자-오버로드)).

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

int Depth { Node? node =>
    if node == null { return 0 }    // 여기서 돌아가므로
    return node.Depth               // 아래에서 node는 Node
}
Console.WriteLine name!.Length      // null이 아닌 것을 알 때: null이면 실행 오류
```

- 물음표가 없는 타입에는 null을 넣을 수 없습니다 (`string`도).
- `x = null` 뒤에 `x = 5`가 오면 x는 `long?`입니다.
- `if x != null`, `x != null && ...`, `x == null ? ... : ...` 안에서는 `?`가 빠진 타입으로 봅니다. `while x != null { }`의 본문도 같습니다.
- `if x == null { return }`처럼 본문이 언제나 `return`, `throw`, `break`, `continue`로 끝나면 그 `if` 아래에서도 `?`가 빠진 타입입니다. `if x == null { return } else if y == null { return }`처럼 이어 써도 됩니다.
- null이면 값을 넣는 문장 뒤도 확인한 것입니다: `x ??= 값`, `if x == null { x = 값 }`, 끝까지 돈 `while x == null { ... }`(`break`가 없을 때).
- 좁힌 타입은 x에 다시 대입하는 문장까지입니다 (`x = x.Next`의 오른쪽까지는 좁힌 타입). 확인한 x에 null이 아닌 값을 넣으면 계속 좁힌 타입입니다. 블록 안의 람다가 x에 대입하면 좁히지 않고, 람다 안에서는 뒤에 다시 대입하는 변수를 좁히지 않습니다.
- 매개변수와 지역 변수, 전역 변수뿐 아니라 그 필드와 프로퍼티(`a.Next`, `this.Head`, `a.Next.Next`)도 좁힙니다: `if a.Next != null { a.Next.Value }`. `a`나 `a.Next`에 다시 대입하면 풀립니다. 확인한 뒤에 다른 함수나 같은 객체를 담은 다른 변수가 그 필드를 null로 바꿨다면, 읽는 자리에서 `null인 값을 썼습니다.` 오류입니다. 컬렉션의 원소(`xs[0]`)와 함수의 결과는 좁히지 않으니 변수에 담아서 확인합니다.
- 확인한 값을 처음 값으로 만든 변수(`cur = a.Next`)는 `T?`라서 나중에 null을 넣을 수 있고, 그때까지는 확인한 것으로 봅니다.
- 확인하지 않은 `T?`를 `T`에 넣을 때 오류인지 경고인지는 [형변환 옵션](#null일수-있는-값을-넣기)이 정합니다.
- `x!`는 null이 아니라고 적는 것입니다. 타입에서 `?`가 빠지고, 실행할 때 null이면 `null인 값을 썼습니다.` 오류입니다. `!`는 값에 붙여 씁니다 (`x != null`이나 `F !a`와 구분). `a.Next!.Value`, `xs![0]`, `(f! 3)`처럼 이어 쓸 수 있습니다.
- 조건 연산자의 한쪽이 null이면 결과는 다른쪽의 null 가능 타입입니다 (`c ? null : n`에서 n이 int면 `int?`, string이면 `string?`). 두 값이 서로 다른 클래스면 받는 자리의 타입(`Shape s = c ? Circle : Square`), 없으면 가장 가까운 부모 클래스나 함께 구현하는 인터페이스입니다. `a ?? b`와 값으로 쓰는 switch도 같습니다.
- null 가능 숫자의 연산은 C#처럼 하나라도 null이면 null, 비교는 false입니다.

## 6. 함수

```
auto Add { x, y => return x + y }        // 매개변수와 반환 타입은 호출마다 정해짐
long Mul { int x, long y =>              // 타입을 적은 매개변수
    return x * y
}
void PrintError { message, int line =>   // 섞어 써도 됨
    Console.WriteLine message + " (line " + line + ")"
}
void Hello {                             // 매개변수 없음
    Console.WriteLine "hi"
}

PrintError "파일을 찾을 수 없음" 12        // 호출: 인자는 공백으로 나눔
Hello                                    // 인자 없는 호출은 이름만
```

- 함수 선언은 `반환타입 이름 { 매개변수 => 본문 }`입니다. 매개변수는 람다처럼 중괄호 안에 적고, 매개변수가 없으면 `=>`도 뺍니다.
- 본문이 식 하나면 `return` 없이 그 값을 반환합니다: `auto Twice { x => x * 2 }`, `int Five { => 5 }`(매개변수 없이 `=>`만 써도 됨). 함수, 람다, 메서드, 연산자 오버로드, 프로퍼티의 get/set에 모두 씁니다. 반환 타입이 `void`이거나 값이 없는 호출(`{ msg => Console.WriteLine msg }`)이면 그냥 문장입니다.
- 예전 문법 `auto Add, x, y { ... }`는 컴파일 오류이고, 오류 메시지가 새 문법을 알려 줍니다.
- 함수는 파일 최상위나 네임스페이스에 선언하고, 선언 위치와 관계없이 부를 수 있습니다 (호이스팅).
- `auto` 함수는 인자 타입마다 따로 검사합니다 (C#의 제네릭 메서드처럼). 본문이 그 타입으로 성립하지 않으면 그 호출이 컴파일 오류입니다. 재귀 함수는 타입을 적는 것이 좋습니다.
- 타입 매개변수를 적은 제네릭 함수 `T Max<INumber T> { T a, T b => ... }`는 [12장](#12-제네릭)을 보세요.
- 타입을 모두 적은 함수는 부르지 않아도 검사합니다. 부르는 곳이 없는 `auto` 함수와 제네릭 함수는 타입을 모르므로 나머지는 검사하지 않고, 없는 이름을 쓴 것만 경고합니다.
- 맨 앞의 이름이 인자를 받는 함수면 그 뒤는 모두 인자입니다. 인자 하나는 연산자를 포함한 식입니다: `F x - 1`은 `F(x - 1)`, 인자가 둘이면 `F x (y - 1)`. 다른 호출의 결과를 인자로 넘기려면 `F (G 1) 2`처럼 괄호로 감쌉니다.
- 음수 인자는 `-`를 값에 붙여 씁니다: `F -5`는 `F(-5)`, `F x -1`은 `F(x, -1)`입니다. 뺄셈은 `F x - 1`이나 `F x-1`처럼 `-`의 양쪽을 같게 씁니다. 앞이 변수, 필드, 인자 없는 함수처럼 인자를 받지 않는 값이면 `n -1`도 뺄셈입니다.
- 호출 결과에 연산하려면 `(F x) + 1`처럼 괄호로 감쌉니다. 조건도 같습니다: `(Even n) && n > 2`, `(Even n) ? a : b`.
- 빈 컬렉션 인자는 `Count [] 5`처럼 띄어 씁니다. (`Count`가 타입 이름이면 `Count []`는 배열 타입)

### 기본값 매개변수

```
int Area { int w 1, int h 2 => w * h }
void Greet { string name "손님", bool loud false => Console.WriteLine name + (loud ? "!" : "") }

Area            // 2
Area 5          // 10
Area 5 3        // 15
Greet "지윤" true
```

- 매개변수 이름 바로 뒤에 상수를 쓰면 기본값입니다 (`=`는 쓰지 않음). 호출에서 뒤쪽 인자를 빼면 그 자리에 기본값을 적은 것과 같습니다. 기본값이 있는 매개변수 뒤에는 기본값이 없는 매개변수를 둘 수 없습니다.
- 기본값은 컴파일할 때 정해지는 값입니다: 숫자, 문자열, `null`, `-1`, `const`와 `enum`의 값, 괄호로 감싼 상수 계산, `[1, 2]` 같은 컬렉션(부를 때마다 새 것). 선언한 곳의 이름과 `using`으로 읽습니다.
- 함수, 메서드, 생성자, 인터페이스의 메서드, 제네릭 함수에 쓸 수 있습니다. 람다, 연산자 오버로드, 프로퍼티에는 쓸 수 없습니다. 인터페이스로 부르면 인터페이스에 적은 기본값을 씁니다.
- 함수 값(`:Area`)과 호스트의 델리게이트는 매개변수를 모두 받습니다.
- 호스트 함수는 C#의 기본값(`int count = 1`)을 그대로 씁니다.

### 함수 선언과 람다 대입

```
Console.WriteLine (Twice 21)             // 42: 함수 선언은 호이스팅됨
auto Twice { x => return x * 2 }

Console.WriteLine (sq 3)                 // 컴파일 오류: sq는 아직 대입되지 않음
sq = { int x => x * x }
```

- `auto Twice { ... }`는 함수 선언이고, `auto Twice = { ... }`는 람다를 변수에 대입하는 문장입니다 (JavaScript의 `function`과 `const f = () => ...`의 차이와 같음).
- 함수 선언은 호이스팅됩니다. 파일 어디에 있든 처음부터 부를 수 있습니다.
- 람다 대입은 그 문장이 실행된 뒤부터 씁니다. 대입하기 전에 쓰면 [컴파일 오류](#값을-넣기-전에-읽기)이고, 함수 선언으로 바꾸라고 알려 줍니다. 함수 안에서 아직 대입되지 않은 전역 변수를 부르면 실행 오류입니다.
- 람다를 담은 변수는 다시 대입할 수 있지만, 함수 선언은 다시 대입할 수 없습니다.

### 멤버 호출

```
s = "  Hello  "
Console.WriteLine s.Trim                   // String.Trim s
Console.WriteLine s.Trim.ToUpper           // 이어 쓰기
t = s.Replace "l" "L"                      // String.Replace s "l" "L"
List<long> xs = [3, 1, 2]
xs.Add 4                                   // List.Add xs 4
xs.Sort
n = xs.Count { x => x > 1 }                // 인자가 있으면 함수 List.Count
parts = "a,b".Split ","                    // 상수에도 씀
Console.WriteLine (s.Substring 1 2)        // 인자로 넘길 때는 괄호
```

- `x.F a b`는 값 `x`의 타입에 묶인 네임스페이스의 함수 `F x a b`입니다. 문자열은 `Jyuno.String`, 문자는 `Jyuno.Char`, 리스트는 `Jyuno.List`, 배열은 `Jyuno.Array`, 스레드는 `Jyuno.Threading`입니다. `using`이 없어도 됩니다.
- 첫 매개변수로 그 값을 받는 함수만 멤버로 부를 수 있습니다 (`s.FromChars`는 안 됨).
- 인자 없이 쓰면 값의 멤버(`s.Length`, `list.Count`)가 먼저이고, 없으면 함수입니다. 인자가 있으면 함수입니다.
- 호스트는 자기 클래스의 속성과 메서드에 `[JyunoMember]`를 붙여서 스크립트에 보이게 하고(`player.Hp -= 3`, `player.Heal 10`), 정적 클래스에 `[JyunoExtends(typeof(Player))]`를 붙여서 멤버 호출을 더할 수 있습니다. 붙이지 않은 멤버는 스크립트에서 쓸 수 없습니다. 같은 이름이 여러 네임스페이스에 있으면 오버로드로 합쳐집니다.
- `s?.Trim`처럼 `?.`로는 부를 수 없습니다. null을 먼저 확인하세요.

### 함수 값과 람다

| 쓴 모양 | 뜻 |
|---|---|
| `Add 1 2` | 호출 |
| `Console.ReadLine` | 인자 없는 호출 (`string?`, 입력이 끝났으면 null) |
| `:Add`, `:Jyuno.Console.ReadLine` | 함수 값 |
| `rdln` (함수가 담긴 변수) | 호출 |
| `:rdln` | 변수에 담긴 함수 값 그대로 |
| `:p.Move`, `:Move` (메서드 안) | 값 `p`(`this`)의 메서드를 붙잡은 함수 값 |
| `{ x => x * 2 }` | 람다 |

```
f = :Add
Console.WriteLine (f 3 4)

bool ByLength { string a, string b => return a.Length < b.Length }
Array.Sort words :ByLength
Array.Sort words { a, b => a.Length < b.Length }

total = 0
List.ForEach prices { p =>
    total += p                    // 바깥 변수를 붙잡음 (값 복사가 아님)
}
greet = { Console.WriteLine "hi" }
greet
```

- 람다 본문이 식 하나면 그 값을 반환하고(함수와 같음), 여러 문장이면 `return`을 씁니다.
- 매개변수 타입은 넘기는 자리가 정해 줍니다. `{ int a, int b => a + b }`처럼 적을 수도 있습니다.
- 제어문 머리의 `{`는 항상 본문입니다. 조건 안의 람다는 괄호로 감쌉니다: `if (List.Any xs { x => x > 3 }) { ... }`.
- 함수 값은 .NET의 `Func<...>`/`Action<...>`이라서 호스트(C#)에 그대로 넘길 수 있습니다.
- 함수가 담긴 변수를 타입이 정해지기 전에 이름만 써서 읽으면 오류입니다. 값은 `:이름`으로 꺼냅니다.
- 메서드도 함수 값이 됩니다: `:p.Move`는 **만든 순간의** `p`를 붙잡습니다. 나중에 `p`에 다른 객체를 넣어도 그대로이고, 구조체면 그때의 복사본을 붙잡습니다 (C#의 델리게이트처럼, 함수 값을 부르면 그 복사본이 바뀌고 원래 변수는 바뀌지 않음). 클래스와 인터페이스의 메서드는 가상 함수로 부릅니다. 메서드 안에서는 `:Move`가 `:this.Move`입니다.
  ```
  class Counter { int N = 0
      void Add { int k => N += k } }
  c = Counter
  add = :c.Add                    // Func<int, void>
  List.ForEach [1, 2, 3] :add
  Console.WriteLine c.N           // 6
  ```
  매개변수 타입을 적지 않은 메서드는 넘기는 자리의 타입(`Func<int, int> f = :a.Twice`)으로 정합니다. 프로퍼티는 함수 값이 되지 않습니다 (람다 `{ => p.Name }`).

### constexpr과 const

```
constexpr string Concat { string a, string b =>
    return a + b
}
name = Concat "Park" "JinYoung"          // 컴파일할 때 "ParkJinYoung"
line = Concat Console.ReadLine! "!"       // 인자가 상수가 아니면 실행할 때 보통 호출
const string Full = Concat "Park" "JinYoung"
```

- `constexpr` 함수를 상수 인자로 부르면 항상 컴파일할 때 계산합니다. 계산하다 오류가 나거나 너무 오래 걸리면 컴파일 오류입니다.
- 본문에는 매개변수, 지역 변수, 연산자, 제어문, 다른 constexpr 함수, 순수 라이브러리 함수만 쓸 수 있습니다 (Console, Random, 전역 변수, 람다, import, ttl은 안 됨).
- 반환 타입은 숫자, char, bool, string(과 그 `?`)만 됩니다.
- `Jyuno.Add`, `Jyuno.Sub`는 constexpr 함수라서 `:Add`처럼 함수 값으로 넘길 수 있고, 상수 인자면 미리 계산됩니다.
- 순수 라이브러리 함수(`Math.Abs 3` 등)와 상수끼리의 연산도 미리 계산합니다. 이건 요청하지 않은 최적화라서 오류가 나면 실행할 때로 미룹니다. [AOT에서는 컴파일 오류](#aot의-상수-계산)입니다.

**constexpr 매개변수**

```
auto addconst { constexpr int x, constexpr y => x + y }
void Log { constexpr string tag, msg => Console.WriteLine "[" + tag + "] " + msg }

addconst 1 2                             // 3
addconst Num.Four fibo[5]                // 상수, const, constexpr, enum의 멤버, 상수로 계산한 식
Log "입력" Console.ReadLine               // 상수와 실행할 때의 값을 섞어 받음
addconst n 1                             // n이 변수면 컴파일 오류
```

- 매개변수 앞에 `constexpr`을 적으면 그 인자는 컴파일할 때 정해지는 값이어야 합니다. 함수가 `constexpr`이 되는 것은 아니라서 실행할 때 부르고, Console과 전역 변수도 쓸 수 있습니다.
- 본문에서 그 매개변수는 상수입니다. 대입할 수 없고, 다른 `constexpr` 매개변수, `switch`의 케이스, `constexpr` 컬렉션의 인덱스에 쓸 수 있습니다.
- 함수는 상수의 값마다 따로 만들고 (C++의 템플릿 인자처럼) 상수는 실행할 때 넘기지 않습니다. 재귀 호출마다 상수가 바뀌면 끝나지 않으므로 컴파일 오류입니다.
- 타입은 숫자, char, bool, string(과 그 `?`), 그 컬렉션입니다. `constexpr` 컬렉션을 넘기면 복사하지 않습니다.
- 함수, 제네릭 함수, 클래스와 구조체의 메서드에 씁니다. 람다, 연산자, 생성자, 인터페이스의 메서드에는 쓸 수 없고, 이런 함수는 함수 값(`:addconst`)이 되지 않습니다. 이런 메서드는 가상 함수가 아니라서 자식이 다시 정의할 수 없습니다.

### AOT의 상수 계산

AOT(Native C#)는 상수 계산이 모두 올바를 때만 빌드를 허용합니다. 언제나 오류가 나는 상수 계산이 하나라도 있으면 C# 코드를 만들지 않고 컴파일 오류를 냅니다. AOT의 목적은 최적의 성능이라서, 틀린 것이 이미 정해진 계산을 실행할 때까지 미루는 코드를 만들지 않습니다.

```
n = 10
a = 5 / 0                      // AOT: 컴파일 오류, 다른 방식: 이 줄을 실행할 때 오류
b = n / 0                      // 상수 0으로 나누기도 같음
c = Convert.ToInt32 "abc"      // 순수 라이브러리 함수에 상수를 넘긴 것도 같음
d = 5.0 / 0                    // 실수는 Infinity이므로 올바른 계산
```

- 상수 계산은 상수끼리의 연산과 형변환, 상수 인자로 부른 순수 라이브러리 함수, 상수 문자열의 상수 인덱스(`"abc"[5]`)입니다. 정수, `decimal`, `bigint`를 상수 0으로 나누는 것은 왼쪽이 변수여도 오류입니다. (`null` 가능 타입은 왼쪽이 `null`이면 결과가 `null`이므로 실행할 때 정해집니다)
- 실행되지 않는 줄이나 `try` 안에 있어도 컴파일 오류입니다. 다만 상수 조건으로 버려지는 쪽(`if false { }`, `true ? 1 : 5 / 0`)과 한 번도 쓰지 않은 제네릭 함수, `auto` 함수는 계산하지 않습니다.
- 정수가 넘치는 상수 계산(`2147483647 + 1`)은 어느 방식에서나 컴파일 오류입니다. `unchecked { }` 안이면 순환한 값으로 정해지므로 올바른 계산입니다.
- 계산이 너무 오래 걸리거나 크기 한도에 걸린 것, 호스트 함수가 낸 오류는 다른 방식처럼 실행할 때로 미룹니다.
- 변수의 값이 0인 것처럼 실행해야 아는 오류는 다른 방식과 같은 실행 오류입니다.

### 연산자 오버로드

```
struct Vec2 { double x, double y =>
    X = x
    Y = y
    Vec2 operator* { Vec2 a, double k => return Vec2 (a.X * k) (a.Y * k) }   // 타입 본문 안에도 됨
}
Vec2 operator+ { Vec2 a, Vec2 b => Vec2 (a.X + b.X) (a.Y + b.Y) }              // 식 하나면 return 생략
Vec2 operator- { Vec2 a => Vec2 (-a.X) (-a.Y) }                              // 단항
bool operator== { Vec2 a, Vec2 b => a.X == b.X && a.Y == b.Y }

p = (Vec2 1 2) + (Vec2 3 4)              // Vec2 { X = 4, Y = 6 }
q = p * 2                                // Vec2 { X = 8, Y = 12 }
p += Vec2 1 1                            // 복합 대입도 됨
same = p != q                            // !=가 없으면 !(==)
```

- `반환타입 operator기호 { 매개변수 => 본문 }`으로 선언합니다. 파일 최상위, 네임스페이스, 클래스와 구조체의 본문 어디에 써도 전역 연산자입니다. 타입 본문에 쓴 연산자는 그 타입의 `private` 멤버를 쓸 수 있습니다.
- 이항 연산자 `+ - * / % & | ^ << >> == != < > <= >=`는 매개변수 2개, 단항 연산자 `- + ~ !`는 1개입니다 (`-`와 `+`는 매개변수 수로 구분).
- 매개변수에는 타입을 적어야 하고, 적어도 하나는 스크립트의 클래스, 구조체, 인터페이스여야 합니다 (`long + long`은 다시 정의할 수 없음). 같은 연산자와 매개변수 타입은 한 번만 선언합니다.
- 고르는 규칙은 함수의 오버로드와 같습니다. 자식 클래스는 부모의 연산자를 씁니다. 맞는 것이 둘 이상이면 컴파일 오류입니다.
- `==`를 선언하지 않은 클래스의 `==`는 같은 객체인지, 구조체는 필드 비교입니다. `x == null`은 연산자를 부르지 않습니다.
- 선언한 `==`와 `<`는 라이브러리도 씁니다: `Contains`, `IndexOf`, `Remove`, `Distinct`, `Dictionary`의 키, `HashSet`의 원소, 구조체와 튜플 안의 비교는 `==`, `Sort`, `Max`, `BinarySearch`처럼 순서가 필요한 함수는 `<`입니다. `<`가 없는 타입을 정렬하면 실행 오류입니다.
- `==`를 선언한 타입을 `Dictionary`의 키나 `HashSet`의 원소로 쓰려면 `int GetHashCode { => ... }` 메서드도 선언해야 합니다 (없으면 컴파일 오류). `==`로 같은 값은 같은 해시를 돌려줘야 합니다.
  ```
  class Item { long id, string name =>
      Id = id ; Name = name
      int GetHashCode { => (int)(Id % 1000) }
      string ToString { => $"#{Id} {Name}" }
  }
  bool operator== { Item a, Item b => a.Id == b.Id }
  bool operator< { Item a, Item b => a.Id < b.Id }
  items = [Item 2 "검", Item 1 "활"]
  items.Sort
  Console.WriteLine items                          // [#1 활, #2 검]
  Console.WriteLine (items.Contains (Item 2 ""))   // true
  ```
- 연산자는 함수 값(`:+`)으로 쓸 수 없습니다. `&&`, `||`, `??`, 대입, `->`는 다시 정의할 수 없습니다.
- 제네릭 타입 안에도 선언합니다. 매개변수 하나는 그 타입 자신(`Vec<T>`)이어야 하고, 닫은 타입마다 따로 등록합니다 ([제네릭 연산자](#12-제네릭)).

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
    Console.WriteLine e.Message            // e.Value는 throw로 던진 값, e.Message는 그 값을 보이는 글, e.Code는 오류의 종류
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
- 프로그램이 정한 한도(호출 깊이, 메모리, 실행 시간 등), 취소, ttl의 시간과 호스트 함수가 던진 예외는 스크립트의 `catch`로 잡을 수 없습니다. 취소와 ttl 확인은 `finally` 안에서도 계속됩니다.
- 호출 깊이, 스택, 메모리의 한도를 넘은 오류로 나갈 때는 `finally`를 돌리지 않습니다. (`finally`가 함수를 부르거나 값을 만들면 다시 한도를 넘기 때문입니다) 다른 오류와 한도, 취소, `ttl`, 스레드의 중지에서는 돕니다.
- `goto`는 없습니다.

### 오류의 종류

`e.Code`는 오류의 종류를 나타내는 문자열입니다. 메시지의 문장은 버전마다 바뀔 수 있으므로, 오류를 구분할 때는 `e.Code`를 씁니다. 코드의 이름은 바뀌지 않고, 나중 버전에서 새 코드가 더해질 수 있습니다.

```
try {
    n = Convert.ToInt32 text
} catch e {
    if e.Code != "InvalidFormat" { throw }
    n = 0
}
```

| `e.Code` | |
|---|---|
| `Thrown` | `throw`로 던진 값 |
| `DivideByZero`, `Overflow` | 0으로 나눔, 범위를 넘음 |
| `IndexOutOfRange`, `NotFound`, `DuplicateKey`, `EmptyCollection` | 인덱스, 없는 키나 원소, 이미 있는 키, 빈 컬렉션에서 꺼냄 |
| `NullValue`, `InvalidCast`, `InvalidFormat` | null인 값, 형변환, 숫자·날짜·Json의 형식 |
| `InvalidArgument`, `InvalidOperation` | 넣을 수 없는 인자, 지금 할 수 없는 일 |
| `Runtime` | 그 밖의 실행 오류 |

### switch

```
Console.Write (switch x [                  // 값으로 쓰는 switch
    1 => "one"
    2 => "two"
    "more"                                 // 상수가 없는 마지막 케이스: 기본값
])

switch x [                                 // 문장으로 쓰는 switch
    1 => continue                          // 다음 케이스의 본문으로
    2 {
        Console.WriteLine "one or two"
    }
    Num.Four => Log "four" x
    { Console.WriteLine "etc" }            // 기본 케이스
]
```

- `switch 값 [ 케이스들 ]`입니다. 케이스는 `상수 => 식` 또는 `상수 { 본문 }`이고, 줄바꿈이나 쉼표로 나눕니다. 값은 한 번만 계산하고, `==`로 같은 첫 케이스 하나만 실행합니다.
- 케이스의 상수는 컴파일할 때 정해져야 합니다 (상수, `const`, `constexpr`, `enum`의 멤버, `constexpr` 매개변수, `null`, 상수로 계산한 식). 변수를 쓰거나 같은 상수가 두 번 있으면 컴파일 오류입니다.
- 상수가 없는 케이스는 기본 케이스이고 마지막에 하나만 씁니다. 문장으로 쓰는 switch는 기본 케이스가 없어도 되고, 맞는 케이스가 없으면 아무것도 하지 않습니다.
- `상수 => continue`는 다음 케이스로 이어집니다. 여러 상수가 같은 본문을 쓸 때 적습니다.
- `{ 본문 }` 안의 `break`와 `continue`는 switch를 감싼 반복문의 것입니다. 케이스는 저절로 끝나므로 `상수 => break`는 없고(컴파일 오류), 아무것도 하지 않는 케이스는 `상수 { }`입니다.
- 값으로 쓰는 switch는 기본 케이스가 있어야 하고, 케이스마다 식 하나입니다. 케이스의 타입은 조건 연산자(`? :`)처럼 하나로 맞춥니다. `=> throw "..."`는 값 대신 쓸 수 있습니다.
- 함수나 람다의 본문이 switch 하나면 그 값을 반환합니다: `string Name { int x => switch x [ 1 => "one", "?" ] }`. 케이스가 값이 없는 호출이면 그냥 문장입니다.
- `=>` 뒤의 `{ }`는 람다입니다. 여러 문장은 `=>` 없이 `상수 { 본문 }`으로 씁니다.

## 8. 네임스페이스, using, import

```
using Jyuno                                // 파일 맨 위에만
import "library.uno"                       // 그 줄에서 불러와 실행 (한 파일은 한번만)

namespace Game {
    int score = 0                          // 네임스페이스의 변수
    namespace Items {
        void Spawn { name => ... }
    }
    void Start {
        Items.Spawn "sword"                // 바깥 네임스페이스 기준의 이름
        score += 10                        // 안에서는 짧은 이름
    }
    void Log { msg =>
        ::Jyuno.Console.WriteLine msg      // ::는 전역부터 찾음
    }
}
Game.Items.Spawn "shield"
Game.score = 5                             // 밖에서는 전체 이름
```

- 이름을 찾는 순서: 지역 변수 → 지금 네임스페이스 → 바깥 네임스페이스 → 파일의 전역 이름(전역 변수, 함수, import한 이름) → 전역 네임스페이스 → `using`. 앞에서 찾으면 뒤는 보지 않습니다.
- 두 `using`에 같은 이름이 있으면 그 이름을 쓸 때 오류이고, 전체 이름으로 씁니다.
- 네임스페이스 안에 선언한 타입의 짧은 이름(`Point`)은 그 네임스페이스 안(안쪽 네임스페이스 포함)이나 `using`한 파일에서만 타입입니다. 그 밖의 `Point n`은 함수 `Point`의 호출이고, 타입은 `Geo.Point n`처럼 씁니다.
- 같은 이름의 네임스페이스는 합쳐집니다. `Jyuno` 네임스페이스에는 스크립트가 선언할 수 없습니다.
- 네임스페이스 안에는 함수, 타입, `enum`, 네임스페이스, 변수, `const`, `constexpr`만 둡니다.
- 네임스페이스의 변수(`int score = 0`, `auto name = "a"`, `level = 1`, 값 없는 `int hits`)는 전역 변수처럼 프로그램에 하나입니다. 그 네임스페이스 안(안쪽 네임스페이스 포함)에서는 짧은 이름, 밖에서는 `Game.score`로 읽고 대입합니다. 같은 이름의 네임스페이스가 합쳐지면 변수도 함께 씁니다.
- 네임스페이스 안의 `x = 값`은 바깥의 전역 변수에 대입하지 않고 그 네임스페이스의 변수를 만듭니다 (이미 있으면 대입). 네임스페이스 안에는 이런 선언과 대입만 둘수 있고, `+=`, 함수 호출, 제어문 같은 실행 문장은 둘수 없습니다.
- 값은 실행이 그 네임스페이스 블록에 왔을 때 위에서부터 넣습니다. 최상위에서 그 전에 읽으면 컴파일 오류이고, 먼저 불린 함수가 읽으면 타입의 기본값입니다. 값의 식은 함수 안처럼 그 네임스페이스 기준으로 이름을 찾습니다.
- 타입은 전역 변수처럼 파일 단위로 정합니다. 호스트에서는 `script.GetGlobal("Game.score")`처럼 점이 있는 이름으로 씁니다.
- `import`의 상대 경로는 import하는 파일의 폴더 기준입니다. 같은 파일을 여러번 import해도 처음 한번만 실행합니다. 순환 import는 오류입니다.
- 경로가 상수(또는 constexpr 호출)면 컴파일할 때 불러와서 그 파일의 함수와 전역 변수를 import 줄 뒤에서 씁니다. 불러온 파일은 그 파일 단위로 타입을 정합니다.
- 경로에 변수를 쓰면(`import path`) 실행이 그 줄에 왔을 때 불러와 실행합니다. 이때는 컴파일할 때 이름을 모르므로 그 파일의 이름은 쓸 수 없고, 실행만 됩니다.
- import는 프로그램이 허용해야 합니다 (기본값은 허용 안 함). README의 "import 허용 설정"을 보세요.
- AOT(Native C#)에서는 C/C++의 include처럼 만들 때 그 파일을 함께 넣으므로, 경로가 상수인 `import`를 파일 최상위에만 씁니다. 경로에 변수를 쓰거나 함수·블록 안에 쓰면 만들 때 오류입니다.

## 9. 라이브러리

이름은 .NET을 따릅니다. `using Jyuno`를 쓰면 앞의 `Jyuno.`를 생략합니다. 라이브러리 타입의 값은 멤버로 부를 수 있습니다 (`s.Trim`, `d.ContainsKey "a"`).

| 네임스페이스 | 함수 | 기본 포함 |
|---|---|---|
| `Jyuno` | `Add`, `Sub` | 항상 |
| `Jyuno.String` | `Trim`, `Split`, `Join`, `Repeat`, `Contains`, `StartsWith`, `EndsWith`, `IndexOf`, `Replace`, `Substring`, `ToUpper`, `ToLower`, `Reverse`, `Compare`, `PadLeft`, `PadRight`, `ToCharArray`, `IsNullOrWhiteSpace`, `Insert`, `Remove`, `EqualsIgnoreCase`, `Format` 등 | 항상 |
| `Jyuno.Char` | `IsDigit`, `IsLetter`, `IsWhiteSpace`, `ToUpper` 등 | 항상 |
| `Jyuno.Convert` | `ToInt32`, `ToInt64`, `ToDouble`, `ToDecimal`, `ToBoolean`, `ToString`, `TryToInt32`, `TryToInt64`, `TryToDouble`, `TryToBoolean` | 항상 |
| `Jyuno.List` | `New`, `Add`, `Insert`, `RemoveAt`, `Remove`, `Contains`, `IndexOf`, `Sort`, `Reverse`, `Copy`, `Concat`, `Except`, `ForEach`, `Any`, `All`, `Count`, `Where`, `Select`, `Aggregate`, `FindIndex`, `Find`, `First`, `Last`, `Sum`, `Max`, `Min`, `Average`, `ToArray`, `Slice`, `Take`, `Skip`, `Distinct`, `OrderBy`, `OrderByDescending`, `GroupBy`, `ToDictionary`, `ToHashSet`, `RemoveAll`, `Pop`, `Zip`, `BinarySearch`, `Shuffle` | 항상 |
| `Jyuno.Array` | F#의 `Array` 모듈 전체 (`Create`, `Init`, `Map`, `Filter`, `Fold`, `Scan`, `Zip`, `SortBy`, `GroupBy`, `Windowed` 등, [배열](#배열)), `Range`, `New`, `Sort`, `Reverse`, `IndexOf`, `ToList`, `Copy`, `Slice`, `Contains`, `BinarySearch` | 항상 |
| `Jyuno.Tuple` | `Create`, `Item1`, `Item2`, `Item3` | 항상 |
| `Jyuno.Dictionary`, `HashSet`, `Queue`, `Stack`, `PriorityQueue` | [컬렉션](#컬렉션) | 항상 |
| `Jyuno.BigInt` | `Pow`, `ModPow`, `Gcd`, `Sqrt`, `BitLength`, `Parse`, `TryParse`, `ToString` | 항상 |
| `Jyuno.Json` | `Parse`, `Stringify`, `Deserialize` ([Json](#json)) | 항상 |
| `Jyuno.DateTime`, `TimeSpan` | [날짜와 시간](#날짜와-시간) (`DateTime.Now`, `UtcNow`, `Today`는 `JyunoLibrary.Time`) | 항상 |
| `Jyuno.StringBuilder`, `Base64`, `Hash` | [문자열 서식과 유틸](#문자열-서식과-유틸) | 항상 |
| `Jyuno.Random` | `New` (시드를 정한 난수) | 항상 |
| `Jyuno.Console` | `Write`, `WriteLine`, `ReadLine` | `JyunoLibrary.Console` |
| `Jyuno.Math` | `Abs`, `Max`, `Min`, `Sign`, `Clamp`, `Sqrt`, `Cbrt`, `Pow`, `Hypot`, 삼각함수, `Sinh`, `Cosh`, `Tanh`, `Log`, `Log2`, `Log10`, `Exp`, `Floor`, `Ceiling`, `Round`, `Truncate`, `IsNaN`, `IsInfinity`, `IsFinite`, `Lerp`, `Gcd`, `Lcm`, `PI`, `E`, `Tau` | `JyunoLibrary.Math` |
| `Jyuno.Random` | `Next`, `NextDouble`, `Secure`, `Guid.New`, `xs.Shuffle`, `arr.RandomChoice`, `RandomChoices`, `RandomSample`, `RandomShuffle`, `RandomShuffleInPlace` (실행마다 다른 것) | `JyunoLibrary.Random` |
| `Jyuno` | `Wait` (밀리초), `DateTime.Now`, `Stopwatch` | `JyunoLibrary.Time` |
| `Jyuno` | `Thread` | `JyunoLibrary.Thread` |
| `Jyuno.Threading` | `Run`, `Pause`, `Resume`, `Stop`, `Join`, `State`, `IsAlive` | `JyunoLibrary.Thread` |

- `Console.ReadLine`은 `string?`입니다. 입력이 끝났으면 null이고 빈 줄은 `""`입니다: `line = Console.ReadLine` 다음에 `if line == null { break }`.
- 길이는 `s.Length`, `array.Length`, `list.Count`로 읽습니다.
- `Wait 500`은 0.5초 동안 기다립니다. 실행이 취소되거나 바깥 `ttl`의 시간이 되면 끝까지 기다리지 않고 바로 깨어납니다. 음수는 오류입니다. 스레드의 `yield` 안에서는 중지 요청에도 바로 깹니다.
- `Array.Sort`와 `List.Sort`는 안정 정렬이고, 문자열은 서수 비교입니다. 비교 함수 `{ a, b => a < b }`를 넘길 수 있습니다.

### 배열

```
using Jyuno
arr = int[10]                      // 길이 10, 모두 0
n = 5
buf = int[] n                      // 길이 n인 배열 (int[]를 n으로 부르는 모양)
xs = [1, 2, 3, 4]                  // 컬렉션 식: long[]
cs = char[26, 'b', 'c']            // 타입을 적은 컬렉션 식: 26은 char로 바뀜
string[] names = ["b", "a"]
List<long> list = [3, 1, 2]        // 받는 자리가 List면 리스트

dp = long[xs.Length + 1]
for i in Array.Range xs.Length {
    dp[i + 1] = dp[i] + xs[i]      // 인덱스 읽기와 쓰기
}
Console.WriteLine dp               // [0, 1, 3, 6, 10]
Console.WriteLine xs[^1]           // 4: 끝에서 첫째
Console.WriteLine xs[1..^1]        // [2, 3]
Console.WriteLine [0, ...xs, 5]    // [0, 1, 2, 3, 4, 5]

sq = xs.Map { x => x * x }         // [1, 4, 9, 16]
total = xs.Fold 0 { acc, x => acc + x }
evens = xs.Filter { x => x % 2 == 0 }
big = xs.TryFind { x => x > 10 }   // 없으면 null
pairs = Array.Zip xs sq            // [(1, 1), (2, 4), (3, 9), (4, 16)]
```

**만들기**
- `T[n]`은 길이 n인 배열이고 `T[] n`도 같습니다 (`int[]` 타입을 n으로 부르는 모양). 원소는 처음 값이라서 `string[n]`은 `""`, 구조체 배열은 필드가 모두 처음 값인 구조체로 채웁니다. 음수 길이는 실행 오류입니다.
- `[a, b, c]`는 컬렉션 식입니다. 받는 자리의 타입이 정해 주고(C#의 target typing), `List<T>`, `HashSet<T>` 같은 컬렉션에 넣으면 그 컬렉션이 됩니다. 정해 주는 곳이 없으면 배열입니다.
- `T[a, b, c]`는 원소 타입을 적은 컬렉션 식이고, 원소는 `T`로 암묵적으로 바뀝니다 (정수 상수는 `char`도 됨). 대괄호 안이 하나뿐이면(`int[3]`) 길이로 봅니다. 원소 하나짜리 배열은 `int[] x = [3]`처럼 씁니다.
- 2차원은 배열의 배열입니다: `grid = int[][] 3`은 빈 배열 3개, `grid[0] = int[4]`.
- 예전에는 타입을 적지 않은 `[1, 2]`가 리스트였습니다. 이제는 배열이므로 리스트 함수(`Add`, `Count` 등)를 쓰면 `List<long> xs = [1, 2]`처럼 타입을 적으라는 오류가 납니다.

**인덱스, 슬라이스, 스프레드**
- `xs[i]`로 읽고 `xs[i] = v`, `xs[i] += v`로 씁니다. 범위를 벗어나면 실행 오류입니다.
- `^k`는 끝에서 k번째입니다 (`xs[^1]`은 마지막). 배열, 리스트, 문자열에 씁니다.
- `xs[a..b]`는 a부터 b 앞까지의 새 배열(리스트면 리스트, 문자열이면 문자열)입니다. `xs[..2]`, `xs[2..]`, `xs[..]`, `xs[1..^1]`처럼 양쪽을 뺄 수 있습니다. 범위가 거꾸로이거나 벗어나면 실행 오류입니다. 슬라이스에는 대입할 수 없습니다.
- `[1, ...xs, 2]`는 배열, 리스트, 문자열(문자들)을 펼쳐 넣습니다. 결과는 받는 자리의 타입(없으면 배열)입니다.
- 구조체 배열의 원소 필드는 직접 바꿀 수 없습니다 (`ps[0].X = 1`은 오류). 꺼내서 바꾼 뒤 다시 넣습니다.

**Array 모듈** (F#의 `Array` 모듈을 파스칼 표기로)
- 배열이 첫 인자라서 멤버로 부를 수 있습니다: `Array.Map xs f`와 `xs.Map f`가 같습니다. F#과 인자 순서가 다릅니다 (F#은 `Array.map f xs`).
- 만들기: `Create n v`, `Replicate n v`, `ZeroCreate n`, `Init n f`, `Empty`, `Singleton v`, `OfList list`, `Unfold state f`(f가 null을 돌려주면 끝). `ZeroCreate`와 `Array.New`는 .NET의 기본값으로 채우므로 문자열과 구조체 배열은 null이 듭니다. 이때는 `T[n]`이나 `Create`, `Init`을 씁니다.
- 원소: `Length`, `IsEmpty`, `Get`, `Item`, `Set`, `Head`, `Last`, `ExactlyOne`, `TryItem`, `TryHead`, `TryLast`, `TryExactlyOne`.
- 자르고 붙이기: `Tail`, `Append`, `Concat`, `Sub`, `Blit`, `Fill`, `Rev`, `Take`, `Skip`, `Truncate`, `TakeWhile`, `SkipWhile`, `SplitAt`, `ChunkBySize`, `SplitInto`, `Windowed`, `InsertAt`, `InsertManyAt`, `RemoveAt`, `RemoveManyAt`, `UpdateAt`.
- 바꾸기와 돌기: `Map`, `Mapi`, `Map2`, `Mapi2`, `Map3`, `Collect`, `Indexed`, `Permute`, `MapFold`, `MapFoldBack`, `Iter`, `Iteri`, `Iter2`, `Iteri2`.
- 고르기: `Filter`(=`Where`), `Choose`, `Partition`, `Distinct`, `DistinctBy`, `Except`.
- 찾기: `Exists`, `Exists2`, `ForAll`, `ForAll2`, `Find`, `FindBack`, `FindIndex`, `FindIndexBack`, `TryFind`, `TryFindBack`, `TryFindIndex`, `TryFindIndexBack`, `Pick`, `TryPick`.
- 모으기: `Fold`, `FoldBack`, `Fold2`, `FoldBack2`, `Reduce`, `ReduceBack`, `Scan`, `ScanBack`, `Sum`, `SumBy`, `Average`, `AverageBy`, `Max`, `Min`, `MaxBy`, `MinBy`, `CountBy`, `GroupBy`, `CompareWith`.
- 묶기: `Zip`, `Zip3`, `Unzip`, `Unzip3`, `Pairwise`, `AllPairs`, `Transpose`.
- 정렬: `SortBy`, `SortByDescending`, `SortDescending`, `SortWith`(새 배열), `SortInPlace`, `SortInPlaceBy`, `SortInPlaceWith`(그 배열을 바꿈). 모두 안정 정렬입니다. `Array.Sort`는 예전처럼 그 배열을 바꿉니다.
- 난수: `RandomChoice`, `RandomChoices n`, `RandomSample n`, `RandomShuffle`, `RandomShuffleInPlace`는 `JyunoLibrary.Random`에 있습니다. 결과를 정하려면 `RandomChoiceWith rng`(`Random.New 시드`), `RandomChoiceBy f`(0 이상 1 미만을 돌려주는 함수)처럼 `With`, `By`를 붙인 것을 씁니다. 이들은 항상 있습니다.
- F#의 option은 null 가능 타입입니다: `TryFind`는 `T?`, `Choose`와 `TryPick`, `Unfold`의 함수는 `U?`를 돌려줍니다 (`{ x => x > 1 ? x * 10 : null }`).
- 튜플은 `Tuple<A, B>`(`(1, a)`로 출력)이고 `t.Item1`, `t.Item2`로 읽습니다. `Zip`, `Indexed`, `Partition`, `SplitAt`, `CountBy`, `GroupBy`(넣은 순서), `Pairwise`, `MapFold`가 튜플을 돌려줍니다.
- 빈 배열의 `Head`, `Reduce`, `Max`, 찾지 못한 `Find`, 길이가 다른 `Map2`처럼 F#이 예외를 던지는 곳은 실행 오류입니다 (`빈 배열입니다.` 등).
- 문자열 길이와 원소 개수에는 상한이 있습니다 (`Runtime.MaxStringLength`, `MaxCollectionCount`, 기본 2^26). 값을 글로 바꾸거나(`Console.WriteLine x`, `"a" + x`, `e.Message`) 문자열을 이을 때도 셉니다. 넘으면 스크립트가 잡을 수 없는 오류입니다.
- 호스트가 메모리 한도(`Runtime.MemoryLimit`)를 켜면, 실행 한 번이 만든 문자열, 배열, 컬렉션, 객체의 어림 크기 합계가 한도를 넘을 때 잡을 수 없는 오류(`메모리 한도를 넘었습니다.`)로 멈춥니다. 쓰고 버린 값도 합계에 들어가므로, 반복 안에서 큰 문자열을 계속 새로 만드는 코드는 `StringBuilder`나 리스트에 모으는 편이 낫습니다.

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
- 키는 값으로 비교합니다 (문자열은 내용, 구조체는 필드, `==`를 선언한 타입은 [그 `==`와 `GetHashCode`](#연산자-오버로드), 그 밖의 클래스는 같은 객체인지). 키가 null이면 오류입니다. 구조체의 실수 필드는 `==`로 비교하므로 NaN이 든 구조체 키는 자신과도 다릅니다 (.NET과 같음).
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
| `==` (선언하지 않았을 때) | 같은 객체인지 | 필드를 모두 비교 | 같은 객체인지 |
| 상속 | 클래스 하나 (`base =`) | 구조체 하나 (`base =`) | 인터페이스 여러개 (`this IA IB`) |
| 메서드 다시 정의 | 됨 (모든 메서드가 가상 함수) | 안 됨 | 선언만 (본문 없음) |
| 바꾸기 | 업캐스팅은 암묵적, 다운캐스팅은 `x -> T` | 업캐스팅만 (부모 필드만 복사) | 업캐스팅은 암묵적, `x -> T` |
| 인터페이스 구현 | `this IA IB` | `this IA IB` | |

**선언과 생성자**
- 클래스, 구조체, 인터페이스는 파일 최상위나 네임스페이스에 선언하고, 선언 위치와 관계없이 씁니다. `import`한 파일의 타입도 씁니다.
- 본문은 생성자입니다. 생성자의 매개변수는 여는 줄에 `{ x, int y =>`처럼 씁니다 (람다와 같음). 타입을 적지 않은 매개변수는 `auto` 함수처럼 인자 타입으로 정해집니다.
- 본문(생성자)에서 선언하거나 처음 대입한 이름이 필드입니다. 타입을 적지 않은 필드는 변수처럼 처음 정해지는 타입이 됩니다. 매개변수 이름은 필드가 될 수 없습니다.
- 본문의 함수 선언은 메서드입니다. 메서드와 생성자 안에서는 필드와 메서드를 이름으로 쓰고, `this`는 그 객체입니다 (`this.Count`, `return this`).
- 만들기는 생성자 호출 `Animal "woof"`, 인자가 없으면 이름만 씁니다. `Point p`처럼 값 없이 선언하면 구조체는 필드가 모두 처음 값인 구조체 (생성자는 부르지 않음), 클래스는 null입니다.
- 객체를 출력하면 `Cat { Sound = meow, Lives = 9 }`처럼 타입 이름과 필드를 보입니다. `string ToString { => ... }` 메서드를 선언하면 출력, 이어붙이기, 문자열 보간, `String.Join`, 호스트의 `ToString()`이 그 글자를 씁니다. 반환 타입 `string`을 적은 매개변수 없는 public 메서드만 해당하고, 자식도 이어받습니다.
- 값 없는 선언 `Point p`와 매개변수 없는 함수 `Point Make { }`는 이 파일이 선언했거나 `import "파일"`한 타입만 됩니다 (아니면 `Point p`는 인자 하나인 호출). 경로를 문자열 상수로 바로 적은 `import`만 셉니다. 함수의 본문이 `{ int k => Tok k }`처럼 `타입 이름`뿐이면 선언이 아니라 생성자 호출입니다.
  점으로 이은 이름은 `Geo.Vec v`처럼 전체가 이 파일이나 `import`한 파일이 네임스페이스 안에 선언한 타입일 때만 선언입니다. `m.Circle r`은 `Circle` 타입이 있어도 값 `m`의 메서드 `Circle`을 `r`로 부르는 호출입니다.

**상속**
- `base = 부모 인자...`는 생성자의 첫 문장입니다. 부모의 생성자를 같은 객체로 먼저 부릅니다. 자식은 자기 생성자의 매개변수만 받습니다.
- 부모의 필드와 메서드는 이름으로 쓰거나 `base.Sound`, `base.Play`로 씁니다. `base.Play`는 다시 정의한 것이 아니라 부모의 메서드를 부릅니다.
- 클래스의 메서드는 모두 가상 함수입니다. 부모에 같은 이름이 있으면 매개변수 타입과 반환 타입이 같아야 하고 (다시 정의), 다르면 컴파일 오류입니다. 다시 정의하는 메서드는 두 메서드 모두 매개변수의 타입을 적습니다. 이름이 같은 메서드를 여러개 둘 수는 없습니다.
- 구조체는 구조체만, 클래스는 클래스만 상속합니다. 구조체는 부모의 메서드를 다시 정의할 수 없습니다.
- 제네릭 타입은 타입 인자를 적어서 부모로 씁니다 (`base = Box<int> v`, [제네릭 상속](#12-제네릭)).

**인터페이스**
```
interface IShow { string Show }
interface IPlayable {
    this IShow                            // 부모 인터페이스 (여러개는 'this IA IB')
    void Play { int times }               // 메서드 선언: 반환 타입과 매개변수 타입을 모두 적음 (=> 본문 없음)
    int Volume, get, set                  // 프로퍼티 선언: get, set (본문 없음)
}
class Piano { name =>
    this IPlayable                        // 구현 (부모 인터페이스의 메서드도 모두)
    Name = name
    void Play { int times => repeat times { Console.WriteLine Name } }
    string Show { return "Piano " + Name }
    private int volume = 5
    int Volume, get { volume }, set { v => volume = v }
}
IShow s = Piano "Y"
Console.WriteLine s.Show
```
- 클래스와 구조체는 구현한 인터페이스의 메서드를 모두 같은 이름, 매개변수 타입, 반환 타입으로 가져야 합니다 (부모의 것도 됨). 필드는 인터페이스의 메서드나 프로퍼티가 되지 않습니다.
- 인터페이스의 프로퍼티 `타입 이름, get, set`(하나만 있어도 됨)은 같은 이름과 타입의 프로퍼티로 구현합니다. 인터페이스에 있는 get, set은 구현에도 있어야 하고, 구현에는 더 있어도 됩니다 (`int Count, get`을 get과 set이 있는 프로퍼티로 구현). 인터페이스로 읽고 쓰면 실제 타입의 get, set을 부릅니다. 인터페이스에는 인덱서를 선언할 수 없습니다.
- 인터페이스는 만들 수 없습니다.

**구조체와 인터페이스**
```
interface IShape { double Area
    void Grow { double k } }
struct Sq { double s =>
    this IShape
    S = s
    double Area { return S * S }
    void Grow { double k => S = S * k }
}
Sq q = Sq 2.0
IShape a = q              // 복사본이 들어감 (C#의 박싱)
a.Grow 2.0
Console.WriteLine q.S     // 2: q는 그대로
IShape b = a              // 인터페이스끼리는 같은 값
b.Grow 10.0
Console.WriteLine a.Area  // 1600
Sq back = (a -> Sq) ?? (Sq 0.0)   // 꺼내면 다시 복사본
```
- 구조체도 `this IShape`로 인터페이스를 구현합니다. 구조체 값을 인터페이스(변수, 인자, 리스트, 반환값)에 넣으면 C#처럼 그때의 복사본이 들어갑니다. 인터페이스 값끼리 넣으면 같은 값을 가리키고, 인터페이스의 메서드는 그 값을 바꿉니다.
- `i -> Sq`로 꺼낸 값을 변수에 넣으면 복사본입니다. 구조체 변수로 부르는 메서드는 지금처럼 그 변수의 값을 바로 바꿉니다.
- 자식 구조체는 부모 구조체가 구현한 인터페이스도 구현합니다.

**바꾸기 `->`**
- 자식 → 부모, 클래스와 구조체 → 구현한 인터페이스, 인터페이스 → 부모 인터페이스는 암묵적입니다 (`Animal a = c`, 매개변수, 리스트).
- 그 밖은 `x -> T`로 바꿉니다. 결과는 `T?`이고, 실제 타입이 T(나 그 자식)가 아니면 null입니다. `object`에서도 바꿀 수 있습니다.
- 구조체는 자식 구조체로 다운캐스팅할 수 없습니다 (인터페이스나 `object`에서 구조체로 바꾸는 것은 됨). 자식 구조체를 부모 구조체에 넣으면 부모의 필드만 복사합니다 (잘라냄).
- 관계없는 클래스끼리(어느 쪽도 다른 쪽의 자식이 아님)의 `->`와 `==`는 컴파일 오류입니다.

**구조체는 값**
- 변수, 필드, 인자, 리스트, 반환값에 넣을 때 복사합니다 (C#과 같음). `q = p` 뒤에 `q.X = 5`는 `p`를 바꾸지 않습니다. `for`의 변수도 복사본입니다.
- 복사는 얕습니다: 안의 구조체는 복사하고, 리스트와 클래스 객체는 같은 것을 가리킵니다.
- 메서드는 그 변수나 필드의 값을 바꿉니다 (`p.Move 1 1`). 리스트의 원소나 함수의 결과처럼 변수가 아닌 값의 필드에는 대입할 수 없습니다 (`xs[0].X = 1`은 오류: 꺼내서 바꾼 뒤 다시 넣음).
- 구조체의 메서드 안의 람다는 `this`(필드와 메서드 포함)를 쓸 수 없습니다. 지역 변수에 넣어서 씁니다.
- 라이브러리 함수에 넘긴 함수(`l.ForEach { v => v.X = 9.0 }`)가 받는 구조체도 복사본이라서, 바꿔도 컬렉션의 원소는 그대로입니다.
- 구조체가 null 가능이 아닌 자기 자신을 필드로 가질 수 없습니다 (`T?`로 선언하거나 클래스를 씁니다).

**private**
```
class Date {
    private day = 11                          // private 필드 ('private int day = 11'도 됨)
    int Day, get { day }, private set { x => day = x }
    private bool Valid { int d => d >= 1 && d <= 31 }   // private 메서드
    void Set { int d => if Valid d { Day = d } }
}
d = Date
d.Set 20
Console.WriteLine d.Day                       // 20
d.day = 3                                     // 컴파일 오류: 'day'은(는) 'Date'의 private 필드
```
- 멤버(필드, 메서드, 프로퍼티, 인덱서)는 모두 public이고, 앞에 `private`을 붙이면 private입니다. `private`은 클래스와 구조체 본문의 맨 바깥에만 씁니다 (본문 안의 if 블록 안이나 파일 최상위는 오류).
- private 멤버는 그 타입의 생성자, 메서드, 프로퍼티의 get/set, 타입 본문에 쓴 연산자 오버로드 안(그 안의 람다 포함)에서만 씁니다. 같은 타입의 다른 객체의 private 멤버도 씁니다 (C#과 같음). 자식 타입에서는 쓸 수 없습니다.
- private 메서드는 가상 함수가 아닙니다. 자식이 같은 이름의 메서드를 선언하면 다시 정의가 아니라 다른 메서드이고, 부모의 코드는 계속 자기 것을 부릅니다. public 메서드를 private으로 다시 정의할 수는 없습니다. private 메서드는 인터페이스의 메서드가 될 수 없습니다.
- 자식은 부모의 private 필드와 같은 이름의 필드를 만들 수 없습니다 (필드 이름은 타입 안에서 하나).
- private은 스크립트가 이름으로 쓰는 것만 막습니다. 출력(`Date { day = 20 }`), 구조체의 `==`, `Json.Stringify`/`Deserialize`, 호스트의 `ScriptObject`에는 private 필드도 그대로 보입니다.
- 인터페이스의 메서드에는 private을 쓸 수 없습니다.

**프로퍼티**
```
class Temperature {
    private celsius = 0.0
    double Celsius, get { celsius }, set { v =>
        if v < -273.15 { throw "too cold" }
        celsius = v
    }
    double Fahrenheit, get { celsius * 9 / 5 + 32 }, set { f => Celsius = (f - 32) * 5 / 9 }
    string Label, get { return Celsius + "C" }     // get만 있으면 읽기 전용
}
t = Temperature
t.Fahrenheit = 212
t.Celsius += 5                                     // get으로 읽고 set으로 씀
Console.WriteLine t.Label                          // 105C
```
- `타입 이름, get { 본문 }, set { 값 => 본문 }`으로 선언합니다. get과 set은 쉼표로 이어서 쓰고, 하나만 있어도 됩니다. 줄이 `,`로 끝나면 다음 줄에 이어 쓸 수 있습니다.
- 타입은 적어야 합니다 (`auto`는 안 됨). get은 매개변수 없이 그 타입의 값을 돌려주고, set은 넣을 값 하나를 매개변수로 받습니다 (타입을 적지 않으면 프로퍼티의 타입).
- `private`을 프로퍼티 앞에 붙이면 get과 set이 모두 private, `private set`처럼 하나 앞에 붙이면 그것만 private입니다.
- 객체 밖에서는 `t.Celsius`, 타입 안에서는 이름만(`Celsius`)이나 `this.Celsius`로 씁니다. 생성자의 `Celsius = 1`은 필드를 만들지 않고 set을 부릅니다. 프로퍼티에는 값을 담는 자리가 없으므로, 값은 필드에 둡니다.
- 대입과 복합 대입(`+=`, `??=` 등)을 씁니다. 복합 대입은 받는 객체와 인덱스를 한번만 계산합니다. get이 없으면 읽을 수 없고, set이 없으면 읽기 전용입니다.
- 구조체의 프로퍼티에 대입하려면 그 구조체가 변수나 필드여야 합니다 (리스트의 원소나 함수의 결과는 복사본이라 오류).
- 클래스의 프로퍼티는 메서드처럼 가상입니다. 자식이 같은 이름과 같은 타입의 프로퍼티를 선언하면 다시 정의하고, 적지 않은 get이나 set은 부모 것을 씁니다. `base.Name`과 `base.Name = v`는 부모의 get/set을 부릅니다. 구조체는 부모의 프로퍼티를 다시 정의할 수 없습니다.
- `x?.Celsius`는 x가 null이면 null입니다 (x는 변수여야 함). 인터페이스에도 프로퍼티를 선언합니다 (`int Volume, get, set`, 위의 인터페이스).
- 출력과 Json에는 필드만 보이고 프로퍼티는 보이지 않습니다.

**인덱서**
```
class BitSet { size =>
    private data = int[] size
    bool this[], get { i => (data[i / 32] & (1 << (i % 32))) != 0 }, set { i, on =>
        if on { data[i / 32] |= 1 << (i % 32) } else { data[i / 32] &= ~(1 << (i % 32)) }
    }
}
b = BitSet 4
b[40] = true
Console.WriteLine b[40]                            // true
class Grid { int w, int h =>
    private cells = long[w * h]
    private width = w                              // 생성자의 매개변수는 필드가 아니므로 필드에 둠
    long this[], get { int x, int y => cells[y * width + x] }, set { int x, int y, v => cells[y * width + x] = v }
}
g = Grid 3 2
g[2, 1] += 5                                       // 인덱스가 둘
```
- 이름이 `this[]`인 프로퍼티입니다. get은 인덱스를 매개변수로 받고(`get { i => ... }`), set은 인덱스 뒤에 넣을 값을 받습니다(`set { i, value => ... }`). 인덱스는 여러개여도 되고 `g[x, y]`로 씁니다.
- 인덱스의 타입을 적지 않으면 `auto` 함수처럼 쓰는 곳의 타입마다 따로 검사합니다. 자식이 다시 정의하려면 인덱스의 타입을 적습니다.
- 타입 안에서는 `this[i]`로 씁니다. 인덱서에는 범위(`a..b`)와 `^`를 쓸 수 없습니다. 타입 하나에 인덱서는 하나입니다.
- 형변환 옵션이 관대면 정수를 돌려주는 식도 `bool` 인덱서의 값이 됩니다 (0이 아니면 true, [암묵적 형변환](#암묵적-형변환)). 기본과 엄격에서는 위처럼 `!= 0`으로 비교합니다.

**그 밖**
- null은 `T?`에만 넣습니다. `x?.Field`는 쓸 수 있고, `?.`로 메서드를 부를 수는 없습니다. null인 객체의 필드와 메서드를 쓰면 실행 오류 `null을 처리할수 없습니다.`입니다.
- 클래스 객체로 `lock`할 수 있습니다 (구조체는 오류).
- 연산자는 [연산자 오버로드](#연산자-오버로드)로 선언합니다.
- 메서드는 `:obj.M`으로 함수 값이 됩니다 ([함수 값과 람다](#함수-값과-람다)).
- 호스트(.NET)에는 `Jyuno.ScriptObject`로 넘어갑니다 (`TypeName`, `FieldNames`, `o["Sound"]`). AOT(Native C#)도 같은 모양이고, C#의 클래스나 구조체로 바꾸지는 않습니다.

## 12. 제네릭

```
using Jyuno

T Max<INumber T> { T a, T b => a > b ? a : b }
Console.WriteLine (Max 1 2)            // T = long (정수 상수의 기본 타입)
Console.WriteLine (Max 1 2.5)          // T = double: 넓어지는 쪽 (C#처럼)
Console.WriteLine (Max<int> 3 9)       // 타입 인자를 적음

List<U> Map<T, U> { List<T> l, Func<T, U> f =>
    List<U> r = List.New
    for v in l { r.Add (f v) }
    return r
}
List<int> nums = [1, 2, 3]
Console.WriteLine (Map nums { n => "#" + n })   // [#1, #2, #3]

class Box<T> { T v =>
    V = v
    T Get { return V }
}
b = Box 3                    // Box<long>: 생성자의 인자로 추론
Box<string> s = Box "hi"     // 받는 자리의 타입으로
c = Box<double> 1            // 적은 타입 인자로
struct Pair<A, B> { A a, B b =>
    First = a
    Second = b
}
```

- 제네릭 함수는 `반환타입 이름<타입 매개변수> { 매개변수 => 본문 }`, 제네릭 타입은 `class 이름<T> { ... }`(구조체도 같음)입니다. 이름과 `<` 사이에 빈칸을 두지 않습니다.
- 타입 인자는 부를 때 인자에서 추론합니다. 숫자 타입이 섞이면 C#처럼 다른 쪽이 넓어지는 타입으로 정합니다 (`int`와 `long`이면 `long`, 형변환 옵션이 엄격이면 오류). 정할 수 없으면 컴파일 오류이고, `Max<int> a b`, `Box<string> "x"`처럼 이름 바로 뒤에 적습니다. `a < b`처럼 빈칸이 있으면 비교입니다.
- 함수 값도 됩니다: `:Max<double>`, 또는 받는 자리의 함수 타입으로 정하는 `Apply :Max 3 4`.
- 제네릭 함수의 매개변수에는 타입을 모두 적습니다. 반환 타입은 `auto`로 둘 수 있습니다.
- 닫힌 타입 `Box<int>`와 `Box<long>`은 다른 타입입니다. 타입 표기에는 타입 인자를 적어야 하고 (`Box<int> b`, `List<Box<int>>`, `Node<T>? Next`), 그냥 `Box`는 오류입니다.
- 타입 인자마다 본문을 따로 검사합니다 (`auto` 함수처럼, C++의 템플릿과 비슷함). 그래서 `T Twice<T> { T x => x + x }`는 숫자면 더하기, `string`이면 잇기입니다. 제네릭 함수와 타입은 쓰기 전에는 검사하지 않습니다.
- 멤버의 타입이 닫을 때마다 더 큰 타입 인자로 자기 자신을 다시 닫으면 (`class V<T> { V<List<T>> Wrap { ... } }`) 끝나지 않으므로 컴파일 오류입니다.
- 실행: Interpret와 JIT는 타입 인자마다 검사한 코드를 실행하고, AOT(Native C#)는 타입 인자마다 C# 메서드와 클래스를 하나씩 만듭니다. Native JS는 타입을 지워서 타입 인자만 다르고 코드가 같은 인스턴스는 함수 하나를 같이 씁니다.

**제네릭 인터페이스**

```
interface ISource<T> { T Next }
interface IOrder<T> { int Cmp { T other } }

class Counter<T> { T start, T step =>
    Cur = start
    Step = step
    this ISource<T>                       // 닫을 때 같이 닫음: Counter<int>는 ISource<int>
    T Next {
        r = Cur
        Cur = Cur + Step
        return r
    }
}
class Ver { int n =>
    N = n
    this IOrder<Ver>                      // 닫은 인터페이스를 구현
    int Cmp { Ver o => N - o.N }
}
T Take2<T> { ISource<T> s => s.Next + s.Next }
Console.WriteLine (Take2 (Counter 1 2))    // 4: T = long (Counter<long>이 ISource<long>을 구현)
T Biggest<IOrder<T> T> { List<T> xs => ... }   // 제약에 자기 자신을 씀
```

- 인터페이스도 `interface 이름<T> { ... }`로 제네릭으로 선언합니다. 클래스처럼 타입 인자마다 닫은 인터페이스를 만들고, `ISource<int>`와 `ISource<string>`은 다른 인터페이스입니다. 쓸 때는 타입 인자를 적습니다 (`this ISource<int>`, `ISource<int> s`, `-> ISource<int>`).
- 부모 인터페이스에도 타입 인자를 씁니다 (`interface IPair<A, B> { this IGet<A> ... }`).
- 제네릭 타입이 `this ISource<T>`로 구현하면, 타입을 닫을 때 그 인터페이스도 같은 타입 인자로 닫습니다.
- 타입 인자를 추론할 때 `ISource<T>` 매개변수에 그 인터페이스를 구현한 타입을 넘기면, 구현한 인터페이스의 타입 인자를 씁니다 (같은 틀을 두번 구현했으면 추론하지 않음).
- 메서드는 이름마다 하나라서, 한 타입이 같은 틀의 인터페이스 둘(`this IShow<int> IShow<string>`)을 같은 이름의 메서드로 구현할 수는 없습니다.
- 인터페이스 안에는 제네릭 메서드(`U Map<U> { ... }`)를 선언할 수 없습니다. 인터페이스를 제네릭으로 선언합니다. 변성(`in`, `out`)은 없습니다: `ISource<Cat>`은 `ISource<Animal>`이 아닙니다.
- 스크립트의 클래스와 구조체는 .NET의 제네릭 인터페이스(`IComparable<T>` 등)를 구현할 수 없습니다.

**제네릭 상속**

```
class Box<T> { T v =>
    V = v
    T Get { return V }
}
class IntBox { int v =>
    base = Box<int> v          // 제네릭이 아닌 타입의 닫힌 부모
    int Twice { return V * 2 }
}
class Named<T> { string name, T v =>
    base = Box<T> v            // 제네릭 부모: Named<double>을 닫을 때 Box<double>을 먼저 닫음
    Name = name
}
Box<int> b = IntBox 21         // 자식 → 닫힌 부모는 암묵적
T Open<T> { Box<T> b => b.V }
Open (IntBox 5)                // T = int (부모 Box<int>의 타입 인자)
```

- 제네릭 타입을 부모로 쓸 때는 타입 인자를 적습니다 (`base = Box<int> v`, 제네릭 타입 안에서는 `base = Box<T> v`). 타입 인자를 생성자의 인자에서 추론하지는 않습니다.
- 자식을 닫을 때 부모를 먼저 닫고, 부모가 구현한 제네릭 인터페이스도 같은 타입 인자로 닫힙니다.
- `class A<T> { base = A<List<T>> }`처럼 닫을 때마다 부모가 바뀌어 끝나지 않거나, 상속이 자기 자신으로 돌아오면 컴파일 오류입니다.

**제네릭 메서드**

```
class Box<T> { T v =>
    V = v
    Box<U> Map<U> { Func<T, U> f => Box (f V) }
}
class Store {
    void Add<T> { T x => ... }            // 제네릭이 아닌 타입에도
}
b = Box 20
b.Map { x => "#" + x }                    // Box<string>: U는 인자에서 추론
b.Map<double> { x => x }                  // 타입 인자를 적음
g = :b.Map<string>                        // 함수 값
```

- 클래스와 구조체의 메서드도 `반환타입 이름<U> { 매개변수 => 본문 }`으로 제네릭으로 선언합니다. 닫힌 타입(`Box<int>`)과 메서드의 타입 인자(`U`)마다 따로 검사합니다 (바깥의 제네릭 함수와 같음).
- 메서드의 타입 매개변수는 타입의 것과 이름이 달라야 합니다 (`class Box<T>` 안의 `Same<T>`는 오류). 매개변수에는 타입을 모두 적습니다.
- 제네릭 메서드는 가상 함수가 아닙니다. 자식이 같은 이름으로 다시 정의할 수 없고, 인터페이스의 메서드가 될 수 없습니다 (인터페이스 안에는 제네릭 메서드를 선언하지 않음).
- 함수 값은 타입 인자를 적거나 (`:b.Map<string>`) 넘기는 자리의 함수 타입으로 정합니다 (`Func<double, string> h = :f.Show`).
- 멤버 이름 뒤의 타입 인자를 읽으므로 네임스페이스의 제네릭 함수와 타입도 `Geo.Max<int> 1 2`, `:Geo.Max<int>`, `base = Geo.Box<int> v`로 씁니다.

**제네릭 타입 안의 연산자 오버로드**

```
struct Vec<INumber T> { T x, T y =>
    X = x
    Y = y
    Vec<T> operator+ { Vec<T> a, Vec<T> b => Vec (a.X + b.X) (a.Y + b.Y) }
    Vec<T> operator* { Vec<T> a, T k => Vec (a.X * k) (a.Y * k) }
}
(Vec<int> 1 2) + (Vec<int> 3 4)          // Vec<int>의 operator+
(Vec 0.5 1.5) * 2.0                      // Vec<double>의 operator*
```

- 제네릭 타입 안의 연산자는 타입을 닫을 때(`Vec<int>`, `Vec<double>`) 그 타입 인자로 등록합니다. `Vec<int>`와 `Vec<string>`을 섞어 쓰는 연산자는 없습니다.
- C#처럼 매개변수 하나는 그 타입 자신이어야 합니다: 타입 매개변수를 선언한 순서대로 쓴 `Vec<T>` (`Vec<int>`나 `Pair<B, A>`는 오류). 제네릭 함수 안에서도 닫힌 타입의 연산자를 씁니다.

**제약**

```
T Sum<INumber T> { T[] xs => ... }            // 숫자
int Count<IEnumerable T> { T xs => ... }      // .NET 인터페이스 (string, 배열, List, ...)
string ShowAll<IShow T> { List<T> xs => ... } // 스크립트의 인터페이스 (제네릭 인터페이스는 IOrder<T> T처럼)
T Id<struct T> { T x => x }                   // 값 타입 (숫자, char, bool, 구조체, DateTime 등)
string Name<class T> { T x => ... }           // 참조 타입 (string, 클래스, 인터페이스, List, 배열 등)
K Pick<IComparable INumber K, class V> { ... } // 한 매개변수에 제약 여럿, 매개변수마다 따로
```

- `where`는 없습니다. 제약은 선언의 꺾쇠 안에서 타입 매개변수 이름 앞에 적습니다. 키워드는 `struct`와 `class`를 씁니다.
- 타입 인자가 제약을 만족하지 않으면 컴파일 오류입니다 (`Max "a" "b"`: `'Max'의 타입 매개변수 'T'에 'string'을(를) 쓸수 없습니다. (제약 'INumber'을(를) 만족하지 않음)`).
- .NET 7+의 generic math 인터페이스 `INumberBase`, `INumber`, `ISignedNumber`, `IUnsignedNumber`, `IBinaryNumber`, `IBinaryInteger`, `IFloatingPoint`, `IFloatingPointIeee754`, `IMinMaxValue`를 씁니다 (`INumber`나 `INumber<T>`). .NET 7+의 기본 숫자 타입이 구현하는 것과 같습니다: `char`는 부호 없는 정수, `bool`은 숫자가 아님, `bigint`는 `INumber`, `IBinaryInteger`, `ISignedNumber`, `decimal`은 `IFloatingPoint`, `ISignedNumber`. netstandard2.1 빌드에는 이 인터페이스가 없어서 Jyuno가 대신 가지고 있습니다. 어느 빌드에서든 결과가 같습니다.
- 그 밖의 .NET 인터페이스(`IEnumerable`, `IEnumerable<T>`, `ICollection`, `IList`, `IReadOnlyList<T>`, `IComparable`, `IComparable<T>`, `IEquatable<T>`, `IFormattable`, `IConvertible`, `IDisposable`, 호스트가 등록한 인터페이스)는 .NET 타입이 그 인터페이스를 구현하는지로 봅니다. 스크립트의 클래스와 구조체는 스크립트의 인터페이스만 구현합니다.
- 제약은 타입 인자를 고르는 조건입니다. 본문은 타입 인자마다 검사하므로 제약이 없어도 그 타입으로 성립하는 코드는 됩니다.

**하지 않는 것**: 변성(`in`, `out`), 인터페이스 안의 제네릭 메서드, 제네릭 메서드를 가상 함수로 다시 정의하기, 스크립트 타입이 .NET 제네릭 인터페이스(`IComparable<T>` 등) 구현하기.

## 13. 아직 없는 것

파일 라이브러리, 정규식, 1.x 변환기(`jyuno migrate`)는 다음 단계에서 정합니다.
