namespace Jyuno.Tests;

/// <summary>클래스, 구조체, 인터페이스 (2.0-preview.4)</summary>
public class ClassTests
{
    [Fact]
    public void ProposalExample()
    {
        // 처음 제안한 사용법 (Console.Write는 인자 하나)
        J.Lines("""
            class Animal { sound =>
                string Sound = sound
                void Play { Jyuno.Console.WriteLine Sound }
            }
            class Cat {
                base = Animal "meow"
                void Produce { Jyuno.Console.WriteLine "Cat: " + base.Sound }
            }

            c = Cat
            Animal a = c
            a.Play
            c.Produce
            b = a -> Cat
            Jyuno.Console.WriteLine b != null
            d = (Animal "woof") -> Cat
            Jyuno.Console.WriteLine d == null
            """ , "meow" , "Cat: meow" , "true" , "true");
    }

    [Fact]
    public void ClassMethodsAreVirtual()
    {
        J.Lines("""
            using Jyuno
            class Animal { name =>
                Name = name
                string Sound { return "..." }
                string Speak { return Name + ": " + Sound }
            }
            class Dog { name =>
                base = Animal name
                string Sound { return "woof" }
            }
            class Puppy { name =>
                base = Dog name
                string Sound { return base.Sound + "!" }
            }
            List<Animal> all = [Animal "a", Dog "d", Puppy "p"]
            for x in all {
                Console.WriteLine x.Speak
            }
            """ , "a: ..." , "d: woof" , "p: woof!");
    }

    [Fact]
    public void ThisAndFieldsByName()
    {
        J.Lines("""
            using Jyuno
            class Counter { start =>
                int Count = start
                Counter Add { int n =>
                    Count += n
                    this.Count += n
                    return this
                }
                void Reset { this.Count = 0 }
            }
            k = Counter 1
            (k.Add 2).Add 3
            Console.WriteLine k.Count
            k2 = k.Add 0
            Console.WriteLine k2 == k
            k.Reset
            Console.WriteLine k.Count
            """ , "11" , "true" , "0");
    }

    [Fact]
    public void ParentFieldsAndConstructorArguments()
    {
        J.Lines("""
            using Jyuno
            class Base { a, b =>
                A = a
                B = b
                Sum = a + b
            }
            class Child { c =>
                base = Base (c * 2) 1
                C = c
                Total = Sum + base.A + C
            }
            x = Child 5
            Console.WriteLine x
            Console.WriteLine x.Total
            """ , "Child { A = 10, B = 1, Sum = 11, C = 5, Total = 26 }" , "26");
    }

    [Fact]
    public void Interfaces()
    {
        J.Lines("""
            using Jyuno
            interface IShow { string Show }
            interface INamed { string Title }
            interface IPlayable {
                this IShow
                void Play { int times }
            }
            class Piano { name =>
                this IPlayable INamed
                string Name = name
                void Play { int times =>
                    repeat times { Console.WriteLine Name + " plays" }
                }
                string Show { return "Piano " + Name }
                string Title { return Name }
            }
            class Grand { name =>
                base = Piano name
                string Show { return "Grand " + base.Show }
            }
            IPlayable p = Grand "S"
            p.Play 2
            IShow s = p
            Console.WriteLine s.Show
            n = p -> INamed
            if n != null { Console.WriteLine n.Title }
            object o = p
            Console.WriteLine (o -> Grand) != null
            Console.WriteLine (o -> IShow) != null
            object t = "text"
            Console.WriteLine (t -> IShow) == null
            """ , "S plays" , "S plays" , "Grand Piano S" , "S" , "true" , "true" , "true");
    }

