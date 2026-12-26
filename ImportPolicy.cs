namespace Jyuno;

/// <summary>스크립트의 <c>import</c>가 불러오려는 파일</summary>
public sealed class ImportRequest
{
    internal ImportRequest(string fullPath , string? importer , string written)
    {
        FullPath = fullPath;
        Importer = importer;
        Written = written;
    }
    /// <summary>정규화한 전체 경로</summary>
    public string FullPath { get; }
    /// <summary>import를 쓴 파일 (문자열로 넘긴 코드면 null)</summary>
    public string? Importer { get; }
    /// <summary>스크립트에 쓴 경로 그대로</summary>
    public string Written { get; }
}

/// <summary>
/// <c>import</c>를 어디까지 허용할지 (<see cref="Runtime.Import"/>). 기본값은 <see cref="Disabled"/>입니다.
/// </summary>
public abstract class ImportPolicy
{
    private protected ImportPolicy() { }

    /// <summary>import를 쓰면 오류</summary>
    public static ImportPolicy Disabled { get; } = new DisabledPolicy();
    /// <summary>모든 경로</summary>
    public static ImportPolicy AllowAll { get; } = new AllowAllPolicy();

    /// <summary>등록한 디렉토리들과 그 하위만 (정규화하고 심볼릭 링크를 따라간 경로로 비교)</summary>
    public static ImportPolicy Directories(params string[] directories)
    {
        if (directories is null || directories.Length == 0)
            throw new ArgumentException("디렉토리를 하나 이상 넣어 주세요.");
        // 실제 경로를 알수 없는 디렉토리는 적은 그대로 둠: 그 안의 파일도 실제 경로를 알수 없어서 모두 거부됨
        return new DirectoriesPolicy(directories.Select(d => Path.GetFullPath(d)).Select(d => ensureSeparator(realPath(d) ?? d)).ToArray());
    }

    /// <summary>경로마다 허용할지 정하는 함수</summary>
    public static ImportPolicy Custom(Func<ImportRequest , bool> allow) => new CustomPolicy(allow ?? throw new ArgumentNullException(nameof(allow)));

    /// <summary>
    /// 파일 내용을 직접 돌려주는 함수 (압축 파일이나 메모리에서 불러오기). null을 돌려주면 거부합니다.
    /// </summary>
    public static ImportPolicy Loader(Func<ImportRequest , string?> load) => new LoaderPolicy(load ?? throw new ArgumentNullException(nameof(load)));

    /// <summary>파일 내용 (거부되면 <see cref="JyunoException"/>)</summary>
    internal abstract string Load(ImportRequest request);

    /// <param name="path">읽을 경로 (null이면 <see cref="ImportRequest.FullPath"/>)</param>
    private protected static string read(ImportRequest request , string? path = null)
    {
        try
        {
            return File.ReadAllText(path ?? request.FullPath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new JyunoException(JyunoErrorCode.ImportFailed , $"'{request.Written}'을(를) 읽을수 없습니다.");
        }
    }

    private protected static JyunoException denied(ImportRequest request , string rule) =>
        new(JyunoErrorCode.ImportFailed , $"import가 허용되지 않았습니다: '{request.Written}' ({rule})");

    sealed class DisabledPolicy : ImportPolicy
    {
        internal override string Load(ImportRequest request) => throw denied(request , "이 프로그램은 import를 허용하지 않습니다");
    }

    sealed class AllowAllPolicy : ImportPolicy
    {
        internal override string Load(ImportRequest request) => read(request);
    }

    sealed class DirectoriesPolicy : ImportPolicy
    {
        readonly string[] roots;
        public DirectoriesPolicy(string[] roots) => this.roots = roots;
        internal override string Load(ImportRequest request)
        {
            // 끝까지 따라가지 못한 경로는 어디를 가리키는지 모르므로 거부
            var real = realPath(request.FullPath) ?? throw denied(request , "실제 경로를 알수 없음");
            var cmp = OperatingSystem() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!roots.Any(r => real.StartsWith(r , cmp)))
                throw denied(request , "허용한 디렉토리 밖의 경로");
            // 확인한 경로를 읽음 (다시 링크를 따라가지 않게)
            return read(request , real);
        }
    }

