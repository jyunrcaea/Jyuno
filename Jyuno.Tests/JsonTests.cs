namespace Jyuno.Tests;

// Json (Parse, Stringify, Deserialize): 네 방식이 같은지
public class JsonTests
{
    const string pet = """
        using Jyuno
        class Pet { name, age =>
            string Name = name
            int Age = age
            List<string> Tags = []
            Pet? Friend = null
            float Weight = 0.1f
        }
        p = Pet "Mimi" 3
        p.Tags.Add "cute"
        p.Friend = Pet "Bo" 5

        """;

    [Fact]
    public void StringifyAndDeserializeClass()
    {
        J.Lines(pet + """
            Console.WriteLine (Json.Stringify p)
            Pet q = Json.Deserialize (Json.Stringify p)
            Console.WriteLine q
            Console.WriteLine q.Friend
            Pet r = Json.Deserialize "{\"Name\": \"Ro\", \"Extra\": [1, {}], \"Age\": 9}"
            Console.WriteLine r
            """ ,
            "{\"Name\":\"Mimi\",\"Age\":3,\"Tags\":[\"cute\"],\"Friend\":{\"Name\":\"Bo\",\"Age\":5,\"Tags\":[],\"Friend\":null,\"Weight\":0.1},\"Weight\":0.1}" ,
            "Pet { Name = Mimi, Age = 3, Tags = [cute], Friend = Pet { Name = Bo, Age = 5, Tags = [], Friend = null, Weight = 0.1 }, Weight = 0.1 }" ,
            "Pet { Name = Bo, Age = 5, Tags = [], Friend = null, Weight = 0.1 }" ,
            "Pet { Name = Ro, Age = 9, Tags = [], Friend = null, Weight = 0 }");
    }

    [Fact]
    public void StringifyWithIndent()
    {
        J.Prints("""
            {
              "Name": "Mimi",
              "Age": 3,
              "Tags": [
                "cute"
              ],
              "Friend": {
                "Name": "Bo",
                "Age": 5,
                "Tags": [],
                "Friend": null,
                "Weight": 0.1
              },
              "Weight": 0.1
            }
            [
                1,
                [],
                {}
            ]

            """ , pet + """
            Console.WriteLine (Json.Stringify p 2)
            List<object> mixed = [1, [], [:]]
            Console.WriteLine (Json.Stringify mixed 4)
            """);
    }

    [Fact]
    public void StringifyValues()
    {
        J.Lines("""
            using Jyuno
            Console.WriteLine (Json.Stringify [1.5f, 0.1f])
            Console.WriteLine (Json.Stringify 0.1f)
            Console.WriteLine (Json.Stringify 0.1)
            Console.WriteLine (Json.Stringify 1e20)
            Console.WriteLine (Json.Stringify ["k": 0.1f])
            Console.WriteLine (Json.Stringify [1: "one", 2: "two"])
            List<int> empty = []
            Console.WriteLine (Json.Stringify empty 2)
            Console.WriteLine (Json.Stringify "a\"b\\c\u0001\t/é")
            Console.WriteLine (Json.Stringify 'c')
            Console.WriteLine (Json.Stringify 12345678901234567890n)
            Console.WriteLine (Json.Stringify ((long)9007199254740993))
            HashSet<int> hset
            Console.WriteLine (Json.Stringify hset)
            int? n = null
            Console.WriteLine (Json.Stringify n)
            Console.WriteLine (Json.Stringify true)
            q = Queue.New
            q.Enqueue 2.5f
            Console.WriteLine (Json.Stringify q)
            d = ["a": 1]
            for kv in d { Console.WriteLine (Json.Stringify kv) }
            """ ,
            "[1.5,0.1]" , "0.1" , "0.1" , "1E+20" , "{\"k\":0.1}" , "{\"1\":\"one\",\"2\":\"two\"}" , "[]" ,
            "\"a\\\"b\\\\c\\u0001\\t/é\"" , "\"c\"" , "12345678901234567890" , "9007199254740993" , "[]" , "null" , "true" ,
            "[2.5]" , "{\"Key\":\"a\",\"Value\":1}");
    }

