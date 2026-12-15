namespace Jyuno.Tests;

/// <summary>2.0-preview.5: private 멤버, 프로퍼티(get/set), 인덱서(this[]), 식 하나인 본문의 return 생략 (네 실행 방식 모두)</summary>
public class PropertyTests
{
    [Fact]
    public void ProposalExamples()
    {
        // 제안한 예제 그대로 (BitSet의 get은 int를 돌려주고, C처럼 0이 아니면 true: 형변환 옵션 관대)
        J.LinesWith(J.Lenient , """
            using Jyuno
            class Date {
                private day = 11
                int Day, get { return day }, private set { x => day = x }
                void Next { Day += 1 }
            }
            class BitSet { size =>
                private data = int[] size
                bool this[], get { x => data[x/32] & (1 << (x % 32)) }, set { x, on =>
                    if on {
                        data[x/32] |= 1 << (x % 32)
                    } else {
                        data[x/32] &= ~(1 << (x % 32))
                    }
                }
            }
            d = Date
            Console.WriteLine d.Day
            d.Next
            Console.WriteLine d.Day
            b = BitSet 4
            b[3] = true
            b[40] = true
            b[100] = true
            b[40] = false
            Console.WriteLine [b[2], b[3], b[40], b[100]]
            """ , "11" , "12" , "[false, true, false, true]");
    }

    [Fact]
    public void ImplicitReturn()
    {
        J.Lines("""
            using Jyuno
            auto Twice { x => x * 2 }
            long Square { long x => x * x }
            constexpr string Hello { string name => "Hello, " + name }
            int Five { => 5 }
            auto Log { msg => Console.WriteLine msg }
            struct Vec { double x, double y =>
                X = x
                Y = y
                double Length { => Math.Sqrt (X * X + Y * Y) }
                Vec Scale { double k => Vec (X * k) (Y * k) }
            }
            Vec operator+ { Vec a, Vec b => Vec (a.X + b.X) (a.Y + b.Y) }
            Console.WriteLine (Twice 21)
            Console.WriteLine (Square 9)
            Console.WriteLine (Hello "Jyuno")
            Console.WriteLine Five
            Log "log"
            v = (Vec 3 4).Scale 2
            Console.WriteLine v.Length
            Console.WriteLine (v + (Vec 1 1))
            """ , "42" , "81" , "Hello, Jyuno" , "5" , "log" , "10" , "Vec { X = 7, Y = 9 }");
    }

    [Fact]
    public void PropertiesReadAndWrite()
    {
        J.Lines("""
            using Jyuno
            class Temperature {
                private celsius = 0.0
                double Celsius, get { celsius }, set { v =>
                    if v < -273.15 {
                        throw "too cold"
                    }
                    celsius = v
                }
                double Fahrenheit, get { => celsius * 9 / 5 + 32 }, set { f => Celsius = (f - 32) * 5 / 9 }
                string Label, get { return Celsius + "C" }
            }
            t = Temperature
            t.Celsius = 100
            Console.WriteLine t.Fahrenheit
            t.Fahrenheit = 32
            Console.WriteLine t.Label
            t.Celsius += 5
            t.Celsius *= 2
            Console.WriteLine t.Celsius
            try {
                t.Celsius = -300
            } catch e {
                Console.WriteLine e.Value
            }
            Console.WriteLine t
            """ , "212" , "0C" , "10" , "too cold" , "Temperature { celsius = 10 }");
    }

    [Fact]
    public void PropertiesInsideTheType()
    {
        // 타입 안에서는 이름만으로 (this.이름도 됨), 생성자의 'Count = 1'은 필드를 만들지 않고 set을 부름
        J.Lines("""
            using Jyuno
            class Counter { start =>
                private count = 0
                List<string> log = []
                int Count, get { count }, set { v =>
                    log.Add ("set " + v)
                    count = v
                }
                Count = start
                void Add { int n =>
                    Count += n
                    this.Count = this.Count + n
                }
                string Log, get { String.Join "," log }
            }
            c = Counter 1
            c.Add 2
            Console.WriteLine c.Count
            Console.WriteLine c.Log
            Console.WriteLine c
            """ , "5" , "set 1,set 3,set 5" , "Counter { count = 5, log = [set 1, set 3, set 5] }");
    }

