namespace Jyuno.Tests;

/// <summary>앞의 이름이 인자를 받는 함수면 뒤는 모두 그 인자: 'F -5', 'F x -1', '!F x'</summary>
public class ArgumentTests
{
    const string Functions = """
        using Jyuno
        int Neg { int x => return -x }
        int Sub { int a, int b => return a - b }
        int Five { return 5 }
        n = 7

        """;

    [Fact]
    public void MinusAfterFunctionStartsArgument()
    {
        J.Lines(Functions + """
            Console.WriteLine -5
            Console.WriteLine -5 + 2
            Console.WriteLine (Neg -5)
            Console.WriteLine (Neg -n)
            Console.WriteLine (Neg -(n * 2))
            Console.WriteLine (Neg -5 * 2)
            Console.WriteLine (Math.Abs -2.5)
            Console.WriteLine -9223372036854775808
            """ , "-5" , "-3" , "5" , "7" , "14" , "10" , "2.5" , "-9223372036854775808");
    }

    [Fact]
    public void MinusAfterArgumentStartsNewArgument()
    {
        J.Lines(Functions + """
            Console.WriteLine (Sub 10 -3)
            Console.WriteLine (Sub -1 -2)
            Console.WriteLine (Sub n -2 * 3)
            Console.WriteLine (Sub (n -1) -1)
            Console.WriteLine (Neg n - 1)
            Console.WriteLine (Neg n-1)
            Console.WriteLine (Sub (n > 5 ? n -1 : 0) 2)
            """ , "13" , "1" , "13" , "7" , "-6" , "-6" , "4");
    }

    [Fact]
    public void MinusAfterValueIsSubtraction()
    {
        J.Lines(Functions + """
            List<int> xs = [3, 4, 5]
            Console.WriteLine (n -1)
            Console.WriteLine (n -1 -2)
            Console.WriteLine (n -1 -2 * 3 == 0 ? "z" : "nz")
            Console.WriteLine (n -1 == 8 -2)
            Console.WriteLine (Five -1)
            Console.WriteLine (xs.Count -1)
            Console.WriteLine xs[xs.Count -1]
            Console.WriteLine (xs[0] -1)
            Console.WriteLine ("abc".Length -1)
            Console.WriteLine ((Neg n) -1)
            Console.WriteLine (-n -1)
            d = ["a": n -1, "b" : n -2]
            Console.WriteLine d["b"]
            repeat n -5 { Console.Write "." }
            Console.WriteLine
            """ , "6" , "4" , "z" , "true" , "4" , "2" , "5" , "2" , "2" , "-8" , "-8" , "5" , "..");
    }

    [Fact]
    public void MinusWithFunctionValuesMethodsAndConstructors()
    {
        J.Lines(Functions + """
            class P { int v => V = v
              int Add { int k => return V + k }
              int Get { return V }
            }
            class Q { base = P -3
              int Up { int k => return base.Add -k }
              int Down { return base.Get -1 }
            }
            p = P -4
            Console.WriteLine (p.Add -1)
            Console.WriteLine (p.Get -1)
            Console.WriteLine (p.V -1)
            q = Q
            Console.WriteLine (q.Up 2)
            Console.WriteLine q.Down
            f = :Neg
            Console.WriteLine (f -9)
            Func<int> g = { => 3 }
            Console.WriteLine (g -1)
            int Apply { Func<int, int> h, int x => return h -x }
            Console.WriteLine (Apply :Neg 6)
            """ , "-5" , "-5" , "-5" , "-5" , "-4" , "9" , "2" , "6");
    }

    [Fact]
    public void MinusKeepsNullNarrowing()
    {
        J.Lines("""
            using Jyuno
            class A { int? V = null }
            bool Is { bool b => return b }
            int? q = 7
            if q -1 > 3 && q != null { Console.WriteLine (q -1) }
            a = A
            a.V = 5
            if a.V != null && a.V -1 == 4 { Console.WriteLine (a.V -2) }
            """ , "6" , "3");
        // 호출로 읽은 식의 '&&'는 인자 안에 있으므로 null을 확인한 것이 아님
        J.CompileErrorContains("""
            string? s = null
            bool F { bool b => return b }
            if F -1 < 0 && s != null { return s.Length }
            """ , "null을 먼저 확인");
    }

