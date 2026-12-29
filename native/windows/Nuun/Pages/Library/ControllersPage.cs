using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Localization;
using Nuun.Core.Shell;
using Nuun.Core.Suite;
using Nuun.Suite;
using Nuun.Ui;

namespace Nuun.Pages.Library;

/// <summary>
/// Biblioteca → Controladores (Mac `ControllersView`): which app has each control of the person's MIDI devices and where
/// two clash. Every app edits its own map; here only the suite's page and its lights are edited. It fills the window:
/// devices on the left, the chosen one's face in the middle and what is selected on the right.
/// </summary>
public static class ControllersPage
{
    public static UIElement Build(AppState state, MainWindow shell) => new ControllersScreen(shell).Root;
}

sealed class ControllersScreen
{
    const string Device = "device", Conflicts = "conflicts", Page = "page", Lights = "lights";
    /// <summary>The device looked at, kept while nüün is open.</summary>
    static string? lastDevice;

    readonly MainWindow shell;
    readonly string? folder = SuiteServices.Folders.Controllers;
    readonly StackPanel top = new() { Spacing = Space.S8 };
    readonly StackPanel sidebar = new() { Spacing = Space.S4 };
    readonly Border center = new(), inspector = new(), empty = new();
    readonly Grid columns = new() { ColumnSpacing = Space.S12, RowSpacing = Space.S12 };
    readonly DispatcherTimer recordingEnds = new() { Interval = TimeSpan.FromSeconds(5) };
    readonly Dictionary<string, Button> pads = [];
    ControllerOverview overview = ControllerOverview.Empty;
    IReadOnlyList<string> recording = [];
    FolderWatch? maps, signal;
    SuitePageEditor? page;
    SuiteLightsScreen? lights;
    string section = Device;
    string? device = lastDevice, control, app;
    int reads;
    bool read;

    public Grid Root { get; } = new() { RowSpacing = Space.S12 };

