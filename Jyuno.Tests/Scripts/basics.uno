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
Console.WriteLine (Add2 1.5 2)
Console.WriteLine (Add2 "a" "b")
Console.WriteLine (Jyuno.Add 1 2)
