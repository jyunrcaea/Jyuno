using Jyuno.Language;
using System.Globalization;

namespace Jyuno;

//시간 명령어 (1.9.0부터, JyunoCommandSetup.DateTime)
//
//datetime, timespan: C#의 DateTime, TimeSpan을 옮긴 내장 구조체 값
//  값을 바꿀수 없음 (필드는 상수, adddays 같은 함수는 새 값을 돌려줌), 복사해도 같은 값
//  필드: d.year, d.month, ... / ts.days, ts.totalseconds, ... 함수: d.adddays 3, ts.tostring 'c' 등
//  연산자: datetime + timespan, datetime - datetime(→ timespan), datetime - timespan, timespan + - * /, 비교 연산자 (== <, 나머지는 이 둘에서 이끌어냄)
//  문자열로 바꾸면 datetime은 'yyyy-MM-dd HH:mm:ss.FFFFFFF', timespan은 C#의 'c' 형식 (문화권과 관계없음)
//datetime.now 같은 값은 읽을 때마다 새 구조체 값을 만드는 읽기 전용 프로퍼티
//
//실수로 시간을 더하거나 곱하면 가장 가까운 틱(100나노초)으로 반올림함 (C#은 .NET 버전마다 밀리초/틱으로 다르게 자름, 모든 타겟에서 같은 결과가 나오도록)
public partial class Interpreter
{
    //내장 구조체의 줄 번호 (음수라면 어느 인터프리터에서 만들었든 같은 구조체, interpret 값은 -1)
    const int DateTimeLine = -2, TimeSpanLine = -3;

