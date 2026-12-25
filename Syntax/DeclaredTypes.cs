namespace Jyuno.Syntax;

/// <summary>
/// 파일이 선언한 타입의 이름. 문법이 이름에 따라 갈리므로 (<c>Tok Dup { ... }</c>는 Tok이 타입이면 함수 선언, 아니면 람다를 넘기는 호출) 구문 분석보다 먼저 토큰만 보고 모읍니다.
/// </summary>
sealed class DeclaredTypes
{
    /// <summary>네임스페이스 밖에 선언한 이름</summary>
    public readonly HashSet<string> Top = new();
    /// <summary>import한 파일(과 REPL의 이전 조각)이 네임스페이스 밖에 선언한 이름</summary>
    public readonly HashSet<string> Imported = new();
    /// <summary>네임스페이스 안에 선언한 짧은 이름 → 그 네임스페이스들 (<c>namespace Geo { class Point }</c>면 Point → Geo)</summary>
    public readonly Dictionary<string , List<string>> Spaced = new();
    /// <summary>점으로 이은 이름 (<c>Geo.Point</c>)</summary>
    public readonly HashSet<string> Dotted = new();
    /// <summary>파일 맨 위의 <c>using</c>이 연 네임스페이스</summary>
    public readonly HashSet<string> Usings = new();
    /// <summary>문자열 상수로 적은 import의 경로</summary>
    public readonly List<string> Imports = new();

    // 네임스페이스 블록을 중괄호 깊이로 따라감
    public static DeclaredTypes Collect(IReadOnlyList<Token> tokens)
    {
        var found = new DeclaredTypes();
        var path = new List<string>();
        var open = new List<(int depth, int parts)>();
        int depth = 0;
        for (int i = 0 ; i < tokens.Count ; i++)
        {
            var t = tokens[i];
            if (t.Kind == TokenKind.LBrace)
                depth++;
            else if (t.Kind == TokenKind.RBrace)
            {
                depth--;
                while (open.Count > 0 && open[^1].depth > depth)
                {
                    path.RemoveRange(path.Count - open[^1].parts , open[^1].parts);
                    open.RemoveAt(open.Count - 1);
                }
            }
            else if (t.Kind != TokenKind.Keyword)
                continue;
            else if (t.Text == "namespace")
            {
                var parts = new List<string>();
                int j = i + 1;
                while (j < tokens.Count && tokens[j].Kind == TokenKind.Identifier)
                {
                    parts.Add(tokens[j++].Text);
                    if (j < tokens.Count && tokens[j].Kind == TokenKind.Dot)
                        j++;
                    else
                        break;
                }
                if (parts.Count > 0 && j < tokens.Count && tokens[j].Kind == TokenKind.LBrace)
                {
                    open.Add((depth + 1, parts.Count));
                    path.AddRange(parts);
                }
            }
            else if (t.Text == "using" && depth == 0)
            {
                var parts = new List<string>();
                for (int j = i + 1 ; j < tokens.Count && tokens[j].Kind == TokenKind.Identifier ; j += 2)
                {
                    parts.Add(tokens[j].Text);
                    if (j + 1 >= tokens.Count || tokens[j + 1].Kind != TokenKind.Dot)
                        break;
                }
                if (parts.Count > 0)
                    found.Usings.Add(string.Join("." , parts));
            }
            else if (t.Text == "import" && i + 2 < tokens.Count && tokens[i + 1].Kind == TokenKind.String
                && tokens[i + 2].Kind is TokenKind.NewLine or TokenKind.End or TokenKind.RBrace)
                found.Imports.Add(tokens[i + 1].Text);
            else if (t.Text is "class" or "struct" or "interface" or "enum"
                && i + 1 < tokens.Count && tokens[i + 1].Kind == TokenKind.Identifier)
            {
                string name = tokens[i + 1].Text;
                if (path.Count == 0)
                    found.Top.Add(name);
                else
                    found.addSpaced(name , string.Join("." , path));
                for (int k = 0 ; k < path.Count ; k++)
                    found.Dotted.Add(string.Join("." , path.Skip(k)) + "." + name);
            }
        }
        return found;
    }

    void addSpaced(string name , string space)
    {
        if (!Spaced.TryGetValue(name , out var spaces))
            Spaced[name] = spaces = new List<string>();
        if (!spaces.Contains(space))
            spaces.Add(space);
    }

    /// <summary>다른 파일의 타입을 더함: 최상위 이름은 그 파일이 선언한 것만, 네임스페이스는 프로그램 전체에 하나라서 그 파일이 import한 것까지</summary>
    public void Import(DeclaredTypes other)
    {
        Imported.UnionWith(other.Top);
        foreach (var (name , spaces) in other.Spaced)
            foreach (var space in spaces)
                addSpaced(name , space);
        Dotted.UnionWith(other.Dotted);
    }
}
