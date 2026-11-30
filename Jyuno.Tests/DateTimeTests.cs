using Jyuno.Analysis;
using Jyuno.Language;

namespace Jyuno.Tests;

//시간 명령어 (1.9.0부터, JyunoCommandSetup.DateTime): datetime, timespan
public class DateTimeTests
{
    static Runtime NewRuntime()
    {
        Runtime runtime = new();
        runtime.AddCommands(JyunoCommandSetup.DateTime);
        return runtime;
    }
    static object? Run(params string[] lines) => NewRuntime().Create(lines).Run();
    static object? Eval(string expression) => NewRuntime().Create().ExecuteLine(expression);
    static string Text(string expression) => (string)Eval($"(string {expression})")!;
    static JyunoException Error(params string[] lines) => Assert.Throws<JyunoException>(() => Run(lines));
    //d = create 다음 d.call의 결과를 문자열로
    static string After(string create , string call) => (string)Run($"d = {create}" , $"return (string (d.{call}))")!;

    [Fact]
    public void OnlyAddedWithDateTimeSetup()
    {
        var plain = new Runtime().GetGlobals();
        Assert.False(plain.ContainsKey("datetime"));
        Assert.False(plain.ContainsKey("datetime.now"));
        var globals = NewRuntime().GetGlobals();
        Assert.Equal(GlobalKind.Function , globals["datetime"].Kind);
        Assert.Equal(GlobalKind.Function , globals["timespan.fromseconds"].Kind);
        //읽을 때마다 값이 바뀌거나 새 구조체 값을 만드므로 상수가 아님
        Assert.Equal(GlobalKind.Variable , globals["datetime.now"].Kind);
        Assert.Equal(GlobalKind.Variable , globals["timespan.zero"].Kind);
        Assert.False(globals["datetime"].Builtin);
        Assert.Contains(JyunoCommandSetup.DateTime , JyunoCommandSetup.All.Setups);
        Assert.Contains(JyunoCommandSetup.DateTime , JyunoCommandSetup.Default.Setups);
        Assert.True(Script.NewRuntime().GetGlobals().ContainsKey("datetime.now"));
        var math = new Runtime();
        math.AddCommands(JyunoCommandSetup.Math);
        Assert.False(math.GetGlobals().ContainsKey("datetime"));
    }

    [Fact]
    public void Create_AndFields()
    {
        Assert.Equal(new List<object?> { 2026L , 11L , 29L , 14L , 30L , 5L , 250L , "unspecified" , 0L , 333L } ,
            Run("d = datetime 2026 11 29 14 30 5 250" , "return (list d.year d.month d.day d.hour d.minute d.second d.millisecond d.kind d.dayofweek d.dayofyear)"));
        Assert.Equal(new DateTime(2026 , 11 , 29).Ticks , Run("d = datetime 2026 11 29" , "return d.ticks"));
        Assert.Equal("utc" , Run("d = datetime 2026 11 29 'UTC'" , "return d.kind"));
        Assert.Equal("local" , Run("d = datetime 2026 11 29 1 2 3 'local'" , "return d.kind"));
        Assert.Equal(new DateTime(12345 , DateTimeKind.Utc).Ticks , Run("d = datetime 12345 'utc'" , "return d.ticks"));
        Assert.Equal("0001-01-01 00:00:00" , Text("(datetime)"));
        Assert.Equal("2026-11-29 14:30:05" , Text("(datetime 2026 11 29 14 30 5)"));
        Assert.Equal("2026-11-29 14:30:05.25" , Text("(datetime 2026 11 29 14 30 5 250)"));
        Assert.Equal("1970-01-01 00:00:00" , Text("datetime.unixepoch"));
        Assert.Equal("utc" , Run("d = datetime.unixepoch" , "return d.kind"));
        Assert.Equal("9999-12-31 23:59:59.9999999" , Text("datetime.max"));
    }

    [Fact]
    public void Create_Errors()
    {
        Assert.Contains("범위" , Error("d = datetime 2026 13 1").Message);
        Assert.Contains("종류" , Error("d = datetime 2026 1 1 'mars'").Message);
        Assert.Throws<JyunoException>(() => Run("d = datetime 2026 1"));
        Assert.Throws<JyunoException>(() => Run("d = datetime 2026 1 1.5"));
        Assert.Throws<JyunoException>(() => Run("d = datetime 99999999999 1 1"));
        //스크립트의 catch로 잡을수 있음
        Assert.Equal("caught" , Run("try" , "d = datetime 2026 2 30" , "catch e" , "return 'caught'" , "tried"));
    }

