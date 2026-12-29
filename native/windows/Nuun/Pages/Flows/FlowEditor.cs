using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Commands;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Engine;
using Nuun.Core.Flows;
using Nuun.Core.Library;
using Nuun.Core.Localization;
using Nuun.Pages.Library;
using Nuun.Ui;
using Windows.System;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace Nuun.Pages.Flows;

/// <summary>
/// A flow as a canvas (FlowEditor.swift; docs/features/flow-editor.md, F2 and F3). Presets never change: the first option
/// changed starts a variant, which the engine checks and keeps. What each block admits comes from the recipe (`editable`),
/// and what can be connected, added or removed, from `flow_check`; never from here.
/// </summary>
sealed class FlowEditor
{
    /// <summary>Narrower than this, the panel goes under the canvas.</summary>
    const double SideBySide = 560, PanelWidth = 256, OneBar = 720;

    static readonly GridLength Rest = new(1, GridUnitType.Star);
    static readonly Dictionary<string, IReadOnlySet<string>> NoTargets = [];

    readonly AppState state;
    readonly string id;
    readonly NodeCanvas canvas;
    readonly Border divider = new() { Background = ThemeService.Current.Brush("line") };

    // What is on screen.
    ProductFlow product;
    JsonNode? flow;
    FlowDraft seen;
    FlowCheck? check;
    CancellationTokenSource? checking;
    FlowTrial? trial;
    string trialGroup = "", trialError = "";
    bool trying;
    int trials;
    bool confirming;

    // The bar.
    readonly Grid bar = new() { ColumnSpacing = Space.S8, RowSpacing = Space.S8, Padding = new Thickness(14, 8, 14, 8) };
    readonly StackPanel actions;
    readonly TextBox name;
    readonly StackPanel presetName;
    readonly TextBlock shownName;
    readonly StackPanel inUse;
    readonly NuButton use, undo, redo, tryIt, duplicate, discard, save;
    readonly TextBlock saveText = new();
    readonly Grid tryHost;
    readonly ProgressRing saving = LibraryKit.Spinner();

    // The panel. What is being typed in is never drawn again while it stays on screen.
    readonly ScrollViewer scroll;
    readonly Border error = new();
    readonly Border shown = new();
    readonly StackPanel picked = UI.Column(14);
    readonly StackPanel whole, above = UI.Column(14), written, below = UI.Column(14);
    readonly Dictionary<string, TextBox> fields = [];
    readonly Border profileHost = new();
    string pickedDrawn = "", aboveDrawn = "", belowDrawn = "", profilesDrawn = "", errorDrawn = "", subject = "";
    bool waiting;

    public Grid Root { get; } = new();

