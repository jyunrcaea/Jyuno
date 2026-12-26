using Jyuno.Execution;

namespace Jyuno.Library;

/// <summary>스크립트에 보이는 모양 (<see cref="Values.Show"/>가 씀)</summary>
public interface IShowable
{
    string Show();
}

/// <summary>
/// 우선순위 큐: 우선순위가 작은 것부터 꺼냄. 우선순위가 같으면 먼저 넣은 것부터 (안정).
/// (.NET의 PriorityQueue는 같은 우선순위의 순서가 정해져 있지 않고 netstandard2.1에 없어서 따로 둠)
/// </summary>
public sealed class PriorityQueue<T, P> : IShowable , IItemList
{
    struct Node
    {
        public T Item;
        public P Priority;
        public long Seq;
    }

    Node[] heap = new Node[4];
    int count;
    long seq;
    readonly IComparer<P> comparer = Comparers.For<P>();

    public int Count => count;

    int compare(in Node a , in Node b)
    {
        int c = comparer.Compare(a.Priority , b.Priority);
        return c != 0 ? c : a.Seq.CompareTo(b.Seq);
    }

    readonly struct Order : IBefore<Node>
    {
        readonly PriorityQueue<T , P> queue;
        public Order(PriorityQueue<T , P> queue) => this.queue = queue;
        public bool Before(Node later , Node earlier) => queue.compare(later , earlier) < 0;
    }

    public void Enqueue(T item , P priority)
    {
        if (count == heap.Length)
        {
            Limits.Count(count + 1L);
            System.Array.Resize(ref heap , heap.Length * 2);
        }
        Memory.GrowPriorityQueue<T , P>();
        var node = new Node { Item = item , Priority = priority , Seq = seq++ };
        int i = count++;
        while (i > 0)
        {
            int parent = (i - 1) >> 1;
            if (compare(node , heap[parent]) >= 0)
                break;
            heap[i] = heap[parent];
            i = parent;
        }
        heap[i] = node;
    }

    public T Dequeue()
    {
        var top = PeekNode();
        var last = heap[--count];
        heap[count] = default;
        if (count > 0)
        {
            int i = 0;
            while (true)
            {
                int l = i * 2 + 1;
                if (l >= count)
                    break;
                int r = l + 1;
                int m = r < count && compare(heap[r] , heap[l]) < 0 ? r : l;
                if (compare(heap[m] , last) >= 0)
                    break;
                heap[i] = heap[m];
                i = m;
            }
            heap[i] = last;
        }
        return top.Item;
    }

    Node PeekNode() => count > 0 ? heap[0] : throw new JyunoException(JyunoErrorCode.EmptyCollection , "우선순위 큐가 비어 있습니다.");
    public T Peek() => PeekNode().Item;
    public P PeekPriority() => PeekNode().Priority;

    public void Clear()
    {
        System.Array.Clear(heap , 0 , count);
        count = 0;
    }

    /// <summary>꺼내는 순서대로 (우선순위, 넣은 순서)</summary>
    public List<T> ToList()
    {
        var result = new List<T>(count);
        foreach (var n in Sorting.Sorted(new ArraySegment<Node>(heap , 0 , count) , new Order(this)))
            result.Add(n.Item);
        return result;
    }

    System.Collections.IList IItemList.ItemList() => ToList();

    public bool Contains(T item)
    {
        var eq = EqualityComparer<T>.Default;
        for (int i = 0 ; i < count ; i++)
            if (eq.Equals(heap[i].Item , item))
                return true;
        return false;
    }

    public PriorityQueue<T , P> Copy()
    {
        var c = new PriorityQueue<T , P> { heap = (Node[])heap.Clone() , count = count , seq = seq };
        return c;
    }

    public string Show() => Values.Show(this);
    public override string ToString() => Show();
}