    [Fact]
    public void ParseAndRead()
    {
        J.Lines("""
            using Jyuno
            j = Json.Parse "{\"a\": [1, 2.5, \"x\\n\\u00e9\\ud83d\\ude00\", true, null], \"b\": {\"c\": -0, \"d\": 1e400}, \"a2\": 7, \"a2\": 8}"
            Console.WriteLine j
            Console.WriteLine j.Kind
            Console.WriteLine j["a"].Count
            Console.WriteLine j["a"][2].String
            Console.WriteLine j["a"][1].Double
            Console.WriteLine j["a2"].Int
            Console.WriteLine j["b"]["d"].Double
            Console.WriteLine j.Keys
            Console.WriteLine (j.Has "b")
            Console.WriteLine j["a"][4].IsNull
            for v in j["a"] { Console.WriteLine v.Kind }
            Console.WriteLine (Json.Parse "  \"\\ud800\" ")
            Console.WriteLine (Json.Parse "123456789012345678901234567890").BigInt
            """ ,
            "{\"a\":[1,2.5,\"x\\né😀\",true,null],\"b\":{\"c\":-0,\"d\":1e400},\"a2\":8}" ,
            "object" , "5" , "x\né😀" , "2.5" , "8" , "Infinity" , "[a, b, a2]" , "true" , "true" ,
            "number" , "number" , "string" , "bool" , "null" , "\"\\ud800\"" , "123456789012345678901234567890");
    }

    [Fact]
    public void DeserializeCollections()
    {
        J.Lines("""
            using Jyuno
            List<int> nums = Json.Deserialize "[1, 2, 3]"
            Console.WriteLine nums
            Dictionary<string, List<double>> dd = Json.Deserialize "{\"x\": [1, 2.5], \"y\": []}"
            Console.WriteLine dd
            Dictionary<int, bool> di = Json.Deserialize "{\"1\": true, \"-2\": false}"
            Console.WriteLine di
            Console.WriteLine di[-2]
            object o = Json.Deserialize "{\"a\": [1, 2.5, 9999999999999999999, \"s\", null, {\"z\": false}]}"
            Console.WriteLine o
            Console.WriteLine (Json.Stringify o)
            HashSet<string> hs = Json.Deserialize "[\"a\", \"b\", \"a\"]"
            Console.WriteLine hs
            int[] arr = Json.Deserialize "[5, 6]"
            Console.WriteLine arr
            List<float> fs = Json.Deserialize "[0.1, 1e-3]"
            Console.WriteLine fs
            bigint big = Json.Deserialize "-123456789012345678901234567890"
            Console.WriteLine big
            List<int?> ns = Json.Deserialize "[1, null]"
            Console.WriteLine ns
            char c = Json.Deserialize "\"z\""
            Console.WriteLine c
            JsonValue jv = Json.Deserialize "[1]"
            Console.WriteLine jv
            List<int> fromValue = Json.Deserialize jv
            Console.WriteLine fromValue
            """ ,
            "[1, 2, 3]" , "[x: [1, 2.5], y: []]" , "[1: true, -2: false]" , "false" ,
            "[a: [1, 2.5, 1E+19, s, null, [z: false]]]" , "{\"a\":[1,2.5,1E+19,\"s\",null,{\"z\":false}]}" ,
            "[a, b]" , "[5, 6]" , "[0.1, 0.001]" , "-123456789012345678901234567890" , "[1, null]" , "z" , "[1]" , "[1]");
    }

    [Fact]
    public void DeserializeStructs()
    {
        J.Lines("""
            using Jyuno
            struct P { x, y =>
                int X = x
                int Y = y
            }
            class Line { a, b =>
                P A = a
                P B = b
            }
            l = Line (P 1 2) (P 3 4)
            s = Json.Stringify l
            Console.WriteLine s
            Line m = Json.Deserialize s
            Console.WriteLine m
            Console.WriteLine (m.A == (P 1 2))
            List<P> ps = Json.Deserialize "[{\"X\": 5}, {}]"
            Console.WriteLine ps
            """ ,
            "{\"A\":{\"X\":1,\"Y\":2},\"B\":{\"X\":3,\"Y\":4}}" ,
            "Line { A = P { X = 1, Y = 2 }, B = P { X = 3, Y = 4 } }" , "true" ,
            "[P { X = 5, Y = 0 }, P { X = 0, Y = 0 }]");
    }

