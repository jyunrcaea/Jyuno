namespace Jyuno.Benchmarks;

// master(1.x)의 벤치마크 세트를 2.0 문법으로 옮긴 것 (변수, 매개변수, 반환, 필드의 타입을 모두 적음).
// 1.x의 정수는 long이므로 long으로 적음. 결과는 1.x와 같음
static class Benchmarks
{
    public record Bench(string Name , string Code);

    public static readonly Bench[] All = {
        new("while_sum_200k" , """
            using Jyuno
            long i = 0
            long s = 0
            while i < 200000 {
                s = s + i
                i = i + 1
            }
            return s
            """),
        new("repeat_const_200k" , """
            using Jyuno
            long x = 0
            repeat 200000 {
                x = x + 2 * 3 + (10 - 4)
            }
            return x
            """),
        new("fib_20" , """
            using Jyuno
            long Fib { long n =>
                if n < 2 { return n }
                return (Fib (n - 1)) + (Fib (n - 2))
            }
            return Fib 20
            """),
        new("for_string_1000x100" , """
            using Jyuno
            string text = "abcdefghij".Repeat 100
            long count = 0
            repeat 100 {
                for c in text {
                    if c == 'e' { count = count + 1 }
                }
            }
            return count
            """),
        // JyunoWeb 1029번 풀이와 같은 형태 (입력 3000)
        new("prime_count_3000" , """
            using Jyuno
            bool Prime { long n =>
                if n < 2 { return false }
                long i = 2
                while i * i <= n {
                    if n % i == 0 { return false }
                    i = i + 1
                }
                return true
            }
            long m = 3000
            long c = 0
            long k = 1
            repeat m {
                if (Prime k) { c = c + 1 }
                k = k + 1
            }
            return c
            """),
        new("call_loop_50k" , """
            using Jyuno
            long Sq { long x => x * x }
            long s = 0
            long i = 0
            repeat 50000 {
                s = s + (Sq i)
                i = i + 1
            }
            return s
            """),
        new("sieve_list_20k" , """
            using Jyuno
            long n = 20000
            List<bool> flags = [true]
            repeat 15 { flags = [...flags, ...flags] }
            int i = 2
            while i * i <= n {
                if flags[i] {
                    int j = i * i
                    while j <= n {
                        flags[j] = false
                        j = j + i
                    }
                }
                i = i + 1
            }
            long c = 0
            i = 2
            while i <= n {
                if flags[i] { c = c + 1 }
                i = i + 1
            }
            return c
            """),
        new("double_math_100k" , """
            using Jyuno
            double x = 0.0
            long i = 0
            repeat 100000 {
                x = x * 0.5 + i / 3.0
                i = i + 1
            }
            return x
            """),
        // 1.x: 같은 호출 자리에 long/double/문자열이 번갈아 들어옴. 2.0은 타입이 정해지므로 같은 제네릭 함수를 세 타입 인자로 번갈아 부름
        new("poly_types_60k" , """
            using Jyuno
            T AddOne<T> { T x => x + 1 }
            long i = 0
            object r = 0
            repeat 60000 {
                long k = i % 3
                if k == 0 { r = AddOne i }
                if k == 1 { r = AddOne 0.5 }
                if k == 2 { r = AddOne "a" }
                i = i + 1
            }
            return r
            """),
        // 구조체: Native JS 구조체 연구의 벤치마크 세트 (복사, 멤버 이름, 구조체 함수)
        new("struct_copy_assign_100k" , """
            using Jyuno
            struct Person { string name, long rating, long level =>
                string Name = name
                long Rating = rating
                long Level = level
            }
            Person a = Person "Jyunni" 0 1
            repeat 100000 {
                Person b = a
                b.Rating = b.Rating + 1
                a = b
            }
            return a.Rating
            """),
        new("struct_equal_struct_100k" , """
            using Jyuno
            struct Point { long x, long y =>
                long X = x
                long Y = y
            }
            Point a = Point 1 2
            Point b = Point 1 2
            long n = 0
            repeat 100000 {
                if a == b { n = n + 1 }
            }
            return n
            """),
        new("struct_field_rw_300k" , """
            using Jyuno
            struct Point { long x, long y =>
                long X = x
                long Y = y
            }
            Point p = Point 0 0
            long i = 0
            while i < 300000 {
                p.X = p.X + 1
                p.Y = p.Y + 2
                i = i + 1
            }
            return p.X + p.Y
            """),
        new("struct_method_call_300k" , """
            using Jyuno
            struct Counter { long count =>
                long Count = count
                long Next {
                    Count = Count + 1
                    return Count % 7
                }
            }
            Counter c = Counter 0
            long sum = 0
            repeat 300000 {
                sum = sum + c.Next
            }
            return sum
            """),
        new("struct_pass_struct_100k" , """
            using Jyuno
            struct Point { long x, long y =>
                long X = x
                long Y = y
            }
            long Manhattan { Point p => p.X + p.Y }
            Point p = Point 3 4
            long sum = 0
            repeat 100000 {
                sum = sum + (Manhattan p)
            }
            return sum
            """),
        new("struct_struct_list_20k" , """
            using Jyuno
            struct Point { long x, long y =>
                long X = x
                long Y = y
            }
            List<Point> points = []
            long i = 0
            while i < 20000 {
                points.Add (Point i (i * 2))
                i = i + 1
            }
            long sum = 0
            for p in points {
                sum = sum + p.X + p.Y
            }
            return sum
            """),
        new("struct_vec_add_100k" , """
            using Jyuno
            struct Vec { long x, long y =>
                long X = x
                long Y = y
                Vec Plus { Vec o => Vec (X + o.X) (Y + o.Y) }
            }
            Vec v = Vec 0 0
            Vec w = Vec 1 2
            repeat 100000 {
                v = v.Plus w
            }
            return v.X + v.Y
            """),
    };
}