    internal static void AddDateTimeCommands(CommandList dict)
    {
        dict.AddInterpreterFunction("datetime" , (interpreter , args) => interpreter.make_datetime(create_datetime(args)));
        dict.AddReadOnlyVariable("datetime.now" , () => reader("datetime.now").make_datetime(DateTime.Now));
        dict.AddReadOnlyVariable("datetime.utcnow" , () => reader("datetime.utcnow").make_datetime(DateTime.UtcNow));
        dict.AddReadOnlyVariable("datetime.today" , () => reader("datetime.today").make_datetime(DateTime.Today));
        dict.AddReadOnlyVariable("datetime.min" , () => reader("datetime.min").make_datetime(DateTime.MinValue));
        dict.AddReadOnlyVariable("datetime.max" , () => reader("datetime.max").make_datetime(DateTime.MaxValue));
        dict.AddReadOnlyVariable("datetime.unixepoch" , () => reader("datetime.unixepoch").make_datetime(unix_epoch));
        dict.AddInterpreterFunction("datetime.parse" , (interpreter , args) => {
            if (!parse_datetime(args , "datetime.parse" , out DateTime value , out Exception? error))
                throw error is null ? new JyunoException($"datetime.parse: 날짜/시간 형식이 올바르지 않습니다: \"{args[0]}\"")
                    : new JyunoException($"datetime.parse: 날짜/시간 형식이 올바르지 않습니다: \"{args[0]}\" ({error.Message})" , error);
            return interpreter.make_datetime(value);
        });
        dict.AddInterpreterFunction("datetime.tryparse" , (interpreter , args) => parse_datetime(args , "datetime.tryparse" , out DateTime value , out _) ? interpreter.make_datetime(value) : null);
        dict.AddInterpreterFunction("datetime.fromunixtimeseconds" , (interpreter , args) => {
            long seconds = integer(one(args , "datetime.fromunixtimeseconds") , "datetime.fromunixtimeseconds");
            return interpreter.make_datetime(guard("datetime.fromunixtimeseconds" , () => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime));
        });
        dict.AddInterpreterFunction("datetime.fromunixtimemilliseconds" , (interpreter , args) => {
            long milliseconds = integer(one(args , "datetime.fromunixtimemilliseconds") , "datetime.fromunixtimemilliseconds");
            return interpreter.make_datetime(guard("datetime.fromunixtimemilliseconds" , () => DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime));
        });
        dict.AddPureFunction("datetime.isleapyear" , args => {
            int year = int32(one(args , "datetime.isleapyear") , "datetime.isleapyear");
            return guard("datetime.isleapyear" , () => DateTime.IsLeapYear(year));
        });
        dict.AddPureFunction("datetime.daysinmonth" , args => {
            if (args.Length is not 2)
                throw new JyunoException("datetime.daysinmonth 다음에는 연과 월이 와야 합니다.");
            int year = int32(args[0] , "datetime.daysinmonth"), month = int32(args[1] , "datetime.daysinmonth");
            return guard("datetime.daysinmonth" , () => (long)DateTime.DaysInMonth(year , month));
        });

        dict.AddInterpreterFunction("timespan" , (interpreter , args) => interpreter.make_timespan(create_timespan(args)));
        dict.AddReadOnlyVariable("timespan.zero" , () => reader("timespan.zero").make_timespan(TimeSpan.Zero));
        dict.AddReadOnlyVariable("timespan.min" , () => reader("timespan.min").make_timespan(TimeSpan.MinValue));
        dict.AddReadOnlyVariable("timespan.max" , () => reader("timespan.max").make_timespan(TimeSpan.MaxValue));
        foreach (var (unit , ticks_per_unit) in new[] { ("days" , TimeSpan.TicksPerDay) , ("hours" , TimeSpan.TicksPerHour) , ("minutes" , TimeSpan.TicksPerMinute) ,
            ("seconds" , TimeSpan.TicksPerSecond) , ("milliseconds" , TimeSpan.TicksPerMillisecond) , ("ticks" , 1L) })
        {
            string name = "timespan.from" + unit;
            dict.AddInterpreterFunction(name , (interpreter , args) => interpreter.make_timespan(new TimeSpan(ticks_from(one(args , name) , ticks_per_unit , name))));
        }
        dict.AddInterpreterFunction("timespan.parse" , (interpreter , args) => {
            if (!parse_timespan(args , "timespan.parse" , out TimeSpan value , out Exception? error))
                throw error is null ? new JyunoException($"timespan.parse: 시간 간격 형식이 올바르지 않습니다: \"{args[0]}\"")
                    : new JyunoException($"timespan.parse: 시간 간격 형식이 올바르지 않습니다: \"{args[0]}\" ({error.Message})" , error);
            return interpreter.make_timespan(value);
        });
        dict.AddInterpreterFunction("timespan.tryparse" , (interpreter , args) => parse_timespan(args , "timespan.tryparse" , out TimeSpan value , out _) ? interpreter.make_timespan(value) : null);
    }

    //─────────── datetime ───────────

    static readonly DateTime unix_epoch = new(1970 , 1 , 1 , 0 , 0 , 0 , DateTimeKind.Utc);

    //datetime / datetime (틱) / datetime (연) (월) (일) / ... (시) (분) (초) / ... (밀리초), 마지막에 종류('local', 'utc', 'unspecified')를 넣을수 있음
    static DateTime create_datetime(object?[] args)
    {
        const string name = "datetime";
        int count = args.Length;
        DateTimeKind kind = DateTimeKind.Unspecified;
        if (count > 0 && args[count - 1] is string text)
        {
            kind = parse_kind(text , name);
            count--;
        }
        int at(int index) => int32(args[index] , name);
        return count switch {
            0 => DateTime.SpecifyKind(DateTime.MinValue , kind),
            1 => guard(name , () => new DateTime(integer(args[0] , name) , kind)),
            3 => guard(name , () => new DateTime(at(0) , at(1) , at(2) , 0 , 0 , 0 , kind)),
            6 => guard(name , () => new DateTime(at(0) , at(1) , at(2) , at(3) , at(4) , at(5) , kind)),
            7 => guard(name , () => new DateTime(at(0) , at(1) , at(2) , at(3) , at(4) , at(5) , at(6) , kind)),
            _ => throw new JyunoException("datetime 다음에는 (틱), (연 월 일), (연 월 일 시 분 초), (연 월 일 시 분 초 밀리초) 중 하나가 오고, 마지막에 종류('local', 'utc', 'unspecified')를 넣을수 있습니다.")
        };
    }