    [Fact]
    public void ParseErrors()
    {
        J.Lines("""
            using Jyuno
            bads = ["", "[1,]", "{\"a\" 1}", "01", "[1 2]", "\"ab", "\"\\x\"", "tru", "-", "1.", "1e", "[\n  1,\n  x]", "\"a\u0001\"", "{\"a\":1,}", "\"\\u12G4\"", "nul"]
            for b in bads {
                try { Json.Parse b } catch e { Console.WriteLine e }
            }
            """ ,
            "Json 형식이 올바르지 않습니다: Json이 중간에 끝났습니다 (1줄 1칸)" ,
            "Json 형식이 올바르지 않습니다: ']'을(를) 예상하지 못했습니다 (1줄 4칸)" ,
            "Json 형식이 올바르지 않습니다: '1'을(를) 예상하지 못했습니다 (1줄 6칸)" ,
            "Json 형식이 올바르지 않습니다: Json 값 뒤에 다른 내용이 있습니다 (1줄 2칸)" ,
            "Json 형식이 올바르지 않습니다: '2'을(를) 예상하지 못했습니다 (1줄 4칸)" ,
            "Json 형식이 올바르지 않습니다: Json이 중간에 끝났습니다 (1줄 4칸)" ,
            "Json 형식이 올바르지 않습니다: 잘못된 이스케이프입니다 (1줄 2칸)" ,
            "Json 형식이 올바르지 않습니다: Json이 중간에 끝났습니다 (1줄 4칸)" ,
            "Json 형식이 올바르지 않습니다: 숫자 형식이 잘못되었습니다 (1줄 2칸)" ,
            "Json 형식이 올바르지 않습니다: 숫자 형식이 잘못되었습니다 (1줄 3칸)" ,
            "Json 형식이 올바르지 않습니다: 숫자 형식이 잘못되었습니다 (1줄 3칸)" ,
            "Json 형식이 올바르지 않습니다: 'x'을(를) 예상하지 못했습니다 (3줄 3칸)" ,
            "Json 형식이 올바르지 않습니다: 문자열 안에 제어 문자가 있습니다 (1줄 3칸)" ,
            "Json 형식이 올바르지 않습니다: '}'을(를) 예상하지 못했습니다 (1줄 8칸)" ,
            "Json 형식이 올바르지 않습니다: 잘못된 이스케이프입니다 (1줄 2칸)" ,
            "Json 형식이 올바르지 않습니다: Json이 중간에 끝났습니다 (1줄 4칸)");
    }

