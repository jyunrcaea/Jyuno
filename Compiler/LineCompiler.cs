using Jyuno.Compiler;
using Jyuno.Language;

namespace Jyuno;

//줄을 실행할 때마다 토큰을 다시 해석하지 않도록, 처음 실행할 때 한번만 클로저 트리로 컴파일함
//컴파일한 트리는 토큰을 앞에서부터 해석하던 이전 방식(execute/token2value)과 실행 순서, 오류, 부수 효과가 모두 같아야 함
public partial class Interpreter
{
    //컴파일된 식: 값을 계산하는 함수와, 미리 계산할수 있는 값(상수)인지에 대한 정보
    sealed class Expr
    {
        public Expr(Func<object?> eval)
        {
            Eval = eval;
        }
        public readonly Func<object?> Eval;
        //미리 계산된 값 (Guards의 이름이 모두 그대로일 때만 유효함)
        public bool IsConstant { get; private init; }
        public object? Value { get; private init; }
        //미리 계산할때 사용한 내장 함수들 (스크립트에서 같은 이름을 다시 정의하면 미리 계산한 값은 쓰지 않음)
        public (NameSite Site, object Holder)[] Guards { get; private init; } = Array.Empty<(NameSite, object)>();
        //괄호 안에서 EarlyEnd를 돌려줄수 있는지
        public bool MayEndEarly { get; init; }
        //[실험] 탈출 분석: 변수를 읽기만 하는 곳에서 쓸 값 (구조체 값을 복사하지 않음, 받은 쪽이 값을 담거나 바꾸지 않을 때만 사용)
        public Func<object?>? Borrow { get; init; }
        //Borrow로 읽을 때 프로그램이 제공한 변수의 get(C# 코드)이 실행되는지 (null이라면 실행되지 않음)
        //그렇다면 그 코드가 앞에서 빌린 구조체 값을 바꿀수 있으므로, 앞의 값은 빌리지 않고 복사해야 함
        public Func<bool>? Hosted { get; init; }
        //문법 오류가 있는 식이라면 그 메시지 (실행하면 오류, 연산자 식 등을 만들때 더 이어붙이지 않음)
        public string? SyntaxError { get; init; }

        public static Expr Constant(object? value) => new(() => value) { IsConstant = true , Value = value };
        public static Expr Folded(Func<object?> eval , object? value , (NameSite, object)[] guards , bool may_end_early) => new(eval) { IsConstant = true , Value = value , Guards = guards , MayEndEarly = may_end_early };
    }

    //괄호 안의 식이 ')' 전에 끝났음 (인자가 뒤에 있는데 배열/리스트가 아닌 변수를 읽은 경우)
    //대입 연산은 끝까지 실행한 다음, 괄호를 처리하는 쪽에서 오류를 냄
    sealed class EarlyEnd
    {
        public EarlyEnd(object? value)
        {
            Value = value;
        }
        public readonly object? Value;
    }

    //컴파일된 줄
    internal sealed class CompiledLine
    {
        public CompiledLine(Interpreter owner , Token[] tokens)
        {
            Owner = owner;
            Tokens = tokens;
        }
        //이 줄을 컴파일한 인터프리터 (클로저가 인터프리터의 상태를 사용하므로 다른 인터프리터에서는 다시 컴파일함)
        public readonly Interpreter Owner;
        public readonly Token[] Tokens;
        //토큰화 오류
        public string? Error;
        //줄 맨 앞의 키워드
        public KeywordType? Keyword;
        //키워드가 없는 줄
        public Func<object?> Expression = () => null;
        //키워드 다음의 인자들 (return/goto/if/while/repeat/ttl는 1번째 토큰부터, for는 2번째 토큰부터)
        public Func<object?[]> Arguments = () => Array.Empty<object?>();
        //local (이름) = (값) 의 값
        public Func<object?>? LocalValue;
        //if/while의 조건
        public Func<bool> Condition = () => false;
    }

