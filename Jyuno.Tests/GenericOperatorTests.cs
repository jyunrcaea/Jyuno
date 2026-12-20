namespace Jyuno.Tests;

/// <summary>제네릭 타입 안의 연산자 오버로드: 닫힌 타입마다 등록 (네 실행 방식 모두)</summary>
public class GenericOperatorTests
{
    [Fact]
    public void OperatorsOfClosedTypes()
    {
        J.Lines("""
            using Jyuno
            struct Vec<INumber T> { T x, T y =>
                X = x
                Y = y
                Vec<T> operator+ { Vec<T> a, Vec<T> b => Vec (a.X + b.X) (a.Y + b.Y) }
                Vec<T> operator* { Vec<T> a, T k => Vec (a.X * k) (a.Y * k) }
                Vec<T> operator- { Vec<T> a => Vec (-a.X) (-a.Y) }
                bool operator== { Vec<T> a, Vec<T> b => a.X == b.X && a.Y == b.Y }
                bool operator!= { Vec<T> a, Vec<T> b => !(a == b) }
                string Show { return "(" + X + ", " + Y + ")" }
            }
            a = Vec<int> 1 2
            b = Vec<int> 3 4
            Console.WriteLine (a + b).Show
            Console.WriteLine (a * 3).Show
            Console.WriteLine (-a).Show
            Console.WriteLine (a == (Vec<int> 1 2))
            Console.WriteLine (a != b)
            c = Vec 0.5 1.5
            Console.WriteLine (c + c * 2.0).Show
            """ , "(4, 6)" , "(3, 6)" , "(-1, -2)" , "true" , "true" , "(1.5, 4.5)");
    }

    [Fact]
    public void OperatorInGenericFunctionAndClass()
    {
        // 제네릭 함수 안에서도 닫힌 타입의 연산자를 씀
        J.Lines("""
            using Jyuno
            class Money<T> { T amount, string cur =>
                Amount = amount
                Cur = cur
                Money<T> operator+ { Money<T> a, Money<T> b => Money (a.Amount + b.Amount) a.Cur }
                bool operator< { Money<T> a, Money<T> b => a.Amount < b.Amount }
                bool operator> { Money<T> a, Money<T> b => a.Amount > b.Amount }
            }
            M Total<M> { List<M> xs =>
                t = xs[0]
                for x in xs[1..] { t = t + x }
                return t
            }
            List<Money<int>> ms = [Money 5 "won", Money 7 "won", Money 1 "won"]
            Console.WriteLine (Total ms).Amount
            Console.WriteLine (ms[0] < ms[1])
            List<Money<double>> ds = [Money 0.5 "usd", Money 0.25 "usd"]
            Console.WriteLine (Total ds).Amount
            """ , "13" , "true" , "0.75");
    }

    [Fact]
    public void DifferentClosedTypesDoNotMix()
    {
        J.CompileErrorContains("""
            struct Vec<T> { T x =>
                X = x
                Vec<T> operator+ { Vec<T> a, Vec<T> b => Vec (a.X + b.X) }
            }
            a = Vec<int> 1
            b = Vec<string> "s"
            c = a + b
            """ , "'+'");
    }

    [Fact]
    public void OneOperandMustBeTheTypeItself()
    {
        J.CompileErrorContains("""
            struct Vec<T> { T x =>
                X = x
                Vec<int> operator+ { Vec<int> a, Vec<int> b => a }
            }
            """ , "매개변수 하나가 그 타입 자신(Vec<T>)이어야 합니다");
        J.CompileErrorContains("""
            class Pair<A, B> { A a, B b =>
                First = a
                Pair<A, B> operator+ { Pair<B, A> p, int n => this }
            }
            """ , "그 타입 자신(Pair<A, B>)이어야 합니다");
    }
}
