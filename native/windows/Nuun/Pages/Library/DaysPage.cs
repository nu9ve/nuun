using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Engine;
using Nuun.Core.Ingest;
using Nuun.Core.Library;
using Nuun.Core.Localization;
using Nuun.Core.Shell;
using Nuun.Pages.Ingest;
using Nuun.Ui;
using Windows.System;
using Rectangle = Microsoft.UI.Xaml.Shapes.Rectangle;

namespace Nuun.Pages.Library;

/// <summary>
/// Biblioteca → Jornadas (DaysView.swift, docs/features/day-and-search.md §1): what was recorded in one outing, together, on a
/// timeline by source. Opening it reads the catalog and the notes, never a disk. A project is assigned only to what is not
/// backed up yet.
/// </summary>
public static class DaysPage
{
    static readonly DaysStore store = new();

    public static UIElement Build(AppState state, MainWindow shell) => new DaysView(state, shell, store).Root;

    /// <summary>«Ver en Jornadas» of Lo dicho: the outing that holds a backed-up thing, with its block picked.</summary>
    public static void ShowAsset(MainWindow shell, string id)
    {
        store.Target = id;
        shell.ShowLibrary("days");
    }
}

/// <summary>
/// The page draws by pieces, each only when what it shows changed: a read in the background never moves the list, the
/// timeline, the keyboard or what is being typed.
/// </summary>
sealed class DaysView
{
    const double LaneHeight = 26, LaneGap = 4, LaneName = 78, HourWidth = 62, HoursHeight = 18, TallestTimeline = 270;
    const int OutingsAtOnce = 150;
    static readonly GridLength Rest = new(1, GridUnitType.Star);

    readonly AppState state;
    readonly MainWindow shell;
    readonly DaysStore store;
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer later;

    readonly Border header = new();
    readonly ProgressRing reading = LibraryKit.Spinner();
    readonly StackPanel notices = UI.Column(Space.S8);
    readonly Border body = new();

    // The page with outings.
    readonly Border filters = new();
    readonly StackPanel list = UI.Column(Space.S4);
    readonly TextBlock noTime = UI.Text("", TextRole.Muted, 12);
    readonly Border side = new();
    readonly StackPanel lanes = UI.Column(0);
    readonly ScrollViewer lanesScroll;
    readonly StackPanel timelineHead = UI.Column(0);
    readonly StackPanel legend = UI.Row(Space.S12);
    readonly Border picked = new();
    readonly Border strip = new();
    readonly Grid outings;
    readonly Grid outingView = new() { RowSpacing = Space.S12 };
    ContentControl? assignment;

    readonly Dictionary<string, NuToggle> rows = [];
    readonly Dictionary<string, (Button Tile, Rectangle Ring, string Name)> tiles = [];
    // What each piece shows now.
    string headerDrawn = "", noticesDrawn = "", bodyDrawn = "", listDrawn = "", timelineDrawn = "", pickedDrawn = "", stripDrawn = "";
    int listed = OutingsAtOnce;

    public Grid Root { get; } = new();