    [Fact]
    public void Now_UtcNow_Today()
    {
        DateTime before = DateTime.Now;
        var values = (List<object?>)Run("n = datetime.now" , "u = datetime.utcnow" , "t = datetime.today" , "return (list n.ticks n.kind u.kind t.kind t.hour (t == (n.date)))")!;
        DateTime after = DateTime.Now;
        Assert.InRange((long)values[0]! , before.Ticks , after.Ticks);
        Assert.Equal(new object?[] { "local" , "utc" , "local" , 0L } , values.Skip(1).Take(4));
        //자정을 지나는 순간이 아니라면 오늘
        if (before.Date == after.Date)
            Assert.Equal(true , values[5]);
    }

    [Fact]
    public void Immutable_AndCopied()
    {
        Assert.Contains("상수" , Error("d = datetime 2026 1 1" , "d.year = 2000").Message);
        //함수는 새 값을 돌려주고 원래 값은 그대로
        Assert.Equal(new List<object?> { 1L , 2L } , Run("d = datetime 2026 1 1" , "e = d.adddays 1" , "return (list d.day e.day)"));
        //복사한 값의 함수도 같은 값을 다룸
        Assert.Equal("2026-01-02 00:00:00" , Run("d = datetime 2026 1 1" , "l = list d" , "e = l[0]" , "return (string (e.adddays 1))"));
        Assert.Equal("2026-01-02 00:00:00" , Run("func next" , "param x" , "return x.adddays 1" , "endfunc" , "return (string (next (datetime 2026 1 1)))"));
    }

    [Fact]
    public void Add_Methods()
    {
        Assert.Equal("2026-03-01 00:00:00" , After("datetime 2026 2 28" , "adddays 1"));
        Assert.Equal("2028-02-29 00:00:00" , After("datetime 2024 2 29" , "addyears 4"));
        Assert.Equal("2027-02-28 00:00:00" , After("datetime 2026 11 30" , "addmonths 3"));
        Assert.Equal("2026-01-01 12:00:00" , After("datetime 2026 1 1" , "adddays 0.5"));
        Assert.Equal("2026-01-01 01:30:00" , After("datetime 2026 1 1" , "addhours 1.5"));
        Assert.Equal("2025-12-31 23:59:00" , After("datetime 2026 1 1" , "addminutes -1"));
        Assert.Equal("2026-01-01 00:00:01.5" , After("datetime 2026 1 1" , "addseconds 1.5"));
        Assert.Equal("2026-01-01 00:00:00.001" , After("datetime 2026 1 1" , "addmilliseconds 1"));
        Assert.Equal("2026-01-01 00:00:00.0000001" , After("datetime 2026 1 1" , "addticks 1"));
        //실수는 가장 가까운 틱으로 반올림 (모든 .NET에서 같음)
        Assert.Equal(new DateTime(2026 , 1 , 1).Ticks + 3 , Run("d = datetime 2026 1 1" , "e = d.addmilliseconds 0.0003" , "return e.ticks"));
        Assert.Equal("2026-01-02 03:04:05" , After("datetime 2026 1 1" , "add (timespan 1 3 4 5)"));
        Assert.Contains("범위" , Error("d = datetime.max" , "e = d.adddays 1").Message);
        Assert.Throws<JyunoException>(() => Run("d = datetime 2026 1 1" , "e = d.adddays 'x'"));
        Assert.Throws<JyunoException>(() => Run("d = datetime 2026 1 1" , "e = d.adddays (0.0 / 0.0)"));
        Assert.Throws<JyunoException>(() => Run("d = datetime 2026 1 1" , "e = d.add 3"));
    }

    [Fact]
    public void DateAndTimeOfDay_Kinds()
    {
        Assert.Equal(new List<object?> { "2026-11-29 00:00:00" , "14:30:05" } ,
            Run("d = datetime 2026 11 29 14 30 5" , "return (list (string (d.date)) (string (d.timeofday)))"));
        Assert.Equal(new List<object?> { "utc" , "local" , "unspecified" } ,
            Run("d = datetime 2026 1 1" , "u = d.specifykind 'utc'" , "l = d.specifykind 'local'" , "return (list u.kind l.kind d.kind)"));
        DateTime local = new(2026 , 6 , 1 , 12 , 0 , 0 , DateTimeKind.Local);
        Assert.Equal(local.ToUniversalTime().Ticks , Run("d = datetime 2026 6 1 12 0 0 'local'" , "u = d.touniversal" , "return u.ticks"));
        Assert.Equal("utc" , Run("d = datetime 2026 6 1 12 0 0 'local'" , "u = d.touniversal" , "return u.kind"));
        Assert.Equal(local.Ticks , Run("d = datetime 2026 6 1 12 0 0 'local'" , "u = d.touniversal" , "l = u.tolocal" , "return l.ticks"));
    }