static class CollectionErrors
{
    public static JyunoException NoKey(object? key) => new(JyunoErrorCode.NotFound , $"키 '{Values.Show(key)}'이(가) 없습니다.");
    public static JyunoException DuplicateKey(object? key) => new(JyunoErrorCode.DuplicateKey , $"키 '{Values.Show(key)}'이(가) 이미 있습니다.");
    public static JyunoException NullKey() => new(JyunoErrorCode.NullValue , "키는 null일수 없습니다.");
    public static T Key<T>(T key) => key is null ? throw NullKey() : key;
}

[JyunoNamespace("Jyuno.Dictionary")]
[JyunoType(typeof(Dictionary<,>) , "Dictionary")]
[JyunoExtends(typeof(Dictionary<,>))]
public static class DictionaryLibrary
{
    [Pure] public static Dictionary<K , V> New<K, V>() where K : notnull => new();

    /// <summary>Dictionary 상수 ["a": 1, "b": 2] (키가 같으면 뒤의 값)</summary>
    [Pure]
    public static Dictionary<K , V> FromLists<K, V>(List<K> keys , List<V> values) where K : notnull
    {
        var d = new Dictionary<K , V>(keys.Count);
        for (int i = 0 ; i < keys.Count ; i++)
            d[CollectionErrors.Key(keys[i])] = values[i];
        return d;
    }

    /// <summary>d[k] (없으면 오류)</summary>
    [JyunoIndexer]
    public static V Get<K, V>(Dictionary<K , V> d , K key) where K : notnull =>
        d.TryGetValue(CollectionErrors.Key(key) , out var v) ? v : throw CollectionErrors.NoKey(key);

    /// <summary>d[k] = v (없으면 넣고, 있으면 바꿈)</summary>
    [JyunoIndexer]
    public static void Set<K, V>(Dictionary<K , V> d , K key , V value) where K : notnull
    {
        if (!d.ContainsKey(CollectionErrors.Key(key)))
        {
            Limits.Count(d.Count + 1L);
            Memory.GrowDictionary<K , V>();
        }
        d[key] = value;
    }

    /// <summary>넣음 (이미 있으면 오류)</summary>
    public static void Add<K, V>(Dictionary<K , V> d , K key , V value) where K : notnull
    {
        if (d.ContainsKey(CollectionErrors.Key(key)))
            throw CollectionErrors.DuplicateKey(key);
        Limits.Count(d.Count + 1L);
        Memory.GrowDictionary<K , V>();
        d.Add(key , value);
    }

    /// <summary>없을 때만 넣음 (넣었으면 true)</summary>
    public static bool TryAdd<K, V>(Dictionary<K , V> d , K key , V value) where K : notnull
    {
        if (d.ContainsKey(CollectionErrors.Key(key)))
            return false;
        Limits.Count(d.Count + 1L);
        Memory.GrowDictionary<K , V>();
        d.Add(key , value);
        return true;
    }

    public static bool Remove<K, V>(Dictionary<K , V> d , K key) where K : notnull => d.Remove(CollectionErrors.Key(key));
    [Pure] public static bool ContainsKey<K, V>(Dictionary<K , V> d , K key) where K : notnull => d.ContainsKey(CollectionErrors.Key(key));
    [Pure] public static bool ContainsValue<K, V>(Dictionary<K , V> d , V value) where K : notnull => d.ContainsValue(value);
    /// <summary>키의 값 (없으면 defaultValue)</summary>
    [Pure]
    public static V GetOrDefault<K, V>(Dictionary<K , V> d , K key , V defaultValue) where K : notnull =>
        d.TryGetValue(CollectionErrors.Key(key) , out var v) ? v : defaultValue;
    [Pure] public static int Count<K, V>(Dictionary<K , V> d) where K : notnull => d.Count;
    /// <summary>키들 (넣은 순서, 복사본)</summary>
    [Pure] public static List<K> Keys<K, V>(Dictionary<K , V> d) where K : notnull => new(d.Keys);
    /// <summary>값들 (넣은 순서, 복사본)</summary>
    [Pure] public static List<V> Values<K, V>(Dictionary<K , V> d) where K : notnull => new(d.Values);
    public static void Clear<K, V>(Dictionary<K , V> d) where K : notnull => d.Clear();
    [Pure]
    public static Dictionary<K , V> Copy<K, V>(Dictionary<K , V> d) where K : notnull
    {
        // 빈 자리 없이 도는 순서대로 (Native JS와 같은 순서)
        var r = new Dictionary<K , V>(d.Count);
        foreach (var p in d)
            r.Add(p.Key , p.Value);
        return r;
    }
    /// <summary>키와 값의 쌍들 (for p in d 가 도는 것, 복사본)</summary>
    [Pure, JyunoForEach] public static List<KeyValuePair<K , V>> ToList<K, V>(Dictionary<K , V> d) where K : notnull => d.ToList();
}