    [Fact]
    public void StructsAreCopied()
    {
        J.Lines("""
            using Jyuno
            struct Point { x, y =>
                X = x
                Y = y
                void Move { int dx, int dy =>
                    X += dx
                    Y += dy
                }
            }
            p = Point 1 2
            q = p
            q.Move 10 10
            Console.WriteLine p
            Console.WriteLine q
            xs = [p, q]
            for it in xs { it.Move 100 100 }
            Console.WriteLine xs
            v = xs[0]
            v.X = 7
            Console.WriteLine xs[0].X
            void Change { Point a => a.X = 99 }
            Change p
            Console.WriteLine p.X
            Point Get { return p }
            r = Get
            r.X = 50
            Console.WriteLine p.X
            """ , "Point { X = 1, Y = 2 }" , "Point { X = 11, Y = 12 }" ,
            "[Point { X = 1, Y = 2 }, Point { X = 11, Y = 12 }]" , "1" , "1" , "1");
    }

    [Fact]
    public void StructCopyIsShallow()
    {
        // 안의 구조체는 복사, 리스트와 클래스는 같은 것을 가리킴 (C#과 같음)
        J.Lines("""
            using Jyuno
            class Box { V = 0 }
            struct Inner { N = 1 }
            struct Outer {
                Inner In = Inner
                List<int> Items = [1]
                Box B = Box
            }
            a = Outer
            b = a
            b.In.N = 2
            b.Items.Add 2
            b.B.V = 3
            Console.WriteLine a
            Console.WriteLine b
            """ , "Outer { In = Inner { N = 1 }, Items = [1, 2], B = Box { V = 3 } }" ,
            "Outer { In = Inner { N = 2 }, Items = [1, 2], B = Box { V = 3 } }");
    }

    [Fact]
    public void StructEqualityAndClassReference()
    {
        J.Lines("""
            using Jyuno
            struct P { x => X = x }
            class C { x => X = x }
            Console.WriteLine (P 1) == (P 1)
            Console.WriteLine (P 1) != (P 2)
            Console.WriteLine (C 1) == (C 1)
            c = C 1
            d = c
            Console.WriteLine c == d
            Console.WriteLine (List.Contains [P 1, P 2] (P 2))
            """ , "true" , "true" , "false" , "true" , "true");
    }

    [Fact]
    public void StructUpcastSlices()
    {
        J.Lines("""
            using Jyuno
            struct P2 { x, y =>
                X = x
                Y = y
                int Sum { return X + Y }
            }
            struct P3 { x, y, z =>
                base = P2 x y
                Z = z
            }
            p = P3 1 2 3
            P2 flat = p
            flat.X = 100
            Console.WriteLine flat
            Console.WriteLine p
            Console.WriteLine p.Sum
            List<P2> xs = [p]
            Console.WriteLine xs
            """ , "P2 { X = 100, Y = 2 }" , "P3 { X = 1, Y = 2, Z = 3 }" , "3" , "[P2 { X = 1, Y = 2 }]");
    }

    [Fact]
    public void DefaultValues()
    {
        J.Lines("""
            using Jyuno
            struct S { int A ; string B ; List<int> C }
            class K { S Inner ; K? Next ; string Name }
            S s
            Console.WriteLine s
            k = K
            Console.WriteLine k
            K other
            Console.WriteLine other == null
            """ , "S { A = 0, B = , C = [] }" , "K { Inner = S { A = 0, B = , C = [] }, Next = null, Name =  }" , "true");
    }

    [Fact]
    public void NullableObjects()
    {
        J.Lines("""
            using Jyuno
            class Node { v =>
                Value = v
                Node? Next = null
            }
            n = Node 1
            n.Next = Node 2
            Console.WriteLine n.Next?.Value
            Console.WriteLine n.Next?.Next?.Value
            m = n.Next
            if m != null {
                m.Next = Node 3
            }
            Console.WriteLine n
            """ , "2" , "null" , "Node { Value = 1, Next = Node { Value = 2, Next = Node { Value = 3, Next = null } } }");
    }

    [Fact]
    public void LambdasAndFunctionFields()
    {
        J.Lines("""
            using Jyuno
            class Clicker {
                Count = 0
                OnClick = { n => Count += n }
                void Twice { f = { OnClick 1 } ; f ; f }
            }
            c = Clicker
            c.OnClick 5
            c.Twice
            Console.WriteLine c.Count
            auto Apply { x, f => return f x }
            Console.WriteLine (Apply c { Clicker k => k.Count * 2 })
            """ , "7" , "14");
    }