    public DaysView(AppState state, MainWindow shell, DaysStore store)
    {
        this.state = state;
        this.shell = shell;
        this.store = store;

        lanesScroll = new ScrollViewer
        {
            Content = lanes, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = TallestTimeline, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        // One tab stop for the timeline, arrows between its blocks; the same for the list of outings.
        foreach (var panel in new[] { lanes, list })
        {
            panel.TabFocusNavigation = KeyboardNavigationMode.Once;
            panel.XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled;
        }
        AutomationProperties.SetName(lanes, Loc.T("Línea de tiempo por fuente"));
        AutomationProperties.SetName(list, Loc.T("Salidas"));
        outings = BuildOutings();
        BuildOuting();

        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, Rest }) Root.RowDefinitions.Add(new RowDefinition { Height = height });
        Root.Children.Add(header);
        Grid.SetRow(notices, 1);
        Root.Children.Add(notices);
        Grid.SetRow(body, 2);
        Root.Children.Add(body);
        Root.SizeChanged += (_, e) =>
        {
            var gutter = WindowLayout.Gutter(e.NewSize.Width);
            Root.Padding = new Thickness(gutter, Space.S8, gutter, Space.S12);
        };
        lanesScroll.SizeChanged += (_, e) => { if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) > 0.5) DrawTimeline(); };
        // The timeline gives way before the detail does; more lanes scroll.
        side.SizeChanged += (_, e) => lanesScroll.MaxHeight = Math.Clamp(e.NewSize.Height * 0.42, 96, TallestTimeline);

        later = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        later.Interval = TimeSpan.FromMilliseconds(150);
        later.IsRepeating = false;
        later.Tick += (_, _) => _ = store.LoadAsync(state);

        Root.Loaded += (_, _) =>
        {
            store.Changed += Draw;
            state.PropertyChanged += OnState;
            shell.Activated += OnActivated;
            ThemeService.Current.Changed += OnTheme;
            Draw();
            _ = store.LoadAsync(state);
        };
        Root.Unloaded += (_, _) =>
        {
            store.Changed -= Draw;
            state.PropertyChanged -= OnState;
            shell.Activated -= OnActivated;
            ThemeService.Current.Changed -= OnTheme;
            later.Stop();
        };
        Draw();
    }

    // ----- When it reads again -----

    void OnState(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // A write, an ingest that ended or a disk that came or went.
            case nameof(AppState.Snapshot):
                store.ForgetMissingPreviews();
                Draw();
                if (!store.Busy) { later.Stop(); later.Start(); }
                break;
            case AppState.IngestChanged or nameof(AppState.Source) or nameof(AppState.Busy):
                Draw();
                _ = store.FollowAsync(state);
                break;
        }
    }

    /// <summary>Another app may have written notes meanwhile, as in the Bandeja.</summary>
    void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated || store.Busy) return;
        later.Stop();
        later.Start();
    }

    /// <summary>The projects' colors come from the skin and the person's color: drawn again with them.</summary>
    void OnTheme(bool skinChanged)
    {
        if (skinChanged) return; // The shell builds the page again.
        timelineDrawn = "";
        DrawTimeline();
    }

    // ----- Drawing -----

    void Draw()
    {
        reading.IsActive = store.Loading || store.Busy || state.DiscoveryLoading;
        reading.Visibility = reading.IsActive ? Visibility.Visible : Visibility.Collapsed;
        DrawHeader();
        DrawNotices();
        var shows = !state.Calls.IsLive ? "none" : store.Page.Outings.Count > 0 ? "outings"
            : store.Loaded ? "empty" : store.Unsupported ? "unsupported" : store.Failed ? "failed" : "loading";
        if (bodyDrawn != shows)
        {
            bodyDrawn = shows;
            body.Child = shows switch
            {
                "none" => EmptyState.Build(Glyphs.Info, LibraryKit.NoEngine),
                "outings" => outings,
                "empty" => EmptyState.Build(Glyphs.Days, Loc.T("Lo que respaldes con fecha y hora aparecerá aquí, por salidas.")),
                "unsupported" => EmptyState.Build(Glyphs.Info, DaysText.Explain("unknown_method") ?? ""),
                "failed" => Failure(),
                _ => EmptyState.Build(Glyphs.Days, Loc.T("Juntando lo que grabaste en cada salida…")),
            };
        }
        if (shows != "outings") return;
        DrawFilters();
        DrawList();
        var outing = store.Outing;
        var place = outing is null ? "nothing" : "outing";
        if ((string?)side.Tag != place)
        {
            side.Tag = place;
            side.Child = outing is null ? EmptyState.Build("\uE71C", Loc.T("Ninguna salida coincide con estos filtros.")) : outingView;
        }
        DrawTimeline();
        DrawPicked();
        DrawStrip();
    }

    StackPanel Failure()
    {
        var empty = EmptyState.Build("\uE7BA", Loc.T("No se pudieron leer las jornadas."));
        var again = UI.Button(Loc.T("Reintentar"), () => { store.Status = ""; _ = store.LoadAsync(state); }, glyph: Glyphs.Refresh);
        again.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Children.Add(again);
        return empty;
    }

    void DrawNotices()
    {
        var unread = state.Draft.SourceKind == "card" ? state.DiscoveryError : "";
        var status = store.Unsupported ? "" : store.Status;
        if (noticesDrawn == status + "\n" + unread) return;
        noticesDrawn = status + "\n" + unread;
        notices.Children.Clear();
        if (status.Length > 0) notices.Children.Add(Banner.Build(BannerTone.Warning, status, () => { store.Status = ""; Draw(); }));
        if (unread.Length > 0)
            notices.Children.Add(Banner.Build(BannerTone.Warning, unread, null, (Loc.T("Reintentar"), () => _ = state.DiscoverAsync())));
        notices.Margin = notices.Children.Count == 0 ? new Thickness(0) : new Thickness(0, 0, 0, Space.S12);
    }

    // ----- The head: undo, and the card -----

    void DrawHeader()
    {
        var read = state.Draft.SourceKind == "card" && state.Source is not null && state.ContentLoaded && state.Draft.Units.Count > 0;
        var unread = state.DiscoveryLoading || state.Maqueta ? [] : state.Cards.Where(card => !read || card.Path != state.Source?.Path).ToList();
        var last = store.Assignments.LastOrDefault();
        var drawn = string.Join("|", read, state.DiscoveryLoading, state.Busy, store.Busy, store.Assignments.Count, last?.Project, state.Source?.Name,
            store.Page.CardAlready, store.Page.CardNoTime, string.Join(",", unread.Select(card => card.Path + card.Name)));
        if (drawn == headerDrawn) return;
        headerDrawn = drawn;
        Detach(reading);
        var actions = new List<UIElement> { reading };
        if (last is not null)
        {
            var undo = UI.Button(Loc.T("Deshacer"), () => _ = store.UndoAsync(state), glyph: "\uE7A7");
            undo.IsEnabled = !store.Busy;
            ToolTipService.SetToolTip(undo, last.Project);
            AutomationProperties.SetHelpText(undo, last.Project);
            actions.Add(undo);
        }
        if (state.DiscoveryLoading && state.Source is { } now)
        {
            var line = OneLine(UI.Text(Loc.F("Leyendo {0}…", now.Name), TextRole.Muted, 13));
            line.MaxWidth = 200;
            line.VerticalAlignment = VerticalAlignment.Center;
            actions.Add(line);
        }
        else if (read)
        {
            var help = new List<string> { Loc.F("Abre {0} en Ingreso con el proyecto de cada bloque", state.Source!.Name) };
            if (store.Page.CardAlready > 0) help.Add(Loc.F("{0} ya están en el respaldo y no se repiten aquí", store.Page.CardAlready));
            if (store.Page.CardNoTime > 0) help.Add(Loc.F("{0} sin hora no aparecen aquí", store.Page.CardNoTime));
            actions.Add(CardButton(Loc.T("Preparar en Ingreso"), string.Join("\n", help), () => PrepareCard([])));
        }
        if (unread.Count > 0)
        {
            var help = Loc.T("Suma sus clips a la línea de tiempo; no copia ni borra nada");
            if (unread.Count == 1) actions.Add(CardButton(Loc.F("Leer {0}", unread[0].Name), help, () => state.ReadCardForDays(unread[0])));
            else
            {
                var menu = LibraryKit.MenuButton(Loc.T("Leer una tarjeta"), Glyphs.Ingest, Loc.T("Leer una tarjeta"), flyout =>
                {
                    foreach (var card in unread) flyout.Items.Add(LibraryKit.Item(card.Name, () => state.ReadCardForDays(card), Glyphs.Ingest));
                });
                menu.IsEnabled = !state.Busy;
                ToolTipService.SetToolTip(menu, help);
                AutomationProperties.SetHelpText(menu, help);
                actions.Add(menu);
            }
        }
        header.Child = PageHeader.Build(Loc.T("Jornadas"), Loc.T("Lo que grabaste en cada salida, junto"), [.. actions]);
    }

    NuButton CardButton(string text, string help, Action click)
    {
        var button = UI.Button(text, click, glyph: Glyphs.Ingest);
        // A card may have any name: it never pushes the title out.
        if (button.Content is StackPanel { Children: [_, TextBlock label] }) { label.MaxWidth = 170; OneLine(label); }
        button.IsEnabled = !state.Busy;
        ToolTipService.SetToolTip(button, help);
        AutomationProperties.SetHelpText(button, help);
        return button;
    }

    /// <summary>The whole card goes to Ingreso, with <paramref name="ids"/> selected there; each clip already has its project.</summary>
    void PrepareCard(IReadOnlyCollection<string> ids)
    {
        if (state.Busy) return;
        state.GoTo(IngestStage.Content);
        state.Draft.ClearFilters();
        state.Draft.Selection.UnionWith(ids);
        shell.Navigate("ingest");
    }

    // ----- The outings -----

    Grid BuildOutings()
    {
        var inside = new Grid { RowSpacing = Space.S8 };
        foreach (var height in new[] { GridLength.Auto, Rest, GridLength.Auto }) inside.RowDefinitions.Add(new RowDefinition { Height = height });
        inside.Children.Add(filters);
        var scroll = new ScrollViewer
        {
            // The bar never covers the rows.
            Content = list, Padding = new Thickness(0, 0, Space.S8, 0), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        Grid.SetRow(scroll, 1);
        inside.Children.Add(scroll);
        var help = Loc.T("La cámara no la guardó, así que no se colocan en ninguna salida. Están en Archivos.");
        ToolTipService.SetToolTip(noTime, help);
        AutomationProperties.SetHelpText(noTime, help);
        Grid.SetRow(noTime, 2);
        inside.Children.Add(noTime);
        return UI.Columns((UI.Surface(SurfaceKind.Panel, inside, Space.S8), new GridLength(236)), (side, Rest));
    }

    void DrawFilters()
    {
        var projects = store.Page.Projects;
        var drawn = store.WaitingOnly + "|" + store.Project + "|" + (projects.Count > 0);
        if (filters.Tag as string == drawn) return;
        filters.Tag = drawn;
        var column = UI.Column(Space.S4, LibraryKit.Segmented(Loc.T("Salidas"), [("", Loc.T("Todas")), ("waiting", Loc.T("Sin proyecto"))],
            store.WaitingOnly ? "waiting" : "", key => { listed = OutingsAtOnce; store.Filter(key.Length > 0, store.Project); }));
        if (projects.Count > 0 || store.Project.Length > 0)
        {
            var name = store.Project.Length == 0 ? Loc.T("Todos los proyectos") : store.Project;
            var menu = LibraryKit.MenuButton(name, Glyphs.Folder, Loc.T("Filtrar por proyecto"), flyout =>
            {
                void Only(string project) { listed = OutingsAtOnce; store.Filter(store.WaitingOnly, project); }
                flyout.Items.Add(LibraryKit.Item(Loc.T("Todos los proyectos"), () => Only("")));
                flyout.Items.Add(new MenuFlyoutSeparator());
                foreach (var project in store.Page.Projects) flyout.Items.Add(LibraryKit.Item(project, () => Only(project)));
            });
            if (menu.Content is StackPanel { Children: [_, TextBlock label] }) { label.MaxWidth = 120; OneLine(label); }
            AutomationProperties.SetName(menu, Loc.T("Filtrar por proyecto") + ": " + name);
            ToolTipService.SetToolTip(menu, store.Project.Length == 0 ? Loc.T("Filtrar por proyecto") : store.Project);
            column.Children.Add(UI.Row(Space.S4, menu,
                store.Project.Length == 0 ? null : LibraryKit.IconButton(Glyphs.Cancel, Loc.T("Quitar el filtro"), () => store.Filter(store.WaitingOnly, ""))));
        }
        filters.Child = column;
    }

    void DrawList()
    {
        noTime.Visibility = store.Page.NoTime > 0 ? Visibility.Visible : Visibility.Collapsed;
        noTime.Text = Loc.Count(store.Page.NoTime, "{0} archivo respaldado no dice su hora", "{0} archivos respaldados no dicen su hora");
        var shown = store.Shown;
        var now = store.Outing?.Id;
        // The one in view is always among the rows, however far back it is.
        while (listed < shown.Count && now is not null && !shown.Take(listed).Any(outing => outing.Id == now)) listed += OutingsAtOnce;
        var drawn = listed + "|" + store.WaitingOnly + "|" + store.Project + "|" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(store.Page);
        if (drawn != listDrawn)
        {
            listDrawn = drawn;
            SuiteKit.KeepingFocus(list, () =>
            {
                list.Children.Clear();
                rows.Clear();
                foreach (var outing in shown.Take(listed)) list.Children.Add(rows[outing.Id] = Row(outing));
                if (shown.Count <= listed) return;
                list.Children.Add(Link(Loc.T("Mostrar salidas anteriores"), () => { listed += OutingsAtOnce; DrawList(); }));
            });
        }
        foreach (var (id, row) in rows) row.IsChecked = id == now;
        // Another page asked for it: it may be far down the list.
        if (store.TakeFar() is { } far && rows.TryGetValue(far, out var asked)) list.DispatcherQueue.TryEnqueue(() => asked.StartBringIntoView());
    }

    NuToggle Row(DayOuting outing)
    {
        var day = OneLine(new TextBlock { Text = DaysText.Day(outing.Start), FontWeight = FontWeights.SemiBold, FontSize = 13 });
        var marks = UI.Row(Space.S4);
        var said = new List<string> { DaysText.Day(outing.Start), DaysText.Hours(outing.Start, outing.End) };
        said.AddRange(outing.Sources.Select(DaysText.Source));
        said.AddRange(outing.Projects);
        if (outing.HasCard) { marks.Children.Add(Mark(UI.Icon(Glyphs.Ingest, 12, "muted"), Loc.T("Con clips de la tarjeta"))); said.Add(Loc.T("Con clips de la tarjeta")); }
        if (outing.Waiting > 0)
        {
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = ThemeService.Current.Brush("warning"), VerticalAlignment = VerticalAlignment.Center };
            marks.Children.Add(Mark(dot, Loc.T("Tiene algo sin proyecto")));
            said.Add(Loc.T("Tiene algo sin proyecto"));
        }
        var hours = OneLine(UI.Text(DaysText.Hours(outing.Start, outing.End), TextRole.Muted, 12));
        var sources = UI.Row(Space.S4);
        foreach (var source in outing.Sources) sources.Children.Add(Mark(UI.Icon(Glyph(source), 12, "muted"), DaysText.Source(source)));
        var content = UI.Column(Space.S2, Ends(day, marks), Ends(hours, sources));
        if (outing.Projects.Count > 0) content.Children.Add(OneLine(UI.Text(string.Join(", ", outing.Projects), TextRole.Muted, 12)));
        var row = new NuToggle
        {
            Card = true, Content = content, Tag = outing.Id, Padding = new Thickness(8, 6, 8, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(row, string.Join(", ", said));
        // Its own click unchecks it: what is in view stays marked.
        row.Click += (_, _) => { row.IsChecked = true; store.Show(outing); };
        return row;
    }

    // ----- The timeline -----

    void BuildOuting()
    {
        outingView.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        outingView.RowDefinitions.Add(new RowDefinition { Height = Rest });
        var names = new ScrollViewer
        {
            Content = legend, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled, Padding = new Thickness(0, 0, 0, Space.S4),
        };
        outingView.Children.Add(UI.Surface(SurfaceKind.Panel, UI.Column(Space.S8, timelineHead, lanesScroll, names), Space.S12));
        var detail = SuiteKit.Scrolling(UI.Column(Space.S12, picked, strip));
        Grid.SetRow(detail, 1);
        outingView.Children.Add(detail);
        lanes.KeyDown += (_, e) => { if (e.Key == VirtualKey.Escape && store.Picked.Count > 0) { e.Handled = true; store.PickNone(); } };
    }

    void DrawTimeline()
    {
        if (store.Outing is not { } outing || lanesScroll.ActualWidth <= 0) return;
        var drawn = outing.Id + "|" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(outing) + "|" + Math.Round(lanesScroll.ActualWidth);
        if (drawn != timelineDrawn)
        {
            timelineDrawn = drawn;
            DrawTimelineHead(outing);
            DrawLegend(outing);
            SuiteKit.KeepingFocus(lanes, () => DrawLanes(outing));
        }
        foreach (var (id, (tile, ring, name)) in tiles)
        {
            var on = store.Picked.Contains(id);
            ring.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(tile, on ? name + ", " + Loc.T("elegido") : name);
        }
    }

    void DrawTimelineHead(DayOuting outing)
    {
        timelineHead.Children.Clear();
        timelineHead.Children.Add(OneLine(UI.Text(DaysText.LongDay(outing.Start), TextRole.Heading, 15)));
        var hours = OneLine(UI.Text(DaysText.Hours(outing.Start, outing.End), TextRole.Muted, 13));
        timelineHead.Children.Add(Ends(hours, outing.Waiting == 0 ? new Grid()
            : Link(outing.Waiting == 1 ? Loc.T("Elegir el que falta") : Loc.F("Elegir los {0} sin proyecto", outing.Waiting), store.PickWaiting)));
    }

    void DrawLanes(DayOuting outing)
    {
        lanes.Children.Clear();
        tiles.Clear();
        var scale = new DayScale(outing, DaysText.Offset(outing.Start));
        // Half an hour label past the last tick, as the first one has over the names.
        var width = Math.Max(60, lanesScroll.ActualWidth - LaneName - HourWidth / 2);
        lanes.Children.Add(Hours(scale, width));
        foreach (var (source, blocks) in outing.Lanes) lanes.Children.Add(Lane(source, blocks, outing, scale, width));
    }

    static Canvas Hours(DayScale scale, double width)
    {
        // Every hour while they fit; else one of two.
        var every = scale.Ticks.Count > 1 && width / (scale.Ticks.Count - 1) < HourWidth ? 2 : 1;
        var canvas = new Canvas { Width = LaneName + width, Height = HoursHeight, HorizontalAlignment = HorizontalAlignment.Left };
        AutomationProperties.SetAccessibilityView(canvas, AccessibilityView.Raw);
        for (var i = 0; i < scale.Ticks.Count; i += every)
        {
            var hour = OneLine(UI.Text(DaysText.Hour(scale.Ticks[i]), TextRole.Muted, 11));
            hour.Width = HourWidth;
            hour.TextAlignment = TextAlignment.Center;
            AutomationProperties.SetAccessibilityView(hour, AccessibilityView.Raw);
            Canvas.SetLeft(hour, LaneName + scale.Fraction(scale.Ticks[i]) * width - HourWidth / 2);
            canvas.Children.Add(hour);
        }
        return canvas;
    }

    StackPanel Lane(string source, IReadOnlyList<DayBlock> blocks, DayOuting outing, DayScale scale, double width)
    {
        var places = scale.Places(blocks, width);
        var name = UI.Row(Space.S4, UI.Icon(Glyph(source), 12, "muted"), OneLine(UI.Text(DaysText.Source(source), TextRole.Muted, 12)));
        name.Height = LaneHeight;
        name.VerticalAlignment = VerticalAlignment.Top;
        var track = new Canvas
        {
            Width = width, Height = DayScale.Rows(places) * (LaneHeight + LaneGap) - LaneGap, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
        };
        AutomationProperties.SetName(track, DaysText.Source(source));
        foreach (var place in places)
        {
            if (blocks.FirstOrDefault(block => block.Id == place.Id) is not { } block) continue;
            var tile = Tile(block, outing, place.Width);
            Canvas.SetLeft(tile, place.X);
            Canvas.SetTop(tile, place.Row * (LaneHeight + LaneGap));
            track.Children.Add(tile);
        }
        var line = new Grid { Padding = new Thickness(0, 2, 0, 2) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LaneName) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = Rest });
        line.Children.Add(name);
        Grid.SetColumn(track, 1);
        line.Children.Add(track);
        return UI.Column(0, new Rectangle { Height = 1, Fill = ThemeService.Current.Brush("line") }, line);
    }

    static int? Ink(string project, DayOuting outing)
    {
        // High contrast has the system's colors only; the names are written everywhere.
        if (project.Length == 0 || ThemeService.Current.HighContrast) return null;
        for (var i = 0; i < outing.Projects.Count; i++) if (outing.Projects[i] == project) return i;
        return null;
    }

    static double Corner => Math.Min(4, ThemeService.Current.Roles.Skin.ControlRadius());

    /// <summary>The fill and outline of a project's tile; without a project, a dashed outline: what is missing reads without its color.</summary>
    static Rectangle Swatch(int? ink, bool missing)
    {
        var theme = ThemeService.Current;
        var shape = new Rectangle
        {
            RadiusX = Corner, RadiusY = Corner, StrokeThickness = 1,
            Fill = ink is { } fill ? ThemeService.NewBrush(DayInk.Tile(fill, theme.Roles)) : new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            Stroke = ink is { } edge ? ThemeService.NewBrush(DayInk.Text(edge, theme.Roles), 0.55)
                : theme.HighContrast ? theme.Brush("ink") : ThemeService.NewBrush(theme.Roles.Ink, 0.8),
        };
        if (missing) shape.StrokeDashArray = new DoubleCollection { 4, 3 };
        return shape;
    }

    Button Tile(DayBlock block, DayOuting outing, double width)
    {
        var theme = ThemeService.Current;
        var ink = Ink(block.Project, outing);
        var brush = ink is { } index ? ThemeService.NewBrush(DayInk.Text(index, theme.Roles)) : theme.Brush("ink");
        var label = DaysText.Count(block);
        var roomy = width >= (block.Source == "stalker" ? 48 : 68);
        UIElement inside;
        if (roomy || block.Source is not ("note" or "stalker"))
            inside = OneLine(new TextBlock
            {
                Text = roomy ? label : block.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), FontSize = block.Count > 999 && !roomy ? 9 : 12,
                Foreground = brush, FontFamily = theme.UiFont, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(roomy ? 6 : 2, 0, 2, 0),
                HorizontalAlignment = roomy ? HorizontalAlignment.Left : HorizontalAlignment.Center,
            });
        else
        {
            var icon = UI.Icon(Glyph(block.Source), 12);
            icon.Foreground = brush;
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            inside = icon;
        }
        var ring = new Rectangle { RadiusX = Corner, RadiusY = Corner, StrokeThickness = 2.5, Stroke = theme.Brush("accentText"), Visibility = Visibility.Collapsed };
        var content = new Grid { Height = LaneHeight, Width = width };
        content.Children.Add(Swatch(ink, block.Project.Length == 0));
        content.Children.Add(inside);
        content.Children.Add(ring);
        var none = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var tile = new Button
        {
            Content = content, Tag = block.Id, Width = width, Height = LaneHeight, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            BorderThickness = new Thickness(0), Background = none, CornerRadius = new CornerRadius(Corner),
            FocusVisualPrimaryBrush = theme.Brush("ink"), FocusVisualSecondaryBrush = theme.Brush("canvas"),
        };
        // The fill is the project's: passing over it or pressing it does not change it.
        foreach (var pressed in new[] { "PointerOver", "Pressed", "Disabled" }) tile.Resources["ButtonBackground" + pressed] = none;
        var name = string.Join(", ", DaysText.Source(block.Source), DaysText.Hours(block.Start, block.End), label, DaysText.Project(block));
        ToolTipService.SetToolTip(tile, string.Join("\n", new[]
        {
            DaysText.Source(block.Source) + " · " + DaysText.Hours(block.Start, block.End), label + " · " + DaysText.Project(block), block.Title,
        }.Where(line => line.Length > 0)));
        tile.Click += (_, _) => store.Pick(block, Down(VirtualKey.Control) || Down(VirtualKey.Shift));
        // With Ctrl held the button does not hear Space or Enter: the keyboard adds blocks too.
        tile.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Space or VirtualKey.Enter) || !Down(VirtualKey.Control)) return;
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) store.Pick(block, adding: true);
        };
        tiles[block.Id] = (tile, ring, name);
        return tile;
    }

    void DrawLegend(DayOuting outing)
    {
        legend.Children.Clear();
        void Add(int? ink, bool missing, string text)
        {
            var sample = Swatch(ink, missing);
            (sample.Width, sample.Height, sample.RadiusX, sample.RadiusY) = (11, 11, Math.Min(2, Corner), Math.Min(2, Corner));
            if (missing) sample.StrokeDashArray = new DoubleCollection { 3, 2 };
            legend.Children.Add(UI.Row(Space.S4, sample, OneLine(UI.Text(text, TextRole.Muted, 12))));
        }
        foreach (var project in outing.Projects) Add(Ink(project, outing), false, project);
        if (outing.Blocks.Any(block => block.Project.Length == 0)) Add(null, true, Loc.T("Sin proyecto"));
    }

    // ----- What is picked -----

    void DrawPicked()
    {
        if (store.Outing is not { } outing) return;
        var blocks = store.Blocks;
        var drawn = outing.Id + "\n" + string.Join("\n", blocks.Select(b => $"{b.Id}|{b.Count}|{b.Start}|{b.End}|{b.State}|{b.Project}|{b.Suggestion}")) + "\n" + state.Busy;
        var assignable = blocks.Where(block => block.Assignable).ToList();
        if (drawn != pickedDrawn)
        {
            pickedDrawn = drawn;
            var column = UI.Column(Space.S12);
            assignment = null;
            if (blocks.Count == 0) column.Children.Add(UI.Text(Loc.T("Elige un bloque para ver qué tiene. Con Ctrl eliges varios."), TextRole.Muted, 13));
            else
            {
                column.Children.Add(Heading(blocks));
                if (assignable.Count > 0)
                    column.Children.Add(assignment = new ContentControl
                    {
                        Content = Assignment(assignable, blocks, outing), IsTabStop = false, HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    });
                column.Children.Add(Actions(blocks));
            }
            picked.Child = column;
        }
        if (assignment is not null) assignment.IsEnabled = !store.Busy && !(state.Busy && assignable.Any(block => block.State == "card"));
    }

    static StackPanel Heading(IReadOnlyList<DayBlock> blocks)
    {
        if (blocks.Count > 1)
        {
            var what = UI.Text(string.Join(" · ", blocks.Select(block => DaysText.Source(block.Source) + " " + DaysText.Count(block))), TextRole.Muted, 13);
            what.MaxLines = 2;
            what.TextTrimming = TextTrimming.CharacterEllipsis;
            return UI.Column(Space.S4, UI.Text(Loc.F("{0} bloques", blocks.Count), TextRole.Heading, 15), what);
        }
        var block = blocks[0];
        var column = UI.Column(Space.S4, UI.Text(DaysText.Source(block.Source) + " · " + DaysText.Hours(block.Start, block.End), TextRole.Heading, 15),
            UI.Text(string.Join(" · ", new[] { DaysText.Count(block), DaysText.Project(block), DaysText.State(block) }.Where(t => t.Length > 0)), TextRole.Muted, 13));
        if (block.Title.Length > 0)
        {
            var title = UI.Text(block.Title, TextRole.Body, 13);
            title.IsTextSelectionEnabled = true;
            title.MaxLines = 3;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            column.Children.Add(title);
        }
        if (block.Floating) column.Children.Add(UI.Text(Loc.T("Su hora no dice de qué huso es; se toma como la de este equipo."), TextRole.Muted, 12));
        if (block.Source == "stalker" && block.End <= block.Start)
            column.Children.Add(UI.Text(Loc.T("El respaldo no dice cuánto duró; se marca sólo cuándo empezó."), TextRole.Muted, 12));
        return column;
    }

    StackPanel Assignment(IReadOnlyList<DayBlock> assignable, IReadOnlyList<DayBlock> blocks, DayOuting outing)
    {
        var near = DaysText.Suggestion(assignable);
        var column = UI.Column(Space.S8);
        if (near is not null)
        {
            var give = UI.Button(Loc.F("Asignar «{0}»", near.Name), () => _ = AssignAsync(near.Name, near.Country, assignable), prominent: true, glyph: Glyphs.Folder);
            if (give.Content is StackPanel { Children: [_, TextBlock label] }) { label.MaxWidth = 260; OneLine(label); }
            give.HorizontalAlignment = HorizontalAlignment.Left;
            column.Children.Add(give);
            if (assignable.Count == 1) column.Children.Add(UI.Text(DaysText.Why(near), TextRole.Muted, 12));
        }
        var draft = "";
        var assign = UI.Button(Loc.T("Asignar"), () => _ = AssignAsync(draft, "", assignable));
        assign.IsEnabled = false;
        assign.VerticalAlignment = VerticalAlignment.Top;
        var picker = new ProjectPicker(state, "", near is null ? Loc.T("Proyecto") : Loc.T("Otro proyecto"),
            outing.Projects.Concat(state.ContextProjectNames).Distinct().ToList(), chips: 0, showPreview: false,
            onChange: text => { draft = text; assign.IsEnabled = text.Trim().Length > 0; },
            onPick: name => _ = AssignAsync(name, "", assignable), onSubmit: () => _ = AssignAsync(draft, "", assignable));
        var line = UI.Columns((picker.Root, Rest), (assign, GridLength.Auto));
        line.ColumnSpacing = Space.S8;
        line.MaxWidth = 420;
        line.HorizontalAlignment = HorizontalAlignment.Left;
        // Left-aligned it takes its own width; the field needs the room there is.
        column.SizeChanged += (_, e) => line.Width = Math.Min(420, e.NewSize.Width);
        column.Children.Add(line);
        if (assignable.Count < blocks.Count)
            column.Children.Add(UI.Text(Loc.F("Se asigna sólo a {0} de {1}: lo respaldado conserva su proyecto.", assignable.Count, blocks.Count), TextRole.Muted, 12));
        return column;
    }

    async Task AssignAsync(string name, string country, IReadOnlyList<DayBlock> blocks)
    {
        if (name.Trim().Length == 0) return;
        await store.AssignAsync(state, name.Trim(), country, blocks);
        // What was used to assign is gone: the keyboard goes back to the block.
        if (store.Picked.Select(id => tiles.TryGetValue(id, out var found) ? found.Tile : null).FirstOrDefault(tile => tile is not null) is { } next)
            next.Focus(FocusState.Programmatic);
    }

    StackPanel Actions(IReadOnlyList<DayBlock> blocks)
    {
        var row = UI.Row(Space.S8);
        void Add(string text, string glyph, Action click, string? help = null, bool enabled = true)
        {
            var button = UI.Button(text, click, glyph: glyph);
            button.IsEnabled = enabled;
            if (help is not null) { ToolTipService.SetToolTip(button, help); AutomationProperties.SetHelpText(button, help); }
            row.Children.Add(button);
        }
        var assets = blocks.SelectMany(block => block.Assets).ToList();
        var sessions = blocks.SelectMany(block => block.Sessions).ToList();
        var clips = blocks.SelectMany(block => block.Units).ToHashSet();
        if (assets.Count > 0)
            Add(Loc.T("Ver en Archivos"), Glyphs.Library, () =>
            {
                var projects = blocks.Where(block => block.Assets.Count > 0).Select(block => block.Project).Distinct().ToList();
                FilesPage.ShowSelected(shell, projects.Count == 1 ? projects[0] : "", assets);
            }, Loc.T("Quedan seleccionados ahí, para copiarlos o restaurarlos"));
        if (clips.Count > 0)
            Add(Loc.T("Preparar en Ingreso"), Glyphs.Ingest, () => PrepareCard(clips), Loc.T("Abre la tarjeta completa, con estos clips seleccionados"), !state.Busy);
        else if (sessions.Count == 1 && blocks.FirstOrDefault(block => block.Sessions.Count > 0) is { } block)
            Add(Loc.T("Preparar en Ingreso"), Glyphs.Capture, () =>
            {
                if (state.PrepareSession(J.S(sessions[0], "path"), block.Project, block.Country)) shell.Navigate("ingest");
            }, block.Project.Length == 0 ? Loc.T("Primero asígnale un proyecto") : null, !state.Busy && block.Project.Length > 0);
        if (blocks.Any(block => block.Notes.Count > 0)) Add(Loc.T("Abrir la Bandeja"), "\uE7B8", () => shell.ShowLibrary("tray"));
        return row;
    }

    /// <summary>A few pictures: of the session, of the card, or of the backup if its disk is connected.</summary>
    void DrawStrip()
    {
        var blocks = store.Blocks;
        var samples = store.Samples;
        _ = store.LoadPreviewsAsync(state, samples);
        var clips = blocks.SelectMany(block => block.Units).ToHashSet();
        var sessions = blocks.SelectMany(block => block.Sessions).Select(session => J.S(session, "session_id"))
            .Select(id => state.PendingCaptures.FirstOrDefault(capture => string.Equals(J.S(capture, "session_id"), id, StringComparison.OrdinalIgnoreCase)))
            .Where(capture => J.S(capture, "path").Length > 0 && J.S(capture, "preview_path").Length > 0)
            .Select(capture => Path.Combine(J.S(capture, "path"), J.S(capture, "preview_path").Replace('/', '\\')));
        var paths = sessions
            .Concat(clips.Count == 0 ? [] : state.Draft.Units.Where(unit => clips.Contains(unit.Id)).Select(state.Draft.PreviewFile).OfType<string>().Take(8))
            .Concat(samples.Select(id => store.Previews.GetValueOrDefault(id)).OfType<string>()).Distinct().ToList();
        var missing = paths.Count == 0 && samples.Count > 0 && store.PreviewsKnown;
        var drawn = missing + "\n" + string.Join("\n", paths);
        if (drawn == stripDrawn) return;
        stripDrawn = drawn;
        if (paths.Count == 0)
        {
            strip.Child = missing ? UI.Text(Loc.T("Conecta el disco de respaldo para ver sus miniaturas."), TextRole.Muted, 12) : null;
            return;
        }
        var row = UI.Row(Space.S8);
        foreach (var path in paths) row.Children.Add(Thumbnail(path));
        strip.Child = new ScrollViewer
        {
            Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollMode = ScrollMode.Disabled, Padding = new Thickness(0, 0, 0, Space.S12),
        };
    }

    Button Thumbnail(string path)
    {
        var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var frame = new Grid { Width = 128, Height = 72, Background = ThemeService.Current.Brush("raised"), CornerRadius = Space.Control };
        var placeholder = UI.Icon(IngestUnit.IsVideoPath(path) ? "\uE714" : "\uE91B", 18, "muted");
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        frame.Children.Add(placeholder);
        frame.Children.Add(image);
        var button = new Button { Content = frame, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0, BorderThickness = new Thickness(0), CornerRadius = Space.Control };
        var name = Loc.F("Abrir {0}", IngestUnit.FileName(path));
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception error) when (error is Win32Exception or FileNotFoundException) { store.Status = Loc.T("No se pudo abrir ese archivo."); Draw(); }
        };
        _ = LoadAsync();
        return button;

        async Task LoadAsync()
        {
            if (await ThumbnailCache.LoadAsync(path) is not { } bitmap) return;
            image.Source = bitmap;
            placeholder.Visibility = Visibility.Collapsed;
        }
    }

    // ----- Small pieces -----

    static string Glyph(string source) => source switch
    {
        "camera" => "\uE714", "drone" => "\uE709", "360" => "\uE7B3", "audio" => "\uE8D6", "stalker" => Glyphs.Capture, "note" => "\uE70B", _ => "\uE8A5",
    };

    static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    static TextBlock OneLine(TextBlock text)
    {
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        return text;
    }

    /// <summary>One thing on each end of the line; the first gives way.</summary>
    static Grid Ends(FrameworkElement first, FrameworkElement last)
    {
        var line = UI.Columns((first, Rest), (last, GridLength.Auto));
        line.ColumnSpacing = Space.S4;
        return line;
    }

    /// <summary>An icon that says something: its name in a tooltip. The row already says it to Narrator.</summary>
    static Border Mark(UIElement icon, string name)
    {
        var mark = new Border { Child = icon, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(mark, name);
        AutomationProperties.SetAccessibilityView(mark, AccessibilityView.Raw);
        return mark;
    }

    static HyperlinkButton Link(string text, Action click)
    {
        var link = new HyperlinkButton { Content = text, Padding = Space.Pad(0, Space.S2), FontSize = 12 };
        link.Click += (_, _) => click();
        return link;
    }

    /// <summary>An element drawn again under another parent leaves the one it had.</summary>
    static void Detach(FrameworkElement element)
    {
        if (element.Parent is Panel panel) panel.Children.Remove(element);
    }
}
