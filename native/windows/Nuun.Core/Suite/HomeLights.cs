using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Nu9ve.Engine;
using Nuun.Core.Library;
using Nuun.Core.Localization;

namespace Nuun.Core.Suite;

/// <summary>A room, a zone or a group of the suite; or a light that is in none.</summary>
/// <param name="Brightness">The mean of its lights that are on.</param>
/// <param name="Preview">`#rrggbb` of its first light that is on.</param>
/// <param name="ReadOnly">The agent cannot write any of its lights: dimmed and without controls.</param>
public sealed record LightCard(string Id, bool IsGroup, string Title, IReadOnlyList<string> Members, bool On, double? Brightness, string? Preview,
    bool Reachable, bool Writable, bool Dimmable, bool ReadOnly);

/// <summary>One tap: a look nüün sees, or a scene of a bridge.</summary>
/// <param name="Id">`look:` and the look's id, or the scene's own id.</param>
/// <param name="Detail">The room of a scene.</param>
/// <param name="Editable">A look of the suite, the ones nüün edits.</param>
public sealed record LightPreset(string Id, string? Look, string? Scene, string Title, string? Detail, string? Color, bool Active, bool Editable);

/// <summary>What the editor of a preset edits.</summary>
/// <param name="Id">Null for a new one.</param>
/// <param name="Capture">Takes its states from what the lights show now.</param>
/// <param name="Scene">The scene of a bridge it recalls; kept unless it captures.</param>
public sealed record PresetDraft(string? Id, string Title, string? Color, string? Transition, IReadOnlyList<string> Fixtures, bool Capture, string? Scene = null);

/// <summary>What nüün works out of the lights without asking anybody (`HomeLights` on Mac).</summary>
public static class HomeLights
{
    /// <summary>nüün's name in the library of looks.</summary>
    public const string App = "nuun";

    // ---------- Cards ----------

    /// <summary>The groups first, in the agent's order and only with lights it knows; then the lights in no group.</summary>
    public static IReadOnlyList<LightCard> Cards(LightsInventory inventory)
    {
        var grouped = new HashSet<string>();
        var cards = new List<LightCard>();
        foreach (var group in inventory.Groups)
        {
            var members = group.Members.Select(id => inventory.Fixture(id)).OfType<LightsFixture>().ToList();
            if (members.Count == 0) continue;
            grouped.UnionWith(members.Select(fixture => fixture.Id));
            cards.Add(Card(group.Id, true, group.Name, members));
        }
        cards.AddRange(inventory.Fixtures.Where(fixture => !grouped.Contains(fixture.Id)).Select(fixture => Card(fixture.Id, false, fixture.Name, [fixture])));
        return cards;
    }

    static LightCard Card(string id, bool isGroup, string title, IReadOnlyList<LightsFixture> members)
    {
        var lit = members.Where(fixture => fixture.Shown.On == true).ToList();
        var levels = lit.Select(fixture => fixture.Shown.Brightness).OfType<double>().ToList();
        return new LightCard(id, isGroup, title, members.Select(fixture => fixture.Id).ToList(), lit.Count > 0, levels.Count > 0 ? levels.Average() : null,
            lit.Select(fixture => fixture.ShownPreview).FirstOrDefault(color => color is not null), members.Any(fixture => fixture.Reachable),
            members.Any(fixture => fixture.Writable), members.Any(fixture => fixture.Can("brightness")), members.All(fixture => fixture.ReadOnly));
    }

    // ---------- Presets ----------

    /// <summary>The looks in nüün's order, then the bridges' scenes by room and name.</summary>
    /// <param name="applied">The last one nüün put: the agent does not say which look is on.</param>
    public static IReadOnlyList<LightPreset> Presets(LightsInventory inventory, LightsView? view, string? applied = null)
    {
        var looks = (view?.Ordered ?? []).Select(look =>
        {
            var scene = look.Scene is null ? null : inventory.Scenes.FirstOrDefault(item => item.Id == look.Scene);
            return new LightPreset("look:" + look.Id, look.Id, null, look.Title, inventory.Group(scene?.Group)?.Name,
                look.Color ?? (scene is null ? null : ColorOf(scene, inventory)), applied == "look:" + look.Id || scene?.Active == true, look.Layer == "suite");
        });
        var names = StringComparer.Create(CultureInfo.CurrentCulture, ignoreCase: true);
        var scenes = inventory.Scenes
            .Select(scene => new LightPreset(scene.Id, null, scene.Id, scene.Name, inventory.Group(scene.Group)?.Name, ColorOf(scene, inventory),
                scene.Active || applied == scene.Id, false))
            .OrderBy(preset => preset.Detail ?? "", names).ThenBy(preset => preset.Title, names);
        return [.. looks, .. scenes];
    }

