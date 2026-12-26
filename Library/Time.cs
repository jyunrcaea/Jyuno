using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Jyuno.Execution;

namespace Jyuno.Library;

/// <summary>
/// 날짜와 시간 간격의 계산, 모양, 읽기. .NET의 문화권과 버전에 따라 달라지지 않도록 직접 계산하고,
/// Native JS 런타임도 같은 규칙과 메시지를 씁니다. 날짜는 시간대가 없는 값입니다 (Now는 지역 시간, UtcNow는 UTC).
/// </summary>
internal static class TimeOps
{
    public const long TicksPerMillisecond = 10_000;
    public const long TicksPerSecond = 10_000_000;
    public const long TicksPerMinute = 600_000_000;
    public const long TicksPerHour = 36_000_000_000;
    public const long TicksPerDay = 864_000_000_000;
    const long maxDate = 3155378975999999999; // 9999-12-31 23:59:59.9999999

    internal static JyunoException DateRange() => new(JyunoErrorCode.Overflow , "날짜가 범위를 벗어났습니다.");
    static JyunoException invalid() => new(JyunoErrorCode.InvalidArgument , "날짜나 시간이 올바르지 않습니다.");

    internal static DateTime Date(long ticks) => ticks < 0 || ticks > maxDate ? throw DateRange() : new DateTime(ticks);

    internal static DateTime AddTicks(DateTime d , long delta)
    {
        long t = d.Ticks;
        if (delta > maxDate - t || delta < -t)
            throw DateRange();
        return new DateTime(t + delta);
    }

    /// <summary>실수 × 단위 → 틱 (가장 가까운 정수, 0.5는 0에서 먼 쪽). 범위를 넘으면 null</summary>
    internal static long? Round(double value , long unit)
    {
        double t = value * unit;
        if (double.IsNaN(t) || t >= 9223372036854775807.0 || t < -9223372036854775808.0)
            return null;
        double r = t >= 0 ? System.Math.Floor(t + 0.5) : -System.Math.Floor(-t + 0.5);
        if (r >= 9223372036854775807.0)
            return null;
        return (long)r;
    }

    internal static DateTime AddUnits(DateTime d , double value , long unit) => AddTicks(d , Round(value , unit) ?? throw DateRange());

    internal static TimeSpan Span(double value , long unit) => new(Round(value , unit) ?? throw new OverflowException());

    internal static DateTime AddMonths(DateTime d , int months)
    {
        if (months < -120000 || months > 120000)
            throw DateRange();
        int m = d.Month - 1 + months;
        int y = d.Year + (m >= 0 ? m / 12 : (m - 11) / 12);
        m = (m % 12 + 12) % 12 + 1;
        if (y < 1 || y > 9999)
            throw DateRange();
        int day = System.Math.Min(d.Day , DateTime.DaysInMonth(y , m));
        return new DateTime(new DateTime(y , m , day).Ticks + d.Ticks % TicksPerDay);
    }

