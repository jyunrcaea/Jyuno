using Jyuno
void Risky { int n =>
    if n > 2 {
        throw "too big: " + n
    }
}
try {
    Risky 5
} catch e {
    Console.WriteLine e.Message
    Console.WriteLine e.Line
    Console.WriteLine e.Value
}
try {
    x = 0
    y = 10 / x
} catch e {
    Console.WriteLine e.Message + " @" + e.Line
} finally {
    Console.WriteLine "finally"
}
try {
    try {
        throw 42
    } catch e {
        Console.WriteLine "inner " + e.Value
        throw
    }
} catch e {
    Console.WriteLine "outer " + e.Value + " " + e.Line
}
int? na = null
int? nb = 5
Console.WriteLine (na + nb)
Console.WriteLine (nb * 2)
Console.WriteLine (na ?? 7)
Console.WriteLine (na == null)
Console.WriteLine (nb > 3)
Console.WriteLine (na < 3)
string? s = null
Console.WriteLine s?.Length
s ??= "hi"
Console.WriteLine s?.Length
ns = [1, null, 3]
Console.WriteLine ns
float? fz = 1.5f
Console.WriteLine fz
List<float?> fl = [1.5f, null]
Console.WriteLine fl
f = { int x => x * x }
Console.WriteLine (f 7)
g = :Math.Sqrt
Console.WriteLine (g 16.0)
h = :String.ToUpper
Console.WriteLine (h "abc")
count = 0
ttl 0.05 {
    while true {
        count += 1
    }
}
Console.WriteLine "ttl done"
i = 0
while i < 10 {
    i += 1
    if i == 3 {
        continue
    }
    if i == 6 {
        break
    }
    Console.Write i
}
Console.WriteLine ""
repeat 3 {
    Console.Write "r"
}
Console.WriteLine ""
name = Console.ReadLine
Console.WriteLine (name == null)
Console.WriteLine "hi " + (name ?? "?")
Console.WriteLine ("[" + (Console.ReadLine ?? "") + "]")
return count > 0
