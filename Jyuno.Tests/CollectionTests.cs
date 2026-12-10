namespace Jyuno.Tests;

// Dictionary, HashSet, Queue, Stack, PriorityQueue와 리스트 함수 (네 방식이 같은지)
public class CollectionTests
{
    [Fact]
    public void DictionaryBasics()
    {
        J.Lines("""
            using Jyuno
            d = ["a": 1, "b": 2]
            d["c"] = 3
            d["a"] += 10
            Console.WriteLine d
            Console.WriteLine d.Count
            Console.WriteLine (d.ContainsKey "b")
            Console.WriteLine (d.GetOrDefault "z" (-1))
            for p in d {
                Console.WriteLine (p.Key + "=" + p.Value)
            }
            Console.WriteLine d.Keys
            Console.WriteLine d.Values
            Console.WriteLine (d.Remove "b")
            d["z"] = 26
            Console.WriteLine d
            Console.WriteLine (d.TryAdd "z" 0)
            """ ,
            "[a: 11, b: 2, c: 3]", "3", "true", "-1", "a=11", "b=2", "c=3", "[a, b, c]", "[11, 2, 3]", "true",
            "[a: 11, z: 26, c: 3]", "false");
    }

    [Fact]
    public void DictionaryTypesAndDefaults()
    {
        J.Lines("""
            using Jyuno
            Dictionary<string, double> e = [:]
            e["x"] = 1.5
            e["y"] = 0.1 + 0.2
            Console.WriteLine e
            Dictionary<int, List<string>> g
            g[1] = ["one"]
            g[1].Add "uno"
            Console.WriteLine g
            x = [:]
            x[2] = 'b'
            Console.WriteLine x
            Dictionary<float, bool> f = [1.5f: true]
            Console.WriteLine f
            """ ,
            "[x: 1.5, y: 0.30000000000000004]", "[1: [one, uno]]", "[2: b]", "[1.5: true]");
    }

    [Fact]
    public void DictionarySlotOrder()
    {
        // .NET처럼 지운 자리는 다음에 넣는 것이 다시 씀 (가장 최근에 지운 자리부터)
        J.Lines("""
            using Jyuno
            d = Dictionary.New
            for i in Array.Range 6 { d[i] = i * i }
            d.Remove 1
            d.Remove 3
            d[10] = 100
            d[11] = 121
            d[12] = 144
            Console.WriteLine d
            c = d.Copy
            c.Remove 0
            c[13] = 169
            Console.WriteLine c
            s = HashSet.New
            for i in [5, 4, 3, 2, 1] { s.Add i }
            s.Remove 4
            s.Add 9
            Console.WriteLine s
            """ ,
            "[0: 0, 11: 121, 2: 4, 10: 100, 4: 16, 5: 25, 12: 144]",
            "[13: 169, 11: 121, 2: 4, 10: 100, 4: 16, 5: 25, 12: 144]",
            "[5, 9, 3, 2, 1]");
    }

    [Fact]
    public void DictionaryErrors()
    {
        var e = J.Throws<JyunoException>("using Jyuno\nd = [\"a\": 1]\nreturn d[\"b\"]");
        Assert.Equal("키 'b'이(가) 없습니다." , e.Message);
        e = J.Throws<JyunoException>("using Jyuno\nd = [\"a\": 1]\nd.Add \"a\" 2");
        Assert.Equal("키 'a'이(가) 이미 있습니다." , e.Message);
        Assert.Equal("caught" , J.Result("""
            d = ["a": 1]
            try { x = d["q"] } catch e { return "caught" }
            return "no"
            """));
    }

    [Fact]
    public void StructAndObjectKeys()
    {
        J.Lines("""
            using Jyuno
            struct P { x, y =>
                int X = x
                int Y = y
            }
            class Box { v =>
                int V = v
            }
            d = Dictionary.New
            d[P 1 2] = "a"
            d[P 1 2] = "b"
            Console.WriteLine d.Count
            b1 = Box 1
            b2 = Box 1
            m = Dictionary.New
            m[b1] = 1
            m[b2] = 2
            Console.WriteLine m.Count
            Dictionary<object, int> o = [:]
            int one = 1
            o[one] = 1
            o[1L] = 2
            o["1"] = 3
            o[one] = 4
            Console.WriteLine o.Count
            Console.WriteLine o[one]
            """ , "1" , "2" , "3" , "4");
    }