    internal static DateTime New(int y , int m , int d , int h , int mi , int s , int ms)
    {
        if (y < 1 || y > 9999 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y , m)
            || h < 0 || h > 23 || mi < 0 || mi > 59 || s < 0 || s > 59 || ms < 0 || ms > 999)
            throw invalid();
        return new DateTime(y , m , d , h , mi , s , ms);
    }

    internal static TimeSpan NewSpan(long days , long hours , long minutes , long seconds , long ms)
    {
        var t = ((((BigInteger)days * 24 + hours) * 60 + minutes) * 60 + seconds) * TicksPerSecond + (BigInteger)ms * TicksPerMillisecond;
        if (t > long.MaxValue || t < long.MinValue)
            throw new OverflowException();
        return new TimeSpan((long)t);
    }

    // ---------- 모양 ----------

    static void pad(StringBuilder sb , long value , int width)
    {
        string s = value.ToString(CultureInfo.InvariantCulture);
        if (s.Length < width)
            sb.Append('0' , width - s.Length);
        sb.Append(s);
    }

    static string fraction(long ticks)
    {
        // 0이 아닌 소수 부분 (뒤의 0은 뺌)
        string f = (ticks % TicksPerSecond).ToString("D7" , CultureInfo.InvariantCulture).TrimEnd('0');
        return f.Length == 0 ? "" : "." + f;
    }

    /// <summary>2024-01-02 03:04:05 (소수 부분은 0이 아닐 때만) 또는 Json의 2024-01-02T03:04:05</summary>
    public static string Show(DateTime d , char separator = ' ')
    {
        var sb = new StringBuilder(27);
        pad(sb , d.Year , 4);
        sb.Append('-');
        pad(sb , d.Month , 2);
        sb.Append('-');
        pad(sb , d.Day , 2);
        sb.Append(separator);
        pad(sb , d.Hour , 2);
        sb.Append(':');
        pad(sb , d.Minute , 2);
        sb.Append(':');
        pad(sb , d.Second , 2);
        return sb.Append(fraction(d.Ticks)).ToString();
    }

    /// <summary>[-][일.]시:분:초[.7자리] (.NET의 "c" 형식)</summary>
    public static string Show(TimeSpan t)
    {
        var sb = new StringBuilder();
        BigInteger a = t.Ticks;
        if (a < 0)
        {
            sb.Append('-');
            a = -a;
        }
        var days = a / TicksPerDay;
        long rem = (long)(a % TicksPerDay);
        if (days > 0)
            sb.Append(days.ToString(CultureInfo.InvariantCulture)).Append('.');
        pad(sb , rem / TicksPerHour , 2);
        sb.Append(':');
        pad(sb , rem / TicksPerMinute % 60 , 2);
        sb.Append(':');
        pad(sb , rem / TicksPerSecond % 60 , 2);
        long f = rem % TicksPerSecond;
        if (f > 0)
        {
            sb.Append('.');
            pad(sb , f , 7);
        }
        return sb.ToString();
    }

    static readonly string[] dayNames = { "Sunday" , "Monday" , "Tuesday" , "Wednesday" , "Thursday" , "Friday" , "Saturday" };
    static readonly string[] monthNames = { "January" , "February" , "March" , "April" , "May" , "June" , "July" , "August" , "September" , "October" , "November" , "December" };

    /// <summary>사용자 지정 형식 (yyyy, MM, dd, HH, hh, mm, ss, f~fffffff, tt, ddd, MMMM 등, '...'은 그대로, \는 다음 글자 그대로)</summary>
    public static string Format(DateTime d , string format)
    {
        if (format is null)
            throw new NullReferenceException();
        var sb = new StringBuilder();
        int i = 0;
        while (i < format.Length)
        {
            char c = format[i];
            int run = 1;
            while (i + run < format.Length && format[i + run] == c)
                run++;
            switch (c)
            {
                case 'y':
                    if (run <= 2)
                        pad(sb , d.Year % 100 , run);
                    else
                        pad(sb , d.Year , run);
                    break;
                case 'M':
                    if (run <= 2)
                        pad(sb , d.Month , run);
                    else
                        sb.Append(run == 3 ? monthNames[d.Month - 1].Substring(0 , 3) : monthNames[d.Month - 1]);
                    break;
                case 'd':
                    if (run <= 2)
                        pad(sb , d.Day , run);
                    else
                        sb.Append(run == 3 ? dayNames[(int)d.DayOfWeek].Substring(0 , 3) : dayNames[(int)d.DayOfWeek]);
                    break;
                case 'H': pad(sb , d.Hour , System.Math.Min(run , 2)); break;
                case 'h': pad(sb , d.Hour % 12 == 0 ? 12 : d.Hour % 12 , System.Math.Min(run , 2)); break;
                case 'm': pad(sb , d.Minute , System.Math.Min(run , 2)); break;
                case 's': pad(sb , d.Second , System.Math.Min(run , 2)); break;
                case 't':
                    string ampm = d.Hour < 12 ? "AM" : "PM";
                    sb.Append(run == 1 ? ampm.Substring(0 , 1) : ampm);
                    break;
                case 'f':
                    if (run > 7)
                        throw new JyunoException(JyunoErrorCode.InvalidFormat , "날짜 형식 문자열이 올바르지 않습니다.");
                    sb.Append((d.Ticks % TicksPerSecond).ToString("D7" , CultureInfo.InvariantCulture) , 0 , run);
                    break;
                case '\'':
                case '"':
                {
                    int end = format.IndexOf(c , i + 1);
                    if (end < 0)
                        throw new JyunoException(JyunoErrorCode.InvalidFormat , "날짜 형식 문자열이 올바르지 않습니다.");
                    sb.Append(format , i + 1 , end - i - 1);
                    i = end + 1;
                    continue;
                }
                case '\\':
                    if (i + 1 >= format.Length)
                        throw new JyunoException(JyunoErrorCode.InvalidFormat , "날짜 형식 문자열이 올바르지 않습니다.");
                    sb.Append(format[i + 1]);
                    i += 2;
                    continue;
                default:
                    sb.Append(c);
                    i++;
                    continue;
            }
            i += run;
        }
        return Limits.Checked(sb.ToString());
    }

    // ---------- 읽기 ----------

    static int digits(string s , ref int i , int count)
    {
        if (i + count > s.Length)
            return -1;
        int v = 0;
        for (int k = 0 ; k < count ; k++)
        {
            char c = s[i + k];
            if (c is < '0' or > '9')
                return -1;
            v = v * 10 + (c - '0');
        }
        i += count;
        return v;
    }

    static long fractionTicks(string s , ref int i)
    {
        // . 다음 1~7자리
        int start = i;
        long v = 0;
        while (i < s.Length && s[i] is >= '0' and <= '9' && i - start < 7)
            v = v * 10 + (s[i++] - '0');
        int n = i - start;
        if (n == 0)
            return -1;
        for (int k = n ; k < 7 ; k++)
            v *= 10;
        return v;
    }

    /// <summary>yyyy-MM-dd, 그 뒤에 T나 공백과 HH:mm[:ss[.f~fffffff]], 그 뒤에 Z나 ±HH:mm (UTC로 바꿈)</summary>
    public static DateTime? ParseDate(string s)
    {
        if (s is null)
            throw new NullReferenceException();
        int i = 0;
        int y = digits(s , ref i , 4);
        if (y < 1 || i >= s.Length || s[i++] != '-')
            return null;
        int m = digits(s , ref i , 2);
        if (m < 1 || m > 12 || i >= s.Length || s[i++] != '-')
            return null;
        int d = digits(s , ref i , 2);
        if (d < 1 || d > DateTime.DaysInMonth(y , m))
            return null;
        long ticks = new DateTime(y , m , d).Ticks;
        if (i == s.Length)
            return new DateTime(ticks);
        if (s[i] != 'T' && s[i] != ' ')
            return null;
        i++;
        int h = digits(s , ref i , 2);
        if (h < 0 || h > 23 || i >= s.Length || s[i++] != ':')
            return null;
        int mi = digits(s , ref i , 2);
        if (mi < 0 || mi > 59)
            return null;
        ticks += h * TicksPerHour + mi * TicksPerMinute;
        if (i < s.Length && s[i] == ':')
        {
            i++;
            int sec = digits(s , ref i , 2);
            if (sec < 0 || sec > 59)
                return null;
            ticks += sec * TicksPerSecond;
            if (i < s.Length && s[i] == '.')
            {
                i++;
                long f = fractionTicks(s , ref i);
                if (f < 0)
                    return null;
                ticks += f;
            }
        }
        if (i < s.Length && s[i] == 'Z')
            i++;
        else if (i < s.Length && s[i] is '+' or '-')
        {
            int sign = s[i++] == '+' ? 1 : -1;
            int oh = digits(s , ref i , 2);
            if (oh < 0 || oh > 23 || i >= s.Length || s[i++] != ':')
                return null;
            int om = digits(s , ref i , 2);
            if (om < 0 || om > 59)
                return null;
            ticks -= sign * (oh * TicksPerHour + om * TicksPerMinute);
            if (ticks < 0 || ticks > maxDate)
                return null;
        }
        return i == s.Length ? new DateTime(ticks) : null;
    }

    /// <summary>[-][일.]시:분[:초[.f~fffffff]]</summary>
    public static TimeSpan? ParseSpan(string s)
    {
        if (s is null)
            throw new NullReferenceException();
        int i = 0;
        bool negative = s.Length > 0 && s[0] == '-';
        if (negative)
            i++;
        int start = i;
        while (i < s.Length && s[i] is >= '0' and <= '9')
            i++;
        BigInteger days = 0;
        if (i < s.Length && s[i] == '.')
        {
            if (i == start || i - start > 8)
                return null;
            days = BigInteger.Parse(s.Substring(start , i - start) , CultureInfo.InvariantCulture);
            start = ++i;
            while (i < s.Length && s[i] is >= '0' and <= '9')
                i++;
        }
        int n = i - start;
        if (n < 1 || n > 2)
            return null;
        i = start;
        int h = digits(s , ref i , n);
        if (h > 23 || i >= s.Length || s[i++] != ':')
            return null;
        int mi = digits(s , ref i , 2);
        if (mi < 0 || mi > 59)
            return null;
        BigInteger ticks = days * TicksPerDay + h * TicksPerHour + mi * TicksPerMinute;
        if (i < s.Length && s[i] == ':')
        {
            i++;
            int sec = digits(s , ref i , 2);
            if (sec < 0 || sec > 59)
                return null;
            ticks += sec * TicksPerSecond;
            if (i < s.Length && s[i] == '.')
            {
                i++;
                long f = fractionTicks(s , ref i);
                if (f < 0)
                    return null;
                ticks += f;
            }
        }
        if (i != s.Length)
            return null;
        if (negative)
            ticks = -ticks;
        if (ticks > long.MaxValue || ticks < long.MinValue)
            return null;
        return new TimeSpan((long)ticks);
    }
}

