using Jyuno;
using Jyuno.Library;

namespace Jyuno.AotSmoke;

/// <summary>
/// 생성기(Generator)와 스모크 앱이 함께 쓰는 런타임 설정.
/// AOT로 만든 코드는 만들 때와 같은 라이브러리와 호스트 함수로 실행해야 합니다.
/// </summary>
public static class SmokeHost
{
    public static long Score;

    public static Runtime NewRuntime(TextWriter output)
    {
        var rt = new Runtime().AddLibrary(JyunoLibrary.Default);
        rt.Import = ImportPolicy.AllowAll;
        rt.Out = output;
        rt.In = new StringReader("");
        rt.AddType(typeof(ShopApi));
        rt.AddFunction("Game.Twice" , (long x) => x * 2);
        rt.AddProperty("Game.Score" , () => Score , v => Score = v);
        return rt;
    }
}

/// <summary>값 타입 상수, readonly 필드, 바꿀수 있는 정적 필드와 프로퍼티가 있는 호스트 클래스 (2.0.0-preview.5까지 AOT 실행 파일이 시작할 때 죽던 경우)</summary>
[JyunoNamespace("Shop")]
public static class ShopApi
{
    public const double Rate = 1.5;
    public static readonly long Limit = 9;
    public static readonly char Mark = 'x';
    public static long Sold;
    public static string Owner { get; set; } = "jyuno";
}
