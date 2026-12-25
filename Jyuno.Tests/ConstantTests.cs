namespace Jyuno.Tests;

/// <summary>constexpr을 적은 매개변수: 함수는 실행할 때 부르지만 그 인자는 컴파일할 때 정해져야 함</summary>
public class ConstexprParameterTests
{
    [Fact]
    public void TakesConstants()
    {
        J.Lines("""
            using Jyuno
            auto addconst { constexpr int x, constexpr y => x + y }
            const three = 3
            enum E { Seven = 7 }
            Console.WriteLine (addconst 1 2)
            Console.WriteLine (addconst three * 2 E.Seven)
            Console.WriteLine (addconst 1 "a")
            Console.WriteLine (addconst (Math.Abs (-4)) 0.5)
            """ , "3" , "13" , "1a" , "4.5");
    }

    [Theory]
    [InlineData("n = 3\nx = f n")]
    [InlineData("x = f Jyuno.Console.ReadLine!.Length")]
    [InlineData("auto g { int n => f n }\nx = g 1")]
    public void RejectsRuntimeValues(string code) =>
        J.CompileErrorContains("auto f { constexpr int x => x + 1 }\n" + code , "'f'의 constexpr 매개변수 'x'에 넘기는 값은 컴파일할 때 정해지는 값이어야 합니다");

    [Fact]
    public void ForwardsToAnotherConstexprParameter()
    {
        J.Lines("""
            using Jyuno
            auto inner { constexpr int x => x * 10 }
            auto outer { constexpr int x, int y => (inner x + 1) + y }
            n = 5
            Console.WriteLine (outer 2 n)
            """ , "35");
    }

    [Fact]
    public void MixesWithRuntimeParameters()
    {
        J.Lines("""
            using Jyuno
            string Repeat { string s, constexpr int n, string end =>
                r = ""
                repeat n { r += s }
                return r + end
            }
            word = "ab"
            Console.WriteLine (Repeat word 3 "!")
            Console.WriteLine (Repeat word 1 "?")
            """ , "ababab!" , "ab?");
    }

    [Fact]
    public void SideEffectsRunAtRuntime()
    {
        // constexpr 함수가 아니므로 Console과 전역 변수도 씀
        J.Lines("""
            using Jyuno
            count = 0
            void Log { constexpr string tag, msg =>
                count += 1
                Console.WriteLine tag + count + msg
            }
            Log "a" 1
            Log "a" "x"
            Log "b" true
            """ , "a11" , "a2x" , "b3true");
    }

    [Fact]
    public void ParameterIsConstantInsideTheBody()
    {
        J.Lines("""
            using Jyuno
            constexpr table = [10, 20, 30]
            auto at { constexpr int i, int x => switch x [ i => table[i], -1 ] }
            n = 2
            Console.WriteLine (at 2 n)
            Console.WriteLine (at 1 n)
            """ , "30" , "-1");
        J.CompileErrorContains("""
            constexpr table = [10, 20, 30]
            auto at { constexpr int i => table[i] }
            x = at 3
            """ , "범위를 벗어났습니다");
        J.CompileErrorContains("""
            void f { constexpr int i => i = 5 }
            f 1
            """ , "대입할수 없습니다");
    }

    [Fact]
    public void TakesNullAndLists()
    {
        J.Lines("""
            using Jyuno
            constexpr primes = [2, 3, 5]
            auto name { constexpr string? s => s == null ? "none" : s }
            auto sum { constexpr long[] xs, int from =>
                total = 0
                for x in xs { total += x }
                return total + xs[from] + xs.Length
            }
            Console.WriteLine (name null)
            Console.WriteLine (name "x")
            Console.WriteLine (sum primes 1)
            Console.WriteLine (sum [1, 1] 0)
            """ , "none" , "x" , "16" , "5");
    }