/// <summary>날짜와 시간 (시간대 없음). 지금 시간은 Time 라이브러리의 DateTime.Now</summary>
[JyunoNamespace("Jyuno.DateTime")]
[JyunoType(typeof(DateTime) , "DateTime")]
[JyunoExtends(typeof(DateTime))]
[Pure]
public static class DateTimeLibrary
{
    /// <summary>년 월 일 (0시)</summary>
    public static DateTime New(int year , int month , int day) => TimeOps.New(year , month , day , 0 , 0 , 0 , 0);
    public static DateTime New(int year , int month , int day , int hour , int minute , int second) => TimeOps.New(year , month , day , hour , minute , second , 0);
    public static DateTime New(int year , int month , int day , int hour , int minute , int second , int millisecond) =>
        TimeOps.New(year , month , day , hour , minute , second , millisecond);
    /// <summary>0001-01-01부터 100나노초 단위</summary>
    public static DateTime FromTicks(long ticks) => TimeOps.Date(ticks);

    /// <summary>2024-01-02, 2024-01-02T03:04:05, 2024-01-02 03:04:05.123, 끝의 Z나 +09:00은 UTC로 바꿈 (형식이 틀리면 오류)</summary>
    public static DateTime Parse(string text) => TimeOps.ParseDate(text) ?? throw new JyunoException(JyunoErrorCode.InvalidFormat , "날짜 형식이 올바르지 않습니다.");
    public static DateTime? TryParse(string text) => TimeOps.ParseDate(text);

