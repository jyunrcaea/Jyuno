using Jyuno;

namespace Jyuno.Tests;

/// <summary>조기 반환 뒤의 null 좁히기와 <c>x!</c></summary>
public class NonNullTests
{
    const string node = """
        using Jyuno
        class Node { Node? next, int v =>
            Node? Next = next
            int V = v
        }

        """;

    [Fact]
    public void AfterReturn()
    {
        J.Lines(node + """
            int F { Node? n =>
                if n == null { return 0 }
                return n.V
            }
            int G { Node? a, Node? b =>
                if a == null || b == null { throw "null" }
                return a.V + b.V
            }
            int H { Node? n =>
                if n != null { Console.WriteLine "있음" }
                else { return -1 }
                return n.V
            }
            int Chain { Node? a, Node? b =>
                if a == null { return 1 }
                else if b == null { return 2 }
                else { Console.WriteLine "둘 다" }
                return a.V * b.V
            }
            int Not { Node? n =>
                if !(n != null) { return 0 }
                return n.V
            }
            Console.WriteLine (F null)
            Console.WriteLine (F (Node null 5))
            Console.WriteLine (G (Node null 1) (Node null 2))
            Console.WriteLine (H null)
            Console.WriteLine (H (Node null 3))
            Console.WriteLine (Chain null null)
            Console.WriteLine (Chain (Node null 3) null)
            Console.WriteLine (Chain (Node null 3) (Node null 4))
            Console.WriteLine (Not (Node null 9))
            """ , "0" , "5" , "3" , "-1" , "있음" , "3" , "1" , "2" , "둘 다" , "12" , "9");
    }

    [Fact]
    public void AfterBreakAndContinue()
    {
        J.Lines(node + """
            int Sum { Node? n =>
                total = 0
                while true {
                    if n == null { break }
                    total += n.V
                    n = n.Next
                }
                return total
            }
            int Walk { Node? n =>
                total = 0
                while n != null {
                    total += n.V
                    n = n.Next
                }
                return total
            }
            int Count { int?[] xs =>
                total = 0
                for x in xs {
                    if x == null { continue }
                    total += x
                }
                return total
            }
            list = Node (Node (Node null 3) 2) 1
            Console.WriteLine (Sum list)
            Console.WriteLine (Walk list)
            Console.WriteLine (Count [1, null, 5])
            """ , "6" , "6" , "6");
    }

    [Fact]
    public void ValuesAndStrings()
    {
        J.Lines("""
            using Jyuno
            long Twice { long? x =>
                if x == null { return -1 }
                long y = x
                return y * 2
            }
            int Length { string? s =>
                if s == null { return 0 }
                return s.Length
            }
            int? n = 4
            if n == null { return }
            int m = n
            Console.WriteLine (Twice 21)
            Console.WriteLine (Twice null)
            Console.WriteLine (Length "abc")
            Console.WriteLine m + 1
            """ , "42" , "-1" , "3" , "5");
    }

    [Theory]
    // 다시 대입한 뒤
    [InlineData("int F { Node? n =>\n    if n == null { return 0 }\n    n = n.Next\n    return n.V\n}" , "null일수 있는 값('Node?')")]
    // 블록이 끝나지 않음
    [InlineData("int F { Node? n =>\n    if n == null { Console.WriteLine 1 }\n    return n.V\n}" , "null일수 있는 값('Node?')")]
    // 하나만 확인
    [InlineData("int F { Node? a, Node? b =>\n    if a == null && b == null { return 0 }\n    return a.V\n}" , "null일수 있는 값('Node?')")]
    // 반복문 안에서 다시 대입
    [InlineData("int F { Node? n =>\n    if n == null { return 0 }\n    repeat 2 {\n        Console.WriteLine n.V\n        n = n.Next\n    }\n    return 0\n}" , "null일수 있는 값('Node?')")]
    // 뒤에서 다시 대입하는 변수를 람다가 나중에 읽음
    [InlineData("int F { Node? n =>\n    if n == null { return 0 }\n    f = { => n.V }\n    n = null\n    return (f)\n}" , "null일수 있는 값('Node?')")]
    // 필드는 좁히지 않음
    [InlineData("int F { Node n =>\n    if n.Next == null { return 0 }\n    return n.Next.V\n}" , "null일수 있는 값('Node?')")]
    [InlineData("Console.WriteLine null!" , "null에는 '!'를 쓸수 없습니다.")]
    public void StillNullable(string code , string message)
    {
        var e = J.CompileError(node + code);
        Assert.Contains(message , e.Message);
    }

    [Fact]
    public void NonNullOperator()
    {
        J.Lines(node + """
            int Second { Node n => return n.Next!.V }
            Node Last { Node n =>
                while n.Next != null {
                    n = n.Next!
                }
                return n
            }
            class Box { Func<int, int>? F = null }
            list = Node (Node (Node null 3) 2) 1
            Console.WriteLine (Second list)
            Console.WriteLine list.Next!.Next!.V
            Console.WriteLine (Last list).V
            int? x = 5
            int y = x! + 1
            Console.WriteLine y
            string? s = "abc"
            Console.WriteLine s!.Length
            Console.WriteLine s![1]
            bool? b = true
            Console.WriteLine !b!
            Console.WriteLine y! != 6
            Box c = Box
            c.F = { int v => v * 2 }
            Console.WriteLine (c.F! 21)
            f = c.F!
            Console.WriteLine (f 4)
            struct Point { int a => int X = a }
            Point? p = Point 3
            q = p!
            q.X = 9
            Console.WriteLine p!.X
            Console.WriteLine q.X
            """ , "2" , "3" , "3" , "6" , "3" , "b" , "false" , "false" , "42" , "8" , "3" , "9");
    }

    [Theory]
    [InlineData("Node n = Node null 1\n\nConsole.WriteLine n.Next!.V")]
    [InlineData("int? n = null\n\nint m = n!")]
    [InlineData("string? s = null\n\nConsole.WriteLine s!.Length")]
    [InlineData("List<int>? xs = null\nf = { List<int>? a =>\n    return a!\n}\nConsole.WriteLine (f xs).Count")]
    public void NonNullOperatorError(string code)
    {
        var e = J.Throws<JyunoException>(node + code);
        Assert.Equal("null인 값을 썼습니다." , e.Message);
        J.Lines(node + "try {\n" + code + "\n} catch e { Console.WriteLine e.Message }" , "null인 값을 썼습니다.");
    }

    [Fact]
    public void ReturnOnlyInLoop()
    {
        J.Lines("""
            using Jyuno
            auto First { int[] xs =>
                for x in xs { return x }
                throw "빈 배열"
            }
            auto Forever { => while true { return "a" } }
            auto Again { => repeat 2 { return 1.5 }
                return 0.5
            }
            Console.WriteLine (First [7, 8])
            Console.WriteLine Forever
            Console.WriteLine Again
            """ , "7" , "a" , "1.5");
    }
}
