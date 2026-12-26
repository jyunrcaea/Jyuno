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
        return new DirectoriesPolicy(directories.Select(d => ensureSeparator(realPath(Path.GetFullPath(d)))).ToArray());
    }

    /// <summary>경로마다 허용할지 정하는 함수</summary>
    public static ImportPolicy Custom(Func<ImportRequest , bool> allow) => new CustomPolicy(allow ?? throw new ArgumentNullException(nameof(allow)));

    /// <summary>
    /// 파일 내용을 직접 돌려주는 함수 (압축 파일이나 메모리에서 불러오기). null을 돌려주면 거부합니다.
    /// </summary>
    public static ImportPolicy Loader(Func<ImportRequest , string?> load) => new LoaderPolicy(load ?? throw new ArgumentNullException(nameof(load)));

    /// <summary>파일 내용 (거부되면 <see cref="JyunoException"/>)</summary>
    internal abstract string Load(ImportRequest request);

    private protected static string read(ImportRequest request)
    {
        try
        {
            return File.ReadAllText(request.FullPath);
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
            var real = realPath(request.FullPath);
            var cmp = OperatingSystem() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!roots.Any(r => real.StartsWith(r , cmp)))
                throw denied(request , "허용한 디렉토리 밖의 경로");
            return read(request);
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

    /// <summary>심볼릭 링크를 따라간 실제 경로 (.NET 6 이상, 그 아래에서는 정규화만)</summary>
    internal static string realPath(string fullPath , int depth = 0)
    {
#if NET6_0_OR_GREATER
        try
        {
            var root = Path.GetPathRoot(fullPath) ?? "";
            var parts = fullPath.Substring(root.Length).Split(new[] { Path.DirectorySeparatorChar , Path.AltDirectorySeparatorChar } , StringSplitOptions.RemoveEmptyEntries);
            string current = root;
            for (int i = 0 ; i < parts.Length ; i++)
            {
                var next = Path.Combine(current , parts[i]);
                FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
                if (info.Exists && info.LinkTarget is string target && depth < 40)
                {
                    var resolved = Path.GetFullPath(Path.Combine(current , target));
                    var rest = parts.Skip(i + 1);
                    return realPath(Path.Combine(new[] { resolved }.Concat(rest).ToArray()) , depth + 1);
                }
                current = next;
            }
            return current;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return fullPath;
        }
#else
        return fullPath;
#endif
    }
}