    [Fact]
    public void Unix()
    {
        Assert.Equal(new List<object?> { "2025-11-29 07:06:40" , "utc" , 1764400000000L , 1764400000L } ,
            Run("d = datetime.fromunixtimemilliseconds 1764400000000" , "return (list (string d) d.kind (d.tounixtimemilliseconds) (d.tounixtimeseconds))"));
        Assert.Equal("1970-01-01 00:01:40" , Text("(datetime.fromunixtimeseconds 100)"));
        Assert.Throws<JyunoException>(() => Eval("(datetime.fromunixtimeseconds 999999999999999)"));
    }

    [Fact]
    public void Operators()
    {
        Assert.Equal(new List<object?> { "26.00:00:00" , 26L , 624.0 , true , true , true , false , true } , Run(
            "d = datetime 2026 11 29" , "e = datetime 2026 12 25" , "t = e - d" ,
            "return (list (string t) t.days t.totalhours (d < e) (e == (d + t)) (e - t == d) (d >= e) (d != e))"));
        //내장 함수와 정렬도 같은 기준
        Assert.Equal("[2025-01-01 00:00:00, 2026-01-01 00:00:00, 2026-01-03 00:00:00]" ,
            Run("l = list (datetime 2026 1 3) (datetime 2025 1 1) (datetime 2026 1 1)" , "list.sort l" , "return (string l)"));
        Assert.Equal("2026-01-01 02:00:00" , Text("(add (datetime 2026 1 1) (timespan.fromhours 2))"));
        Assert.Equal(true , Eval("(less (datetime 2026 1 1) (datetime 2026 1 2))"));
        Assert.Equal(true , Eval("(equal (datetime 2026 1 1) (datetime 2026 1 1))"));
        //C#처럼 종류는 비교하지 않음
        Assert.Equal(true , Eval("(equal (datetime 2026 1 1 'utc') (datetime 2026 1 1 'local'))"));
        Assert.Equal(false , Run("d = datetime 2026 1 1" , "return (d == null)"));
        Assert.Equal(false , Run("d = datetime 2026 1 1" , "return (d == (timespan))"));
        Assert.Contains("비교" , Error("d = datetime 2026 1 1" , "return (d < 3)").Message);
        Assert.Contains("timespan만 더할수" , Error("d = datetime 2026 1 1" , "return d + 1").Message);
        Assert.Throws<JyunoException>(() => Run("d = datetime 2026 1 1" , "return (-d)"));
        Assert.Throws<JyunoException>(() => Run("d = datetime 2026 1 1" , "return d - 'x'"));
    }

    [Fact]
    public void TimeSpan_CreateAndFields()
    {
        Assert.Equal(new List<object?> { 1L , 2L , 3L , 4L , 5L , new TimeSpan(1 , 2 , 3 , 4 , 5).Ticks , new TimeSpan(1 , 2 , 3 , 4 , 5).TotalHours } ,
            Run("t = timespan 1 2 3 4 5" , "return (list t.days t.hours t.minutes t.seconds t.milliseconds t.ticks t.totalhours)"));
        Assert.Equal("00:00:00" , Text("(timespan)"));
        Assert.Equal("00:00:00.0000010" , Text("(timespan 10)"));
        Assert.Equal("01:02:03" , Text("(timespan 1 2 3)"));
        Assert.Equal("1.02:03:04" , Text("(timespan 1 2 3 4)"));
        Assert.Equal("00:00:00" , Text("timespan.zero"));
        Assert.Equal(TimeSpan.MaxValue.Ticks , Run("t = timespan.max" , "return t.ticks"));
        Assert.Equal(TimeSpan.MinValue.Ticks , Run("t = timespan.min" , "return t.ticks"));
        Assert.Throws<JyunoException>(() => Run("t = timespan 1 2"));
        Assert.Throws<JyunoException>(() => Run("t = timespan 99999999 0 0 0"));
    }