    public static bool IsLeapYear(int year) => year is >= 1 and <= 9999 ? DateTime.IsLeapYear(year) : throw TimeOps.DateRange();
    public static int DaysInMonth(int year , int month) =>
        year is >= 1 and <= 9999 && month is >= 1 and <= 12 ? DateTime.DaysInMonth(year , month) : throw TimeOps.DateRange();

    public static int Year(DateTime d) => d.Year;
    public static int Month(DateTime d) => d.Month;
    public static int Day(DateTime d) => d.Day;
    public static int Hour(DateTime d) => d.Hour;
    public static int Minute(DateTime d) => d.Minute;
    public static int Second(DateTime d) => d.Second;
    public static int Millisecond(DateTime d) => d.Millisecond;
    /// <summary>요일 (0: 일요일 ~ 6: 토요일)</summary>
    public static int DayOfWeek(DateTime d) => (int)d.DayOfWeek;
    /// <summary>1월 1일이 1</summary>
    public static int DayOfYear(DateTime d) => d.DayOfYear;
    public static long Ticks(DateTime d) => d.Ticks;
    /// <summary>그 날의 0시</summary>
    public static DateTime Date(DateTime d) => new(d.Ticks - d.Ticks % TimeOps.TicksPerDay);
    /// <summary>0시부터 지난 시간</summary>
    public static TimeSpan TimeOfDay(DateTime d) => new(d.Ticks % TimeOps.TicksPerDay);

    public static DateTime AddYears(DateTime d , int years) => years is >= -10000 and <= 10000 ? TimeOps.AddMonths(d , years * 12) : throw TimeOps.DateRange();
    public static DateTime AddMonths(DateTime d , int months) => TimeOps.AddMonths(d , months);
    public static DateTime AddDays(DateTime d , double days) => TimeOps.AddUnits(d , days , TimeOps.TicksPerDay);
    public static DateTime AddHours(DateTime d , double hours) => TimeOps.AddUnits(d , hours , TimeOps.TicksPerHour);
    public static DateTime AddMinutes(DateTime d , double minutes) => TimeOps.AddUnits(d , minutes , TimeOps.TicksPerMinute);
    public static DateTime AddSeconds(DateTime d , double seconds) => TimeOps.AddUnits(d , seconds , TimeOps.TicksPerSecond);
    public static DateTime AddMilliseconds(DateTime d , double milliseconds) => TimeOps.AddUnits(d , milliseconds , TimeOps.TicksPerMillisecond);
    public static DateTime Add(DateTime d , TimeSpan span) => TimeOps.AddTicks(d , span.Ticks);