    [Fact]
    public void WorksInMethodsAndGenerics()
    {
        J.Lines("""
            using Jyuno
            class Box<T> { T v =>
                T V = v
                auto Times { constexpr int n, T first =>
                    List<T> r = [first]
                    repeat n { r.Add V }
                    return r
                }
            }
            T Scale<INumber T> { T x, constexpr T k => x * k }
            Console.WriteLine ((Box<int> 3).Times 2 9)
            Console.WriteLine ((Box<string> "s").Times 1 "q")
            n = 4
            Console.WriteLine (Scale<long> n 5)
            """ , "[9, 3, 3]" , "[q, s]" , "20");
    }

    [Theory]
    [InlineData("f = { constexpr int x => x }")]
    [InlineData("auto g { constexpr int x => x }\nf = :g")]
    [InlineData("struct V { int x => X = x\n V operator* { V a, constexpr int k => V a.X * k } }")]
    [InlineData("class C { constexpr int x => X = x }")]
    [InlineData("interface I { int F { constexpr int x } }")]
    public void OnlyInNamedFunctions(string code) => J.CompileErrorContains(code , "constexpr 매개변수");

    [Fact]
    public void EndlessRecursionIsCompileError()
    {
        J.CompileErrorContains("""
            auto f { constexpr int x => x <= 0 ? 0 : (f (x - 1)) }
            y = f 3
            """ , "끝나지 않습니다");
        // 값이 그대로면 같은 함수
        J.Lines("""
            using Jyuno
            int down { constexpr int step, int n => n <= 0 ? n : (down step (n - step)) }
            Console.WriteLine (down 3 10)
            """ , "-2");
    }
}

/// <summary>constexpr 컬렉션: 원소는 상수, 실행할 때의 변수에 넣으면 복사</summary>
public class ConstexprListTests
{
    [Fact]
    public void ElementsAreConstants()
    {
        J.Lines("""
            using Jyuno
            constexpr fibo = [ 0, 1, 1, 2, 3, 5 ]
            constexpr eight = fibo[5] + fibo[4]
            const int len = fibo.Length
            Console.WriteLine eight
            Console.WriteLine len
            i = 3
            Console.WriteLine fibo[i]
            Console.WriteLine fibo[^1]
            Console.WriteLine fibo
            """ , "8" , "6" , "2" , "5" , "[0, 1, 1, 2, 3, 5]");
    }

    [Fact]
    public void ElementsAreHardcoded()
    {
        const string code = """
            constexpr fibo = [ 0, 1, 1, 2, 3, 5 ]
            auto at { constexpr long[] xs, int i => xs[i] }
            a = fibo[5]
            i = Jyuno.Convert.ToInt32 "4"
            b = at fibo i
            """;
        string cs = J.NewRuntime().GenerateCSharp(code);
        Assert.Contains("= (5L);" , cs);
        // 복사본 없이 하나뿐 (constexpr 매개변수로 넘길 때도)
        Assert.Equal(2 , cs.Split("(3L)").Length);
        Assert.DoesNotContain("long[] l" , cs);
        string js = J.NewRuntime().GenerateJavaScript(code);
        Assert.Equal(2 , js.Split("[0, 1, 1, 2, 3, 5]").Length);
    }

    [Fact]
    public void RuntimeVariableGetsACopy()
    {
        J.Lines("""
            using Jyuno
            constexpr xs = [1, 2, 3]
            constexpr List<int> ys = [1, 2]
            constexpr grid = [[1, 2], [3, 4]]
            a = xs
            a[0] = 9
            Console.WriteLine a
            List<int> b = ys
            b.Add 3
            Console.WriteLine b
            void clear { long[] v => v[0] = 0 }
            clear xs
            row = grid[0]
            row[1] = 7
            all = grid
            all[1][0] = 8
            Console.WriteLine row
            Console.WriteLine all
            Console.WriteLine xs
            Console.WriteLine ys
            Console.WriteLine grid
            """ , "[9, 2, 3]" , "[1, 2, 3]" , "[1, 7]" , "[[1, 2], [8, 4]]" , "[1, 2, 3]" , "[1, 2]" , "[[1, 2], [3, 4]]");
    }

