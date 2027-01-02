using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Nu9ve.Format;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Localization;
using Nuun.Core.Suite;
using Nuun.Pages.Library;
using Nuun.Ui;

namespace Nuun.Pages.Home;

/// <summary>
/// Luces in Inicio (Mac `HomeLightsSection`): folded into the column of controls, the favourite presets and a few cards
/// that a click turns on or off; opened, every light with what it can do, the scenes and their editor. Everything goes
/// through the suite's agent; without lights the panel is not there.
/// </summary>
sealed class LightsPanel
{
    const int CompactCards = 4;
    static readonly GridLength Rest = new(1, GridUnitType.Star);
    /// <summary>The panels on screen: a page that is built again may load before the old one leaves.</summary>
    static int following;

    readonly HomeLightsStore store;
    readonly Border compact = new();
    readonly StackPanel top = new() { Spacing = Space.S8 }, rooms = new() { Spacing = Space.S8 }, scenes = new() { Spacing = Space.S8 };
    readonly Border left = new(), editor = new() { Width = 300 };
    readonly Dictionary<string, LightRow> rows = [];
    string drawn = "";
    bool attached, allCards, catalog, saving;
    PresetDraft? draft;

    public LightsPanel(HomeLightsStore store)
    {
        this.store = store;
        var body = UI.Columns((new ScrollViewer
        {
            Content = left, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, Space.S12, 0),
        }, Rest), (new ScrollViewer
        {
            Content = editor, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        }, GridLength.Auto));
        var full = new Grid { RowSpacing = Space.S12 };
        full.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        full.RowDefinitions.Add(new RowDefinition { Height = Rest });
        full.Children.Add(top);
        Grid.SetRow(body, 1);
        full.Children.Add(body);
        Full = UI.Surface(SurfaceKind.Panel, full, Space.S16);
        AutomationProperties.SetName(Full, Loc.T("Luces"));
    }

    /// <summary>The whole panel, in the place of Inicio's columns.</summary>
    public UIElement Full { get; }
    public bool Expanded { get; private set; }
    /// <summary>The panel was opened or closed.</summary>
    public event Action? Toggled;
    /// <summary>There are lights now, or not any more.</summary>
    public event Action? Appeared;
    bool had;

    public void Attach()
    {
        if (attached) return;
        attached = true;
        had = store.HasLights;
        store.Changed += OnChanged;
        if (++following == 1) store.Follow();
    }

    public void Detach()
    {
        if (!attached) return;
        attached = false;
        store.Changed -= OnChanged;
        if (--following == 0) store.Stop();
    }

    void OnChanged()
    {
        if (had != store.HasLights) { had = store.HasLights; Appeared?.Invoke(); }
        if (Expanded) DrawFull();
        else if (compact.Child is not null) SuiteKit.KeepingFocus(compactHost, DrawCompact);
    }

    void Expand(bool open)
    {
        Expanded = open;
        draft = null;
        catalog = false;
        if (open) DrawFull();
        Toggled?.Invoke();
    }

    // ---------- Folded into the column ----------

    readonly Grid compactHost = new();
    bool folded;
    Action fold = () => { };

    /// <param name="collapsed">Only its header.</param>
    /// <param name="toggleFold">Folds or unfolds it, and remembers.</param>
    public UIElement Compact(bool collapsed, Action toggleFold)
    {
        (folded, fold) = (collapsed, toggleFold);
        if (compactHost.Children.Count == 0) compactHost.Children.Add(compact);
        DrawCompact();
        return compactHost;
    }

    void DrawCompact()
    {
        var actions = UI.Row(Space.S4);
        if (!folded) actions.Children.Add(LibraryKit.IconButton(Glyphs.ToFull, Loc.T("Ver luces"), () => Expand(true)));
        var title = Loc.T("Luces");
        actions.Children.Add(LibraryKit.IconButton(folded ? "\uE76C" : "\uE70D", folded ? Loc.F("Desplegar {0}", title) : Loc.F("Plegar {0}", title), fold));
        var column = UI.Column(Space.S8, Header(actions));
        if (!folded)
        {
            if (Gallery() is { } gallery) column.Children.Add(gallery);
            column.Children.Add(Cards());
            Problems(column);
        }
        var surface = UI.Surface(SurfaceKind.Panel, column, Space.S12);
        AutomationProperties.SetName(surface, title);
        compact.Child = surface;
    }

    Grid Header(UIElement actions)
    {
        var lit = store.Lit;
        var state = SuiteKit.Caption(lit == 0 ? Loc.T("Todas apagadas") : Loc.F("{0} encendidas", lit));
        state.VerticalAlignment = VerticalAlignment.Bottom;
        return UI.Columns((SectionHeader.Build(Loc.T("Luces")), GridLength.Auto), (state, Rest), (actions, GridLength.Auto));
    }

    /// <summary>The favourite presets: one tap puts one.</summary>
    ScrollViewer? Gallery()
    {
        var favorites = store.FavoritePresets;
        if (favorites.Count == 0) return null;
        var row = UI.Row(Space.S8);
        foreach (var preset in favorites) row.Children.Add(Chip(preset));
        return new ScrollViewer
        {
            Content = row, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 0, Space.S8),
        };
    }

    UIElement Chip(LightPreset preset)
    {
        var detail = preset.Detail is { } room ? Loc.F("Escena · {0}", room) : preset.Scene is not null ? Loc.T("Escena del puente")
            : preset.Editable ? Loc.T("Look de la suite") : Loc.T("Look de nüün");
        var chip = new NuToggle
        {
            // Framed like the rooms under it: a bare pill reads as text until it is on.
            Card = true, IsChecked = preset.Active, IsEnabled = !store.Busy, Tag = "preset:" + preset.Id, Padding = new Thickness(10, 5, 10, 5),
            Content = UI.Row(Space.S8, SuiteKit.Dot(preset.Color, 14),
                UI.Column(0, new TextBlock { Text = preset.Title }, new TextBlock { Text = detail, FontSize = 11, Opacity = 0.8 })),
        };
        AutomationProperties.SetName(chip, $"{preset.Title}, {detail}");
        ToolTipService.SetToolTip(chip, preset.Active ? Loc.T("Activa ahora") : Loc.T("Poner"));
        chip.Click += (_, _) => _ = store.ApplyAsync(preset);
        if (!Expanded || !preset.Editable || preset.Look is not { } look) return chip;
        return UI.Row(Space.S2, chip, LibraryKit.IconButton("\uE70F", Loc.F("Editar preset {0}", preset.Title), () => Edit(look)));
    }

    StackPanel Cards()
    {
        var cards = store.Cards;
        var shown = allCards ? cards : cards.Take(CompactCards).ToList();
        var grid = new Grid { ColumnSpacing = Space.S8, RowSpacing = Space.S8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Rest });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Rest });
        for (var i = 0; i < shown.Count; i++)
        {
            if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tile = Tile(shown[i]);
            Grid.SetRow(tile, i / 2);
            Grid.SetColumn(tile, i % 2);
            grid.Children.Add(tile);
        }
        var column = UI.Column(Space.S8, grid);
        if (cards.Count > CompactCards)
            column.Children.Add(UI.Button(allCards ? Loc.T("Ver menos") : Loc.F("Ver las {0}", cards.Count), () => { allCards = !allCards; DrawCompact(); }));
        return column;
    }

    NuToggle Tile(LightCard card)
    {
        var status = card.ReadOnly ? Loc.T("Sólo lectura") : !card.Reachable ? Loc.T("No contesta") : !card.On ? Loc.T("Apagada")
            : card.Brightness is { } level ? Loc.F("{0} %", Math.Round(level)) : Loc.T("Encendida");
        var text = UI.Column(0, new TextBlock { Text = card.Title, TextTrimming = TextTrimming.CharacterEllipsis },
            new TextBlock { Text = status, FontSize = 11, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis });
        var content = UI.Columns((SuiteKit.Dot(card.On ? card.Preview ?? "#F5D142" : null, 18), GridLength.Auto), (text, Rest));
        content.ColumnSpacing = Space.S8;
        var tile = new NuToggle
        {
            Card = true, IsChecked = card.On, Tag = "light:" + card.Id, Content = content, Padding = new Thickness(8), IsEnabled = card.Writable && !store.Busy,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(tile, $"{card.Title}, {status}");
        ToolTipService.SetToolTip(tile, $"{card.Title}\n{(card.ReadOnly ? Loc.T("Sólo lectura") : card.On ? Loc.T("Apagar") : Loc.T("Encender"))}");
        tile.Click += (_, _) => _ = store.ToggleAsync(card.Id, !card.On);
        return tile;
    }

    /// <summary>What went wrong, and what the last command left as it was.</summary>
    void Problems(StackPanel column)
    {
        if (store.Error is { } error) column.Children.Add(Banner.Build(BannerTone.Warning, HomeLights.ErrorText(error), store.Dismiss));
        foreach (var skip in store.Skipped)
            column.Children.Add(SuiteKit.Caption($"{store.Inventory?.NameOf(skip.Target) ?? skip.Target} · {HomeLights.SkipText(skip)}"));
    }

    // ---------- Opened ----------

    void DrawFull()
    {
        SuiteKit.KeepingFocus(top, DrawTop);
        if (catalog) SuiteKit.KeepingFocus(scenes, DrawScenes);
        else DrawRooms();
        var wanted = catalog ? scenes : rooms;
        if (!ReferenceEquals(left.Child, wanted)) left.Child = wanted;
        // The editor is drawn when it opens or changes, never by the lights: the person may be writing in it.
        if (draft is null && editor.Child is not null) editor.Child = null;
        editor.Visibility = draft is null ? Visibility.Collapsed : Visibility.Visible;
    }

    void DrawTop()
    {
        top.Children.Clear();
        var actions = UI.Row(Space.S8,
            UI.Button(catalog ? Loc.T("Volver a focos") : Loc.T("Configurar escenas"), () => { catalog = !catalog; draft = null; DrawFull(); }, glyph: "\uE734"),
            LibraryKit.IconButton(Glyphs.Refresh, Loc.T("Actualizar"), () => _ = store.ReloadAsync()),
            UI.Button(Loc.T("Volver a Inicio"), () => Expand(false), glyph: Glyphs.Home));
        top.Children.Add(Header(actions));
        if (!store.HasLights) { top.Children.Add(EmptyState.Build("\uEA80", Loc.T("No hay luces disponibles"))); }
        else if (Gallery() is { } gallery) top.Children.Add(gallery);
        Problems(top);
    }

    void DrawRooms()
    {
        var inventory = store.Inventory ?? LightsInventory.Empty;
        var cards = store.Cards;
        // The rows are made again only when there are other lights: a slider in the person's hand is never taken away.
        var next = string.Join("\n", inventory.Bridges.Where(bridge => bridge.State != "paired").Select(bridge => $"{bridge.Id} {bridge.State} {store.Pairing == bridge.Id}")
            .Concat(cards.Select(card => $"{card.Id} {card.Title} {card.Writable} {card.Dimmable}"))
            .Concat(cards.SelectMany(card => card.Members.Select(id => inventory.Fixture(id))).OfType<LightsFixture>()
                .Select(light => $"{light.Id} {light.Name} {light.Writable} {light.Reachable} {string.Join(",", light.Capabilities)}")));
        if (next != drawn)
        {
            drawn = next;
            rows.Clear();
            rooms.Children.Clear();
            foreach (var bridge in inventory.Bridges.Where(bridge => bridge.State != "paired")) rooms.Children.Add(Bridge(bridge));
            foreach (var card in cards)
            {
                var single = card.IsGroup ? null : inventory.Fixture(card.Id);
                IReadOnlyList<string> basic = card.Dimmable ? ["on", "brightness"] : ["on"];
                IEnumerable<LightsFixture> members = card.IsGroup ? card.Members.Select(id => inventory.Fixture(id)).OfType<LightsFixture>() : [];
                var column = UI.Column(Space.S8, Row(card.Id, card.Title, single?.Capabilities ?? basic,
                    card.Writable, card.Reachable, single?.ReadOnly ?? card.ReadOnly, single?.ReadOnlyText, true));
                foreach (var light in members)
                {
                    // A light may be in a room and in a zone: it has a row in each.
                    var row = Row(card.Id + "\n" + light.Id, light.Name, light.Capabilities, light.Writable, light.Reachable, light.ReadOnly, light.ReadOnlyText, false, light.Id);
                    row.Margin = new Thickness(Space.S16, 0, 0, 0);
                    column.Children.Add(row);
                }
                rooms.Children.Add(UI.Surface(SurfaceKind.Card, column, Space.S12));
            }
        }
        foreach (var card in cards)
        {
            var single = card.IsGroup ? null : inventory.Fixture(card.Id);
            rows.GetValueOrDefault(card.Id)?.Show(card.On, card.Brightness, card.Preview, single?.Shown.Mirek);
            if (!card.IsGroup) continue;
            foreach (var light in card.Members.Select(id => inventory.Fixture(id)).OfType<LightsFixture>())
                rows.GetValueOrDefault(card.Id + "\n" + light.Id)?.Show(light.Shown.On == true, light.Shown.Brightness, light.ShownPreview, light.Shown.Mirek);
        }
    }

    Grid Row(string key, string title, IReadOnlyList<string> capabilities, bool writable, bool reachable, bool readOnly, string? reason, bool strong, string? target = null)
    {
        var row = new LightRow(store, target ?? key, title, capabilities, writable, reachable, readOnly, reason, strong);
        rows[key] = row;
        return row.Root;
    }

    Grid Bridge(LightsBridge bridge)
    {
        var waiting = store.Pairing == bridge.Id;
        var needs = bridge.State == "needs_pairing";
        var said = waiting ? Loc.T("Pulsa el botón del puente; nüün lo espera") : needs ? Loc.T("Sin emparejar") : Loc.T("No contesta");
        UIElement action = new Grid();
        if (waiting) action = LibraryKit.Spinner();
        else if (needs)
        {
            var pair = UI.Button(Loc.T("Emparejar"), () => _ = store.PairAsync(bridge.Id));
            pair.IsEnabled = store.Pairing is null;
            ToolTipService.SetToolTip(pair, Loc.T("Pulsa el botón del puente; nüün vuelve a intentar mientras tanto"));
            action = pair;
        }
        return UI.Columns((SuiteKit.Note(needs ? "\uE71B" : "\uE7BA", $"{bridge.Name ?? bridge.Brand} · {said}", "warning"), Rest), (action, GridLength.Auto));
    }

    void DrawScenes()
    {
        scenes.Children.Clear();
        var create = UI.Button(Loc.T("Nuevo preset"), () => Edit(null), glyph: Glyphs.Add);
        scenes.Children.Add(UI.Columns((SectionHeader.Build(Loc.T("Escenas")), Rest), (create, GridLength.Auto)));
        foreach (var preset in store.Catalog)
        {
            var favorite = store.IsFavorite(preset);
            var star = LibraryKit.IconButton(favorite ? "\uE735" : "\uE734", favorite ? Loc.T("Quitar de favoritos") : Loc.T("Añadir a favoritos"), () => _ = store.ToggleFavoriteAsync(preset));
            star.Tag = "star:" + preset.Id;
            star.IsEnabled = !store.Busy;
            var chip = (FrameworkElement)Chip(preset);
            chip.HorizontalAlignment = HorizontalAlignment.Left;
            scenes.Children.Add(UI.Columns((chip, Rest), (star, GridLength.Auto)));
        }
    }

    // ---------- The editor of a preset ----------

    async void Edit(string? look)
    {
        if (saving) return;
        if (await store.DraftAsync(look) is not { } opened || !Expanded) return;
        draft = opened;
        DrawEditor();
        DrawFull();
    }

    void DrawEditor()
    {
        if (draft is not { } now) { editor.Child = null; return; }
        var save = UI.Button(Loc.T("Guardar"), Save, prominent: true);
        void Check() => save.IsEnabled = !saving && draft is { } d && d.Title.Trim().Length > 0 && (!(d.Capture || d.Id is null) || d.Fixtures.Count > 0);
        void Change(Func<PresetDraft, PresetDraft> change, bool draw = false)
        {
            if (draft is null) return;
            draft = change(draft);
            if (draw) DrawEditor();
            else Check();
        }
        var column = UI.Column(Space.S8, SectionHeader.Build(now.Id is null ? Loc.T("Nuevo preset") : Loc.T("Editar preset")),
            SuiteKit.Caption(Loc.T("Se guarda como look de la suite: lo ven devyat y las demás apps.")),
            SuiteKit.Line(Loc.T("Nombre"), now.Title, text => Change(d => d with { Title = text })));
        var color = UI.Row(Space.S8, SuiteKit.ColorButton(Loc.T("Color del botón"), () => draft?.Color, hex => Change(d => d with { Color = hex }, true)));
        if (now.Color is not null) color.Children.Add(UI.Button(Loc.T("Sin color"), () => Change(d => d with { Color = null }, true)));
        column.Children.Add(color);
        column.Children.Add(SuiteKit.Choice(Loc.T("Transición"), [("", Loc.T("Por omisión")), .. store.Transitions.Select(each => (each.Id, each.Title))], now.Transition ?? "",
            next => Change(d => d with { Transition = next.Length > 0 ? next : null })));
        if (now.Id is not null)
        {
            column.Children.Add(SuiteKit.Check(Loc.T("Tomar lo que muestran las luces ahora"), now.Capture, on => Change(d => d with { Capture = on }, true)));
            if (now is { Scene: not null, Capture: false }) column.Children.Add(SuiteKit.Caption(Loc.T("Recuerda una escena del puente.")));
        }
        if (now.Capture || now.Id is null)
        {
            column.Children.Add(SuiteKit.Label(Loc.T("Luces del preset")));
            column.Children.Add(SuiteKit.Caption(Loc.T("Ajusta las luces antes de guardar. Se guardará el estado confirmado de las que marques: encendido, brillo y color o temperatura según el foco.")));
            foreach (var light in (store.Inventory?.Fixtures ?? []).Where(light => !light.ReadOnly && light.State.On is not null))
            {
                var id = light.Id;
                var words = light.Name + " · " + (light.State.On == true ? Loc.T("encendida") : Loc.T("apagada"));
                if (light.State is { On: true, Brightness: { } level } && light.Can("brightness")) words += " · " + Loc.F("{0} %", Math.Round(level));
                column.Children.Add(SuiteKit.Check(words, now.Fixtures.Contains(id),
                    on => Change(d => d with { Fixtures = on ? [.. d.Fixtures.Where(other => other != id), id] : [.. d.Fixtures.Where(other => other != id)] })));
            }
        }
        var cancel = UI.Button(Loc.T("Cancelar"), () => { draft = null; DrawFull(); });
        cancel.IsEnabled = !saving;
        column.Children.Add(UI.Row(Space.S8, cancel, save));
        if (now.Id is { } editing)
        {
            var delete = UI.Button(Loc.T("Quitar preset"), () => Delete(editing), destructive: true);
            delete.HorizontalAlignment = HorizontalAlignment.Left;
            delete.IsEnabled = !saving;
            column.Children.Add(delete);
        }
        Check();
        editor.Child = UI.Surface(SurfaceKind.Card, column, Space.S12);
    }

    void Save()
    {
        if (draft is { } submitted) Finish(store.SaveAsync(submitted));
    }

    void Delete(string look) => Finish(store.DeleteAsync(look));

    async void Finish(Task<bool> work)
    {
        saving = true;
        DrawEditor();
        var done = await work;
        saving = false;
        if (done) draft = null;
        DrawEditor();
        if (Expanded) DrawFull();
    }
}

