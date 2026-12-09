namespace Jyuno.Tests;

/// <summary>2.0-preview.5: 배열 문법 (T[n], T[] n, 컬렉션 식, 범위, 스프레드)과 Array 모듈, Tuple</summary>
public class ArrayTests
{
    [Fact]
    public void CreatesArrays()
    {
        J.Lines("""
            using Jyuno
            struct Vec { int X ; int Y }
            arr = int[5]
            arr[1] = 3
            Console.WriteLine arr
            cs = char[66, 'b', 'c']
            Console.WriteLine cs
            ss = string[2]
            Console.WriteLine (ss[0] == "" && ss[1].Length == 0)
            vs = Vec[2]
            Console.WriteLine vs[1]
            ls = List<long>[2]
            ls[0].Add 1
            Console.WriteLine [ls[0].Count, ls[1].Count]
            n = 3
            zs = int[] n
            Console.WriteLine zs.Length
            ws = Vec[] 2
            Console.WriteLine ws.Length
            long[] e = long[0]
            Console.WriteLine e
            int[] none
            Console.WriteLine none.Length
            ds = double[1.5, 2]
            Console.WriteLine ds
            """ ,
            "[0, 3, 0, 0, 0]" , "[B, b, c]" , "true" , "Vec { X = 0, Y = 0 }" , "[1, 0]" , "3" , "2" , "[]" , "0" , "[1.5, 2]");
    }

    [Fact]
    public void CollectionExpressionsAreTargetTyped()
    {
        J.Lines("""
            using Jyuno
            xs = [1, 2, 3]
            Console.WriteLine xs.Length
            List<long> l = [1, 2]
            l.Add 3
            Console.WriteLine l
            HashSet<string> s = ["a", "b", "a"]
            Console.WriteLine s.Count
            int[][] grid = [[1, 2], [3]]
            Console.WriteLine grid[1][0]
            auto count { List<long> items => return items.Count }
            Console.WriteLine (count [4, 5, 6])
            auto size { items => return items.Length }
            Console.WriteLine (size [4, 5])
            float[] fs = [0.5f, 1]
            Console.WriteLine fs
            words = ["b", "a"]
            words.Sort
            Console.WriteLine words
            """ ,
            "3" , "[1, 2, 3]" , "2" , "3" , "3" , "2" , "[0.5, 1]" , "[a, b]");
    }

    [Fact]
    public void IndexesSlicesAndFromEnd()
    {
        J.Lines("""
            using Jyuno
            arr = [1, 2, 3, 4]
            dp = long[5]
            for i in Array.Range 4 {
                dp[i + 1] = dp[i] + arr[i]
            }
            Console.WriteLine dp
            Console.WriteLine arr[1..^1]
            Console.WriteLine arr[..2]
            Console.WriteLine arr[2..]
            Console.WriteLine arr[^2..]
            Console.WriteLine arr[..]
            Console.WriteLine arr[^1]
            arr[^1] = 9
            arr[^2] += 10
            Console.WriteLine arr
            Console.WriteLine "hello"[1..3]
            Console.WriteLine "hello"[^1]
            List<string> names = ["a", "b", "c"]
            tail = names[1..]
            tail.Add "d"
            Console.WriteLine tail
            Console.WriteLine names[^1]
            calls = 0
            auto make { =>
                calls += 1
                return [5, 6, 7]
            }
            Console.WriteLine make[^1]
            Console.WriteLine calls
            """ ,
            "[0, 1, 3, 6, 10]" , "[2, 3]" , "[1, 2]" , "[3, 4]" , "[3, 4]" , "[1, 2, 3, 4]" , "4" , "[1, 2, 13, 9]" , "el" , "o" ,
            "[b, c, d]" , "c" , "7" , "1");
    }

