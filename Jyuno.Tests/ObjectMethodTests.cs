namespace Jyuno.Tests;

/// <summary>직접 정의한 ==, &lt;, GetHashCode, ToString을 라이브러리와 출력이 씀</summary>
public class ObjectMethodTests
{
    [Fact]
    public void LibraryUsesOperators()
    {
        J.Lines("""
            using Jyuno
            class P { long id, string name => Id = id ; Name = name
                string ToString { => $"#{this.Id}:{this.Name}" }
                int GetHashCode { => (int)(this.Id % 7) }
            }
            bool operator== { P a, P b => a.Id == b.Id }
            bool operator< { P a, P b => a.Id < b.Id }
            P[] ps = [P 3 "c", P 1 "a", P 2 "b", P 1 "z"]
            Console.WriteLine ps
            Console.WriteLine (ps.Contains (P 1 "?"))
            Console.WriteLine (ps.IndexOf (P 2 "?"))
            Console.WriteLine (ps.IndexOf (P 9 "?"))
            ps.Sort
            Console.WriteLine ps
            Console.WriteLine ("p = " + ps[0])
            Console.WriteLine $"{ps[1]} {ps[0] == ps[1]} {ps[0] == ps[2]}"
            List<P> l = [P 5 "e", P 4 "d"]
            Console.WriteLine (l.Contains (P 4 "?"))
            l.Sort
            Console.WriteLine l
            Console.WriteLine (l.Remove (P 5 "")) 
            Console.WriteLine l
            HashSet<P> s
            Console.WriteLine (s.Add (P 1 "a"))
            Console.WriteLine (s.Add (P 1 "b"))
            Console.WriteLine (s.Add (P 8 "c"))
            Console.WriteLine s
            Console.WriteLine (s.Contains (P 8 ""))
            Console.WriteLine (s.Remove (P 1 ""))
            Console.WriteLine (s.Contains (P 1 ""))
            Console.WriteLine (s.Contains (P 8 ""))
            Dictionary<P, string> d
            d[P 1 "a"] = "one"
            d[P 1 "b"] = "uno"
            d[P 8 "b"] = "eight"
            Console.WriteLine d
            Console.WriteLine (d[P 8 ""])
            Console.WriteLine (Array.Distinct ps)
            object o = P 1 "x"
            object q = P 1 "y"
            Console.WriteLine (o == q)
            Console.WriteLine ((Tuple.Create ps[0] 1) == (Tuple.Create (P 1 "k") 1))
            struct W { P p => Q = p }
            Console.WriteLine ((W (P 1 "a")) == (W (P 1 "b")))
            Console.WriteLine (W (P 1 "a"))
            class C { int n => base = P n "child" }
            Console.WriteLine (C 7)
            Console.WriteLine ((ps.Contains (C 3)))
            """ ,
            "[#3:c, #1:a, #2:b, #1:z]" , "true" , "2" , "-1" , "[#1:a, #1:z, #2:b, #3:c]" , "p = #1:a" , "#1:z true false" , "true" , "[#4:d, #5:e]" ,
            "true" , "[#4:d]" , "true" , "false" , "true" , "[#1:a, #8:c]" , "true" , "true" , "false" , "true" , "[#1:a: uno, #8:b: eight]" , "eight" ,
            "[#1:a, #2:b, #3:c]" , "true" , "true" , "true" , "W { Q = #1:a }" , "#7:child" , "true");
    }