/// <summary>
/// One light or room with what it can do: on and off, brightness, white temperature and colour. A slider sends once, when
/// the person lets go, and what the agent says meanwhile does not move it.
/// </summary>
sealed class LightRow
{
    readonly Border dot = SuiteKit.Dot(null);
    readonly TextBlock brightnessText = SuiteKit.Caption(""), warmthText = SuiteKit.Caption("");
    readonly LightLevel? brightness, warmth;
    readonly ToggleSwitch? power;
    string? color;
    bool showing;

    public Grid Root { get; }

    public LightRow(HomeLightsStore store, string target, string title, IReadOnlyList<string> capabilities, bool writable, bool reachable, bool readOnly, string? reason, bool strong)
    {
        var name = UI.Text(title, TextRole.Body, 13);
        if (strong) name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var said = readOnly ? reason ?? Loc.T("Sólo lectura") : reachable ? null : Loc.T("No contesta");
        var words = UI.Column(0, name, said is null ? null : UI.Colored(said, readOnly ? "muted" : "warning", 11));
        words.VerticalAlignment = VerticalAlignment.Center;
        var controls = UI.Row(Space.S16);
        if (!readOnly)
        {
            if (capabilities.Contains("brightness"))
            {
                brightness = new(now => LightSliders.Brightness(Loc.F("Brillo de {0}", title), now),
                    value => brightnessText.Text = Loc.F("{0} %", Math.Round(value)), value => _ = store.BrightnessAsync(target, value));
                controls.Children.Add(Labelled(Loc.T("Brillo"), brightnessText, brightness.Root));
            }
            if (capabilities.Contains("temperature"))
            {
                warmth = new(now => LightSliders.Temperature(Loc.F("Temperatura de {0}", title), now),
                    value => warmthText.Text = Loc.F("{0} K", LightSliders.Kelvin(value)), value => _ = store.TemperatureAsync(target, (int)Math.Round(value)));
                ToolTipService.SetToolTip(warmth.Root, Loc.T("Temperatura: fría a cálida"));
                controls.Children.Add(Labelled(Loc.T("Temperatura"), warmthText, warmth.Root));
            }
            if (capabilities.Contains("color"))
            {
                var pick = SuiteKit.ColorButton(Loc.T("Color"), () => color, hex =>
                {
                    if (LightColor.Parse(hex) is { } rgb) _ = store.ColorAsync(target, rgb.R, rgb.G, rgb.B);
                });
                AutomationProperties.SetName(pick, Loc.F("Color de {0}", title));
                pick.VerticalAlignment = VerticalAlignment.Center;
                controls.Children.Add(pick);
            }
            power = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(power, Loc.F("{0}, encendido", title));
            power.Toggled += (_, _) => { if (!showing) _ = store.ToggleAsync(target, power.IsOn); };
            controls.Children.Add(power);
            power.IsEnabled = writable;
            foreach (var control in new[] { brightness, warmth }) if (control is not null) control.Root.IsEnabled = writable;
        }
        Root = UI.Columns((dot, GridLength.Auto), (words, new GridLength(1, GridUnitType.Star)), (controls, GridLength.Auto));
        Root.ColumnSpacing = Space.S8;
        if (readOnly) Root.Opacity = 0.6;
    }