    [Fact]
    public void NamespacedTypes()
    {
        J.Lines("""
            using Jyuno
            namespace Geo {
                struct Vec { x, y =>
                    double X = x
                    double Y = y
                    Vec Add { Vec o => return Vec (X + o.X) (Y + o.Y) }
                }
            }
            v = Geo.Vec 1.0 2.0
            Geo.Vec w = v.Add (Geo.Vec 0.5 0.25)
            Console.WriteLine w
            """ , "Geo.Vec { X = 1.5, Y = 2.25 }");
    }

    [Fact]
    public void LockOnClass()
    {
        J.Lines("""
            class Account { Balance = 0 }
            a = Account
            lock a { a.Balance += 10 }
            Jyuno.Console.WriteLine a.Balance
            """ , "10");
    }

    [Fact]
    public void NullReceiverIsRuntimeError()
    {
        var e = J.Throws<JyunoException>("""
            class A { X = 1 ; void M { } }
            class H { A Item }
            h = H
            h.Item.M
            """);
        Assert.Contains("null" , e.Message);
        Assert.Equal(4 , e.Line);
        J.Throws<JyunoException>("""
            class A { X = 1 }
            class H { A Item }
            h = H
            x = h.Item.X
            """);
    }

    [Theory]
    [InlineData("struct A { void M { } }\nstruct B { base = A ; void M { } }" , "다시 정의할수 없습니다")]
    [InlineData("class A { void M { } }\nclass B { base = A ; int M { return 1 } }" , "반환 타입")]
    [InlineData("class A { void M { int x => } }\nclass B { base = A ; void M { string x => } }" , "매개변수가 부모")]
    [InlineData("interface I { void Go { int x } }\nclass C { this I }" , "메서드 'void Go { int x }'이(가) 없습니다")]
    [InlineData("interface I { void Go }\nx = I" , "인터페이스라서 만들수 없습니다")]
    [InlineData("struct A { X = 1 }\nstruct B { base = A }\nA a = B\nc = a -> B" , "구조체는 자식 타입으로 바꿀수 없습니다")]
    [InlineData("class A { X = 1 }\nclass B { X = 2 }\nz = A -> B" , "바꿀수 없습니다")]
    [InlineData("class A { X = 1 }\nclass B { X = 2 }\nz = (A) == (B)" , "비교할수 없습니다")]
    [InlineData("class A { x =>\n X = x\n base = A 1\n}" , "첫 문장")]
    [InlineData("struct S { X = 1 }\nclass C { base = S }" , "클래스는 클래스만 상속")]
    [InlineData("interface I { void Go }\nstruct S { this I }" , "'S'에 인터페이스 'I'의 메서드 'void Go'이(가) 없습니다.")]
    [InlineData("class A { base = B }\nclass B { base = A }" , "자기 자신으로 돌아옵니다")]
    [InlineData("struct T { T Inner }" , "필드로 자기 자신을 가집니다")]
    [InlineData("struct S { X = 1 ; void M { f = { X += 1 } } }" , "람다에서는 this")]
    [InlineData("struct S { X = 1 }\nxs = [S]\nxs[0].X = 5" , "필드를 바로 바꿀수 없습니다")]
    [InlineData("class A { void M { } }\nf = :A" , "함수 값으로 쓸수 없습니다")]
    [InlineData("x = this" , "this는 클래스와 구조체의")]
    [InlineData("class A { X = 1 }\nA? a = null\nb = a.X" , "null일수 있는 값")]
    [InlineData("class A { Name = \"a\" ; void Name { } }" , "이미 필드 이름")]
    [InlineData("class A { X = 1 }\nstruct S { X = 1 }\nlock S { }" , "lock의 대상")]
    public void CompileErrors(string code , string message) => J.CompileErrorContains(code , message);
}
