namespace Nuun.Core.Suite;

/// <summary>
/// The folders of the suite nüün reads or shares on Windows (`%LOCALAPPDATA%\nu9ve\…`), and the rule that keeps a QA run
/// away from the person's: with <c>NUUN_QA_ROOT</c> a folder is the one its own variable says, or hangs from the QA
/// root, or there is none. A relative variable turns its folder off, as every contract says.
/// </summary>
/// <param name="Engines">The registry where the agent announces itself (nu9ve-registry-v1 §1). Null: no agent answers.</param>
/// <param name="Agent">Only a test agent's folder (`NU9VE_AGENT_DIR`); null means the person's, which nüün never names.</param>
/// <param name="Controllers">The apps' controller maps (nu9ve-surface-v1 §6).</param>
/// <param name="Recording">The recording signal (nu9ve-recording-v1 §1).</param>
/// <param name="Installed">What each installed app says of itself (nu9ve-registry-v1 §10).</param>
public sealed record SuiteFolders(string? Engines, string? Agent, string? Controllers, string? Recording, string? Installed)
{
    public static readonly SuiteFolders None = new(null, null, null, null, null);

    /// <summary>
    /// Where the agent of this run leaves its `runtime\surface` (nu9ve-surface-v1 §2.1): the test agent's folder, or the
    /// person's outside QA. nüün only reads that file and connects to the pipe it names.
    /// </summary>
    public string? AgentHome { get; init; }

    /// <param name="variable">Reads an environment variable; null when it is not set.</param>
    /// <param name="qaRoot">The QA root of this run, or null outside QA.</param>
    public static SuiteFolders From(Func<string, string?> variable, string? qaRoot)
    {
        var agentSet = variable("NU9VE_AGENT_DIR") is not null;
        var agent = Absolute(variable("NU9VE_AGENT_DIR"));
        var person = Absolute(variable("LOCALAPPDATA")) is { } local ? Path.Combine(local, "nu9ve") : null;

        // A folder with its own variable obeys it, even to say there is none.
        string? Own(string name, Func<string?> otherwise) => variable(name) is { } value ? Absolute(value) : otherwise();
        // The maps and the signal are beside the agent's folder, so a test agent and nüün read the same ones.
        string? Beside(string folder) =>
            agentSet ? (agent is not null && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(agent)) is { } parent ? Path.Combine(parent, folder) : null)
            : qaRoot is not null ? InQa(folder)
            : person is not null ? Path.Combine(person, folder) : null;
        string? InQa(string folder) => Absolute(qaRoot) is { } root ? Path.Combine(root, folder) : null;

        return new SuiteFolders(
            Own("NU9VE_ENGINES_DIR", () => qaRoot is not null || agentSet || person is null ? null : Path.Combine(person, "engines")),
            agent,
            Own("NU9VE_CONTROLLERS_DIR", () => Beside("controllers")),
            Own("NU9VE_RECORDING_DIR", () => Beside("recording")),
            Own("NU9VE_INSTALLED_DIR", () => agentSet ? null : qaRoot is not null ? InQa("installed") : person is null ? null : Path.Combine(person, "installed")))
        {
            AgentHome = agentSet ? agent : qaRoot is not null || person is null ? null : Path.Combine(person, "agent"),
        };
    }

    /// <summary>An app's or a profile's name in a file or a folder of the suite (`stalker`, `soundbender`).</summary>
    public static bool IsName(string name) =>
        name.Length is > 0 and <= 32 && char.IsAsciiLetterLower(name[0])
        && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    static string? Absolute(string? path) => path is { Length: > 0 } && Path.IsPathFullyQualified(path) ? path : null;
}