    /// <summary>A scene does not say its colours: what its room shows while it is on.</summary>
    static string? ColorOf(LightsScene scene, LightsInventory inventory) => !scene.Active ? null
        : inventory.Group(scene.Group)?.Members.Select(id => inventory.Fixture(id)?.Preview).FirstOrDefault(color => color is not null);

    // ---------- Events ----------

    /// <summary>
    /// The inventory after <paramref name="events"/> (§8): what was sent goes to `expected`; what the device said wins and
    /// clears it, and so does a command that failed.
    /// </summary>
    public static LightsInventory Apply(IEnumerable<LightsEvent> events, LightsInventory inventory)
    {
        var fixtures = inventory.Fixtures.ToList();
        var bridges = inventory.Bridges.ToList();
        var scenes = inventory.Scenes.ToList();
        var revision = inventory.Revision;
        foreach (var item in events)
        {
            revision = Math.Max(revision, item.Seq);
            switch (item.Type)
            {
                case "state":
                    var index = fixtures.FindIndex(fixture => fixture.Id == item.Fixture);
                    if (index >= 0) fixtures[index] = Changed(fixtures[index], item);
                    break;
                case "failed":
                    var target = item.Target ?? item.Fixture;
                    if (target is null) break;
                    var ids = inventory.Group(target)?.Members ?? [target];
                    for (var i = 0; i < fixtures.Count; i++)
                        if (ids.Contains(fixtures[i].Id)) fixtures[i] = fixtures[i] with { Expected = null };
                    break;
                case "look" when item.Scene is not null:
                    var room = scenes.FirstOrDefault(scene => scene.Id == item.Scene)?.Group;
                    for (var i = 0; i < scenes.Count; i++)
                        if (scenes[i].Group == room) scenes[i] = scenes[i] with { Active = scenes[i].Id == item.Scene };
                    break;
                case "bridge" when item.BridgeState is { } state:
                    var bridge = bridges.FindIndex(other => other.Id == item.Bridge);
                    if (bridge >= 0) bridges[bridge] = bridges[bridge] with { State = state };
                    break;
            }
        }
        return inventory with { Revision = revision, Fixtures = fixtures, Bridges = bridges, Scenes = scenes };
    }

    static LightsFixture Changed(LightsFixture fixture, LightsEvent item)
    {
        if (item.Reachable is { } reachable) fixture = fixture with { Reachable = reachable };
        if (item.Expected)
            return item.State is null ? fixture : fixture with { Expected = (fixture.Expected ?? LightState.None).Merge(item.State) };
        if (item.State is null) return fixture with { Expected = null };
        var state = fixture.State.Merge(item.State);
        return fixture with { State = state, Expected = null, Preview = item.PreviewSent ? item.Preview : LightColor.Preview(state, fixture.Capabilities) };
    }

    // ---------- Looks ----------

    /// <summary>
    /// What each light shows now, as the `states` of a look (§4): only what it can, and a light that is off is only off.
    /// The ones that do not say their state are left out.
    /// </summary>
    public static JsonArray Capture(LightsInventory inventory, IReadOnlyCollection<string> ids)
    {
        var states = new JsonArray();
        foreach (var fixture in inventory.Fixtures.Where(fixture => ids.Contains(fixture.Id) && !fixture.ReadOnly))
        {
            if (fixture.State.On is not { } on) continue;
            var state = new JsonObject { ["on"] = on };
            if (on)
            {
                if (fixture.State.Brightness is { } brightness && fixture.Can("brightness")) state["brightness"] = Math.Round(brightness, 1);
                if (fixture.State.Xy is { } xy && fixture.Can("color")) state["xy"] = new JsonArray(xy.X, xy.Y);
                else if (fixture.State.Mirek is { } mirek && fixture.Can("temperature")) state["mirek"] = mirek;
            }
            states.Add(new JsonObject { ["target"] = fixture.Id, ["state"] = state });
        }
        return states;
    }