    CompiledLine compiled_line(int line)
    {
        CommandLine command = scripts[line];
        //다른 스레드의 인터프리터가 같은 줄을 컴파일할수 있으므로 한번만 읽음
        if (command.compiled is CompiledLine compiled && compiled.Owner == this)
            return compiled;
        compiled = compile_line(command.tokens);
        command.compiled = compiled;
        return compiled;
    }

    CompiledLine compile_line(Token[] tokens)
    {
        CompiledLine line = new(this , tokens);
        if (tokens.Length is 0)
            return line;
        if (tokens[^1].type is TokenType.Error)
        {
            line.Error = (string)tokens[^1].value;
            return line;
        }
        if (tokens[0].type is TokenType.Keyword)
        {
            KeywordType keyword = (KeywordType)tokens[0].value;
            line.Keyword = keyword;
            switch (keyword)
            {
                case KeywordType.If:
                case KeywordType.While:
                {
                    Expr[] arguments = compile_keyword_arguments(tokens , 1);
                    Func<object?[]> evaluate = make_arguments(arguments);
                    line.Arguments = evaluate;
                    //조건이 하나라면 인자 배열을 만들지 않고 바로 참/거짓을 판단
                    if (arguments.Length is 1)
                    {
                        Func<object?> condition = arguments[0].Eval;
                        line.Condition = () => Parser.IsTrue(condition());
                    }
                    else
                        line.Condition = () => is_true(evaluate());
                    break;
                }
                case KeywordType.Return:
                case KeywordType.Throw:
                case KeywordType.Goto:
                case KeywordType.Repeat:
                case KeywordType.Ttl:
                    line.Arguments = make_arguments(compile_keyword_arguments(tokens , 1));
                    break;
                case KeywordType.For:
                    line.Arguments = make_arguments(compile_keyword_arguments(tokens , 2));
                    break;
                case KeywordType.Local:
                    if (tokens.Length > 3 && is_prefix(tokens , 2 , '='))
                        line.LocalValue = compile_rest(tokens , 3).Eval;
                    break;
            }
            return line;
        }
        line.Expression = compile_rest(tokens , 0).Eval;
        return line;
    }

    //start부터 줄 끝까지 식 하나
    //식이 끝난 뒤에 남은 토큰이 있다면 오류 (1.6.2부터, 이전에는 조용히 무시해서 x = 5 -3이 5가 되었음)
    Expr compile_rest(Token[] tokens , int start)
    {
        Expr expression = compile_expression(tokens , start , false , out int end);
        if (expression.SyntaxError is null && end < tokens.Length)
            expression = syntax_error(TrailingMessage(tokens[end]));
        return expression;
    }

    //식이 끝난 뒤에 남은 토큰의 오류 메시지 (Analysis의 ParseLine과 같음)
    internal static string TrailingMessage(Token token)
    {
        string text = token.value switch {
            string s when token.type is TokenType.Constant => $"\"{s}\"",
            null => "null",
            _ => Values.Show(token.value)
        };
        return $"식이 끝난 뒤에 남은 값이 있습니다: '{text}' (연산자는 앞뒤를 띄어 쓰고, 함수 호출은 괄호로 묶어주세요)";
    }

    static bool is_prefix(Token[] tokens , int index , char prefix) => index < tokens.Length && tokens[index].type is TokenType.Prefix && tokens[index].value is char c && c == prefix;

    static JyunoException parenthesis_error() => new("괄호 '(' 다음에는 ')'로 끝나야만 합니다.");

