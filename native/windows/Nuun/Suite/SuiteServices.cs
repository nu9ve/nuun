using System.Text.Json;
using System.Text.Json.Nodes;
using Nu9ve.Account;
using Nu9ve.Agent;
using Nu9ve.WinUI;
using Nuun.Core.Library;
using Nuun.Core.Localization;
using Nuun.Core.Suite;

namespace Nuun.Suite;

/// <param name="Installed">The version of the agent of this machine, if there is one.</param>
/// <param name="Bundled">The version nüün carries.</param>
public sealed record AgentVersions(string? Installed, string? Bundled);

/// <summary>
/// The one place where nüün meets the suite's agent (nu9ve-agent-v1): the link, the offer to install it, the account,
/// the lights and the shared folders. Everything here works without an agent, and says so. In QA (`NUUN_QA_ROOT`) the
/// person's agent never answers: only a test agent, by its own variables, or nobody.
/// </summary>
public static class SuiteServices
{
    /// <summary>What the agent says when it knows the account (nu9ve-agent-v1 §7).</summary>
    const string AccountCapability = "cloud_v1";

    static AgentRunner? runner;
    static bool built;

    public static SuiteFolders Folders { get; } = SuiteFolders.From(name => Environment.GetEnvironmentVariable(name), Storage.QaRoot);

    /// <summary>The agent's methods. Null when nobody may answer in this run.</summary>
    public static AgentLink? Link { get; private set; }

    /// <summary>The offer to install, update or start the agent. Null when this nüün carries no `nu9ve.exe`, or in QA without a test agent's folder.</summary>
    public static AgentOffer? Offer { get; private set; }

    public static SuiteAccountStore Account { get; private set; } = new(null);
    public static LightsClient? LightsClient { get; private set; }
    /// <summary>The lights as Inicio shows them.</summary>
    public static HomeLightsStore Lights { get; private set; } = new(null);

    /// <summary>The agent nüün carries, beside the app.</summary>
    public static string Binary { get; } = Path.Combine(AppContext.BaseDirectory, "nu9ve.exe");

    /// <summary>Builds everything once, on the window's thread. It starts, installs and updates nothing.</summary>
    public static void Build()
    {
        if (built) return;
        built = true;
        if (SuiteAccountStore.MayShow(Storage.IsQa) && Folders.Engines is { } engines) Link = new AgentLink(engines);
        Account = new SuiteAccountStore(Link is null ? null : new AccountClient(Link));
        LightsClient = Link is null ? null : new LightsClient(Link);
        Lights = new HomeLightsStore(LightsClient);
        if (!File.Exists(Binary) || (Storage.IsQa && Folders.Agent is null)) return;
        // A test agent's folder goes to the binary as nüün understood it, so both speak of the same one.
        var environment = Folders.Agent is { } agent ? new Dictionary<string, string> { ["NU9VE_AGENT_DIR"] = agent } : null;
        runner = AgentProcess.Runner(Binary, environment);
        Offer = new AgentOffer("nuun", runner,
            new AgentOfferText("nüün", Loc.T("los controladores MIDI, las luces de Inicio y «Trabajar aquí» entre tus máquinas."), Loc.English),
            AgentOfferMemory.InFile(Path.Combine(Storage.Root, "agent-offer.txt")));
    }

    /// <summary>
    /// Once, with the window up (nu9ve-agent-v1 §3.1 and §3.2): an older agent is replaced by the one nüün carries, and
    /// without any the sheet offers it. Installing one always waits for the person's answer.
    /// </summary>
    public static async void Start()
    {
        if (Offer is not null) await Offer.StartAsync();
    }

    public static bool Serves(string capability) => Link?.Serves(capability) == true;

    /// <summary>Somebody can answer for the account: the agent that runs, or the one nüün would install.</summary>
    public static bool AccountPossible => Serves(AccountCapability) || Offer?.CarriesAccount == true;

    /// <summary>Both versions, from `nu9ve agent state`, which changes nothing; null when it gave no answer.</summary>
    public static async Task<AgentVersions?> VersionsAsync()
    {
        if (runner is null) return null;
        try
        {
            var state = JsonNode.Parse((await runner(["agent", "state"])).Stdout);
            return new AgentVersions(Version("installed"), Version("bundled"));

            string? Version(string which) => J.S(state, which, "version") is { Length: > 0 } version ? version : null;
        }
        catch (Exception error) when (error is AgentCommandException or JsonException) { return null; }
    }

    public static void Stop() => Lights.Stop();
}