    [Fact]
    public void EveryRunOfTheLineCopies()
    {
        J.Lines("""
            using Jyuno
            constexpr xs = [1, 2]
            repeat 2 {
                a = xs
                a[0] += 1
                Console.WriteLine a
            }
            """ , "[2, 2]" , "[2, 2]");
    }

    [Fact]
    public void LoopsAndPureCallsRead()
    {
        J.Lines("""
            using Jyuno
            constexpr names = ["a", "b"]
            constexpr more = [...names, "c"]
            for n in more { Console.WriteLine n }
            Console.WriteLine (String.Join "," names)
            Console.WriteLine (names.Contains "b")
            """ , "a" , "b" , "c" , "a,b" , "true");
    }

    [Theory]
    [InlineData("xs[0] = 1" , "원소는 바꿀수 없습니다")]
    [InlineData("xs[0] += 1" , "원소는 바꿀수 없습니다")]
    [InlineData("xs.Add 1" , "바꿀수 없습니다")]
    [InlineData("Jyuno.List.Sort xs" , "바꿀수 없습니다")]
    [InlineData("xs = [1]" , "대입할수 없습니다")]
    [InlineData("y = xs[2]" , "범위를 벗어났습니다")]
    [InlineData("y = xs[-1]" , "범위를 벗어났습니다")]
    public void CannotChange(string code , string text) =>
        J.CompileErrorContains("constexpr List<long> xs = [1, 2]\n" + code , text);

    [Fact]
    public void NeedsConstantElements()
    {
        J.CompileErrorContains("n = 1\nconstexpr xs = [1, n]" , "컴파일할 때");
        J.CompileErrorContains("const xs = [1, 2]" , "constexpr");
    }

    [Theory]
    [InlineData("")]
    [InlineData("long ")]
    public void TooDeepChainIsCompileError(string type)
    {
        // 아래의 상수를 계속 따라가도 스택이 넘치지 않음
        string code = string.Join("\n" , Enumerable.Range(0 , 20000).Select(i => $"constexpr {type}a{i} = a{i + 1} + 1")) + "\nconstexpr a20000 = 1";
        J.CompileErrorContains(code , "너무 많이 거쳐야 합니다");
    }

    [Fact]
    public void RuntimeIndexOutOfRangeIsRuntimeError() =>
        J.Throws<JyunoException>("constexpr xs = [1, 2]\ni = 2\ny = xs[i]");

    [Fact]
    public void UsedBeforeTheirLine()
    {
        J.Lines("""
            using Jyuno
            namespace Table {
                constexpr first = values[0] + offset
                constexpr values = [4, 5]
                constexpr offset = 10
            }
            Console.WriteLine Table.first
            Console.WriteLine Table.values[1]
            """ , "14" , "5");
    }
}

public class EnumTests
{
    [Fact]
    public void BothWaysOfWritingValues()
    {
        J.Lines("""
            using Jyuno
            enum Num {
                One = 1
                Two = 2
                4 = Four
                Five
                const int Six = 6
                int Seven = 7
            }
            Console.WriteLine Num.One + Num.Four
            Console.WriteLine Num.Five
            Console.WriteLine Num.Six * Num.Seven
            """ , "5" , "5" , "42");
    }

    [Fact]
    public void NamesWithoutValuesCount()
    {
        J.Lines("""
            using Jyuno
            enum Dir { Up, Down, Left = 10, Right }
            Console.WriteLine "" + Dir.Up + " " + Dir.Down + " " + Dir.Left + " " + Dir.Right
            """ , "0 1 10 11");
    }

