namespace Jyuno.Tests;

// String.Format, StringBuilder, 문자열·Convert·Math 보강, 시드 Random, Base64, Hash, Guid: 네 방식이 같은지
public class UtilTests
{
    [Fact]
    public void FormatStandard()
    {
        J.Lines("""
            using Jyuno
            Console.WriteLine (String.Format "{0} + {1} = {2}" 1 2 3)
            Console.WriteLine (String.Format "[{0,5}] [{0,-5}] [{1:F3}] {{x}}" 42 3.14159)
            Console.WriteLine (String.Format "{0:D5} {0:X} {0:x8} {1:X} {2:X}" 255 (Convert.ToInt32 "-1") (-1))
            Console.WriteLine (String.Format "{0:N} {0:N0} {0:E} {0:E2} {1:P1}" 1234567.891 0.12345)
            Console.WriteLine (String.Format "{0:F2} {1:F1} {2:F0} {3:F2} {4:F2}" 2.675 (-0.04) 0.5 1.005 (-1.5))
            Console.WriteLine (String.Format "{0:F1} {1:F2} {2:X} {3:D3} {4:x}" 0.1f 123456789012345678901234567890n 255n 7L (-255n))
            Console.WriteLine (String.Format "{0} {1} {2} {3}" 'c' true [1, 2] 0.1f)
            Console.WriteLine (String.Format "{0:E3} {1:E0} {2:e2} {3:F3}" 0.0 9.5 (-0.000123456) 1e21)
            Console.WriteLine (String.Format "{0:F1} {1:F1} {2:N}" (0.0 / 0.0) (1.0 / 0.0) (-1234.5))
            Console.WriteLine ("{0}-{1}".Format "a" "b")
            object o = 3.5
            Console.WriteLine (String.Format "{0:F3}|{1}|{2:D2}" o null (Convert.ToInt32 "7"))
            int? n = 5
            Console.WriteLine (String.Format "{0:D3}" n)
            Console.WriteLine (String.Format "{0:yyyy-MM-dd}" (DateTime.New 2024 1 2))
            """ ,
            "1 + 2 = 3" , "[   42] [42   ] [3.142] {x}" , "00255 FF 000000ff FFFFFFFF FFFFFFFFFFFFFFFF" ,
            "1,234,567.89 1,234,568 1.234568E+006 1.23E+006 12.3 %" , "2.67 0.0 1 1.00 -1.50" ,
            "0.1 123456789012345678901234567890.00 FF 007 -ff" , "c true [1, 2] 0.1" ,
            "0.000E+000 1E+001 -1.23e-004 1000000000000000000000.000" , "NaN Infinity -1,234.50" , "a-b" ,
            "3.500|null|07" , "005" , "2024-01-02");
    }

    [Fact]
    public void FormatCustom()
    {
        J.Lines("""
            using Jyuno
            auto V { x => return x }     // 상수가 아닌 값 (AOT는 잘못된 상수 계산을 빌드하지 않음)
            Console.WriteLine (String.Format "{0:0.00} {0:#,##0.0} {0:000} {1:#.##} {2:0.0%}" 1234.5678 0.5 0.256)
            Console.WriteLine (Convert.ToString 1234567 "#,#")
            Console.WriteLine (Convert.ToString 3.14159 "F2")
            Console.WriteLine (Convert.ToString 42 "'#'000")
            Console.WriteLine (Convert.ToString (-0.001) "0.00")
            Console.WriteLine (Convert.ToString 7 "\\[0\\]")
            Console.WriteLine (Convert.ToString 0.5 "#")
            Console.WriteLine (Convert.ToString 12.3456 "00.0##")
            Console.WriteLine (Convert.ToString "text" "F2")
            try { String.Format (V "{0") 1 } catch ex { Console.WriteLine ex }
            try { String.Format (V "{1}") 1 } catch ex { Console.WriteLine ex }
            try { String.Format (V "}") 1 } catch ex { Console.WriteLine ex }
            try { Convert.ToString 1.5 (V "D") } catch ex { Console.WriteLine ex }
            try { Convert.ToString 1 (V "'abc") } catch ex { Console.WriteLine ex }
            """ ,
            "1234.57 1,234.6 1235 .5 25.6%" , "1,234,567" , "3.14" , "#042" , "0.00" , "[7]" , "1" , "12.346" , "text" ,
            "서식 문자열이 올바르지 않습니다." , "서식의 인자 번호 1이(가) 범위를 벗어났습니다." , "서식 문자열이 올바르지 않습니다." ,
            "서식 문자열이 올바르지 않습니다." , "서식 문자열이 올바르지 않습니다.");
    }