    /// <summary>What the light shows now, unless the person is moving that control.</summary>
    public void Show(bool on, double? level, string? preview, int? mirek)
    {
        showing = true;
        color = preview;
        dot.Background = SuiteKit.Dot(on ? preview ?? "#F5D142" : null).Background;
        if (power is not null) power.IsOn = on;
        brightness?.Show(level);
        warmth?.Show(mirek);
        showing = false;
    }

    static StackPanel Labelled(string label, TextBlock value, UIElement slider)
    {
        value.TextAlignment = TextAlignment.Right;
        return UI.Column(0, UI.Columns((SuiteKit.Caption(label), GridLength.Auto), (value, new GridLength(1, GridUnitType.Star))), slider);
    }
}

/// <summary>
/// A slider of a light (<see cref="LightSliders"/>). Its reset goes back to what the light had, which changes with it, and a
/// control's spec does not: another one takes its place, except while the person has it.
/// </summary>
sealed class LightLevel
{
    readonly Func<double?, ParamSpec> spec;
    readonly Action<double> describe, send;
    NuSlider slider;
    bool moving;

    /// <summary>Where the slider is; enabled or not with it.</summary>
    public ContentControl Root { get; } = new() { IsTabStop = false, Width = 120, HorizontalContentAlignment = HorizontalAlignment.Stretch };

    public LightLevel(Func<double?, ParamSpec> spec, Action<double> describe, Action<double> send)
    {
        (this.spec, this.describe, this.send) = (spec, describe, send);
        slider = Make(spec(null));
    }

    public void Show(double? reported)
    {
        if (moving) return;
        var next = spec(reported);
        if (next != slider.Spec && !SuiteKit.HasFocus(slider)) slider = Make(next);
        slider.Value = next.DefaultValue;
        describe(slider.Value);
    }

    NuSlider Make(ParamSpec spec)
    {
        var made = new NuSlider(spec) { Value = spec.DefaultValue };
        made.Moved += (_, value) => describe(value);
        made.Editing += (_, open) =>
        {
            moving = open;
            if (!open) send(made.Value);
        };
        Root.Content = made;
        return made;
    }
}
