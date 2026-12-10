using Jyuno
List<double> xs = [5, 3, 8, 1]
xs.Sort
Console.WriteLine xs
ws = ["b", "B", "a", "가", "A"]
ws.Sort
Console.WriteLine ws
ds = [2.5, -1.0, 0.0]
ds.Sort { a, b => a > b }
Console.WriteLine ds
Console.WriteLine (List.Sum xs)
Console.WriteLine (List.Max xs)
Console.WriteLine (List.Except xs [3, 8])
Console.WriteLine (List.Select xs { x => x * 1.5 })
Console.WriteLine (List.Where xs { x => x > 2 })
Console.WriteLine (List.Aggregate xs { a, b => a * b })
Console.WriteLine (List.Aggregate xs "" { a, b => a + b })
Console.WriteLine (xs.IndexOf 8)
xs.Insert 0 42
xs.Remove 3
Console.WriteLine xs
ys = xs.Copy
ys.Reverse
Console.WriteLine ys
arr = xs.ToArray
Array.Sort arr
Console.WriteLine arr
Console.WriteLine arr.Length
Console.WriteLine (Array.Range 5)
Console.WriteLine (Array.Range 3 4)
string[] sa = Array.New 3
Console.WriteLine sa
int[] ia = Array.New 3
ia[1] = 7
Console.WriteLine ia
float[] fa = Array.New 2
fa[0] = 1.5f
Console.WriteLine fa
Console.WriteLine (List.Any xs { x => x > 40 })
Console.WriteLine (List.All xs { x => x > 40 })
Console.WriteLine (List.Count xs { x => x > 4 })
Console.WriteLine (List.FindIndex xs { x => x == 8 })
Console.WriteLine xs.First
Console.WriteLine xs.Last
Console.WriteLine (List.Min xs)
List<List<long>> nested = [[1, 2], [3]]
Console.WriteLine nested
nested[1].Add 4
Console.WriteLine nested
Console.WriteLine nested[1][1]
total = 0
List.ForEach [1, 2, 3] { p =>
    total += p
}
Console.WriteLine total
xs[0] += 100
Console.WriteLine xs
