using System.ComponentModel;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Nu9ve.Shell;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Engine;
using Nuun.Core.Library;
using Nuun.Core.Shell;
using Nuun.Pages.Library;
using Nuun.Settings;
using Nuun.Ui;
using Nuun.Core.Localization;

namespace Nuun.Pages.Flows;

/// <summary>
/// Flujos as on Mac (FlowsView.swift): a sidebar with «Discos y flujos», the flows a person uses and their variants, and
/// «En desarrollo → Lo que falta» behind Ajustes → Diagnóstico; on the right, the chosen flow in two tabs: «Flujo», its
/// canvas (<see cref="FlowEditor"/>), and «Ahora», what is pending, the disks and the next step, and what the recipe
/// recognizes. Finales adds its folders and the Clipper retirement settings.
/// </summary>
/// <remarks>
/// Nothing here moves media: the page reads, and its buttons open the place where a plan is reviewed. It follows the window's
/// state by itself; rebuilt by the window after each write, it would lose what is being typed or dragged.
/// </remarks>
sealed class FlowsPage
{
    readonly AppState state;
    readonly MainWindow shell;
    readonly Grid root = new();
    readonly StackPanel sidebar = new() { Spacing = Space.S2, Padding = new Thickness(10) };
    readonly StackPanel development = new() { Spacing = Space.S2, Padding = new Thickness(10) };
    readonly StackPanel detail = new() { Spacing = 18 };
    readonly Border detailHost = new();
    readonly ScrollViewer detailScroll;
    /// <summary>«Flujo | Ahora», only over a flow.</summary>
    readonly StackPanel tabs = UI.Row(Space.S4);
    readonly Border tabsHost = new() { Padding = new Thickness(14, 8, 14, 8), BorderThickness = new Thickness(0, 0, 0, 1) };
    /// <summary>The canvas or the page that scrolls.</summary>
    readonly Border stage = new();
    FlowEditor? editor;
    /// <summary>The flow the editor on screen is about.</summary>
    string edited = "";
    string sidebarDrawn = "", tabsDrawn = "", visited = "";
    /// <summary>The tab on screen: the graph, or what the flow has now.</summary>
    static bool now;
    /// <summary>The finals folders, so «Resolver» can bring them into view.</summary>
    internal FrameworkElement? FinalsSection { get; set; }

    public AppState State => state;
    /// <summary>The window the page lives in: «Elegir…», «Asignar y planear» and «Ver actividad» go through it.</summary>
    public MainWindow Shell => shell;