    [Fact]
    public void SetsQueuesStacks()
    {
        J.Lines("""
            using Jyuno
            HashSet<int> a
            for x in [1, 2, 3, 4] { a.Add x }
            HashSet<int> b = [3, 4, 5]
            u = a.Copy
            u.UnionWith b
            Console.WriteLine u
            i = a.Copy
            i.IntersectWith b
            Console.WriteLine i
            x = a.Copy
            x.ExceptWith b
            Console.WriteLine x
            Console.WriteLine (i.IsSubsetOf a)
            Console.WriteLine (a.Overlaps b)
            Queue<string> q
            q.Enqueue "a"
            q.Enqueue "b"
            q.Enqueue "c"
            Console.WriteLine q.Dequeue
            Console.WriteLine q
            Console.WriteLine q.Peek
            Stack<int> s
            s.Push 1
            s.Push 2
            s.Push 3
            Console.WriteLine s
            Console.WriteLine s.Pop
            for v in s { Console.Write v }
            Console.WriteLine ""
            PriorityQueue<string, int> pq
            pq.Enqueue "c" 3
            pq.Enqueue "a" 1
            pq.Enqueue "b" 1
            pq.Enqueue "d" 0
            Console.WriteLine pq
            Console.WriteLine pq.Dequeue
            Console.WriteLine pq.Dequeue
            Console.WriteLine pq.PeekPriority
            Console.WriteLine pq.Count
            """ ,
            "[1, 2, 3, 4, 5]", "[3, 4]", "[1, 2]", "true", "true", "a", "[b, c]", "b", "[3, 2, 1]", "3", "21",
            "[d, a, b, c]", "d", "a", "1", "2");
    }

    [Fact]
    public void EmptyCollectionErrors()
    {
        Assert.Equal("큐가 비어 있습니다." , J.Throws<JyunoException>("using Jyuno\nQueue<int> q\nreturn q.Dequeue").Message);
        Assert.Equal("스택이 비어 있습니다." , J.Throws<JyunoException>("using Jyuno\nStack<int> q\nreturn q.Pop").Message);
        Assert.Equal("우선순위 큐가 비어 있습니다." , J.Throws<JyunoException>("using Jyuno\nPriorityQueue<int, int> q\nreturn q.Peek").Message);
    }

    [Fact]
    public void PriorityQueueIsStable()
    {
        J.Lines("""
            using Jyuno
            PriorityQueue<int, int> q
            for i in Array.Range 50 { q.Enqueue i (i % 3) }
            r = List.New
            while q.Count > 0 { r.Add q.Dequeue }
            Console.WriteLine r
            """ ,
            "[0, 3, 6, 9, 12, 15, 18, 21, 24, 27, 30, 33, 36, 39, 42, 45, 48, 1, 4, 7, 10, 13, 16, 19, 22, 25, 28, 31, 34, 37, 40, 43, 46, 49, 2, 5, 8, 11, 14, 17, 20, 23, 26, 29, 32, 35, 38, 41, 44, 47]");
    }

    [Fact]
    public void ListFunctions()
    {
        J.Lines("""
            using Jyuno
            List<long> l = [5, 3, 8, 1, 3, 9, 2]
            Console.WriteLine (l.Slice 1 3)
            Console.WriteLine (l.Take 2)
            Console.WriteLine (l.Skip 5)
            Console.WriteLine l.Distinct
            Console.WriteLine (l.OrderBy { x => x })
            Console.WriteLine (l.OrderByDescending { x => x % 4 })
            List<string> words = ["apple", "bob", "cat", "avocado", "banana"]
            g = words.GroupBy { w => w[0] }
            Console.WriteLine g
            Console.WriteLine (words.ToDictionary { w => w } { w => w.Length })
            Console.WriteLine (l.Find { x => x > 5 })
            Console.WriteLine (l.LastIndexOf 3)
            m = l.Copy
            Console.WriteLine (m.RemoveAll { x => x < 4 })
            Console.WriteLine m
            Console.WriteLine m.Pop
            Console.WriteLine m
            Console.WriteLine (Jyuno.List.Zip [1, 2, 3] ["a", "b"] { n, s => s + n })
            List<long> sorted = [1, 3, 5, 7]
            Console.WriteLine (sorted.BinarySearch 5)
            Console.WriteLine (sorted.BinarySearch 4)
            Console.WriteLine [1, 2, 4].Average
            int[] a = Array.New 3
            a.Fill 7
            Console.WriteLine a
            Console.WriteLine (a.Contains 7)
            Console.WriteLine ([1, 2, 3, 4].Slice 1 2)
            """ ,
            "[3, 8, 1]", "[5, 3]", "[9, 2]", "[5, 3, 8, 1, 9, 2]", "[1, 2, 3, 3, 5, 8, 9]", "[3, 3, 2, 5, 1, 9, 8]",
            "[a: [apple, avocado], b: [bob, banana], c: [cat]]", "[apple: 5, bob: 3, cat: 3, avocado: 7, banana: 6]",
            "8", "4", "4", "[5, 8, 9]", "9", "[5, 8]", "[a1, b2]", "2", "-3", "2.3333333333333335", "[7, 7, 7]", "true", "[2, 3]");
    }

