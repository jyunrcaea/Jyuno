// null 좁히기, x!, 함께 담는 타입, 여러 타입의 정렬 (비교를 못 하는 값 포함), throw가 지나가는 정렬
using Jyuno

class Node { int v, Node? next =>
    int V = v
    Node? Next = next
}
int Sum { Node? n =>
    if n == null { return 0 }
    return n.V + (Sum n.Next)
}
int Length { Node? list =>
    count = 0
    while list != null {
        count += 1
        list = list.Next
    }
    return count
}
chain = Node 1 (Node 2 (Node 3 null))
Console.WriteLine (Sum chain)
Console.WriteLine (Length chain)
Console.WriteLine chain.Next!.Next!.V
try { Console.WriteLine chain.Next!.Next!.Next!.V } catch e { Console.WriteLine e.Message }

class Shape { string Name { return "shape" } }
class Circle { base = Shape
    string Name { return "circle" }
}
class Square { base = Shape
    string Name { return "square" }
}
Shape Pick { bool round => return round ? Circle : Square }
Console.WriteLine (Pick true).Name
Console.WriteLine (Pick false).Name

enum Level { Low = 1, High = 9 }
struct Point { int x => int X = x }
int[] ints = [3, 1, 2]
ints.Sort
Console.WriteLine ints
double[] reals = [2.5, 0.0 / 0.0, -1.0]
reals.Sort
Console.WriteLine reals
string[] words = ["b", "B", "a", "가", ""]
words.Sort
Console.WriteLine words
bigint[] bigs = [30000000000000000000000n, 2n, 10n]
bigs.Sort
Console.WriteLine bigs
Level[] levels = [Level.High, Level.Low]
levels.Sort
Console.WriteLine levels
DateTime[] days = [DateTime.New 2026 12 25, DateTime.New 2026 1 1]
days.Sort
Console.WriteLine days[0].Month
pairs = [Tuple.Create 2 "b", Tuple.Create 1 "z", Tuple.Create 2 "a"]
pairs.Sort
Console.WriteLine pairs
Console.WriteLine (words.SortBy { w => w.Length })
Console.WriteLine (words.SortByDescending { w => Tuple.Create w.Length w })
Point[] points = [Point 2, Point 1]
try { points.Sort } catch e { Console.WriteLine e.Message }
points.Sort { a, b => a.X < b.X }
Console.WriteLine points
try { ints.Sort { a, b => throw "비교 " + a } } catch e { Console.WriteLine e.Value }

Func<int, int>? twice = { x => x * 2 }
Console.WriteLine (twice! 21)
line = Console.ReadLine
Console.WriteLine line == null
