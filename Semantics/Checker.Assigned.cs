using Jyuno.Execution;
using Jyuno.Syntax;

namespace Jyuno.Semantics;

sealed partial class Checker
{
    /// <summary>
    /// 값이 없을수 있는 변수를 읽는 곳을 찾음 (C#의 definite assignment). 첫 대입으로 만든 변수는 그 대입이 실행되지 않는 경로가 있을수 있고
    /// (<c>if ok { x = 5 }</c> 뒤의 <c>x</c>), 최상위의 변수는 대입보다 앞에서도 이름이 보임 (함수가 쓸수 있으므로).
    /// 함수와 람다 안에서 읽는 전역 변수는 언제 불릴지 모르므로 보지 않음 (대입 전이면 타입의 처음 값).
    /// 값 없는 선언(<c>int x</c>)은 처음 값을 넣는 대입
    /// </summary>
    void checkAssigned(BBlock block , UnitInfo unit , bool topLevel)
    {
        var flow = new AssignedFlow { Checker = this , Unit = unit , TopLevel = topLevel };
        flow.Run(block);
    }

    sealed class AssignedFlow
    {
        public required Checker Checker;
        public required UnitInfo Unit;
        public required bool TopLevel;

        /// <summary>변수마다 비트 하나 (대입을 만난 순서)</summary>
        readonly Dictionary<VariableSymbol , int> index = new();
        readonly HashSet<VariableSymbol> reported = new();
        /// <summary>지금 자리에서 언제나 값이 있는 변수. null이면 올수 없는 자리 (return 다음 등)</summary>
        ulong[]? now = Array.Empty<ulong>();
        /// <summary>둘러싼 반복문들의 break가 나가는 상태. 안에 있는 try의 finally가 대입한 변수는 나중에 더함</summary>
        List<ulong[]>? breaks;
        int lambdas;

        public void Run(BBlock block) => statement(block);

        static bool has(ulong[]? set , int i) => set is null || i >> 6 < set.Length && (set[i >> 6] >> (i & 63) & 1) != 0;

        static ulong[]? intersect(ulong[]? a , ulong[]? b)
        {
            if (a is null || b is null)
                return a ?? b;
            var r = new ulong[Math.Min(a.Length , b.Length)];
            for (int i = 0 ; i < r.Length ; i++)
                r[i] = a[i] & b[i];
            return r;
        }

        static ulong[] union(ulong[] a , ulong[] b)
        {
            if (a.Length < b.Length)
                (a, b) = (b, a);
            var r = (ulong[])a.Clone();
            for (int i = 0 ; i < b.Length ; i++)
                r[i] |= b[i];
            return r;
        }

        void assign(VariableSymbol v)
        {
            if (now is null)
                return;
            if (!index.TryGetValue(v , out int i))
                index[v] = i = index.Count;
            if (has(now , i))
                return;
            // 다른 갈래가 같은 배열을 볼수 있으므로 새로 만듦
            var r = new ulong[Math.Max(now.Length , (i >> 6) + 1)];
            now.CopyTo(r , 0);
            r[i >> 6] |= 1UL << (i & 63);
            now = r;
        }

        /// <summary>값이 있는지 따질 변수: 지역 변수와, 최상위 코드가 (람다 밖에서) 바로 읽는 이 파일의 전역 변수</summary>
        bool tracked(VariableSymbol v) => !v.Const && v.Inline is null
            && (v.Scope == VarScope.Local || v.Scope == VarScope.Global && TopLevel && lambdas == 0 && v.Unit == Unit);

        void read(BVar e)
        {
            var v = e.Symbol;
            if (now is null || !tracked(v) || index.TryGetValue(v , out int i) && has(now , i) || !reported.Add(v))
                return;
            bool before = e.Pos.Line < v.Pos.Line || e.Pos.Line == v.Pos.Line && e.Pos.Column < v.Pos.Column;
            Checker.error(Unit , e.Pos , before
                ? $"'{v.Name}'은(는) {v.Pos.Line}번째 줄에서 값을 넣기 전에는 읽을수 없습니다."
                : $"'{v.Name}'에 값이 없을수 있습니다. ({v.Pos.Line}번째 줄의 대입이 실행되지 않는 경로가 있습니다) 먼저 처음 값을 넣으세요." , JyunoErrorCode.UnassignedVariable);
        }