    /// <summary>a - b: 두 날짜의 차이</summary>
    [JyunoOperator("-")]
    public static TimeSpan Subtract(DateTime a , DateTime b) => new(a.Ticks - b.Ticks);

    /// <summary>a보다 앞이면 음수, 같으면 0, 뒤면 양수</summary>
    public static int Compare(DateTime a , DateTime b) => a.Ticks.CompareTo(b.Ticks);

    /// <summary>사용자 지정 형식: yyyy-MM-dd HH:mm:ss, M/d/yy h:mm tt, ddd, MMMM, fff, '글자' 등 (문화권과 관계없이 영어)</summary>
    public static string ToString(DateTime d , string format) => TimeOps.Format(d , format);

    // 연산자
    [Hidden, JyunoOperator("+")] public static DateTime Plus(DateTime d , TimeSpan span) => TimeOps.AddTicks(d , span.Ticks);
    [Hidden, JyunoOperator("-")] public static DateTime Minus(DateTime d , TimeSpan span) =>
        span.Ticks == long.MinValue ? throw TimeOps.DateRange() : TimeOps.AddTicks(d , -span.Ticks);
    [Hidden, JyunoOperator("==")] public static bool Eq(DateTime a , DateTime b) => a.Ticks == b.Ticks;
    [Hidden, JyunoOperator("<")] public static bool Lt(DateTime a , DateTime b) => a.Ticks < b.Ticks;
    [Hidden, JyunoOperator("<=")] public static bool Le(DateTime a , DateTime b) => a.Ticks <= b.Ticks;
    [Hidden, JyunoOperator(">")] public static bool Gt(DateTime a , DateTime b) => a.Ticks > b.Ticks;
    [Hidden, JyunoOperator(">=")] public static bool Ge(DateTime a , DateTime b) => a.Ticks >= b.Ticks;
}

/// <summary>시간 간격 (100나노초 단위)</summary>
[JyunoNamespace("Jyuno.TimeSpan")]
[JyunoType(typeof(TimeSpan) , "TimeSpan")]
[JyunoExtends(typeof(TimeSpan))]
[Pure]
public static class TimeSpanLibrary
{
    /// <summary>시 분 초</summary>
    public static TimeSpan New(long hours , long minutes , long seconds) => TimeOps.NewSpan(0 , hours , minutes , seconds , 0);
    public static TimeSpan New(long days , long hours , long minutes , long seconds) => TimeOps.NewSpan(days , hours , minutes , seconds , 0);
    public static TimeSpan New(long days , long hours , long minutes , long seconds , long milliseconds) => TimeOps.NewSpan(days , hours , minutes , seconds , milliseconds);
    public static TimeSpan FromTicks(long ticks) => new(ticks);
    public static TimeSpan FromDays(double days) => TimeOps.Span(days , TimeOps.TicksPerDay);
    public static TimeSpan FromHours(double hours) => TimeOps.Span(hours , TimeOps.TicksPerHour);
    public static TimeSpan FromMinutes(double minutes) => TimeOps.Span(minutes , TimeOps.TicksPerMinute);
    public static TimeSpan FromSeconds(double seconds) => TimeOps.Span(seconds , TimeOps.TicksPerSecond);
    public static TimeSpan FromMilliseconds(double milliseconds) => TimeOps.Span(milliseconds , TimeOps.TicksPerMillisecond);

    /// <summary>1.02:03:04.5 처럼 [-][일.]시:분[:초[.소수]] (형식이 틀리면 오류)</summary>
    public static TimeSpan Parse(string text) => TimeOps.ParseSpan(text) ?? throw new JyunoException(JyunoErrorCode.InvalidFormat , "시간 간격 형식이 올바르지 않습니다.");
    public static TimeSpan? TryParse(string text) => TimeOps.ParseSpan(text);

