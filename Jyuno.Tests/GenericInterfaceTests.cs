namespace Jyuno.Tests;

/// <summary>제네릭 인터페이스: 타입 인자마다 닫은 인터페이스, 구현, 제약 (네 실행 방식 모두)</summary>
public class GenericInterfaceTests
{
    [Fact]
    public void ClassImplementsClosedInterface()
    {
        J.Lines("""
            using Jyuno
            interface IBox<T> {
                T Get
                void Put { T v }
                int Count, get
            }
            class IntBox { this IBox<int>
                V = 0
                N = 0
                int Get { return V }
                void Put { int v =>
                    V = v
                    N += 1
                }
                int Count, get { return N }
            }
            IBox<int> b = IntBox
            b.Put 5
            b.Put 7
            Console.WriteLine b.Get
            Console.WriteLine b.Count
            """ , "7" , "2");
    }

    [Fact]
    public void ClosedInterfacesWithDifferentArgumentsAreDifferent()
    {
        J.Lines("""
            using Jyuno
            interface IShow<T> { string Show { T v } }
            class Words { this IShow<string>
                string Show { string v => "str " + v }
            }
            IShow<string> w = Words
            Console.WriteLine (w.Show "a")
            object o = Words
            Console.WriteLine ((o -> IShow<string>) != null)
            Console.WriteLine ((o -> IShow<int>) != null)
            """ , "str a" , "true" , "false");
    }

    [Fact]
    public void OneMethodCannotImplementTwoClosedInterfaces()
    {
        // 메서드는 이름마다 하나라서 IShow<int>와 IShow<string>을 함께 구현할수 없음
        J.CompileErrorContains("""
            interface IShow<T> { string Show { T v } }
            class Both { this IShow<int> IShow<string>
                string Show { int v => "int " + v }
            }
            """ , "인터페이스 'IShow<string>'의 메서드 'string Show { string v }'와(과) 매개변수가 다릅니다");
    }

    [Fact]
    public void GenericTypeImplementsGenericInterface()
    {
        // 제네릭 타입을 닫을 때 구현하는 인터페이스도 같은 타입 인자로 닫음
        J.Lines("""
            using Jyuno
            interface ISource<T> { T Next }
            class Counter<T> { T start, T step =>
                Cur = start
                Step = step
                T Next {
                    r = Cur
                    Cur = Cur + Step
                    return r
                }
                this ISource<T>
            }
            T Take3<T> { ISource<T> s => s.Next + s.Next + s.Next }
            Console.WriteLine (Take3 (Counter<int> 1 2))
            Console.WriteLine (Take3 (Counter<double> 0.5 0.25))
            ISource<string> s = Counter "a" "b"
            Console.WriteLine s.Next
            Console.WriteLine s.Next
            """ , "9" , "2.25" , "a" , "ab");
    }

    [Fact]
    public void StructImplementsGenericInterface()
    {
        J.Lines("""
            using Jyuno
            interface IEq<T> { bool Same { T other } }
            struct P { int x, int y =>
                X = x
                Y = y
                this IEq<P>
                bool Same { P o => X == o.X && Y == o.Y }
            }
            bool AllSame<IEq<T> T> { T[] xs =>
                for x in xs { if !(x.Same xs[0]) { return false } }
                return true
            }
            Console.WriteLine (AllSame [P 1 2, P 1 2])
            Console.WriteLine (AllSame [P 1 2, P 2 1])
            IEq<P> e = P 3 4
            Console.WriteLine (e.Same (P 3 4))
            """ , "true" , "false" , "true");
    }

    [Fact]
    public void InterfaceInheritsClosedInterface()
    {
        J.Lines("""
            using Jyuno
            interface IGet<T> { T Get }
            interface IPair<A, B> { this IGet<A>
                B Second
            }
            interface INamed { this IGet<string> }
            class Kv { this IPair<string, int> INamed
                string Get { return "k" }
                int Second { return 3 }
            }
            IPair<string, int> p = Kv
            Console.WriteLine (p.Get + p.Second)
            IGet<string> g = p
            Console.WriteLine g.Get
            INamed n = Kv
            Console.WriteLine n.Get
            """ , "k3" , "k" , "k");
    }

