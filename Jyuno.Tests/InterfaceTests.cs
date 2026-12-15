namespace Jyuno.Tests;

/// <summary>구조체의 인터페이스 구현, 인터페이스의 프로퍼티, 메서드를 함수 값으로 (네 실행 방식 모두)</summary>
public class InterfaceTests
{
    const string shapes = """
        using Jyuno
        interface IShape {
            double Area
            void Grow { double k }
        }
        struct Sq { double s =>
            this IShape
            S = s
            double Area { return S * S }
            void Grow { double k => S = S * k }
        }
        class Circle { double r =>
            this IShape
            R = r
            double Area { return 3.0 * R * R }
            void Grow { double k => R = R * k }
        }

        """;

    [Fact]
    public void StructImplementsInterface()
    {
        J.Lines(shapes + """
            List<IShape> list = [Sq 2.0, Circle 1.0]
            for s in list { Console.WriteLine s.Area }
            IShape three = Sq 3.0
            Console.WriteLine three.Area
            """ , "4" , "3" , "9");
    }

    [Fact]
    public void PuttingAStructIntoAnInterfaceCopiesIt()
    {
        // C#의 박싱처럼: 인터페이스에 넣으면 복사본, 인터페이스끼리는 같은 상자, 꺼내면(->) 다시 복사본
        J.Lines(shapes + """
            Sq q = Sq 2.0
            IShape a = q
            a.Grow 2.0
            Console.WriteLine q.S
            Console.WriteLine a.Area
            IShape b = a
            b.Grow 10.0
            Console.WriteLine a.Area
            Sq back = (a -> Sq) ?? (Sq 0.0)
            back.Grow 0.5
            Console.WriteLine back.S
            Console.WriteLine a.Area
            List<IShape> list = [q]
            q.Grow 3.0
            Console.WriteLine list[0].Area
            """ , "2" , "16" , "1600" , "20" , "1600" , "4");
    }

    [Fact]
    public void StructsKeepTheirOwnMethodsDirect()
    {
        // 구조체 변수로 부르면 그대로, 인터페이스로 부르면 상자의 값에서
        J.Lines(shapes + """
            Sq q = Sq 1.0
            q.Grow 5.0
            Console.WriteLine q.Area
            IShape i = q
            Console.WriteLine ((i -> Sq) != null)
            Console.WriteLine ((i -> Circle) != null)
            """ , "25" , "true" , "false");
    }

    [Fact]
    public void StructChildInheritsInterface()
    {
        J.Lines("""
            using Jyuno
            interface INamed { string Name }
            struct A {
                this INamed
                string Name { return "a" }
            }
            struct B {
                base = A
                int Extra = 1
            }
            INamed n = B
            Console.WriteLine n.Name
            """ , "a");
    }

    [Fact]
    public void InterfaceProperties()
    {
        J.Lines("""
            using Jyuno
            interface INamed {
                string Name, get
            }
            interface ICounter {
                this INamed
                int Count, get, set
                void Bump
            }
            class Box { string label =>
                this ICounter
                private int c = 0
                private string l = label
                string Name, get { return "box " + l }
                int Count, get { return c }, set { v => c = v }
                void Bump { c += 1 }
            }
            struct Tally {
                this ICounter
                private int c = 0
                string Name, get { return "tally" }
                int Count, get { return c }, set { v => c = v }
                void Bump { c += 10 }
            }
            List<ICounter> cs = [Box "a", Tally]
            for x in cs {
                x.Bump
                x.Count = x.Count + 5
                x.Count += 1
                Console.WriteLine x.Name + " " + x.Count
            }
            INamed n = cs[1]
            Console.WriteLine n.Name
            """ , "box a 7" , "tally 16" , "tally");
    }

    [Fact]
    public void ReadOnlyInterfacePropertyCanBeImplementedWithASetter()
    {
        J.Lines("""
            using Jyuno
            interface IHas { int Value, get }
            class A {
                this IHas
                private int v = 3
                int Value, get { return v }, set { x => v = x }
            }
            A a = A
            a.Value = 9
            IHas h = a
            Console.WriteLine h.Value
            """ , "9");
    }

    [Theory]
    [InlineData("interface I { int P, get }\nI i\ni.P = 1" , "읽기 전용")]
    [InlineData("interface I { int P, get, set }\nclass A {\n    this I\n    int P, get { return 1 }\n}" , "'A'에 인터페이스 'I'의 프로퍼티 'int P'의 set이 없습니다.")]
    [InlineData("interface I {\n    int P, get\n    int P, get\n}" , "'P'이(가) 이미 있습니다.")]
    [InlineData("class A { void M { } }\nA a = A\nf = :a.Nope" , "'A'에 메서드 'Nope'이(가) 없습니다.")]
    [InlineData("class A {\n    int P, get { return 1 }\n}\nA a = A\nf = :a.P" , "프로퍼티라서 함수 값으로 쓸수 없습니다")]
    [InlineData("class A { void M { x => } }\nA a = A\nf = :a.M" , "매개변수에 타입이 없어서")]
    [InlineData("class A { void M { } }\nA? a = null\nf = :a.M" , "null일수 있는 값의 메서드는")]
    public void CompileErrors(string code , string message) => J.CompileErrorContains(code , message);

    [Fact]
    public void MethodValuesCaptureTheReceiver()
    {
        J.Lines("""
            using Jyuno
            struct P { int x =>
                X = x
                void Move { int d => X += d }
                int Get { return X }
                Func<int> Getter { return :Get }
            }
            class C { int x =>
                X = x
                int Add { int a, int b => return X + a + b }
                void Inc { X += 1 }
            }
            P p = P 1
            mv = :p.Move
            get = :p.Get
            mv 10
            mv 5
            Console.WriteLine p.X
            Console.WriteLine get
            p.Move 100
            Console.WriteLine get
            g2 = p.Getter
            Console.WriteLine g2
            C o = C 1
            add = :o.Add
            inc = :o.Inc
            inc
            o = C 100
            Console.WriteLine (add 2 3)
            List<Func<int, int, int>> fs = [:add, { a, b => a * b }]
            for f in fs { Console.WriteLine (f 4 5) }
            """ , "1" , "1" , "1" , "101" , "7" , "11" , "20");
    }

    [Fact]
    public void MethodValuesAreVirtualAndWorkThroughInterfaces()
    {
        J.Lines(shapes + """
            class Big {
                base = Circle 1.0
                double Area { return 1000.0 }
            }
            Circle c = Big
            IShape s = Sq 2.0
            List<Func<double>> fs = [:c.Area, :s.Area]
            for f in fs { Console.WriteLine f }
            Func<double, void> grow = :s.Grow
            grow 3.0
            Console.WriteLine s.Area
            """ , "1000" , "4" , "36");
    }

    [Fact]
    public void GenericMethodValueTakesTheTypeFromTheContext()
    {
        J.Lines("""
            using Jyuno
            class A { auto Twice { x => return x + x } }
            A a = A
            Func<int, int> f = :a.Twice
            Console.WriteLine (f 21)
            Console.WriteLine (Array.Map [1, 2] :a.Twice)
            """ , "42" , "[2, 4]");
    }

    [Fact]
    public void UndefinedReceiverOfMethodValueIsReportedOnce()
    {
        var e = J.CompileError("using Jyuno\nf = :nope.Move\n");
        Assert.Single(e.Errors , d => d.Message.Contains("'nope'"));
    }
}