    public static int Days(TimeSpan t) => (int)(t.Ticks / TimeOps.TicksPerDay);
    public static int Hours(TimeSpan t) => (int)(t.Ticks / TimeOps.TicksPerHour % 24);
    public static int Minutes(TimeSpan t) => (int)(t.Ticks / TimeOps.TicksPerMinute % 60);
    public static int Seconds(TimeSpan t) => (int)(t.Ticks / TimeOps.TicksPerSecond % 60);
    public static int Milliseconds(TimeSpan t) => (int)(t.Ticks / TimeOps.TicksPerMillisecond % 1000);
    public static long Ticks(TimeSpan t) => t.Ticks;
    public static double TotalDays(TimeSpan t) => (double)t.Ticks / TimeOps.TicksPerDay;
    public static double TotalHours(TimeSpan t) => (double)t.Ticks / TimeOps.TicksPerHour;
    public static double TotalMinutes(TimeSpan t) => (double)t.Ticks / TimeOps.TicksPerMinute;
    public static double TotalSeconds(TimeSpan t) => (double)t.Ticks / TimeOps.TicksPerSecond;
    public static double TotalMilliseconds(TimeSpan t) => (double)t.Ticks / TimeOps.TicksPerMillisecond;

    /// <summary>절댓값</summary>
    public static TimeSpan Duration(TimeSpan t) => t.Ticks == long.MinValue ? throw new OverflowException() : new(System.Math.Abs(t.Ticks));
    public static TimeSpan Negate(TimeSpan t) => t.Ticks == long.MinValue ? throw new OverflowException() : new(-t.Ticks);
    public static int Compare(TimeSpan a , TimeSpan b) => a.Ticks.CompareTo(b.Ticks);

    [JyunoOperator("+")] public static TimeSpan Add(TimeSpan a , TimeSpan b) => new(checked(a.Ticks + b.Ticks));
    [JyunoOperator("-")] public static TimeSpan Subtract(TimeSpan a , TimeSpan b) => new(checked(a.Ticks - b.Ticks));
    [Hidden, JyunoOperator("-x")] public static TimeSpan Neg(TimeSpan t) => Negate(t);
    [Hidden, JyunoOperator("==")] public static bool Eq(TimeSpan a , TimeSpan b) => a.Ticks == b.Ticks;
    [Hidden, JyunoOperator("<")] public static bool Lt(TimeSpan a , TimeSpan b) => a.Ticks < b.Ticks;
    [Hidden, JyunoOperator("<=")] public static bool Le(TimeSpan a , TimeSpan b) => a.Ticks <= b.Ticks;
    [Hidden, JyunoOperator(">")] public static bool Gt(TimeSpan a , TimeSpan b) => a.Ticks > b.Ticks;
    [Hidden, JyunoOperator(">=")] public static bool Ge(TimeSpan a , TimeSpan b) => a.Ticks >= b.Ticks;
}

/// <summary>지금 시간 (Time 라이브러리)</summary>
[JyunoNamespace("Jyuno.DateTime")]
public static class ClockLibrary
{
    /// <summary>지금 지역 시간</summary>
    public static DateTime Now() => new(DateTime.Now.Ticks);
    /// <summary>지금 UTC 시간</summary>
    public static DateTime UtcNow() => new(DateTime.UtcNow.Ticks);
    /// <summary>오늘 0시 (지역 시간)</summary>
    public static DateTime Today() => new(DateTime.Today.Ticks);
}

/// <summary>시간 재기 (Time 라이브러리)</summary>
[JyunoNamespace("Jyuno.Stopwatch")]
[JyunoType(typeof(Stopwatch) , "Stopwatch")]
[JyunoExtends(typeof(Stopwatch))]
public static class StopwatchLibrary
{
    /// <summary>멈춘 새 스톱워치</summary>
    public static Stopwatch New() => new();
    /// <summary>재기 시작한 새 스톱워치</summary>
    public static Stopwatch StartNew() => Stopwatch.StartNew();
    public static void Start(Stopwatch w) => w.Start();
    public static void Stop(Stopwatch w) => w.Stop();
    /// <summary>멈추고 0으로</summary>
    public static void Reset(Stopwatch w) => w.Reset();
    /// <summary>0부터 다시 재기 시작</summary>
    public static void Restart(Stopwatch w) => w.Restart();
    public static bool IsRunning(Stopwatch w) => w.IsRunning;
    public static TimeSpan Elapsed(Stopwatch w) => w.Elapsed;
    public static long ElapsedMilliseconds(Stopwatch w) => w.ElapsedMilliseconds;
}