    [Fact]
    public void FormatCustomHashBeforeZero()
    {
        // 소수부에서 # 뒤에 0이 오면 마지막 0까지가 반드시 쓰는 자리 (.NET과 같음)
        J.Lines("""
            using Jyuno
            for f in ["0.#00", "0.#0#0", "#.#0", "0.##00#", "00.0##"] {
                Console.WriteLine f + " " + (Convert.ToString 1.5 f) + " " + (Convert.ToString 12.3456 f)
            }
            """ , "0.#00 1.500 12.346" , "0.#0#0 1.5000 12.3456" , "#.#0 1.50 12.35" , "0.##00# 1.5000 12.3456" , "00.0## 01.5 12.346");
    }

    [Fact]
    public void StringBuilder()
    {
        J.Lines("""
            using Jyuno
            StringBuilder sb
            sb.Append "abc"
            sb.Append 12
            sb.Append 1.5f
            sb.AppendLine
            sb.AppendLine 'x'
            sb.Insert 0 "<"
            sb.Remove 1 1
            Console.WriteLine sb.Length
            Console.Write sb
            Console.WriteLine ("[" + sb.ToString + "]")
            sb.Clear
            Console.WriteLine sb.Length
            b2 = StringBuilder.New
            for i in Array.Range 5 { b2.Append i }
            Console.WriteLine b2
            try { b2.Insert 9 "x" } catch ex { Console.WriteLine ex }
            try { b2.Remove 3 5 } catch ex { Console.WriteLine ex }
            """ ,
            "11" , "<bc121.5" , "x" , "[<bc121.5" , "x" , "]" , "0" , "01234" , "인덱스가 범위를 벗어났습니다." , "인덱스가 범위를 벗어났습니다.");
    }

    [Fact]
    public void StringBuilderLimit()
    {
        var ex = J.Throws<JyunoLimitException>("""
            using Jyuno
            StringBuilder sb
            while true { sb.Append "0123456789" }
            """ , rt => rt.MaxStringLength = 1000);
        Assert.Contains("문자열이 너무 깁니다" , ex.Message);
    }

    [Fact]
    public void StringAdditions()
    {
        J.Lines("""
            using Jyuno
            auto V { x => return x }     // 상수가 아닌 값 (AOT는 잘못된 상수 계산을 빌드하지 않음)
            Console.WriteLine (String.IsNullOrWhiteSpace "  \t")
            Console.WriteLine (String.IsNullOrWhiteSpace " a ")
            string? s = null
            string? t = null
            Console.WriteLine (String.IsNullOrWhiteSpace s)
            Console.WriteLine ("abcabc".IndexOf "b" 2)
            Console.WriteLine ("abcabc".IndexOf "" 6)
            Console.WriteLine ("hello".Insert 2 "XX")
            Console.WriteLine ("hello".Remove 2)
            Console.WriteLine ("hello".Remove 1 3)
            Console.WriteLine ("7".PadLeft 3 '0')
            Console.WriteLine ("7".PadRight 3 '.')
            Console.WriteLine ("long".PadLeft 2 '0')
            Console.WriteLine ("Hello".EqualsIgnoreCase "hELLO")
            Console.WriteLine ("Straße".EqualsIgnoreCase "STRASSE")
            Console.WriteLine (String.EqualsIgnoreCase s t)
            try { (V "abc").IndexOf "a" 4 } catch ex { Console.WriteLine ex }
            try { (V "abc").Remove 2 2 } catch ex { Console.WriteLine ex }
            """ ,
            "true" , "false" , "true" , "4" , "6" , "heXXllo" , "he" , "ho" , "007" , "7.." , "long" , "true" , "false" , "true" ,
            "인덱스가 범위를 벗어났습니다." , "인덱스가 범위를 벗어났습니다.");
    }

