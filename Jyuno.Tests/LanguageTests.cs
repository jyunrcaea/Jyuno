namespace Jyuno.Tests;

public class InferenceTests
{
    [Fact]
    public void UntypedVariableFollowsFirstTypedUse()
    {
        // y는 int인 x와 더해지면서 int가 됨
        J.Lines("""
            int x = 10
            y = 20
            Jyuno.Console.WriteLine x + y
            Jyuno.Console.WriteLine (Jyuno.Convert.ToString y)
            """ , "30" , "20");
    }

    [Fact]
    public void UlongExampleFromSpec()
    {
        Assert.Equal(70UL , J.Result("""
            ulong a = 30
            b = 40
            c = a + b
            return c
            """));
    }

    [Fact]
    public void FreeIntegerDefaultsToLongAndRealToDouble()
    {
        Assert.Equal(5L , J.Result("c = 5\nreturn c"));
        Assert.Equal(1.5 , J.Result("c = 1.5\nreturn c"));
        Assert.Equal(1.5f , J.Result("auto d = 1.5f\nreturn d"));
    }

    [Fact]
    public void ConstantOutOfRangeIsCompileError()
    {
        J.CompileErrorContains("byte b = 300" , "범위");
        // 미정인 변수 y가 byte가 되는데 300은 들어가지 않음
        J.CompileErrorContains("""
            y = 300
            byte z = 1
            Jyuno.Console.Write z + y
            """ , "범위");
    }

    [Fact]
    public void UnicodeEscapeNeedsFourHexDigits()
    {
        J.Lines("""
            Jyuno.Console.WriteLine "\u0041\u004a\u00e9"
            Jyuno.Console.WriteLine '\u0041'
            """ , "AJé" , "A");
        // 16진수 4자리 사이의 공백은 받지 않음
        J.CompileErrorContains("Jyuno.Console.WriteLine \"\\u  41\"" , "16진수 4자리");
        J.CompileErrorContains("Jyuno.Console.WriteLine \"\\u004 \"" , "16진수 4자리");
        J.CompileErrorContains("Jyuno.Console.WriteLine '\\u 041'" , "16진수 4자리");
    }

    [Fact]
    public void TypeIsFixedAfterFirstAssignment()
    {
        J.CompileError("""
            y = 20
            int x = y
            y = "text"
            """);
    }

    [Fact]
    public void MixingUlongAndSignedIsUlong()
    {
        // 관대: C처럼 ulong과 부호 있는 정수는 ulong으로 계산 (기본은 C#처럼 오류)
        Assert.Equal(7UL , J.Result("""
            ulong a = 10
            long b = -3
            return a + b
            """ , J.Lenient));
        J.CompileErrorContains("ulong a = 10\nlong b = -3\nreturn a + b" , "ulong과 부호 있는 정수는 섞을수 없습니다");
    }

    [Fact]
    public void ImplicitNarrowingTruncatesLikeC()
    {
        // 관대: 좁아지는 쪽도 자동 (넘치는 비트는 버림). 기본은 형변환을 적음
        Assert.Equal(3L , J.Result("int a = 1\nlong b = 2\nreturn a + b"));
        Assert.Equal(1 , J.Result("long a = 1\nint b = a\nreturn b" , J.Lenient));
        Assert.Equal(705032704 , J.Result("long a = 5000000000\nint b = a\nreturn b" , J.Lenient));
        Assert.Equal(1 , J.Result("long a = 1\nint b = (int)a\nreturn b"));
        J.CompileErrorContains("long a = 1\nint b = a" , "(int)x 처럼 형변환하세요");
    }

    [Fact]
    public void ObjectHoldsAnything()
    {
        J.Lines("""
            using Jyuno
            object o = 1
            Console.WriteLine o
            o = "text"
            Console.WriteLine o
            """ , "1" , "text");
    }

    [Fact]
    public void IntegerOverflowWrapsInUnchecked()
    {
        Assert.Equal(int.MinValue , J.Result("int x = 2147483647\nunchecked { x += 1 }\nreturn x"));
        Assert.Equal((byte)4 , J.Result("byte b = 250\nunchecked { b += 10 }\nreturn b"));
    }

    [Fact]
    public void IntegerDivisionTruncates()
    {
        Assert.Equal(3L , J.Result("return 7 / 2"));
        Assert.Equal(3.5 , J.Result("return 7.0 / 2"));
        Assert.Equal(-1L , J.Result("return (-7) / 5"));
    }
}

