using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nuun.Core.Library;

namespace Nuun.Core.Suite;

public enum SuiteAction { Open, AppAction, Look }

/// <summary>What a control of the suite page does.</summary>
/// <param name="Url">`suite.app.open`: a view of the app, by its own scheme.</param>
/// <param name="Keys">`suite.app.open`: the keys sent once it is in front.</param>
/// <param name="AppAction">`suite.app.action`: the action of the app's catalog.</param>
/// <param name="Look">`suite.lights.look`: the look's id as that app sees it.</param>
/// <param name="Color">One of the nine, or empty.</param>
public sealed record SuiteMapping(string Control, SuiteAction Action, string App, string Url = "", string Keys = "",
    string AppAction = "", string Argument = "", string Look = "", string Color = "")
{
    /// <summary>The parts of the argument this editor does not show, kept as they came.</summary>
    public JsonObject Extra { get; init; } = new();
}

/// <summary>Fills the free controls of a list, in order.</summary>
/// <param name="With">`apps` (the installed ones) or `looks` (the favourite scenes of the apps in <paramref name="From"/>).</param>
/// <param name="Order">Only for `apps`: these first, then the rest alphabetically.</param>
public sealed record SuiteFill(string With, IReadOnlyList<string> From, IReadOnlyList<string> Controls, IReadOnlyList<string> Order);

public enum SuiteCellKind { Open, AppAction, Look, FillApp, FillLook }

/// <summary>What a control shows once the fills are resolved.</summary>
public sealed record SuiteCell(SuiteCellKind Kind, string App, string Detail, string Color);

/// <summary>`controllers\suite.json` is there and is not an object: nüün never writes over it.</summary>
public sealed class InvalidSuiteFileException() : Exception("suite.json is not a JSON object");

/// <summary>
/// The suite page (nu9ve-surface-v1 §12): what the Launchpad shows with every app closed. It lives under `suitePage` in
/// `controllers\suite.json`, the one file of the folder that is nobody's; nüün is the only app that writes it, and it
/// keeps every other key, the entries of other devices and the arguments it does not know.
/// </summary>
public sealed record SuitePage(IReadOnlyList<SuiteMapping> Mappings, IReadOnlyList<SuiteFill> Fills)
{
    public static readonly IReadOnlyList<string> Colors = ["red", "orange", "yellow", "green", "cyan", "blue", "purple", "pink", "white"];

    /// <summary>The apps of the suite in the order of the page: down the left column, Fractos in the corner. devyat keeps the place it had as Stalker.</summary>
    public static readonly IReadOnlyList<string> SuiteOrder = ["curado", "jiu", "kyu", "neuf", "nove", "nuun", "soundbender", "devyat", "fractos"];

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public bool Enabled { get; init; } = true;
    public string Match { get; init; } = "Launchpad Pro";
    public string? Profile { get; init; } = "novation-launchpad-pro";
    /// <summary>The other entries of `suitePage.devices`, untouched.</summary>
    public IReadOnlyList<JsonNode?> OtherDevices { get; init; } = [];

    public static readonly SuitePage Empty = new([], []);

    /// <summary>
    /// The default page: the installed apps down the left column and Fractos at the bottom, devyat opening its Controles;
    /// record and voice note at the top right; the favourite scenes of nüün and devyat at the bottom left.
    /// </summary>
    public static readonly SuitePage Proposal = new(
        [
            new SuiteMapping("left-8", SuiteAction.Open, "devyat", Url: "devyat://controls"),
            new SuiteMapping("pad-1-8", SuiteAction.AppAction, "devyat", AppAction: "recording.toggle", Color: "red"),
            new SuiteMapping("pad-1-7", SuiteAction.AppAction, "devyat", AppAction: "notes.capture", Argument: "toggle", Color: "orange"),
        ],
        [
            new SuiteFill("apps", [], [.. Enumerable.Range(1, 8).Select(row => $"left-{row}"), "bottom-1"], SuiteOrder),
            new SuiteFill("looks", ["nuun", "devyat"], ["pad-8-1", "pad-8-2", "pad-8-3", "pad-7-1", "pad-7-2", "pad-7-3"], []),
        ]);

    public SuiteMapping? Mapping(string control) => Mappings.FirstOrDefault(mapping => mapping.Control == control);

    /// <summary>The page with that control's mapping set, or without one.</summary>
    public SuitePage With(string control, SuiteMapping? mapping)
    {
        var rest = Mappings.Where(other => other.Control != control);
        return this with { Mappings = mapping is null ? [.. rest] : [.. rest, mapping with { Control = control }] };
    }

    /// <summary>The page with the fill at <paramref name="index"/> changed, or without it.</summary>
    public SuitePage WithFill(int index, SuiteFill? fill)
    {
        var fills = Fills.ToList();
        if (fill is null) fills.RemoveAt(index);
        else if (index == fills.Count) fills.Add(fill);
        else fills[index] = fill;
        return this with { Fills = fills };
    }

    /// <summary>Whether both write the same file.</summary>
    public static bool Same(SuitePage? a, SuitePage? b) => a?.ToJson().ToJsonString() == b?.ToJson().ToJsonString();