    [Fact]
    public void TimeSpan_From()
    {
        Assert.Equal("1.12:00:00" , Text("(timespan.fromdays 1.5)"));
        Assert.Equal("02:00:00" , Text("(timespan.fromhours 2)"));
        Assert.Equal("00:01:30" , Text("(timespan.fromminutes 1.5)"));
        Assert.Equal("00:00:00.2500000" , Text("(timespan.fromseconds 0.25)"));
        Assert.Equal("00:00:00.0010000" , Text("(timespan.frommilliseconds 1)"));
        Assert.Equal(5L , Run("t = timespan.fromticks 5" , "return t.ticks"));
        //정수는 정확하게, 실수는 가장 가까운 틱으로
        Assert.Equal(9_000_000_000_000_000L , Run("t = timespan.fromticks 9000000000000000" , "return t.ticks"));
        Assert.Equal(2L , Run("t = timespan.fromseconds 0.00000015" , "return t.ticks"));
        Assert.Throws<JyunoException>(() => Run("t = timespan.fromdays 100000000000"));
        Assert.Throws<JyunoException>(() => Run("t = timespan.fromdays (0.0 / 0.0)"));
        Assert.Throws<JyunoException>(() => Run("t = timespan.fromdays"));
    }

    [Fact]
    public void TimeSpan_Operators()
    {
        Assert.Equal(new List<object?> { "02:04:06" , "00:31:01.5000000" , 62.05 , "-01:02:03" , "-01:02:03" , "01:33:04.5000000" , "01:02:03" , "02:03:04" , "00:01:02" } , Run(
            "t = timespan 1 2 3" ,
            "n = -t" ,
            "return (list (string (t * 2)) (string (t / 2)) (t / (timespan.fromminutes 1)) (string (-t)) (string (t.negate)) (string (t.multiply 1.5)) (string (n.duration)) (string (t + (timespan 1 1 1))) (string (t - (timespan 1 1 1))))"));
        Assert.Equal(new List<object?> { true , true , false , true } ,
            Run("a = timespan.fromhours 1" , "b = timespan 0 60 0" , "return (list (a == b) (a <= b) (a < b) (a > (timespan.fromminutes 59)))"));
        Assert.Equal(2.0 , Run("t = timespan 2 0 0" , "return (t.divide (timespan 1 0 0))"));
        Assert.Contains("0으로" , Error("t = timespan 1 2 3" , "return t / 0").Message);
        Assert.Contains("0으로" , Error("t = timespan 1 2 3" , "return t / (timespan)").Message);
        Assert.Throws<JyunoException>(() => Run("t = timespan.max" , "return t + (timespan 1)"));
        Assert.Throws<JyunoException>(() => Run("t = timespan.min" , "return (-t)"));
        Assert.Throws<JyunoException>(() => Run("t = timespan.max" , "return t * 2"));
        Assert.Throws<JyunoException>(() => Run("t = timespan 1 2 3" , "return t * 'x'"));
        Assert.Throws<JyunoException>(() => Run("t = timespan 1 2 3" , "return t + 1"));
    }

    [Fact]
    public void Parse_AndFormat()
    {
        Assert.Equal(new List<object?> { "2026-11-29 10:00:00" , "utc" } , Run("d = datetime.parse '2026-11-29T10:00:00Z'" , "return (list (string d) d.kind)"));
        Assert.Equal("unspecified" , Run("d = datetime.parse '2026-11-29 10:00'" , "return d.kind"));
        Assert.Equal("2026.11.29" , Run("d = datetime.parse '29/11/2026' 'dd/MM/yyyy'" , "return (d.tostring 'yyyy.MM.dd')"));
        Assert.Equal("2026-11-29T10:00:00.0000000Z" , Run("d = datetime.parse '2026-11-29T10:00:00Z'" , "return (d.tostring 'o')"));
        //문화권과 관계없음
        Assert.Equal("Sunday, November 29" , Run("d = datetime 2026 11 29" , "return (d.tostring 'dddd, MMMM d')"));
        Assert.Contains("형식" , Error("d = datetime.parse 'nope'").Message);
        Assert.Contains("형식" , Error("d = datetime.parse '2026' 'dd/MM/yyyy'").Message);
        Assert.Null(Eval("(datetime.tryparse 'nope')"));
        Assert.Null(Eval("(datetime.tryparse '2026' 'dd/MM/yyyy')"));
        Assert.Equal("2026-01-02 00:00:00" , Text("(datetime.tryparse '2026-01-02')"));
        Assert.Throws<JyunoException>(() => Eval("(datetime.tryparse 5)"));

        Assert.Equal("1.02:03:04.5000000" , Text("(timespan.parse '1.02:03:04.5')"));
        Assert.Equal("01:02:00" , Text("(timespan.parse '01:02' 'hh\\\\:mm')"));
        Assert.Null(Eval("(timespan.tryparse 'x')"));
        Assert.Contains("형식" , Error("t = timespan.parse 'x'").Message);
        Assert.Equal("1:2:03:04.5" , Run("t = timespan 1 2 3 4 500" , "return (t.tostring 'g')"));
        Assert.Equal("01:02:03" , Run("t = timespan 1 2 3" , "return (t.tostring)"));
        Assert.Contains("형식" , Error("d = datetime 2026 1 1" , "return (d.tostring '%')").Message);
    }