[JyunoNamespace("Jyuno.KeyValuePair")]
[JyunoType(typeof(KeyValuePair<,>) , "KeyValuePair")]
[JyunoExtends(typeof(KeyValuePair<,>))]
[Pure]
public static class KeyValuePairLibrary
{
    public static K Key<K, V>(KeyValuePair<K , V> p) => p.Key;
    public static V Value<K, V>(KeyValuePair<K , V> p) => p.Value;
}

[JyunoNamespace("Jyuno.HashSet")]
[JyunoType(typeof(HashSet<>) , "HashSet")]
[JyunoExtends(typeof(HashSet<>))]
public static class HashSetLibrary
{
    [Pure] public static HashSet<T> New<T>() => new();
    /// <summary>넣음 (이미 있으면 false)</summary>
    public static bool Add<T>(HashSet<T> s , T item)
    {
        if (s.Contains(item))
            return false;
        Limits.Count(s.Count + 1L);
        Memory.GrowSet<T>(1);
        return s.Add(item);
    }
    public static bool Remove<T>(HashSet<T> s , T item) => s.Remove(item);
    [Pure] public static bool Contains<T>(HashSet<T> s , T item) => s.Contains(item);
    [Pure] public static int Count<T>(HashSet<T> s) => s.Count;
    public static void Clear<T>(HashSet<T> s) => s.Clear();
    [Pure]
    public static HashSet<T> Copy<T>(HashSet<T> s)
    {
        // 빈 자리 없이 도는 순서대로 (HashSet의 복사 생성자는 빈 자리를 그대로 가져갈수 있음)
        var r = new HashSet<T>();
        foreach (var x in s)
            r.Add(x);
        return r;
    }
    /// <summary>원소들 (for x in s 가 도는 것, 복사본)</summary>
    [Pure, JyunoForEach] public static List<T> ToList<T>(HashSet<T> s) => new(s);

    /// <summary>합집합: other의 원소를 (other의 순서로) 넣음</summary>
    public static void UnionWith<T>(HashSet<T> s , HashSet<T> other)
    {
        foreach (var x in other.ToList())
            Add(s , x);
    }
    /// <summary>교집합: other에 없는 원소를 (s의 순서로) 뺌</summary>
    public static void IntersectWith<T>(HashSet<T> s , HashSet<T> other)
    {
        foreach (var x in s.ToList())
            if (!other.Contains(x))
                s.Remove(x);
    }
    /// <summary>차집합: other의 원소를 (other의 순서로) 뺌</summary>
    public static void ExceptWith<T>(HashSet<T> s , HashSet<T> other)
    {
        foreach (var x in other.ToList())
            s.Remove(x);
    }
    [Pure] public static bool IsSubsetOf<T>(HashSet<T> s , HashSet<T> other) => s.All(x => other.Contains(x));
    [Pure] public static bool IsSupersetOf<T>(HashSet<T> s , HashSet<T> other) => other.All(x => s.Contains(x));
    [Pure] public static bool Overlaps<T>(HashSet<T> s , HashSet<T> other) => s.Any(x => other.Contains(x));
    [Pure] public static bool SetEquals<T>(HashSet<T> s , HashSet<T> other) => s.Count == other.Count && s.All(other.Contains);
}

