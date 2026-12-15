namespace Jyuno.Tests;

/// <summary>사용자 제네릭: 제네릭 함수와 타입, 제약, 타입 인자 추론과 적기 (네 실행 방식 모두)</summary>
public class GenericTests
{
    [Fact]
    public void GenericFunctionInfersTypeArguments()
    {
        J.Lines("""
            using Jyuno
            T Max<INumber T> { T a, T b => a > b ? a : b }
            Console.WriteLine (Max 1 2)
            Console.WriteLine (Max 2.5 1.0)
            int x = 5
            long y = 7
            Console.WriteLine (Max x y)
            Console.WriteLine (Max 1 2.5)
            T First<T> { T[] xs => xs[0] }
            Console.WriteLine (First ["a", "b"])
            """ , "2" , "2.5" , "7" , "2.5" , "a");
    }

    [Fact]
    public void ExplicitTypeArguments()
    {
        J.Lines("""
            using Jyuno
            T Max<INumber T> { T a, T b => a > b ? a : b }
            Console.WriteLine (Max<int> 3 9)
            Console.WriteLine (Max<double> 3 9)
            Console.WriteLine (Max<byte> 200 100)
            """ , "9" , "9" , "200");
    }

    [Fact]
    public void TypeArgumentsThatCannotBeInferredMustBeWritten()
    {
        J.CompileErrorContains("""
            using Jyuno
            List<T> Make<T> { int n =>
                List<T> list = List.New
                return list
            }
            x = Make 1
            """ , "타입 인자 'T'을(를) 추론할수 없습니다");
        J.Lines("""
            using Jyuno
            List<T> Make<T> { int n =>
                List<T> list = List.New
                return list
            }
            l = Make<string> 3
            l.Add "a"
            Console.WriteLine l.Count
            """ , "1");
    }

    [Fact]
    public void EachTypeArgumentIsCheckedSeparately()
    {
        // JIT처럼 타입 인자마다 본문을 따로 검사함 (auto 함수와 같음): + 는 숫자면 더하기, string이면 잇기
        J.Lines("""
            using Jyuno
            T Twice<T> { T x => x + x }
            Console.WriteLine (Twice 21)
            Console.WriteLine (Twice "ab")
            Console.WriteLine (Twice 1.25)
            """ , "42" , "abab" , "2.5");
    }

    [Fact]
    public void GenericFunctionsWithLambdas()
    {
        J.Lines("""
            using Jyuno
            List<U> Map<T, U> { List<T> l, Func<T, U> f =>
                List<U> r = List.New
                for v in l { r.Add (f v) }
                return r
            }
            List<int> nums = [1, 2, 3]
            Console.WriteLine (Map nums { n => n * 2.5 })
            Console.WriteLine (Map nums { n => "#" + n })
            U Fold<T, U> { T[] xs, U seed, Func<U, T, U> f =>
                acc = seed
                for x in xs { acc = f acc x }
                return acc
            }
            Console.WriteLine (Fold [1, 2, 3] "" { s, x => s + x })
            """ , "[2.5, 5, 7.5]" , "[#1, #2, #3]" , "123");
    }

    [Fact]
    public void GenericFunctionValues()
    {
        J.Lines("""
            using Jyuno
            T Max<INumber T> { T a, T b => a > b ? a : b }
            int Apply { Func<int, int, int> f, int a, int b => f a b }
            Console.WriteLine (Apply :Max 3 4)
            f = :Max<double>
            Console.WriteLine (f 1.5 0.5)
            """ , "4" , "1.5");
    }

    [Fact]
    public void RecursiveGenericFunction()
    {
        J.Lines("""
            using Jyuno
            T Sum<INumber T> { T[] xs, int i =>
                if i >= xs.Length { return xs[0] - xs[0] }
                return xs[i] + (Sum xs (i + 1))
            }
            Console.WriteLine (Sum [1, 2, 3] 0)
            Console.WriteLine (Sum [0.5, 0.25] 0)
            """ , "6" , "0.75");
    }

    [Fact]
    public void GenericClassesAndStructs()
    {
        J.Lines("""
            using Jyuno
            class Box<T> { T v =>
                V = v
                T Get { return V }
                void Set { T nv => V = nv }
            }
            b = Box 3
            b.Set 10
            Console.WriteLine b.Get
            Box<string> s = Box "hi"
            Console.WriteLine s.Get
            c = Box<double> 1
            Console.WriteLine c.Get
            struct Pair<A, B> { A a, B b =>
                First = a
                Second = b
            }
            p = Pair 1 "x"
            q = p
            q.First = 5
            Console.WriteLine (p.First + " " + p.Second + " " + q.First)
            """ , "10" , "hi" , "1" , "1 x 5");
    }