    [Fact]
    public void AnyConstantIsAValue()
    {
        J.Lines("""
            using Jyuno
            enum Mixed {
                Name = "jyuno"
                Rate = 1.5
                Letter = 'c'
                On = true
                Next = Half * 2
                Half = 21
            }
            Console.WriteLine Mixed.Name + Mixed.Letter
            Console.WriteLine Mixed.Rate + Mixed.Next
            Console.WriteLine Mixed.On
            """ , "jyunoc" , "43.5" , "true");
    }

    [Fact]
    public void BaseLimitsTheValues()
    {
        J.Lines("""
            using Jyuno
            enum A { base = int, Max = 2147483647 }
            enum B { base = byte, X = 255 }
            int a = A.Max
            byte b = B.X
            Console.WriteLine a
            Console.WriteLine b
            """ , "2147483647" , "255");
        J.CompileErrorContains("enum A { base = int, X = 2147483648 }" , "A");
        J.CompileErrorContains("enum A { base = byte, X = 255, Y }" , "A");
        J.CompileErrorContains("enum A { base = int, X = \"s\" }" , "int");
        J.CompileErrorContains("enum A { base = string, X = 1 }" , "string");
        J.CompileErrorContains("enum A { base = List<int>, X = 1 }" , "base");
    }

    [Fact]
    public void NameIsAType()
    {
        J.Lines("""
            using Jyuno
            enum Op { Add = "+", Sub = "-" }
            namespace Game { enum State { base = int, Idle, Run } }
            string Show { Op op => "op " + op }
            Game.State s = Game.State.Run
            Console.WriteLine (Show Op.Sub)
            Console.WriteLine s
            """ , "op -" , "1");
        J.CompileErrorContains("enum A { X = 1, Y = \"s\" }\nA a = A.X" , "여러가지");
    }

    [Theory]
    [InlineData("enum A { X, X }" , "두번")]
    [InlineData("enum A { X = \"s\", Y }" , "값을 적어야")]
    [InlineData("enum A { X = Y, Y = X }" , "자기 자신")]
    [InlineData("enum A { X = [1] }" , "값 하나")]
    [InlineData("n = 1\nenum A { X = n }" , "전역 변수")]
    [InlineData("enum A { X }\nA.X = 1" , "대입할수 없습니다")]
    [InlineData("enum A { X }\ny = A.Z" , "'Z'")]
    [InlineData("enum A { X }\ny = A" , "값으로 쓸수 없습니다")]
    [InlineData("enum A { X }\nenum A { Y }" , "이미")]
    [InlineData("enum A { X }\nnamespace A { const Y = 1 }" , "이미")]
    [InlineData("enum A { X }\nclass A { }" , "이미")]
    [InlineData("void f { enum A { X } }" , "enum")]
    public void Errors(string code , string text) => J.CompileErrorContains(code , text);
}

public class SwitchTests
{
    [Fact]
    public void AsAValue()
    {
        J.Lines("""
            using Jyuno
            for x in [1, 2, 3] {
                Console.WriteLine (switch x [
                    1 => "one"
                    2 => "two"
                    "more"
                ])
            }
            """ , "one" , "two" , "more");
    }

    [Fact]
    public void AsAStatement()
    {
        J.Lines("""
            using Jyuno
            for x in [1, 2, 3] {
                switch x [
                    1 => continue
                    2 {
                        Console.WriteLine "one or two"
                    }
                ]
            }
            for x in [1, 2, 3] {
                switch x [ 1 => Console.WriteLine "one", 2 => continue, { Console.WriteLine "rest" } ]
            }
            """ , "one or two" , "one or two" , "one" , "rest" , "rest");
    }

    [Fact]
    public void FallThroughInAValue()
    {
        J.Lines("""
            using Jyuno
            string Size { int x => switch x [ 1 => continue, 2 => "small", 3 => continue, 4 => "big", "?" ] }
            Console.WriteLine (Size 1) + (Size 2) + (Size 3) + (Size 4) + (Size 5)
            """ , "smallsmallbigbig?");
    }