    FlowsPage(AppState state, MainWindow shell)
    {
        this.state = state;
        this.shell = shell;
        var theme = ThemeService.Current;
        // As wide as its longest name: another language or a monospaced skin needs more than 210.
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 210, MaxWidth = 280 });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var left = new Grid();
        left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        left.Children.Add(new ScrollViewer { Content = sidebar, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Grid.SetRow(development, 1);
        left.Children.Add(development);
        AutomationProperties.SetName(sidebar, Loc.T("Flujos"));
        root.Children.Add(left);

        var divider = new Border { Width = 1, Background = theme.Brush("line") };
        Grid.SetColumn(divider, 1);
        root.Children.Add(divider);

        detailHost.Child = detail;
        detailScroll = new ScrollViewer { Content = detailHost, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(tabs, Loc.T("Vista del flujo"));
        tabsHost.BorderBrush = theme.Brush("line");
        tabsHost.Child = tabs;
        var right = new Grid();
        right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        right.Children.Add(tabsHost);
        Grid.SetRow(stage, 1);
        right.Children.Add(stage);
        Grid.SetColumn(right, 2);
        root.Children.Add(right);
        root.Loaded += (_, _) =>
        {
            FlowStore.Changed += Follow;
            state.PropertyChanged += OnState;
            Render();
        };
        root.Unloaded += (_, _) =>
        {
            FlowStore.Changed -= Follow;
            state.PropertyChanged -= OnState;
        };
        root.SizeChanged += (_, e) =>
        {
            var gutter = Math.Min(WindowLayout.Gutter(e.NewSize.Width), 24);
            detailHost.Padding = new Thickness(Math.Max(gutter, 20), 14, Math.Max(gutter, 20), 14);
        };
        detailHost.Padding = new Thickness(20, 14, 20, 14);
    }

    public static UIElement Build(AppState state, MainWindow shell)
    {
        var page = new FlowsPage(state, shell);
        page.Render();
        page.Load();
        return page.root;
    }

    /// <summary>The flow on screen; <see cref="FlowsView.Selection"/> keeps it between visits.</summary>
    public void Select(string id)
    {
        FlowsView.Selection = id;
        Render();
    }

    void OnState(object? sender, PropertyChangedEventArgs e)
    {
        // A write, a disk or a card that came or went.
        if (e.PropertyName == nameof(AppState.Snapshot))
        {
            Render();
            Load();
        }
        else if (e.PropertyName == nameof(AppState.Busy) && now) Render();
    }

    /// <summary>A flow changed or was read: the canvas follows, and what is around it only when it says something else.</summary>
    void Follow() => Render();

    /// <summary>Brings the sidebar, the tabs and the detail to what is known now. What says the same is not built again.</summary>
    public void Render()
    {
        var flows = FlowCatalog.All(state);
        var user = FlowCatalog.UserFlows(state, flows);
        var items = FlowCatalog.Pending(state, shell);
        var showDevelopment = AppPreferences.ShowDevelopment;
        var selection = FlowsView.Selection;
        if (selection == "development" && !showDevelopment) selection = "";
        var selected = flows.FirstOrDefault(f => f.Id == selection) ?? user.FirstOrDefault() ?? flows[0];
        var overview = selection is "disks" or "development";
        var current = overview ? selection : selected.Id;
        if (visited != current)
        {
            // «Poner al día» opens finals to choose their folders, not to see the graph.
            if (visited.Length == 0) now = current == "finals";
            visited = current;
            detailScroll.ChangeView(null, 0, null, true);
        }
        // Asked before anything is taken away: the keyboard jumps to whatever comes next as soon as its control goes.
        var had = editor is not null && SuiteKit.HasFocus(stage);
        var pending = items.Where(i => i.Flow == selected.Preset).ToList();
        SuiteKit.KeepingFocus(root, () =>
        {
            RenderSidebar(flows, user, items, current, showDevelopment);
            RenderTabs(overview, pending.Count);
        });

        if (!overview && !now && state.Calls.IsLive && FlowStore.Flow(selected.Id) is not null)
        {
            if (editor is not null && edited == selected.Id) { editor.Update(selected); return; }
            // Saved as a variant: the keyboard goes on in the new canvas.
            editor = new FlowEditor(state, selected);
            edited = selected.Id;
            if (had) editor.TakeFocus();
            detail.Children.Clear();
            stage.Child = editor.Root;
            return;
        }
        editor = null;
        edited = "";
        detail.Children.Clear();
        FinalsSection = null;
        if (!ReferenceEquals(stage.Child, detailScroll)) stage.Child = detailScroll;
        if (current == "development")
        {
            detail.Children.Add(PageHeader.Build(Loc.T("Lo que falta"), Loc.T("Lo que falta construir o probar con equipo real, por flujo. Se apaga en Ajustes → Diagnóstico.")));
            detail.Children.Add(FlowParts.DevelopmentGaps(this, flows.Where(f => f.Base is null).ToList()));
        }
        else if (current == "disks")
        {
            detail.Children.Add(PageHeader.Build(Loc.T("Discos y flujos"), Loc.T("Qué flujo usa cada disco y para qué. Se elige en Ajustes, en Discos y en Conversaciones.")));
            detail.Children.Add(FlowParts.DiskFlowMap(this, flows));
        }
        else if (!now) RenderWithoutGraph(selected);
        else
        {
            detail.Children.Add(PageHeader.Build(selected.Title, selected.Summary));
            detail.Children.Add(FlowParts.Now(this, pending));
            detail.Children.Add(FlowParts.DisksAndNext(this, selected));
            if (selected.Preset == "finals")
            {
                var folders = FlowParts.FinalsFolders(this);
                FinalsSection = folders;
                detail.Children.Add(folders);
                detail.Children.Add(FlowParts.FinalsRetirement(this));
            }
            if (selected.Preset == "drone") detail.Children.Add(Nuun.Pages.Ingest.MissionViews.ArchivedReview(state));
            if (selected.Preset is "camera" or "drone" or "photos") detail.Children.Add(FlowParts.Recognition(state));
        }
    }

    /// <summary>The recipe has not been read, or it does not draw this flow.</summary>
    void RenderWithoutGraph(ProductFlow selected)
    {
        detail.Children.Add(PageHeader.Build(selected.Title, selected.Summary));
        if (!state.Calls.IsLive) detail.Children.Add(Banner.Build(BannerTone.Info, Loc.T("Maqueta: sin el motor de nüün no hay receta que dibujar ni discos que comparar.")));
        else if (FlowData.RecipeError is { Length: > 0 } reason) detail.Children.Add(FlowInspector.Warning(Loc.F("La receta guardada no se puede dibujar: {0}", reason)));
        else if (FlowData.Recipe is null)
        {
            var reading = LibraryKit.Spinner(20);
            reading.HorizontalAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetName(reading, Loc.T("Leyendo la receta"));
            detail.Children.Add(reading);
        }
        else detail.Children.Add(UI.Text(Loc.T("La receta no declara bloques para este flujo."), TextRole.Muted, 13));
    }

    void RenderTabs(bool overview, int pending)
    {
        tabsHost.Visibility = overview ? Visibility.Collapsed : Visibility.Visible;
        var key = $"{now} {pending}";
        if (tabsDrawn == key) return;
        tabsDrawn = key;
        SuiteKit.KeepingFocus(tabs, () =>
        {
            tabs.Children.Clear();
            void Tab(string tag, string title, string glyph, bool value, string? spoken = null)
            {
                var tab = UI.Toggle(title, now == value, () =>
                {
                    now = value;
                    // The toggle flips itself: the chosen one stays chosen.
                    tabsDrawn = "";
                    Render();
                }, glyph);
                tab.Tag = tag;
                if (spoken is not null) AutomationProperties.SetName(tab, spoken);
                tabs.Children.Add(tab);
            }
            Tab("tab.graph", Loc.T("Flujo"), Glyphs.Flows, false);
            Tab("tab.now", pending > 0 ? $"{Loc.T("Ahora")} · {pending}" : Loc.T("Ahora"), "\uE823", true,
                pending > 0 ? Loc.F("{0}, {1} pendientes", Loc.T("Ahora"), pending) : null);
        });
    }

    void RenderSidebar(IReadOnlyList<ProductFlow> flows, IReadOnlyList<ProductFlow> user, IReadOnlyList<FlowItem> items, string current, bool showDevelopment)
    {
        bool InUse(string id) => J.B(FlowStore.Flow(id), "active");
        var gaps = flows.Sum(f => f.Gaps.Count);
        var key = string.Join("\n", flows.Select(f => $"{f.Id} {f.Title} {FlowStore.Unsaved(f.Id)} {InUse(f.Id)} {items.Count(i => i.Flow == f.Id)}")
            .Concat(user.Select(f => f.Id)).Append(current).Append($"{showDevelopment} {gaps}"));
        if (sidebarDrawn == key) return;
        sidebarDrawn = key;
        SuiteKit.KeepingFocus(sidebar, () =>
        {
            sidebar.Children.Clear();
            sidebar.Children.Add(Entry("disks", FlowWords.Glyph("externaldrive.connected.to.line.below"), Loc.T("Discos y flujos"), null, current));
            sidebar.Children.Add(UI.Rule());
            foreach (var flow in user)
            {
                var count = items.Count(i => i.Flow == flow.Id);
                sidebar.Children.Add(Entry(flow.Id, flow.Glyph, flow.Title, count > 0 ? count : null, current, unsaved: FlowStore.Unsaved(flow.Id)));
                foreach (var own in flows.Where(f => f.Base == flow.Id))
                    sidebar.Children.Add(Entry(own.Id, null, own.Title, null, current, unsaved: FlowStore.Unsaved(own.Id), inUse: InUse(own.Id)));
            }
        });
        SuiteKit.KeepingFocus(development, () =>
        {
            development.Children.Clear();
            development.Visibility = showDevelopment ? Visibility.Visible : Visibility.Collapsed;
            if (!showDevelopment) return;
            development.Children.Add(UI.Rule());
            var label = UI.Text(Loc.T("En desarrollo"), TextRole.Label, 11);
            label.Margin = new Thickness(10, 0, 10, 0);
            development.Children.Add(label);
            development.Children.Add(Entry("development", FlowWords.Glyph("hammer"), Loc.T("Lo que falta"), gaps, current, muted: true));
        });
    }

    /// <summary>
    /// A sidebar row: symbol, name and its count; the selected one stands out, as on Mac. A variant goes without a symbol,
    /// under its preset, with a mark when Ingreso starts with it.
    /// </summary>
    UIElement Entry(string id, string? glyph, string title, int? count, string current, bool muted = false, bool unsaved = false, bool inUse = false)
    {
        var selected = id == current;
        var name = new TextBlock
        {
            Text = title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            FontWeight = selected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
        };
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (glyph is not null)
        {
            var icon = UI.Icon(glyph, 14);
            icon.ClearValue(FontIcon.ForegroundProperty);
            row.Children.Add(icon);
        }
        else name.MaxWidth = 170;
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        var marks = UI.Row(6);
        var spoken = title;
        if (count is { } n)
        {
            var badge = UI.Text(n.ToString(System.Globalization.CultureInfo.InvariantCulture), TextRole.Label, 11);
            badge.Foreground = ThemeService.Current.Brush(muted ? "muted" : "accentText");
            // On the selected row, its own color: some skins fill it with the accent.
            if (selected) badge.ClearValue(TextBlock.ForegroundProperty);
            badge.VerticalAlignment = VerticalAlignment.Center;
            marks.Children.Add(badge);
            spoken = Loc.F("{0}, {1} pendientes", title, n);
        }
        if (unsaved) Mark("\uF127", 7, "warning", Loc.T("Cambios sin guardar"));
        if (inUse) Mark(Glyphs.Check, 11, "accentText", Loc.T("En uso"));
        Grid.SetColumn(marks, 2);
        row.Children.Add(marks);
        void Mark(string sign, double size, string role, string says)
        {
            var mark = UI.Icon(sign, size, role);
            if (selected) mark.ClearValue(IconElement.ForegroundProperty);
            mark.VerticalAlignment = VerticalAlignment.Center;
            ToolTipService.SetToolTip(mark, says);
            marks.Children.Add(mark);
            spoken += ", " + says;
        }
        var toggle = new NuToggle
        {
            Content = row, IsChecked = selected, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 6, 10, 6), Tag = "flow." + id,
        };
        AutomationProperties.SetName(toggle, spoken);
        // Beside the row: above it, it would take the click meant for the row it covers.
        if (glyph is null) ToolTipService.SetToolTip(toggle, new ToolTip { Content = title, Placement = PlacementMode.Right });
        toggle.Click += (_, _) =>
        {
            // The toggle flips itself: the chosen one stays chosen.
            sidebarDrawn = "";
            Select(id);
        };
        return toggle;
    }

    // ---------- Reading from the engine ----------

    /// <summary>
    /// The recipe and the conversations' disks once per engine, and finals (names and sizes only, at most every 15 minutes:
    /// the same check Inicio makes on Mac). Each read that arrives draws the page again.
    /// </summary>
    void Load()
    {
        if (!state.Calls.IsLive) return;
        _ = LoadAsync(state.Calls);
        CheckFinals(force: false);
    }

    async Task LoadAsync(IEngineCalls calls)
    {
        await FlowStore.LoadAsync(state);
        if (FlowData.Conversations is not null || readingConversations) return;
        readingConversations = true;
        try
        {
            FlowData.Conversations = await calls.ReadAsync("conversations_status");
            Render();
        }
        catch (EngineFailure) { FlowData.Conversations = null; }
        finally { readingConversations = false; }
    }

    bool readingConversations;

    /// <summary>`finals_status` against the archive the plans use; only with an archive and an editing disk connected.</summary>
    public void CheckFinals(bool force)
    {
        var calls = state.Calls;
        if (!calls.IsLive || FlowData.FinalsChecking || state.Busy) return;
        if (!force && FlowData.FinalsCheckedAt is { } last && DateTimeOffset.UtcNow - last < TimeSpan.FromMinutes(15)) return;
        var volumes = state.Snapshot.Volumes;
        if (!volumes.Any(v => v.Role == VolumeRole.Archive && v.Online) || !volumes.Any(v => v.Role == VolumeRole.Work && v.Online))
        {
            FlowData.Finals = null;
            return;
        }
        _ = CheckFinalsAsync(calls);
    }

    async Task CheckFinalsAsync(IEngineCalls calls)
    {
        FlowData.FinalsChecking = true;
        FlowData.FinalsCheckedAt = DateTimeOffset.UtcNow;
        Render();
        try
        {
            var parameters = FlowCatalog.Archive(state) is { } archive ? new JsonObject { ["archive"] = archive.Name } : null;
            FlowData.Finals = await calls.ReadAsync("finals_status", parameters);
        }
        catch (EngineFailure failure)
        {
            if (failure.Code == "cancelled") FlowData.FinalsCheckedAt = null;
            else state.Report(EngineWrites.Explain(failure));
        }
        finally
        {
            FlowData.FinalsChecking = false;
        }
        Render();
    }

    /// <summary>`set_finals_folder`: a subfolder by name, `""` for none, or null to detect it again; then compare again.</summary>
    public async Task SetFinalsFolderAsync(string profile, string? folder)
    {
        var parameters = new JsonObject { ["profile"] = profile, ["folder"] = folder is null ? null : JsonValue.Create(folder) };
        var failure = await state.OperateAsync(Loc.T("Guardando la carpeta de publicados"), () => state.Calls.WriteAsync("set_finals_folder", parameters));
        if (failure is not null) { state.Report(failure); return; }
        CheckFinals(force: true);
    }
}
