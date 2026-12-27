using Jyuno
import "lib/greet.uno"
import "lib/greet.uno"
Greet "world"
Greet "jyuno"
Console.WriteLine counter
Console.WriteLine MyLib.Version
Console.WriteLine (MyLib.Twice 21)

namespace Game {
    namespace Items {
        void Spawn { name => Console.WriteLine "spawn " + name }
    }
    void Start {
        Items.Spawn "sword"
    }
    namespace Jyuno {
        void Hidden { }
    }
    void Log { msg =>
        ::Jyuno.Console.WriteLine msg
    }
}
Game.Start
Game.Items.Spawn "shield"
Game.Log "log!"

// 오류 줄 번호
void Fail { int n =>
    if n == 0 {
        x = 1 / n
    }
    Fail n - 1
}
try {
    Fail 3
} catch e {
    Console.WriteLine "line " + e.Line + ": " + e.Message
}
// 다시 던지기와 finally 순서
try {
    try {
        throw 42
    } catch e {
        Console.WriteLine "inner " + e.Value
        throw
    } finally {
        Console.WriteLine "inner finally"
    }
} catch e2 {
    Console.WriteLine "outer " + e2.Value
}
// ttl
n = 0
ttl 0.05 {
    while true { n += 1 }
}
Console.WriteLine n > 0
// 리스트
xs = List.New
List.Add xs 3
List.Add xs 1
List.Add xs 2
List.Sort xs
Console.WriteLine xs
xs[0] += 10
Console.WriteLine xs
Console.WriteLine xs.Count
ys = List.Where xs { v => v > 1 }
Console.WriteLine ys
zs = List.Select xs { v => "v" + v }
Console.WriteLine zs
Console.WriteLine (List.Aggregate xs 0 { acc, v => acc + v })
// 붙잡기: 반복마다 새 변수
fs = List.New
for i in Array.Range 3 {
    List.Add fs { i }
}
for f in fs { Console.Write (f) }
Console.WriteLine
// 문자열
s = "hello"
Console.WriteLine s[1]
for ch in s { Console.Write ch + "-" }
Console.WriteLine
Console.WriteLine (String.Split "a,b,c" ",")
// 넘침
int big = 2147483647
unchecked { big += 1 }
Console.WriteLine big
Console.WriteLine 0.1 + 0.2
Console.WriteLine 1e3
Console.WriteLine 10u
Console.WriteLine (-5) % 3
Console.WriteLine 1 << 65
uint u = 5
Console.WriteLine (-u)
return 99
