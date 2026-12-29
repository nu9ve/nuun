using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Nuun.Core.Engine;

/// <summary>
/// nüün's own record among the installed apps of the suite, `installed\nuun.json` (nu9ve-registry-v1 §10.1). The core
/// writes it in Rust and in Swift; this is the same for a window in C#.
/// </summary>
/// <param name="AppVersion">The one «Acerca de» shows.</param>
/// <param name="Bundle">The package's folder, absolute.</param>
/// <param name="PublisherId">Who signed the package: the end of its family name.</param>
public sealed record InstalledRecord(string AppVersion, string Bundle, string PublisherId)
{
    public const string App = "nuun";
    /// <summary>Inside <see cref="Bundle"/>, with `/` as the contract asks.</summary>
    public const string EnginePath = "engine/nuun-engine.exe";
    const string WrittenAt = "written_at";

    /// <summary>
    /// The folder of the records: `NU9VE_INSTALLED_DIR` when it is absolute, else the person's. Null when there is none
    /// to use: a relative one, or a QA agent's environment (`NU9VE_AGENT_DIR`) that does not say which.
    /// </summary>
    public static string? DefaultFolder(Func<string, string?> variable)
    {
        if (variable("NU9VE_INSTALLED_DIR") is { } own) return Path.IsPathFullyQualified(own) ? own : null;
        if (variable("NU9VE_AGENT_DIR") is not null) return null;
        return variable("LOCALAPPDATA") is { } local && Path.IsPathFullyQualified(local)
            ? Path.Combine(local, "nu9ve", "installed")
            : null;
    }

    public JsonObject ToJson(DateTimeOffset now) => new()
    {
        ["contract"] = "nu9ve-installed/1",
        ["app"] = App,
        ["app_version"] = AppVersion,
        ["bundle"] = Bundle,
        ["engine"] = EnginePath,
        // One JSON per line on stdin and stdout, started with `serve`; the engine takes no `--profile`.
        ["serve"] = "lines",
        ["profile_arg"] = false,
        ["team_id"] = PublisherId,
        [WrittenAt] = now.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        // The same as on Mac (SuitePage.ownColor).
        ["color"] = "yellow",
    };

    /// <summary>Writes the record in <paramref name="folder"/> when something but its date changed; true if it did.</summary>
    public bool Publish(string folder, DateTimeOffset now)
    {
        if (!File.Exists(Path.Combine(Bundle, EnginePath.Replace('/', Path.DirectorySeparatorChar))))
            throw new FileNotFoundException("The package has no engine");
        var record = ToJson(now);
        var path = Path.Combine(folder, App + ".json");
        if (IsSame(path, record)) return false;
        Directory.CreateDirectory(folder);
        // Beside it and then moved: a reader finds the old one or the new one, never a half.
        var draft = Path.Combine(folder, $".{App}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(draft, record.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(draft, path, overwrite: true);
        }
        finally
        {
            File.Delete(draft); // Nothing to delete once it was moved.
        }
        return true;
    }

    static bool IsSame(string path, JsonObject record)
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(path)) is not JsonObject written) return false;
            var wanted = record.DeepClone().AsObject();
            written.Remove(WrittenAt);
            wanted.Remove(WrittenAt);
            return JsonNode.DeepEquals(written, wanted);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {
            return false; // Missing or broken: it is written again.
        }
    }
}
