namespace Jyuno.Tests;

// DateTime, TimeSpan, Stopwatch: 네 방식이 같은지
public class TimeTests
{
    [Fact]
    public void DateArithmetic()
    {
        J.Lines("""
            using Jyuno
            d = DateTime.New 2024 2 29 13 5 9
            Console.WriteLine d
            Console.WriteLine (d.AddYears 1)
            Console.WriteLine (d.AddMonths (-13))
            Console.WriteLine (d.AddDays 1.5)
            Console.WriteLine (d.AddDays (-0.5))
            Console.WriteLine (d.AddMilliseconds 0.00005)
            Console.WriteLine d.DayOfWeek
            Console.WriteLine d.DayOfYear
            Console.WriteLine d.Ticks
            Console.WriteLine d.Date
            Console.WriteLine d.TimeOfDay
            e = DateTime.New 1 1 1
            Console.WriteLine e.DayOfWeek
            span = d - e
            Console.WriteLine span
            Console.WriteLine span.TotalDays
            Console.WriteLine span.Days
            Console.WriteLine (DateTime.New 1900 3 1).DayOfWeek
            Console.WriteLine (DateTime.New 9999 12 31 23 59 59 999)
            Console.WriteLine (DateTime.IsLeapYear 1900)
            Console.WriteLine (DateTime.DaysInMonth 2000 2)
            """ ,
            "2024-02-29 13:05:09" , "2025-02-28 13:05:09" , "2023-01-29 13:05:09" , "2024-03-02 01:05:09" , "2024-02-29 01:05:09" ,
            "2024-02-29 13:05:09.0000001" , "4" , "60" , "638448087090000000" , "2024-02-29 00:00:00" , "13:05:09" , "1" ,
            "738944.13:05:09" , "738944.5452430556" , "738944" , "4" , "9999-12-31 23:59:59.999" , "false" , "29");
    }

    [Fact]
    public void DateFormatAndParse()
    {
        J.Lines("""
            using Jyuno
            d = DateTime.New 2024 2 29 13 5 9 7
            Console.WriteLine (d.ToString "yyyy/MM/dd ddd dddd MMM MMMM hh:mm:ss tt t fff 'lit' \\y yy y")
            Console.WriteLine (d.ToString "M/d/yyyy H:m:s fffffff")
            Console.WriteLine (DateTime.Parse "2024-03-01T10:20:30.1234567+09:00")
            Console.WriteLine (DateTime.Parse "2024-03-01 00:00Z")
            Console.WriteLine (DateTime.Parse "0001-01-01")
            Console.WriteLine (DateTime.TryParse "2023-02-29")
            Console.WriteLine (DateTime.TryParse "2024-1-01")
            Console.WriteLine (DateTime.TryParse "2024-01-01T24:00")
            Console.WriteLine (DateTime.TryParse "0001-01-01T00:00+00:01")
            try { DateTime.Parse "x" } catch ex { Console.WriteLine ex }
            try { d.ToString "fffffffff" } catch ex { Console.WriteLine ex }
            try { d.ToString "'abc" } catch ex { Console.WriteLine ex }
            """ ,
            "2024/02/29 Thu Thursday Feb February 01:05:09 PM P 007 lit y 24 24" , "2/29/2024 13:5:9 0070000" ,
            "2024-03-01 01:20:30.1234567" , "2024-03-01 00:00:00" , "0001-01-01 00:00:00" , "null" , "null" , "null" , "null" ,
            "날짜 형식이 올바르지 않습니다." , "날짜 형식 문자열이 올바르지 않습니다." , "날짜 형식 문자열이 올바르지 않습니다.");
    }

