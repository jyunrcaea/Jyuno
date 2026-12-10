namespace Jyuno.Tests;

/// <summary>
/// 2.0에서 점(.)은 이름의 일부가 아니라 멤버 접근입니다 (C#과 같음).
/// 점 왼쪽이 값이면 그 값의 멤버, 네임스페이스면 그 안의 이름이고, 점으로 이은 머리는 전체가 타입 이름일 때만 선언입니다.
/// </summary>
public class MemberAccessTests
{
    [Fact]
    public void MethodNamedLikeTypeIsCall()
    {
        // 'm.Circle r'은 'Circle' 타입의 변수 r 선언이 아니라 m의 메서드 Circle을 r로 부름
        J.Lines("""
            using Jyuno
            struct Circle { r => R = r }
            class Maker {
                Count = 0
                void Circle { long r => Count += r }
                void Random { long n => Count += n * 10 }
                void Stopwatch { long n, Func<long, long> f => Count += f n }
            }
            m = Maker
            r = 3
            m.Circle r                       // 이 파일의 타입 이름
            m.Random r                       // 라이브러리의 타입 이름
            m.Stopwatch r { x => x * 100 }   // 람다를 넘기는 호출 (함수 선언이 아님)
            Console.WriteLine m.Count
            """ , "333");
    }

    [Fact]
    public void MethodNamedLikeTypeIsCallInsideBodies()
    {
        J.Lines("""
            using Jyuno
            struct Circle { r => R = r }
            class Maker {
                Count = 0
                void Circle { long r => Count += r }
            }
            class Owner {
                M = Maker
                void Run { long r =>
                    M.Circle r
                    M.Circle r
                }
            }
            void Twice { Maker m, long r =>
                m.Circle r
                m.Circle r
            }
            o = Owner
            o.Run 2
            k = Maker
            Twice k 5
            Console.WriteLine o.M.Count
            Console.WriteLine k.Count
            """ , "4" , "10");
    }

    [Fact]
    public void QualifiedTypeDeclarations()
    {
        J.Lines("""
            using Jyuno
            using A
            namespace Geo {
                struct Vec { x => X = x }
            }
            namespace A.B {
                struct V { N = 1 }               // 값 없는 선언은 생성자를 부르지 않음 (N = 0)
            }
            namespace A {
                void Show {
                    B.V v
                    Console.WriteLine v
                }
            }
            class Body {
                Geo.Vec Pos
            }
            Geo.Vec Make {
                return Geo.Vec 5
            }
            Geo.Vec v
            A.B.V w
            B.V x
            Console.WriteLine v
            Console.WriteLine w == x
            Console.WriteLine Make
            Console.WriteLine Body
            A.Show
            """ , "Geo.Vec { X = 0 }" , "true" , "Geo.Vec { X = 5 }" , "Body { Pos = Geo.Vec { X = 0 } }" , "A.B.V { N = 0 }");
    }

    [Fact]
    public void ShortTypeNameIsSeenOnlyWhereItsNamespaceIs()
    {
        // 네임스페이스 안 타입의 짧은 이름은 그 네임스페이스 안(안쪽 포함)이나 using한 곳에서만 타입 (밖의 'Point n'은 함수 호출)
        J.Lines("""
            using Jyuno
            using Shapes
            namespace Geo {
                struct Point { X = 4 }
                namespace Inner {
                    void F {
                        Point p
                        Console.WriteLine p
                    }
                }
            }
            namespace Shapes {
                struct Circle { R = 1 }
            }
            void Point { long x => Console.WriteLine "called " + x }
            n = 5
            Point n
            Circle c
            Console.WriteLine c
            Geo.Inner.F
            """ , "called 5" , "Shapes.Circle { R = 0 }" , "Geo.Point { X = 0 }");
    }

    [Fact]
    public void ValueBeforeDot()
    {
        J.Lines("""
            using Jyuno
            struct P { x => X = x }
            struct Line { P From = P 1 ; P To = P 2 }
            P Make { return P 9 }
            void F {
                P Console = P 5               // 변수가 같은 이름의 네임스페이스를 가림
                Jyuno.Console.WriteLine Console.X
            }
            l = Line
            l.To.X = 7
            Console.WriteLine l.To . X
            Console.WriteLine Make.X
            Console.WriteLine (P 6).X
            F
            """ , "7" , "9" , "6" , "5");
    }

    [Theory]
    // 타입 이름 뒤의 점: 정적 멤버가 없으므로 오류 (새 객체를 만들지 않음)
    [InlineData("struct P { X = 4 }\nx = P.X" , "'P'은(는) 타입이라서 'P.X'처럼 멤버를 쓸수 없습니다")]
    [InlineData("struct P { X = 4 }\nx = P?.X" , "'P?.X'처럼 멤버를 쓸수 없습니다")]
    [InlineData("class P { void Hi { } }\nP.Hi" , "'P.Hi'처럼 멤버를 쓸수 없습니다")]
    [InlineData("struct P { X = 4 }\nP.X = 3" , "'P.X'처럼 멤버를 쓸수 없습니다")]
    [InlineData("namespace Geo { struct Vec { X = 1 } }\nx = Geo.Vec.X" , "'Vec.X'처럼 멤버를 쓸수 없습니다")]
    [InlineData("interface I { void Go }\nI.Go" , "'I.Go'처럼 멤버를 쓸수 없습니다")]
    // 1.x처럼 점이 들어간 이름
    [InlineData("me.name = 1" , "'me.name = ...'은 변수 'me.name'을(를) 만들지 않습니다")]
    [InlineData("a = 1\na.b = 3" , "변수 'a.b'를 만들지 않습니다")]
    [InlineData("int a.b = 3" , "이름에는 점을 쓸수 없습니다. ('a.b')")]
    [InlineData("void a.b { }" , "이름에는 점을 쓸수 없습니다. ('a.b')")]
    [InlineData("for a.b in [1] { }" , "for의 변수 이름에는 점을 쓸수 없습니다")]
    [InlineData("const a.b = 1" , "상수 이름에는 점을 쓸수 없습니다")]
    public void CompileErrors(string code , string message) => J.CompileErrorContains(code , message);
}