    [Fact]
    public void Spreads()
    {
        J.Lines("""
            using Jyuno
            xs = [1, 2]
            ys = [0, ...xs, 9, ...xs]
            Console.WriteLine ys
            List<long> l = [...ys, 10]
            l.Add 11
            Console.WriteLine l
            cs = [...("hi"), '!']
            Console.WriteLine cs
            HashSet<long> s = [3, 3, 4]
            Console.WriteLine [...s]
            empty = [...xs[2..]]
            Console.WriteLine empty.Length
            char[] more = char[...cs, 65]
            Console.WriteLine more
            """ ,
            "[0, 1, 2, 9, 1, 2]" , "[0, 1, 2, 9, 1, 2, 10, 11]" , "[h, i, !]" , "[3, 4]" , "0" , "[h, i, !, A]");
    }

    [Theory]
    [InlineData("xs = [1, 2]\nxs.Add 3" , "'Add'은(는) 리스트의 멤버입니다")]
    [InlineData("xs = [1, 2]\nxs[0..1] = [3]" , "범위(a..b)에는 대입할수 없습니다")]
    [InlineData("xs = [1, 2]\ny = xs[0, 1]" , "인덱스는 하나만 씁니다")]
    [InlineData("x = 1..2" , "남아 있습니다")]
    [InlineData("xs = [1, ...2]" , "펼칠수 없습니다")]
    [InlineData("xs = void[3]" , "'void'은(는) 여기에 쓸수 없습니다")]
    [InlineData("xs = char[70000, 'a']" , "char의 범위")]
    [InlineData("xs = [1, \"a\"]" , "컬렉션의 원소")]
    public void ArrayCompileErrors(string code , string message) =>
        Assert.Contains(message , J.CompileError(code).Message);

    [Fact]
    public void RangeErrorsMatch()
    {
        Assert.Equal("인덱스가 범위를 벗어났습니다." , J.Throws<JyunoException>("xs = [1, 2, 3]\nreturn xs[2..1]").Message);
        Assert.Equal("인덱스가 범위를 벗어났습니다." , J.Throws<JyunoException>("xs = [1, 2, 3]\nreturn xs[^4]").Message);
        Assert.Equal("인덱스가 범위를 벗어났습니다." , J.Throws<JyunoException>("return \"abc\"[1..5]").Message);
    }

    [Fact]
    public void ArrayModuleBasics()
    {
        J.Lines("""
            using Jyuno
            long[] xs = [3, 1, 4, 1, 5]
            Console.WriteLine (xs.Map { x => x * 2 })
            Console.WriteLine (Array.Map xs { x => "n" + x })
            Console.WriteLine (xs.Mapi { i, x => i * x })
            Console.WriteLine (xs.Fold 0 { s, x => s + x })
            Console.WriteLine (xs.FoldBack "" { x, s => s + x })
            Console.WriteLine (xs.Filter { x => x > 1 })
            Console.WriteLine (xs.Reduce { a, b => a * b })
            Console.WriteLine (xs.ReduceBack { a, b => a - b })
            Console.WriteLine (xs.Scan 0 { s, x => s + x })
            Console.WriteLine (xs.ScanBack 0 { x, s => s + x })
            Console.WriteLine [xs.Sum, xs.Max, xs.Min]
            Console.WriteLine xs.Average
            Console.WriteLine (xs.SumBy { x => x * 2 })
            Console.WriteLine (["bb", "a", "ccc"].MaxBy { s => s.Length })
            Console.WriteLine (["bb", "a", "ccc"].MinBy { s => s.Length })
            Console.WriteLine xs.Distinct
            Console.WriteLine (xs.Except [1, 5])
            Console.WriteLine xs.Rev
            Console.WriteLine (xs.SortBy { x => -x })
            Console.WriteLine xs.SortDescending
            Console.WriteLine (xs.SortWith { a, b => (int)(a - b) })
            Console.WriteLine xs
            ys = Array.Copy xs
            ys.SortInPlace
            Console.WriteLine ys
            ys.SortInPlaceBy { x => x % 3 }
            Console.WriteLine ys
            Console.WriteLine [xs.Head, xs.Last, xs.Length]
            Console.WriteLine xs.Tail
            Console.WriteLine (xs.Exists { x => x > 4 })
            Console.WriteLine (xs.ForAll { x => x > 0 })
            Console.WriteLine (xs.Find { x => x > 3 })
            Console.WriteLine (xs.FindBack { x => x < 3 })
            Console.WriteLine (xs.FindIndex { x => x == 1 })
            Console.WriteLine (xs.FindIndexBack { x => x == 1 })
            Console.WriteLine (xs.TryFindIndex { x => x > 9 })
            """ ,
            "[6, 2, 8, 2, 10]" , "[n3, n1, n4, n1, n5]" , "[0, 1, 8, 3, 20]" , "14" , "51413" , "[3, 4, 5]" , "60" , "10" ,
            "[0, 3, 4, 8, 9, 14]" , "[14, 11, 10, 6, 5, 0]" , "[14, 5, 1]" , "2.8" , "28" , "ccc" , "a" , "[3, 1, 4, 5]" , "[3, 4]" ,
            "[5, 1, 4, 1, 3]" , "[5, 4, 3, 1, 1]" , "[5, 4, 3, 1, 1]" , "[1, 1, 3, 4, 5]" , "[3, 1, 4, 1, 5]" , "[1, 1, 3, 4, 5]" ,
            "[3, 1, 1, 4, 5]" , "[3, 5, 5]" , "[1, 4, 1, 5]" , "true" , "true" , "4" , "1" , "1" , "3" , "null");
    }

