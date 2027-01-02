using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Engine;
using Nuun.Core.Library;
using Nuun.Core.Localization;
using Nuun.Core.Shell;
using Nuun.Ui;
using Windows.Media.Playback;
using Windows.System;
using Glyphs = Nuun.Ui.Glyphs;

namespace Nuun.Pages.Library;

/// <summary>
/// Biblioteca → Lo dicho (SpeechView.swift, docs/features/day-and-search.md §2): a word or a phrase in the videos Clipper
/// transcribed and in the notes, and the video at that minute. It searches and reads with every disk away; only seeing the
/// video needs its disk, and that disk can always leave.
/// </summary>
public static class SpeechPage
{
    static readonly SpeechStore store = new();

    public static UIElement Build(AppState state, MainWindow shell) => new SpeechView(state, shell, store).Root;
}

/// <summary>
/// The page draws by pieces, each only when what it shows changed: a search in the background never moves the keyboard, the
/// list or the video.
/// </summary>
sealed class SpeechView
{
    const string SearchGlyph = "\uE721";
    const int GroupsAtOnce = 40;
    /// <summary>The results and the video fit side by side; under it, one or the other.</summary>
    const double SideBySide = 760;
    /// <summary>Everything to choose fits next to the search.</summary>
    const double OneRow = 900;
    static readonly GridLength Rest = new(1, GridUnitType.Star);

    readonly AppState state;
    readonly MainWindow shell;
    readonly AppWindow window;
    readonly SpeechStore store;
    readonly Microsoft.UI.Dispatching.DispatcherQueue queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    /// <summary>A short wait while the person types; and another after what may have changed the notes or the disks.</summary>
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer typing, later;

    readonly ProgressRing working = LibraryKit.Spinner();
    readonly NuButton refresh;
    readonly TextBox search;
    readonly StackPanel choices;
    readonly List<(SpeechKind Kind, NuToggle Toggle)> kinds = [];
    readonly NuButton projects;
    readonly TextBlock? projectLabel;
    readonly ComboBox dates;
    readonly StackPanel notices = UI.Column(Space.S8);
    readonly Border body = new();
    readonly TextBlock footer = UI.Text("", TextRole.Muted, 12);

    // Results and what is in view.
    readonly Grid found = new() { ColumnSpacing = Space.S12 };
    readonly NuSurface resultsPane, detailPane;
    readonly StackPanel results = UI.Column(Space.S4);
    readonly Grid detail = new() { RowSpacing = Space.S8 };
    readonly Border screen = new();
    readonly Border head = new();
    readonly ListView lines;
    readonly Grid actions = new() { ColumnSpacing = Space.S8, RowSpacing = Space.S8 };

    sealed class Card(SpeechGroup group, Border place)
    {
        public SpeechGroup Group { get; } = group;
        public Border Place { get; } = place;
        public string Drawn { get; set; } = "";
    }

    /// <summary>A line of the transcript, or of the note.</summary>
    sealed class Row(int id, string text, double? start, IReadOnlyList<SpeechPart>? parts, bool hit)
    {
        public int Id { get; } = id;
        public string Text { get; } = text;
        public double? Start { get; } = start;
        public IReadOnlyList<SpeechPart>? Parts { get; } = parts;
        public bool Hit { get; } = hit;
    }

    readonly Dictionary<string, Card> cards = [];
    List<Row> rows = [];
    MediaPlayerElement? player;

    // What each piece shows now.
    string noticesDrawn = "", bodyDrawn = "", resultsDrawn = "", screenDrawn = "", headDrawn = "", linesDrawn = "", actionsDrawn = "";
    int listed = GroupsAtOnce;
    int? now;
    /// <summary>A line picked in the transcript is already where the person looks.</summary>
    int? pickedHere;
    bool wide = true;
    /// <summary>With room for one only, the video is what shows.</summary>
    bool reading;

    public Grid Root { get; } = new();