    [Fact]
    public void LoopControlInABlock()
    {
        // 블록 안의 continue와 break는 바깥 반복문의 것
        J.Lines("""
            using Jyuno
            for x in [1, 2, 3, 4, 5] {
                switch x [
                    2 { continue }
                    4 { break }
                ]
                Console.WriteLine x
            }
            """ , "1" , "3");
        J.CompileErrorContains("for x in [1] { switch x [ 1 => break ] }" , "break");
        J.CompileErrorContains("switch 1 [ 1 { continue } ]" , "continue");
        J.CompileErrorContains("switch 1 [ 1 => continue ]" , "continue");
    }

    [Fact]
    public void ValueIsEvaluatedOnce()
    {
        J.Lines("""
            using Jyuno
            n = 0
            int Next {
                n += 1
                return n
            }
            Console.WriteLine (switch Next [ 0 => "zero", 5 => "five", 1 => "one", "?" ])
            Console.WriteLine n
            """ , "one" , "1");
    }

    [Fact]
    public void OnlyTheMatchingArmRuns()
    {
        J.Lines("""
            using Jyuno
            string Say { string s =>
                Console.WriteLine "say " + s
                return s
            }
            x = 2
            y = switch x [ 1 => Say "a", 2 => Say "b", Say "c" ]
            Console.WriteLine y
            """ , "say b" , "b");
    }

    [Fact]
    public void ManyTypesOfCases()
    {
        J.Lines("""
            using Jyuno
            enum Color { Red, Green = "g" }
            const limit = 10
            string A { string s => switch s [ "x" => "ex", Color.Green => "green", "?" ] }
            string B { char c => switch c [ 'a' => "a", ' ' => "blank", "?" ] }
            string C { bool? b => switch b [ true => "yes", false => "no", null => "null", "?" ] }
            string D { double d => switch d [ 1 => "1", 1.5 => "1.5", limit * 2 => "20", "?" ] }
            Console.WriteLine (A "x") + (A "g") + (A "")
            Console.WriteLine (B 'a') + (B ' ') + (B 'z')
            Console.WriteLine (C true) + (C false) + (C null)
            Console.WriteLine (D 1.0) + (D 1.5) + (D 20.0) + (D 2.0)
            """ , "exgreen?" , "ablank?" , "yesnonull" , "11.520?");
    }

    [Fact]
    public void ArmsShareAType()
    {
        J.Lines("""
            using Jyuno
            x = 2
            a = switch x [ 1 => 1, 2 => 2.5, 3 ]
            b = switch x [ 1 => "s", null ]
            int c = switch x [ 2 => 7, 8 ]
            List<int> d = switch x [ 2 => [1, 2], [] ]
            Console.WriteLine a + 1
            Console.WriteLine b == null
            Console.WriteLine c
            Console.WriteLine d.Count
            """ , "3.5" , "true" , "7" , "2");
        J.CompileErrorContains("int x = switch 1 [ 1 => \"a\", 2 ]" , "switch의 값");
    }

    [Fact]
    public void ReturnsFromFunctions()
    {
        J.Lines("""
            using Jyuno
            string Name { int x =>
                switch x [
                    1 { return "one" }
                    2 { return "two" }
                    { return "many" }
                ]
            }
            int Early { int x =>
                switch x [ 1 { return 10 } ]
                return 20
            }
            Console.WriteLine (Name 1) + (Name 2) + (Name 3)
            Console.WriteLine (Early 1) + (Early 2)
            """ , "onetwomany" , "30");
    }

    [Fact]
    public void ThrowsInsteadOfAValue()
    {
        J.Lines("""
            using Jyuno
            auto Calc { string op, int a, int b => switch op [
                "+" => a + b
                "-" => a - b
                throw "unknown " + op
            ] }
            Console.WriteLine (Calc "+" 1 2)
            try { Calc "/" 1 2 } catch e { Console.WriteLine e.Message }
            """ , "3" , "unknown /");
        J.Throws<JyunoThrownException>("x = 1\ny = switch x [\n 1 => throw \"no\"\n 2\n]");
        J.CompileErrorContains("x = 1\ny = switch x [ 1 => throw 1, throw 2 ]" , "throw");
    }

