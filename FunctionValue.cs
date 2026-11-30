using Jyuno.Language;

namespace Jyuno;

//함수 값 (1.10.0부터)
//
//F#처럼 함수 이름은 식 맨 앞(줄 맨 앞, '=' 뒤, 키워드 뒤, 괄호 안의 맨 앞, 연산자의 피연산자)에 올 때만 호출되고,
//함수 호출의 인자 자리에서는 호출하지 않은 함수 값이 됨 ('apply double 3', 'array.sort words by_length', 'list hello bye')
//  (1.9.x까지는 인자 자리의 함수 이름이 오류였으므로, 이전에 동작하던 스크립트의 결과는 바뀌지 않음)
//식 맨 앞에서는 지금까지처럼 인자가 없어도 호출하므로('l = list', 'x = console.readline'), 값이 필요하다면 '@이름'으로 씀 ('f = @double', 'return @add_n')
//함수 값을 담은 변수도 식 맨 앞에서는 함수처럼 호출됨 ('f 3', 인자가 없어도 'f'는 호출, 'g = @f'는 값을 복사)
//
//함수 값은 함수 객체(FunctionInterface) 그대로이며 복사하지 않음 (같은 함수를 가리키면 ==가 true)
//스크립트의 함수는 만든 영역(바깥 변수)을 붙잡고 있으므로 클로저처럼 동작하고, 구조체 함수를 꺼낸 값('@c.inc')은 그 구조체 값에 묶여 있음
//구조체 값을 복사하면 그 구조체 값에 묶인 함수 값(필드나 필드의 배열/리스트에 담은 것)도 구조체 함수처럼 새 구조체 값에 묶임 (Struct.cs의 copy_struct)
public partial class Interpreter
{
    //전역 목록에 추가하는 함수에 이름을 붙임 (함수 값을 문자열로 바꿀 때 사용, 처음 붙인 이름이 남음)
    internal static void Name(object holder , string name)
    {
        switch (holder)
        {
            case NativeFunction native when native.Name is null:
                native.Name = name;
                break;
            case InterpreterCommand command when command.Name is null:
                command.Name = name;
                break;
        }
    }

    //내장 함수(array.sort의 비교 함수, array.map 등)가 함수 값을 호출
    //스크립트를 실행하는 중이라면 스크립트에서 호출할 때처럼 지금 인터프리터에서 (다른 인터프리터의 함수라면 그 인터프리터에 들어가서),
    //아니라면(C# 프로그램이 내장 함수를 직접 호출) C#에서 호출할 때처럼
    //돌려준 값은 내장 함수가 배열/리스트에 담을수 있으므로 방금 만들어진 값으로 보지 않음 (escape)
    internal static object? CallValue(FunctionInterface function , object?[] args)
    {
        Tick();
        if (active is not Interpreter interpreter)
            return function.Execute(args);
        escape(args);
        object? result = interpreter.invoke_function(function , args);
        escape(result);
        return result;
    }

    //내장 함수가 함수 값을 호출하는 동안 모으는 값(array.map의 결과 등): 지금 줄이 끝날 때까지 메모리 사용량을 잴 때 포함
    internal static void Keep(object value)
    {
        if (active is Interpreter interpreter && interpreter.memory_limited)
            interpreter.roots.Add(value);
    }
}
