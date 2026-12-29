using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nu9ve.Engine;
using Nuun.Core.Library;

namespace Nuun.Core.Suite;

/// <summary>
/// Which apps record now, from their state files (nu9ve-recording-v1): `recording\&lt;app&gt;.json` with its `state` and
/// its process alive. Only who, for the controls two apps dispute, and whether to be quiet (`quiet`, §4), for the
/// interface's sounds; the session's clock is not read.
/// </summary>
public static class RecordingSignal
{
    const string Contract = "nu9ve-recording/1";
    const long MaxBytes = 4 * 1024;

    /// <param name="isAlive">Whether that process, with that start, still runs; the system's by default.</param>
    public static IReadOnlyList<string> RecordingApps(string? folder, Func<int, ulong, bool>? isAlive = null) =>
        Live(folder, isAlive, "recording");

    /// <summary>`quiet` (§4): some app records or gets ready to, so a sound does not fall in the first second.</summary>
    public static bool Quiet(string? folder, Func<int, ulong, bool>? isAlive = null) =>
        Live(folder, isAlive, "preparing", "recording").Count > 0;

    static List<string> Live(string? folder, Func<int, ulong, bool>? isAlive, params string[] states)
    {
        if (folder is null) return [];
        string[] files;
        try { files = Directory.GetFiles(folder, "*.json"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return []; }
        var found = new List<string>();
        foreach (var path in files.Order(StringComparer.Ordinal))
        {
            var app = Path.GetFileNameWithoutExtension(path);
            if (!SuiteFolders.IsName(app)) continue;
            try
            {
                if (new FileInfo(path).Length > MaxBytes) continue;
                var record = JsonNode.Parse(File.ReadAllText(path));
                if (J.S(record, "contract") != Contract || J.S(record, "app") != app || !states.Contains(J.S(record, "state"))) continue;
                var pid = J.D(record, "pid");
                var start = J.D(record, "process_start_us");
                if (pid is < 1 or > int.MaxValue || start < 0) continue;
                if ((isAlive ?? IsAlive)((int)pid, (ulong)start)) found.Add(app);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return found;
    }

    /// <summary>The process runs and started then: another one with the same number is not it (nu9ve-registry-v1 §4).</summary>
    public static bool IsAlive(int pid, ulong startUs)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return EngineRegistryRecord.FileTimeToUnixMicroseconds(process.StartTime.ToFileTimeUtc()) == startUs;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException) { return false; }
    }
}