    public SpeechView(AppState state, MainWindow shell, SpeechStore store)
    {
        this.state = state;
        this.shell = shell;
        this.store = store;
        window = shell.AppWindow;

        typing = queue.CreateTimer();
        typing.Interval = TimeSpan.FromMilliseconds(220);
        typing.IsRepeating = false;
        typing.Tick += (_, _) => _ = store.SearchAsync(state);
        later = queue.CreateTimer();
        later.Interval = TimeSpan.FromMilliseconds(150);
        later.IsRepeating = false;
        later.Tick += (_, _) => _ = AgainAsync();

        refresh = LibraryKit.IconButton(Glyphs.Refresh, Loc.T("Buscar transcripciones nuevas"), () => _ = store.IndexAsync(state, asked: true));
        search = new TextBox
        {
            PlaceholderText = Loc.T("Palabras, o una frase entre comillas"), Text = store.Filter.Query, MaxLength = 200, IsSpellCheckEnabled = false,
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(search, Loc.T("Lo dicho") + ": " + Loc.T("Palabras, o una frase entre comillas"));
        search.TextChanged += (_, _) => Ask(store.Filter with { Query = search.Text }, typed: true);
        search.PreviewKeyDown += OnSearchKey;

        foreach (var (kind, title) in new[] { (SpeechKind.All, Loc.T("Todo")), (SpeechKind.Video, Loc.T("Videos")), (SpeechKind.Note, Loc.T("Notas")) })
            kinds.Add((kind, UI.Toggle(title, false, () => { Ask(store.Filter with { Kind = kind }); DrawFilters(); })));
        var where = UI.Row(Space.S4, [.. kinds.Select(one => one.Toggle)]);
        AutomationProperties.SetName(where, Loc.T("Dónde buscar"));
        projects = LibraryKit.MenuButton(Loc.T("Proyecto"), Glyphs.Folder, Loc.T("Filtrar por proyecto"), flyout =>
        {
            flyout.Items.Add(LibraryKit.Item(Loc.T("Todos los proyectos"), () => Ask(store.Filter with { Project = "" })));
            flyout.Items.Add(new MenuFlyoutSeparator());
            foreach (var project in store.Page.Projects) flyout.Items.Add(LibraryKit.Item(project, () => Ask(store.Filter with { Project = project })));
        });
        if (projects.Content is StackPanel { Children: [_, TextBlock label] })
        {
            projectLabel = OneLine(label);
            label.MaxWidth = 120;
        }
        dates = new ComboBox { VerticalAlignment = VerticalAlignment.Center };
        foreach (var (_, title) in Spans) dates.Items.Add(title);
        AutomationProperties.SetName(dates, Loc.T("Fecha"));
        dates.SelectionChanged += (_, _) =>
        {
            if (dates.SelectedIndex >= 0) Ask(store.Filter with { Span = Spans[dates.SelectedIndex].Span });
        };
        choices = UI.Row(Space.S8, where, projects, dates);

        results.TabFocusNavigation = KeyboardNavigationMode.Once;
        results.XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled;
        AutomationProperties.SetName(results, Loc.T("Resultados"));
        resultsPane = SuiteKit.Scrolling(results, Space.S8);
        lines = BuildLines();
        detailPane = BuildDetail();
        found.ColumnDefinitions.Add(new ColumnDefinition());
        found.ColumnDefinitions.Add(new ColumnDefinition());
        found.Children.Add(resultsPane);
        found.Children.Add(detailPane);

        var help = Loc.T("Sólo se busca en lo que Clipper ya transcribió. El índice se queda en este PC.");
        ToolTipService.SetToolTip(footer, help);
        AutomationProperties.SetHelpText(footer, help);
        footer.Margin = new Thickness(0, Space.S8, 0, 0);

        var filters = new Grid { ColumnSpacing = Space.S8, Margin = new Thickness(0, 0, 0, Space.S12) };
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = Rest });
        filters.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        filters.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        filters.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        filters.Children.Add(search);
        filters.Children.Add(choices);

        UIElement[] pieces =
        [
            PageHeader.Build(Loc.T("Lo dicho"), Loc.T("Busca lo que dijiste en tus videos y tus notas"), working, refresh), filters, notices, body, footer,
        ];
        foreach (var piece in pieces)
        {
            Grid.SetRow((FrameworkElement)piece, Root.RowDefinitions.Count);
            Root.RowDefinitions.Add(new RowDefinition { Height = ReferenceEquals(piece, body) ? Rest : GridLength.Auto });
            Root.Children.Add(piece);
        }
        Root.SizeChanged += (_, e) => Arrange(e.NewSize.Width);
        Root.KeyDown += OnKey;
        Arrange(SideBySide * 2);

        Root.Loaded += (_, _) =>
        {
            store.Changed += Draw;
            store.Releasing += LetGo;
            state.PropertyChanged += OnState;
            shell.Activated += OnActivated;
            shell.Closed += OnClosed;
            window.Changed += OnWindow;
            FilesPage.DeliveryChanged += OnDelivery;
            store.Enter(this);
            Draw();
            queue.TryEnqueue(() => search.Focus(FocusState.Programmatic));
            _ = OpenAsync();
        };
        Root.Unloaded += (_, _) =>
        {
            typing.Stop();
            later.Stop();
            // Its last notices come here: the video leaves the screen before its file closes.
            store.Leave(this);
            LetGo();
            store.Changed -= Draw;
            store.Releasing -= LetGo;
            state.PropertyChanged -= OnState;
            shell.Activated -= OnActivated;
            shell.Closed -= OnClosed;
            window.Changed -= OnWindow;
            FilesPage.DeliveryChanged -= OnDelivery;
        };
        Draw();

