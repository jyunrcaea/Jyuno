// constexpr 매개변수, constexpr 컬렉션, enum, switch
using Jyuno

constexpr fibo = [ 0, 1, 1, 2, 3, 5 ]
constexpr string[] days = ["월", "화", "수"]

enum Num {
    One = 1
    Two = 2
    4 = Four
    Five
}
enum Op { base = string, Add = "+", Sub = "-", Mul = "*" }

auto addconst { constexpr int x, constexpr y => x + y }
auto pick { constexpr long[] table, int i => table[i] }

auto calc { Op op, int a, int b => switch op [
    Op.Add => a + b
    Op.Sub => a - b
    Op.Mul => a * b
    throw "모르는 연산 " + op
] }

string size { int x => switch x [
    Num.One => continue
    Num.Two => "작음"
    Num.Four => "큼"
    "?"
] }

constexpr long digits { long n => switch n [ 0 => 1, 10 => 2, 100 => 3, -1 ] }
constexpr hundred = digits 100

Console.WriteLine (addconst 1 2) + (addconst Num.Four "번")
Console.WriteLine fibo[5] + fibo[^2]
i = 3
Console.WriteLine fibo[i]
Console.WriteLine (pick fibo i + 1)
Console.WriteLine days[1] + days.Length
copy = fibo
copy[0] = 100
Console.WriteLine copy
Console.WriteLine fibo
Console.WriteLine hundred

for x in [1, 2, 3, 4, 5] {
    Console.Write (size x) + " "
    switch x [
        1 => continue
        2 {
            Console.Write "one or two "
        }
        3 { continue }
        4 => Console.Write "four "
        { Console.Write "rest " }
    ]
    Console.WriteLine x
}

for op in ["+", "-", "*", "/"] {
    try { Console.WriteLine (calc op 7 3) } catch e { Console.WriteLine e.Message }
}
Console.WriteLine (switch i [
    1 => "one"
    2 => "two"
    "more"
])
