using Jyuno.Execution;

namespace Jyuno.Library;

/// <summary>
/// 문법이 부르는 함수 (스크립트에 이름이 보이지 않음): 범위 <c>xs[a..b]</c>, 끝에서 센 인덱스 <c>xs[^k]</c>, 스프레드 <c>[a, ...xs]</c>.
/// AOT로 만든 C# 코드가 직접 부르므로 public입니다.
/// </summary>
public static class RangeLibrary
{
    static (int start, int count) range(int length , int start , bool startFromEnd , int end , bool endFromEnd)
    {
        long s = startFromEnd ? (long)length - start : start;
        long e = endFromEnd ? (long)length - end : end;
        if (s < 0 || e > length || s > e)
            throw new IndexOutOfRangeException();
        return ((int)s, (int)(e - s));
    }

    /// <summary>xs[a..b] (새 배열, C#처럼 범위를 벗어나면 오류)</summary>
    public static T[] Slice<T>(T[] array , int start , bool startFromEnd , int end , bool endFromEnd)
    {
        var (s, n) = range((array ?? throw new NullReferenceException()).Length , start , startFromEnd , end , endFromEnd);
        var r = new T[n];
        System.Array.Copy(array , s , r , 0 , n);
        return r;
    }

    /// <summary>xs[a..b] (새 리스트)</summary>
    public static List<T> Slice<T>(List<T> list , int start , bool startFromEnd , int end , bool endFromEnd)
    {
        var (s, n) = range((list ?? throw new NullReferenceException()).Count , start , startFromEnd , end , endFromEnd);
        return list.GetRange(s , n);
    }

    /// <summary>s[a..b] (부분 문자열)</summary>
    public static string Slice(string s , int start , bool startFromEnd , int end , bool endFromEnd)
    {
        var (b, n) = range((s ?? throw new NullReferenceException()).Length , start , startFromEnd , end , endFromEnd);
        return s.Substring(b , n);
    }

    /// <summary>xs[^k] (xs를 한번만 계산하는 곳)</summary>
    public static T FromEnd<T>(T[] array , int k) => array[index((array ?? throw new NullReferenceException()).Length , k)];
    public static T FromEnd<T>(List<T> list , int k) => list[index((list ?? throw new NullReferenceException()).Count , k)];
    public static char FromEnd(string s , int k) => s[index((s ?? throw new NullReferenceException()).Length , k)];

    static int index(int length , int k)
    {
        long i = (long)length - k;
        if (i < 0 || i >= length)
            throw new IndexOutOfRangeException();
        return (int)i;
    }

    /// <summary>[a, ...xs, b]: 부분들(원소 배열, 펼친 배열, 리스트, 문자열)을 이어붙인 배열</summary>
    public static T[] Spread<T>(object[] parts) => collect<T>(parts).ToArray();

    /// <summary>[a, ...xs, b]를 리스트로</summary>
    public static List<T> SpreadList<T>(object[] parts) => collect<T>(parts);

    static List<T> collect<T>(object[] parts)
    {
        long n = 0;
        foreach (var p in parts)
            n += p switch {
                T[] a => a.Length,
                List<T> l => l.Count,
                string s => s.Length,
                null => throw new NullReferenceException(),
                _ => throw new InvalidCastException()
            };
        Limits.Count(n);
        var r = new List<T>((int)n);
        foreach (var p in parts)
        {
            switch (p)
            {
                case T[] a: r.AddRange(a); break;
                case List<T> l: r.AddRange(l); break;
                case string s:
                    foreach (var ch in s)
                        r.Add((T)(object)ch);
                    break;
            }
        }
        return r;
    }
}

/// <summary>Tuple&lt;A, B&gt;와 Tuple&lt;A, B, C&gt; (.NET의 ValueTuple, 값으로 비교): Tuple.Create 1 "a", t.Item1</summary>
[JyunoNamespace("Jyuno.Tuple")]
[JyunoType(typeof(ValueTuple<,>) , "Tuple")]
[JyunoExtends(typeof(ValueTuple<,>))]
[JyunoExtends(typeof(ValueTuple<,,>))]
[Pure]
public static class TupleLibrary
{
    public static (A, B) Create<A, B>(A item1 , B item2) => (item1, item2);
    public static (A, B, C) Create<A, B, C>(A item1 , B item2 , C item3) => (item1, item2, item3);
    public static A Item1<A, B>((A, B) t) => t.Item1;
    public static B Item2<A, B>((A, B) t) => t.Item2;
    public static A Item1<A, B, C>((A, B, C) t) => t.Item1;
    public static B Item2<A, B, C>((A, B, C) t) => t.Item2;
    public static C Item3<A, B, C>((A, B, C) t) => t.Item3;
}
