using System.Text.Json.Nodes;
using Nuun.Core.Disks;
using Xunit;

namespace Nuun.Core.Tests;

/// <summary>
/// Acumulados → Papelera de reciclaje: only the folders the engine checked leave. The `__pycache__` of a project are one
/// finding with the project's path and several entries, and the project itself never goes.
/// </summary>
public class AccumulationsTests
{
    [Fact]
    public void OnlyTheCheckedFoldersGoAndNeverTheirProject()
    {
        var check = JsonNode.Parse("""
        {"release": [
            {"id": "a", "path": "C:\\code\\py\\a\\__pycache__", "project": "C:\\code\\py"},
            {"id": "b", "path": "C:\\code\\py\\b\\__pycache__", "project": "C:\\code\\py"},
            {"id": "c", "path": "C:\\code\\py", "project": "C:\\code\\py"},
            {"id": "d", "path": "c:/code/web/", "project": "C:\\code\\web"},
            {"id": "e", "path": "", "project": null},
            {"id": "f", "path": "C:\\Users\\qa\\AppData\\Local\\cache", "project": null}],
         "entries": [{"id": "z", "path": "C:\\code\\other\\target", "project": "C:\\code\\other"}]}
        """);
        Assert.Equal([@"C:\code\py\a\__pycache__", @"C:\code\py\b\__pycache__", @"C:\Users\qa\AppData\Local\cache"],
            AccumulationPick.ToRecycle(check));
        Assert.Empty(AccumulationPick.ToRecycle(null));
    }
}
