namespace Jyuno.Language;

/// <summary>
/// 스크립트에서 호출할수 있는 함수 (C# 함수, 스크립트의 func/struct, 내장 명령어).
/// 1.10.0부터 함수는 값이기도 하므로, 스크립트가 C# 함수에 넘긴 함수 값(콜백)도 이 타입으로 받아서 <see cref="Execute"/>로 호출할수 있습니다.
/// (스크립트의 함수라면 그 함수를 만든 인터프리터에서 실행하며, 그 인터프리터가 다른 스레드에서 실행중이라면 <see cref="JyunoException"/>)
/// </summary>
public interface FunctionInterface
{
    public object? Execute(params object?[] args);
}

public class NativeFunction : FunctionInterface
{
    public NativeFunction( Func<object?[] , object?> action)
    {
        func = action;
    }

    Func<object?[],object?> func;
    public object? Execute(params object?[] args) => func(args);
    //인자가 모두 상수일때 컴파일하면서 미리 계산해도 되는지 (같은 인자에 항상 같은 값을 돌려주고 부수 효과가 없는 내장 함수만)
    internal Func<object?[] , bool>? Foldable { get; init; }
    //호출 자리 특화에서 인자 배열 없이 바로 계산할수 있는 내장 함수의 종류 (Compiler/IntrinsicCall.cs)
    internal Intrinsic Intrinsic { get; init; }
    //프로그램이 Runtime.AddFunction으로 추가한 함수인지 (돌려준 큰 값을 메모리 한도에서 셈, 1.7.0부터)
    internal bool Host { get; init; }
    //처음 추가된 이름 (함수 값을 문자열로 바꿀 때 사용, 1.10.0부터)
    internal string? Name { get; set; }
    /// <summary>함수 값을 문자열로 바꾼 결과 (<c>func 이름</c>, 1.10.0부터)</summary>
    public override string ToString() => FunctionText.Of(Name);
}

//호출 자리 특화로 바로 계산할수 있는 내장 함수
internal enum Intrinsic : byte { None, Add, Sub, Mul, Div, Mod, Equal, Less, Greater, And, Or, Not }

//함수 값을 문자열로 바꾼 결과 (1.10.0부터): 'func 이름', 구조체는 'struct 이름', 이름을 모른다면 'func'
internal static class FunctionText
{
    public static string Of(string? name) => name is null ? "func" : "func " + name;
    public static string OfStruct(string name) => "struct " + name;
}