    //start 위치부터 하나의 식(대입, 함수 호출, 변수 읽기, 연산자 식 등)을 컴파일
    //end: 식 다음 토큰의 위치
    //closed: 식 바로 다음에 ')'가 와야 하는지 (괄호 안의 식)
    Expr compile_expression(Token[] tokens , int start , bool closed , out int end)
    {
        if (!enter_expression())
            return too_deep(tokens , out end);
        try
        {
            return compile_expression_core(tokens , start , closed , out end);
        }
        finally
        {
            expression_depth--;
        }
    }
    Expr compile_expression_core(Token[] tokens , int start , bool closed , out int end)
    {
        end = tokens.Length; //기본값
        if (start >= tokens.Length)
            return Expr.Constant(null);
        Token token = tokens[start];
        //(상수) = (이름): 상수 만들기
        if (token.type is TokenType.Constant && is_prefix(tokens , start + 1 , '=') && tokens.Length > start + 2 && tokens[start + 2].type is TokenType.Name)
        {
            object constant = token.value;
            string constant_name = (string)tokens[start + 2].value;
            return new Expr(() => {
                substitute_variable(constant_name , new JyunoConstantVariable(constant));
                return null;
            });
        }
        if (token.type is TokenType.Name)
        {
            string name = (string)token.value;
            //대입 연산인가?
            if (is_prefix(tokens , start + 1 , '='))
            {
                //뒤에 인자가 더 없거나 ')' 이라면 삭제 연산
                if (start + 2 >= tokens.Length || is_prefix(tokens , start + 2 , ')'))
                {
                    end = start + 2;
                    return new Expr(() => {
                        if (EnableRemoveVariable)
                            return remove_variable(name);
                        throw new JyunoException("런타임에서 변수/함수 삭제 연산을 허용하지 않습니다.");
                    });
                }
                Expr rhs = compile_expression(tokens , start + 2 , closed , out end);
                return make_assign(name , rhs);
            }
            //복합 대입 연산인가? (x += 1)
            if (start + 1 < tokens.Length && tokens[start + 1].type is TokenType.Operator && Grammar.CompoundAssignment((string)tokens[start + 1].value) is string symbol)
                return compile_compound(tokens , start , symbol , closed , out end);
            //레이블 연산인가?
            if (is_prefix(tokens , start + 1 , ':'))
            {
                return new Expr(() => {
                    //runtime.load로 불러온 파일에서는 그 파일 안의 줄 번호 (goto와 같음, 1.8.0부터)
                    substitute_variable(name , new JyunoVariable(CurrentExecuteLine - line_base(CurrentExecuteLine)));
                    return null;
                });
            }
        }
        //함수 호출, 상수, 괄호, 연산자 식
        return compile_operators(tokens , start , closed , false , out end);
    }

    //(이름) = (값)
    Expr make_assign(string name , Expr rhs)
    {
        Func<object?> value = rhs.Eval;
        NameSite target = new(name);
        return new Expr(() => {
            //대입 연산이 금지되었는가?
            if (BlockSubstitute)
                throw new JyunoException("런타임에서 변수 대입 연산을 허용하지 않습니다.");
            object? ret = value();
            //값이 ')' 전에 끝났다면 대입한 다음 괄호를 처리하는 쪽에 알림
            EarlyEnd? early = null;
            if (ret is EarlyEnd e)
            {
                early = e;
                ret = e.Value;
            }
            //변수가 존재하는가? (지금 영역부터 바깥 영역, 프로그램이 제공하는 변수 순서)
            //없다면 지금 영역에 새로 만듦
            if (resolve(target , out object? holder))
            {
                if (holder is VariableInterface vi)
                    assign(vi , name , ret);
                else
                    throw new JyunoException($"'{name}'은/는 변수가 아닙니다.");
            }
            else
            {
                declare_variable(name , ret);
            }
            return early is null ? null : new EarlyEnd(null);
        }) { MayEndEarly = rhs.MayEndEarly , SyntaxError = rhs.SyntaxError };
    }

    //괄호 안의 식: ')' 전에 끝났다면 오류
    static Expr close(Expr inner)
    {
        if (!inner.MayEndEarly)
            return inner;
        Func<object?> eval = inner.Eval;
        Func<object?> checked_eval = () => {
            object? value = eval();
            if (value is EarlyEnd)
                throw parenthesis_error();
            return value;
        };
        return inner.IsConstant ? Expr.Folded(checked_eval , inner.Value , inner.Guards , false) : new Expr(checked_eval);
    }

    //괄호가 닫히지 않은 식: 식을 먼저 실행한 다음 오류
    static Expr throw_after(Expr inner)
    {
        Func<object?> eval = inner.Eval;
        return new Expr(() => {
            eval();
            throw parenthesis_error();
        });
    }