    [Fact]
    public void ConvertAdditions()
    {
        J.Lines("""
            using Jyuno
            auto V { x => return x }     // 상수가 아닌 값 (AOT는 잘못된 상수 계산을 빌드하지 않음)
            Console.WriteLine (Convert.ToString 255L 16)
            Console.WriteLine (Convert.ToString (-255) 2)
            Console.WriteLine (Convert.ToString 35 36)
            Console.WriteLine (Convert.ToString (-9223372036854775807L - 1) 16)
            Console.WriteLine (Convert.ToInt64 "ff" 16)
            Console.WriteLine (Convert.ToInt64 " -ZZ " 36)
            Console.WriteLine (Convert.ToInt64 "-1000000000000000000000000000000000000000000000000000000000000000" 2)
            Console.WriteLine (Convert.ToInt64 "7fffffffffffffff" 16)
            Console.WriteLine (Convert.TryToInt32 "12")
            Console.WriteLine (Convert.TryToInt32 "x")
            Console.WriteLine (Convert.TryToInt32 "99999999999")
            Console.WriteLine (Convert.TryToInt64 " 99999999999 ")
            Console.WriteLine (Convert.TryToDouble "1.5e3")
            Console.WriteLine (Convert.TryToDouble "1..5")
            Console.WriteLine (Convert.TryToBoolean "True")
            Console.WriteLine (Convert.TryToBoolean "yes")
            string? s = null
            Console.WriteLine (Convert.TryToInt32 s)
            int? v = Convert.TryToInt32 "41"
            Console.WriteLine ((v ?? 0) + 1)
            try { Convert.ToString (V 1L) 37 } catch ex { Console.WriteLine ex }
            try { Convert.ToInt64 (V "12") 2 } catch ex { Console.WriteLine ex }
            try { Convert.ToInt64 (V "8000000000000000") 16 } catch ex { Console.WriteLine ex }
            try { Convert.ToInt64 (V "-") 10 } catch ex { Console.WriteLine ex }
            """ ,
            "ff" , "-11111111" , "z" , "-8000000000000000" , "255" , "-1295" , "-9223372036854775808" , "9223372036854775807" ,
            "12" , "null" , "null" , "99999999999" , "1500" , "null" , "true" , "null" , "null" , "42" ,
            "진법은 2부터 36까지입니다." , "문자열의 형식이 올바르지 않습니다." , "값이 타입의 범위를 벗어났습니다." , "문자열의 형식이 올바르지 않습니다.");
    }

    [Fact]
    public void MathAdditions()
    {
        J.Lines("""
            using Jyuno
            auto V { x => return x }     // 상수가 아닌 값 (AOT는 잘못된 상수 계산을 빌드하지 않음)
            Console.WriteLine [Math.Cbrt 27.0, Math.Cbrt (-8.0), Math.Cbrt 2.0, Math.Cbrt 1e-310, Math.Cbrt 0.001]
            Console.WriteLine [Math.Log2 8.0, Math.Log2 1024.0, Math.Hypot 3.0 4.0, Math.Hypot 1e300 1e300]
            Console.WriteLine [Math.Sinh 0.0, Math.Cosh 0.0, Math.Tanh 0.5]
            Console.WriteLine [Math.IsNaN (0.0 / 0.0), Math.IsInfinity (-1.0 / 0.0), Math.IsFinite 1.0, Math.IsFinite (0.0 / 0.0)]
            Console.WriteLine (Math.Lerp 10.0 20.0 0.25)
            Console.WriteLine [Math.Gcd 12 18, Math.Gcd (-12) 18, Math.Gcd 0 0, Math.Lcm 4 6, Math.Lcm (-4) 6, Math.Lcm 0 5]
            Console.WriteLine (Math.Gcd 9007199254740993 3)
            try { Math.Lcm (V 9223372036854775807) 2 } catch ex { Console.WriteLine ex }
            try { Math.Gcd (V (-9223372036854775807L - 1)) 0 } catch ex { Console.WriteLine ex }
            """ ,
            "[3, -2, 1.2599210498948732, 4.641588833612774E-104, 0.1]" , "[3, 10, 5, 1.4142135623730952E+300]" ,
            "[0, 1, 0.46211715726000974]" , "[true, true, true, false]" , "12.5" , "[6, 6, 0, 12, 12, 0]" , "3" ,
            "값이 타입의 범위를 벗어났습니다." , "값이 타입의 범위를 벗어났습니다.");
    }