    [Fact]
    public void GenericTypesReferToThemselvesAndEachOther()
    {
        J.Lines("""
            using Jyuno
            class Node<T> { T v =>
                Value = v
                Node<T>? Next = null
                Node<T> Push { T x =>
                    made = Node<T> x
                    made.Next = this
                    return made
                }
            }
            class Stack<T> {
                List<T> items = List.New
                void Push { T x => items.Add x }
                T Pop {
                    x = items[items.Count - 1]
                    items.RemoveAt (items.Count - 1)
                    return x
                }
                int Count { return items.Count }
            }
            T Last<T> { Node<T> n =>
                cur = n
                while cur.Next != null { cur = cur.Next ?? cur }
                return cur.Value
            }
            n = (Node 1).Push 2
            n = n.Push 3
            Console.WriteLine (Last n)
            s = Stack<string>
            s.Push "a"
            s.Push "b"
            Console.WriteLine s.Pop
            Console.WriteLine s.Count
            T Wrap<T> { T x => Id x }
            T Id<T> { T x => x }
            Console.WriteLine (Wrap 5)
            Stack<Node<long>> sn = Stack
            sn.Push n
            Console.WriteLine sn.Pop.Value
            """ , "1" , "b" , "1" , "5" , "3");
    }

    [Fact]
    public void ClosedTypesAreDistinctTypes()
    {
        J.Lines("""
            using Jyuno
            class Box<T> { T v => V = v }
            List<Box<int>> boxes = [Box 1, Box 2]
            Box<Box<string>> nested = Box (Box "in")
            Console.WriteLine boxes[1].V
            Console.WriteLine nested.V.V
            T Unbox<T> { Box<T> b => b.V }
            Console.WriteLine (Unbox nested).V
            Console.WriteLine (Unbox boxes[0])
            """ , "2" , "in" , "in" , "1");
        J.CompileErrorContains("""
            using Jyuno
            class Box<T> { T v => V = v }
            Box<int> a = Box "s"
            """ , "Box<int>");
        J.CompileErrorContains("""
            using Jyuno
            class Box<T> { T v => V = v }
            Box a = Box 1
            """ , "제네릭 타입이라서 타입 인자가 필요합니다");
    }

    [Fact]
    public void GenericClassImplementsInterface()
    {
        J.Lines("""
            using Jyuno
            interface IShow { string Show }
            class Labeled<T> { T v =>
                this IShow
                V = v
                string Show { return "<" + V + ">" }
            }
            List<IShow> all = [Labeled 1, Labeled "a", Labeled 2.5]
            for s in all { Console.WriteLine s.Show }
            """ , "<1>" , "<a>" , "<2.5>");
    }

    [Fact]
    public void Constraints()
    {
        J.Lines("""
            using Jyuno
            interface IShow { string Show }
            class Cat { this IShow
                string Show { return "cat" } }
            string ShowAll<IShow T> { List<T> xs =>
                s = ""
                for x in xs { s += x.Show }
                return s
            }
            Console.WriteLine (ShowAll [Cat, Cat])
            int Count<IEnumerable T> { T xs =>
                n = 0
                for x in xs { n += 1 }
                return n
            }
            Console.WriteLine (Count "abc")
            T Id<struct T> { T x => x }
            string Name<class T> { T x => "ok" }
            Console.WriteLine (Id 3)
            Console.WriteLine (Name "s")
            """ , "catcat" , "3" , "3" , "ok");
        J.CompileErrorContains("""
            using Jyuno
            T Max<INumber T> { T a, T b => a > b ? a : b }
            x = Max "a" "b"
            """ , "제약 'INumber'을(를) 만족하지 않음");
        J.CompileErrorContains("""
            using Jyuno
            T Id<struct T> { T x => x }
            x = Id "s"
            """ , "제약 'struct'");
        J.CompileErrorContains("""
            using Jyuno
            string Name<class T> { T x => "ok" }
            x = Name 3
            """ , "제약 'class'");
        J.CompileErrorContains("""
            using Jyuno
            T Id<IUnknown T> { T x => x }
            """ , "제약 'IUnknown'을(를) 알수 없습니다");
        J.CompileErrorContains("""
            using Jyuno
            T Id<struct class T> { T x => x }
            """ , "struct와 class를 함께 쓸수 없습니다");
    }

    [Fact]
    public void NullableStructsAreNotClasses()
    {
        // 스크립트 구조체의 T?도 값 타입의 null 가능 타입 (C#의 class 제약처럼 안 됨)
        J.CompileErrorContains("""
            using Jyuno
            struct Pt { int x => X = x }
            string Name<class T> { T x => "ok" }
            Pt? p = null
            y = Name<Pt?> p
            """ , "제약 'class'");
        J.CompileErrorContains("""
            using Jyuno
            struct Pt { int x => X = x }
            T Id<struct T> { T x => x }
            Pt? p = null
            y = Id<Pt?> p
            """ , "제약 'struct'");
    }