    [Fact]
    public void TimeSpans()
    {
        J.Lines("""
            using Jyuno
            t = TimeSpan.New 1 2 3 4 500
            Console.WriteLine t
            Console.WriteLine (-t)
            Console.WriteLine (t + t)
            Console.WriteLine (t - (TimeSpan.FromDays 2))
            Console.WriteLine t.TotalSeconds
            Console.WriteLine t.Hours
            Console.WriteLine (-t).Minutes
            Console.WriteLine (TimeSpan.FromSeconds 1.23456789)
            Console.WriteLine (TimeSpan.FromMilliseconds (-0.00005))
            Console.WriteLine (TimeSpan.New 25 61 61)
            Console.WriteLine (TimeSpan.Parse "-3.04:05:06.7")
            Console.WriteLine (TimeSpan.Parse "4:05")
            Console.WriteLine (TimeSpan.TryParse "24:00")
            Console.WriteLine (TimeSpan.TryParse "1.2.3")
            Console.WriteLine (TimeSpan.FromTicks (-9223372036854775807 - 1))
            Console.WriteLine (t > (TimeSpan.FromHours 1))
            Console.WriteLine (t == (TimeSpan.Parse "1.02:03:04.5"))
            Console.WriteLine (t != t)
            Console.WriteLine (TimeSpan.Compare t (-t))
            try { TimeSpan.FromDays 1e300 } catch ex { Console.WriteLine ex }
            try { (TimeSpan.FromTicks (-9223372036854775807 - 1)).Duration } catch ex { Console.WriteLine ex }
            try { (TimeSpan.FromDays 10000000) + (TimeSpan.FromDays 10000000) } catch ex { Console.WriteLine ex }
            """ ,
            "1.02:03:04.5000000" , "-1.02:03:04.5000000" , "2.04:06:09" , "-21:56:55.5000000" , "93784.5" , "2" , "-3" ,
            "00:00:01.2345679" , "-00:00:00.0000001" , "1.02:02:01" , "-3.04:05:06.7000000" , "04:05:00" , "null" , "null" ,
            "-10675199.02:48:05.4775808" , "true" , "true" , "false" , "1" ,
            "값이 타입의 범위를 벗어났습니다." , "값이 타입의 범위를 벗어났습니다." , "값이 타입의 범위를 벗어났습니다.");
    }

    [Fact]
    public void DatesInCollectionsAndJson()
    {
        J.Lines("""
            using Jyuno
            d = DateTime.New 2024 2 29 13 5 9
            e = DateTime.New 1 1 1
            Console.WriteLine (d + (TimeSpan.New 1 2 3))
            Console.WriteLine (d - (TimeSpan.New 1 2 3))
            Console.WriteLine (d > e)
            Console.WriteLine (d == (DateTime.New 2024 2 29 13 5 9))
            List<DateTime> ds = [d, e, DateTime.New 2000 1 1]
            ds.Sort
            Console.WriteLine ds
            Console.WriteLine (ds.Contains (DateTime.New 2000 1 1))
            DateTime z
            Console.WriteLine z
            TimeSpan zs
            Console.WriteLine zs
            DateTime[] arr = Array.New 2
            Console.WriteLine arr
            hs = [d: 1]
            Console.WriteLine hs[DateTime.New 2024 2 29 13 5 9]
            object o = d
            Console.WriteLine (o == (DateTime.New 2024 2 29 13 5 9))
            Console.WriteLine (Json.Stringify [d, e])
            List<DateTime> back = Json.Deserialize (Json.Stringify [d, e])
            Console.WriteLine back
            Dictionary<string, TimeSpan> sp = Json.Deserialize "{\"a\": \"1.00:00:01\"}"
            Console.WriteLine (Json.Stringify sp)
            try { DateTime bad = Json.Deserialize "\"2024\"" } catch ex { Console.WriteLine ex }
            try { DateTime.New 2023 2 29 } catch ex { Console.WriteLine ex }
            try { (DateTime.New 9999 12 31).AddDays 1 } catch ex { Console.WriteLine ex }
            try { e.AddMonths (-1) } catch ex { Console.WriteLine ex }
            """ ,
            "2024-02-29 14:07:12" , "2024-02-29 12:03:06" , "true" , "true" ,
            "[0001-01-01 00:00:00, 2000-01-01 00:00:00, 2024-02-29 13:05:09]" , "true" ,
            "0001-01-01 00:00:00" , "00:00:00" , "[0001-01-01 00:00:00, 0001-01-01 00:00:00]" , "1" , "true" ,
            "[\"2024-02-29T13:05:09\",\"0001-01-01T00:00:00\"]" , "[2024-02-29 13:05:09, 0001-01-01 00:00:00]" , "{\"a\":\"1.00:00:01\"}" ,
            "Json의 문자열을(를) 'DateTime'(으)로 바꿀수 없습니다." , "날짜나 시간이 올바르지 않습니다." , "날짜가 범위를 벗어났습니다." , "날짜가 범위를 벗어났습니다.");
    }

    [Fact]
    public void ClockAndStopwatch()
    {
        J.Lines("""
            using Jyuno
            w = Stopwatch.StartNew
            Console.WriteLine w.IsRunning
            w.Stop
            Console.WriteLine w.IsRunning
            Console.WriteLine (w.ElapsedMilliseconds < 10000)
            Console.WriteLine (w.Elapsed >= (TimeSpan.FromTicks 0))
            w.Reset
            Console.WriteLine w.ElapsedMilliseconds
            Stopwatch idle
            Console.WriteLine idle.IsRunning
            Console.WriteLine (DateTime.Now.Year > 2000)
            Console.WriteLine ((DateTime.UtcNow - DateTime.Now).TotalHours < 15)
            Console.WriteLine DateTime.Today.Hour
            """ , "true" , "false" , "true" , "true" , "0" , "false" , "true" , "true" , "0");
    }
}