    /// <summary>An id from a title (§1), different from the taken ones.</summary>
    public static string LookId(string title, IReadOnlyCollection<string> taken)
    {
        var slug = new StringBuilder();
        foreach (var c in title.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c)) slug.Append(c);
            else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        }
        var text = slug.ToString();
        text = (text.Length > 40 ? text[..40] : text).TrimEnd('-');
        if (text.Length == 0) text = "look";
        var candidate = text;
        for (var n = 2; taken.Contains(candidate); n++) candidate = $"{text}-{n}";
        return candidate;
    }

    /// <summary>A title as the contract takes it: without spaces around and up to 80 characters.</summary>
    public static string CleanTitle(string title)
    {
        var clean = title.Trim();
        return clean.Length > 80 ? clean[..80] : clean;
    }

    public static JsonObject EmptySuite() => new() { ["contract"] = "nu9ve-lights/1", ["layer"] = "suite", ["looks"] = new JsonArray() };

    public static JsonObject EmptyApp() => new() { ["contract"] = "nu9ve-lights/1", ["layer"] = "app", ["app"] = App, ["looks"] = new JsonArray() };

    /// <summary>The looks of a library file.</summary>
    public static IEnumerable<JsonObject> LooksOf(JsonObject? document) => J.Arr(document, "looks").OfType<JsonObject>();

    public static JsonObject? FindLook(JsonObject? document, string id) => LooksOf(document).FirstOrDefault(look => J.S(look, "id") == id);

    /// <summary>
    /// Puts <paramref name="look"/> in place of the one with its id, or at the end. The rest of the file, with the fields
    /// nüün does not know, stays.
    /// </summary>
    public static void Upsert(JsonObject document, JsonObject look)
    {
        if (document["looks"] is not JsonArray looks) document["looks"] = looks = new JsonArray();
        for (var i = 0; i < looks.Count; i++)
        {
            if (J.S(looks[i], "id") != J.S(look, "id")) continue;
            looks[i] = look;
            return;
        }
        looks.Add((JsonNode)look);
    }

    public static void Remove(JsonObject document, string id)
    {
        if (document["looks"] is not JsonArray looks) return;
        for (var i = looks.Count - 1; i >= 0; i--)
            if (J.S(looks[i], "id") == id) looks.RemoveAt(i);
    }

    // ---------- Words ----------

    /// <summary>A problem of the lights in the person's words.</summary>
    public static string ErrorText(EngineException error) => error.Code switch
    {
        "link_button" => Loc.T("No se pulsó el botón del puente a tiempo; púlsalo y vuelve a emparejar."),
        "rejected" => Loc.F("{0} dijo que no al cambio: se queda como estaba.", error.Message),
        "failed" => Loc.F("No se pudo mandar el cambio a {0}: se queda como estaba.", error.Message),
        "needs_pairing" => Loc.T("Ese puente falta por emparejar."),
        "pin_mismatch" => Loc.T("El puente presentó otro certificado; vuelve a emparejarlo."),
        "unreachable" => Loc.T("El puente no contesta."),
        "not_found" or "unsupported" => Loc.T("Esa luz no puede hacer eso o ya no está."),
        "empty_state" => Loc.T("Elige al menos una luz con estado conocido."),
        "invalid_library" => Loc.F("El archivo de looks de la suite no es válido y nüün no lo sobrescribe: {0}", error.Message),
        "changed_elsewhere" => Loc.T("Otra app cambió las luces de la suite mientras editabas: se volvieron a leer y no se escribió nada."),
        "in_use" => Loc.F("No se borró el grupo: lo usa un look de otra app o perfil ({0}). Lo anterior a ese paso sí se guardó.", error.Message),
        "engine_unavailable" or "timeout" or "connection_lost" or "not_supported" => Loc.T("El agente de la suite no respondió."),
        _ => Loc.F("Las luces no respondieron ({0}).", error.Code),
    };

    /// <summary>Why a command left a light as it was: the agent's words, or its reason.</summary>
    public static string SkipText(LightsSkip skip) => skip.Message ?? skip.Reason switch
    {
        "not_found" => Loc.T("Ya no está; no se cambió."),
        "unsupported" => Loc.T("No puede hacer eso ahora; no se cambió."),
        _ => Loc.F("No se cambió ({0}).", skip.Reason),
    };
}