[JyunoNamespace("Jyuno.Queue")]
[JyunoType(typeof(Queue<>) , "Queue")]
[JyunoExtends(typeof(Queue<>))]
public static class QueueLibrary
{
    [Pure] public static Queue<T> New<T>() => new();
    public static void Enqueue<T>(Queue<T> q , T item)
    {
        Limits.Count(q.Count + 1L);
        Memory.Grow<T>(1);
        q.Enqueue(item);
    }
    public static T Dequeue<T>(Queue<T> q) => q.Count > 0 ? q.Dequeue() : throw empty();
    [Pure] public static T Peek<T>(Queue<T> q) => q.Count > 0 ? q.Peek() : throw empty();
    [Pure] public static int Count<T>(Queue<T> q) => q.Count;
    [Pure] public static bool Contains<T>(Queue<T> q , T item) => q.Contains(item);
    public static void Clear<T>(Queue<T> q) => q.Clear();
    [Pure] public static Queue<T> Copy<T>(Queue<T> q) => new(q);
    /// <summary>앞에서부터 (for x in q 가 도는 것, 복사본)</summary>
    [Pure, JyunoForEach] public static List<T> ToList<T>(Queue<T> q) => new(q);
    static JyunoException empty() => new(JyunoErrorCode.EmptyCollection , "큐가 비어 있습니다.");
}

[JyunoNamespace("Jyuno.Stack")]
[JyunoType(typeof(Stack<>) , "Stack")]
[JyunoExtends(typeof(Stack<>))]
public static class StackLibrary
{
    [Pure] public static Stack<T> New<T>() => new();
    public static void Push<T>(Stack<T> s , T item)
    {
        Limits.Count(s.Count + 1L);
        Memory.Grow<T>(1);
        s.Push(item);
    }
    public static T Pop<T>(Stack<T> s) => s.Count > 0 ? s.Pop() : throw empty();
    [Pure] public static T Peek<T>(Stack<T> s) => s.Count > 0 ? s.Peek() : throw empty();
    [Pure] public static int Count<T>(Stack<T> s) => s.Count;
    [Pure] public static bool Contains<T>(Stack<T> s , T item) => s.Contains(item);
    public static void Clear<T>(Stack<T> s) => s.Clear();
    [Pure] public static Stack<T> Copy<T>(Stack<T> s) => new(s.Reverse());
    /// <summary>위에서부터 (for x in s 가 도는 것, 복사본)</summary>
    [Pure, JyunoForEach] public static List<T> ToList<T>(Stack<T> s) => new(s);
    static JyunoException empty() => new(JyunoErrorCode.EmptyCollection , "스택이 비어 있습니다.");
}

[JyunoNamespace("Jyuno.PriorityQueue")]
[JyunoType(typeof(PriorityQueue<,>) , "PriorityQueue")]
[JyunoExtends(typeof(PriorityQueue<,>))]
public static class PriorityQueueLibrary
{
    [Pure] public static PriorityQueue<T , P> New<T, P>() => new();
    public static void Enqueue<T, P>(PriorityQueue<T , P> q , T item , P priority) => q.Enqueue(item , priority);
    /// <summary>우선순위가 가장 작은 것을 꺼냄 (같으면 먼저 넣은 것)</summary>
    public static T Dequeue<T, P>(PriorityQueue<T , P> q) => q.Dequeue();
    [Pure] public static T Peek<T, P>(PriorityQueue<T , P> q) => q.Peek();
    [Pure] public static P PeekPriority<T, P>(PriorityQueue<T , P> q) => q.PeekPriority();
    [Pure] public static int Count<T, P>(PriorityQueue<T , P> q) => q.Count;
    [Pure] public static bool Contains<T, P>(PriorityQueue<T , P> q , T item) => q.Contains(item);
    public static void Clear<T, P>(PriorityQueue<T , P> q) => q.Clear();
    [Pure] public static PriorityQueue<T , P> Copy<T, P>(PriorityQueue<T , P> q) => q.Copy();
    /// <summary>꺼내는 순서대로 (for x in q 가 도는 것, 복사본)</summary>
    [Pure, JyunoForEach] public static List<T> ToList<T, P>(PriorityQueue<T , P> q) => q.ToList();
}