    sealed class CustomPolicy : ImportPolicy
    {
        readonly Func<ImportRequest , bool> allow;
        public CustomPolicy(Func<ImportRequest , bool> allow) => this.allow = allow;
        internal override string Load(ImportRequest request)
        {
            if (!allow(request))
                throw denied(request , "프로그램의 허용 함수가 거부함");
            return read(request);
        }
    }

    sealed class LoaderPolicy : ImportPolicy
    {
        readonly Func<ImportRequest , string?> load;
        public LoaderPolicy(Func<ImportRequest , string?> load) => this.load = load;
        internal override string Load(ImportRequest request) => load(request) ?? throw denied(request , "프로그램의 불러오기 함수가 거부함");
    }

    static bool OperatingSystem() => Path.DirectorySeparatorChar == '\\';

    static string ensureSeparator(string dir) =>
        dir.EndsWith(Path.DirectorySeparatorChar.ToString()) || dir.EndsWith(Path.AltDirectorySeparatorChar.ToString())
            ? dir : dir + Path.DirectorySeparatorChar;

#if NETSTANDARD2_1
    // .NET 6~10은 이 빌드를 쓰므로 실행 중에 찾음 (그 아래에는 없어서 null)
    static readonly Func<FileSystemInfo , string?>? linkTarget =
        typeof(FileSystemInfo).GetProperty("LinkTarget")?.GetGetMethod() is { } get
            ? (Func<FileSystemInfo , string?>)Delegate.CreateDelegate(typeof(Func<FileSystemInfo , string?>) , get) : null;
#else
    static readonly Func<FileSystemInfo , string?>? linkTarget = info => info.LinkTarget;
#endif

    // 따라가는 링크 수의 상한 (Linux와 같음). 링크가 서로를 가리켜도 끝남
    const int MaxLinks = 40;

    /// <summary>경로를 나눈 이름들 (끝에서부터)</summary>
    static IEnumerable<string> partsFromEnd(string path) =>
        Enumerable.Reverse(path.Split(new[] { Path.DirectorySeparatorChar , Path.AltDirectorySeparatorChar } , StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// 심볼릭 링크를 모두 따라간 실제 경로 (.NET 6 이상, 그 아래에서는 정규화한 경로 그대로).
    /// 링크가 너무 많거나 읽다가 오류가 나서 끝까지 따라가지 못하면 null
    /// </summary>
    /// <param name="fullPath">정규화한 전체 경로</param>
    internal static string? realPath(string fullPath)
    {
        if (linkTarget is null)
            return fullPath;
        try
        {
            string current = Path.GetPathRoot(fullPath) ?? "";
            var rest = new Stack<string>(partsFromEnd(fullPath.Substring(current.Length)));
            int links = 0;
            while (rest.Count > 0)
            {
                string name = rest.Pop();
                if (name == ".")
                    continue;
                if (name == "..")
                {
                    // 링크에 적힌 '..': 글자로 지우지 않고 앞의 링크를 따라간 곳의 부모로 (운영체제와 같음)
                    current = Path.GetDirectoryName(current) ?? current;
                    continue;
                }
                var next = Path.Combine(current , name);
                if (linkTarget(Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next)) is not string target)
                {
                    current = next;
                    continue;
                }
                if (++links > MaxLinks)
                    return null;
                string root = Path.GetPathRoot(target) ?? "";
                if (root.Length > 0)
                    current = Path.GetFullPath(root , current);
                foreach (var part in partsFromEnd(target.Substring(root.Length)))
                    rest.Push(part);
            }
            return current;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