    [Fact]
    public void NestsAndWorksInLambdasAndConstexpr()
    {
        J.Lines("""
            using Jyuno
            constexpr string Kind { int x => switch x [ 0 => "zero", switch x % 2 [ 0 => "even", "odd" ] ] }
            const k = Kind 4
            Console.WriteLine k + (Kind 0) + (Kind 7)
            Console.WriteLine (Array.Map [1, 2, 3] { x => switch x [ 1 => 10, 2 => 20, x ] })
            List.ForEach [1, 2] { x => switch x [ 1 => Console.WriteLine "first" ] }
            """ , "evenzeroodd" , "[10, 20, 3]" , "first");
    }

    [Fact]
    public void LambdasAreValues()
    {
        J.Lines("""
            using Jyuno
            f = switch 1 [ 1 => { int x => x + 1 }, { int x => x } ]
            g = switch 2 [ 1 => { int x => x + 1 }, { int x => x } ]
            Console.WriteLine (f 3) + (g 3)
            """ , "7");
        J.CompileErrorContains("switch 1 [ 1 => { Jyuno.Console.WriteLine 1 } ]" , "람다");
    }

    [Fact]
    public void ConstantValuePicksTheArm()
    {
        string cs = J.NewRuntime().GenerateCSharp("""
            enum E { A = 1, B = 2 }
            x = switch E.B [ E.A => 111, E.B => 222, 333 ]
            """);
        Assert.Contains("222" , cs);
        Assert.DoesNotContain("111" , cs);
        Assert.DoesNotContain("333" , cs);
    }

    [Fact]
    public void ManyCases()
    {
        // 케이스가 많아도 식이나 if가 그만큼 깊어지지 않음
        const int count = 1500;
        string values = string.Join("\n" , Enumerable.Range(0 , count).Select(i => $"{i} => \"v{i}\""));
        string statements = string.Join("\n" , Enumerable.Range(0 , count).Select(i => i % 5 == 0 ? $"{i} => continue" : $"{i} => Console.WriteLine \"s{i}\""));
        J.Lines($$"""
            using Jyuno
            string f { int x => switch x [
            {{values}}
            "none"
            ] }
            void g { int x =>
                switch x [
            {{statements}}
                ]
                return
            }
            for i in [0, 63, 64, 749, 750, {{count - 1}}, {{count}}] { Console.WriteLine (f i) }
            for i in [0, 64, 750, {{count - 1}}, {{count}}] { g i }
            """ , "v0" , "v63" , "v64" , "v749" , "v750" , "v1499" , "none" , "s1" , "s64" , "s751" , "s1499");
    }

    [Fact]
    public void NullIsRemovedAfterItsCase()
    {
        J.Lines("""
            using Jyuno
            int Len { string? s => switch s [ null => 0, s.Length ] }
            Console.WriteLine (Len null) + (Len "abc")
            """ , "3");
    }

    [Theory]
    [InlineData("x = 1\ny = switch x [ x => 1, 2 ]" , "상수여야")]
    [InlineData("y = switch 1 [ 1 => 1, 2 - 1 => 2, 3 ]" , "두번")]
    [InlineData("y = switch 1 [ 1 => 1, 2 => 2 ]" , "기본값")]
    [InlineData("y = switch 1 [ 5, 1 => 1 ]" , "마지막에")]
    [InlineData("switch 1 [ ]" , "케이스가 없습니다")]
    [InlineData("switch 1 { 1 => 2 }" , "대괄호 안에")]
    [InlineData("switch 1 [ 1 => 2" , "닫는 대괄호")]
    [InlineData("switch 1 [ 1 => 2, 3 ]" , "값만 있는 케이스")]
    [InlineData("y = switch 1 [ 1 { a = 1\n a }, 3 ]" , "식 하나만")]
    [InlineData("switch 1 [ 1 => if true { } ]" , "문장 하나만")]
    [InlineData("y = switch 1 [ \"a\" => 1, 2 ]" , "비교할수 없습니다")]
    public void Errors(string code , string text) => J.CompileErrorContains(code , text);