    //datetime.parse (문자열) / ... (형식): 문화권과 관계없이 읽고, 'Z'나 시간대가 붙어있다면 종류를 그대로 살림 (RoundtripKind)
    static bool parse_datetime(object?[] args , string name , out DateTime value , out Exception? error)
    {
        (string text , string? format) = parse_args(args , name);
        error = null;
        try
        {
            if (format is null)
                return DateTime.TryParse(text , CultureInfo.InvariantCulture , DateTimeStyles.RoundtripKind , out value);
            value = DateTime.ParseExact(text , format , CultureInfo.InvariantCulture , DateTimeStyles.RoundtripKind);
            return true;
        }
        catch (FormatException e)
        {
            error = e;
            value = default;
            return false;
        }
    }

    static string kind_name(DateTimeKind kind) => kind switch { DateTimeKind.Local => "local" , DateTimeKind.Utc => "utc" , _ => "unspecified" };
    static DateTimeKind parse_kind(string text , string name) => text.ToLowerInvariant() switch {
        "local" => DateTimeKind.Local,
        "utc" => DateTimeKind.Utc,
        "unspecified" => DateTimeKind.Unspecified,
        _ => throw new JyunoException($"{name}: 종류는 'local', 'utc', 'unspecified' 중 하나여야 합니다. (\"{text}\")")
    };

    static string datetime_text(DateTime value) => value.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF" , CultureInfo.InvariantCulture);

    static DateTime add_ticks(DateTime value , long ticks , string name) => guard(name , () => value.AddTicks(ticks));