    [Fact]
    public void FindNothing()
    {
        Assert.Equal("조건에 맞는 원소가 없습니다." , J.Throws<JyunoException>("using Jyuno\nreturn [1, 2].Find { x => x > 5 }").Message);
    }

    [Fact]
    public void CollectionContainingItselfShowsDots()
    {
        // 자기 자신을 담은 컬렉션을 출력해도 끝없이 돌지 않음 (다시 만나면 [...])
        J.Lines("""
            using Jyuno
            List<object> xs = [1, 2]
            xs.Add xs
            Console.WriteLine xs
            Console.WriteLine [xs, xs]
            Dictionary<string, object> d = [:]
            d["self"] = d
            d["n"] = 1
            Console.WriteLine d
            HashSet<object> hs
            hs.Add hs
            Console.WriteLine hs
            Queue<object> q
            q.Enqueue q
            Console.WriteLine q
            Stack<object> st
            st.Push st
            Console.WriteLine st
            PriorityQueue<object, int> pq
            pq.Enqueue pq 1
            Console.WriteLine pq
            Console.WriteLine "s: " + xs
            """ , "[1, 2, [...]]" , "[[1, 2, [...]], [1, 2, [...]]]" , "[self: [...], n: 1]" , "[[...]]" , "[[...]]" , "[[...]]" , "[[...]]" ,
            "s: [1, 2, [...]]");
    }

    [Fact]
    public void Limits()
    {
        var e = J.Throws<JyunoLimitException>("using Jyuno\nreturn \"ab\".Repeat 100000000");
        Assert.Equal("문자열이 너무 깁니다. (최대 67108864자)" , e.Message);
        e = J.Throws<JyunoLimitException>("using Jyuno\nint[] a = Array.New 100000000\nreturn a.Length");
        Assert.Equal("원소가 너무 많습니다. (최대 67108864개)" , e.Message);
        // 상한 오류는 catch로 잡을수 없음
        J.Throws<JyunoLimitException>("using Jyuno\ntry { x = \"ab\".Repeat 100000000 } catch e { }\nreturn 1");
        var rt = J.NewRuntime();
        rt.MaxCollectionCount = 10;
        var s = rt.Compile("using Jyuno\nl = List.New\nfor i in Array.Range 8 { l.Add i }\nl.AddRange l\nreturn l.Count");
        Assert.Throws<JyunoLimitException>(() => s.Run());
    }

    [Fact]
    public void ListAddAndInsertCountLimit()
    {
        // 하나씩 넣는 Add와 Insert도 원소 수 상한을 넘을수 없음 (AddRange, Dictionary 등과 같음)
        void setup(Runtime rt) => rt.MaxCollectionCount = 10;
        var e = J.Throws<JyunoLimitException>("using Jyuno\nl = List.New\nfor i in Array.Range 20 { l.Add i }\nreturn l.Count" , setup);
        Assert.Equal("원소가 너무 많습니다. (최대 10개)" , e.Message);
        J.Throws<JyunoLimitException>("using Jyuno\nl = List.New\nrepeat 20 { l.Insert 0 1 }\nreturn l.Count" , setup);
        J.Throws<JyunoLimitException>("using Jyuno\nl = List.New\nrepeat 10 { l.Add 1 }\ntry { l.Add 1 } catch e { }\nreturn l.Count" , setup);
        Assert.Equal(10 , J.Result("using Jyuno\nl = List.New\nrepeat 10 { l.Add 1 }\nreturn l.Count" , setup));
    }
}