    [Fact]
    public void ConversionModes()
    {
        J.LinesWith(J.Strict , """
            using Jyuno
            int x = 2
            long y = switch x [ 2 => 5L, 6L ]
            Console.WriteLine y
            """ , "5");
        J.LinesWith(J.Lenient , """
            using Jyuno
            double d = 1.5
            int y = switch d [ 1.5 => d, 0 ]
            Console.WriteLine y
            """ , "1");
    }
}

/// <summary>여러 파일과 REPL에서 constexpr 컬렉션, enum, switch</summary>
public class ConstantScopeTests
{
    [Fact]
    public void ImportedFile()
    {
        var output = J.Output("""
            import "lib.uno"
            Jyuno.Console.WriteLine Level.High + weights[1]
            n = 1
            Jyuno.Console.WriteLine (Pick 2 n)
            Level l = Level.Low
            Jyuno.Console.WriteLine l
            """ , rt =>
        {
            rt.ImportBase = "/virtual";
            rt.Import = ImportPolicy.Loader(req => Path.GetFileName(req.FullPath) == "lib.uno" ? """
                enum Level { Low = 1, High = 3 }
                constexpr weights = [10, 20, 30]
                auto Pick { constexpr int i, int j => weights[i] + weights[j] }
                """ : null);
        } , file: "/virtual/main.uno");
        Assert.Equal("23\n50\n1\n" , output);
    }

    [Theory]
    [MemberData(nameof(J.ModeData) , MemberType = typeof(J))]
    public void Repl(ExecutionMode mode)
    {
        var repl = J.NewRuntime().CreateRepl(mode);
        repl.Execute("enum Num { One = 1, 4 = Four }");
        repl.Execute("constexpr xs = [5, 6, 7]");
        repl.Execute("auto Plus { constexpr int a, long b => a + b }");
        Assert.Equal(4 , Convert.ToInt32(repl.Execute("Num.Four")));
        Assert.Equal(7L , repl.Execute("xs[2]"));
        Assert.Equal(new long[] { 5 , 6 , 7 } , repl.Execute("xs"));
        repl.Execute("i = 2");
        Assert.Equal(6 , Convert.ToInt32(repl.Execute("Plus Num.Four i")));
        Assert.Equal("two" , repl.Execute("switch i [ 1 => \"one\", 2 => \"two\", \"more\" ]"));
        // 다른 선언처럼 뒤의 조각이 다시 선언할수 있음
        repl.Execute("enum Num { Two = 2 }");
        Assert.Equal(2L , repl.Execute("Num.Two"));
        Assert.Throws<JyunoCompileException>(() => repl.Execute("Num.One"));
        Assert.Throws<JyunoCompileException>(() => repl.Execute("enum Bad { X = 1, Y = nothing }"));
        repl.Execute("enum Bad { X = 1 }");
        Assert.Equal(1L , repl.Execute("Bad.X"));
    }

    [Fact]
    public void SwitchDeclaresFields()
    {
        J.Lines("""
            using Jyuno
            class P { int kind =>
                switch kind [ 1 { Name = "one" }, { Name = "other" } ]
                Size = switch kind [ 1 => 10, 20 ]
            }
            Console.WriteLine (P 1).Name + (P 2).Name
            Console.WriteLine (P 1).Size + (P 2).Size
            """ , "oneother" , "30");
    }

