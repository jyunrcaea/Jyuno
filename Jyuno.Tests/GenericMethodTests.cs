namespace Jyuno.Tests;

/// <summary>타입 안의 제네릭 메서드: 닫힌 타입과 메서드의 타입 인자마다 인스턴스 (네 실행 방식 모두)</summary>
public class GenericMethodTests
{
    [Fact]
    public void MethodOfGenericType()
    {
        J.Lines("""
            using Jyuno
            class Box<T> { T v =>
                V = v
                Box<U> Map<U> { Func<T, U> f => Box (f V) }
                U Fold<U> { U seed, Func<U, T, U> f => f seed V }
            }
            b = Box 20
            s = b.Map { x => "#" + x }
            Console.WriteLine s.V
            Console.WriteLine (b.Map { x => x * 1.5 }).V
            Console.WriteLine (b.Fold "n=" { acc, x => acc + x })
            Console.WriteLine (b.Map<string> { x => "" + x }).V
            """ , "#20" , "30" , "n=20" , "20");
    }

    [Fact]
    public void MethodOfPlainClassAndStruct()
    {
        J.Lines("""
            using Jyuno
            class Store {
                Items = List<string>.New
                void Add<T> { T x => Items.Add ("" + x) }
                T Pick<T> { T a, T b => Items.Count % 2 == 0 ? a : b }
            }
            st = Store
            st.Add 1
            st.Add 2.5
            st.Add true
            Console.WriteLine st.Items
            Console.WriteLine (st.Pick "a" "b")
            struct Acc { int n =>
                N = n
                void Bump<INumber T> { T by => N += (int)by }
            }
            a = Acc 1
            a.Bump 2
            a.Bump 3.9
            Console.WriteLine a.N
            """ , "[1, 2.5, true]" , "b" , "6");
    }

    [Fact]
    public void ThisAndOtherMembersInside()
    {
        J.Lines("""
            using Jyuno
            class Bag<T> {
                Items = List<T>.New
                void Add { T x => Items.Add x }
                List<U> Select<U> { Func<T, U> f =>
                    List<U> r = List.New
                    for x in Items { r.Add (f x) }
                    return r
                }
                int CountWhere<U> { Func<T, U> key, U want =>
                    n = 0
                    for v in Select :key { if v == want { n += 1 } }
                    return n
                }
            }
            b = Bag<int>
            b.Add 1
            b.Add 2
            b.Add 3
            Console.WriteLine (b.Select { x => x * x })
            Console.WriteLine (b.CountWhere { x => x % 2 == 1 } true)
            """ , "[1, 4, 9]" , "2");
    }

    [Fact]
    public void FunctionValueOfGenericMethod()
    {
        J.Lines("""
            using Jyuno
            class Fmt { string p =>
                P = p
                string Show<T> { T x => P + x }
            }
            f = Fmt "> "
            g = :f.Show<int>
            Console.WriteLine (g 5)
            Func<double, string> h = :f.Show
            Console.WriteLine (h 1.5)
            """ , "> 5" , "> 1.5");
    }

    [Fact]
    public void NamespacedGenericFunctionWithTypeArguments()
    {
        // 멤버 이름에 붙은 타입 인자를 읽으므로 'Geo.Max<int>'도 됨
        J.Lines("""
            using Jyuno
            namespace Geo {
                T Max<INumber T> { T a, T b => a > b ? a : b }
            }
            Console.WriteLine (Geo.Max<int> 3 9)
            f = :Geo.Max<double>
            Console.WriteLine (f 1 2)
            namespace Geo {
                class Box<T> { T v => V = v }
            }
            class IntBox { int v => base = Geo.Box<int> v }
            Console.WriteLine (IntBox 4).V
            """ , "9" , "2" , "4");
    }

    [Fact]
    public void Errors()
    {
        J.CompileErrorContains("""
            class Box<T> { T v =>
                V = v
                T Same<T> { T x => x }
            }
            """ , "타입 매개변수 'T'이(가) 타입 'Box'의 타입 매개변수와 이름이 같습니다");
        J.CompileErrorContains("""
            class C { U Get<U> { x => x } }
            """ , "제네릭 메서드의 매개변수에는 타입을 적어야 합니다");
        J.CompileErrorContains("""
            class A { U Id<U> { U x => x } }
            class B { base = A
                U Id<U> { U x => x }
            }
            """ , "제네릭 메서드는 가상 함수가 아니라서 다시 정의할수 없습니다");
        J.CompileErrorContains("""
            class A { int Plain { int x => x } }
            a = A
            y = a.Plain<int> 3
            """ , "제네릭 메서드가 아니라서 타입 인자를 쓸수 없습니다");
        J.CompileErrorContains("""
            class A { U Make<U> { int n => default } }
            a = A
            y = a.Make 3
            """ , "타입 인자 'U'을(를) 추론할수 없습니다");
        J.CompileErrorContains("""
            class A { U Id<U> { U x => x } }
            a = A
            f = :a.Id
            """ , "제네릭 메서드 'Id'의 함수 값은 타입 인자를 적거나");
        J.CompileErrorContains("""
            interface IShow { string Show { int x } }
            class A { this IShow
                string Show<U> { U x => "" }
            }
            """ , "매개변수가 다릅니다");
    }

    [Fact]
    public void BaseAndInheritedGenericMethods()
    {
        J.Lines("""
            using Jyuno
            class A { U Id<U> { U x => x } }
            class B { base = A
                string Both { return (base.Id<string> "b") + (Id<string> "c") + (base.Id "d") }
            }
            struct P { int x =>
                X = x
                void Add<INumber U> { U d => X += (int)d }
            }
            struct Q { int x => base = P x
                Y = 1
            }
            b = B
            Console.WriteLine b.Both
            q = Q 1
            q.Add 4
            Console.WriteLine (q.X + q.Y)
            class E { int None<U> {
                List<U> r = List.New
                return r.Count
            } }
            e = E
            Console.WriteLine e.None<string>
            """ , "bcd" , "6" , "0");
        J.CompileErrorContains("""
            class A { U Id<U> { U x => x } }
            class B { base = A
                string T { return base.Id<int, int> "b" }
            }
            """ , "타입 인자 1개가 필요합니다");
    }

    [Fact]
    public void MethodConstraintMayNameInterfaceDeclaredLater()
    {
        J.Lines("""
            using Jyuno
            class C { string S<IShow T> { T x => x.Show } }
            interface IShow { string Show }
            class A { this IShow
                string Show { return "a" }
            }
            c = C
            Console.WriteLine (c.S A)
            """ , "a");
    }

    [Theory]
    [InlineData("y = c.F<int>")]
    [InlineData("y = c.G<int> 3")]
    [InlineData("y = c.P<int>")]
    [InlineData("y = :c.G<int>")]
    [InlineData("List<int> xs = [1]\nxs.Add<string> 3")]
    [InlineData("s = \"a\"\ny = s.Length<int>")]
    [InlineData("n = 1\ny = n<int>")]
    [InlineData("int Plain { int x => x }\ny = :Plain<int>")]
    [InlineData("class D { base = C\n int T { return base.F<int> }\n}")]
    public void TypeArgumentsOnNonGenericNamesAreErrors(string use)
    {
        // 적은 타입 인자를 조용히 무시하지 않음
        J.CompileErrorContains("""
            using Jyuno
            class C {
                F = 1
                Func<int, int> G = { x => x }
                int P, get { return 1 }
            }
            c = C

            """ + use , "제네릭 함수나 타입이 아니라서 타입 인자를 쓸수 없습니다");
    }
}