    //datetime 값의 필드 (생성자에서 만든 순서)
    static readonly string[] datetime_fields = { "year" , "month" , "day" , "hour" , "minute" , "second" , "millisecond" , "ticks" , "kind" , "dayofweek" , "dayofyear" };
    //datetime 값의 함수와 다시 정의한 연산자
    static readonly (string Name, Func<Interpreter , DateTime , object?[] , object?> Body)[] datetime_methods = {
        ("add" , (i , d , a) => i.make_datetime(add_ticks(d , timespan_of(one(a , "add") , "add").Ticks , "add"))),
        ("subtract" , (i , d , a) => subtract(i , d , one(a , "subtract") , "subtract")),
        ("addyears" , (i , d , a) => i.make_datetime(guard("addyears" , () => d.AddYears(int32(one(a , "addyears") , "addyears"))))),
        ("addmonths" , (i , d , a) => i.make_datetime(guard("addmonths" , () => d.AddMonths(int32(one(a , "addmonths") , "addmonths"))))),
        ("adddays" , (i , d , a) => i.make_datetime(add_ticks(d , ticks_from(one(a , "adddays") , TimeSpan.TicksPerDay , "adddays") , "adddays"))),
        ("addhours" , (i , d , a) => i.make_datetime(add_ticks(d , ticks_from(one(a , "addhours") , TimeSpan.TicksPerHour , "addhours") , "addhours"))),
        ("addminutes" , (i , d , a) => i.make_datetime(add_ticks(d , ticks_from(one(a , "addminutes") , TimeSpan.TicksPerMinute , "addminutes") , "addminutes"))),
        ("addseconds" , (i , d , a) => i.make_datetime(add_ticks(d , ticks_from(one(a , "addseconds") , TimeSpan.TicksPerSecond , "addseconds") , "addseconds"))),
        ("addmilliseconds" , (i , d , a) => i.make_datetime(add_ticks(d , ticks_from(one(a , "addmilliseconds") , TimeSpan.TicksPerMillisecond , "addmilliseconds") , "addmilliseconds"))),
        ("addticks" , (i , d , a) => i.make_datetime(add_ticks(d , integer(one(a , "addticks") , "addticks") , "addticks"))),
        ("date" , (i , d , a) => i.make_datetime(d.Date)),
        ("timeofday" , (i , d , a) => i.make_timespan(d.TimeOfDay)),
        ("tolocal" , (i , d , a) => i.make_datetime(guard("tolocal" , () => d.ToLocalTime()))),
        ("touniversal" , (i , d , a) => i.make_datetime(guard("touniversal" , () => d.ToUniversalTime()))),
        ("specifykind" , (i , d , a) => i.make_datetime(DateTime.SpecifyKind(d , parse_kind(one(a , "specifykind") as string ?? throw new JyunoException("specifykind 다음에는 종류('local', 'utc', 'unspecified')가 와야 합니다.") , "specifykind")))),
        //C#의 DateTimeOffset처럼 종류가 unspecified라면 local로 봄
        ("tounixtimeseconds" , (i , d , a) => guard("tounixtimeseconds" , () => new DateTimeOffset(d).ToUnixTimeSeconds())),
        ("tounixtimemilliseconds" , (i , d , a) => guard("tounixtimemilliseconds" , () => new DateTimeOffset(d).ToUnixTimeMilliseconds())),
        ("tostring" , (i , d , a) => a.Length is 0 ? datetime_text(d) : guard("tostring" , () => d.ToString(format_of(a , "tostring") , CultureInfo.InvariantCulture))),
        ("+" , (i , d , a) => i.make_datetime(add_ticks(d , a.Length is 1 && a[0] is StructInstance { Native: TimeSpan span } ? span.Ticks
            : throw new JyunoException($"datetime에는 timespan만 더할수 있습니다. ('{show(a)}')") , "+"))),
        ("-" , (i , d , a) => a.Length is 0 ? throw new JyunoException("datetime에는 단항 연산자 -를 쓸수 없습니다.") : subtract(i , d , a[0] , "-")),
        //C#처럼 종류는 비교하지 않고 틱만 비교
        ("==" , (i , d , a) => a.Length > 0 && a[0] is StructInstance { Native: DateTime other } && d == other),
        ("<" , (i , d , a) => a.Length > 0 && a[0] is StructInstance { Native: DateTime other } ? d < other
            : throw new JyunoException($"datetime은 datetime과만 비교할수 있습니다. ('{show(a)}')")),
    };
    static readonly string[] datetime_members = datetime_fields.Concat(datetime_methods.Select(o => o.Name)).ToArray();

    //d - datetime → timespan, d - timespan → datetime
    static object subtract(Interpreter interpreter , DateTime value , object? other , string name) => other switch {
        StructInstance { Native: DateTime date } => interpreter.make_timespan(guard(name , () => value - date)),
        StructInstance { Native: TimeSpan span } => interpreter.make_datetime(add_ticks(value , span.Ticks == long.MinValue ? throw new JyunoException($"{name}: 시간 간격이 너무 깁니다.") : -span.Ticks , name)),
        _ => throw new JyunoException($"datetime에서는 datetime 또는 timespan만 뺄수 있습니다. ('{Values.Show(other)}')")
    };

    //이 인터프리터의 datetime 구조체 값
    JyunoStructType? datetime_type;
    StructInstance make_datetime(DateTime value)
    {
        JyunoStructType type = datetime_type ??= new JyunoStructType(this , "datetime" , DateTimeLine , DateTimeLine , top , false) { Text = o => datetime_text((DateTime)o.Native!) };
        Scope scope = new(null);
        StructInstance instance = new(type , scope) { Native = value , Members = datetime_members };
        constant(scope , "year" , (long)value.Year);
        constant(scope , "month" , (long)value.Month);
        constant(scope , "day" , (long)value.Day);
        constant(scope , "hour" , (long)value.Hour);
        constant(scope , "minute" , (long)value.Minute);
        constant(scope , "second" , (long)value.Second);
        constant(scope , "millisecond" , (long)value.Millisecond);
        constant(scope , "ticks" , value.Ticks);
        constant(scope , "kind" , kind_name(value.Kind));
        constant(scope , "dayofweek" , (long)value.DayOfWeek);
        constant(scope , "dayofyear" , (long)value.DayOfYear);
        foreach (var (name , body) in datetime_methods)
            scope.Set(name , new ValueMethod<DateTime>(body , value) { Name = name } , out _);
        return instance;
    }

