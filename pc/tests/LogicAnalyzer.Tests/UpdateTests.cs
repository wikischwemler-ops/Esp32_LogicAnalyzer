using LogicAnalyzer.Core.Updates;

namespace LogicAnalyzer.Tests;

public class UpdateTests
{
    private const string Latest = """
        {"tag_name":"v0.3.0","html_url":"https://github.com/wikischwemler-ops/Esp32_LogicAnalyzer/releases/tag/v0.3.0",
         "draft":false,"prerelease":false,
         "assets":[
           {"name":"notes.txt","browser_download_url":"https://github.com/x/notes.txt","size":10},
           {"name":"Esp32LogicAnalyzer-Setup-0.3.0.exe","size":47188677,
            "digest":"sha256:3BCB9D27B9FE8BDFAC86161B1D549197BDEE39E507FAC3634A89AC16E519B907",
            "browser_download_url":"https://github.com/wikischwemler-ops/Esp32_LogicAnalyzer/releases/download/v0.3.0/Esp32LogicAnalyzer-Setup-0.3.0.exe"}]}
        """;

    [Fact]
    public void Neueste_Version_wird_gelesen()
    {
        var r = AppUpdate.ParseLatest(Latest)!;
        Assert.Equal(new Version(0, 3, 0), r.Version);
        Assert.Equal("Esp32LogicAnalyzer-Setup-0.3.0.exe", r.SetupName);
        Assert.Equal(47188677, r.SetupSize);
        Assert.Equal("3bcb9d27b9fe8bdfac86161b1d549197bdee39e507fac3634a89ac16e519b907", r.Sha256);
        Assert.StartsWith("https://github.com/", r.SetupUrl);
    }

    [Fact]
    public void Versionen_werden_richtig_verglichen()
    {
        var r = AppUpdate.ParseLatest(Latest)!;
        Assert.True(AppUpdate.IsNewer(r, AppUpdate.ParseVersion("0.2.0+abc123")!));
        Assert.False(AppUpdate.IsNewer(r, AppUpdate.ParseVersion("0.3.0+94c4f04")!));
        Assert.False(AppUpdate.IsNewer(r, AppUpdate.ParseVersion("0.10.0")!));
        Assert.Equal(new Version(0, 3, 0), AppUpdate.ParseVersion("0.3"));
        Assert.Null(AppUpdate.ParseVersion("neu"));
    }

    [Fact]
    public void Ohne_Setup_oder_fremde_Adresse_kein_Update()
    {
        Assert.Null(AppUpdate.ParseLatest("""{"tag_name":"v0.4.0","assets":[]}"""));
        Assert.Null(AppUpdate.ParseLatest("""{"tag_name":"v0.4.0","assets":[{"name":"Esp32LogicAnalyzer-Setup-0.4.0.exe","browser_download_url":"https://example.com/s.exe"}]}"""));
        Assert.Null(AppUpdate.ParseLatest("""{"tag_name":"v0.4.0","prerelease":true,"assets":[{"name":"Esp32LogicAnalyzer-Setup-0.4.0.exe","browser_download_url":"https://github.com/s.exe"}]}"""));
        Assert.Null(AppUpdate.ParseLatest("kein json"));
    }
}