public class FunctionTests
{
    [Fact]
    public void AutoFunctionIsInstantiatedPerCall()
    {
        J.Lines("""
            using Jyuno
            auto Add2 { x, y => return x + y }
            Console.WriteLine (Add2 1 2)
            Console.WriteLine (Add2 1.5 2)
            int i = 3
            Console.WriteLine (Add2 i 4)
            Console.WriteLine (Add2 "a" "b")
            """ , "3" , "3.5" , "7" , "ab");
    }

    [Fact]
    public void BodyThatDoesNotFitTheArgumentsIsCompileError()
    {
        J.CompileError("""
            auto Neg { x => return !x }
            y = Neg "text"
            """);
    }

    [Fact]
    public void FunctionsAreHoisted()
    {
        J.Lines("""
            Hello
            void Hello { Jyuno.Console.WriteLine "hi" }
            """ , "hi");
    }

    [Fact]
    public void NameAloneCallsZeroArgumentFunction()
    {
        var output = J.Output("""
            using Jyuno
            input = Console.ReadLine
            Console.WriteLine "got " + input
            rdln = :Console.ReadLine
            second = rdln
            Console.WriteLine second
            """ , input: "first\nsecond\n");
        Assert.Equal("got first\nsecond\n" , output);
    }

    [Fact]
    public void FunctionValueAndCallThroughVariable()
    {
        J.Lines("""
            using Jyuno
            f = :Add
            Console.WriteLine (f 3 4)
            g = :f
            Console.WriteLine (g 5 6)
            """ , "7" , "11");
    }

    [Fact]
    public void ReadingFunctionVariableBeforeItsTypeIsKnownIsError()
    {
        J.CompileErrorContains("""
            auto Id { x => return x }
            h = Id
            """ , "인자");
    }

    [Fact]
    public void Recursion()
    {
        Assert.Equal(6765L , J.Result("""
            long Fib { long n =>
                if n < 2 { return n }
                return (Fib n - 1) + (Fib n - 2)
            }
            return Fib 20
            """));
    }

    [Fact]
    public void MissingReturnIsCompileError()
    {
        J.CompileErrorContains("""
            int F { int x =>
                if x > 0 { return 1 }
            }
            """ , "return");
    }

    [Fact]
    public void ArgumentsAreOperatorExpressions()
    {
        J.Lines("""
            using Jyuno
            long Twice { long x => return x * 2 }
            n = 5
            Console.WriteLine (Twice n - 1)
            Console.WriteLine (Twice (-1))
            Console.WriteLine (Twice n) + 1
            """ , "8" , "-2" , "11");
    }

    [Fact]
    public void NegativeArgumentWithoutParentheses()
    {
        J.Lines("Jyuno.Console.WriteLine -5" , "-5");
        J.CompileErrorContains("Jyuno.Console.WriteLine - 5" , "'-'를 숫자에 붙여 쓰세요");
    }

    [Fact]
    public void LambdasCaptureVariablesByReference()
    {
        J.Lines("""
            using Jyuno
            total = 0
            List.ForEach [1, 2, 3] { p =>
                total += p
            }
            Console.WriteLine total
            counter = 0
            inc = { counter += 1 }
            inc
            inc
            Console.WriteLine counter
            """ , "6" , "2");
    }

    [Fact]
    public void LoopVariablesAreFreshPerIteration()
    {
        J.Prints("012\n" , """
            using Jyuno
            fs = List.New
            for i in Array.Range 3 {
                List.Add fs { i }
            }
            for f in fs { Console.Write (f) }
            Console.WriteLine
            """);
    }

    [Fact]
    public void LambdaParameterTypesComeFromTheCallSite()
    {
        J.Prints("[kiwi, apple, banana]\n" , """
            using Jyuno
            words = ["banana", "kiwi", "apple"]
            Array.Sort words { a, b => a.Length < b.Length }
            Console.WriteLine words
            """);
    }

    [Fact]
    public void ScriptFunctionAsComparer()
    {
        J.Prints("[b, aa, ccc]\n" , """
            using Jyuno
            bool ByLength { string a, string b => return a.Length < b.Length }
            words = ["ccc", "b", "aa"]
            Array.Sort words :ByLength
            Console.WriteLine words
            """);
    }

    [Fact]
    public void LocalAssignmentInFunctionChangesGlobal()
    {
        J.Lines("""
            using Jyuno
            count = 0
            void Bump { count += 1 }
            void Shadow { long count = 100 }
            Bump
            Shadow
            Bump
            Console.WriteLine count
            """ , "2");
    }