    [Fact]
    public void Calendar()
    {
        Assert.Equal(new List<object?> { true , false , 29L , 28L , 31L } ,
            Run("return (list (datetime.isleapyear 2024) (datetime.isleapyear 2026) (datetime.daysinmonth 2024 2) (datetime.daysinmonth 2026 2) (datetime.daysinmonth 2026 12))"));
        Assert.Throws<JyunoException>(() => Eval("(datetime.daysinmonth 2026 13)"));
        Assert.Throws<JyunoException>(() => Eval("(datetime.isleapyear 0)"));
    }

    [Fact]
    public void InUserStruct_AndOtherInterpreters()
    {
        //구조체의 필드에 담아도 문자열, 비교, 복사가 됨
        Assert.Equal(new List<object?> { "ev { name = x, at = 2026-01-01 00:00:00 }" , true , 2026L } ,
            Run("struct ev" , "param name" , "param at" , "endstruct" , "e = ev 'x' (datetime 2026 1 1)" , "f = e" , "return (list (string e) (e == f) e.at.year)"));
        //다른 인터프리터에서 만든 값과도 같은 구조체
        Runtime runtime = NewRuntime();
        object? a = runtime.Create(new[] { "return (datetime 2026 1 1)" }).Run();
        runtime.AddFunction("other" , _ => a);
        Assert.Equal(true , runtime.Create(new[] { "return ((other) == (datetime 2026 1 1))" }).Run());
        Assert.Equal(2L , runtime.Create(new[] { "o = other" , "n = o.adddays 1" , "return n.day" }).Run());
    }

    [Fact]
    public void CSharpSeesStructValue()
    {
        var value = Assert.IsAssignableFrom<StructValue>(Run("return (datetime 2026 11 29 1 2 3 'utc')"));
        Assert.Equal("datetime" , value.TypeName);
        Assert.Equal(new[] { "year" , "month" , "day" , "hour" , "minute" , "second" , "millisecond" , "ticks" , "kind" , "dayofweek" , "dayofyear" } , value.FieldNames);
        Assert.Equal(new DateTime(2026 , 11 , 29 , 1 , 2 , 3).Ticks , value["ticks"]);
        Assert.Equal("utc" , value["kind"]);
        Assert.Equal("2026-11-29 01:02:03" , value.ToString());
        var span = Assert.IsAssignableFrom<StructValue>(Run("return (timespan 1 2 3)"));
        Assert.Equal("timespan" , span.TypeName);
        Assert.Equal(3723.0 , span["totalseconds"]);
        Assert.Equal("01:02:03" , span.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WithOptimizations(bool optimize)
    {
        Interpreter interpreter = NewRuntime().Create(new[] {
            "func later" ,
            "  param d" ,
            "  param n" ,
            "  return d.adddays n" ,
            "endfunc" ,
            "d = datetime 2026 1 1" ,
            "total = timespan" ,
            "i = 0" ,
            "while i < 10" ,
            "  e = later d i" ,
            "  total += e - d" ,
            "  i += 1" ,
            "end" ,
            "return (list (string total) (d == (datetime 2026 1 1)) (string (later d 1)))"
        });
        interpreter.EscapeAnalysis = optimize;
        interpreter.Inlining = optimize;
        Assert.Equal(new List<object?> { "45.00:00:00" , true , "2026-01-02 00:00:00" } , interpreter.Run());
    }
}