    // ---------- Reading and writing ----------

    public static string FileIn(string folder) => Path.Combine(folder, "suite.json");

    /// <summary>The page of the file; null without the file or without a page. <see cref="InvalidSuiteFileException"/> when it is broken.</summary>
    public static SuitePage? Read(string folder) => ReadSuite(folder) is { } suite ? Parse(suite["suitePage"]) : null;

    /// <summary>The whole file, or null when there is none.</summary>
    static JsonObject? ReadSuite(string folder)
    {
        string text;
        try { text = File.ReadAllText(FileIn(folder)); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        try { return JsonNode.Parse(text) as JsonObject ?? throw new InvalidSuiteFileException(); }
        catch (JsonException) { throw new InvalidSuiteFileException(); }
    }

    public static SuitePage? Parse(JsonNode? node)
    {
        if (node is not JsonObject) return null;
        var enabled = J.OptionalBool(node, "enabled") ?? true;
        var devices = J.Arr(node, "devices");
        if (devices.Count == 0) return Empty with { Enabled = enabled };
        var device = devices[0];
        return new SuitePage(
            J.Arr(device, "mappings").Select(mapping => ParseMapping(mapping)).OfType<SuiteMapping>().ToList(),
            J.Arr(device, "fill").Select(fill => new SuiteFill(J.S(fill, "with"), J.Strings(fill, "from"), J.Strings(fill, "controls"), J.Strings(fill, "order"))).ToList())
        {
            Enabled = enabled,
            Match = J.S(device, "match"),
            Profile = J.S(device, "profile") is { Length: > 0 } profile ? profile : null,
            OtherDevices = devices.Skip(1).Select(other => J.Copy(other)).ToList(),
        };
    }

    static SuiteMapping? ParseMapping(JsonNode? node)
    {
        SuiteAction? action = J.S(node, "action") switch
        {
            "suite.app.open" => SuiteAction.Open,
            "suite.app.action" => SuiteAction.AppAction,
            "suite.lights.look" => SuiteAction.Look,
            _ => null,
        };
        if (action is not { } known || J.S(node, "control") is not { Length: > 0 } control) return null;
        var extra = J.Copy(J.At(node, "argument")) as JsonObject ?? new JsonObject();
        string Take(string key)
        {
            var text = J.S(extra, key);
            if (text.Length > 0) extra.Remove(key); // Anything that is not text stays as it came.
            return text;
        }
        var mapping = new SuiteMapping(control, known, Take("app"), Color: J.S(node, "color"));
        mapping = known switch
        {
            SuiteAction.Open => mapping with { Url = Take("url"), Keys = Take("keys") },
            SuiteAction.AppAction => mapping with { AppAction = Take("action"), Argument = Take("argument") },
            _ => mapping with { Look = Take("look") },
        };
        return mapping with { Extra = extra };
    }

    public JsonObject ToJson()
    {
        var device = new JsonObject { ["match"] = Match };
        if (Profile is { } profile) device["profile"] = profile;
        device["mappings"] = new JsonArray([.. Mappings.Select(mapping => ToJson(mapping))]);
        if (Fills.Count > 0) device["fill"] = new JsonArray([.. Fills.Select(fill => ToJson(fill))]);
        var devices = new JsonArray { device };
        foreach (var other in OtherDevices) devices.Add(J.Copy(other));
        return new JsonObject { ["enabled"] = Enabled, ["devices"] = devices };
    }

    static JsonNode ToJson(SuiteFill fill)
    {
        var entry = new JsonObject { ["with"] = fill.With, ["controls"] = J.Array(fill.Controls) };
        if (fill.With == "looks") entry["from"] = J.Array(fill.From);
        if (fill.With == "apps" && fill.Order.Count > 0) entry["order"] = J.Array(fill.Order);
        return entry;
    }

    static JsonNode ToJson(SuiteMapping mapping)
    {
        var argument = mapping.Extra.DeepClone().AsObject();
        argument["app"] = mapping.App;
        void Put(string key, string value) { if (value.Length > 0) argument[key] = value; }
        switch (mapping.Action)
        {
            case SuiteAction.Open: Put("url", mapping.Url); Put("keys", mapping.Keys); break;
            case SuiteAction.AppAction: argument["action"] = mapping.AppAction; Put("argument", mapping.Argument); break;
            default: argument["look"] = mapping.Look; break;
        }
        var entry = new JsonObject
        {
            ["control"] = mapping.Control,
            ["action"] = mapping.Action switch
            {
                SuiteAction.Open => "suite.app.open", SuiteAction.AppAction => "suite.app.action", _ => "suite.lights.look",
            },
            ["argument"] = argument,
        };
        if (mapping.Color.Length > 0) entry["color"] = mapping.Color;
        return entry;
    }

    /// <summary>Writes the page, or takes it out with null, and keeps every other key of the file.</summary>
    public static void Write(SuitePage? page, string folder)
    {
        var suite = ReadSuite(folder) ?? new JsonObject { ["schemaVersion"] = 1 };
        if (page is null) suite.Remove("suitePage");
        else suite["suitePage"] = page.ToJson();
        ReplaceFile(FileIn(folder), suite.ToJsonString(Indented) + "\n");
    }

    /// <summary>Writes <see cref="Proposal"/> only when the file has no page yet; false when the person already has one.</summary>
    public static bool WriteDefault(string folder)
    {
        if (ReadSuite(folder)?.ContainsKey("suitePage") == true) return false;
        Write(Proposal, folder);
        return true;
    }

    /// <summary>The page as it reads since devyat stopped being called Stalker (2026-12-28): the same controls, in their
    /// places, with the app's new id and link.</summary>
    public SuitePage RenamingStalker()
    {
        static string App(string id) => id == "stalker" ? "devyat" : id;
        const string old = "stalker://";
        return this with
        {
            Mappings = [.. Mappings.Select(mapping => mapping with
            {
                App = App(mapping.App),
                Url = mapping.Url.StartsWith(old, StringComparison.Ordinal) ? "devyat://" + mapping.Url[old.Length..] : mapping.Url,
            })],
            Fills = [.. Fills.Select(fill => fill with { From = [.. fill.From.Select(App)], Order = [.. fill.Order.Select(App)] })],
        };
    }

    /// <summary>Writes <see cref="RenamingStalker"/> once devyat is the one installed: before that, the page has to keep
    /// opening Stalker. True when it changed the file.</summary>
    public static bool RenameStalker(string folder, IEnumerable<string> installed)
    {
        if (!installed.Contains("devyat") || Read(folder) is not { } page) return false;
        var renamed = page.RenamingStalker();
        if (Same(page, renamed)) return false;
        Write(renamed, folder);
        return true;
    }

    /// <summary>Beside it and then moved, so the agent reads the old file or the new one, never a half.</summary>
    internal static void ReplaceFile(string path, string text)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var draft = Path.Combine(folder, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(draft, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(draft, path, overwrite: true);
        }
        finally
        {
            File.Delete(draft); // Nothing to delete once it was moved.
        }
    }

    // ---------- What the device shows ----------

    /// <summary>
    /// The mappings, then the fills on the controls nobody uses (§12.2), as far as nüün can tell: which favourite goes on
    /// which pad is the agent's to say. An app without a colour shows its own.
    /// </summary>
    public IReadOnlyDictionary<string, SuiteCell> Preview(IReadOnlyDictionary<string, string> installed)
    {
        string Own(string app) => installed.GetValueOrDefault(app) ?? "";
        var cells = new Dictionary<string, SuiteCell>();
        foreach (var mapping in Mappings)
            cells[mapping.Control] = mapping.Action switch
            {
                SuiteAction.Open => new SuiteCell(SuiteCellKind.Open, mapping.App, mapping.Url.Length > 0 ? mapping.Url : mapping.Keys,
                    mapping.Color.Length > 0 ? mapping.Color : Own(mapping.App)),
                SuiteAction.AppAction => new SuiteCell(SuiteCellKind.AppAction, mapping.App,
                    mapping.Argument.Length > 0 ? $"{mapping.AppAction} · {mapping.Argument}" : mapping.AppAction, mapping.Color),
                _ => new SuiteCell(SuiteCellKind.Look, mapping.App, mapping.Look, mapping.Color),
            };
        var opened = Mappings.Where(mapping => mapping.Action == SuiteAction.Open).Select(mapping => mapping.App).ToHashSet();
        foreach (var fill in Fills)
        {
            var free = fill.Controls.Where(control => !cells.ContainsKey(control)).Distinct().ToList();
            if (fill.With == "apps")
            {
                var available = installed.Keys.Where(app => !opened.Contains(app)).ToHashSet();
                var apps = fill.Order.Where(app => available.Contains(app)).Distinct().ToList();
                apps.AddRange(available.Except(apps).Order(StringComparer.Ordinal));
                foreach (var (control, app) in free.Zip(apps))
                {
                    cells[control] = new SuiteCell(SuiteCellKind.FillApp, app, "", Own(app));
                    opened.Add(app);
                }
            }
            else if (fill.With == "looks")
                foreach (var control in free) cells[control] = new SuiteCell(SuiteCellKind.FillLook, string.Join(", ", fill.From), "", "");
        }
        return cells;
    }

    /// <summary>
    /// The apps that say they are installed (nu9ve-registry-v1 §10), each with its own colour, or empty when it names
    /// none of the nine.
    /// </summary>
    public static IReadOnlyDictionary<string, string> InstalledApps(string? folder)
    {
        var found = new Dictionary<string, string>();
        if (folder is null) return found;
        string[] files;
        try { files = Directory.GetFiles(folder, "*.json"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return found; }
        foreach (var path in files)
        {
            try
            {
                if (new FileInfo(path).Length > 64 * 1024) continue;
                var record = JsonNode.Parse(File.ReadAllText(path));
                var app = J.S(record, "app");
                if (app.Length == 0 || app + ".json" != Path.GetFileName(path)) continue;
                var color = J.S(record, "color");
                found[app] = Colors.Contains(color) ? color : "";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return found;
    }
}
