namespace Jyuno.Tests;

/// <summary>제네릭 상속: 제네릭 부모 base = Box&lt;T&gt;, 제네릭이 아닌 타입의 닫힌 부모 base = Box&lt;int&gt; (네 실행 방식 모두)</summary>
public class GenericInheritanceTests
{
    [Fact]
    public void NonGenericChildOfClosedParent()
    {
        J.Lines("""
            using Jyuno
            class Box<T> { T v =>
                V = v
                T Get { return V }
                string Show { return "Box(" + V + ")" }
            }
            class IntBox { int v =>
                base = Box<int> v
                int Twice { return V * 2 }
                string Show { return "IntBox(" + V + ")" }
            }
            b = IntBox 21
            Console.WriteLine b.Twice
            Console.WriteLine b.Get
            Box<int> p = b
            Console.WriteLine p.Show
            Console.WriteLine p.Get
            """ , "42" , "21" , "IntBox(21)" , "21");
    }

    [Fact]
    public void GenericChildOfGenericParent()
    {
        J.Lines("""
            using Jyuno
            class Node<T> { T v =>
                Value = v
                string Describe { return "node " + Value }
            }
            class Named<T> { string name, T v =>
                base = Node<T> v
                Name = name
                string Describe { return Name + "=" + Value }
            }
            class Pair<A, B> { A a, B b =>
                base = Named<B> ("" + a) b
            }
            Node<double> n = Named "pi" 3.5
            Console.WriteLine n.Describe
            Console.WriteLine (Named<int> "x" 1).Value
            Node<bool> q = Pair 7 true
            Console.WriteLine q.Describe
            """ , "pi=3.5" , "1" , "7=true");
    }

    [Fact]
    public void StructInheritsClosedStruct()
    {
        J.Lines("""
            using Jyuno
            struct Pt<T> { T x, T y =>
                X = x
                Y = y
                T Sum { return X + Y }
            }
            struct Pt3 { int x, int y, int z =>
                base = Pt<int> x y
                Z = z
            }
            p = Pt3 1 2 3
            Console.WriteLine (p.Sum + p.Z)
            Pt<int> flat = p
            Console.WriteLine flat.Sum
            """ , "6" , "3");
    }

    [Fact]
    public void InferenceThroughParent()
    {
        // Box<T> 매개변수에 자식 IntBox를 넘기면 부모의 타입 인자로 T를 정함
        J.Lines("""
            using Jyuno
            class Box<T> { T v =>
                V = v
            }
            class IntBox { int v =>
                base = Box<int> v
            }
            class Labeled<T> { T v =>
                base = Box<T> v
            }
            T Open<T> { Box<T> b => b.V }
            Console.WriteLine (Open (IntBox 5))
            Console.WriteLine (Open (Labeled "s"))
            """ , "5" , "s");
    }

    [Fact]
    public void ParentInterfacesAreClosedToo()
    {
        J.Lines("""
            using Jyuno
            interface IGet<T> { T Get }
            class Box<T> { T v =>
                V = v
                this IGet<T>
                T Get { return V }
            }
            class Word { string s =>
                base = Box<string> s
            }
            IGet<string> g = Word "hi"
            Console.WriteLine g.Get
            """ , "hi");
    }

    [Fact]
    public void Errors()
    {
        J.CompileErrorContains("""
            class Box<T> { T v => V = v }
            class C { base = Box 1 }
            """ , "부모로 쓸 때 타입 인자를 적어야 합니다");
        J.CompileErrorContains("""
            class Plain { }
            class C { base = Plain<int> }
            """ , "제네릭 타입이 아니라서 타입 인자를 쓸수 없습니다");
        J.CompileErrorContains("""
            class A<T> { base = A<List<T>> }
            x = A<int>
            """ , "끝나지 않습니다");
        J.CompileErrorContains("""
            class A { base = B<int> }
            class B<T> { base = A }
            x = A
            """ , "자기 자신으로 돌아옵니다");
        J.CompileErrorContains("""
            class Box<INumber T> { T v => V = v }
            class C { base = Box<string> "a" }
            """ , "제약 'INumber'을(를) 만족하지 않음");
    }
}