    [Fact]
    public void LoopAndCatchVariablesStayLocalInNestedBlocks()
    {
        // for와 catch의 변수를 안쪽 블록(if 등)에서 대입해도 전역 변수나 필드가 되지 않음
        J.Lines("""
            using Jyuno
            for i in [1, 2, 3] {
                if i == 2 {
                    i = 10
                }
                Console.WriteLine i
            }
            class C {
                for k in [1, 2] {
                    while k < 5 { k = k * 2 }
                }
                try { throw "x" } catch err {
                    if true { err = err }
                }
                N = 1
            }
            Console.WriteLine C
            """ , "1" , "10" , "3" , "C { N = 1 }");
        J.CompileErrorContains("for i in [1] {\n    if true { i = 2 }\n}\nJyuno.Console.WriteLine i" , "'i'");
        J.CompileErrorContains("try { } catch e {\n    if true { e = e }\n}\nJyuno.Console.WriteLine e" , "'e'");
    }

    [Fact]
    public void GlobalReadBeforeItsLineHasDefaultValue()
    {
        // 선언한 줄보다 먼저 읽은 전역 변수는 타입의 기본값 ("", 빈 리스트). 처음 부를 때 컴파일한 함수도 같음
        J.Lines("""
            using Jyuno
            void P {
                Console.WriteLine s.Length
                Console.WriteLine xs.Count
            }
            P
            string s = "abc"
            List<long> xs = [1, 2]
            P
            """ , "0" , "0" , "3" , "2");
    }
}

public class ConstexprTests
{
    [Fact]
    public void ConstexprCallWithConstantsIsFoldedAtCompileTime()
    {
        J.Lines("""
            using Jyuno
            constexpr string Concat2 { string a, string b => return a + b }
            const string Full = Concat2 "Park" "JinYoung"
            Console.WriteLine Full
            Console.WriteLine (Concat2 (Console.ReadLine ?? "") "!")
            """ , "ParkJinYoung" , "!");
    }

    [Fact]
    public void ConstexprThatFailsIsCompileError()
    {
        J.CompileErrorContains("""
            constexpr long Div { long a, long b => return a / b }
            x = Div 1 0
            """ , "constexpr");
    }

    [Fact]
    public void ConstexprCannotUseConsoleOrGlobals()
    {
        J.CompileErrorContains("""
            constexpr long F { long a =>
                Jyuno.Console.WriteLine a
                return a
            }
            """ , "constexpr");
        J.CompileErrorContains("""
            g = 1
            constexpr long F { long a => return a + g }
            """ , "전역");
    }

    [Fact]
    public void ConstexprInfiniteLoopIsLimited()
    {
        var e = J.CompileError("""
            constexpr long Loop { long a =>
                while true { a += 1 }
                return a
            }
            x = Loop 1
            """);
        Assert.Contains("constexpr" , e.Message);
    }

    [Fact]
    public void AddAndSubAreFunctionValues()
    {
        J.Lines("""
            using Jyuno
            Console.WriteLine (Add 1 2)
            Console.WriteLine (Sub 5 3)
            Console.WriteLine (List.Aggregate [1, 2, 3, 4] :Add)
            """ , "3" , "2" , "10");
    }

    [Fact]
    public void ConstMustBeConstant()
    {
        J.CompileErrorContains("const string? s = Jyuno.Console.ReadLine" , "컴파일할 때");
    }

    [Fact]
    public void PureBigIntCallsFoldIntoConst()
    {
        J.Lines("""
            using Jyuno
            const a = BigInt.Pow 2n 10
            const bigint b = BigInt.Gcd (-12n) 18n
            Console.WriteLine a
            Console.WriteLine b
            """ , "1024" , "6");
    }

    [Fact]
    public void AutoConstexprCannotReturnNullableMutableType()
    {
        J.CompileErrorContains("""
            constexpr auto Bad {
                x = null
                return x
            }
            r = Bad
            List<int>? z = r
            """ , "바꿀수 없는 값");
    }
}

public class NullTests
{
    [Fact]
    public void NullableAndNarrowing()
    {
        J.Lines("""
            using Jyuno
            int? count = null
            if count != null { Console.WriteLine count + 1 }
            count = 3
            if count != null { Console.WriteLine count + 1 }
            Console.WriteLine (count ?? 0)
            string? name = null
            Console.WriteLine name?.Length
            name ??= "abc"
            Console.WriteLine name?.Length
            """ , "4" , "3" , "null" , "3");
    }

