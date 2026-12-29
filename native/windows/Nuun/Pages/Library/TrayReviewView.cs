using System.Text.Json.Nodes;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Library;
using Nuun.Core.Localization;
using Nuun.Core.Shell;
using Nuun.Pages.Ingest;
using Nuun.Ui;
using Windows.System;

namespace Nuun.Pages.Library;

/// <summary>
/// «Revisar notas» (TrayReviewView.swift, docs/features/product-flows.md): the notes without a decision by project or app on
/// the left, and on the right one note with its decision always in view. Deciding only writes nüün's annotation
/// (`items_annotate`): no note of another app changes and nothing is copied. Each piece draws only when what it shows
/// changed, so a read in the background never stops a voice note nor loses what is being typed.
/// </summary>
sealed class TrayReviewView
{
    static readonly GridLength Rest = new(1, GridUnitType.Star);

    readonly AppState state;
    readonly MainWindow shell;
    readonly TrayStore store;
    readonly Microsoft.UI.Dispatching.DispatcherQueueTimer later;

    readonly ProgressRing reading = LibraryKit.Spinner();
    readonly NuButton undo;
    readonly Border notices = new();
    readonly Border body = new();
    readonly StackPanel list = UI.Column(Space.S12);
    readonly TextBlock origin = UI.Text("", TextRole.Muted, 13);
    readonly TextBlock position = UI.Text("", TextRole.Muted, 13);
    readonly Border note = new();
    readonly Border project = new();
    readonly NuButton skip;
    readonly Grid review;

    readonly Dictionary<string, NuToggle> rows = [];
    string noticesDrawn = "", bodyDrawn = "", listDrawn = "", noteDrawn = "", projectDrawn = "";
    TrayItem? current;
    string? next;
    string draft = "";
    bool focused;

    public Grid Root { get; } = new();