    [Fact]
    public void InterfacesCyclesAndErrors()
    {
        J.Lines("""
            using Jyuno
            interface IShape { double Area }
            class Sq { double w => this IShape ; W = w
                double Area { => this.W * this.W }
            }
            class Ci { double r => this IShape ; R = r
                double Area { => this.R * this.R * 3.0 }
                string ToString { => "Ci" + this.Area + this }
            }
            bool operator== { IShape a, IShape b => a.Area == b.Area }
            bool operator< { IShape a, IShape b => a.Area < b.Area }
            List<IShape> l = [Sq 3, Ci 1, Sq 1]
            Console.WriteLine l
            l.Sort
            Console.WriteLine l
            Console.WriteLine (l.Contains (Ci 1))
            class N { N? Next = null
                string ToString { => "N(" + this.Next + ")" }
            }
            a = N
            a.Next = a
            Console.WriteLine a
            class R { => X = 1
                string ToString { => return $"{f this}" }
            }
            string f { R r => $"[{r.X}]" }
            Console.WriteLine R
            class D { => X = 1
                string ToString { => throw "안 보임" }
            }
            try { Console.WriteLine D } catch e { Console.WriteLine $"{e.Message} {e.Line}" }
            class E1 { long id => Id = id 
                string ToString { => g this.Id } }
            string g { long n => n == 0 ? "end" : "" + (E1 (n - 1)) }
            Console.WriteLine (E1 20)
            """ ,
            "[Sq { W = 3 }, Ci3Ci { ... }, Sq { W = 1 }]" , "[Sq { W = 1 }, Ci3Ci { ... }, Sq { W = 3 }]" , "true" , "N(N { ... })" , "[1]" , "안 보임 29" , "end");
    }

    [Fact]
    public void UncaughtThrowUsesToString() =>
        Assert.Equal("#7" , J.Throws<JyunoThrownException>("class E { long id => Id = id\n string ToString { => \"#\" + this.Id } }\nthrow E 7").Message);

    [Fact]
    public void ToStringThatCallsItselfHitsTheDepthLimit() =>
        J.Throws<JyunoLimitException>("""
            using Jyuno
            class E { long id => Id = id
                string ToString { => next this.Id }
            }
            string next { long n => "" + (E (n + 1)) }
            Console.WriteLine (E 0)
            """);

    [Theory]
    [InlineData("HashSet<P> s\ns.Add (P 1)" , "HashSet의 원소")]
    [InlineData("Dictionary<P, int> d\nd[P 1] = 1" , "Dictionary의 키")]
    [InlineData("HashSet<Tuple<int, P>> s\ns.Add (Tuple.Create 1 (P 1))" , "HashSet의 원소")]
    [InlineData("struct W { P p => Q = p }\nHashSet<W> s\ns.Add (W (P 1))" , "HashSet의 원소")]
    [InlineData("List<P> l = [P 1]\ns = l.ToHashSet" , "HashSet의 원소")]
    public void HashKeysNeedGetHashCode(string code , string use) =>
        J.CompileErrorContains("using Jyuno\nclass P { long id => Id = id }\nbool operator== { P a, P b => a.Id == b.Id }\n" + code ,
            $"'P'에는 직접 정의한 ==가 있어서 {use}로 쓰려면 'int GetHashCode {{ => ... }}'도 정의해야 합니다.");

    [Fact]
    public void LibraryFunctionsWorkWithoutGetHashCode() =>
        J.Lines("""
            using Jyuno
            class P { long id => Id = id
                string ToString { => "" + this.Id }
            }
            bool operator== { P a, P b => a.Id == b.Id }
            Console.WriteLine (Array.Distinct [P 1, P 2, P 1, P 2, P 3])
            Console.WriteLine (Array.GroupBy [P 1, P 2, P 1] { P p => p })
            Console.WriteLine (Array.Except [P 1, P 2] [P 1])
            """ , "[1, 2, 3]" , "[(1, [1, 1]), (2, [2])]" , "[2]");

    [Fact]
    public void OnlyFullSignaturesCount() =>
        J.Lines("""
            using Jyuno
            class A { X = 1
                auto ToString { => "A" }
            }
            class B { X = 1
                string ToString { long n => "B" + n }
            }
            class C { X = 1
                private string ToString { => "C" }
            }
            class D { X = 1
                string ToString { => "D" }
            }
            class E { base = D ; Y = 2 }
            class F { base = D
                string ToString { => "F" + base.ToString }
            }
            Console.WriteLine A
            Console.WriteLine B
            Console.WriteLine C
            D[] all = [D, E, F]
            Console.WriteLine all
            Console.WriteLine (String.Join "/" all)
            """ , "A { X = 1 }" , "B { X = 1 }" , "C { X = 1 }" , "[D, D, FD]" , "D/D/FD");

