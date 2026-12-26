using Jyuno

// 추론
int x = 10
y = 20
Console.WriteLine x + y
ulong a = 30
b = 40
Console.WriteLine a + b
c = 5
Console.WriteLine c
auto d = 1.5f
Console.WriteLine d

// 함수
long Mul { int x, long y =>
    return x * y
}
void PrintError { message, int line =>
    Console.WriteLine message + " (line " + line + ")"
}
void Hello {
    Console.WriteLine "hi"
}
PrintError "파일을 찾을 수 없음" 12
Hello
Console.WriteLine (Mul 3 4)

// 재귀
long Fib { long n =>
    if n < 2 { return n }
    return (Fib n - 1) + (Fib n - 2)
}
Console.WriteLine (Fib 20)

// 함수 값과 람다
f = :Add
Console.WriteLine (f 3 4)
twice = { x => x * 2 }
Console.WriteLine (twice 21)
words = ["banana", "kiwi", "apple"]
Array.Sort words { a, b => a.Length < b.Length }
Console.WriteLine words
total = 0
List.ForEach [1, 2, 3] { p =>
    total += p
}
Console.WriteLine total
greet = { Console.WriteLine "hello" }
greet

// null
int? count = null
string? name = null
if count != null {
    Console.WriteLine count + 1
}
count = 3
if count != null {
    Console.WriteLine count + 1
}
t = count ?? 0
Console.WriteLine t
len = name?.Length
Console.WriteLine len
name = "abc"
Console.WriteLine name?.Length

// 제어문
i = 0
while i < 10 {
    i += 1
    if i == 3 { continue }
    if i == 6 { break }
    Console.Write i
}
Console.WriteLine
repeat 3 { Console.Write "x" }
Console.WriteLine
try {
    z = 0
    Console.WriteLine 1 / z
} catch e {
    Console.WriteLine "caught: " + e.Message
} finally {
    Console.WriteLine "finally"
}
try {
    throw "boom"
} catch e {
    Console.WriteLine e.Value
}
Console.WriteLine (Math.Max 3 7)
Console.WriteLine (String.Join ", " (Array.Range 5))
const long K = Jyuno.Add 40 2
Console.WriteLine K
constexpr string Concat2 { string a, string b =>
    return a + b
}
Console.WriteLine (Concat2 "Park" "JinYoung")
char ch = 'a'
Console.WriteLine ch
Console.WriteLine (int)ch + 1
Console.WriteLine 7 / 2
Console.WriteLine 7.0 / 2
byte bb = 250
unchecked { bb += 10 }
Console.WriteLine bb