    [Fact]
    public void ConversionErrors()
    {
        J.Lines("""
            using Jyuno
            tests = ["\"s\"", "1.5", "300", "null", "[1]", "1e2", "-0"]
            for t in tests {
                try {
                    int x = Json.Deserialize t
                    Console.WriteLine x
                } catch e { Console.WriteLine e }
            }
            try { byte by = Json.Deserialize "300" } catch e { Console.WriteLine e }
            try { char ch = Json.Deserialize "\"ab\"" } catch e { Console.WriteLine e }
            try { Dictionary<int, int> d = Json.Deserialize "{\"x\": 1}" } catch e { Console.WriteLine e }
            try { Json.Stringify (0.0 / 0.0) } catch e { Console.WriteLine e }
            try { Json.Stringify [1] 11 } catch e { Console.WriteLine e }
            try { Json.Stringify [{ int x => x }] } catch e { Console.WriteLine e }
            j = Json.Parse "{\"a\": 7}"
            try { Console.WriteLine j["zz"] } catch e { Console.WriteLine e }
            try { Console.WriteLine j[0] } catch e { Console.WriteLine e }
            try { Console.WriteLine j["a"].String } catch e { Console.WriteLine e }
            try { Console.WriteLine j["a"].Count } catch e { Console.WriteLine e }
            try { Console.WriteLine j["a"].Keys } catch e { Console.WriteLine e }
            Console.WriteLine (j.Get "a")
            Console.WriteLine (j.Get "zz")
            try { Dictionary<string, List<int>> m = Json.Deserialize "{\"p\": [1, 2], \"q\": [3, \"x\"]}" } catch e { Console.WriteLine e }
            try { List<List<int?>> ll = Json.Deserialize "[[1], [null, 2.5]]" } catch e { Console.WriteLine e }
            """ ,
            "Json의 문자열을(를) 'int'(으)로 바꿀수 없습니다." ,
            "Json의 숫자 1.5을(를) 'int'(으)로 바꿀수 없습니다." ,
            "300" ,
            "Json의 null을 'int'에 넣을수 없습니다." ,
            "Json의 배열을(를) 'int'(으)로 바꿀수 없습니다." ,
            "Json의 숫자 1e2을(를) 'int'(으)로 바꿀수 없습니다." ,
            "0" ,
            "Json의 숫자 300을(를) 'byte'(으)로 바꿀수 없습니다." ,
            "Json의 문자열을(를) 'char'(으)로 바꿀수 없습니다." ,
            "$.x: Json 키 'x'을(를) 'int'(으)로 바꿀수 없습니다." ,
            "Json에는 NaN과 Infinity를 쓸수 없습니다." ,
            "들여쓰기는 0부터 10까지입니다." ,
            "함수는 Json으로 바꿀수 없습니다." ,
            "키 'zz'이(가) 없습니다." ,
            "Json 값이 배열이 아닙니다." ,
            "Json의 숫자 7을(를) 'string'(으)로 바꿀수 없습니다." ,
            "Json 값이 배열이나 객체가 아닙니다." ,
            "Json 값이 객체가 아닙니다." ,
            "7" , "null" ,
            "$.q[1]: Json의 문자열을(를) 'int'(으)로 바꿀수 없습니다." ,
            "$[1][1]: Json의 숫자 2.5을(를) 'int'(으)로 바꿀수 없습니다.");
    }

    [Fact]
    public void DepthLimit()
    {
        J.Lines("""
            using Jyuno
            try { Json.Parse (String.Repeat "[" 65) } catch e { Console.WriteLine e }
            ok = Json.Parse ((String.Repeat "[" 64) + (String.Repeat "]" 64))
            Console.WriteLine ok.Count
            class Node { v =>
                int V = v
                Node? Next = null
            }
            n = Node 1
            n.Next = n
            try { Json.Stringify n } catch e { Console.WriteLine e }
            Node m = Json.Deserialize "{\"V\": 1, \"Next\": {\"V\": 2, \"Next\": null}}"
            Console.WriteLine m.Next?.V
            """ , "Json이 너무 깊습니다. (최대 64단계)" , "1" , "Json이 너무 깊습니다. (최대 64단계)" , "2");
    }

    [Fact]
    public void BigIntLimitIsNotCatchable()
    {
        var e = J.Throws<JyunoLimitException>("""
            using Jyuno
            try {
                bigint b = Json.Deserialize (String.Repeat "9" 100000)
            } catch e { Console.WriteLine e }
            """);
        Assert.Contains("bigint가 너무 큽니다" , e.Message);
    }

    [Fact]
    public void UnsupportedTypesAreCompileErrors()
    {
        J.CompileErrorContains("using Jyuno\nQueue<int> q = Json.Deserialize \"[]\"" , "'Queue<int>'은(는) Json에서 읽을수 없습니다.");
        J.CompileErrorContains("using Jyuno\nList<Func<int, int>> q = Json.Deserialize \"[]\"" , "Json에서 읽을수 없습니다.");
        J.CompileErrorContains("using Jyuno\nDictionary<object, int> q = Json.Deserialize \"{}\"" , "키 타입 'object'");
        J.CompileErrorContains("using Jyuno\ninterface I { void F }\nI x = Json.Deserialize \"{}\"" , "인터페이스 'I'은(는) Json에서 만들수 없습니다.");
        J.CompileErrorContains("using Jyuno\nf = :Json.Deserialize" , "함수 값으로 쓸수 없습니다");
    }
}