        void expression(BExpr? e)
        {
            if (e is null)
                return;
            ExecContext.EnsureStack();
            switch (e)
            {
                case BVar v:
                    read(v);
                    break;
                case BLet l:
                    expression(l.Value);
                    assign(l.Symbol);
                    expression(l.Body);
                    break;
                case BLambda l:
                {
                    // 람다가 붙잡는 지역 변수는 람다를 만들 때 값이 있어야 함
                    var (state, outer) = (now, breaks);
                    breaks = null;
                    lambdas++;
                    statement(l.Block);
                    lambdas--;
                    (now, breaks) = (state, outer);
                    break;
                }
                default:
                    BoundTree.Children(e , expression , expression);
                    break;
            }
        }

        static bool? constant(BExpr e) => e is BLiteral { Kind: LiteralKind.Bool , Value: bool b } ? b : null;

        void statement(BStmt? s)
        {
            if (s is null)
                return;
            ExecContext.EnsureStack();
            switch (s)
            {
                case BBlock b:
                    foreach (var x in b.Statements)
                        statement(x);
                    break;
                case BAssign a:
                    if (a.Target is not BVar)
                        expression(a.Target);
                    expression(a.Value);
                    if (a.Target is BVar to)
                        assign(to.Symbol);
                    break;
                case BIf i:
                {
                    expression(i.Condition);
                    var (start, known) = (now, constant(i.Condition));
                    if (known == false)
                        now = null;
                    statement(i.Then);
                    var then = now;
                    now = known == true ? null : start;
                    statement(i.Else);
                    now = intersect(then , now);
                    break;
                }
                case BWhile w:
                {
                    expression(w.Condition);
                    // 조건이 true면 break로만 나감
                    loop(w.Body , constant(w.Condition) == true ? null : now);
                    break;
                }
                case BRepeat r:
                    expression(r.Count);
                    loop(r.Body , now);
                    break;
                case BFor f:
                {
                    expression(f.Source);
                    var start = now;
                    assign(f.Variable);
                    loop(f.Body , start);
                    break;
                }
                case BBreak:
                    if (now is not null)
                        breaks?.Add(now);
                    now = null;
                    break;
                case BContinue:
                    now = null;
                    break;
                case BReturn r:
                    expression(r.Value);
                    now = null;
                    break;
                case BThrow t:
                    expression(t.Value);
                    now = null;
                    break;
                case BTry t:
                {
                    // 오류는 본문의 어디에서나 날수 있음: catch와 finally는 try 앞의 상태에서 시작
                    var start = now;
                    int first = breaks?.Count ?? 0;
                    statement(t.Body);
                    var end = now;
                    if (t.Catch is not null)
                    {
                        now = start;
                        if (t.CatchVariable is not null)
                            assign(t.CatchVariable);
                        statement(t.Catch);
                        end = intersect(end , now);
                    }
                    if (t.Finally is not null)
                    {
                        now = start;
                        statement(t.Finally);
                        // finally는 언제나 끝까지 실행됨
                        if (now is null)
                            end = null;
                        else
                        {
                            if (end is not null)
                                end = union(end , now);
                            for (int i = first ; i < breaks?.Count ; i++)
                                breaks[i] = union(breaks[i] , now);
                        }
                    }
                    now = end;
                    break;
                }
                case BTtl t:
                {
                    // 시간이 다 되면 본문의 중간에서 나옴
                    expression(t.Seconds);
                    var start = now;
                    statement(t.Body);
                    now = start;
                    break;
                }
                default:
                    BoundTree.Children(s , expression , statement);
                    break;
            }
        }

        void loop(BBlock body , ulong[]? end)
        {
            var outer = breaks;
            breaks = new();
            statement(body);
            foreach (var b in breaks)
                end = intersect(end , b);
            (now, breaks) = (end, outer);
        }
    }
}