    [Fact]
    public void StructProperties()
    {
        J.Lines("""
            using Jyuno
            struct Point { x, y =>
                private X = x
                private Y = y
                long PX, get { X }, set { v => X = v }
                long Sum, get { X + Y }
            }
            p = Point 1 2
            p.PX += 10
            q = p
            q.PX = 0
            Console.WriteLine [p.PX, q.PX, p.Sum]
            class Holder {
                Point P = Point 5 6
                List<Point> Ps = [Point 7 8]
            }
            h = Holder
            h.P.PX *= 3
            Console.WriteLine h.P.PX
            Console.WriteLine h.Ps[0].Sum
            """ , "[11, 0, 13]" , "15" , "15");
    }

    [Fact]
    public void Indexers()
    {
        J.Lines("""
            using Jyuno
            class Grid { int w, int h =>
                private cells = long[w * h]
                private W = w
                long this[], get { int x, int y => cells[y * W + x] }, set { int x, int y, v => cells[y * W + x] = v }
                long Total { =>
                    long sum = 0
                    for c in cells { sum += c }
                    return sum
                }
            }
            g = Grid 3 2
            g[1, 1] = 5
            g[2, 0] += 4
            g[2, 0] *= 10
            Console.WriteLine [g[1, 1], g[2, 0], g[0, 0]]
            Console.WriteLine g.Total
            class Names {
                private items = Dictionary.New
                string this[], get { string key => items.GetOrDefault key "?" }, set { key, value => items[key] = value }
                int Count, get { items.Count }
                bool Has { string key => this[key] != "?" }
            }
            n = Names
            n["a"] = "apple"
            n["b"] = "bee"
            n["a"] += "!"
            Console.WriteLine [n["a"], n["b"], n["zz"]]
            Console.WriteLine n.Count
            Console.WriteLine [(n.Has "b"), (n.Has "c")]
            """ , "[5, 40, 0]" , "45" , "[apple!, bee, ?]" , "2" , "[true, false]");
    }

    [Fact]
    public void GenericIndexAndSideEffectsOnce()
    {
        // 타입을 적지 않은 인덱스는 auto 함수처럼 쓰는 곳의 타입마다. 복합 대입은 받는 객체와 인덱스를 한번만 계산
        J.Lines("""
            using Jyuno
            class Echo {
                string this[], get { k => "[" + k + "]" }
            }
            e = Echo
            Console.WriteLine (e[1] + e["a"] + e['c'])
            class Store {
                long[] data = long[4]
                long this[], get { int i => data[i] }, set { int i, v => data[i] = v }
            }
            calls = 0
            st = Store
            Store Get {
                calls += 1
                return st
            }
            int Next {
                calls += 10
                return 2
            }
            (Get)[Next] += 7
            (Get)[Next] += 1
            Console.WriteLine [st[2], calls]
            """ , "[1][a][c]" , "[8, 22]");
    }

    [Fact]
    public void VirtualProperties()
    {
        // 클래스의 프로퍼티는 메서드처럼 다시 정의함 (적지 않은 get이나 set은 부모 것)
        J.Lines("""
            using Jyuno
            class Shape {
                private name = "shape"
                string Name, get { name }, set { v => name = v }
                double Area, get { 0.0 }
                string Describe { => Name + " " + Area }
            }
            class Square { side =>
                base = Shape
                double Side = side
                double Area, get { Side * Side }
                string Name, get { "square:" + base.Name }
            }
            List<Shape> all = [Shape, Square 3]
            for s in all {
                Console.WriteLine s.Describe
            }
            sq = Square 2
            sq.Name = "box"
            Console.WriteLine sq.Name
            Shape sh = sq
            Console.WriteLine sh.Area
            """ , "shape 0" , "square:shape 9" , "square:box" , "4");
    }