    /// <summary>auto 함수는 인자의 타입마다: 함수를 받으면 호출, 숫자를 받으면 뺄셈</summary>
    [Fact]
    public void MinusIsDecidedPerInstance()
    {
        J.Lines(Functions + """
            auto G { f => return f -3 }
            Console.WriteLine (G 10)
            Console.WriteLine (G 1.5)
            Func<int, int> h = :Neg
            Console.WriteLine (G :h)
            """ , "7" , "-1.5" , "3");
    }

    [Fact]
    public void PrefixAppliesToWholeCall()
    {
        J.Lines(Functions + """
            Dictionary<string, int> d = ["a": 1]
            if !d.ContainsKey "b" { Console.WriteLine "none" }
            Console.WriteLine (!d.ContainsKey "a")
            Console.WriteLine (-Neg 3)
            Console.WriteLine (~Neg 3)
            Console.WriteLine ((int)Math.Sqrt 17.0)
            Console.WriteLine (-Neg -3)
            Console.WriteLine (-Sub 1 2 + 3)
            Console.WriteLine (!true)
            """ , "none" , "false" , "3" , "2" , "4" , "-3" , "4" , "false");
    }

    [Fact]
    public void MinusStatements()
    {
        J.Lines("""
            using Jyuno
            total = 0
            void Add { int x => total += x }
            Add -5
            Add -2 + 1
            switch 1 [ 1 => Add -10, 2 { } ]
            auto L = { => Add -1 }
            L
            Console.WriteLine total
            """ , "-17");
    }

    [Fact]
    public void Messages()
    {
        J.CompileErrorContains(Functions + "Console.WriteLine n -1" , "뺄셈은 'x - 1'로 쓰세요");
        J.CompileErrorContains(Functions + "Neg n -1" , "뺄셈은 'x - 1'로 쓰세요");
        J.CompileErrorContains(Functions + "x = n -5 3" , "3이(가) 남아 있습니다");
        J.CompileErrorContains(Functions + "Console.WriteLine Sub 1 2" , "'WriteLine (Sub ...)'");
        J.CompileErrorContains(Functions + "Console.WriteLine - 5" , "'F -1'처럼");
        var e = J.CompileError("Nope -5");
        Assert.Single(e.Errors);
        Assert.Contains("'Nope'이(가) 정의되지 않았습니다" , e.Message);
    }

    /// <summary>두 가지로 읽어도 괄호가 겹칠 때마다 두배가 되지 않음</summary>
    [Fact]
    public void NestedMinusIsParsedInLinearTime()
    {
        const int depth = 60;
        string code = "n = 1\nreturn " + string.Concat(Enumerable.Repeat("(n -" , depth)) + "1" + new string(')' , depth);
        Assert.Equal(1L , J.Run(code , ExecutionMode.Interpret).result);
        string chain = "using Jyuno\nList<int> xs = [1]\nint F { int x => return x }\nreturn " + string.Concat(Enumerable.Repeat("(F -" , depth)) + "xs.Count" + new string(')' , depth);
        Assert.Equal(1 , J.Run(chain , ExecutionMode.Interpret).result);
        string members = "class C { C Me { int k => return this } }\nc = C\nreturn " + string.Concat(Enumerable.Repeat("(" , depth)) + "c" + string.Concat(Enumerable.Repeat(".Me -1)" , depth)) + " == c";
        Assert.Equal(true , J.Run(members , ExecutionMode.Interpret).result);
    }

    [Fact]
    public void NestedSwitchDefaultIsParsedInLinearTime()
    {
        const int depth = 60;
        string code = "a = 1\nreturn " + string.Concat(Enumerable.Repeat("switch a [ 2 => 0, " , depth)) + "a + 1" + new string(']' , depth);
        Assert.Equal(2L , J.Run(code , ExecutionMode.Interpret).result);
    }
}

