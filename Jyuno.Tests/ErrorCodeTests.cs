using System.Globalization;

namespace Jyuno.Tests;

/// <summary>오류의 종류 (메시지가 바뀌어도 프로그램이 오류를 구분할수 있음)</summary>
public class ErrorCodeTests
{
    [Theory]
    [InlineData("x = (1" , JyunoErrorCode.Syntax)]
    [InlineData("x = \"abc" , JyunoErrorCode.Syntax)]
    [InlineData("async = 1" , JyunoErrorCode.Syntax)]
    [InlineData("Prnt 1" , JyunoErrorCode.UndefinedName)]
    [InlineData("Foo x = null" , JyunoErrorCode.UndefinedName)]
    [InlineData("x = \"a\".Size" , JyunoErrorCode.UndefinedName)]
    [InlineData("using Nope" , JyunoErrorCode.UndefinedName)]
    [InlineData("class P { int X = 1 }\np = P\nreturn p.Y" , JyunoErrorCode.UndefinedName)]
    [InlineData("class P { int X = 1 }\np = P\np.Y = 3" , JyunoErrorCode.UndefinedName)]
    [InlineData("void F { }\nvoid F { }" , JyunoErrorCode.DuplicateName)]
    [InlineData("int x = 1\nint x = 2" , JyunoErrorCode.DuplicateName)]
    [InlineData("class P { private int X = 1 }\np = P\nreturn p.X" , JyunoErrorCode.Inaccessible)]
    [InlineData("int F { int x => return x }\nF 1 2" , JyunoErrorCode.ArgumentCount)]
    [InlineData("int F { int x => return x }\nF \"a\"" , JyunoErrorCode.TypeMismatch)]
    [InlineData("int x = \"a\"" , JyunoErrorCode.TypeMismatch)]
    [InlineData("string s = null" , JyunoErrorCode.TypeMismatch)]
    [InlineData("return \"a\" - 1" , JyunoErrorCode.InvalidOperator)]
    [InlineData("return true < 1" , JyunoErrorCode.InvalidOperator)]
    [InlineData("class P { int X = 1\n void F { } }\nP? p = P\np.F" , JyunoErrorCode.NullableValue)]
    [InlineData("string? s = \"a\"\nreturn s.Length" , JyunoErrorCode.NullableValue)]
    [InlineData("t = Jyuno.Console.ReadLine\nreturn t.Trim" , JyunoErrorCode.NullableValue)]
    [InlineData("T Id<T> { int x => throw \"a\" }\nId 1" , JyunoErrorCode.CannotInfer)]
    [InlineData("int F { int a => if a > 0 { return 1 } }\nF 1" , JyunoErrorCode.MissingReturn)]
    [InlineData("bool c = true\nvoid F { if c { x = 1 }; return x }\nF" , JyunoErrorCode.TypeMismatch)]
    [InlineData("int F { int a => if a > 0 { x = 1 }; return x }\nF 1" , JyunoErrorCode.UnassignedVariable)]
    [InlineData("const int A = 1\nA = 2" , JyunoErrorCode.ReadOnly)]
    [InlineData("s = \"abc\"\ns[0] = 'x'" , JyunoErrorCode.ReadOnly)]
    [InlineData("int x = 3\nconstexpr int Y = x" , JyunoErrorCode.NotConstant)]
    [InlineData("sbyte x = 300" , JyunoErrorCode.ConstantOutOfRange)]
    [InlineData("const int A = 2147483647\nreturn A + 1" , JyunoErrorCode.ConstantOutOfRange)]
    [InlineData("constexpr int F { int x => return 1 / x }\nconstexpr int A = F 0" , JyunoErrorCode.ConstantFailed)]
    [InlineData("import \"nope.uno\"" , JyunoErrorCode.ImportFailed)]
    [InlineData("break" , JyunoErrorCode.Compile)]
    public void CompileErrors(string code , JyunoErrorCode expected)
    {
        var e = J.CompileError(code);
        Assert.All(e.Errors , d => Assert.Equal(DiagnosticSeverity.Error , d.Severity));
        Assert.True(e.Errors.Any(d => d.Code == expected) , string.Join("\n" , e.Errors.Select(d => $"{d.Code}: {d}")));
        Assert.Equal(e.Errors[0].Code , e.Code);
    }

    [Theory]
    [InlineData("int a = 0\nreturn 1 / a" , JyunoErrorCode.DivideByZero)]
    [InlineData("int a = 2147483647\nreturn a + 1" , JyunoErrorCode.Overflow)]
    [InlineData("int a = 5\nint[] x = [1, 2]\nreturn x[a]" , JyunoErrorCode.IndexOutOfRange)]
    [InlineData("int a = 5\nList<int> x = [1, 2]\nreturn x[a]" , JyunoErrorCode.IndexOutOfRange)]
    [InlineData("int? a = null\nreturn a! + 1" , JyunoErrorCode.NullValue)]
    [InlineData("string? s = null\nreturn s!.Length" , JyunoErrorCode.NullValue)]
    [InlineData("object o = \"a\"\nreturn (int)o" , JyunoErrorCode.InvalidCast)]
    [InlineData("using Jyuno\ns = \"x\"\nreturn Convert.ToInt32 s" , JyunoErrorCode.InvalidFormat)]
    [InlineData("using Jyuno\nreturn Json.Parse \"[1,\"" , JyunoErrorCode.InvalidFormat)]
    [InlineData("using Jyuno\nn = -1\nreturn String.Repeat \"a\" n" , JyunoErrorCode.InvalidArgument)]
    [InlineData("Dictionary<string, int> d = [\"a\": 1]\nreturn d[\"b\"]" , JyunoErrorCode.NotFound)]
    [InlineData("using Jyuno\nDictionary<string, int> d = [\"a\": 1]\nDictionary.Add d \"a\" 2" , JyunoErrorCode.DuplicateKey)]
    [InlineData("using Jyuno\nList<int> l = []\nreturn List.First l" , JyunoErrorCode.EmptyCollection)]
    public void RuntimeErrors(string code , JyunoErrorCode expected)
        => Assert.Equal(expected , J.Throws<JyunoException>(code).Code);