    [Fact]
    public void LambdaAssigningInsideIfStopsNarrowing()
    {
        // if 블록 안의 람다가 변수에 대입하면 (블록 안에서 부를수 있으므로) 좁히지 않음
        J.CompileErrorContains(J.Strict , """
            long? x = 5
            if x != null {
                f = { x = null }
                f
                long y = x
            }
            """ , "'long?'");
        J.CompileErrorContains(J.Strict , """
            void Run { f => f }
            long? x = 5
            if x != null {
                Run { x = null }
                long y = x
            }
            """ , "'long?'");
        // 람다의 매개변수가 같은 이름을 가리면 바깥 변수는 그대로 좁힘
        J.Lines("""
            long? x = 5
            if x != null {
                f = { x => x = null }
                long y = x
                Jyuno.Console.WriteLine y
            }
            """ , "5");
    }

    [Fact]
    public void NullIntoNonNullableIsCompileError()
    {
        J.CompileErrorContains("int x = null" , "null");
        J.CompileErrorContains("string s = null" , "null");
    }

    [Fact]
    public void UntypedNullThenValueBecomesNullable()
    {
        Assert.Equal((long?)5 , J.Result("x = null\nx = 5\nreturn x"));
    }

    [Fact]
    public void NullableArithmeticIsLifted()
    {
        J.Lines("""
            using Jyuno
            int? a = null
            int? b = 2
            Console.WriteLine a + b
            Console.WriteLine a == null
            Console.WriteLine b < 3
            Console.WriteLine a < 3
            """ , "null" , "true" , "true" , "false");
    }

    [Fact]
    public void ConditionalWithNullBecomesNullable()
    {
        // 한쪽이 null이면 다른쪽 타입의 null 가능 타입 (int → int?, string → string?)
        J.Lines("""
            using Jyuno
            bool yes = true
            int one = 1
            string s = "hi"
            auto a = yes ? null : one
            auto b = !yes ? null : one
            auto c = yes ? one : null
            auto d = !yes ? one : null
            auto e = !yes ? null : s
            Console.WriteLine a
            Console.WriteLine b + 1
            Console.WriteLine c
            Console.WriteLine d == null
            Console.WriteLine e?.Length
            int? f = yes ? null : one
            Console.WriteLine f ?? 7
            """ , "null" , "2" , "1" , "true" , "2" , "7");
    }
}

public class ControlFlowTests
{
    [Fact]
    public void LoopsBreakContinue()
    {
        J.Prints("1245\nxxx\n" , """
            using Jyuno
            i = 0
            while i < 10 {
                i += 1
                if i == 3 { continue }
                if i == 6 { break }
                Console.Write i
            }
            Console.WriteLine
            repeat 3 { Console.Write "x" }
            Console.WriteLine
            """);
    }

    [Fact]
    public void ForOverListArrayString()
    {
        J.Prints("123abc\n" , """
            using Jyuno
            for x in [1, 2, 3] { Console.Write x }
            for c in "abc" { Console.Write c }
            Console.WriteLine
            """);
    }

    [Fact]
    public void TryCatchFinally()
    {
        J.Lines("""
            using Jyuno
            try {
                z = 0
                Console.WriteLine 1 / z
            } catch e {
                Console.WriteLine "caught: " + e.Message
            } finally {
                Console.WriteLine "finally"
            }
            try {
                throw "boom"
            } catch e {
                Console.WriteLine e.Value
            }
            """ , "caught: 0으로 나눌수 없습니다." , "finally" , "boom");
    }

    [Fact]
    public void ReturnFromInsideTryRunsFinally()
    {
        J.Lines("""
            using Jyuno
            long F {
                try {
                    return 1
                } finally {
                    Console.WriteLine "fin"
                }
            }
            Console.WriteLine F
            """ , "fin" , "1");
    }

    [Fact]
    public void ReturnFromCatch()
    {
        Assert.Equal(2L , J.Result("""
            long F {
                try {
                    throw 1
                } catch e {
                    return 2
                }
            }
            return F
            """));
    }

    [Fact]
    public void RethrowKeepsValue()
    {
        J.Lines("""
            using Jyuno
            try {
                try { throw 42 } catch e { throw }
            } catch e2 {
                Console.WriteLine e2.Value
            }
            """ , "42");
    }

    [Fact]
    public void TtlExitsTheBlock()
    {
        J.Lines("""
            using Jyuno
            n = 0
            ttl 0.05 {
                while true { n += 1 }
            }
            Console.WriteLine n > 0
            """ , "true");
    }

    [Fact]
    public void BreakOutsideLoopIsError()
    {
        J.CompileErrorContains("break" , "반복문");
        J.CompileErrorContains("while true { try { } finally { break } }" , "finally");
    }
}
