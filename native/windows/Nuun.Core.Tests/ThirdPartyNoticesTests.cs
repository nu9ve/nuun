using Nuun.Core.Localization;
using Nuun.Core.Shell;
using Xunit;

namespace Nuun.Core.Tests;

public sealed class ThirdPartyNoticesTests : IDisposable
{
    readonly string app = Directory.CreateTempSubdirectory("nuun-notices-app").FullName;
    readonly string temp = Directory.CreateTempSubdirectory("nuun-notices-temp").FullName;

    public void Dispose()
    {
        Directory.Delete(app, recursive: true);
        Directory.Delete(temp, recursive: true);
    }

    string Write(string text)
    {
        var path = Path.Combine(app, ThirdPartyNotices.FileName);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void ABuildWithoutNoticesOffersNone()
    {
        Assert.Null(ThirdPartyNotices.Find(app));
        var path = Write("MIT");
        Assert.Equal(path, ThirdPartyNotices.Find(app));
    }

    [Fact]
    public void OpensACopyThatFollowsTheInstalledVersion()
    {
        var first = ThirdPartyNotices.CopyTo(temp, Write("0.1"));
        Assert.Equal(temp, Path.GetDirectoryName(first));
        Assert.Equal("0.1", File.ReadAllText(first));
        Assert.Equal(first, ThirdPartyNotices.CopyTo(temp, Write("0.2")));
        Assert.Equal("0.2", File.ReadAllText(first));
    }

    [Fact]
    public void ACopyHeldOpenIsOpenedAsItIs()
    {
        var copy = ThirdPartyNotices.CopyTo(temp, Write("0.1"));
        using (new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(copy, ThirdPartyNotices.CopyTo(temp, Write("0.2")));
        Assert.Equal("0.1", File.ReadAllText(copy));
    }

    [Fact]
    public void WithoutNoticesOrACopyItFails() =>
        Assert.ThrowsAny<IOException>(() => ThirdPartyNotices.CopyTo(temp, Path.Combine(app, ThirdPartyNotices.FileName)));

    [Theory]
    [InlineData("Licencias de terceros")]
    [InlineData("No se pudieron abrir las licencias: {0}")]
    public void ItsWordsHaveEnglish(string key)
    {
        var strings = File.ReadAllText(Path.Combine(Root(), "native", "windows", "Nuun.Core", "Localization", "en.shell.strings"));
        Assert.Contains($"\"{key}\" = \"", strings);
    }

    static string Root()
    {
        var folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "AGENTS.md"))) folder = Path.GetDirectoryName(folder)!;
        return folder;
    }
}