    [Fact]
    public void NearestCommonTypeDecides() =>
        J.Lines("""
            using Jyuno
            class Animal { long id => Id = id }
            class Dog { long id => base = Animal id }
            class Cat { long id => base = Animal id }
            bool operator== { Animal a, Animal b => a.Id == b.Id }
            bool operator== { Dog a, Dog b => a.Id % 10 == b.Id % 10 }
            Animal[] all = [Dog 11, Cat 2]
            Console.WriteLine (all.Contains (Dog 1))
            Console.WriteLine (all.Contains (Cat 11))
            Console.WriteLine (all.Contains (Cat 12))
            Console.WriteLine (all.Contains (Animal 2))
            """ , "true" , "true" , "false" , "true");

    [Fact]
    public void SortWithoutOperatorNamesTheType() =>
        Assert.Contains("'P'에 'bool operator<'를 정의하면" , J.Throws<JyunoException>("class P { long id => Id = id }\nxs = [P 2, P 1]\nxs.Sort").Message);

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void ReplOperatorsApplyToEarlierTypes(ExecutionMode mode)
    {
        var repl = new Runtime().CreateRepl(mode);
        repl.Execute("class P { long id => Id = id }");
        repl.Execute("ps = [P 1, P 2]");
        Assert.Equal(false , repl.Execute("ps.Contains (P 1)"));
        repl.Execute("bool operator== { P a, P b => a.Id == b.Id }");
        Assert.Equal(true , repl.Execute("ps.Contains (P 1)"));
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void HostSeesTheSameText(ExecutionMode mode)
    {
        var (_, o) = J.Run("class P { long id => Id = id\n string ToString { => \"P\" + this.Id } }\nbool operator== { P a, P b => a.Id == b.Id }\nreturn [P 3, P 3]" , mode);
        var ps = (Jyuno.Execution.ScriptObject[])o!;
        Assert.Equal("P3" , ps[0].ToString());
        Assert.True(ps[0].Equals(ps[1]));
    }

    /// <summary>구조체는 값: 라이브러리가 부른 함수가 받은 원소를 바꾸거나 남겨도 리스트의 원소는 그대로</summary>
    [Fact]
    public void CallbacksDoNotChangeStructElements() =>
        J.Lines("""
            using Jyuno
            struct Vec { double x => X = x }
            void f { Vec v => v.X = 9.0 }
            List<Vec> l = [Vec 1, Vec 2]
            l.ForEach :f
            Console.WriteLine l
            l.ForEach { v => v.X = 8.0 }
            Console.WriteLine l
            Vec saved = Vec 0
            void keep { Vec v => saved = v }
            l.ForEach :keep
            saved.X = 5.0
            Console.WriteLine l
            l.ForEach { v => h = { => v.X += 1.0 } ; h ; h ; Console.WriteLine v.X }
            Console.WriteLine l
            Vec bump { Vec v => v.X += 1.0 ; return v }
            Console.WriteLine (l.Select :bump)
            Console.WriteLine l
            bool operator== { Vec a, Vec b => a.X = 7.0 ; return b.X == 2.0 }
            Console.WriteLine (l.Contains (Vec 2))
            Console.WriteLine l
            struct Cnt { int n => N = n
                int Next { => this.N += 1 ; return this.N } }
            c = Cnt 0
            g = :c.Next
            Console.WriteLine (g! + g!)
            Console.WriteLine c
            """ ,
            "[Vec { X = 1 }, Vec { X = 2 }]" , "[Vec { X = 1 }, Vec { X = 2 }]" , "[Vec { X = 1 }, Vec { X = 2 }]" , "3" , "4" , "[Vec { X = 1 }, Vec { X = 2 }]" ,
            "[Vec { X = 2 }, Vec { X = 3 }]" , "[Vec { X = 1 }, Vec { X = 2 }]" , "true" , "[Vec { X = 1 }, Vec { X = 2 }]" , "3" , "Cnt { N = 0 }");
}