    [Fact]
    public void ArrayModuleShapes()
    {
        J.Lines("""
            using Jyuno
            xs = [1, 2, 3, 4, 5]
            Console.WriteLine (Array.Create 3 'x')
            Console.WriteLine (Array.Init 4 { i => i * i })
            Console.WriteLine (Array.Replicate 2 "ab")
            Console.WriteLine (Array.Singleton 7)
            int[] empty = Array.Empty
            Console.WriteLine empty.IsEmpty
            Console.WriteLine (xs.Append [6, 7])
            Console.WriteLine (Array.Concat [[1], [2, 3], []])
            Console.WriteLine (xs.Sub 1 3)
            Console.WriteLine (xs.Take 2)
            Console.WriteLine (xs.Skip 3)
            Console.WriteLine (xs.Truncate 9)
            Console.WriteLine (xs.TakeWhile { x => x < 3 })
            Console.WriteLine (xs.SkipWhile { x => x < 3 })
            Console.WriteLine (xs.ChunkBySize 2)
            Console.WriteLine (xs.SplitInto 3)
            Console.WriteLine (xs.Windowed 3)
            Console.WriteLine (Array.Transpose [[1, 2, 3], [4, 5, 6]])
            Console.WriteLine (xs.InsertAt 1 9)
            Console.WriteLine (xs.InsertManyAt 0 [7, 8])
            Console.WriteLine (xs.RemoveAt 0)
            Console.WriteLine (xs.RemoveManyAt 1 3)
            Console.WriteLine (xs.UpdateAt 4 0)
            Console.WriteLine (xs.Permute { i => (i + 1) % 5 })
            Console.WriteLine (xs.Collect { x => int[x] })
            target = int[6]
            Array.Blit xs 1 target 2 3
            Console.WriteLine target
            target.Fill 0 2 7
            Console.WriteLine target
            Console.WriteLine (Array.OfList (List.New))
            Console.WriteLine (xs.CompareWith [1, 2, 4] { a, b => a - b })
            Console.WriteLine (Array.Map2 xs [10, 20, 30, 40, 50] { a, b => a + b })
            Console.WriteLine (Array.Map3 [1, 2] [3, 4] [5, 6] { a, b, c => a * b * c })
            total = 0
            xs.Iteri { i, x => total += i * x }
            Array.Iter2 xs xs { a, b => total += a * b }
            Console.WriteLine total
            Console.WriteLine (Array.Exists2 [1, 2] [2, 1] { a, b => a > b })
            Console.WriteLine (Array.ForAll2 [1, 2] [2, 3] { a, b => a < b })
            Console.WriteLine (Array.Fold2 [1, 2] [3, 4] 0 { s, a, b => s + a * b })
            """ ,
            "[x, x, x]" , "[0, 1, 4, 9]" , "[ab, ab]" , "[7]" , "true" , "[1, 2, 3, 4, 5, 6, 7]" , "[1, 2, 3]" , "[2, 3, 4]" ,
            "[1, 2]" , "[4, 5]" , "[1, 2, 3, 4, 5]" , "[1, 2]" , "[3, 4, 5]" , "[[1, 2], [3, 4], [5]]" , "[[1, 2], [3, 4], [5]]" ,
            "[[1, 2, 3], [2, 3, 4], [3, 4, 5]]" , "[[1, 4], [2, 5], [3, 6]]" , "[1, 9, 2, 3, 4, 5]" , "[7, 8, 1, 2, 3, 4, 5]" ,
            "[2, 3, 4, 5]" , "[1, 5]" , "[1, 2, 3, 4, 0]" , "[5, 1, 2, 3, 4]" , "[0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]" ,
            "[0, 0, 2, 3, 4, 0]" , "[7, 7, 2, 3, 4, 0]" , "[]" , "-1" , "[11, 22, 33, 44, 55]" , "[15, 48]" , "95" , "true" , "true" , "11");
    }