    //(이름) (인자들): 함수 호출, 변수 읽기, 또는 배열/리스트의 인덱스 읽기/쓰기
    //argument: 키워드의 인자 자리 (인자 없이 쓴 이름이 없다면 값을 읽을 때와 같은 오류)
    Expr compile_call(Token[] tokens , int start , bool closed , bool argument , out int end)
    {
        string name = (string)tokens[start].value;
        NameSite site = new(name);
        //뒤에 인자가 있는가? (변수라면 배열/리스트일때만 인자를 사용, 연산자와 ':'(조건 연산자) 앞에서 인자가 끝남)
        bool has_arguments = start + 1 < tokens.Length && !is_prefix(tokens , start + 1 , ')') && !is_prefix(tokens , start + 1 , ':') && tokens[start + 1].type is not TokenType.Operator;
        string missing = argument && !has_arguments ? $"'{name}'은/는 알수없는 변수/함수 입니다." : $"'{name}'은/는 존재하지 않는 함수/변수/명령어 입니다.";
        //[실험] 인라이닝: 파라미터 이름은 영역 대신 인자를 바로 읽음 (파라미터를 함수처럼 부르거나 인덱스로 쓰면 인라인하지 않음)
        if (inline_slot(name) is int slot)
        {
            if (has_arguments)
                inline_rejected = true;
            //함수 영역이 만들어진 뒤(materialize_inline)에는 원래대로 이름을 찾아서 실행
            Dictionary<string , int>? parameters = inline_params;
            inline_params = null;
            Expr normal = compile_call(tokens , start , closed , argument , out end);
            inline_params = parameters;
            //인자 없이 쓴 파라미터가 함수 값이라면 호출 (1.10.0부터)
            return slot_call(slot , normal);
        }
        Expr[] arguments = compile_arguments(tokens , start + 1 , out end);
        Func<object?[]> evaluate_arguments = make_arguments(arguments);
        //이름이 가리키는 것(holder)을 원래대로 실행
        object? invoke(object? holder)
        {
            //함수 or 변수
            if (holder is FunctionInterface fi)
                return invoke_function(fi , evaluate_arguments());
            if (holder is VariableInterface vi)
            {
                object? value = vi.Get();
                //함수 값을 담은 변수는 함수처럼 호출 (인자가 없어도 호출, 1.10.0부터)
                if (value is FunctionInterface function)
                    return invoke_function(function , evaluate_arguments());
                if (has_arguments)
                {
                    //배열/리스트 뒤에 인자가 있다면 인덱스 읽기 (l 0) 또는 쓰기 (l 0 값)
                    if (value is System.Collections.IList list)
                    {
                        object?[] index = evaluate_arguments();
                        switch (index.Length)
                        {
                            case 0:
                                return list;
                            case 1:
                                return Collections.Get(list , index[0]);
                            case 2:
                                //대입 연산이 금지되었는가?
                                if (BlockSubstitute)
                                    throw new JyunoException("런타임에서 변수 대입 연산을 허용하지 않습니다.");
                                //배열/리스트에 담긴 값은 다른 곳에서도 볼수 있음
                                escape(index[1]);
                                Collections.Set(list , index[0] , index[1]);
                                return null;
                            default:
                                throw new JyunoException("배열/리스트는 '(이름) (인덱스)' 또는 '(이름) (인덱스) (값)' 형식으로만 쓸수 있습니다.");
                        }
                    }
                    //변수는 인자를 사용하지 않으므로, 괄호 안이라면 변수 바로 다음에 ')'가 와야 함
                    if (closed)
                        return new EarlyEnd(read(value));
                }
                return read(value);
            }
            throw new JyunoException($"'{name}'는 함수 또는 변수가 아닙니다.");
        }
        //[실험] 인라이닝: 구조체 파라미터의 멤버 이름(p.x 등)은 인자인 구조체 값에서 바로 찾음
        if (inline_member(name) is (int member_slot, string member))
        {
            return new Expr(() => {
                object?[] args = inline_args;
                if (inline_frame is not null && member_slot < args.Length && args[member_slot] is StructInstance instance && find_in(instance , member , out object? found))
                    return invoke(found);
                if (!resolve(site , out object? holder))
                    throw new JyunoException(missing);
                return invoke(holder);
            }) { MayEndEarly = closed && has_arguments };
        }
        //내장 함수 호출 자리라면 특화 (Compiler/IntrinsicCall.cs)
        Func<object?> call = specialize_call(site , arguments , invoke) ?? (() => {
            if (!resolve(site , out object? holder))
                throw new JyunoException(missing);
            return invoke(holder);
        });
        bool may_end_early = closed && has_arguments;
        return try_fold(site , arguments , call , may_end_early) ?? new Expr(call) { MayEndEarly = may_end_early };
    }