    [Fact]
    public void SelfReferencingConstraint()
    {
        J.Lines("""
            using Jyuno
            interface IOrder<T> { int Cmp { T other } }
            class Ver { int n =>
                N = n
                this IOrder<Ver>
                int Cmp { Ver o => N - o.N }
            }
            T Biggest<IOrder<T> T> { List<T> xs =>
                best = xs[0]
                for x in xs { if (x.Cmp best) > 0 { best = x } }
                return best
            }
            Console.WriteLine (Biggest [Ver 3, Ver 9, Ver 4]).N
            """ , "9");
    }

    [Fact]
    public void ConstraintNotSatisfied()
    {
        J.CompileErrorContains("""
            using Jyuno
            interface IOrder<T> { int Cmp { T other } }
            class A { this IOrder<int>
                int Cmp { int o => 0 }
            }
            T Biggest<IOrder<T> T> { T x => x }
            Biggest A
            """ , "제약 'IOrder<T>'을(를) 만족하지 않음");
    }

    [Fact]
    public void MissingMethodOfClosedInterface()
    {
        J.CompileErrorContains("""
            using Jyuno
            interface IBox<T> { T Get }
            class B { this IBox<int>
                string Get { return "x" }
            }
            """ , "인터페이스 'IBox<int>'의 메서드('int')와 다릅니다");
    }

    [Fact]
    public void GenericMethodInInterfaceIsAnError()
    {
        J.CompileErrorContains("""
            interface IMap { U Map<U> { int x } }
            """ , "인터페이스 안에는 제네릭 메서드를 선언할수 없습니다");
    }

    [Fact]
    public void TypeArgumentsAreRequired()
    {
        J.CompileErrorContains("""
            interface IBox<T> { T Get }
            class B { this IBox
                int Get { return 1 }
            }
            """ , "타입 인자가 필요합니다");
        J.CompileErrorContains("""
            interface IShow { string Show }
            class B { this IShow<int>
                string Show { return "" }
            }
            """ , "제네릭 인터페이스가 아니라서 타입 인자를 쓸수 없습니다");
    }

    [Fact]
    public void InheritanceThatNeverEnds()
    {
        J.CompileErrorContains("""
            interface IA<T> { this IA<List<T>> }
            class C { this IA<int> }
            """ , "끝나지 않습니다");
    }

    [Fact]
    public void ConstraintsMayNameInterfacesDeclaredLater()
    {
        J.Lines("""
            using Jyuno
            using Geo
            class Keep<IShow T> { T x => X = x }
            class Area<IShape<T> T> { T x => X = x }
            interface IShow { string Show }
            class A { this IShow
                string Show { return "a" }
            }
            namespace Geo { interface IShape<T> { int Size } }
            class Sq { this IShape<Sq>
                int Size { return 9 }
            }
            k = Keep A
            Console.WriteLine k.X.Show
            s = Area Sq
            Console.WriteLine s.X.Size
            """ , "a" , "9");
        J.CompileErrorContains("class C<INope T> { T x => X = x }" , "제약 'INope'을(를) 알수 없습니다");
    }

    [Fact]
    public void NamespacedGenericTypeDeclarations()
    {
        J.Lines("""
            using Jyuno
            namespace Geo {
                interface IGet<T> { T Get }
                class Box<T> { T v => V = v }
            }
            class Four { this Geo.IGet<int>
                int Get { return 4 }
            }
            Geo.IGet<int> g = Four
            Geo.Box<string> b = Geo.Box "x"
            Geo.Box<int> Make { int n => return Geo.Box n }
            Console.WriteLine g.Get
            Console.WriteLine b.V
            Console.WriteLine (Make 3).V
            """ , "4" , "x" , "3");
    }

    [Theory]
    [InlineData("V<List<T>> Wrap { return V [X] }")]
    [InlineData("V<Func<T, T>> Wrap { return default }")]
    [InlineData("V<List<T>>? Next = null")]
    [InlineData("""
        V<List<T>> A { return V [X] }
            V<T[]> B { return V [X] }
        """)]
    public void ClosingThatNeverEndsIsAnError(string member)
    {
        // 닫을 때마다 더 큰 타입으로 자기 자신을 다시 닫음: 멈추지 않는 대신 오류 하나
        var e = J.CompileError($$"""
            class V<T> { T x =>
                X = x
                {{member}}
            }
            v = V 1
            """);
        Assert.Single(e.Errors , d => d.Message.Contains("끝나지 않습니다"));
    }
}