    [Fact]
    public void OptionsAndTuples()
    {
        J.Lines("""
            using Jyuno
            long[] xs = [1, 2, 3, 4]
            words = ["one", "three"]
            Console.WriteLine (xs.TryFind { x => x > 2 })
            Console.WriteLine (xs.TryFind { x => x > 9 })
            Console.WriteLine (words.TryFind { w => w.Length > 3 })
            Console.WriteLine ((words.TryFind { w => w.Length > 9 }) ?? "none")
            Console.WriteLine [xs.TryHead, xs.TryLast, xs.TryItem 9]
            Console.WriteLine (words.TryHead ?? "")
            Console.WriteLine (int[0]).TryExactlyOne
            Console.WriteLine (xs.Choose { x => x % 2 == 0 ? x * 10 : null })
            Console.WriteLine (xs.Choose { x => x > 2 ? "n" + x : null })
            Console.WriteLine (xs.Pick { x => x > 1 ? "p" + x : null })
            Console.WriteLine (xs.TryPick { x => x > 8 ? x : null })
            t = Tuple.Create 1 "a"
            Console.WriteLine t
            Console.WriteLine [t.Item1]
            Console.WriteLine (t == (Tuple.Create 1 "a"))
            Tuple<long, double, string> t3 = Tuple.Create 2 0.5 "z"
            Console.WriteLine t3.Item3
            Console.WriteLine (xs.Zip ["a", "b", "c", "d"])
            Console.WriteLine (Array.Unzip [Tuple.Create 1 'x', Tuple.Create 2 'y'])
            Console.WriteLine xs.Pairwise
            Console.WriteLine ["a", "b"].Indexed
            Console.WriteLine (xs.Partition { x => x % 2 == 0 })
            Console.WriteLine (xs.SplitAt 1)
            Console.WriteLine (["ab", "cd", "a"].GroupBy { s => s.Length })
            Console.WriteLine (["ab", "cd", "a"].CountBy { s => s[0] })
            Console.WriteLine ([1, 2].AllPairs ['x', 'y'])
            Console.WriteLine (xs.MapFold 0 { s, x => Tuple.Create (x * 2) (s + x) })
            Console.WriteLine (Array.Unfold 1 { s => s > 20 ? null : (Tuple.Create s (s * 3)) })
            Console.WriteLine (Array.Zip3 [1] ["b"] [true])
            Dictionary<Tuple<long, long>, string> d = [:]
            d[Tuple.Create 1 2] = "x"
            Console.WriteLine d[Tuple.Create 1 2]
            """ ,
            "3" , "null" , "three" , "none" , "[1, 4, null]" , "one" , "null" , "[20, 40]" , "[n3, n4]" , "p2" , "null" , "(1, a)" , "[1]" , "true" ,
            "z" , "[(1, a), (2, b), (3, c), (4, d)]" , "([1, 2], [x, y])" , "[(1, 2), (2, 3), (3, 4)]" , "[(0, a), (1, b)]" ,
            "([2, 4], [1, 3])" , "([1], [2, 3, 4])" , "[(2, [ab, cd]), (1, [a])]" , "[(a, 2), (c, 1)]" , "[(1, x), (1, y), (2, x), (2, y)]" ,
            "([2, 4, 6, 8], 10)" , "[1, 3, 9]" , "[(1, b, true)]" , "x");
    }

