namespace Jyuno.Tests;

/// <summary>최적화가 결과를 바꾸지 않는지: 모든 실행 방식의 출력, 오류 메시지, 줄 번호가 같아야 함</summary>
public class OptimizationTests
{
    /// <summary>지역 변수가 많은 제네릭 함수의 int와 long (Native JS가 모양이 같은 함수를 합칠 때 $.i32와 $.i64를 지역 변수 이름으로 보던 문제)</summary>
    [Theory]
    [InlineData(5)]
    [InlineData(34)]
    [InlineData(70)]
    public void GenericInstancesWithManyLocals(int locals)
    {
        string body = string.Concat(Enumerable.Range(0 , locals).Select(i => $"    T v{i} = a\n"));
        J.Lines($"using Jyuno\nT F<T> {{ T a, T b =>\n{body}    return v{locals - 1} / b\n}}\n" + """
            int p = 7
            int q = 2
            Console.WriteLine (F p q)
            long x = 9000000000000000000
            long y = 7
            Console.WriteLine (F x y)
            """ , "3" , "1285714285714285714");
    }

    /// <summary>생성자가 실행 위치를 옮긴 뒤 같은 문장에서 오류가 나면 그 문장의 줄</summary>
    [Fact]
    public void LineAfterConstructorInSameStatement()
    {
        var e = J.Throws<JyunoException>("""
            using Jyuno
            class A { int v =>
                X = 0

                X = 10 / v
            }
            int zero = 0
            int F { A a, int k => return a.X / k }
            int r = F (A 5) 1

            r = (A 2).X + 1 / zero
            """);
        Assert.Equal(11 , e.Line);
    }

    /// <summary>호출이 끝난 뒤 같은 문장에서 난 오류의 줄 (문장이 여러 줄이어도 문장의 줄)</summary>
    [Fact]
    public void LineAfterCallInSameStatement()
    {
        var e = J.Throws<JyunoException>("""
            using Jyuno
            int[] xs = [1, 2, 3]
            int At { int i =>
                int k = xs[i]
                return k
            }
            Console.WriteLine (At 1)

            int r = (At 2) + xs[(At 2)]
            """);
        Assert.Equal(9 , e.Line);
    }

    /// <summary>상수를 상수 0으로 나누면 실행할 때 오류 (만든 C# 코드가 컴파일 오류가 아니어야 함)</summary>
    [Theory]
    [InlineData("5 / 0")]
    [InlineData("5 % 0")]
    [InlineData("5L / 0L")]
    public void ConstantDivisionByZero(string expression) =>
        J.Throws<JyunoException>($"using Jyuno\nConsole.WriteLine 1\nConsole.WriteLine ({expression})");

    /// <summary>구조체를 복사하지 않고 넘겨도 값이 섞이지 않음</summary>
    [Fact]
    public void StructValuesStaySeparate() => J.Lines("""
        using Jyuno
        struct P { int X = 0 ; int Y = 0 ; void Move { X += 1 } }
        int Read { P p => return p.X + p.Y }
        int Change { P p => p.X = 100 ; return p.X }
        P Same { P p => return p }
        P Later { P p =>
            P q = p
            p.X = 5
            return q
        }
        P a = P
        a.X = 1
        P b = a
        b.X = 2
        Console.WriteLine ("" + a.X + " " + b.X + " " + (Read a) + " " + (Change a) + " " + a.X)
        P c = Same a
        c.X = 9
        Console.WriteLine ("" + a.X + " " + c.X + " " + (Later a).X + " " + a.X)
        List<P> ps = []
        for i in Array.Range 3 {
            a.X = i * 10
            List.Add ps a
        }
        a.Move
        Console.WriteLine ("" + ps[0].X + " " + ps[1].X + " " + ps[2].X + " " + a.X)
        P d = ps[1]
        d.X = 77
        Console.WriteLine ("" + ps[1].X + " " + d.X)
        """ , "1 2 1 100 1" , "1 9 1 1" , "0 10 20 21" , "10 77");

    /// <summary>함수가 읽는 동안 원래 변수가 바뀌면 복사한 값을 읽음</summary>
    [Fact]
    public void StructArgumentIsCopiedWhenSourceChanges() => J.Lines("""
        using Jyuno
        struct P { int X = 0 }
        P shared = P
        shared.X = 1
        void Touch { shared.X = 50 }
        int Read { P p =>
            Touch
            return p.X
        }
        Console.WriteLine (Read shared)
        Console.WriteLine shared.X
        """ , "1" , "50");

    /// <summary>반복문의 변수를 다음 바퀴에서 다시 쓰면 옮기지 않고 복사</summary>
    [Fact]
    public void StructInLoopIsNotMoved() => J.Lines("""
        using Jyuno
        struct P { int X = 0 }
        P last = P
        List<P> all = []
        for i in Array.Range 3 {
            last.X += 1
            List.Add all last
        }
        Console.WriteLine ("" + all[0].X + " " + all[1].X + " " + all[2].X)
        """ , "1 2 3");

    /// <summary>최상위 변수를 함수가 바꾸면 최상위 코드도 바뀐 값을 읽음</summary>
    [Fact]
    public void GlobalsSharedWithFunctions() => J.Lines("""
        using Jyuno
        int count = 0
        int only = 0
        void Up { count += 1 }
        while count < 5 {
            Up
            only += count
        }
        f = { int x => return x + only }
        only = 100
        Console.WriteLine ("" + count + " " + only + " " + (f 1))
        """ , "5 100 101");
}