    [Fact]
    public void VoidCannotBeAConstraintArgument()
    {
        J.CompileErrorContains("""
            using Jyuno
            void F<IEnumerable<void> T> { T x => Console.WriteLine "x" }
            """ , "제약 'IEnumerable<void>'의 타입 인자로 void를 쓸수 없습니다");
    }

    [Fact]
    public void GenericMathConstraintsFollowDotNet()
    {
        J.Lines("""
            using Jyuno
            T Abs<ISignedNumber T> { T x => x < 0 ? -x : x }
            T Half<IFloatingPoint T> { T x => x / 2 }
            T Low<IBinaryInteger T> { T x => x & 15 }
            Console.WriteLine (Abs (-3))
            Console.WriteLine (Abs (-1.5))
            Console.WriteLine (Half 3.0)
            Console.WriteLine (Half 3.0m)
            Console.WriteLine (Low 255)
            """ , "3" , "1.5" , "1.5" , "1.5" , "15");
        J.CompileErrorContains("""
            using Jyuno
            T Half<IFloatingPoint T> { T x => x / 2 }
            x = Half 3
            """ , "IFloatingPoint");
        J.CompileErrorContains("""
            using Jyuno
            T Abs<ISignedNumber T> { T x => x }
            uint u = 3
            x = Abs u
            """ , "ISignedNumber");
        J.CompileErrorContains("""
            using Jyuno
            T Id<INumberBase T> { T x => x }
            x = Id true
            """ , "INumberBase");
    }

    [Fact]
    public void ConversionModesApplyToInference()
    {
        // 기본: int와 long이면 long (C#처럼). 엄격: 넓어지는 것도 적어야 함
        J.LinesWith(J.Strict , """
            using Jyuno
            T Max<INumber T> { T a, T b => a > b ? a : b }
            int x = 5
            Console.WriteLine (Max x 7)
            """ , "7");
        J.CompileErrorContains(J.Strict , """
            using Jyuno
            T Max<INumber T> { T a, T b => a > b ? a : b }
            int x = 5
            long y = 7
            Console.WriteLine (Max x y)
            """ , "Max");
    }

    [Fact]
    public void TypeArgumentsAndComparisons()
    {
        // 'a<b' 비교와 타입 인자를 구별: 빈칸이 있으면 비교
        J.Lines("""
            using Jyuno
            a = 1
            b = 2
            Console.WriteLine (a < b)
            Console.WriteLine (a<b)
            T Id<T> { T x => x }
            Console.WriteLine (Id<string> "s")
            """ , "true" , "true" , "s");
    }

    [Fact]
    public void Errors()
    {
        J.CompileErrorContains("""
            using Jyuno
            int Plain { int x => x }
            y = Plain<int> 3
            """ , "제네릭 함수나 타입이 아니라서 타입 인자를 쓸수 없습니다");
        J.CompileErrorContains("""
            using Jyuno
            T Id<T> { x => x }
            """ , "제네릭 함수의 매개변수에는 타입을 적어야 합니다");
        J.CompileErrorContains("""
            using Jyuno
            T Max<T> { T a, T b => a }
            x = Max<int, int> 1 2
            """ , "타입 인자 1개가 필요합니다");
        J.CompileErrorContains("""
            using Jyuno
            T Id<T, T> { T x => x }
            """ , "타입 매개변수 'T'이(가) 두번 있습니다");
        J.CompileErrorContains("""
            using Jyuno
            class C { T Get<T> { T x => x } }
            """ , "메서드는 아직 제네릭으로 선언할수 없습니다");
        J.CompileErrorContains("""
            using Jyuno
            interface I<T> { T Get }
            """ , "인터페이스는 아직 제네릭으로 선언할수 없습니다");
    }

    [Fact]
    public void NativeJsErasesTypeArguments()
    {
        // 타입 인자만 다르고 코드가 같은 인스턴스는 함수 하나를 같이 씀
        var rt = J.NewRuntime();
        string js = rt.GenerateJavaScript("""
            using Jyuno
            T Id<T> { T x => x }
            Console.WriteLine (Id "s")
            Console.WriteLine (Id 3)
            Console.WriteLine (Id 'c')
            """);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(js , @"function f\d+_Id\("));
        Assert.Equal(2 , System.Text.RegularExpressions.Regex.Matches(js , @"const f\d+_Id = f\d+_Id;").Count);
    }
}