    [Fact]
    public void SeededRandomFunctionsMatchEverywhere()
    {
        // 배열을 섞는 순서는 리스트의 Shuffle과 같음
        string shuffled = J.Output("""
            using Jyuno
            List<long> l = [1, 2, 3, 4, 5, 6]
            l.Shuffle (Random.New 7)
            Console.WriteLine l
            """).TrimEnd();
        J.Lines("""
            using Jyuno
            xs = [1, 2, 3, 4, 5, 6]
            Console.WriteLine (xs.RandomShuffleWith (Random.New 7))
            Console.WriteLine (xs.RandomSampleWith 3 (Random.New 7))
            Console.WriteLine (xs.RandomChoicesWith 4 (Random.New 3))
            Console.WriteLine (xs.RandomChoiceWith (Random.New 9))
            k = 0.0
            Console.WriteLine (xs.RandomChoiceBy { => k += 0.25 ; return k })
            ys = Array.Copy xs
            ys.RandomShuffleInPlaceWith (Random.New 7)
            Console.WriteLine ys
            Console.WriteLine (xs.RandomShuffle.Length)
            """ ,
            shuffled , "[1, 4, 2]" , "[2, 6, 6, 4]" , "5" , "2" , shuffled , "6");
    }

    [Theory]
    [InlineData("return Array.Head (int[0])" , "빈 배열입니다.")]
    [InlineData("return Array.Zip [1] [1, 2]" , "배열의 길이가 다릅니다.")]
    [InlineData("return [1].Find { x => x > 1 }" , "조건에 맞는 원소가 없습니다.")]
    [InlineData("return [1, 2].Take 3" , "인덱스가 범위를 벗어났습니다.")]
    [InlineData("return Array.Create (-1) 0" , "개수는 0 이상이어야 합니다.")]
    [InlineData("return [1].ChunkBySize 0" , "크기는 1 이상이어야 합니다.")]
    [InlineData("return [1, 2].Permute { i => 0 }" , "순열이 아닙니다.")]
    [InlineData("return [1].RandomChoiceBy { => 1.0 }" , "난수 함수는 0 이상 1 미만의 값을 돌려줘야 합니다.")]
    [InlineData("return [1].ExactlyOne + [1, 2].ExactlyOne" , "배열의 원소가 하나가 아닙니다.")]
    public void ArrayModuleErrors(string code , string message) =>
        Assert.Equal(message , J.Throws<JyunoException>("using Jyuno\n" + code).Message);
}

/// <summary>2.0-preview.5: 새 함수 선언 (매개변수는 중괄호 안), 호이스팅, 연산자 오버로드</summary>
public class FunctionSyntaxTests
{
    [Fact]
    public void DeclarationsAreHoisted()
    {
        J.Lines("""
            using Jyuno
            Console.WriteLine (add 1 2)
            Console.WriteLine answer
            Console.WriteLine (twice { x => x + 1 } 3)
            auto add { int a, int b => return a + b }
            long answer { return 42 }
            auto twice { f, x =>
                return f (f x)
            }
            class Counter {
                long N = 0
                void Add { long k => N += k }
                long Get { => return N }
            }
            c = Counter
            c.Add 5
            Console.WriteLine c.Get
            """ , "3" , "42" , "5" , "5");
    }

