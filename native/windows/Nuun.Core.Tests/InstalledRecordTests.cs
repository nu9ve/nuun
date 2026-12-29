using System.Text.Json.Nodes;
using Nuun.Core.Engine;
using Xunit;

namespace Nuun.Core.Tests;

/// <summary>nüün's record for the other apps (nu9ve-registry-v1 §10), always in a temporary folder.</summary>
public sealed class InstalledRecordTests : IDisposable
{
    static readonly DateTimeOffset Now = new(2026, 12, 26, 18, 30, 5, TimeSpan.FromHours(-7));
    readonly string root = Path.Combine(Path.GetTempPath(), "nuun-installed-" + Guid.NewGuid().ToString("N")[..8]);

    string Folder => Path.Combine(root, "installed");
    string RecordPath => Path.Combine(Folder, "nuun.json");

    InstalledRecord Record(string version = "0.1.0")
    {
        var bundle = Path.Combine(root, "app");
        Directory.CreateDirectory(Path.Combine(bundle, "engine"));
        File.WriteAllText(Path.Combine(bundle, "engine", "nuun-engine.exe"), "");
        return new(version, bundle, "abcdefgh12345");
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void TheRecordSaysWhatTheOtherAppsRead()
    {
        var record = Record();
        Assert.True(record.Publish(Folder, Now));
        var written = JsonNode.Parse(File.ReadAllText(RecordPath))!.AsObject();
        Assert.Equal("nu9ve-installed/1", written["contract"]!.GetValue<string>());
        Assert.Equal("nuun", written["app"]!.GetValue<string>());
        Assert.Equal("0.1.0", written["app_version"]!.GetValue<string>());
        Assert.Equal(record.Bundle, written["bundle"]!.GetValue<string>());
        Assert.Equal("engine/nuun-engine.exe", written["engine"]!.GetValue<string>());
        Assert.Equal("lines", written["serve"]!.GetValue<string>());
        Assert.False(written["profile_arg"]!.GetValue<bool>());
        Assert.Equal("abcdefgh12345", written["team_id"]!.GetValue<string>());
        Assert.Equal("2026-12-27T01:30:05Z", written["written_at"]!.GetValue<string>());
        Assert.Equal("yellow", written["color"]!.GetValue<string>());
        // A package does not say what opens it: its manifest does.
        Assert.False(written.ContainsKey("open"));
        Assert.Equal(RecordPath, Assert.Single(Directory.GetFiles(Folder)));
    }

    [Fact]
    public void ItIsWrittenAgainOnlyWhenSomethingChanged()
    {
        Assert.True(Record().Publish(Folder, Now));
        var first = File.ReadAllText(RecordPath);
        Assert.False(Record().Publish(Folder, Now.AddDays(1)));
        Assert.Equal(first, File.ReadAllText(RecordPath));
        Assert.True(Record("0.2.0").Publish(Folder, Now.AddDays(1)));
        File.WriteAllText(RecordPath, "{ broken");
        Assert.True(Record("0.2.0").Publish(Folder, Now));
        Assert.False(Record("0.2.0").Publish(Folder, Now));
    }

    [Fact]
    public void WithoutAnEngineNothingIsAnnounced()
    {
        var record = Record() with { Bundle = Path.Combine(root, "other") };
        Assert.Throws<FileNotFoundException>(() => { record.Publish(Folder, Now); });
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public void TheFolderFollowsTheSuitesRule()
    {
        static string? Of(params (string Name, string Value)[] values) =>
            InstalledRecord.DefaultFolder(name => values.Where(v => v.Name == name).Select(v => v.Value).FirstOrDefault());
        Assert.Equal(@"C:\local\nu9ve\installed", Of(("LOCALAPPDATA", @"C:\local")));
        Assert.Equal(@"D:\qa", Of(("NU9VE_INSTALLED_DIR", @"D:\qa"), ("LOCALAPPDATA", @"C:\local"), ("NU9VE_AGENT_DIR", @"D:\a")));
        Assert.Null(Of(("NU9VE_INSTALLED_DIR", "qa"), ("LOCALAPPDATA", @"C:\local")));
        Assert.Null(Of(("NU9VE_AGENT_DIR", @"D:\a"), ("LOCALAPPDATA", @"C:\local")));
        Assert.Null(Of());
    }
}