    [Fact]
    public void MemoryLimitMode()
    {
        J.LinesWith(rt => rt.MemoryLimit = 10_000_000 , """
            using Jyuno
            constexpr xs = [1, 2, 3]
            a = xs
            a[0] = 5
            i = 1
            Console.WriteLine a
            Console.WriteLine (switch xs[i] [ 2 => a, xs ])
            """ , "[5, 2, 3]" , "[5, 2, 3]");
    }
}

/// <summary>AOT는 상수 계산이 모두 올바를 때만 빌드함. 다른 방식은 그 줄을 실행할 때 오류</summary>
public class AotConstantTests
{
    [Theory]
    [InlineData("5 / 0" , "0으로 나눌수 없습니다.")]
    [InlineData("5 % 0" , "0으로 나눌수 없습니다.")]
    [InlineData("5L / 0L" , "0으로 나눌수 없습니다.")]
    [InlineData("1 + 2 * (3 / (4 - 4))" , "0으로 나눌수 없습니다.")]
    [InlineData("5n / 0n" , "0으로 나눌수 없습니다.")]
    [InlineData("(-9223372036854775807 - 1) / -1" , "값이 타입의 범위를 벗어났습니다.")]
    [InlineData("n / 0" , "0으로 나눌수 없습니다.")]
    [InlineData("n % Zero" , "0으로 나눌수 없습니다.")]
    [InlineData("b / 0" , "0으로 나눌수 없습니다.")]
    [InlineData("Divide Zero n" , "0으로 나눌수 없습니다.")]
    [InlineData("\"abc\"[3]" , "인덱스가 범위를 벗어났습니다.")]
    [InlineData("\"abc\".Substring 5" , null)]
    [InlineData("Convert.ToInt32 \"abc\"" , "문자열의 형식이 올바르지 않습니다.")]
    public void RejectsInvalidConstants(string expression , string? message)
    {
        string code = "using Jyuno\nconst int Zero = 0\nauto Divide { constexpr int d, x => return x / d }\nn = 7\nb = 7n\nConsole.WriteLine (" + expression + ")";
        var run = J.Throws<JyunoException>(code , aot: false);
        if (message is not null)
            Assert.Equal(message , run.Message);
        var build = J.AotCompileError(code);
        var error = Assert.Single(build.Errors);
        Assert.Equal(run.Line , error.Line);
        Assert.Contains("상수 계산이 올바르지 않습니다: " + run.Message , error.Message);
    }

    [Fact]
    public void RejectsEvenWhenCaughtOrNotReached()
    {
        foreach (string code in new[] { "try { x = 1 / 0 } catch e { }" , "n = 1\nif n == 2 { x = 1 / 0 }" , "int Never { => return 1 / 0 }" })
        {
            J.Output(code.Replace("1 / 0" , "1 / 1"));
            J.AotCompileError(code);
        }
    }

    [Fact]
    public void ReportsOncePerPlace()
    {
        var e = J.AotCompileError("using Jyuno\nT Half<T> { T x =>\n    Console.WriteLine 1 / 0\n    return x\n}\nHalf 1\nHalf 1.5\nConsole.WriteLine 2 % 0");
        Assert.Equal(new[] { 3 , 8 } , e.Errors.Select(x => x.Line).OrderBy(x => x));
    }

    [Fact]
    public void ValidConstantsBuild() => J.Lines("""
        using Jyuno
        int n = 7
        int? none = null
        Console.WriteLine 5.0 / 0 + " " + (Math.IsNaN (0.0 / 0.0))
        Console.WriteLine n / -1 + " " + n / 2 + " " + n % 3
        Console.WriteLine (false && 1 / 0 == 0) + " " + (true ? 1 : 1 / 0)
        if false { Console.WriteLine 1 / 0 }
        Console.WriteLine (none / 0) ?? 3
        int[] zero = [0]
        try { Console.WriteLine n / zero[0] } catch e { Console.WriteLine e }
        """ , "Infinity true" , "-7 3 1" , "false 1" , "3" , "0으로 나눌수 없습니다.");
}