    [Fact]
    public void LambdaAssignmentIsNotHoisted()
    {
        J.Lines("""
            using Jyuno
            auto inc = { long x => return x + 1 }
            Console.WriteLine (inc 1)
            auto late { => return dec 5 }
            auto dec = { long x => return x - 1 }
            Console.WriteLine late
            """ , "2" , "4");
        Assert.Contains("람다를 대입한 변수라서 대입하기 전에는 쓸수 없습니다" ,
            J.CompileError("using Jyuno\nConsole.WriteLine (inc 1)\nauto inc = { long x => return x + 1 }").Message);
        Assert.Equal("null을 처리할수 없습니다." ,
            J.Throws<JyunoException>("auto early { => return dec 5 }\nx = early\nauto dec = { long x => return x - 1 }").Message);
    }

    [Theory]
    [InlineData("auto add, a, b { return a + b }" , "'auto add { a, b => ... }'")]
    [InlineData("long sq, long x { return x * x }" , "'long sq { long x => ... }'")]
    [InlineData("class C { void M, int x { } }" , "'void M { int x => ... }'")]
    [InlineData("interface I { void Go, int x }" , "'void Go { int x }'")]
    public void OldFunctionSyntaxIsError(string code , string hint)
    {
        var message = J.CompileError(code).Message;
        Assert.Contains("함수의 매개변수는 중괄호 안에 씁니다" , message);
        Assert.Contains(hint , message);
    }

    [Fact]
    public void OperatorOverloading()
    {
        J.Lines("""
            using Jyuno
            struct Vec2 { x, y => X = x ; Y = y
                Vec2 operator*{ Vec2 a, double k => return Vec2 (a.X * k) (a.Y * k) }
            }
            Vec2 operator+{ Vec2 a, Vec2 b => return Vec2 (a.X + b.X) (a.Y + b.Y) }
            Vec2 operator-{ Vec2 a => return Vec2 (-a.X) (-a.Y) }
            bool operator=={ Vec2 a, Vec2 b => return a.X == b.X }
            v = (Vec2 1 2) + (Vec2 3 4)
            Console.WriteLine v
            Console.WriteLine (-v)
            Console.WriteLine (v * 2.0)
            v += Vec2 1 1
            Console.WriteLine v
            Console.WriteLine (v == (Vec2 5 0))
            Console.WriteLine (v != (Vec2 5 0))
            class Money { long amount => Amount = amount }
            class Won { long amount => base = Money amount }
            Money operator+{ Money a, Money b => return Money (a.Amount + b.Amount) }
            bool operator<{ Money a, Money b => return a.Amount < b.Amount }
            m = (Won 100) + (Money 50)
            Console.WriteLine m.Amount
            Console.WriteLine ((Won 1) < (Won 2))
            Money? none = null
            Console.WriteLine (none == null)
            """ ,
            "Vec2 { X = 4, Y = 6 }" , "Vec2 { X = -4, Y = -6 }" , "Vec2 { X = 8, Y = 12 }" , "Vec2 { X = 5, Y = 7 }" , "true" , "false" ,
            "150" , "true" , "true");
    }

    [Theory]
    [InlineData("long operator+{ long a, long b => return a }" , "스크립트의 클래스, 구조체, 인터페이스여야 합니다")]
    [InlineData("struct S { X = 1 }\nS operator+{ a, S b => return b }" , "매개변수에는 타입을 적어야 합니다")]
    [InlineData("struct S { X = 1 }\nS operator+{ S a, S b, S c => return a }" , "매개변수는 1개(단항)나 2개여야 합니다")]
    [InlineData("struct S { X = 1 }\nbool operator!{ S a, S b => return true }" , "매개변수는 1개여야 합니다")]
    [InlineData("struct S { X = 1 }\nS operator+{ S a, S b => return a }\nS operator+{ S x, S y => return y }" , "이미 있습니다")]
    [InlineData("struct S { X = 1 }\nS operator+ (S a)" , "'{ 매개변수 => 본문 }'")]
    [InlineData("struct S { X = 1 }\noperator+{ S a, S b => return a }" , "반환 타입이 필요합니다")]
    public void OperatorErrors(string code , string message) =>
        Assert.Contains(message , J.CompileError(code).Message);
}