    public TrayReviewView(AppState state, MainWindow shell, TrayStore store)
    {
        this.state = state;
        this.shell = shell;
        this.store = store;

        undo = UI.Button(Loc.T("Deshacer"), () => _ = store.UndoDecisionAsync(state), glyph: "\uE7A7");
        skip = Answer(Loc.T("Después"), "\uE72A", Loc.T("Pasa a la siguiente y deja ésta por revisar"), () => Show(next));
        // One tab stop for the list, arrows between its notes.
        list.TabFocusNavigation = KeyboardNavigationMode.Once;
        list.XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled;
        AutomationProperties.SetName(list, Loc.T("Notas"));
        origin.TextWrapping = TextWrapping.NoWrap;
        origin.TextTrimming = TextTrimming.CharacterEllipsis;
        review = BuildReview();

        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, Rest }) Root.RowDefinitions.Add(new RowDefinition { Height = height });
        Root.Children.Add(PageHeader.Build(Loc.T("Revisar notas"), Loc.T("Lo que decidas se guarda en nüün; la nota original no cambia"),
            reading, undo, UI.Button(Loc.T("Ver la Bandeja"), () => TrayPage.ShowAll(shell), glyph: "\uE7B8")));
        Grid.SetRow(notices, 1);
        Root.Children.Add(notices);
        Grid.SetRow(body, 2);
        Root.Children.Add(body);
        Root.SizeChanged += (_, e) =>
        {
            var gutter = WindowLayout.Gutter(e.NewSize.Width);
            Root.Padding = new Thickness(gutter, Space.S8, gutter, Space.S12);
            review.ColumnDefinitions[0].Width = new GridLength(Math.Clamp((e.NewSize.Width - gutter * 2) * 0.3, 200, 300));
        };
        // Ctrl+Enter keeps the note wherever the keyboard is. Before the controls see it: a button presses itself with Enter
        // whatever is held, so on «Descartar» it would discard.
        Root.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            if (!e.KeyStatus.WasKeyDown) Decide(new JsonObject { ["review"] = "kept" });
        };
        // The window has a Ctrl+Enter of its own for Ingreso; the nearest one answers, and here it has nothing left to do.
        var keep = new KeyboardAccelerator { Key = VirtualKey.Enter, Modifiers = VirtualKeyModifiers.Control };
        keep.Invoked += (_, e) => e.Handled = true;
        Root.KeyboardAccelerators.Add(keep);
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        later = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().CreateTimer();
        later.Interval = TimeSpan.FromMilliseconds(150);
        later.IsRepeating = false;
        later.Tick += (_, _) => _ = store.LoadAsync(state);
        Root.Loaded += (_, _) =>
        {
            store.Changed += Draw;
            shell.Activated += OnActivated;
            Draw();
            _ = store.LoadAsync(state);
        };
        Root.Unloaded += (_, _) =>
        {
            store.Changed -= Draw;
            shell.Activated -= OnActivated;
            later.Stop();
        };
        Draw();
    }

    /// <summary>Another app may have written notes meanwhile, as in the Bandeja.</summary>
    void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated || store.Busy) return;
        later.Stop();
        later.Start();
    }

    // ----- Drawing -----

    void Draw()
    {
        reading.IsActive = store.Loading || store.Busy;
        reading.Visibility = reading.IsActive ? Visibility.Visible : Visibility.Collapsed;
        var last = store.Decisions.Count > 0 ? store.Decisions[^1].Item : null;
        undo.Visibility = last is null ? Visibility.Collapsed : Visibility.Visible;
        if (last is not null)
        {
            ToolTipService.SetToolTip(undo, Tray.Label(last));
            AutomationProperties.SetHelpText(undo, Tray.Label(last));
        }
        if (noticesDrawn != store.Status)
        {
            noticesDrawn = store.Status;
            notices.Child = store.Status.Length == 0 ? null : Banner.Build(BannerTone.Warning, store.Status, () => { store.Status = ""; Draw(); });
            notices.Margin = new Thickness(0, 0, 0, store.Status.Length == 0 ? 0 : Space.S12);
        }

        var groups = Tray.ReviewGroups(store.Page.Items);
        var ids = groups.SelectMany(group => group.Items).Select(item => item.Id).ToList();
        current = store.Selected ?? groups.FirstOrDefault()?.Items[0];
        next = current is null ? null : Tray.Following(current.Id, ids);

        var shows = !state.Calls.IsLive ? "none" : current is not null ? "review" : store.Loaded ? "finished" : store.Loading ? "loading" : "failed";
        if (shows == "finished") shows += store.Page.ReviewSince;
        if (bodyDrawn != shows)
        {
            bodyDrawn = shows;
            body.Child = shows switch
            {
                "none" => EmptyState.Build(Glyphs.Info, LibraryKit.NoEngine),
                "review" => review,
                "loading" => EmptyState.Build("\uE70B", Loc.T("Leyendo las notas…")),
                "failed" => Failure(),
                _ => Finished(),
            };
        }
        if (current is null) return;
        DrawNote(current, ids.IndexOf(current.Id) + 1, ids.Count);
        DrawProject(current);
        DrawList(groups);
        skip.IsEnabled = next is not null;
    }

    StackPanel Finished()
    {
        var empty = EmptyState.Build(Glyphs.Check, Loc.T("Nada por revisar"));
        if (store.Page.ReviewSince.Length > 0)
        {
            var since = UI.Text(Loc.F("Cuentan las notas desde el {0}; las anteriores siguen en la Bandeja.", Timestamps.Label(store.Page.ReviewSince)), TextRole.Muted, 13);
            since.TextAlignment = TextAlignment.Center;
            since.MaxWidth = 420;
            empty.Children.Add(since);
        }
        empty.Children.Add(Centered(UI.Button(Loc.T("Volver a Inicio"), () => shell.Navigate("home"), glyph: "\uE72B")));
        return empty;
    }

    StackPanel Failure()
    {
        var empty = EmptyState.Build("\uE7BA", Loc.T("No se pudieron leer las notas."));
        empty.Children.Add(Centered(UI.Button(Loc.T("Reintentar"), () => { store.Status = ""; _ = store.LoadAsync(state); }, glyph: Glyphs.Refresh)));
        return empty;
    }

    static NuButton Centered(NuButton button)
    {
        button.HorizontalAlignment = HorizontalAlignment.Center;
        return button;
    }

    void DrawList(IReadOnlyList<Tray.ReviewGroup> groups)
    {
        var now = current?.Id;
        var drawn = string.Join("\n", groups.SelectMany(group => group.Items.Select(item => $"{group.Title}|{item.Id}|{item.UpdatedAt}|{Tray.Label(item)}")));
        if (drawn != listDrawn)
        {
            listDrawn = drawn;
            // The note that had the keyboard was decided: it goes to the one in view.
            if (SuiteKit.HasFocus(list) && !groups.Any(group => group.Items.Any(item => rows.TryGetValue(item.Id, out var row) && SuiteKit.HasFocus(row)))) focused = false;
            SuiteKit.KeepingFocus(list, () =>
            {
                list.Children.Clear();
                rows.Clear();
                foreach (var group in groups)
                {
                    var title = UI.Text($"{group.Title} · {group.Items.Count}", TextRole.Muted, 12);
                    title.TextWrapping = TextWrapping.NoWrap;
                    title.TextTrimming = TextTrimming.CharacterEllipsis;
                    var head = UI.Columns((UI.Icon(group.Project ? Glyphs.Folder : "\uE71D", 12, "muted"), new GridLength(20)), (title, Rest));
                    var column = UI.Column(Space.S2, head);
                    foreach (var item in group.Items) column.Children.Add(rows[item.Id] = Row(item));
                    list.Children.Add(column);
                }
            });
        }
        foreach (var (id, row) in rows)
        {
            row.IsChecked = id == now;
            // The keyboard starts on the note in view, so Ctrl+Enter answers from the first moment.
            if (focused || id != now || !row.IsLoaded) continue;
            focused = row.Focus(FocusState.Programmatic);
        }
    }

    NuToggle Row(TrayItem item)
    {
        var row = new NuToggle
        {
            // A note's row has two or three lines: a card, never a capsule.
            Card = true, Content = TrayViews.Row(item), Tag = item.Id, Padding = new Thickness(8, 6, 8, 6),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(row, $"{Tray.KindName(item.Kind)}: {Tray.Label(item)}, {Tray.Origin(item)}");
        var id = item.Id;
        // Its own click unchecks it: what is in view stays marked.
        row.Click += (_, _) => { row.IsChecked = true; Show(id); };
        row.Loaded += (_, _) => { if (!focused && current?.Id == id) focused = row.Focus(FocusState.Programmatic); };
        return row;
    }

    void Show(string? id)
    {
        if (id is null) return;
        store.SelectedId = id;
        store.Notify();
    }

    // ----- The note and its decision -----

    Grid BuildReview()
    {
        var grid = new Grid { ColumnSpacing = Space.S12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Rest });
        // The bar never covers the rows.
        grid.Children.Add(SuiteKit.Scrolling(list, Space.S8));

        var inside = new Grid { RowSpacing = Space.S12 };
        foreach (var height in new[] { GridLength.Auto, Rest, GridLength.Auto }) inside.RowDefinitions.Add(new RowDefinition { Height = height });
        var head = UI.Columns((origin, Rest), (position, GridLength.Auto));
        head.ColumnSpacing = Space.S8;
        inside.Children.Add(head);
        var scroll = new ScrollViewer
        {
            Content = note, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(0, 0, Space.S12, 0),
        };
        Grid.SetRow(scroll, 1);
        inside.Children.Add(scroll);

        var kept = UI.Button(Loc.T("Revisada"), () => Decide(new JsonObject { ["review"] = "kept" }), prominent: true, glyph: "\uE7B3");
        Describe(kept, Loc.T("La conservas como está y deja de salir por revisar (Ctrl+Enter)"));
        var answers = UI.Row(Space.S8, kept,
            Answer(Loc.T("Hecha"), Glyphs.Check, Loc.T("Ya la resolviste: se oculta en todas las apps"), () => Decide(new JsonObject { ["done"] = true })),
            Answer(Loc.T("Descartar"), Glyphs.Cancel, Loc.T("Se oculta sin borrarse"), () => Decide(new JsonObject { ["review"] = "discarded" })),
            skip);
        var decision = UI.Column(Space.S12, UI.Rule(), project, answers);
        Grid.SetRow(decision, 2);
        inside.Children.Add(decision);
        var surface = UI.Surface(SurfaceKind.Panel, inside, Space.S12);
        Grid.SetColumn(surface, 1);
        grid.Children.Add(surface);
        return grid;
    }

    static NuButton Answer(string text, string glyph, string help, Action click)
    {
        var button = UI.Button(text, click, glyph: glyph);
        Describe(button, help);
        return button;
    }

    static void Describe(NuButton button, string help)
    {
        ToolTipService.SetToolTip(button, help);
        AutomationProperties.SetHelpText(button, help);
    }

    void DrawNote(TrayItem item, int place, int count)
    {
        origin.Text = Tray.Origin(item);
        position.Text = Loc.F("{0} de {1}", place, count);
        var drawn = string.Join("\n", item.Id, item.UpdatedAt, item.Title, item.Text, item.AudioPath, string.Join(" ", item.Urls), string.Join(" ", item.OwnTags));
        if (drawn == noteDrawn) return;
        noteDrawn = drawn;
        var column = UI.Column(Space.S12);
        if (item.Title.Length > 0 || item.Text.Length == 0) column.Children.Add(Selectable(UI.Text(Tray.Label(item), TextRole.Heading, 17)));
        if (item.Voice || item.AudioPath.Length > 0) column.Children.Add(TrayViews.Audio(item));
        if (item.Text.Length > 0) column.Children.Add(Selectable(UI.Text(item.Text, TextRole.Body, 16)));
        foreach (var url in item.Urls)
        {
            var link = new HyperlinkButton { Content = new TextBlock { Text = url, TextTrimming = TextTrimming.CharacterEllipsis }, Padding = new Thickness(0) };
            AutomationProperties.SetName(link, url);
            ToolTipService.SetToolTip(link, url);
            link.Click += (_, _) => { if (!LibraryKit.OpenUrl(url)) { store.Status = Loc.T("No se pudo abrir ese enlace."); store.Notify(); } };
            column.Children.Add(link);
        }
        // «source:mobile» is how the suite marks a phone's note; its origin already says so.
        var tags = item.OwnTags.Where(tag => tag != Tray.MobileTag).Select(tag => $"#{tag}").ToList();
        if (tags.Count > 0) column.Children.Add(UI.Text(string.Join("  ", tags), TextRole.Muted, 12));
        // The width limit goes on the grid's column: a stretched child with a MaxWidth of its own sits in the middle.
        var wide = new Grid();
        wide.ColumnDefinitions.Add(new ColumnDefinition { Width = Rest, MaxWidth = 720 });
        wide.Children.Add(column);
        note.Child = wide;
    }

    static TextBlock Selectable(TextBlock text)
    {
        text.TextWrapping = TextWrapping.Wrap;
        text.IsTextSelectionEnabled = true;
        return text;
    }

    /// <summary>One click on a project assigns it, as in the devyat rows; it counts as reviewed.</summary>
    void DrawProject(TrayItem item)
    {
        if (projectDrawn == item.Id + "\n" + item.Project) return;
        projectDrawn = item.Id + "\n" + item.Project;
        draft = item.Project;
        // The field that had the keyboard goes away with its note.
        if (SuiteKit.HasFocus(project)) focused = false;
        var assign = UI.Button(Loc.T("Asignar proyecto"), () => Assign(draft), glyph: Glyphs.Folder);
        assign.IsEnabled = draft.Trim().Length > 0;
        assign.VerticalAlignment = VerticalAlignment.Top;
        var picker = new ProjectPicker(state, item.Project, Loc.T("Proyecto"), state.ContextProjectNames, chips: 0, showPreview: false,
            onChange: text => { draft = text; assign.IsEnabled = text.Trim().Length > 0; }, onPick: Assign, onSubmit: () => Assign(draft));
        var line = UI.Columns((picker.Root, Rest), (assign, GridLength.Auto));
        line.ColumnSpacing = Space.S8;
        line.ColumnDefinitions[0].MaxWidth = 380;
        project.Child = line;
    }

    void Assign(string name)
    {
        name = name.Trim();
        if (name.Length > 0) Decide(new JsonObject { ["project"] = name.Length > 128 ? name[..128] : name });
    }

    void Decide(JsonObject set)
    {
        if (current is { } item && !store.Busy) _ = store.DecideAsync(state, item, set, next);
    }
}
