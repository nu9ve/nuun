using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Library;
using Nuun.Core.Localization;
using Nuun.Core.Suite;
using Nuun.Settings;
using Nuun.Suite;
using Nuun.Ui;

namespace Nuun.Pages.Library;

/// <summary>
/// Controladores → «Página de la suite» (Mac `SuitePageView`, nu9ve-surface-v1 §12): what the Launchpad shows with every
/// app closed. It writes only `suitePage` in `controllers\suite.json`, the one file nüün edits there.
/// </summary>
sealed class SuitePageEditor
{
    static readonly GridLength Rest = new(1, GridUnitType.Star);

    readonly MainWindow shell;
    readonly string folder;
    readonly Border head = new(), banners = new(), body = new(), foot = new();
    /// <summary>The face and its inspector, made once: they come back if the page is taken away and made again.</summary>
    readonly Grid work, face = new();
    readonly StackPanel inspector = new() { Spacing = Space.S8 };
    readonly Dictionary<string, Button> pads = [];
    SuitePage? page, saved;
    IReadOnlyDictionary<string, string> installed = new Dictionary<string, string>();
    string? control, problem;
    string status = "";
    double side;

    public UIElement Root { get; }

    public SuitePageEditor(MainWindow shell, string folder)
    {
        this.shell = shell;
        this.folder = folder;
        var layout = new Grid { RowSpacing = Space.S12 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = Rest });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        foreach (var (part, row) in new[] { (head, 0), (banners, 1), (body, 2), (foot, 3) })
        {
            Grid.SetRow(part, row);
            layout.Children.Add(part);
        }
        face.SizeChanged += (_, e) =>
        {
            // Nine squares each way, 5 between them and 12 after the round ones.
            var next = Math.Floor(Math.Clamp(Math.Min(e.NewSize.Width - 9 * 5 - 12, e.NewSize.Height - 9 * 5 - 12) / 9, 20, 64));
            if (next == side) return;
            side = next;
            DrawFace();
        };
        work = UI.Columns((face, Rest), (new ScrollViewer
        {
            Content = inspector, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, Space.S12, 0),
        }, new GridLength(290)));
        SuiteKit.Announce(foot);
        Root = UI.Surface(SurfaceKind.Panel, layout, Space.S12);
        Load();
    }

    bool Dirty => !SuitePage.Same(page, saved);

    /// <summary>The folder changed. What the person was editing stays.</summary>
    public void Refresh()
    {
        installed = SuitePage.InstalledApps(SuiteServices.Folders.Installed);
        if (Dirty) { DrawFace(); return; }
        var (before, broken) = (saved, problem);
        Read();
        if (!SuitePage.Same(before, saved) || broken != problem) Draw();
        else DrawFace();
    }

    void Load()
    {
        installed = SuitePage.InstalledApps(SuiteServices.Folders.Installed);
        Read();
        Draw();
    }

    void Read()
    {
        try
        {
            SuitePage.RenameStalker(folder, installed.Keys);
            saved = page = SuitePage.Read(folder);
            problem = null;
        }
        catch (InvalidSuiteFileException) { problem = Loc.T("controllers/suite.json no es JSON válido: nüün no lo toca hasta que se arregle."); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { problem = error.Message; }
    }

    // ---------- Edits ----------

    /// <param name="fields">The inspector shows other fields now; while the person writes in one, it stays.</param>
    void Edit(SuitePage next, bool fields)
    {
        page = next;
        status = "";
        DrawBanners();
        DrawFace();
        DrawFoot();
        if (fields) DrawInspector();
    }

    void Edit(SuiteMapping mapping, bool fields = false)
    {
        if (page is not null) Edit(page.With(mapping.Control, mapping), fields);
    }

    void UseDefault()
    {
        control = null;
        page = SuitePage.Proposal;
        status = "";
        Draw();
    }

    void Save(SuitePage? next)
    {
        try
        {
            SuitePage.Write(next, folder);
            saved = page = next;
            status = next is null ? Loc.T("Página quitada.") : Loc.T("Guardada: el agente la aplica en el acto.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidSuiteFileException)
        {
            status = Loc.F("No se pudo guardar: {0}", error.Message);
        }
        Draw();
    }

    /// <summary>Only with no page in the file: never over one the person already has.</summary>
    void WriteDefault()
    {
        try
        {
            if (SuitePage.WriteDefault(folder)) status = Loc.T("Guardada: el agente la aplica en el acto.");
            Read();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidSuiteFileException)
        {
            status = Loc.F("No se pudo guardar: {0}", error.Message);
        }
        Draw();
    }

    async void Remove()
    {
        if (await SkinDialog.ConfirmAsync(shell.Content.XamlRoot, Loc.T("Quitar la página"),
                Loc.T("Con todas las apps cerradas, el Launchpad queda apagado. Los mapas de las apps no cambian."), Loc.T("Quitar"), destructive: true)) Save(null);
    }

    // ---------- Drawing ----------

    static string DefaultHelp => Loc.T("Las apps de la suite en la columna izquierda, en orden alfabético, y Fractos abajo; devyat abre sus Controles; grabar y nota de voz arriba a la derecha; escenas favoritas abajo a la izquierda");

    void Draw()
    {
        var title = UI.Column(Space.S2, UI.Text(Loc.T("Página de la suite"), TextRole.Heading, 15),
            SuiteKit.Caption(Loc.T("Lo que muestra el Launchpad con todas las apps cerradas. La pone el agente; con una app abierta, «Session» la deja al final del recorrido.")));
        UIElement enabled = new Grid();
        if (page is { } current)
        {
            var toggle = new ToggleSwitch { IsOn = current.Enabled, OnContent = Loc.T("Encendida"), OffContent = Loc.T("Apagada"), MinWidth = 0 };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, Loc.T("Encendida"));
            toggle.Toggled += (_, _) => { if (page is not null) Edit(page with { Enabled = toggle.IsOn }, false); };
            enabled = toggle;
        }
        head.Child = UI.Columns((title, Rest), (enabled, GridLength.Auto));
        DrawBanners();

        if (page is null)
        {
            var use = UI.Button(Loc.T("Usar la de omisión"), WriteDefault, prominent: true);
            ToolTipService.SetToolTip(use, DefaultHelp);
            var actions = UI.Row(Space.S8, use, UI.Button(Loc.T("Empezar vacía"), () => { page = SuitePage.Empty; Draw(); }));
            actions.HorizontalAlignment = HorizontalAlignment.Center;
            foreach (var button in actions.Children.OfType<NuButton>()) button.IsEnabled = problem is null;
            body.Child = UI.Column(Space.S12,
                EmptyState.Build("\uF0E2", Loc.T("Sin página de la suite: con todas las apps cerradas, el Launchpad queda apagado.")), actions);
            foot.Child = status.Length > 0 ? SuiteKit.Caption(status) : null;
            return;
        }

        if (!ReferenceEquals(body.Child, work)) body.Child = work;
        DrawFace();
        DrawInspector();
        DrawFoot();
    }

    void DrawBanners()
    {
        banners.Child = null;
        if (problem is not null) { banners.Child = Banner.Build(BannerTone.Warning, problem); return; }
        if (saved is null || Dirty || AppPreferences.SuiteProposalDismissed || SuitePage.Same(saved, SuitePage.Proposal)) return;
        var notice = Banner.Build(BannerTone.Info,
            Loc.T("Hay una página por omisión nueva: las apps de la suite en la columna izquierda, cada una con su color, y Fractos abajo. Aplicarla reemplaza la tuya; revísala y guarda."),
            () => { AppPreferences.SuiteProposalDismissed = true; DrawBanners(); });
        banners.Child = UI.Columns((notice, Rest), (UI.Button(Loc.T("Ver la de omisión"), UseDefault), GridLength.Auto));
    }

    void DrawFoot()
    {
        if (page is null) return;
        var use = UI.Button(Loc.T("Usar la de omisión"), UseDefault);
        ToolTipService.SetToolTip(use, DefaultHelp);
        var remove = UI.Button(Loc.T("Quitar la página"), Remove, destructive: true);
        remove.IsEnabled = saved is not null && problem is null;
        var discard = UI.Button(Loc.T("Descartar"), () => { page = saved; control = null; status = ""; Draw(); });
        discard.IsEnabled = Dirty;
        var save = UI.Button(Loc.T("Guardar"), () => Save(page), prominent: true);
        save.IsEnabled = Dirty && problem is null;
        var said = SuiteKit.Caption(status);
        said.TextAlignment = TextAlignment.Right;
        said.VerticalAlignment = VerticalAlignment.Center;
        foot.Child = UI.Columns((UI.Row(Space.S8, use, remove), GridLength.Auto), (said, Rest), (UI.Row(Space.S8, discard, save), GridLength.Auto));
    }

    // ---------- The Launchpad ----------

    void DrawFace()
    {
        face.Children.Clear();
        pads.Clear();
        if (page is null || side == 0) return;
        var cells = page.Preview(installed);
        var grid = new Grid { ColumnSpacing = 5, RowSpacing = 5, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        for (var i = 0; i < 9; i++)
        {
            // The round ones keep a little more distance.
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(side + (i == 0 ? 7 : 0)) });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(side + (i == 8 ? 7 : 0)) });
        }
        for (var row = 1; row <= 8; row++)
        {
            Place($"left-{row}", 0, row - 1, round: true);
            for (var column = 1; column <= 8; column++) Place($"pad-{row}-{column}", column, row - 1, round: false);
        }
        for (var column = 1; column <= 8; column++) Place($"bottom-{column}", column, 8, round: true);
        // At the smallest square it may not fit: it scrolls.
        face.Children.Add(new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Mark();

        void Place(string id, int column, int row, bool round)
        {
            var cell = cells.GetValueOrDefault(id);
            var pad = SuiteKit.Pad(side, cell is null ? ThemeService.Current.Brush("raised") : Fill(cell),
                cell is null ? Loc.F("{0}, libre", id) : $"{id}: {Describe(cell)}", round, null, cell is null ? null : Glyph(cell.Kind),
                () => { control = id; Mark(); DrawInspector(); });
            pad.HorizontalAlignment = HorizontalAlignment.Left;
            pad.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(pad, column);
            Grid.SetRow(pad, row);
            grid.Children.Add(pad);
            pads[id] = pad;
        }
    }

    void Mark()
    {
        foreach (var (id, pad) in pads) SuiteKit.Edge(pad, id == control ? "ink" : null);
    }

    static string Glyph(SuiteCellKind kind) => kind switch
    {
        SuiteCellKind.Open or SuiteCellKind.FillApp => "\uECAA",
        SuiteCellKind.AppAction => "\uE945",
        _ => "\uEA80",
    };

    static string Describe(SuiteCell cell)
    {
        var app = Tray.AppName(cell.App);
        return cell.Kind switch
        {
            SuiteCellKind.Open => Loc.F("Abrir {0}", app),
            SuiteCellKind.FillApp => Loc.F("Abrir {0} (relleno)", app),
            SuiteCellKind.AppAction => $"{app}: {cell.Detail}",
            SuiteCellKind.Look => Loc.F("Escena {0} de {1}", cell.Detail, app),
            _ => Loc.F("Escena favorita de {0} (relleno)", string.Join(", ", cell.App.Split(", ").Select(Tray.AppName))),
        };
    }

    static Brush Fill(SuiteCell cell) => cell.Color.Length > 0 ? ThemeService.NewBrush(SuiteKit.Named(cell.Color)) : cell.Kind switch
    {
        SuiteCellKind.Open or SuiteCellKind.FillApp => ThemeService.Current.Brush("accent"),
        SuiteCellKind.AppAction => ThemeService.NewBrush(SuiteKit.Named("white")),
        _ => ThemeService.NewBrush(SuiteKit.Named("yellow")),
    };

    // ---------- The inspector ----------

    void DrawInspector()
    {
        inspector.Children.Clear();
        if (page is not { } current) return;
        if (control is { } id)
        {
            inspector.Children.Add(SectionHeader.Build(Loc.F("Control {0}", id)));
            var mapping = current.Mapping(id);
            inspector.Children.Add(SuiteKit.Choice(Loc.T("Acción"),
            [
                ("", Loc.T("Nada (o relleno)")), (nameof(SuiteAction.Open), Loc.T("Abrir una app")),
                (nameof(SuiteAction.AppAction), Loc.T("Acción de una app")), (nameof(SuiteAction.Look), Loc.T("Escena de luces")),
            ], mapping?.Action.ToString() ?? "", chosen =>
            {
                if (page is null) return;
                Edit(page.With(id, Enum.TryParse<SuiteAction>(chosen, out var action)
                    ? new SuiteMapping(id, action, mapping?.App is { Length: > 0 } app ? app : installed.Keys.Order(StringComparer.Ordinal).FirstOrDefault() ?? "") : null), true);
            }));
            if (mapping is not null) Fields(id, mapping);
        }
        else inspector.Children.Add(SuiteKit.Caption(Loc.T("Elige un control para asignarle una acción.")));
        inspector.Children.Add(UI.Rule());
        Fills(current);
    }

    void Fields(string id, SuiteMapping mapping)
    {
        // Each field changes the mapping as it is then, not as it was when the field was drawn.
        void Change(Func<SuiteMapping, SuiteMapping> change, bool fields = false)
        {
            if (page?.Mapping(id) is { } now) Edit(change(now), fields);
        }
        var apps = installed.Keys.Append(mapping.App).Where(app => app.Length > 0).Distinct().Order(StringComparer.Ordinal)
            .Select(app => (app, installed.ContainsKey(app) ? Tray.AppName(app) : $"{Tray.AppName(app)} · {Loc.T("sin instalar")}")).ToList();
        inspector.Children.Add(SuiteKit.Choice(Loc.T("App"), apps, mapping.App, app => Change(now => now with { App = app }, true)));
        if (!installed.ContainsKey(mapping.App))
            inspector.Children.Add(SuiteKit.Note("\uE7BA", Loc.T("Esta app no está registrada en installed/: el agente no la puede abrir y el control queda apagado."), "warning"));
        switch (mapping.Action)
        {
            case SuiteAction.Open:
                inspector.Children.Add(SuiteKit.Line(Loc.T("URL de una vista (opcional)"), mapping.Url, text => Change(now => now with { Url = text.Trim() }),
                    Loc.T("Una URL con el esquema propio de la app, si tiene uno. Vacío abre su Inicio.")));
                inspector.Children.Add(SuiteKit.Line(Loc.T("Atajo de teclado (opcional)"), mapping.Keys, text => Change(now => now with { Keys = text.Trim() }),
                    Loc.T("Por ejemplo cmd+shift+k. El agente lo manda con la app al frente; en Windows, «cmd» es Ctrl.")));
                break;
            case SuiteAction.AppAction:
                inspector.Children.Add(SuiteKit.Line(Loc.T("Acción del catálogo"), mapping.AppAction, text => Change(now => now with { AppAction = text.Trim() }),
                    Loc.T("Por ejemplo recording.toggle o notes.capture")));
                inspector.Children.Add(SuiteKit.Line(Loc.T("Argumento (opcional)"), mapping.Argument, text => Change(now => now with { Argument = text.Trim() })));
                break;
            default:
                inspector.Children.Add(SuiteKit.Line(Loc.T("Id de la escena"), mapping.Look, text => Change(now => now with { Look = text.Trim() })));
                break;
        }
        inspector.Children.Add(SuiteKit.Choice(Loc.T("Color"),
            [("", mapping.Action == SuiteAction.Open ? Loc.T("El de la app") : Loc.T("Por omisión")), .. SuitePage.Colors.Select(color => (color, SuiteKit.ColorName(color)))],
            mapping.Color, color => Change(now => now with { Color = color })));
    }

    void Fills(SuitePage current)
    {
        inspector.Children.Add(SectionHeader.Build(Loc.T("Relleno automático")));
        inspector.Children.Add(SuiteKit.Caption(Loc.T("Llena los controles libres de la lista, en orden. Lo puesto a mano va primero.")));
        for (var i = 0; i < current.Fills.Count; i++)
        {
            var index = i;
            var fill = current.Fills[i];
            void Change(Func<SuiteFill, SuiteFill> change, bool fields = false)
            {
                if (page is not null && index < page.Fills.Count) Edit(page.WithFill(index, change(page.Fills[index])), fields);
            }
            var remove = LibraryKit.IconButton("\uE738", Loc.T("Quitar el relleno"), () => { if (page is not null) Edit(page.WithFill(index, null), true); });
            inspector.Children.Add(UI.Columns((UI.Text(fill.With == "apps" ? Loc.T("Apps instaladas") : Loc.T("Escenas favoritas"), TextRole.Body, 13), Rest), (remove, GridLength.Auto)));
            inspector.Children.Add(SuiteKit.Line(Loc.T("Controles"), string.Join(", ", fill.Controls), text => Change(now => now with { Controls = List(text) })));
            if (fill.With == "looks")
                inspector.Children.Add(SuiteKit.Line(Loc.T("De las apps"), string.Join(", ", fill.From), text => Change(now => now with { From = List(text) })));
            else Order(fill, change => Change(change, true));
        }
        inspector.Children.Add(UI.Row(Space.S8,
            UI.Button(Loc.T("Apps instaladas"), () => Add(new SuiteFill("apps", [], [], [])), glyph: Glyphs.Add),
            UI.Button(Loc.T("Escenas"), () => Add(new SuiteFill("looks", ["nuun"], [], [])), glyph: Glyphs.Add)));

        void Add(SuiteFill fill) { if (page is not null) Edit(page.WithFill(page.Fills.Count, fill), true); }
    }

    /// <summary>The order of the installed apps; one that is not in it goes after, alphabetically.</summary>
    void Order(SuiteFill fill, Action<Func<SuiteFill, SuiteFill>> change)
    {
        inspector.Children.Add(SuiteKit.Caption(Loc.T("Orden de las apps. Las que no están en la lista van después, en orden alfabético.")));
        for (var i = 0; i < fill.Order.Count; i++)
        {
            var (app, at) = (fill.Order[i], i);
            var name = Tray.AppName(app);
            var label = UI.Text(installed.ContainsKey(app) ? name : $"{name} · {Loc.T("sin instalar")}", installed.ContainsKey(app) ? TextRole.Body : TextRole.Muted, 13);
            var up = LibraryKit.IconButton("\uE70E", Loc.F("Subir {0}", name), () => change(now => now with { Order = Moved(now.Order, app, -1) }));
            up.IsEnabled = at > 0;
            var down = LibraryKit.IconButton("\uE70D", Loc.F("Bajar {0}", name), () => change(now => now with { Order = Moved(now.Order, app, 1) }));
            down.IsEnabled = at < fill.Order.Count - 1;
            var remove = LibraryKit.IconButton("\uE738", Loc.F("Quitar {0} del orden", name), () => change(now => now with { Order = [.. now.Order.Where(other => other != app)] }));
            foreach (var button in new[] { up, down, remove }) button.Padding = new Thickness(6, 4, 6, 4);
            inspector.Children.Add(UI.Columns((label, Rest), (UI.Row(Space.S2, up, down, remove), GridLength.Auto)));
        }
        var missing = installed.Keys.Concat(SuitePage.SuiteOrder).Distinct().Except(fill.Order).Order(StringComparer.Ordinal).ToList();
        if (missing.Count == 0) return;
        var add = LibraryKit.MenuButton(Loc.T("Añadir al orden"), Glyphs.Add, Loc.T("Añadir al orden"), flyout =>
        {
            foreach (var app in missing) flyout.Items.Add(LibraryKit.Item(Tray.AppName(app), () => change(now => now with { Order = [.. now.Order, app] })));
        });
        add.HorizontalAlignment = HorizontalAlignment.Left;
        inspector.Children.Add(add);
    }

    static List<string> Moved(IReadOnlyList<string> order, string app, int by)
    {
        var list = order.ToList();
        var from = list.IndexOf(app);
        if (from < 0 || from + by < 0 || from + by >= list.Count) return list;
        list.RemoveAt(from);
        list.Insert(from + by, app);
        return list;
    }

    static List<string> List(string text) => [.. text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)];
}