    public FlowEditor(AppState state, ProductFlow product)
    {
        this.state = state;
        this.product = product;
        id = product.Id;
        flow = FlowStore.Flow(id);
        seen = Edit.Draft;
        FlowStore.Error = "";

        canvas = new NodeCanvas(FlowStore.Node, product.Title, Loc.T, FlowStore.Views.TryGetValue(id, out var view) ? view : null);
        canvas.SelectionChanged += () =>
        {
            if ((canvas.Selection is not null || canvas.Picked is not null) && EndTrial()) DrawCanvas();
            DrawSoon();
        };
        canvas.Moved += places => Change(edit => edit.Place(places));
        canvas.Arranged += () => Change(edit => edit.Place(FlowStore.Arranged(Graph)));
        canvas.Removing += node => Remove(node);
        canvas.Viewed += next => FlowStore.Views[id] = next;
        canvas.Opened += () => Root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (scroll is not null && FocusManager.FindFirstFocusableElement(scroll) is Control first) first.Focus(FocusState.Keyboard);
        });

        // ----- The bar -----
        name = new TextBox { PlaceholderText = Loc.T("Nombre del flujo"), Width = 220, IsSpellCheckEnabled = false, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(name, Loc.T("Nombre del flujo"));
        name.TextChanged += (_, _) => { if (name.Text != Edit.Draft.Title) Change(edit => edit.Rename(name.Text)); };
        shownName = UI.Text(product.Title, TextRole.Heading, 15);
        shownName.TextWrapping = TextWrapping.NoWrap;
        shownName.TextTrimming = TextTrimming.CharacterEllipsis;
        shownName.MaxWidth = 260;
        presetName = UI.Row(Space.S8, shownName, UI.Text(Loc.T("Preset"), TextRole.Muted, 12));
        foreach (var child in presetName.Children.OfType<FrameworkElement>()) child.VerticalAlignment = VerticalAlignment.Center;
        inUse = UI.Row(Space.S4, UI.Icon(Glyphs.Check, 12, "accentText"), UI.Colored(Loc.T("En uso"), "accentText", 12));
        ToolTipService.SetToolTip(inUse, Loc.T("Ingreso empieza con este flujo"));
        use = Compact(UI.Button(Loc.T("Usar en Ingreso"), () => _ = FlowStore.ActAsync(state, "flow_activate", id)), Loc.T("Ingreso empezará con este flujo en vez del actual"));
        var naming = UI.Row(Space.S8, name, presetName, inUse, use);
        inUse.VerticalAlignment = presetName.VerticalAlignment = use.VerticalAlignment = VerticalAlignment.Center;

        undo = Compact(LibraryKit.IconButton("\uE7A7", Loc.T("Deshacer"), Undo), Loc.T("Deshacer") + " (Ctrl+Z)");
        redo = Compact(LibraryKit.IconButton("\uE7A6", Loc.T("Rehacer"), Redo), Loc.T("Rehacer") + " (Ctrl+Y)");
        tryIt = Compact(UI.Button(Loc.T("Probar"), Try));
        // The host answers for the button when it is off: a disabled control has no tooltip.
        tryHost = new Grid { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent) };
        tryHost.Children.Add(tryIt);
        duplicate = Compact(LibraryKit.IconButton("\uE8C8", Loc.T("Duplicar como otro flujo"), Duplicate), Loc.T("Duplicar como otro flujo") + " (Ctrl+D)");
        discard = Compact(UI.Button(Loc.T("Descartar"), () => FlowStore.Discard(flow)));
        save = Compact(UI.Button("", Save, prominent: true));
        save.Content = saveText;
        actions = UI.Row(6, saving, undo, redo, tryHost, duplicate, discard, save);
        saving.VerticalAlignment = VerticalAlignment.Center;
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = Rest });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bar.Children.Add(naming);
        bar.Children.Add(actions);
        bar.SizeChanged += (_, e) => ArrangeBar(e.NewSize.Width);
        ArrangeBar(OneBar);

        // ----- The panel -----
        written = FlowInspector.Group(Loc.T("Llegan escritos"), Field("project", Loc.T("Proyecto")), profileHost,
            Field("country", Loc.T("País")), Field("city", Loc.T("Ciudad")), FlowInspector.Caption(Loc.T("Se pueden cambiar en cada ingreso.")));
        written.Spacing = Space.S8;
        whole = UI.Column(14, above, written, below);
        SuiteKit.Announce(error);
        scroll = new ScrollViewer
        {
            Content = UI.Column(0, error, shown), Padding = new Thickness(14), HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        AutomationProperties.SetName(scroll, Loc.T("Opciones del flujo"));

        var body = new Grid();
        for (var i = 0; i < 3; i++)
        {
            body.ColumnDefinitions.Add(new ColumnDefinition());
            body.RowDefinitions.Add(new RowDefinition());
        }
        foreach (var part in new UIElement[] { canvas, divider, scroll }) body.Children.Add(part);
        body.SizeChanged += (_, e) => Arrange(body, e.NewSize.Width, e.NewSize.Height);
        Arrange(body, 800, 600);

        foreach (var height in new[] { GridLength.Auto, GridLength.Auto, Rest }) Root.RowDefinitions.Add(new RowDefinition { Height = height });
        var line = new Border { Height = 1, Background = ThemeService.Current.Brush("line") };
        Grid.SetRow(line, 1);
        Grid.SetRow(body, 2);
        Root.Children.Add(bar);
        Root.Children.Add(line);
        Root.Children.Add(body);

        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        const VirtualKeyModifiers control = VirtualKeyModifiers.Control;
        Accelerate(VirtualKey.Z, control, true, Undo);
        Accelerate(VirtualKey.Z, control | VirtualKeyModifiers.Shift, true, Redo);
        Accelerate(VirtualKey.Y, control, true, Redo);
        Accelerate(VirtualKey.D, control, false, Duplicate);
        Accelerate(VirtualKey.S, control, false, Save);

        Root.Unloaded += (_, _) => { checking?.Cancel(); EndTrial(); };
        Update(product);
        AskCheck();
    }

    static NuButton Compact(NuButton button, string? help = null)
    {
        button.Padding = new Thickness(8, 4, 8, 4);
        button.VerticalAlignment = VerticalAlignment.Center;
        if (help is not null) ToolTipService.SetToolTip(button, help);
        return button;
    }

    /// <param name="typed">A key a text field uses too: while one is being typed in, it is the field's.</param>
    void Accelerate(VirtualKey key, VirtualKeyModifiers modifiers, bool typed, Action run)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) =>
        {
            if (typed && Root.XamlRoot is { } window && VirtualKeys.IsTextInput(FocusManager.GetFocusedElement(window))) return;
            e.Handled = true;
            if (!FlowStore.Saving && !confirming) run();
        };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    void ArrangeBar(double width)
    {
        var one = width >= OneBar;
        Grid.SetColumn(actions, one ? 1 : 0);
        Grid.SetRow(actions, one ? 0 : 1);
        Grid.SetColumnSpan(actions, one ? 1 : 2);
        bar.RowSpacing = one ? 0 : Space.S8;
    }

    void Arrange(Grid body, double width, double height)
    {
        var side = width >= SideBySide;
        GridLength zero = new(0);
        body.ColumnDefinitions[0].Width = Rest;
        body.ColumnDefinitions[1].Width = side ? new GridLength(1) : zero;
        body.ColumnDefinitions[2].Width = side ? new GridLength(PanelWidth) : zero;
        body.RowDefinitions[0].Height = Rest;
        body.RowDefinitions[1].Height = side ? zero : new GridLength(1);
        body.RowDefinitions[2].Height = side ? zero : new GridLength(Math.Min(240, height * 0.5));
        Grid.SetColumn(divider, side ? 1 : 0);
        Grid.SetRow(divider, side ? 0 : 1);
        Grid.SetColumn(scroll, side ? 2 : 0);
        Grid.SetRow(scroll, side ? 0 : 2);
    }

    /// <summary>Gives the keyboard to the canvas once it is on screen.</summary>
    public void TakeFocus() => canvas.Loaded += (_, _) => canvas.Focus(FocusState.Programmatic);

    // ---------- What it knows ----------

    FlowEditing Edit => FlowStore.Edit(flow);
    /// <summary>It can start from Ingreso, so it can be changed.</summary>
    bool Editable => J.B(flow, "plannable");
    FlowGraph Graph => FlowStore.Graph(flow, Edit.Draft);
    /// <summary>What the engine offers, only while it is about what is on the canvas.</summary>
    FlowCheck? Offered => check is { } found && found.Graph.Equals(Graph) ? found : null;
    /// <summary>A preset as it is has nothing to correct.</summary>
    IReadOnlyList<FlowProblem> Problems => Edit.IsDirty && check is { } found ? found.Problems : [];
    string Title(string node) => product.Blocks.TryGetValue(node, out var block) ? block.Title : node;
    string Words(FlowProblem problem) => FlowTexts.Problem(problem.Code, Title(problem.Other));
    JsonNode? Block(string node) => FlowStore.Library(flow).FirstOrDefault(block => J.S(block, "id") == node);

    void Change(Action<FlowEditing> change) => FlowStore.Change(state, flow, change);

    // ---------- Drawing ----------

    /// <summary>The recipe, the draft or what is connected changed.</summary>
    public void Update(ProductFlow now)
    {
        product = now;
        flow = FlowStore.Flow(id) ?? flow;
        var draft = Edit.Draft;
        if (!draft.Equals(seen))
        {
            seen = draft;
            EndTrial();
            AskCheck();
        }
        DrawBar();
        DrawCanvas();
        DrawSoon();
    }

    void DrawBar()
    {
        var edit = Edit;
        bool idle = !FlowStore.Saving, dirty = edit.IsDirty, own = edit.Draft.Id is not null;
        static Visibility When(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        if (name.Text != edit.Draft.Title) name.Text = edit.Draft.Title;
        name.Visibility = When(own || dirty);
        name.IsEnabled = idle && Editable;
        shownName.Text = product.Title;
        presetName.Visibility = When(!own && !dirty);
        var active = J.B(flow, "active");
        inUse.Visibility = When(Editable && !dirty && active);
        use.Visibility = When(Editable && !dirty && !active);
        use.IsEnabled = idle;
        saving.Visibility = When(!idle);
        undo.IsEnabled = idle && edit.CanUndo;
        redo.IsEnabled = idle && edit.CanRedo;
        var sources = FlowStore.Sources(state, flow);
        tryHost.Visibility = duplicate.Visibility = When(Editable);
        tryIt.IsEnabled = idle && sources.Count > 0 && !trying && Problems.Count == 0;
        var help = sources.Count == 0 ? Loc.T("Conecta una fuente para probar este flujo") : Loc.T("Arma el plan con lo conectado, sin copiar ni borrar nada");
        ToolTipService.SetToolTip(tryIt, help);
        ToolTipService.SetToolTip(tryHost, help);
        AutomationProperties.SetHelpText(tryIt, help);
        duplicate.IsEnabled = idle && Problems.Count == 0;
        discard.Visibility = save.Visibility = When(Editable && dirty);
        discard.IsEnabled = idle;
        save.IsEnabled = idle && Problems.Count == 0;
        saveText.Text = own ? Loc.T("Guardar") : Loc.T("Guardar como mío");
        AutomationProperties.SetName(save, saveText.Text);
        ToolTipService.SetToolTip(save, saveText.Text + " (Ctrl+S)");
    }

    void DrawCanvas()
    {
        var edit = Edit;
        var draft = edit.Draft;
        var graph = Graph;
        var problems = Problems;
        var library = new Dictionary<string, JsonNode?>();
        foreach (var block in FlowStore.Library(flow)) library.TryAdd(J.S(block, "id"), block);
        var blocks = product.Blocks;
        bool Quiet(string node) => draft.IsOff(library.GetValueOrDefault(node)) || blocks.TryGetValue(node, out var block) && block.Step == FlowStep.Missing;
        NodeFace Face(string node, bool isPicked)
        {
            var block = library.GetValueOrDefault(node);
            var problem = problems.FirstOrDefault(p => p.Block == node);
            return FlowInspector.Face(node, blocks.GetValueOrDefault(node), FlowTexts.Note(block, draft, disk => FlowStore.Disk(state, disk)),
                draft.IsOff(block), isPicked, problem is null ? "" : Words(problem));
        }
        var lit = trial?.Groups.FirstOrDefault(way => way.Id == trialGroup);
        canvas.Show(new NodeGraph(graph.Columns.SelectMany(column => column).ToList(),
            graph.Links.Select(link => new NodeEdge(link, Quiet(link.From) || Quiet(link.To))).ToList(),
            edit.Places, Face, Wiring(), lit is null ? null : new NodeLit(lit.Nodes, lit.Links)));
    }

    /// <summary>What can change on the canvas, as the engine answered for this same graph.</summary>
    NodeWiring? Wiring()
    {
        if (!Editable || FlowStore.Saving) return null;
        var offered = Offered;
        return new NodeWiring(offered?.Targets ?? NoTargets, Offers, link => FlowStore.Connect(state, flow, Graph.With(link)), Cut,
            (node, from, to, point) => { if (Add(node, from, to, point)) canvas.Select(node); });
    }

    IReadOnlyList<NodeOffer> Offers(string? from, string? to) => (Offered?.Additions ?? [])
        .Where(item => item.From == from && item.To == to && product.Blocks.ContainsKey(item.Node))
        .Select(item => new NodeOffer(item.Node, product.Blocks[item.Node].Title, product.Blocks[item.Node].Glyph)).ToList();

    // ---------- What it does ----------

    void Undo() => Change(edit => edit.Undo());
    void Redo() => Change(edit => edit.Redo());

    void Save()
    {
        if (Editable && Problems.Count == 0) _ = FlowStore.SaveAsync(state, flow);
    }

    void Duplicate()
    {
        if (Editable && Problems.Count == 0) _ = FlowStore.DuplicateAsync(state, flow);
    }

    bool Add(string node, string? from, string? to, NodePoint? point = null)
    {
        if (FlowStore.Saving || Offered?.Addition(node, from, to) is not { } place) return false;
        FlowStore.Connect(state, flow, place.Graph, point);
        return true;
    }

    void Cut(NodeLink link)
    {
        canvas.Select(null);
        FlowStore.Connect(state, flow, Graph.Without(link));
    }

    /// <summary>Supr takes away the steps that admit it; the others stay, and the panel says why.</summary>
    void Remove(string node)
    {
        if (!Editable || FlowStore.Saving || Offered is not { } offered || !offered.Removals.TryGetValue(node, out var left)) return;
        canvas.Select(null);
        FlowStore.Connect(state, flow, left);
    }

    /// <summary>What is wrong with the draft. Typing waits; a new connection is asked at once, so the next one can be pulled.</summary>
    async void AskCheck()
    {
        checking?.Cancel();
        if (!Editable) return;
        var asked = checking = new CancellationTokenSource();
        var draft = Edit.Draft;
        var graph = Graph;
        if (check is { } known && known.Graph.Equals(graph)) await Task.Delay(250);
        if (asked.IsCancellationRequested) return;
        var found = await FlowStore.CheckAsync(state, draft, graph);
        if (asked.IsCancellationRequested) return;
        check = found;
        DrawBar();
        DrawCanvas();
        DrawSoon();
    }

    async void Delete()
    {
        if (confirming || FlowStore.Saving) return;
        confirming = true;
        var sure = false;
        try
        {
            sure = await SkinDialog.ConfirmAsync(Root.XamlRoot, Loc.F("¿Eliminar «{0}»?", Edit.Draft.Title),
                Loc.T("Ingreso vuelve a usar el preset. Los respaldos hechos con este flujo no cambian."), Loc.T("Eliminar flujo"), destructive: true);
        }
        finally { confirming = false; }
        if (sure) await FlowStore.ActAsync(state, "flow_delete", id);
    }

    // ---------- Trying it ----------

    void Try()
    {
        var sources = FlowStore.Sources(state, flow);
        if (sources.Count == 1) Run(sources[0]);
        if (sources.Count < 2) return;
        var menu = new MenuFlyout();
        foreach (var source in sources) menu.Items.Add(LibraryKit.Item(source.Name, () => Run(source)));
        menu.ShowAt(tryIt);
    }

    async void Run((string Path, string Name) source)
    {
        var draft = Edit.Draft;
        canvas.Select(null);
        EndTrial();
        trying = true;
        var mine = trials;
        DrawBar();
        DrawCanvas();
        DrawSoon();
        try
        {
            var found = await FlowStore.TryAsync(state, draft, source.Path, source.Name);
            // Changed or closed meanwhile: it is about another flow.
            if (mine != trials) return;
            trial = found;
            trialGroup = found.Groups.Count > 0 ? found.Groups[0].Id : "";
        }
        catch (EngineFailure failure)
        {
            if (mine != trials) return;
            trialError = FlowTexts.TrialFailure(failure);
        }
        trying = false;
        DrawBar();
        DrawCanvas();
        DrawSoon();
    }

    /// <summary>Whether there was one on screen.</summary>
    bool EndTrial()
    {
        var had = trial is not null || trying || trialError.Length > 0;
        trials++;
        trial = null;
        trialError = "";
        trying = false;
        if (had) DrawBar();
        return had;
    }

    // ---------- The panel ----------

    /// <summary>After what is happening now: a control that asked for a change is never taken away in the middle of its own event.</summary>
    void DrawSoon()
    {
        if (waiting) return;
        waiting = true;
        Root.DispatcherQueue.TryEnqueue(() =>
        {
            waiting = false;
            DrawPanel();
        });
    }

    void DrawPanel()
    {
        if (errorDrawn != FlowStore.Error)
        {
            errorDrawn = FlowStore.Error;
            error.Child = errorDrawn.Length == 0 ? null : FlowInspector.Warning(errorDrawn, 12);
            error.Margin = new Thickness(0, 0, 0, errorDrawn.Length == 0 ? 0 : 14);
        }
        var had = SuiteKit.HasFocus(scroll);
        if (trial is not null || trying || trialError.Length > 0) Pick("trial", $"{trials}\n{trying}\n{trialError}\n{trialGroup}", TrialPanel);
        else if (canvas.Selection is { } node && Block(node) is { } block && Graph.Nodes.Contains(node)) DrawBlock(node, block);
        else if (canvas.Picked is { } link && Graph.Links.Contains(link))
            Pick($"link {link.From} {link.To}", string.Join("\n", OffersKey(link.From, link.To), Editable, FlowStore.Saving), () => Connection(link));
        else DrawWhole();
        // What had the keyboard went away with what was drawn: the canvas takes it.
        if (had) Root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => { if (!SuiteKit.HasFocus(Root)) canvas.Focus(FocusState.Programmatic); });
    }

    /// <summary>Shows a part, from its top when it is about something else.</summary>
    void Show(string what, UIElement part)
    {
        if (!ReferenceEquals(shown.Child, part)) shown.Child = part;
        if (subject == what) return;
        subject = what;
        scroll.ChangeView(null, 0, null, true);
    }

    /// <summary>A part that is drawn again whole, and only when <paramref name="key"/> says something else.</summary>
    void Pick(string what, string key, Func<IEnumerable<UIElement>> draw)
    {
        Show(what, picked);
        Fill(picked, ref pickedDrawn, what + "\n" + key, draw);
    }

    static void Fill(StackPanel panel, ref string drawn, string key, Func<IEnumerable<UIElement>> draw)
    {
        if (drawn == key) return;
        drawn = key;
        SuiteKit.KeepingFocus(panel, () =>
        {
            panel.Children.Clear();
            foreach (var element in draw()) panel.Children.Add(element);
        });
    }

    string OffersKey(string? from, string? to) => string.Join(",", Offers(from, to).Select(offer => offer.Id + offer.Title));
    string ProblemsKey(Func<FlowProblem, bool> which) => string.Join(",", Problems.Where(which).Select(p => $"{p.Block} {Words(p)} {p.Fix is not null}")) + (Offered is null);

    // ----- A step -----

    void DrawBlock(string node, JsonNode block)
    {
        var draft = Edit.Draft;
        var shownBlock = product.Blocks.GetValueOrDefault(node);
        var links = Graph.Links.Where(link => link.From == node || link.To == node).ToList();
        var targets = (Offered?.Targets.GetValueOrDefault(node) ?? new HashSet<string>()).Order(StringComparer.Ordinal).ToList();
        var removable = Offered?.Removals.ContainsKey(node) == true;
        var key = string.Join("\n", draft.Blocks.GetValueOrDefault(node)?.ToJsonString() ?? "", ProblemsKey(p => p.Block == node), string.Join(",", links),
            string.Join(",", targets), removable, FlowStore.Saving, string.Join(",", state.Volumes.Select(v => v.Id + v.Name)), shownBlock?.Step, shownBlock?.Title);
        Pick("block " + node, key, () =>
        {
            var parts = FlowInspector.Block(state, block, shownBlock, draft, Editable, Solve(node),
                (option, value) => Change(edit => edit.Set(option, value, block)), () => Change(edit => edit.Restore(node))).ToList();
            if (Editable) parts.Add(Connections(node, links, targets, J.B(block, "removable"), removable));
            return parts;
        });
    }

    /// <summary>What is wrong in a step (or in the whole flow, without one), with its way out when there is one.</summary>
    List<UIElement> Solve(string node)
    {
        var found = new List<UIElement>();
        foreach (var problem in Problems.Where(p => p.Block == node))
        {
            var line = UI.Column(Space.S4, FlowInspector.Warning(Words(problem)));
            if (problem.Fix is { } fix && Offered is not null)
                line.Children.Add(Working(FlowInspector.Small(Loc.T("Arreglar"), () => FlowStore.Connect(state, flow, fix), tag: "fix " + problem.Code)));
            found.Add(line);
        }
        return found;
    }

    static NuButton Working(NuButton button, bool works = true)
    {
        button.IsEnabled = works && !FlowStore.Saving;
        return button;
    }

    /// <summary>The connections of a node, for who does not pull them with the pointer.</summary>
    StackPanel Connections(string node, List<NodeLink> links, List<string> targets, bool removable, bool removes)
    {
        var column = FlowInspector.Group(Loc.T("Conexiones"));
        foreach (var link in links)
        {
            var next = link.From == node;
            var other = Title(next ? link.To : link.From);
            var icon = UI.Icon(next ? "\uE72A" : "\uE72B", 11, "muted");
            AutomationProperties.SetName(icon, next ? Loc.T("Sigue a") : Loc.T("Viene de"));
            icon.VerticalAlignment = VerticalAlignment.Center;
            var text = UI.Text(other, TextRole.Body, 13);
            text.VerticalAlignment = VerticalAlignment.Center;
            var cut = LibraryKit.IconButton("\uE738", Loc.T("Quitar conexión"), () => Cut(link));
            cut.Padding = new Thickness(5);
            AutomationProperties.SetName(cut, $"{Loc.T("Quitar conexión")}: {other}");
            var row = UI.Columns((icon, GridLength.Auto), (text, Rest), (Working(cut), GridLength.Auto));
            row.ColumnSpacing = 6;
            column.Children.Add(row);
        }
        if (targets.Count > 0)
        {
            var connect = LibraryKit.MenuButton(Loc.T("Conectar con…"), "\uE71B", Loc.T("Conectar con…"), menu =>
            {
                foreach (var target in targets)
                    menu.Items.Add(LibraryKit.Item(Title(target), () => FlowStore.Connect(state, flow, Graph.With(new NodeLink(node, target))), product.Blocks.GetValueOrDefault(target)?.Glyph));
            });
            connect.Tag = "connect";
            connect.Padding = new Thickness(8, 3, 8, 3);
            connect.HorizontalAlignment = HorizontalAlignment.Left;
            column.Children.Add(Working(connect));
        }
        if (removable) column.Children.Add(Working(FlowInspector.Small(Loc.T("Quitar este paso"), () => Remove(node), destructive: true), removes));
        else column.Children.Add(FlowInspector.Caption(Loc.T("Este paso siempre ocurre: no se puede quitar.")));
        return column;
    }

    // ----- A connection -----

    IEnumerable<UIElement> Connection(NodeLink link)
    {
        yield return FlowInspector.Group(Loc.T("Conexión"), UI.Text(Loc.F("De «{0}» a «{1}»", Title(link.From), Title(link.To)), TextRole.Body, 13),
            Editable ? Working(FlowInspector.Small(Loc.T("Quitar conexión"), () => Cut(link), destructive: true)) : null);
        if (Adding(Loc.T("Agregar en medio"), link.From, link.To) is { } adding) yield return adding;
    }

    StackPanel? Adding(string title, string? from, string? to)
    {
        var fits = Offers(from, to);
        if (fits.Count == 0) return null;
        var column = FlowInspector.Group(title);
        foreach (var offer in fits)
            column.Children.Add(Working(FlowInspector.Small(offer.Title, () => { if (Add(offer.Id, from, to)) canvas.Go(offer.Id); }, offer.Glyph, tag: "add " + offer.Id)));
        return column;
    }

    // ----- A trial -----

    IEnumerable<UIElement> TrialPanel()
    {
        var close = LibraryKit.IconButton(Glyphs.Cancel, Loc.T("Cerrar la prueba"), () =>
        {
            EndTrial();
            DrawCanvas();
            DrawSoon();
        });
        close.Padding = new Thickness(5);
        var head = UI.Column(6, UI.Columns((FlowInspector.Header(Loc.T("Prueba")), Rest), (close, GridLength.Auto)));
        if (trying) head.Children.Add(UI.Row(Space.S8, LibraryKit.Spinner(), UI.Text(Loc.T("Armando el plan…"), TextRole.Body, 13)));
        if (trialError.Length > 0) head.Children.Add(FlowInspector.Warning(trialError));
        yield return head;
        if (trial is null) yield break;
        foreach (var element in FlowInspector.Trial(trial, trialGroup, group =>
        {
            trialGroup = group;
            DrawCanvas();
            DrawSoon();
        })) yield return element;
    }

    // ----- The whole flow -----

    TextBox Field(string key, string title)
    {
        var box = SuiteKit.Line(title, "", text => { if (text != (Edit.Draft.Defaults.GetValueOrDefault(key) ?? "")) Change(edit => edit.SetDefault(key, text)); });
        box.PlaceholderText = Loc.T("Preguntar");
        fields[key] = box;
        return box;
    }

    void DrawWhole()
    {
        Show("whole", whole);
        var draft = Edit.Draft;
        var dirty = Edit.IsDirty;
        Fill(above, ref aboveDrawn, string.Join("\n", draft.Id, product.Summary, ProblemsKey(_ => true), OffersKey(null, null), FlowStore.Saving), Above);

        written.Visibility = Editable ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (key, box) in fields)
        {
            var value = draft.Defaults.GetValueOrDefault(key) ?? "";
            if (box.Text != value) box.Text = value;
            box.IsEnabled = !FlowStore.Saving;
        }
        var profile = draft.Defaults.GetValueOrDefault("profile") ?? "";
        var profiles = string.Join("\n", profile, FlowStore.Saving, string.Join(",", state.Snapshot.Profiles.Select(p => p.Id + p.Name)));
        if (profilesDrawn != profiles)
        {
            profilesDrawn = profiles;
            var options = new List<(string Key, string Title)> { ("", Loc.T("El de Ingreso")) };
            options.AddRange(state.Snapshot.Profiles.Select(p => (p.Id, p.Name)));
            if (options.All(option => option.Key != profile)) options.Add((profile, profile));
            var choice = FlowInspector.Choice(Loc.T("Perfil"), options, profile, key => Change(edit => edit.SetDefault("profile", key)));
            choice.IsEnabled = !FlowStore.Saving;
            var had = SuiteKit.HasFocus(profileHost);
            profileHost.Child = choice;
            if (had) Root.DispatcherQueue.TryEnqueue(() => choice.Focus(FocusState.Programmatic));
        }

        Fill(below, ref belowDrawn, string.Join("\n", draft.Id, draft.Revision, dirty, FlowStore.Saving, J.At(flow, "history")?.ToJsonString(),
            J.At(FlowData.Recipe, "flows_broken")?.ToJsonString(), J.S(FlowData.Recipe, "flows_error")), Below);
    }

    IEnumerable<UIElement> Above()
    {
        var draft = Edit.Draft;
        yield return FlowInspector.Group(Loc.T("Este flujo"),
            draft.Id is null ? null : FlowInspector.Caption(Loc.F("Sale de «{0}».", FlowStore.Text(FlowStore.Preset(flow), "title"))),
            UI.Text(product.Summary, TextRole.Body, 13));
        foreach (var problem in Solve("")) yield return problem;
        // What is wrong in the nodes is said here too: with one click, the canvas goes to it.
        foreach (var node in Problems.Select(p => p.Block).Where(node => node.Length > 0).Distinct().Order(StringComparer.Ordinal))
            yield return FlowInspector.Small(Title(node), () => canvas.Go(node), "\uE7BA", tag: "problem " + node);
        if (Editable && Adding(Loc.T("Agregar"), null, null) is { } adding) yield return adding;
        if (!Editable) yield return FlowInspector.Caption(Loc.T("Este flujo todavía no se edita: aquí puedes ver qué hace cada paso y acomodar sus nodos."));
    }

    IEnumerable<UIElement> Below()
    {
        var draft = Edit.Draft;
        if (Editable)
        {
            yield return FlowInspector.Group(Loc.T("Siempre"),
                FlowInspector.Caption(Loc.T("Toda copia se verifica, la tarjeta se limpia sólo después y con tu confirmación, y un plan revisado no cambia.")));
            if (draft.Id is not null) yield return Saved(draft);
        }
        // Versions this preset no longer admits: kept, but not used.
        var broken = J.Arr(FlowData.Recipe, "flows_broken").Where(own => J.S(own, "base") == id).ToList();
        if (broken.Count > 0)
        {
            var column = FlowInspector.Group(Loc.T("Ya no se pueden usar"));
            foreach (var own in broken)
            {
                var gone = J.S(own, "id");
                var problem = J.Arr(own, "problems").FirstOrDefault();
                var delete = Working(FlowInspector.Small(Loc.T("Eliminar"), () => _ = FlowStore.ActAsync(state, "flow_delete", gone), destructive: true, tag: "delete " + gone));
                AutomationProperties.SetName(delete, $"{Loc.T("Eliminar")}: {J.S(own, "title")}");
                column.Children.Add(UI.Columns((UI.Column(1, UI.Text(J.S(own, "title"), TextRole.Body, 13),
                    FlowInspector.Caption(FlowTexts.Problem(J.S(problem, "code"), Title(J.S(problem, "other"))))), Rest), (delete, GridLength.Auto)));
            }
            yield return column;
        }
        if (J.S(FlowData.Recipe, "flows_error") is { Length: > 0 } reason)
            yield return FlowInspector.Warning(Loc.F("La receta guardada no se puede dibujar: {0}", reason), 12);
    }

    StackPanel Saved(FlowDraft draft)
    {
        var column = FlowInspector.Group(Loc.T("Guardado"), FlowInspector.Caption(Loc.F("Versión {0}", draft.Revision)));
        foreach (var old in J.Arr(flow, "history"))
        {
            var revision = J.I(old, "revision");
            var text = FlowInspector.Caption(Loc.F("Versión {0} · {1}", revision, J.S(old, "title")));
            text.VerticalAlignment = VerticalAlignment.Center;
            var back = Working(FlowInspector.Small(Loc.T("Volver a ésta"), () => _ = FlowStore.ActAsync(state, "flow_restore", id, revision), tag: "revision " + revision), !Edit.IsDirty);
            AutomationProperties.SetName(back, $"{Loc.T("Volver a ésta")}: {revision}");
            column.Children.Add(UI.Columns((text, Rest), (back, GridLength.Auto)));
        }
        column.Children.Add(Working(FlowInspector.Small(Loc.T("Eliminar flujo…"), Delete, destructive: true)));
        return column;
    }
}