    [Fact]
    public void SeededRandomIsSameEverywhere()
    {
        J.Lines("""
            using Jyuno
            rng = Random.New 42
            Console.WriteLine [rng.Next, rng.Next 10, rng.Next 5 8, rng.Next 0, rng.Next (-5) (-5)]
            Console.WriteLine rng.NextDouble
            List<long> xs = [1, 2, 3, 4, 5, 6, 7, 8]
            xs.Shuffle (Random.New 1)
            Console.WriteLine xs
            Console.WriteLine rng
            r2 = Random.New (-7)
            List<int> picks = []
            for i in Array.Range 10 { picks.Add (r2.Next (-1000000000) 2000000000) }
            Console.WriteLine picks
            a = Random.New 5
            b = Random.New 5
            Console.WriteLine ((a.Next 100) == (b.Next 100))
            try { rng.Next (-1) } catch ex { Console.WriteLine ex }
            try { rng.Next 3 2 } catch ex { Console.WriteLine ex }
            """ ,
            "[689839277, 7, 7, 0, -5]" , "0.814939410083783" , "[2, 8, 1, 3, 5, 4, 6, 7]" , "Random" ,
            "[105674630, 549025917, 462909597, 494321277, 127257517, 1156728898, -943892124, 1845062890, 1119016109, -524834721]" ,
            "true" , "인덱스가 범위를 벗어났습니다." , "인덱스가 범위를 벗어났습니다.");
    }

    [Fact]
    public void Base64AndHash()
    {
        J.Lines("""
            using Jyuno
            auto V { x => return x }     // 상수가 아닌 값 (AOT는 잘못된 상수 계산을 빌드하지 않음)
            Console.WriteLine (Base64.Encode "안녕 Jyuno!")
            Console.WriteLine (Base64.Decode (Base64.Encode "안녕 Jyuno! 😀"))
            Console.WriteLine [Base64.Encode "", Base64.Encode "f", Base64.Encode "fo", Base64.Encode "foo"]
            Console.WriteLine (Base64.Decode "QUI=")
            Console.WriteLine (Hash.Sha256 "abc")
            Console.WriteLine (Hash.Sha256 "")
            Console.WriteLine (Hash.Sha256 ("a".Repeat 1000))
            Console.WriteLine (Hash.Sha256 "가나다")
            Console.WriteLine (Hash.Crc32 "The quick brown fox jumps over the lazy dog")
            Console.WriteLine (Hash.Crc32 "")
            try { Base64.Decode (V "QUJ=") } catch ex { Console.WriteLine ex }
            try { Base64.Decode (V "QU I") } catch ex { Console.WriteLine ex }
            try { Base64.Decode (V "QQ") } catch ex { Console.WriteLine ex }
            try { Base64.Decode (V "wA==") } catch ex { Console.WriteLine ex }
            try { Base64.Decode (V "7aCA") } catch ex { Console.WriteLine ex }
            """ ,
            "7JWI64WVIEp5dW5vIQ==" , "안녕 Jyuno! 😀" , "[, Zg==, Zm8=, Zm9v]" , "AB" ,
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad" ,
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855" ,
            "41edece42d63e8d9bf515a9ba6932e1c20cbc9f5a5d134645adb5db1b9737ea3" ,
            HashOf("가나다") , "1095738169" , "0" ,
            "Base64 형식이 올바르지 않습니다." , "Base64 형식이 올바르지 않습니다." , "Base64 형식이 올바르지 않습니다." ,
            "UTF-8 형식이 올바르지 않습니다." , "UTF-8 형식이 올바르지 않습니다.");
    }

    static string HashOf(string s) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    [Fact]
    public void GuidAndShuffle()
    {
        J.Lines("""
            using Jyuno
            g = Guid.New
            Console.WriteLine g.Length
            Console.WriteLine (g.Substring 14 1)
            Console.WriteLine (g == g.ToLower)
            Console.WriteLine (Guid.New != g)
            xs = Array.Range 50
            xs.Shuffle
            xs.Sort
            Console.WriteLine ((String.Join "," xs) == (String.Join "," (Array.Range 50)))
            """ ,
            "36" , "4" , "true" , "true" , "true");
    }
}