    public ControllersScreen(MainWindow shell)
    {
        this.shell = shell;
        Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Root.Children.Add(top);
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(290) });
        columns.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        columns.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0) });
        columns.Children.Add(SuiteKit.Scrolling(sidebar, Space.S8));
        Grid.SetColumn(center, 1);
        columns.Children.Add(center);
        columns.Children.Add(inspector);
        Grid.SetRow(columns, 1);
        Grid.SetRow(empty, 1);
        Root.Children.Add(columns);
        Root.Children.Add(empty);
        AutomationProperties.SetName(sidebar, Loc.T("Aparatos y mapas"));
        Root.SizeChanged += (_, e) =>
        {
            var gutter = WindowLayout.Gutter(e.NewSize.Width);
            Root.Padding = new Thickness(gutter, Space.S8, gutter, Space.S16);
            Fit(e.NewSize.Width);
        };
        recordingEnds.Tick += (_, _) => Reload();
        Root.Loaded += (_, _) => Start();
        Root.Unloaded += (_, _) => { if (!Root.IsLoaded) Stop(); };
        Draw();
    }

    /// <summary>In a narrow window the inspector goes under the face.</summary>
    void Fit(double width)
    {
        var narrow = width < 980;
        var alone = section is Page or Lights;
        inspector.Visibility = alone ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumn(inspector, narrow ? 1 : 2);
        Grid.SetRow(inspector, narrow ? 1 : 0);
        columns.RowDefinitions[1].Height = narrow && !alone ? new GridLength(200) : new GridLength(0);
        columns.RowSpacing = narrow && !alone ? Space.S12 : 0;
        columns.ColumnDefinitions[2].Width = narrow || alone ? new GridLength(0) : new GridLength(290);
        if (columns.Children[0] is FrameworkElement list) Grid.SetRowSpan(list, 2);
        Grid.SetRowSpan(center, alone ? 2 : 1);
    }

    // ---------- Following the folders ----------

    void Start()
    {
        if (maps is not null || folder is null) return;
        maps = Watch(folder);
        if (SuiteServices.Folders.Recording is { } signals) signal = Watch(signals);
        if (App.Launchpad is { } launchpad) launchpad.Changed += DrawSidebar;
        if (SuiteServices.Offer is { } offer) offer.Changed += DrawTop;
        Reload();
    }

    void Stop()
    {
        recordingEnds.Stop();
        maps?.Dispose();
        signal?.Dispose();
        maps = signal = null;
        if (App.Launchpad is { } launchpad) launchpad.Changed -= DrawSidebar;
        if (SuiteServices.Offer is { } offer) offer.Changed -= DrawTop;
    }

    FolderWatch Watch(string path)
    {
        var watch = new FolderWatch(path, () => Root.DispatcherQueue.TryEnqueue(Reload));
        watch.Start();
        return watch;
    }

    async void Reload()
    {
        if (folder is null || maps is null) return;
        var turn = ++reads;
        var signals = SuiteServices.Folders.Recording;
        var (next, apps) = await Task.Run(() =>
        {
            var now = RecordingSignal.RecordingApps(signals);
            return (ControllerOverview.Build(ControllerMaps.Read(folder), MidiProfile.Bundled, now), now);
        });
        if (turn != reads || maps is null) return;
        overview = next;
        recording = apps;
        read = true;
        // A recorder that dies leaves its signal behind: while something records, look again now and then.
        if (recording.Count > 0) recordingEnds.Start();
        else recordingEnds.Stop();
        if (section == Conflicts && overview.Conflicts.Count == 0) section = Device;
        page?.Refresh();
        Draw();
    }

    // ---------- Drawing ----------

    OverviewDevice? Chosen => overview.Devices.FirstOrDefault(item => item.Id == device) ?? overview.Devices.FirstOrDefault();

    void Go(string next, string? toDevice = null, string? toControl = null)
    {
        section = next;
        if (toDevice is not null && toDevice != Chosen?.Id) app = null;
        if (toDevice is not null) device = lastDevice = toDevice;
        control = toControl;
        Draw();
    }

    void Draw()
    {
        DrawTop();
        var nothing = folder is null || (overview.MapCount == 0 && section is Device or Conflicts);
        columns.Visibility = nothing ? Visibility.Collapsed : Visibility.Visible;
        empty.Visibility = nothing ? Visibility.Visible : Visibility.Collapsed;
        if (nothing) { empty.Child = Nothing(); return; }
        empty.Child = null;
        Fit(Root.ActualWidth > 0 ? Root.ActualWidth : 1180);
        DrawSidebar();
        switch (section)
        {
            // The editors keep what the person was doing: they are made once and stay.
            case Page: Show((page ??= new SuitePageEditor(shell, folder!)).Root); break;
            case Lights: Show((lights ??= new SuiteLightsScreen(shell)).Root); break;
            default:
                center.Child = section == Conflicts ? SuiteKit.Scrolling(ConflictList(overview.Conflicts, true)) : Face();
                DrawInspector();
                break;
        }
    }

    void Show(UIElement editor)
    {
        if (!ReferenceEquals(center.Child, editor)) center.Child = editor;
        inspector.Child = null;
    }

    void DrawTop()
    {
        top.Children.Clear();
        List<UIElement> actions = [];
        if (folder is not null)
        {
            var reveal = UI.Button(Loc.T("Mostrar la carpeta"), () => LibraryKit.Reveal(folder), glyph: Glyphs.Folder);
            reveal.IsEnabled = Directory.Exists(folder);
            actions.Add(reveal);
        }
        top.Children.Add(PageHeader.Build(Loc.T("Controladores"),
            Loc.T("Qué app tiene cada control de tus aparatos MIDI y qué choca entre ellas. Cada app edita su propio mapa; aquí se editan la página y las luces de la suite."),
            [.. actions]));
        if (folder is null)
        {
            top.Children.Add(Banner.Build(BannerTone.Warning, Storage.IsQa
                ? Loc.T("Una prueba sin carpeta propia de controladores no lee los de la persona.")
                : Loc.T("Los mapas de controladores están desactivados: NU9VE_CONTROLLERS_DIR no es una ruta absoluta.")));
            return;
        }
        if (Agent() is not { } missing) return;
        var see = UI.Button(Loc.T("Ver el agente de la suite"), () => shell.OpenSettings("suite"), glyph: Glyphs.Suite);
        top.Children.Add(UI.Columns((Banner.Build(BannerTone.Info, missing), new GridLength(1, GridUnitType.Star)), (see, GridLength.Auto)));
    }

    /// <summary>What the agent lacks to light a device, or null.</summary>
    static string? Agent() =>
        SuiteServices.Link?.Record() is null ? Loc.T("El agente de la suite no corre: los mapas se ven, pero ningún aparato muestra luces ni responde a las apps.")
        : !SuiteServices.Serves("surface_v1") ? Loc.T("El agente de esta máquina es anterior a los controladores: actualízalo en Ajustes → Suite.")
        : null;

    UIElement Nothing()
    {
        var column = UI.Column(Space.S12);
        if (folder is not null)
        {
            if (read) column.Children.Add(EmptyState.Build(Glyphs.Controllers, Loc.T("Cuando una app de la suite guarde su mapa, aparece aquí con sus controles.")));
            column.Children.Add(UI.Surface(SurfaceKind.Panel, LaunchpadToggle(), Space.S12));
            var row = UI.Row(Space.S8,
                UI.Button(Loc.T("Página de la suite"), () => Go(Page), glyph: "\uF0E2"),
                UI.Button(Loc.T("Luces de la suite"), () => Go(Lights), glyph: "\uEA80"));
            column.Children.Add(row);
        }
        return new ScrollViewer { Content = column, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    }

    void DrawSidebar()
    {
        if (columns.Visibility == Visibility.Collapsed)
        {
            if (folder is not null) empty.Child = Nothing();
            return;
        }
        SuiteKit.KeepingFocus(sidebar, () =>
        {
            sidebar.Children.Clear();
            var clashes = overview.Conflicts.Count;
            var conflicts = SuiteKit.Row(clashes == 0 ? "\uE73E" : "\uE7BA", clashes == 0 ? Loc.T("Sin conflictos") : Loc.T("Conflictos"), null,
                section == Conflicts, Conflicts, () => Go(Conflicts), clashes == 0 ? null : UI.Badge(clashes.ToString(), SurfaceKind.Pill), clashes == 0 ? "success" : "warning");
            conflicts.IsEnabled = clashes > 0;
            sidebar.Children.Add(conflicts);
            sidebar.Children.Add(SuiteKit.Row("\uF0E2", Loc.T("Página de la suite"), null, section == Page, Page, () => Go(Page)));
            sidebar.Children.Add(SuiteKit.Row("\uEA80", Loc.T("Luces de la suite"), null, section == Lights, Lights, () => Go(Lights)));
            if (recording.Count > 0)
                sidebar.Children.Add(SuiteKit.Note(Glyphs.Capture, Loc.F("Graba ahora: {0}", string.Join(", ", recording.Select(Name))), "danger"));
            sidebar.Children.Add(UI.Rule());
            foreach (var person in overview.People)
            {
                sidebar.Children.Add(SuiteKit.Label(person.Id == "_" ? Loc.T("Sin perfil de persona") : Loc.F("Perfil {0}", person.Id)));
                if (person.Devices.Count == 0) sidebar.Children.Add(SuiteKit.Caption(Loc.T("Ningún aparato en estos mapas.")));
                foreach (var item in person.Devices)
                {
                    var count = overview.ConflictsOf(item).Count();
                    UIElement? warning = null;
                    if (count > 0)
                    {
                        var icon = UI.Icon("\uE7BA", 14, "warning");
                        ToolTipService.SetToolTip(icon, Loc.F("{0} conflictos", count));
                        warning = icon;
                    }
                    var id = item.Id;
                    sidebar.Children.Add(SuiteKit.Row(Glyphs.Controllers, item.Title, string.Join(", ", item.Apps.Select(Name)),
                        section == Device && id == Chosen?.Id, "device:" + id, () => Go(Device, id), warning));
                }
            }
            sidebar.Children.Add(UI.Rule());
            sidebar.Children.Add(LaunchpadToggle());
        });
    }

    /// <summary>nüün's one map: «Poner al día» on Pad 1·8.</summary>
    static StackPanel LaunchpadToggle()
    {
        var launchpad = App.Launchpad;
        var column = UI.Column(Space.S4);
        var toggle = SuiteKit.Check(Loc.T("«Poner al día» en el Launchpad (Pad 1·8)"), launchpad?.Enabled == true, on => App.Launchpad?.SetEnabled(on));
        toggle.Tag = "launchpad";
        toggle.IsEnabled = launchpad is { Problem: null };
        column.Children.Add(toggle);
        column.Children.Add(SuiteKit.Caption(Loc.T("Pad 1·8 abre «Poner al día». Con una pantalla abierta, abajo a la derecha (verde) da el paso siguiente y abajo a la izquierda (rojo) vuelve, cierra o pausa.")));
        column.Children.Add(launchpad is null ? SuiteKit.Caption(Loc.T("Esta sesión de prueba no tiene un agente propio al que pedir los botones."))
            : launchpad.Problem is { } problem ? SuiteKit.Note("\uE7BA", problem, "warning") : SuiteKit.Caption(launchpad.Status()));
        return column;
    }

    static string Name(string app) => Core.Library.Tray.AppName(app);

    // ---------- The face ----------

    UIElement Face()
    {
        pads.Clear();
        if (Chosen is not { } item) return SuiteKit.Scrolling(SuiteKit.Caption(Loc.T("Ningún aparato en estos mapas.")));
        var title = UI.Column(0, UI.Text(item.Title, TextRole.Heading, 15), SuiteKit.Caption(Loc.F("Puerto «{0}»", item.Match)));
        var filter = SuiteKit.Choice(Loc.T("App"), [("", Loc.T("Todas las apps")), .. item.Apps.Select(name => (name, Name(name)))], app ?? "", chosen =>
        {
            app = chosen.Length > 0 ? chosen : null;
            center.Child = Face();
        });
        filter.Header = null;
        ToolTipService.SetToolTip(filter, Loc.T("Ilumina sólo los controles de una app"));
        var head = UI.Columns((title, new GridLength(1, GridUnitType.Star)), (filter, GridLength.Auto));
        var layout = new Grid { RowSpacing = Space.S12 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.Children.Add(head);
        FrameworkElement body = item.HasFace ? Pads(item)
            : new ScrollViewer { Content = UsedControls(item), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(body, 1);
        layout.Children.Add(body);
        if (item.HasFace)
        {
            var legend = Legend(item);
            Grid.SetRow(legend, 2);
            layout.Children.Add(legend);
        }
        return UI.Surface(SurfaceKind.Panel, layout, Space.S12);
    }

    /// <summary>The device as it is, with the biggest squares its place lets it have.</summary>
    Grid Pads(OverviewDevice item)
    {
        var (columnCount, rowCount) = item.Layout!.Value;
        var place = new Grid();
        AutomationProperties.SetName(place, Loc.F("Cara de {0}", item.Title));
        var drawn = 0.0;
        place.SizeChanged += (_, e) =>
        {
            const double gap = 4;
            var side = Math.Floor(Math.Clamp(Math.Min((e.NewSize.Width - gap * (columnCount - 1)) / columnCount, (e.NewSize.Height - gap * (rowCount - 1)) / rowCount), 16, 64));
            if (side == drawn) return;
            drawn = side;
            var grid = new Grid { ColumnSpacing = gap, RowSpacing = gap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            for (var i = 0; i < columnCount; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(side) });
            for (var i = 0; i < rowCount; i++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(side) });
            pads.Clear();
            foreach (var each in item.Controls)
            {
                if (each.Grid is not { } cell || cell.Column >= columnCount || cell.Row >= rowCount || pads.ContainsKey(each.Id)) continue;
                var pad = Pad(item, each, side);
                Grid.SetColumn(pad, cell.Column);
                Grid.SetRow(pad, cell.Row);
                grid.Children.Add(pad);
                pads[each.Id] = pad;
            }
            place.Children.Clear();
            // A device bigger than its place, at the smallest square, scrolls.
            place.Children.Add(new ScrollViewer { Content = grid, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Mark(item);
        };
        return place;
    }

    Button Pad(OverviewDevice item, OverviewControl each, double side)
    {
        var apps = each.LiveApps;
        var clash = apps.Count > 1 || (each.IsPage && each.Uses.Count > 0);
        var dim = app is not null && !apps.Contains(app);
        var fill = dim ? Faint(0.4) : clash ? ThemeService.Current.Brush("warning") : apps.Count > 0 ? AppBrush(item, apps[0]) : Faint(1);
        var name = each.Label + (each.IsPage ? " · " + Loc.T("cambio de página") : "") + (apps.Count > 0 ? " · " + string.Join(", ", apps.Select(Name)) : "");
        return SuiteKit.Pad(side, fill, name, false, apps.Count > 1 && !dim ? apps.Count.ToString() : null, null, () =>
        {
            control = each.Id;
            Mark(item);
            DrawInspector();
        });
    }

    static SolidColorBrush Faint(double opacity) => ThemeService.NewBrush(ThemeService.Current.Roles.ByName()["raised"], opacity);

    /// <summary>The edges: the selected control, and the one that changes the page.</summary>
    void Mark(OverviewDevice item)
    {
        foreach (var (id, pad) in pads) SuiteKit.Edge(pad, id == control ? "accent" : item.Control(id)?.IsPage == true ? "ink" : null);
    }

    /// <summary>One colour per app of the device, in its order.</summary>
    static Brush AppBrush(OverviewDevice item, string name)
    {
        var index = Math.Max(0, item.Apps.ToList().IndexOf(name)) % 6;
        return index switch
        {
            0 => ThemeService.Current.Brush("accent"),
            1 => ThemeService.Current.Brush("info"),
            2 => ThemeService.Current.Brush("success"),
            3 => ThemeService.NewBrush(SuiteKit.Named("purple")),
            4 => ThemeService.NewBrush(SuiteKit.Named("cyan")),
            _ => ThemeService.NewBrush(SuiteKit.Named("pink")),
        };
    }

    static FrameworkElement Legend(OverviewDevice item)
    {
        static Border Sample(Brush? fill) => new()
        {
            Width = 12, Height = 12, CornerRadius = new CornerRadius(3), Background = fill,
            BorderThickness = new Thickness(fill is null ? 2 : 0), BorderBrush = ThemeService.Current.Brush("ink"),
        };
        var row = UI.Row(Space.S12);
        foreach (var name in item.Apps) row.Children.Add(UI.Row(Space.S4, Sample(AppBrush(item, name)), SuiteKit.Caption(Name(name))));
        row.Children.Add(UI.Row(Space.S4, Sample(ThemeService.Current.Brush("warning")), SuiteKit.Caption(Loc.T("Varias apps"))));
        row.Children.Add(UI.Row(Space.S4, Sample(null), SuiteKit.Caption(Loc.T("Cambio de página"))));
        return new ScrollViewer
        {
            Content = row, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
    }

    /// <summary>A device nobody can draw: its used controls, to pick from.</summary>
    StackPanel UsedControls(OverviewDevice item)
    {
        var column = UI.Column(Space.S4);
        var used = item.Controls.Where(each => each.Uses.Count > 0 || each.Zones.Count > 0).ToList();
        if (used.Count == 0) column.Children.Add(SuiteKit.Caption(Loc.T("Ninguna app asigna controles de este aparato.")));
        foreach (var each in used)
        {
            var id = each.Id;
            column.Children.Add(SuiteKit.Row("\uE9E9", each.Label, string.Join(", ", each.Uses.Select(use => use.App).Concat(each.Zones).Distinct().Order(StringComparer.Ordinal).Select(Name)),
                control == id, "control:" + id, () => { control = id; center.Child = Face(); DrawInspector(); }));
        }
        return column;
    }

    // ---------- The inspector ----------

    void DrawInspector() => inspector.Child = SuiteKit.Scrolling(
        section == Conflicts || Chosen is not { } item ? SuiteKit.Caption(Loc.T("Elige un conflicto para ir a su aparato y su control."))
        : item.Control(control) is { } each ? AboutControl(item, each) : AboutDevice(item));

    StackPanel AboutDevice(OverviewDevice item)
    {
        var column = UI.Column(Space.S8, SuiteKit.Label(Loc.T("Aparato")),
            SuiteKit.Fact(Loc.T("Modelo"), item.Model ?? Loc.T("Sin perfil conocido")),
            SuiteKit.Fact(Loc.T("Puerto"), item.Match),
            SuiteKit.Fact(Loc.T("Perfil"), item.Person == "_" ? Loc.T("Sin perfil de persona") : item.Person),
            item.PageControl is { } change ? SuiteKit.Fact(Loc.T("Cambio de página"), item.Control(change)?.Label ?? change) : SuiteKit.Caption(Loc.T("Sin control de página")));
        var clashes = overview.ConflictsOf(item).Count();
        if (clashes > 0) column.Children.Add(SuiteKit.Note("\uE7BA", Loc.F("{0} conflictos en este aparato", clashes), "warning"));
        column.Children.Add(UI.Rule());
        column.Children.Add(SuiteKit.Label(Loc.T("Por app")));
        foreach (var name in item.Apps)
        {
            var used = item.Controls.Count(each => each.Uses.Any(use => use.App == name) || each.Zones.Contains(name));
            var off = item.Controls.Any(each => each.Uses.Any(use => use.App == name && use.Disabled));
            var dot = new Border { Width = 10, Height = 10, CornerRadius = new CornerRadius(3), Background = AppBrush(item, name), VerticalAlignment = VerticalAlignment.Center };
            var row = UI.Columns((dot, GridLength.Auto), (UI.Text(Name(name), TextRole.Body, 13), new GridLength(1, GridUnitType.Star)),
                (SuiteKit.Caption(Loc.F("{0} controles", used) + (off ? " · " + Loc.T("apagado") : "")), GridLength.Auto));
            row.ColumnSpacing = Space.S8;
            column.Children.Add(row);
        }
        column.Children.Add(SuiteKit.Caption(Loc.T("Elige un control en la cara para ver qué hace cada app con él.")));
        return column;
    }

    StackPanel AboutControl(OverviewDevice item, OverviewControl each)
    {
        var back = LibraryKit.IconButton(Glyphs.Cancel, Loc.T("Volver al aparato"), () => { control = null; Mark(item); if (!item.HasFace) center.Child = Face(); DrawInspector(); });
        var column = UI.Column(Space.S8, UI.Columns((SuiteKit.Label(Loc.T("Control")), new GridLength(1, GridUnitType.Star)), (back, GridLength.Auto)),
            UI.Text(each.Label, TextRole.Heading, 15));
        if (each.IsPage) column.Children.Add(SuiteKit.Note("\uE7C4", Loc.T("Cambio de página de la suite"), "muted"));
        if (each.Uses.Count == 0 && each.Zones.Count == 0) column.Children.Add(SuiteKit.Caption(Loc.T("Libre: ninguna app lo usa.")));
        foreach (var use in each.Uses)
        {
            var action = SuiteKit.Caption(use.Argument is { } argument ? $"{use.Action} ({argument})" : use.Action);
            action.IsTextSelectionEnabled = true;
            var when = string.Join(" · ", new[] { use.WhileRecording ? Loc.T("al grabar") : "", use.Disabled ? Loc.T("mapa apagado") : "" }.Where(part => part.Length > 0));
            var block = UI.Column(Space.S2, UI.Text(Name(use.App), TextRole.Body, 13), action, when.Length > 0 ? SuiteKit.Caption(when) : null);
            if (use.Disabled) block.Opacity = 0.7;
            column.Children.Add(block);
        }
        if (each.Zones.Count > 0)
            column.Children.Add(SuiteKit.Note("\uF0E2", Loc.F("Zona de {0}", string.Join(", ", each.Zones.Select(Name))), each.Zones.Count > 1 ? "warning" : "muted"));
        var clashes = overview.ConflictsOf(item).Where(clash => clash.Control == each.Id).ToList();
        if (clashes.Count > 0)
        {
            column.Children.Add(UI.Rule());
            column.Children.Add(ConflictList(clashes, false));
        }
        return column;
    }

    // ---------- Conflicts ----------

    /// <param name="goes">Each one takes to its device and control.</param>
    StackPanel ConflictList(IReadOnlyList<OverviewConflict> list, bool goes)
    {
        var column = UI.Column(Space.S8, UI.Text(Loc.T("Conflictos"), TextRole.Heading, 15));
        foreach (var clash in list)
        {
            var (glyph, title) = clash.Kind switch
            {
                ControllerConflictKind.Zone => ("\uF0E2", Loc.T("Dos apps quieren el mismo control como zona")),
                ControllerConflictKind.Reserved => ("\uE7C4", Loc.T("Una acción en el control de cambio de página")),
                ControllerConflictKind.Repeated => ("\uE8EE", Loc.T("Un control repetido en un mapa")),
                _ => ("\uE7BA", Loc.T("Un mapa que no se lee")),
            };
            var detail = string.Join(" · ", new[]
            {
                clash.Person == "_" ? "" : Loc.F("Perfil {0}", clash.Person),
                clash.Device is null ? "" : Loc.F("Aparato «{0}»", clash.Device),
                clash.ControlLabel is null ? "" : Loc.F("Control {0}", clash.ControlLabel),
                string.Join(", ", clash.Apps.Select(Name)),
            }.Where(part => part.Length > 0));
            var winner = clash.Winner switch
            {
                ConflictWinner.RecordingApp => Loc.F("Gana {0}, porque está grabando", Name(clash.WinnerApp ?? "")),
                ConflictWinner.FirstConnected => Loc.T("Gana la que grabe; si ninguna graba, la primera en conectarse"),
                ConflictWinner.PageChange => Loc.T("Gana el cambio de página: el agente ignora esta acción"),
                ConflictWinner.FirstInMap => Loc.T("Gana la primera entrada del mapa"),
                _ => Loc.T("El agente se salta este mapa"),
            };
            var text = UI.Column(Space.S2, UI.Text(title, TextRole.Body, 13), SuiteKit.Caption(detail), UI.Colored(winner, "accentText", 12));
            var icon = UI.Icon(glyph, 16, "warning");
            icon.VerticalAlignment = VerticalAlignment.Top;
            var row = UI.Columns((icon, GridLength.Auto), (text, new GridLength(1, GridUnitType.Star)));
            var target = goes ? overview.Devices.FirstOrDefault(item => item.Person == clash.Person && clash.Device is { } match && ControllerMaps.Overlap(match, item.Match)) : null;
            if (target is null) { column.Children.Add(UI.Surface(SurfaceKind.Card, row, Space.S12)); continue; }
            var card = new NuToggle
            {
                Card = true, Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(Space.S12),
            };
            AutomationProperties.SetName(card, $"{title}. {detail}. {winner}");
            card.Click += (_, _) => Go(Device, target.Id, clash.Control);
            column.Children.Add(card);
        }
        return column;
    }
}