/// <summary>매개변수의 기본값: 이름 바로 뒤의 상수</summary>
public class DefaultParameterTests
{
    [Fact]
    public void OmittedArgumentsUseDefaults()
    {
        J.Lines("""
            using Jyuno
            auto func { int x 1, y 2 => return x * 10 + y }
            Console.WriteLine func
            Console.WriteLine (func 5)
            Console.WriteLine (func 5 7)
            Console.WriteLine (func 5 2.5)
            Console.WriteLine (func -5)
            string Hi { string name "세상", bool loud true, char c '!' => return "안녕 " + name + (loud ? c + "" : "") }
            Console.WriteLine Hi
            Console.WriteLine (Hi "a" false)
            int Down { int x -1 => return x }
            Console.WriteLine Down
            bool None { string? s null => return s == null }
            Console.WriteLine None
            double D { double x 1 => return x / 2 }
            Console.WriteLine D
            """ , "12" , "52" , "57" , "52.5" , "-48" , "안녕 세상!" , "안녕 a" , "-1" , "true" , "0.5");
    }

    [Fact]
    public void ConstantsOfTheDeclaringPlace()
    {
        J.Lines("""
            using Jyuno
            namespace Cfg {
                const int Base = 10
                enum Mode { Slow = 1, Fast }
                int Up { int x Base * 2, int m Mode.Fast, int k (Sq 3) => return x + m + k }
                constexpr int Sq { int x 4 => return x * x }
            }
            Base = 1
            Console.WriteLine Cfg.Up
            Console.WriteLine (Cfg.Up 1)
            constexpr K = Cfg.Sq
            Console.WriteLine K
            int Rep { constexpr int n 4, int m 2 => return n * m }
            Console.WriteLine Rep
            Console.WriteLine (Rep 5)
            """.Replace("int m Mode.Fast" , "int m (int)Mode.Fast") , "31" , "12" , "16" , "8" , "10");
    }

    [Fact]
    public void MethodsConstructorsAndInterfaces()
    {
        J.Lines("""
            using Jyuno
            class V { int x 0, int y 0 => X = x
                Y = y
                int Dot { V? o null, double k 1 => return o == null ? (int)(X * k) : (int)((X * o.X + Y * o.Y) * k) }
            }
            v = V 3
            z = V
            Console.WriteLine $"{v.X} {v.Y} {z.X} {v.Dot} {v.Dot (V 2 5) 2.5}"
            class W { int q 4 => base = V q }
            w = W
            Console.WriteLine w.X
            class W1 { base = V }
            w1 = W1
            Console.WriteLine w1.X
            struct S { int a 5 => A = a }
            s = S
            Console.WriteLine s.A
            interface IP { int Go { int n 3 } }
            class PP { this IP
                int Go { int n 5 => return n } }
            pp = PP
            IP ip = pp
            Console.WriteLine $"{pp.Go} {ip.Go} {ip.Go 7}"
            """ , "3 0 0 3 15" , "4" , "0" , "5" , "5 3 7");
    }

    [Fact]
    public void Generics()
    {
        J.Lines("""
            using Jyuno
            T Pick<T> { T a, T b 0, int n 1 => return n == 1 ? a : b }
            Console.WriteLine (Pick 3)
            Console.WriteLine (Pick 3 4 2)
            Console.WriteLine (Pick 2.5)
            class Box<T> { T v, int n 7 => Val = v
                N = n
                string Show { string sep ":" => return Val + sep + N }
            }
            b = Box "s"
            Console.WriteLine b.Show
            c = Box<int> 1 2
            Console.WriteLine (c.Show "/")
            """ , "3" , "4" , "2.5" , "s:7" , "1/2");
    }