        // Two columns or two rows of choices, whatever the results do.
        void Arrange(double width)
        {
            var gutter = WindowLayout.Gutter(width);
            Root.Padding = new Thickness(gutter, Space.S8, gutter, Space.S12);
            var room = width - 2 * gutter;
            var beside = room >= OneRow;
            Grid.SetColumnSpan(search, beside ? 1 : 2);
            Grid.SetRow(choices, beside ? 0 : 1);
            Grid.SetColumn(choices, beside ? 1 : 0);
            Grid.SetColumnSpan(choices, beside ? 1 : 2);
            choices.Margin = new Thickness(0, beside ? 0 : Space.S8, 0, 0);
            wide = room >= SideBySide;
            found.ColumnDefinitions[0].Width = wide ? new GridLength(room >= 960 ? 340 : 290) : Rest;
            found.ColumnDefinitions[1].Width = wide ? Rest : new GridLength(0);
            found.ColumnSpacing = wide ? Space.S12 : 0;
            Grid.SetColumn(detailPane, wide ? 1 : 0);
            DrawPanes();
        }
    }

    static (SpeechSpan Span, string Title)[] Spans =>
    [
        (SpeechSpan.Always, Loc.T("Cualquier fecha")), (SpeechSpan.Month, Loc.T("Últimos 30 días")),
        (SpeechSpan.Quarter, Loc.T("Últimos 3 meses")), (SpeechSpan.Year, Loc.T("Último año")),
    ];

    // ----- When it reads again -----

    async Task OpenAsync()
    {
        if (!state.Calls.IsLive) return;
        // The words first; new transcripts and the disks to copy to come after.
        await store.SearchAsync(state);
        if (!store.Owns(this)) return;
        _ = store.RecheckAsync(state);
        _ = FilesPage.EnsureReadAsync(state);
        await store.IndexAsync(state);
    }

    async Task AgainAsync()
    {
        await store.SearchAsync(state);
        if (store.Owns(this)) await store.RecheckAsync(state);
    }

    void Later() { later.Stop(); later.Start(); }

    void OnState(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            // A disk that came or went, an ingest that ended, a note.
            case nameof(AppState.Snapshot): Draw(); Later(); break;
            case nameof(AppState.Busy): Draw(); break;
        }
    }

    /// <summary>Another app may have written notes meanwhile, as in the Bandeja.</summary>
    void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState != WindowActivationState.Deactivated) Later();
    }

    /// <summary>In the notification area nobody sees the video: its file closes there too.</summary>
    void OnWindow(AppWindow sender, AppWindowChangedEventArgs e)
    {
        if (e.DidVisibilityChange) store.Hide(state, !sender.IsVisible);
    }

    void OnClosed(object sender, WindowEventArgs e) => store.Leave(this);

    /// <summary>It may come from the list of disks itself, which is about to be drawn again.</summary>
    void OnDelivery() => queue.TryEnqueue(Draw);

    // ----- Asking -----

    void Ask(SpeechFilter filter, bool typed = false)
    {
        if (filter == store.Filter) return;
        store.Filter = filter;
        listed = GroupsAtOnce;
        typing.Stop();
        // Asking something else shows what it finds.
        if (!wide && reading)
        {
            reading = false;
            store.Player?.Pause();
            DrawPanes();
        }
        if (typed) { typing.Start(); return; }
        DrawFilters();
        _ = store.SearchAsync(state);
    }

    void Clear()
    {
        search.Text = "";
        Ask(store.Filter with { Query = "" });
        search.Focus(FocusState.Programmatic);
    }

    /// <summary>The keyboard stays in the search: the arrows go through the results and Enter plays.</summary>
    void OnSearchKey(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Down or VirtualKey.Up when store.Page.Groups.Count > 0:
                e.Handled = true;
                if (store.Step(state, e.Key == VirtualKey.Down ? 1 : -1) is { } group) Bring(group);
                break;
            case VirtualKey.Enter:
                e.Handled = true;
                if (typing.IsRunning)
                {
                    typing.Stop();
                    _ = store.SearchAsync(state);
                }
                else if (store.Selected is not null)
                {
                    Read();
                    store.Play(state);
                }
                break;
            case VirtualKey.Escape when search.Text.Length > 0:
                e.Handled = true;
                Clear();
                break;
        }
    }

    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        // On the whole screen Esc is the video's.
        if (e.Handled || e.Key != VirtualKey.Escape || player is { IsFullWindow: true }) return;
        if (!wide && reading) { e.Handled = true; Back(); }
        else if (store.Filter.Query.Length > 0) { e.Handled = true; Clear(); }
    }

    void Pick(SpeechGroup group, int? line, bool play)
    {
        _ = store.ShowAsync(state, group, line, play);
        Read();
    }

    /// <summary>With room for one, the video takes the place of the results.</summary>
    void Read()
    {
        if (reading) return;
        reading = true;
        if (wide) return;
        DrawPanes();
        // Once it is laid out: collapsed, it takes no focus. The keyboard starts on the line in view, not on the first one.
        queue.TryEnqueue(() =>
        {
            if (rows.Find(row => row.Id == now) is { } here && lines.ContainerFromItem(here) is ListViewItem place) place.Focus(FocusState.Programmatic);
            else lines.Focus(FocusState.Programmatic);
        });
    }

    void Back()
    {
        reading = false;
        store.Player?.Pause();
        DrawPanes();
        if (store.Selected is { } group) Bring(group);
        search.Focus(FocusState.Programmatic);
    }

    /// <summary>After it is drawn, however far down it is.</summary>
    void Bring(SpeechGroup group) => queue.TryEnqueue(() =>
    {
        if (cards.TryGetValue(group.Id, out var card)) card.Place.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    });

    // ----- Drawing -----

    void Draw()
    {
        working.IsActive = store.Loading || store.Indexing;
        working.Visibility = working.IsActive ? Visibility.Visible : Visibility.Collapsed;
        refresh.IsEnabled = state.Calls.IsLive && !store.Indexing;
        DrawFilters();
        DrawNotices();
        DrawFooter();
        var shows = SpeechText.Shows(store.Page, state.Calls.IsLive, store.Loaded, store.Failed, store.Unsupported);
        var says = shows switch
        {
            SpeechShows.NoEngine => LibraryKit.NoEngine,
            SpeechShows.Loading => Loc.T("Leyendo tus transcripciones…"),
            SpeechShows.Unsupported => SpeechText.Explain("unknown_method") ?? "",
            SpeechShows.Failed => store.SearchError,
            SpeechShows.Nothing => SpeechText.Nothing(store.Page, store.Indexing),
            SpeechShows.Ask => Loc.T("Escribe una palabra o una frase que hayas dicho."),
            SpeechShows.NotFound => SpeechText.NotFound(store.Page, store.Filter),
            _ => "",
        };
        var drawn = shows + "|" + says + "|" + (shows == SpeechShows.NotFound && store.Filter.Narrowed);
        if (drawn != bodyDrawn)
        {
            bodyDrawn = drawn;
            body.Child = shows == SpeechShows.Results ? found : Empty(shows, says);
        }
        if (shows != SpeechShows.Results) { reading = false; return; }
        DrawPanes();
        DrawResults();
        DrawDetail();
    }

    StackPanel Empty(SpeechShows shows, string says)
    {
        var empty = EmptyState.Build(shows switch
        {
            SpeechShows.NoEngine or SpeechShows.Unsupported => Glyphs.Info,
            SpeechShows.Failed => "\uE7BA",
            SpeechShows.NotFound when store.Filter.Narrowed => "\uE71C",
            _ => SearchGlyph,
        }, says);
        var action = shows switch
        {
            SpeechShows.Failed => UI.Button(Loc.T("Reintentar"), () => _ = store.SearchAsync(state), glyph: Glyphs.Refresh),
            SpeechShows.NotFound when store.Filter.Narrowed => UI.Button(Loc.T("Quitar los filtros"), () =>
            {
                Ask(store.Filter.Wide);
                search.Focus(FocusState.Programmatic);
            }),
            _ => null,
        };
        if (action is null) return empty;
        action.HorizontalAlignment = HorizontalAlignment.Center;
        empty.Children.Add(action);
        return empty;
    }

    void DrawFilters()
    {
        var filter = store.Filter;
        foreach (var (kind, toggle) in kinds) toggle.IsChecked = kind == filter.Kind;
        var span = Array.FindIndex(Spans, one => one.Span == filter.Span);
        if (dates.SelectedIndex != span) dates.SelectedIndex = span;
        projects.IsEnabled = store.Page.Projects.Count > 0 || filter.Project.Length > 0;
        var project = filter.Project.Length == 0 ? Loc.T("Proyecto") : filter.Project;
        if (projectLabel is null || projectLabel.Text == project) return;
        projectLabel.Text = project;
        var name = Loc.T("Filtrar por proyecto") + (filter.Project.Length == 0 ? "" : ": " + project);
        AutomationProperties.SetName(projects, name);
        ToolTipService.SetToolTip(projects, name);
    }

    void DrawNotices()
    {
        // While there is nothing on screen, the page itself says it.
        var error = store.Loaded ? store.SearchError : "";
        var delivery = FilesPage.DeliveryNotice;
        var drawn = string.Join("\n", store.Status, error, delivery?.Tone, delivery?.Text);
        if (noticesDrawn == drawn) return;
        noticesDrawn = drawn;
        notices.Children.Clear();
        if (error.Length > 0) notices.Children.Add(Banner.Build(BannerTone.Warning, error, null, (Loc.T("Reintentar"), () => _ = store.SearchAsync(state))));
        if (store.Status.Length > 0) notices.Children.Add(Banner.Build(BannerTone.Warning, store.Status, () => { store.Status = ""; Draw(); }));
        if (delivery is { } ended) notices.Children.Add(Banner.Build(ended.Tone, ended.Text, FilesPage.DismissDeliveryNotice));
        notices.Margin = new Thickness(0, 0, 0, notices.Children.Count == 0 ? 0 : Space.S12);
    }

    void DrawFooter()
    {
        footer.Visibility = store.Loaded ? Visibility.Visible : Visibility.Collapsed;
        if (!store.Loaded) return;
        var reach = SpeechText.Reach(store.Page);
        var clipper = SpeechText.Clipper(store.Page);
        var backup = SpeechText.Backup(store.Page);
        if (footer.Tag as string == reach + clipper + backup) return;
        footer.Tag = reach + clipper + backup;
        footer.Inlines.Clear();
        footer.Inlines.Add(new Run { Text = reach });
        if (clipper is not null)
        {
            var note = new Run { Text = " " + clipper };
            // Without Clipper is how this PC is; that it failed is something to solve.
            if (store.Page.Clipper == "failed") note.Foreground = ThemeService.Current.Brush("warning");
            footer.Inlines.Add(note);
        }
        if (backup is not null) footer.Inlines.Add(new Run { Text = " " + backup });
    }

    void DrawPanes()
    {
        resultsPane.Visibility = wide || !reading ? Visibility.Visible : Visibility.Collapsed;
        detailPane.Visibility = wide || reading ? Visibility.Visible : Visibility.Collapsed;
        if (store.Selected is { } group) DrawHead(group);
    }

    // ----- The results -----

    void DrawResults()
    {
        var groups = store.Page.Groups;
        // The one in view is always among them.
        while (listed < groups.Count && store.SelectedId is { } id && !groups.Take(listed).Any(group => group.Id == id) && store.Selected is not null)
            listed += GroupsAtOnce;
        var drawn = listed + "|" + RuntimeHelpers.GetHashCode(store.Page);
        var all = drawn != resultsDrawn;
        if (!all && cards.Values.All(card => card.Drawn == Look(card.Group))) return;
        resultsDrawn = drawn;
        SuiteKit.KeepingFocus(results, () =>
        {
            if (all)
            {
                results.Children.Clear();
                cards.Clear();
                foreach (var group in groups.Take(listed))
                {
                    var card = new Card(group, new Border());
                    if (cards.TryAdd(group.Id, card)) results.Children.Add(card.Place);
                }
                if (groups.Count > listed) results.Children.Add(More());
                else if (store.Page.Found > groups.Count)
                {
                    var rest = UI.Text(Loc.F("Hay {0} más; agrega palabras para acotar.", store.Page.Found - groups.Count), TextRole.Muted, 12);
                    rest.Margin = Space.Pad(Space.S8, Space.S4);
                    results.Children.Add(rest);
                }
            }
            foreach (var card in cards.Values)
            {
                var look = Look(card.Group);
                if (card.Drawn == look) continue;
                card.Drawn = look;
                card.Place.Child = Result(card.Group);
            }
        });
    }

    /// <summary>What a result shows besides itself: that it is in view, and on which line.</summary>
    string Look(SpeechGroup group) => group.Id == store.SelectedId ? "in view " + store.Line : "result";

    HyperlinkButton More()
    {
        var more = new HyperlinkButton { Content = Loc.T("Mostrar más"), Padding = Space.Pad(Space.S8, Space.S4), FontSize = 12, Tag = "more" };
        more.Click += (_, _) => { listed += GroupsAtOnce; DrawResults(); };
        return more;
    }

    Grid Result(SpeechGroup group)
    {
        var selected = group.Id == store.SelectedId;
        var theme = ThemeService.Current;
        var icon = UI.Icon(group.IsNote ? group.Voice ? "\uE720" : "\uE70B" : "\uE714", 13, "muted");
        icon.VerticalAlignment = VerticalAlignment.Center;
        var title = OneLine(UI.Text(SpeechText.Title(group), TextRole.Body, 13));
        title.FontWeight = FontWeights.SemiBold;
        var count = UI.Text(group.Count > 1 ? group.Count.ToString(System.Globalization.CultureInfo.CurrentCulture) : "", TextRole.Muted, 12);
        var line = UI.Columns((icon, GridLength.Auto), (title, Rest), (count, GridLength.Auto));
        line.ColumnSpacing = Space.S4;
        var said = string.Join(", ", new[]
        {
            group.IsNote ? Loc.T("Nota") : Loc.T("Video"), SpeechText.Title(group), SpeechText.About(group),
            group.Count > 1 ? Loc.F("{0} veces", group.Count) : "", selected ? Loc.T("elegido") : "",
        }.Where(text => text.Length > 0));
        var top = Plain(UI.Column(0, line, OneLine(UI.Text(SpeechText.About(group), TextRole.Muted, 12))), said, group.Id, null,
            play => Pick(group, group.FirstLine, play));
        ToolTipService.SetToolTip(top, SpeechText.Title(group) + "\n" + SpeechText.About(group));
        var column = UI.Column(0, top);
        // Three are enough to recognize it; the rest are in the video, marked.
        foreach (var hit in group.Hits.Take(selected ? 8 : 3))
        {
            var text = Marked(SpeechText.Near(hit.Parts), 13);
            text.MaxLines = 2;
            text.TextTrimming = TextTrimming.CharacterEllipsis;
            UIElement content = text;
            if (hit.Start is { } start)
            {
                var pair = UI.Columns((Time(start), GridLength.Auto), (text, Rest));
                pair.ColumnSpacing = Space.S8;
                content = pair;
            }
            var here = selected && hit.Line == store.Line;
            column.Children.Add(Plain(content, string.Join(", ", new[]
            {
                hit.Start is { } at ? SpeechText.Clock(at) : "", hit.Text, here ? Loc.T("elegido") : "",
            }.Where(piece => piece.Length > 0)), group.Id + "#" + hit.Line, here ? theme.Brush("accentSoft") : null, play => Pick(group, hit.Line, play)));
        }
        var bar = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = theme.Brush("accentText"), Margin = new Thickness(0, Space.S4, 0, Space.S4) };
        bar.Opacity = selected ? 1 : 0;
        var card = UI.Columns((bar, GridLength.Auto), (column, Rest));
        card.ColumnSpacing = Space.S4;
        return card;
    }

    /// <summary>A row that is pressed and does not look like a button. <paramref name="pick"/> hears whether to play: Enter does.</summary>
    static Button Plain(UIElement content, string name, string tag, Brush? fill, Action<bool> pick)
    {
        var theme = ThemeService.Current;
        var button = new Button
        {
            Content = content, Tag = tag, MinWidth = 0, MinHeight = 0, Padding = Space.Pad(Space.S4, 3), BorderThickness = new Thickness(0),
            Background = fill ?? new SolidColorBrush(Microsoft.UI.Colors.Transparent), CornerRadius = Space.Control,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            FocusVisualPrimaryBrush = theme.Brush("ink"), FocusVisualSecondaryBrush = theme.Brush("canvas"),
        };
        foreach (var over in new[] { "PointerOver", "Pressed" }) button.Resources["ButtonBackground" + over] = fill ?? theme.Brush("raised");
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) => pick(false);
        button.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) pick(true);
        };
        return button;
    }

    // ----- The video or the note -----

    NuSurface BuildDetail()
    {
        FrameworkElement[] pieces = [screen, head, lines, actions];
        foreach (var piece in pieces)
        {
            Grid.SetRow(piece, detail.RowDefinitions.Count);
            detail.RowDefinitions.Add(new RowDefinition { Height = ReferenceEquals(piece, lines) ? Rest : GridLength.Auto });
            detail.Children.Add(piece);
        }
        for (var i = 0; i < 2; i++)
        {
            actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 0 ? Rest : GridLength.Auto });
        }
        screen.CornerRadius = Space.Control;
        screen.Background = ThemeService.Current.Brush("raised");
        detail.SizeChanged += (_, _) =>
        {
            SizeScreen();
            if (store.Selected is { } group) DrawActions(group);
        };
        return UI.Surface(SurfaceKind.Panel, detail, Space.S12);
    }

    void DrawDetail()
    {
        if (store.Selected is not { } group) { detail.Visibility = Visibility.Collapsed; return; }
        detail.Visibility = Visibility.Visible;
        DrawScreen(group);
        DrawHead(group);
        DrawLines(group);
        DrawActions(group);
    }

    /// <summary>The video; without one to show, a line that says why, and the room goes to what was said.</summary>
    void DrawScreen(SpeechGroup group)
    {
        var (shows, says) = group.IsNote ? ("nothing", "")
            : store.Player is { } open ? ((store.AudioOnly ? "sound" : "video") + RuntimeHelpers.GetHashCode(open), "")
            : store.Clip is null ? (store.ShowsVideo ? "room" : "nothing", "")
            : store.Unplayable ? ("why", Loc.T("Este formato no se puede reproducir aquí."))
            : store.Leaving ? ("why", Loc.T("El video se soltó para que su disco pueda salir. Si se queda, vuelve en un momento."))
            : store.Clip.Path.Length == 0 ? ("why", SpeechText.Missing(store.Clip))
            : ("room", "");
        if (screenDrawn == shows + says) return;
        if (store.Player is null) LetGo();
        screenDrawn = shows + says;
        screen.Visibility = shows == "nothing" ? Visibility.Collapsed : Visibility.Visible;
        if (store.Player is { } media && !group.IsNote)
        {
            if (player is null || player.MediaPlayer != media) player = Screen(media);
            if (player.Parent is Panel old) old.Children.Remove(player);
            screen.Child = null;
            if (store.AudioOnly)
            {
                var note = Why("\uE767", Loc.T("Este PC no puede mostrar la imagen de este video; sólo se oye. Suele faltar la extensión de video HEVC de Windows."));
                var both = new Grid();
                both.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                both.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                both.Children.Add(note);
                Grid.SetRow(player, 1);
                both.Children.Add(player);
                screen.Child = both;
            }
            else screen.Child = player;
        }
        else screen.Child = shows == "why" ? Why(store.Unplayable ? "\uE7BA" : Glyphs.DiskOff, says) : null;
        SizeScreen();
    }

    static Grid Why(string glyph, string text)
    {
        var line = SuiteKit.Note(glyph, text, "muted");
        line.Padding = Space.Pad(Space.S12, Space.S8);
        SuiteKit.Announce((UIElement)line.Children[1]);
        return line;
    }

    /// <summary>A new one per video: the interface's sounds follow a player from when its element loads.</summary>
    static MediaPlayerElement Screen(MediaPlayer media)
    {
        var element = new MediaPlayerElement { AutoPlay = false, AreTransportControlsEnabled = true, Stretch = Stretch.Uniform };
        element.SetMediaPlayer(media);
        element.TransportControls.IsCompact = true;
        element.TransportControls.IsZoomButtonVisible = false;
        AutomationProperties.SetName(element, Loc.T("Video"));
        Platform.Sounds.Follow(element);
        return element;
    }

    /// <summary>The element lets go of the player, which is about to close its file.</summary>
    void LetGo()
    {
        if (player is not { } leaving) return;
        player = null;
        screenDrawn = "";
        if (leaving.Parent is Panel panel) panel.Children.Remove(leaving);
        screen.Child = null;
        leaving.SetMediaPlayer(null!);
    }

    /// <summary>Wide enough to see, never so tall that what was said does not fit.</summary>
    void SizeScreen()
    {
        var sound = player is not null && store.AudioOnly;
        if (player is not null) player.Height = sound ? 64 : double.NaN;
        screen.Height = sound || player is null && !screenDrawn.StartsWith("room", StringComparison.Ordinal) || detail.ActualWidth <= 0 ? double.NaN
            : Math.Min(detail.ActualWidth * 9 / 16, Math.Clamp(detail.ActualHeight * 0.46, 110, 330));
    }

    void DrawHead(SpeechGroup group)
    {
        var drawn = string.Join("\n", wide, SpeechText.Title(group), SpeechText.About(group));
        if (headDrawn == drawn) return;
        headDrawn = drawn;
        var title = OneLine(UI.Text(SpeechText.Title(group), TextRole.Heading, 15));
        title.IsTextSelectionEnabled = true;
        ToolTipService.SetToolTip(title, SpeechText.Title(group));
        var text = UI.Column(0, title, OneLine(UI.Text(SpeechText.About(group), TextRole.Muted, 13)));
        if (wide) { head.Child = text; return; }
        head.Child = UI.Columns((UI.Button(Loc.T("Resultados"), Back, glyph: "\uE72B"), GridLength.Auto), (text, Rest));
    }

    // ----- What was said -----

    ListView BuildLines()
    {
        // Only the lines on screen exist: an hour of talk has a thousand.
        var list = new ListView
        {
            SelectionMode = ListViewSelectionMode.None, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            ItemTemplate = (DataTemplate)XamlReader.Load("<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Border/></DataTemplate>"),
        };
        AutomationProperties.SetName(list, Loc.T("Transcripción"));
        list.ContainerContentChanging += (_, e) =>
        {
            if (e.InRecycleQueue || e.Item is not Row row) return;
            e.Handled = true;
            Fill(e.ItemContainer, row);
        };
        list.ItemClick += (_, e) =>
        {
            if (e.ClickedItem is not Row row || store.Selected is not { } group) return;
            pickedHere = row.Id;
            _ = store.ShowAsync(state, group, row.Id, play: true);
        };
        return list;
    }

    void DrawLines(SpeechGroup group)
    {
        // Picking a line needs a video to take there.
        var plays = !group.IsNote && !store.Unplayable && store.Clip is { Path.Length: > 0 };
        var drawn = string.Join("|", RuntimeHelpers.GetHashCode(group), store.Clip is null ? 0 : RuntimeHelpers.GetHashCode(store.Clip),
            RuntimeHelpers.GetHashCode(store.Asked), plays);
        var line = store.PlayingLine ?? store.Line;
        if (drawn != linesDrawn)
        {
            linesDrawn = drawn;
            lines.IsItemClickEnabled = plays;
            rows = Rows(group);
            now = line;
            lines.ItemsSource = rows.ConvertAll(row => (object)row);
            pickedHere = null;
            if (line is { } first) Show(first);
            return;
        }
        if (now == line) return;
        var before = now;
        now = line;
        foreach (var row in rows.Where(row => row.Id == before || row.Id == now))
            if (lines.ContainerFromItem(row) is ListViewItem { ContentTemplateRoot: Border place }) place.Background = Fill(row);
        if (line is { } next && next != pickedHere) Show(next);
        pickedHere = null;
    }

    /// <summary>The line in view, with a couple before it to understand it. After the list has its rows.</summary>
    void Show(int line) => queue.TryEnqueue(() =>
    {
        var index = rows.FindIndex(row => row.Id == line);
        if (index >= 0 && now == line) lines.ScrollIntoView(rows[Math.Max(0, index - 2)], ScrollIntoViewAlignment.Leading);
    });

    List<Row> Rows(SpeechGroup group)
    {
        var said = group.IsNote ? group.NoteLines.Select((text, index) => (Id: index, Text: text, Start: (double?)null)).ToList()
            : (store.Clip?.Lines ?? []).Select(line => (line.Id, line.Text, Start: (double?)line.Start)).ToList();
        var hits = group.Hits.GroupBy(hit => hit.Line).ToDictionary(same => same.Key, same => same.First());
        var made = new List<Row>(said.Count);
        // A match said across two lines comes with the first and has the text of both: each line marks its own part.
        var follows = false;
        foreach (var (id, text, start) in said)
        {
            var hit = hits.GetValueOrDefault(id);
            var exact = hit is not null && hit.Text == text;
            var parts = exact ? hit!.Parts : hit is not null || follows || store.Asked.Finds(text) ? store.Asked.Mark(text) : null;
            follows = hit is not null && !exact;
            made.Add(new Row(id, text, start, parts, hit is not null));
        }
        return made;
    }

    SolidColorBrush Fill(Row row) => row.Id == now ? ThemeService.Current.Brush("accentSoft") : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

    void Fill(SelectorItem container, Row row)
    {
        container.Padding = new Thickness(0);
        container.MinHeight = 0;
        container.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(container, row.Start is { } at ? SpeechText.Clock(at) + ", " + row.Text : row.Text);
        if (container.ContentTemplateRoot is not Border place) return;
        var text = row.Parts is { } parts ? Marked(parts, 13) : UI.Text(row.Text, TextRole.Body, 13);
        // Where picking it does nothing, it can be copied.
        text.IsTextSelectionEnabled = !lines.IsItemClickEnabled;
        if (row.Start is { } start)
        {
            var time = Time(start);
            time.TextAlignment = TextAlignment.Right;
            place.Child = UI.Columns((time, new GridLength(50)), (text, Rest));
        }
        else place.Child = text;
        place.Padding = Space.Pad(Space.S8, 3);
        place.CornerRadius = Space.Control;
        place.Background = Fill(row);
        var help = lines.IsItemClickEnabled ? Loc.T("Reproducir desde aquí") : null;
        ToolTipService.SetToolTip(place, help);
        AutomationProperties.SetHelpText(container, help ?? "");
    }

    // ----- What to do with it -----

    void DrawActions(SpeechGroup group)
    {
        var disks = group.IsNote ? [] : state.Volumes.Where(volume => volume.Role == VolumeRole.Work).ToList();
        var path = group.IsNote ? "" : store.Clip?.Path ?? "";
        var ready = !group.IsNote && FilesPage.HasWorkCopy(group.AssetId);
        var stacked = detail.ActualWidth < 600;
        var drawn = string.Join("|", group.Id, group.At is null, path, ready, stacked, FilesPage.Work, FilesPage.Delivering, FilesPage.Busy, state.Busy,
            string.Join(",", disks.Select(disk => disk.Id + disk.Name + disk.Online)));
        if (drawn == actionsDrawn) return;
        actionsDrawn = drawn;
        SuiteKit.KeepingFocus(actions, () =>
        {
            actions.Children.Clear();
            var first = UI.Row(Space.S8);
            actions.Children.Add(first);
            if (group.IsNote)
            {
                first.Children.Add(Tagged(UI.Button(Loc.T("Abrir en la Bandeja"), () => TrayPage.ShowItem(shell, group.App + "/" + group.NoteId), glyph: "\uE7B8"), "tray"));
                return;
            }
            if (group.At is not null)
                first.Children.Add(Tagged(UI.Button(Loc.T("Ver en Jornadas"), () => DaysPage.ShowAsset(shell, group.AssetId), glyph: Glyphs.Days), "days"));
            if (path.Length > 0)
                first.Children.Add(Tagged(LibraryKit.IconButton("\uE838", Loc.T("Mostrar en el Explorador"), () => LibraryKit.Reveal(path)), "reveal"));
            var copy = Copy(group, disks, ready);
            copy.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            Grid.SetRow(copy, stacked ? 1 : 0);
            Grid.SetColumn(copy, stacked ? 0 : 1);
            Grid.SetColumnSpan(copy, stacked ? 2 : 1);
            actions.Children.Add(copy);
        });
    }

    /// <summary>The whole video to a work disk, as Archivos does it.</summary>
    StackPanel Copy(SpeechGroup group, IReadOnlyList<Volume> disks, bool ready)
    {
        var row = UI.Row(Space.S8);
        void Add(FrameworkElement element)
        {
            element.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(element);
        }
        if (FilesPage.Delivering)
        {
            Add(LibraryKit.Spinner());
            Add(UI.Text(Loc.T("Copiando desde el respaldo"), TextRole.Muted, 12));
            Add(Tagged(UI.Button(Loc.T("Pausar"), FilesPage.PauseDelivery), "copy"));
            return row;
        }
        if (disks.Count == 0) return row;
        if (ready) Add(UI.Row(Space.S4, UI.Icon(Glyphs.Check, 12, "muted"), OneLine(UI.Text(Loc.T("Ya tiene copia para editar"), TextRole.Muted, 12))));
        var box = new ComboBox { MaxWidth = 170, Tag = "disk" };
        AutomationProperties.SetName(box, "SSD");
        box.Items.Add(Loc.T("Sin SSD"));
        var chosen = 0;
        for (var i = 0; i < disks.Count; i++)
        {
            box.Items.Add(disks[i].Online ? disks[i].Name : Loc.F("{0} · desconectado", disks[i].Name));
            if (disks[i].Id == FilesPage.Work) chosen = i + 1;
        }
        box.SelectedIndex = chosen;
        box.SelectionChanged += (_, _) => FilesPage.Work = box.SelectedIndex <= 0 ? "" : disks[box.SelectedIndex - 1].Id;
        Add(box);
        var copy = Tagged(UI.Button(Loc.T("Copiar al SSD"), () => _ = FilesPage.DeliverAsync(state, [group.AssetId]), prominent: true, glyph: Glyphs.Disk), "copy");
        copy.IsEnabled = chosen > 0 && disks[chosen - 1].Online && !FilesPage.Busy && !state.Busy;
        var help = Loc.T("Copia el video completo, verificado");
        ToolTipService.SetToolTip(copy, help);
        AutomationProperties.SetHelpText(copy, help);
        Add(copy);
        return row;
    }

    // ----- Small pieces -----

    /// <summary>The keyboard comes back to it when its row is drawn again.</summary>
    static NuButton Tagged(NuButton button, string tag)
    {
        button.Tag = tag;
        return button;
    }

    /// <summary>What was looked for, bold and underlined: it reads in any skin and without color.</summary>
    static TextBlock Marked(IReadOnlyList<SpeechPart> parts, double size)
    {
        var text = UI.Text("", TextRole.Body, size);
        foreach (var part in parts)
        {
            var run = new Run { Text = part.Text };
            if (part.Match)
            {
                run.FontWeight = FontWeights.Bold;
                run.TextDecorations = Windows.UI.Text.TextDecorations.Underline;
            }
            text.Inlines.Add(run);
        }
        return text;
    }

    static TextBlock Time(double seconds)
    {
        var time = OneLine(UI.Text(SpeechText.Clock(seconds), TextRole.Muted, 12));
        // One width per digit: the times line up.
        Typography.SetNumeralAlignment(time, FontNumeralAlignment.Tabular);
        time.Margin = new Thickness(0, 1, 0, 0);
        return time;
    }

    static TextBlock OneLine(TextBlock text)
    {
        text.TextWrapping = TextWrapping.NoWrap;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        return text;
    }
}
