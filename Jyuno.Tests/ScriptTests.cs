namespace Jyuno.Tests;

/// <summary>Scripts 폴더의 스크립트를 두 방식으로 실행해서 기대 출력(.out)과 비교</summary>
public class ScriptTests
{
    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (var f in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory , "Scripts") , "*.uno").OrderBy(f => f))
            data.Add(Path.GetFileNameWithoutExtension(f));
        return data;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void MatchesExpectedOutput(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory , "Scripts" , name + ".uno");
        var expected = J.Normalize(File.ReadAllText(Path.ChangeExtension(path , ".out")));
        var output = J.Output(File.ReadAllText(path) , rt => rt.Import = ImportPolicy.AllowAll , file: path);
        Assert.Equal(expected , output);
    }
}