    [Fact]
    public void Thrown() => Assert.Equal(JyunoErrorCode.Thrown , J.Throws<JyunoThrownException>("throw 3").Code);

    [Theory]
    [InlineData("int F { int x => return F x + 1 }\nreturn F 1" , JyunoErrorCode.CallDepth)]
    [InlineData("s = \"a\"\nwhile true { s = s + s }" , JyunoErrorCode.StringLength)]
    [InlineData("using Jyuno\nint n = 1000000000\nreturn int[n]" , JyunoErrorCode.ItemCount)]
    [InlineData("bigint n = 3n\nwhile true { n = n * n }" , JyunoErrorCode.BigIntSize)]
    [InlineData("List<string> l = []\nwhile true { l.Add (\"abc\" + l.Count) }" , JyunoErrorCode.Memory)]
    public void Limits(string code , JyunoErrorCode expected) => Assert.Equal(expected , J.Throws<JyunoLimitException>(code , rt => {
        rt.MemoryLimit = expected == JyunoErrorCode.Memory ? 1_000_000 : 0;
        rt.MaxStringLength = 10_000;
        rt.MaxCollectionCount = 1_000_000;
        rt.MaxBigIntegerBits = 10_000;
    }).Code);

    [Fact]
    public void CatchVariable() => J.Lines("""
        using Jyuno
        int zero = 0
        string? none = null
        void Try { Action a => try { a } catch e { Console.WriteLine e.Code } }
        Try { => x = 1 / zero }
        Try { => x = [1, 2][zero - 1] }
        Try { => x = none!.Length }
        Try { => s = "x"; x = Convert.ToInt32 s }
        Try { => throw "a" }
        Try { => object o = 3; s = (string)o }
        try { try { x = 1 / zero } catch e { throw } } catch e { Console.WriteLine (e.Code + " " + e.Line) }
        """ , "DivideByZero" , "IndexOutOfRange" , "NullValue" , "InvalidFormat" , "Thrown" , "InvalidCast" , "DivideByZero 11");

    [Fact]
    public void HostErrors()
    {
        static void setup(Runtime rt)
        {
            rt.AddFunction("Fail" , (Action)(() => throw new JyunoException("안 됨")));
            rt.AddFunction("Deny" , (Action)(() => throw new JyunoException(JyunoErrorCode.InvalidArgument , "안 됨")));
        }
        Assert.Equal(JyunoErrorCode.Runtime , J.Throws<JyunoException>("Fail" , setup).Code);
        Assert.Equal(JyunoErrorCode.InvalidArgument , J.Throws<JyunoException>("Deny" , setup).Code);
    }

    [Fact]
    public void Warnings()
    {
        var script = J.NewRuntime().Compile("""
            int count = 0
            int? a = 1
            int b = a
            void F { cuont = 5 }
            auto G { x => return x + bad }
            F
            """);
        Assert.All(script.Warnings , d => Assert.Equal(DiagnosticSeverity.Warning , d.Severity));
        Assert.Equal(new[] { JyunoErrorCode.PossibleNull , JyunoErrorCode.MistypedVariable , JyunoErrorCode.UncheckedName } , script.Warnings.OrderBy(d => d.Line).Select(d => d.Code));
    }

    /// <summary>이름과 숫자는 호환을 위해 바꾸지 않음 (더하기만 함)</summary>
    [Fact]
    public void CodesAreStable() => Assert.Equal(
        "Syntax=100 Compile=200 UndefinedName=201 DuplicateName=202 Ambiguous=203 Inaccessible=204 ArgumentCount=205 TypeMismatch=206 InvalidOperator=207 NullableValue=208 "
        + "CannotInfer=209 UnassignedVariable=210 MissingReturn=211 ReadOnly=212 NotConstant=213 ConstantOutOfRange=214 ConstantFailed=215 ImportFailed=216 NotSupported=217 "
        + "PossibleNull=301 MistypedVariable=302 UncheckedName=303 "
        + "Runtime=400 Thrown=401 DivideByZero=402 Overflow=403 IndexOutOfRange=404 NullValue=405 InvalidCast=406 InvalidFormat=407 InvalidArgument=408 InvalidOperation=409 "
        + "NotFound=410 DuplicateKey=411 EmptyCollection=412 Ttl=413 "
        + "Limit=500 CallDepth=501 Stack=502 Memory=503 StringLength=504 ItemCount=505 BigIntSize=506 ThreadCount=507 Time=508" ,
        string.Join(" " , Enum.GetValues<JyunoErrorCode>().Select(c => c + "=" + ((int)c).ToString(CultureInfo.InvariantCulture))));
}