    //상수 계산: 내장 함수(add, mul 등)의 인자가 모두 상수라면 컴파일할때 미리 계산함
    //스크립트에서 같은 이름을 다시 정의/삭제할수 있으므로, 실행할때 이름이 여전히 그 내장 함수를 가리킬 때만 미리 계산한 값을 사용
    Expr? try_fold(NameSite site , Expr[] arguments , Func<object?> call , bool may_end_early)
    {
        foreach (Expr argument in arguments)
        {
            if (!argument.IsConstant)
                return null;
        }
        if (!search_global(site.Name , out object? holder) || holder is not NativeFunction { Foldable: Func<object?[] , bool> foldable } function)
            return null;
        object?[] values = new object?[arguments.Length];
        for (int i = 0 ; i < values.Length ; i++)
            values[i] = arguments[i].Value;
        object? result;
        try
        {
            if (!foldable(values))
                return null;
            result = function.Execute(values);
        }
        catch (Exception)
        {
            //오류는 실행할때 그대로 발생하도록 미리 계산하지 않음
            return null;
        }
        //바꿀수 없는 값만 공유할수 있음 (배열/리스트 등은 실행할때마다 새로 만들어야 함)
        if (result is not (null or long or double or bool or string))
            return null;
        List<(NameSite, object)> guard_list = new() { (site , holder) };
        foreach (Expr argument in arguments)
            guard_list.AddRange(argument.Guards);
        var guards = guard_list.ToArray();
        return Expr.Folded(() => {
            foreach (var (guard , expected) in guards)
            {
                if (!resolve(guard , out object? now) || !ReferenceEquals(now , expected))
                    return call();
            }
            return result;
        } , result , guards , may_end_early);
    }

    //이름이 가리키는 것이 프로그램이 제공한 변수인지 (읽을 때 C# 코드가 실행됨, null/true/math.pi 같은 상수는 제외)
    static bool is_hosted(object? holder) => holder is VariableInterface and not JyunoVariable and not NativeConstantVariable;

    //이름이 가리키는 것의 값 (함수 호출의 인자 자리, 또는 @이름): 변수라면 그 값(구조체 값은 복사본), 함수라면 호출하지 않은 함수 값 (1.10.0부터, 이전에는 오류)
    //F#처럼 함수 이름은 식 맨 앞에 올 때만 호출되고, 그 외의 자리에서는 값이므로 'apply double 3'은 double을 값으로 넘김
    Expr compile_value(string name)
    {
        NameSite site = new(name);
        //함수는 복사하지 않고 그대로 (같은 함수를 가리키는 값)
        object? value_of(object? holder , bool borrow) => holder switch {
            VariableInterface vi => borrow && EscapeAnalysis ? vi.Get() : read(vi.Get()),
            FunctionInterface function => capture(function),
            _ => throw new JyunoException($"'{name}'에서 값을 가져올수 없습니다.")
        };
        //[실험] 인라이닝: 구조체 파라미터의 멤버 이름(p.x 등)은 인자인 구조체 값에서 바로 찾음
        if (inline_member(name) is (int member_slot, string member))
        {
            Func<object?> member_read(bool borrow) => () => {
                object?[] args = inline_args;
                if (!(inline_frame is not null && member_slot < args.Length && args[member_slot] is StructInstance instance && find_in(instance , member , out object? holder)) && !resolve(site , out holder))
                    throw new JyunoException($"'{name}'은/는 알수없는 변수/함수 입니다.");
                return value_of(holder , borrow);
            };
            return new Expr(member_read(false)) {
                Borrow = member_read(true) ,
                Hosted = () => {
                    object?[] args = inline_args;
                    if (inline_frame is not null && member_slot < args.Length && args[member_slot] is StructInstance instance && find_in(instance , member , out _))
                        return false;
                    return resolve(site , out object? holder) && is_hosted(holder);
                }
            };
        }
        Func<object?> variable_read(bool borrow) => () => {
            if (!resolve(site , out object? holder))
                throw new JyunoException($"'{name}'은/는 알수없는 변수/함수 입니다.");
            return value_of(holder , borrow);
        };
        Expr variable = new(variable_read(false)) {
            Borrow = variable_read(true) ,
            Hosted = () => resolve(site , out object? holder) && is_hosted(holder)
        };
        //[실험] 인라이닝: 파라미터 이름은 영역 대신 인자를 바로 읽음
        return inline_slot(name) is int slot ? slot_read(slot , variable) : variable;
    }