    [Fact]
    public void BaseProperty()
    {
        // base.P는 부모의 get/set을 바로 부름
        J.Lines("""
            using Jyuno
            class Account {
                private balance = 0
                long Balance, get { balance }, set { v => balance = v }
            }
            class Audited {
                base = Account
                List<long> History = []
                long Balance, set { v =>
                    History.Add v
                    base.Balance = v
                }
            }
            a = Audited
            a.Balance = 10
            a.Balance += 5
            Console.WriteLine a.Balance
            Console.WriteLine a.History
            Account plain = a
            plain.Balance = 1
            Console.WriteLine a.History
            """ , "15" , "[10, 15]" , "[10, 15, 1]");
    }

    [Fact]
    public void ImportedTypes()
    {
        var d = Path.Combine(Path.GetTempPath() , "jyuno-prop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        try
        {
            File.WriteAllText(Path.Combine(d , "lib.uno") , """
                class Stack2 {
                    private List<long> items = []
                    long Top, get { items[items.Count - 1] }
                    long this[], get { int i => items[i] }
                    void Push { long x => items.Add x }
                    private void Hidden { }
                }
                """);
            var output = J.Output("""
                import "lib.uno"
                s = Stack2
                s.Push 4
                s.Push 9
                Jyuno.Console.WriteLine [s.Top, s[0]]
                """ , rt => rt.Import = ImportPolicy.Directories(d) , file: Path.Combine(d , "main.uno"));
            Assert.Equal("[9, 4]\n" , output);
            var rt = J.NewRuntime();
            rt.Import = ImportPolicy.Directories(d);
            var e = Assert.Throws<JyunoCompileException>(() => rt.Compile("import \"lib.uno\"\ns = Stack2\ns.Hidden" , Path.Combine(d , "main.uno")));
            Assert.Contains("private 메서드" , e.Message);
        }
        finally
        {
            Directory.Delete(d , true);
        }
    }

    [Fact]
    public void PrivateMethodsAreNotVirtual()
    {
        // private 메서드는 그 타입 안에서만 부르고, 자식의 같은 이름 메서드는 다시 정의가 아님 (C#과 같음)
        J.Lines("""
            using Jyuno
            class Base {
                private string Kind { "base" }
                string Show { => "Base:" + Kind }
            }
            class Child {
                base = Base
                string Kind { "child" }
                string Mine { => "Child:" + Kind }
            }
            c = Child
            Console.WriteLine c.Show
            Console.WriteLine c.Mine
            Console.WriteLine c.Kind
            """ , "Base:base" , "Child:child" , "child");
    }

    [Fact]
    public void PrivateInsideTheTypeAndOperators()
    {
        // 같은 타입의 다른 객체의 private 멤버, 타입 본문에 선언한 연산자 오버로드, 메서드 안의 람다에서 씀
        J.Lines("""
            using Jyuno
            class Money { long cents =>
                private value = cents
                Money operator+ { Money a, Money b => Money (a.value + b.value) }
                bool Same { Money other => other.value == value }
                long Sum { Money[] items => items.Fold 0 { acc, m => acc + m.value } }
                string Text, get { (value / 100) + "." + (String.PadLeft ((value % 100) + "") 2 '0') }
            }
            a = (Money 150) + (Money 275)
            Console.WriteLine a.Text
            Console.WriteLine (a.Same (Money 425))
            Console.WriteLine (a.Sum [Money 1, Money 2])
            """ , "4.25" , "true" , "3");
    }

    [Fact]
    public void NullConditionalProperty()
    {
        J.Lines("""
            using Jyuno
            class Node { v =>
                private value = v
                long Value, get { value }
            }
            Node? n = null
            Console.WriteLine (n?.Value ?? -1)
            n = Node 7
            Console.WriteLine (n?.Value ?? -1)
            """ , "-1" , "7");
    }

    [Fact]
    public void PrivateFieldsAreShownAndCompared()
    {
        // private은 스크립트에서 이름으로 쓰는 것만 막음: 출력, ==, Json에는 그대로
        J.Lines("""
            using Jyuno
            struct Key { a, b =>
                private A = a
                B = b
            }
            Console.WriteLine (Key 1 2)
            Console.WriteLine ((Key 1 2) == (Key 1 2))
            Console.WriteLine ((Key 1 2) == (Key 3 2))
            Console.WriteLine (Json.Stringify (Key 1 2))
            """ , "Key { A = 1, B = 2 }" , "true" , "false" , "{\"A\":1,\"B\":2}");
    }

    [Fact]
    public void RuntimeErrorsInsideAccessorsMatch() =>
        J.Throws<JyunoException>("""
            using Jyuno
            class Bag {
                private items = int[2]
                int this[], get { int i => items[i] }
                int Count, get { items.Length }
            }
            b = Bag
            Console.WriteLine b.Count
            Console.WriteLine b[5]
            """);

    [Theory]
    [InlineData("class A {\n    private x = 1\n}\na = A\nb = a.x" , "'x'은(는) 'A'의 private 필드라서 여기서 쓸수 없습니다.")]
    [InlineData("class A {\n    private x = 1\n}\na = A\na.x = 2" , "'x'은(는) 'A'의 private 필드라서")]
    [InlineData("class A {\n    private void Hide { }\n}\na = A\na.Hide" , "'Hide'은(는) 'A'의 private 메서드라서 여기서 부를수 없습니다.")]
    [InlineData("class A {\n    private x = 1\n}\nclass B {\n    base = A\n    long Get { => x }\n}" , "'x'은(는) 'A'의 private 필드라서")]
    [InlineData("class A {\n    private int P, get { 1 }\n}\na = A\nb = a.P" , "'P'은(는) 'A'의 private 프로퍼티라서")]
    [InlineData("class A {\n    v = 0\n    int P, get { v }, private set { x => v = x }\n}\na = A\na.P = 3" , "'A.P'의 set은(는) private이라서 여기서 대입할수 없습니다.")]
    [InlineData("class A {\n    int P, get { 1 }\n}\na = A\na.P = 3" , "프로퍼티 'A.P'은(는) 읽기 전용입니다.")]
    [InlineData("class A {\n    v = 0\n    int P, set { x => v = x }\n}\na = A\nb = a.P" , "프로퍼티 'A.P'에는 get이 없어서 읽을수 없습니다.")]
    [InlineData("class A {\n    int P, get { 1 }\n}\na = A\na.P += 1" , "읽기 전용")]
    [InlineData("class A { }\na = A\nb = a[0]" , "'A'에는 인덱서가 없습니다.")]
    [InlineData("class A {\n    int this[], get { int i => i }\n}\na = A\nb = a[^1]" , "인덱서에는 끝에서 센 인덱스(^)를 쓸수 없습니다.")]
    [InlineData("class A {\n    int this[], get { int i => i }\n}\na = A\na[0] = 1" , "'A'의 인덱서은(는) 읽기 전용입니다.")]
    [InlineData("private x = 1" , "private은 클래스와 구조체 본문에서 필드, 메서드, 프로퍼티 앞에만 씁니다.")]
    [InlineData("private void F { }" , "private은 클래스와 구조체 본문에서")]
    [InlineData("class A {\n    void F {\n        private y = 1\n    }\n}" , "private은 클래스와 구조체 본문에서")]
    [InlineData("int P, get { 1 }" , "프로퍼티는 클래스와 구조체 본문에만 선언할수 있습니다.")]
    [InlineData("class A {\n    auto P, get { 1 }\n}" , "프로퍼티에는 타입을 적어야 합니다.")]
    [InlineData("class A {\n    int P, get { 1 }, get { 2 }\n}" , "프로퍼티에 get이 두번 있습니다.")]
    [InlineData("class A {\n    v = 0\n    int P, get { v }, priavte set { x => v = x }\n}" , "'priavte'은(는) 접근제한자가 아닙니다.")]
    [InlineData("class A {\n    int P, get { x => x }\n}" , "프로퍼티 'P'의 get에는 매개변수가 없습니다.")]
    [InlineData("class A {\n    int P, set { }\n}" , "프로퍼티 'P'의 set은 넣을 값 하나를 매개변수로 받습니다.")]
    [InlineData("class A {\n    int P, set { string v => }\n}" , "set이 받는 값의 타입은 'int'입니다.")]
    [InlineData("class A {\n    int this[], get { 1 }\n}" , "인덱서의 get은 인덱스를 매개변수로 받습니다.")]
    [InlineData("class A {\n    int this[], get { int i => i }, set { v => }\n}" , "인덱서의 set은 인덱스와 넣을 값을 매개변수로 받습니다.")]
    [InlineData("class A {\n    int this[], get { int i => i }\n    int this[], get { long i => 1 }\n}" , "인덱서가 이미 있습니다.")]
    [InlineData("class A {\n    int P = 1\n    int P, get { 1 }\n}" , "'P'은(는) 이미 프로퍼티 이름입니다.")]
    [InlineData("class A {\n    int P, get { 1 }\n    void P { }\n}" , "'P'은(는) 이미 프로퍼티 이름입니다.")]
    [InlineData("class A {\n    private int P, private get { 1 }\n}" , "프로퍼티 'P'이(가) 이미 private입니다.")]
    [InlineData("class A {\n    v = 0\n    int P, private get { 1 }, private set { x => v = x }\n}" , "get과 set이 모두 private이면")]
    [InlineData("class A {\n    int P, get { 1 }\n}\nclass B {\n    base = A\n    long P, get { 2 }\n}" , "프로퍼티 'P'의 타입 'long'이(가) 부모 'A'의 것('int')과 다릅니다.")]
    [InlineData("class A {\n    void M { }\n}\nclass B {\n    base = A\n    private void M { }\n}" , "부모 'A'에 있는 public 메서드라서 private으로 다시 정의할수 없습니다.")]
    [InlineData("class A {\n    private x = 1\n}\nclass B {\n    base = A\n    private x = 2\n}" , "'x'은(는) 부모 'A'에 이미 있는 필드입니다.")]
    [InlineData("interface I { void M }\nclass A {\n    this I\n    private void M { }\n}" , "private이라서 인터페이스 'I'의 메서드가 될수 없습니다.")]
    [InlineData("interface I {\n    int P, get { return 1 }\n}" , "인터페이스의 프로퍼티에는 본문을 쓸수 없습니다.")]
    [InlineData("interface I {\n    int P, private get\n}" , "인터페이스의 프로퍼티에는 private을 쓸수 없습니다.")]
    [InlineData("interface I {\n    int P, get\n}\nclass A {\n    this I\n    P = 1\n}" , "'A'에 인터페이스 'I'의 프로퍼티 'int P'의 get이 없습니다. (필드가 아니라 프로퍼티")]
    [InlineData("interface I {\n    private void M\n}" , "인터페이스의 메서드에는 private을 쓸수 없습니다.")]
    [InlineData("class A {\n    private Vec operator+ { A a, A b => a }\n}" , "연산자 오버로드에는 private을 쓸수 없습니다.")]
    [InlineData("struct S {\n    v = 0\n    long P, get { v }, set { x => v = x }\n}\nS Make { => S }\nMake.P = 3" , "변수가 아닌 구조체 값(함수의 결과 등)의 프로퍼티에는 대입할수 없습니다.")]
    [InlineData("struct S {\n    v = 0\n    long P, get { v }, set { x => v = x }\n}\nList<S> xs = [S]\nxs[0].P = 3" , "리스트나 배열 안의 구조체 값은 프로퍼티에 바로 대입할수 없습니다.")]
    [InlineData("int F { x => Jyuno.Console.WriteLine x }\nF 1" , "함수 'F'이(가) 값을 반환해야 합니다.")]
    public void CompileErrors(string code , string message) => J.CompileErrorContains(code , message);
}