    /// <summary>컬렉션인 기본값은 부를 때마다 새 것 (바꿔도 다음 호출에 남지 않음)</summary>
    [Fact]
    public void CollectionDefaultsAreFresh()
    {
        J.Lines("""
            using Jyuno
            int Sum { List<int> xs [1, 2, 3] =>
                xs.Add 10
                total = 0
                for x in xs { total += x }
                return total
            }
            Console.WriteLine Sum
            Console.WriteLine Sum
            """ , "16" , "16");
    }

    [Fact]
    public void Errors()
    {
        J.CompileErrorContains("auto f { int x 1, y => return x }" , "기본값이 없는 매개변수 'y'");
        J.CompileErrorContains("int f { int x = 1 => return x }" , "'=' 없이");
        J.CompileErrorContains("auto l = { int x 1 => x }" , "람다의 매개변수에는 기본값");
        J.CompileErrorContains("class Q { int P, get { int i 0 => return i } }" , "프로퍼티의 매개변수에는 기본값");
        J.CompileErrorContains("struct S { int X = 0 }\nS operator+ { S a, S b 1 => return a }" , "연산자 오버로드의 매개변수에는 기본값");
        // 부르지 않아도 선언한 곳에서 오류
        J.CompileErrorContains("int f { int x \"a\" => return x }" , "'f'의 매개변수 'x'의 기본값");
        J.CompileErrorContains("n = 1\nint f { int x n => return x }" , "상수");
        J.CompileErrorContains("constexpr int f { int x (f) => return x }" , "컴파일할 때 정해지는 값");
        J.CompileErrorContains("int f { int x, int y 1 => return x }\nf" , "인자 1~2개를 받는데 0개를");
        J.CompileErrorContains("int f { int x, int y 1 => return x }\nf 1 2 3" , "인자 1~2개를 받는데 3개를");
    }

    [Fact]
    public void FunctionValuesTakeEveryParameter()
    {
        J.Lines("""
            using Jyuno
            int Add { int x, int y 1 => return x + y }
            Func<int, int, int> f = :Add
            Console.WriteLine (f 1 2)
            """ , "3");
    }

    public static class HostApi
    {
        public static string Join(string a , string b = "-" , int times = 2) => a + string.Concat(Enumerable.Repeat(b , times));
        public static string Pick(int a) => "one " + a;
        public static string Pick(int a , int b = 5) => "two " + a + b;
        public static string Kinds(string? s = null , double d = 1.5 , char c = 'x' , bool b = true , decimal m = 2.5m , long? n = null , TimeSpan t = default) => $"{s ?? "null"} {d} {c} {b} {m} {n?.ToString() ?? "null"} {t}";
        public static int Need(int a , DayOfWeek day = DayOfWeek.Friday) => a + (int)day;
    }

    static readonly Action<Runtime> host = rt => {
        rt.AddType(typeof(HostApi));
        rt.AddFunction("Times" , (int x , int by = 3) => x * by);
    };

    [Fact]
    public void HostFunctionsUseCSharpDefaults()
    {
        J.LinesWith(host , """
            using Jyuno
            Console.WriteLine (HostApi.Join "a")
            Console.WriteLine (HostApi.Join "a" "+")
            Console.WriteLine (HostApi.Join "a" "+" 1)
            Console.WriteLine (HostApi.Pick 1)
            Console.WriteLine (HostApi.Pick 1 2)
            Console.WriteLine (Times 4)
            Console.WriteLine (Times -4 5)
            """ , "a--" , "a++" , "a+" , "one 1" , "two 12" , "12" , "-20");
        Assert.Equal("null 1.5 x True 2.5 null 00:00:00" , Interpreted("return HostApi.Kinds"));
        Assert.Contains("인자 0~7개를 받는데 8개를" , J.CompileError("HostApi.Kinds null 1.0 'a' true 1.0m null (HostApi.Kinds) 1" , host).Message);

        static object? Interpreted(string code)
        {
            var a = J.Run(code , ExecutionMode.Interpret , host).result;
            Assert.Equal(a , J.Run(code , ExecutionMode.Jit , host).result);
            Assert.Equal(a , J.RunAot(code , host).result);
            return a;
        }
    }
}