    //'@' 바로 다음이 이름인지 (@이름: 식 맨 앞에서도 호출하지 않고 값을 읽음, 1.10.0부터)
    static bool is_reference(Token[] tokens , int index) => is_prefix(tokens , index , '@') && index + 1 < tokens.Length && tokens[index + 1].type is TokenType.Name;

    //start 위치부터 ')' 또는 줄 끝까지의 인자들을 컴파일
    //end: 인자를 끝낸 ')'의 위치 (없다면 줄의 길이)
    Expr[] compile_arguments(Token[] tokens , int start , out int end)
    {
        List<Expr> arguments = new();
        for (int i = start ; i < tokens.Length ; i++)
        {
            Token token = tokens[i];
            switch (token.type)
            {
                //상수
                case TokenType.Constant:
                    arguments.Add(Expr.Constant(token.value));
                    break;
                //이름: 변수의 값, 함수라면 함수 값 (1.10.0부터, 이전에는 오류)
                case TokenType.Name:
                    arguments.Add(compile_value((string)token.value));
                    break;
                case TokenType.Prefix:
                    if (token.value is '(')
                    {
                        Expr inner = compile_expression(tokens , i + 1 , true , out int inner_end);
                        //괄호는 ')'로 닫혀야 함 (아니라면 실행할때 오류가 나므로 뒤의 인자는 볼 필요가 없음)
                        if (!is_prefix(tokens , inner_end , ')'))
                        {
                            arguments.Add(throw_after(inner));
                            end = tokens.Length;
                            return arguments.ToArray();
                        }
                        arguments.Add(close(inner));
                        i = inner_end;
                        break;
                    }
                    //')'와 ':'(조건 연산자)에서 인자가 끝남
                    if (token.value is ')' or ':')
                    {
                        end = i;
                        return arguments.ToArray();
                    }
                    //그 외의 기호는 무시
                    break;
                //연산자 앞에서 인자가 끝남 (f a + b = (f a) + b)
                case TokenType.Operator:
                    end = i;
                    return arguments.ToArray();
                    //키워드 등은 무시
            }
        }
        //모두 순회했다면
        end = tokens.Length;
        return arguments.ToArray();
    }

    //인자들을 차례대로 계산해서 배열로 만드는 함수 (함수가 인자 배열을 보관할수 있으므로 매번 새 배열)
    static Func<object?[]> make_arguments(Expr[] arguments)
    {
        switch (arguments.Length)
        {
            case 0:
                return () => Array.Empty<object?>();
            case 1:
            {
                Func<object?> a = arguments[0].Eval;
                return () => new[] { a() };
            }
            case 2:
            {
                Func<object?> a = arguments[0].Eval, b = arguments[1].Eval;
                return () => {
                    object? first = a();
                    return new[] { first , b() };
                };
            }
            default:
            {
                Func<object?>[] evals = Array.ConvertAll(arguments , o => o.Eval);
                return () => {
                    object?[] values = new object?[evals.Length];
                    for (int i = 0 ; i < values.Length ; i++)
                        values[i] = evals[i]();
                    return values;
                };
            }
        }
    }
}