    //─────────── timespan ───────────

    //timespan / timespan (틱) / timespan (시) (분) (초) / timespan (일) (시) (분) (초) / ... (밀리초)
    static TimeSpan create_timespan(object?[] args)
    {
        const string name = "timespan";
        int at(int index) => int32(args[index] , name);
        return args.Length switch {
            0 => TimeSpan.Zero,
            1 => new TimeSpan(integer(args[0] , name)),
            3 => guard(name , () => new TimeSpan(at(0) , at(1) , at(2))),
            4 => guard(name , () => new TimeSpan(at(0) , at(1) , at(2) , at(3))),
            5 => guard(name , () => new TimeSpan(at(0) , at(1) , at(2) , at(3) , at(4))),
            _ => throw new JyunoException("timespan 다음에는 (틱), (시 분 초), (일 시 분 초), (일 시 분 초 밀리초) 중 하나가 와야 합니다.")
        };
    }

    //timespan.parse (문자열) / ... (형식): 문화권과 관계없이 읽음
    static bool parse_timespan(object?[] args , string name , out TimeSpan value , out Exception? error)
    {
        (string text , string? format) = parse_args(args , name);
        error = null;
        try
        {
            if (format is null)
                return TimeSpan.TryParse(text , CultureInfo.InvariantCulture , out value);
            value = TimeSpan.ParseExact(text , format , CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception e) when (e is FormatException or OverflowException)
        {
            error = e;
            value = default;
            return false;
        }
    }

    static string timespan_text(TimeSpan value) => value.ToString("c" , CultureInfo.InvariantCulture);

    static TimeSpan timespan_of(object? value , string name) => value is StructInstance { Native: TimeSpan span } ? span
        : throw new JyunoException($"{name}: timespan 값이 필요합니다. ('{Values.Show(value)}')");

    static TimeSpan negate(TimeSpan value , string name) => value.Ticks == long.MinValue ? throw new JyunoException($"{name}: 시간 간격이 너무 깁니다.") : new TimeSpan(-value.Ticks);
    static TimeSpan plus(TimeSpan a , TimeSpan b , string name) => guard(name , () => a + b);
    static TimeSpan minus(TimeSpan a , TimeSpan b , string name) => guard(name , () => a - b);
    //정수를 곱하면 정확하게, 실수를 곱하면 가장 가까운 틱으로
    static TimeSpan multiply(TimeSpan value , object? factor , string name)
    {
        if (Values.TryGetInteger(factor ?? throw JyunoCommands.null_exception , out long integer_factor))
            return guard(name , () => new TimeSpan(checked(value.Ticks * integer_factor)));
        if (Values.TryGetReal(factor , out double real))
            return new TimeSpan(ticks_of(value.Ticks * real , name));
        throw new JyunoException($"{name}: timespan에는 숫자만 곱할수 있습니다. ('{Values.Show(factor)}')");
    }
    //숫자로 나누면 timespan, timespan으로 나누면 몇 배인지 (실수)
    static object divide(Interpreter interpreter , TimeSpan value , object? divisor , string name)
    {
        if (divisor is StructInstance { Native: TimeSpan span })
            return span.Ticks is 0 ? throw new JyunoException($"{name}: 0으로 나눌수 없습니다.") : value.Ticks / (double)span.Ticks;
        if (!Values.TryGetReal(divisor ?? throw JyunoCommands.null_exception , out double real))
            throw new JyunoException($"{name}: timespan은 숫자나 timespan으로만 나눌수 있습니다. ('{Values.Show(divisor)}')");
        if (real == 0)
            throw new JyunoException($"{name}: 0으로 나눌수 없습니다.");
        return interpreter.make_timespan(new TimeSpan(ticks_of(value.Ticks / real , name)));
    }

    static readonly string[] timespan_fields = { "days" , "hours" , "minutes" , "seconds" , "milliseconds" , "ticks" ,
        "totaldays" , "totalhours" , "totalminutes" , "totalseconds" , "totalmilliseconds" };
    static readonly (string Name, Func<Interpreter , TimeSpan , object?[] , object?> Body)[] timespan_methods = {
        ("add" , (i , t , a) => i.make_timespan(plus(t , timespan_of(one(a , "add") , "add") , "add"))),
        ("subtract" , (i , t , a) => i.make_timespan(minus(t , timespan_of(one(a , "subtract") , "subtract") , "subtract"))),
        ("negate" , (i , t , a) => i.make_timespan(negate(t , "negate"))),
        ("duration" , (i , t , a) => i.make_timespan(t.Ticks == long.MinValue ? throw new JyunoException("duration: 시간 간격이 너무 깁니다.") : t.Duration())),
        ("multiply" , (i , t , a) => i.make_timespan(multiply(t , one(a , "multiply") , "multiply"))),
        ("divide" , (i , t , a) => divide(i , t , one(a , "divide") , "divide")),
        ("tostring" , (i , t , a) => a.Length is 0 ? timespan_text(t) : guard("tostring" , () => t.ToString(format_of(a , "tostring") , CultureInfo.InvariantCulture))),
        ("+" , (i , t , a) => a.Length is 0 ? i.make_timespan(t) : i.make_timespan(plus(t , timespan_of(a[0] , "+") , "+"))),
        ("-" , (i , t , a) => i.make_timespan(a.Length is 0 ? negate(t , "-") : minus(t , timespan_of(a[0] , "-") , "-"))),
        ("*" , (i , t , a) => i.make_timespan(multiply(t , one(a , "*") , "*"))),
        ("/" , (i , t , a) => divide(i , t , one(a , "/") , "/")),
        ("==" , (i , t , a) => a.Length > 0 && a[0] is StructInstance { Native: TimeSpan other } && t == other),
        ("<" , (i , t , a) => a.Length > 0 && a[0] is StructInstance { Native: TimeSpan other } ? t < other
            : throw new JyunoException($"timespan은 timespan과만 비교할수 있습니다. ('{show(a)}')")),
    };
    static readonly string[] timespan_members = timespan_fields.Concat(timespan_methods.Select(o => o.Name)).ToArray();

    //이 인터프리터의 timespan 구조체 값
    JyunoStructType? timespan_type;
    StructInstance make_timespan(TimeSpan value)
    {
        JyunoStructType type = timespan_type ??= new JyunoStructType(this , "timespan" , TimeSpanLine , TimeSpanLine , top , false) { Text = o => timespan_text((TimeSpan)o.Native!) };
        Scope scope = new(null);
        StructInstance instance = new(type , scope) { Native = value , Members = timespan_members };
        constant(scope , "days" , (long)value.Days);
        constant(scope , "hours" , (long)value.Hours);
        constant(scope , "minutes" , (long)value.Minutes);
        constant(scope , "seconds" , (long)value.Seconds);
        constant(scope , "milliseconds" , (long)value.Milliseconds);
        constant(scope , "ticks" , value.Ticks);
        constant(scope , "totaldays" , value.TotalDays);
        constant(scope , "totalhours" , value.TotalHours);
        constant(scope , "totalminutes" , value.TotalMinutes);
        constant(scope , "totalseconds" , value.TotalSeconds);
        constant(scope , "totalmilliseconds" , value.TotalMilliseconds);
        foreach (var (name , body) in timespan_methods)
            scope.Set(name , new ValueMethod<TimeSpan>(body , value) { Name = name } , out _);
        return instance;
    }

    //─────────── 공통 ───────────

    //내장 구조체 값(datetime, timespan)의 함수: 그 값을 담고 있음 (값이 바뀌지 않으므로 복사한 구조체 값과 같이 써도 됨)
    sealed class ValueMethod<T> : InterpreterCommand
    {
        public ValueMethod(Func<Interpreter , T , object?[] , object?> body , T value)
        {
            this.body = body;
            this.value = value;
        }
        readonly Func<Interpreter , T , object?[] , object?> body;
        readonly T value;
        public override object? Invoke(Interpreter interpreter , object?[] args) => body(interpreter , value , args);
    }

    static void constant(Scope scope , string name , object? value) => scope.Set(name , new JyunoConstantVariable(value) , out _);

    //datetime.now 등을 읽은 인터프리터
    static Interpreter reader(string name) => active ?? throw new JyunoException($"{name}은/는 스크립트를 실행하는 중에만 읽을수 있습니다.");

    static string show(object?[] args) => args.Length is 1 ? Values.Show(args[0]) : string.Join(" " , args.Select(Values.Show));

    static object? one(object?[] args , string name) => args.Length is 1 ? args[0] : throw new JyunoException($"{name} 다음에는 값 하나가 와야 합니다.");

    static long integer(object? value , string name) => Values.TryGetInteger(value ?? throw JyunoCommands.null_exception , out long result) ? result
        : throw new JyunoException($"{name}: 정수가 필요합니다. ('{Values.Show(value)}')");

    static int int32(object? value , string name)
    {
        long result = integer(value , name);
        return result is >= int.MinValue and <= int.MaxValue ? (int)result : throw new JyunoException($"{name}: 값이 너무 큽니다. ({result})");
    }

    //시간의 양을 틱으로: 정수라면 정확하게, 실수라면 가장 가까운 틱으로 반올림
    static long ticks_from(object? value , long unit , string name)
    {
        if (Values.TryGetInteger(value ?? throw JyunoCommands.null_exception , out long integer_value))
        {
            try
            {
                return checked(integer_value * unit);
            }
            catch (OverflowException)
            {
                throw new JyunoException($"{name}: 시간 간격이 너무 깁니다.");
            }
        }
        if (Values.TryGetReal(value , out double real))
            return ticks_of(real * unit , name);
        throw new JyunoException($"{name}: 숫자가 필요합니다. ('{Values.Show(value)}')");
    }
    static long ticks_of(double ticks , string name)
    {
        ticks = Math.Round(ticks);
        //(double)long.MaxValue는 2^63으로 올림되므로 같아도 범위 밖
        if (double.IsNaN(ticks) || ticks >= 9223372036854775808.0 || ticks < -9223372036854775808.0)
            throw new JyunoException($"{name}: 시간 간격이 너무 길거나 숫자가 아닙니다.");
        return (long)ticks;
    }

    //(문자열) 또는 (문자열) (형식)
    static (string Text, string? Format) parse_args(object?[] args , string name)
    {
        if (args.Length is < 1 or > 2 || args[0] is not string text || (args.Length is 2 && args[1] is not string))
            throw new JyunoException($"{name} 다음에는 읽을 문자열과, 필요하다면 형식 문자열이 와야 합니다.");
        return (text , args.Length is 2 ? (string)args[1]! : null);
    }
    static string format_of(object?[] args , string name) => args.Length is 1 && args[0] is string format ? format
        : throw new JyunoException($"{name} 다음에는 형식 문자열 하나만 올수 있습니다.");

    //C#의 범위/형식 오류를 스크립트에서 잡을수 있는 오류로
    static T guard<T>(string name , Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (e is ArgumentException or OverflowException)
        {
            throw new JyunoException($"{name}: 값이 올바르지 않거나 범위를 벗어났습니다. ({e.Message})" , e);
        }
        catch (FormatException e)
        {
            throw new JyunoException($"{name}: 형식 문자열이 올바르지 않습니다. ({e.Message})" , e);
        }
    }
}
