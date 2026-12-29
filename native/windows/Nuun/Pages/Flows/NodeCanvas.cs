using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Flows;
using Windows.System;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using Point = Windows.Foundation.Point;
using Shapes = Microsoft.UI.Xaml.Shapes;

namespace Nuun.Pages.Flows;

// A canvas of nodes: move, scroll, pinch, pick, connect, keyboard and Narrator (NodeCanvas.swift). It knows nothing of
// flows nor of nüün's state, so it can go up to the core when another app uses it (docs/features/flow-editor.md §6).

/// <summary>A connection as it is drawn; a quiet one does not run: dashed and lighter.</summary>
readonly record struct NodeEdge(NodeLink Link, bool Quiet);

/// <summary>A node that fits somewhere.</summary>
sealed record NodeOffer(string Id, string Title, string Glyph);

/// <summary>What a node shows. It is drawn again only when <c>Key</c> changes; <c>Name</c> and <c>Help</c> are what Narrator says.</summary>
sealed record NodeFace(string Key, string Name, string Help, Func<UIElement> Draw);

/// <summary>A way through the graph to point out: the rest goes quiet.</summary>
sealed record NodeLit(IReadOnlySet<string> Nodes, IReadOnlySet<NodeLink> Links);

/// <summary>How the graph can change. Who uses the canvas says what fits; the canvas only offers it.</summary>
/// <param name="Targets">Where a connection from each node may land.</param>
/// <param name="Offers">What fits: without ends, anywhere; with both, in the middle of a connection; with the first alone, after that node.</param>
/// <param name="Add">A node with its ends; the point is in the canvas, and null when the person did not choose one.</param>
sealed record NodeWiring(IReadOnlyDictionary<string, IReadOnlySet<string>> Targets, Func<string?, string?, IReadOnlyList<NodeOffer>> Offers,
    Action<NodeLink> Connect, Action<NodeLink> Cut, Action<string, string?, string?, NodePoint?> Add);

/// <param name="Order">In reading order: Tab and Narrator go through them this way.</param>
/// <param name="Places">The center of each node.</param>
/// <param name="Face">What a node shows; the flag says it is the picked one.</param>
/// <param name="Wiring">Null for a graph that can only be moved around.</param>
sealed record NodeGraph(IReadOnlyList<string> Order, IReadOnlyList<NodeEdge> Edges, IReadOnlyDictionary<string, NodePoint> Places,
    Func<string, bool, NodeFace> Face, NodeWiring? Wiring, NodeLit? Lit);

/// <summary>What part shows. Until the person moves the view, it keeps fitting to the window.</summary>
readonly record struct NodeView(NodeViewport Viewport, bool Untouched);

sealed partial class NodeCanvas : UserControl
{
    enum Hold { None, Background, Node, Port }

    const double DragStart = 3, ArrowStep = 8;

    readonly NodeSize size;
    readonly Func<string, string> say;
    readonly Grid stage = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), ManipulationMode = ManipulationModes.None };
    readonly Canvas dots = new() { IsHitTestVisible = false, Opacity = 0.16 };
    readonly Canvas lines = new() { IsHitTestVisible = false };
    readonly Canvas nodes = new();
    readonly Canvas marks = new();
    readonly Dictionary<string, NodeHost> hosts = [];
    readonly Dictionary<string, Grid> ports = [];
    readonly Dictionary<string, Shapes.Rectangle> landings = [];
    readonly List<(NodeEdge Edge, EdgeShape Shape)> edges = [];
    readonly List<Shapes.Line> guideLines = [];
    readonly EdgeShape pulledShape = new();
    readonly NuButton insert;
    readonly NuButton addButton;
    readonly NuButton actual;
    readonly TextBlock percent = new() { FontSize = 12, TextAlignment = TextAlignment.Center };

    NodeGraph graph = new([], [], new Dictionary<string, NodePoint>(), (id, _) => new NodeFace(id, id, "", () => new Grid()), null, null);
    NodeViewport viewport = NodeViewport.Actual;
    bool untouched = true;
    NodeSize room;

    // What the pointer has in hand.
    Hold hold;
    uint holder;
    string? heldId;
    bool dragging;
    NodePoint pressed;
    NodeViewport panFrom;
    NodePoint? heldAt;
    IReadOnlyList<NodeGuide> guides = [];
    /// <summary>A connection being pulled from a node, up to the pointer (in the view).</summary>
    (string From, NodePoint To)? pulled;
    NodeLink? hovered;
    readonly Dictionary<uint, NodePoint> touches = [];
    (NodeViewport From, double Distance, NodePoint Middle)? pinch;
    /// <summary>A list of what fits is open: the focus it gives back does not pick anything.</summary>
    bool asking;
    MenuFlyout? list;
    InputSystemCursorShape cursor = InputSystemCursorShape.Arrow;

    /// <summary>The picked node.</summary>
    public string? Selection { get; private set; }
    /// <summary>The picked connection; never at the same time as a node.</summary>
    public NodeLink? Picked { get; private set; }

    /// <summary>What is picked changed.</summary>
    public event Action? SelectionChanged;
    /// <summary>A node was left somewhere else: every place, once per move.</summary>
    public event Action<IReadOnlyDictionary<string, NodePoint>>? Moved;
    /// <summary>«Ordenar los nodos».</summary>
    public event Action? Arranged;
    /// <summary>Supr on a node.</summary>
    public event Action<string>? Removing;
    /// <summary>Enter on a node: who uses the canvas takes the keyboard to what the node opens.</summary>
    public event Action? Opened;
    /// <summary>The person moved or zoomed the view, or it fitted again.</summary>
    public event Action<NodeView>? Viewed;

    /// <param name="size">Every node is this large, in the canvas's points.</param>
    /// <param name="label">What the graph is, for Narrator.</param>
    /// <param name="say">The app's words for this canvas's own texts, which are given in Spanish.</param>
    public NodeCanvas(NodeSize size, string label, Func<string, string> say, NodeView? view = null)
    {
        this.size = size;
        this.say = say;
        if (view is { } known) (viewport, untouched) = (known.Viewport, known.Untouched);
        IsTabStop = true;
        UseSystemFocusVisuals = true;
        TabFocusNavigation = KeyboardNavigationMode.Local;
        XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Disabled;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetName(this, label);

        foreach (var layer in new[] { dots, lines }) AutomationProperties.SetAccessibilityView(layer, AccessibilityView.Raw);
        pulledShape.AddTo(lines);
        pulledShape.Show(false);
        insert = Square("\uE710", say("Agregar un paso aquí"), 12, AskInserting);
        insert.IsTabStop = false;
        insert.Visibility = Visibility.Collapsed;
        marks.Children.Add(insert);
        foreach (var layer in new UIElement[] { dots, lines, nodes, marks }) stage.Children.Add(layer);

        addButton = Square("\uE710", say("Agregar un paso"), 14, () => Ask(null, null, viewport.InCanvas(new(8, room.Height - 48)), false));
        addButton.HorizontalAlignment = HorizontalAlignment.Left;
        addButton.VerticalAlignment = VerticalAlignment.Bottom;
        addButton.Margin = new Thickness(8);
        addButton.Visibility = Visibility.Collapsed;

        percent.FontFamily = ThemeService.Current.UiFont;
        actual = new NuButton { Content = percent, Padding = new Thickness(2), MinWidth = 50, MinHeight = 28 };
        Label(actual, say("Tamaño real"));
        actual.Click += (_, _) => Zoom(1);
        var tools = UI.Surface(SurfaceKind.Group, UI.Row(2,
            Square("\uE738", say("Alejar") + " (Ctrl −)", 12, () => Zoom(viewport.Scale / 1.2)), actual,
            Square("\uE710", say("Acercar") + " (Ctrl +)", 12, () => Zoom(viewport.Scale * 1.2)),
            Square("\uE9A6", say("Ver todo") + " (Ctrl 0)", 13, FitAll),
            Square("\uE8A9", say("Ordenar los nodos"), 13, Arrange)), 4);
        tools.HorizontalAlignment = HorizontalAlignment.Right;
        tools.VerticalAlignment = VerticalAlignment.Bottom;
        tools.Margin = new Thickness(8);

        var root = new Grid();
        root.Children.Add(stage);
        root.Children.Add(addButton);
        root.Children.Add(tools);
        Content = root;

        stage.SizeChanged += (_, e) =>
        {
            room = new(e.NewSize.Width, e.NewSize.Height);
            stage.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
            if (untouched) Fit();
            else Place();
        };
        stage.PointerPressed += OnPressed;
        stage.PointerMoved += OnMoved;
        stage.PointerReleased += (_, e) => OnReleased(e, true);
        stage.PointerCaptureLost += (_, e) => OnReleased(e, false);
        stage.PointerCanceled += (_, e) => OnReleased(e, false);
        stage.PointerExited += (_, _) => { if (hold == Hold.None) Hover(null); };
        stage.PointerWheelChanged += OnWheel;
        KeyDown += OnKey;

        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        const VirtualKey plus = (VirtualKey)0xBB, minus = (VirtualKey)0xBD;
        foreach (var key in new[] { plus, VirtualKey.Add }) Accelerate(key, VirtualKeyModifiers.Control, () => Zoom(viewport.Scale * 1.2));
        // Where «+» is typed with Mayús.
        Accelerate(plus, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, () => Zoom(viewport.Scale * 1.2));
        foreach (var key in new[] { minus, VirtualKey.Subtract }) Accelerate(key, VirtualKeyModifiers.Control, () => Zoom(viewport.Scale / 1.2));
        foreach (var key in new[] { VirtualKey.Number0, VirtualKey.NumberPad0 }) Accelerate(key, VirtualKeyModifiers.Control, FitAll);
    }

    /// <summary>Works anywhere in the window while the canvas is on screen, whatever has the focus.</summary>
    void Accelerate(VirtualKey key, VirtualKeyModifiers modifiers, Action run)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, e) => { e.Handled = true; run(); };
        KeyboardAccelerators.Add(accelerator);
    }

    static void Label(FrameworkElement element, string name)
    {
        AutomationProperties.SetName(element, name);
        ToolTipService.SetToolTip(element, name);
    }

    static NuButton Square(string glyph, string name, double side, Action click)
    {
        var button = new NuButton { Content = UI.Icon(glyph, side), Padding = new Thickness(6), MinWidth = 28, MinHeight = 28 };
        Label(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new CanvasPeer(this);

    // ---------- What it shows ----------

    /// <summary>Draws the graph as it is now. Nodes that stay keep their element, so the keyboard stays with them.</summary>
    public void Show(NodeGraph next)
    {
        var before = graph;
        graph = next;
        if (!before.Edges.Select(e => e.Link).SequenceEqual(next.Edges.Select(e => e.Link)))
        {
            hovered = null;
            // A list open over the graph as it was: what it offers may no longer fit.
            if (list is { } open && !choosing) open.Hide();
        }
        if (Selection is { } gone && !next.Order.Contains(gone)) Selection = null;
        if (Picked is { } cut && !next.Edges.Any(e => e.Link == cut)) Picked = null;
        if (heldId is { } held && !next.Order.Contains(held)) Let();

        foreach (var id in hosts.Keys.Except(next.Order).ToList())
        {
            var focused = hosts[id].FocusState != FocusState.Unfocused;
            if (focused) Focus(FocusState.Programmatic);
            nodes.Children.Remove(hosts[id]);
            hosts.Remove(id);
        }
        for (var index = 0; index < next.Order.Count; index++)
        {
            var id = next.Order[index];
            if (!hosts.TryGetValue(id, out var host))
            {
                hosts[id] = host = new NodeHost(this, id) { Width = size.Width, Height = size.Height };
                nodes.Children.Add(host);
            }
            host.TabIndex = index;
            AutomationProperties.SetPositionInSet(host, index + 1);
            AutomationProperties.SetSizeOfSet(host, next.Order.Count);
            host.Show(next.Face(id, Selection == id));
        }

        foreach (var (_, shape) in edges) shape.RemoveFrom(lines);
        edges.Clear();
        foreach (var edge in next.Edges)
        {
            var shape = new EdgeShape();
            shape.AddTo(lines);
            edges.Add((edge, shape));
        }
        DrawPorts();
        addButton.Visibility = next.Wiring?.Offers(null, null).Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        var moved = before.Places.Count != next.Places.Count || next.Places.Any(p => !before.Places.TryGetValue(p.Key, out var was) || was != p.Value);
        if (moved && untouched) Fit();
        else Place();
    }

    /// <summary>Picks a node or a connection; without either, nothing.</summary>
    public void Select(string? node, NodeLink? link = null)
    {
        if (node is not null) link = null;
        if (node == Selection && link == Picked) return;
        var was = Selection;
        (Selection, Picked) = (node, link);
        foreach (var id in new[] { was, node })
            if (id is not null && hosts.TryGetValue(id, out var host)) host.Show(graph.Face(id, id == node));
        Place();
        SelectionChanged?.Invoke();
    }

    /// <summary>Picks a node, brings it into view and gives it the keyboard.</summary>
    public void Go(string id)
    {
        Select(id);
        Reveal(id);
        if (hosts.TryGetValue(id, out var host)) host.Focus(FocusState.Programmatic);
    }

    NodePoint At(string id) => heldId == id && heldAt is { } held ? held : graph.Places.TryGetValue(id, out var place) ? place : NodePoint.Zero;

    /// <summary>The places as drawn: with the node in hand where the pointer has it.</summary>
    IReadOnlyDictionary<string, NodePoint> Drawn()
    {
        if (heldId is not { } id || heldAt is not { } at) return graph.Places;
        return new Dictionary<string, NodePoint>(graph.Places) { [id] = at };
    }

    static bool Offers(NodeWiring wiring, string? from, string? to) => wiring.Offers(from, to).Count > 0;

    /// <summary>The nodes something can go after.</summary>
    void DrawPorts()
    {
        var open = graph.Wiring is { } wiring
            ? graph.Order.Where(id => wiring.Targets.TryGetValue(id, out var to) && to.Count > 0 || Offers(wiring, id, null)).ToHashSet() : [];
        foreach (var id in ports.Keys.Where(id => !open.Contains(id)).ToList())
        {
            marks.Children.Remove(ports[id]);
            ports.Remove(id);
        }
        foreach (var id in open.Where(id => !ports.ContainsKey(id)))
        {
            var theme = ThemeService.Current;
            var port = new Grid { Width = 24, Height = 24, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            port.Children.Add(new Shapes.Ellipse
            {
                Fill = theme.Brush("surface"), Stroke = theme.Brush("accentText"), StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            ToolTipService.SetToolTip(port, say("Jala para conectar con otro paso"));
            // The panel connects without pulling; Narrator reads the nodes, not their handles.
            AutomationProperties.SetAccessibilityView(port, AccessibilityView.Raw);
            ports[id] = port;
            marks.Children.Insert(0, port);
        }
    }

    bool Takes(string id) => pulled is { } p && graph.Wiring is { } wiring && wiring.Targets.TryGetValue(p.From, out var to) && to.Contains(id);

    bool IsQuiet(string id) => pulled is { } p ? p.From != id && !Takes(id) : graph.Lit is { } lit && !lit.Nodes.Contains(id);

    string? NodeUnder(NodePoint inView)
    {
        // The picked one is drawn on top.
        var order = Selection is { } top ? graph.Order.Where(id => id != top).Append(top).ToList() : graph.Order;
        return NodeLayout.NodeAt(viewport.InCanvas(inView), order, graph.Places, size);
    }

    NodeLink? LinkUnder(NodePoint inView, double reach) =>
        NodeLayout.LinkAt(inView, graph.Edges.Select(e => e.Link), graph.Places, size, viewport, reach);

    // ---------- Drawing ----------

    /// <summary>Puts everything where the viewport and the pointer say. Nothing is made here except the dots and the guides.</summary>
    void Place()
    {
        if (room.Width <= 0 || room.Height <= 0) return;
        var theme = ThemeService.Current;
        var places = Drawn();
        DrawDots();
        foreach (var (id, host) in hosts)
        {
            var at = viewport.InView(new(At(id).X - size.Width / 2, At(id).Y - size.Height / 2));
            host.Move(at, viewport.Scale);
            host.Opacity = IsQuiet(id) ? 0.35 : 1;
            Canvas.SetZIndex(host, heldId == id && dragging ? 2 : Selection == id ? 1 : 0);
        }
        foreach (var (edge, shape) in edges)
        {
            if (NodeLayout.Curve(edge.Link, places, size, viewport) is not { } curve) { shape.Show(false); continue; }
            var lit = graph.Lit is { } way && way.Links.Contains(edge.Link);
            var near = Picked == edge.Link || Selection == edge.Link.From || Selection == edge.Link.To || lit;
            var quiet = edge.Quiet || graph.Lit is not null && !lit;
            shape.Show(true);
            shape.Style(theme.Brush(near ? "accentText" : "ink"), near ? 1 : quiet ? 0.25 : hovered == edge.Link ? 0.7 : 0.45,
                Picked == edge.Link ? 3 : near ? 2 : 1.4, edge.Quiet);
            shape.Move(curve);
        }
        DrawPulled(theme);
        DrawGuides(theme);
        foreach (var (id, port) in ports)
        {
            var side = Math.Max(9, 11 * viewport.Scale);
            var dot = (Shapes.Ellipse)port.Children[0];
            dot.Width = dot.Height = side;
            dot.Fill = theme.Brush(pulled?.From == id ? "accentText" : "surface");
            var at = viewport.InView(new(At(id).X + size.Width / 2, At(id).Y));
            Canvas.SetLeft(port, at.X - 12);
            Canvas.SetTop(port, at.Y - 12);
            port.Visibility = heldAt is null ? Visibility.Visible : Visibility.Collapsed;
        }
        DrawInsert(places);
        percent.Text = $"{(int)Math.Round(viewport.Scale * 100)} %";
    }

    /// <summary>The points of the grid: a dashed line per row, a dot long, so moving the view only moves a few lines.</summary>
    void DrawDots()
    {
        const double dot = 1.2;
        var step = 24 * viewport.Scale;
        if (step < 14) step *= 2;
        var rows = (int)Math.Ceiling(room.Height / step) + 2;
        while (dots.Children.Count > rows) dots.Children.RemoveAt(dots.Children.Count - 1);
        while (dots.Children.Count < rows) dots.Children.Add(new Shapes.Line { Stroke = ThemeService.Current.Brush("ink"), StrokeThickness = dot });
        double x = viewport.Offset.X % step - step, y = viewport.Offset.Y % step - step;
        for (var row = 0; row < rows; row++)
        {
            var line = (Shapes.Line)dots.Children[row];
            line.X1 = x;
            line.X2 = room.Width + step;
            line.Y1 = line.Y2 = y + row * step;
            // Dashes are measured in thicknesses.
            var gap = step / dot - 1;
            if (line.StrokeDashArray is not { Count: 2 } dash || Math.Abs(dash[1] - gap) > 0.001) line.StrokeDashArray = new DoubleCollection { 1, gap };
        }
    }

    void DrawPulled(ThemeService theme)
    {
        foreach (var id in landings.Keys.Where(id => !Takes(id)).ToList())
        {
            marks.Children.Remove(landings[id]);
            landings.Remove(id);
        }
        if (pulled is not { } line) { pulledShape.Show(false); return; }
        var under = NodeUnder(line.To);
        // Lights up only where the connection being pulled can be left.
        foreach (var id in graph.Order.Where(Takes))
        {
            if (!landings.TryGetValue(id, out var ring))
            {
                var radius = theme.Roles.Skin.PanelRadius();
                landings[id] = ring = new Shapes.Rectangle { Stroke = theme.Brush("accentText"), RadiusX = radius, RadiusY = radius, IsHitTestVisible = false };
                marks.Children.Add(ring);
            }
            ring.Width = size.Width * viewport.Scale + 8;
            ring.Height = size.Height * viewport.Scale + 8;
            ring.StrokeThickness = under == id ? 3 : 1.5;
            var at = viewport.InView(At(id));
            Canvas.SetLeft(ring, at.X - ring.Width / 2);
            Canvas.SetTop(ring, at.Y - ring.Height / 2);
        }
        var target = under is not null && Takes(under) ? under : null;
        var from = viewport.InView(new(At(line.From).X + size.Width / 2, At(line.From).Y));
        var end = target is null ? line.To : viewport.InView(new(At(target).X - size.Width / 2, At(target).Y));
        pulledShape.Show(true);
        pulledShape.Style(theme.Brush("accentText"), 1, 2, target is null);
        pulledShape.Move(new NodeCurve(from, end, viewport.Scale));
    }

    void DrawGuides(ThemeService theme)
    {
        foreach (var line in guideLines) lines.Children.Remove(line);
        guideLines.Clear();
        foreach (var guide in guides)
        {
            var at = viewport.InView(new(guide.At, guide.At));
            var line = new Shapes.Line { Stroke = theme.Brush("accentText"), Opacity = 0.7, StrokeThickness = 1, StrokeDashArray = new DoubleCollection { 4, 3 } };
            (line.X1, line.Y1, line.X2, line.Y2) = guide.Vertical ? (at.X, 0.0, at.X, room.Height) : (0.0, at.Y, room.Width, at.Y);
            guideLines.Add(line);
            lines.Children.Add(line);
        }
    }

    /// <summary>The «+» in the middle of the picked connection, or of the one under the pointer.</summary>
    void DrawInsert(IReadOnlyDictionary<string, NodePoint> places)
    {
        var link = Picked ?? hovered;
        if (link is { } line && pulled is null && !dragging && graph.Wiring is { } wiring && Offers(wiring, line.From, line.To)
            && NodeLayout.Curve(line, places, size, viewport) is { } curve)
        {
            var middle = curve.Point(0.5);
            insert.Tag = line;
            insert.Visibility = Visibility.Visible;
            Canvas.SetLeft(insert, middle.X - 14);
            Canvas.SetTop(insert, middle.Y - 14);
        }
        else insert.Visibility = Visibility.Collapsed;
    }

    // ---------- The view ----------

    void Fit()
    {
        viewport = NodeViewport.Fitting(NodeLayout.Bounds(graph.Order.Where(graph.Places.ContainsKey).Select(id => graph.Places[id]), size), room);
        Place();
        Viewed?.Invoke(new(viewport, untouched));
    }

    void FitAll()
    {
        untouched = true;
        Fit();
    }

    void Arrange()
    {
        untouched = true;
        Arranged?.Invoke();
        Fit();
    }

    void Look(NodeViewport next)
    {
        untouched = false;
        viewport = next;
        Place();
        Viewed?.Invoke(new(viewport, untouched));
    }

    void Zoom(double scale) => Look(viewport.Zoomed(scale, new(room.Width / 2, room.Height / 2)));

    /// <summary>A node picked with the keyboard is never left out of view.</summary>
    void Reveal(string id)
    {
        if (room.Width <= 0 || !graph.Places.TryGetValue(id, out var at)) return;
        var next = viewport.Revealing(new(at.X - size.Width / 2, at.Y - size.Height / 2, size.Width, size.Height), room);
        if (next != viewport) Look(next);
    }

    // ---------- Adding ----------

    /// <summary>A click chose something of the list: hiding it is not needed, and what it does changes the graph.</summary>
    bool choosing;

    /// <summary>It picks the connection too: between two close nodes the button covers the line, and Supr or the panel take it away.</summary>
    void AskInserting()
    {
        if (insert.Tag is not NodeLink link || NodeLayout.Curve(link, graph.Places, size, viewport) is not { } curve) return;
        Select(null, link);
        Ask(link.From, link.To, viewport.InCanvas(curve.Point(0.5)), false);
    }

    /// <summary>The list of what fits there, at a point of the canvas. <paramref name="dropped"/>: the person chose the point, so the node goes there.</summary>
    void Ask(string? from, string? to, NodePoint point, bool dropped)
    {
        if (graph.Wiring is not { } wiring || wiring.Offers(from, to) is not { Count: > 0 } offers) return;
        var menu = new MenuFlyout();
        AutomationProperties.SetName(menu, say("Agregar"));
        foreach (var offer in offers)
        {
            var item = new MenuFlyoutItem { Text = offer.Title, Icon = new FontIcon { Glyph = offer.Glyph } };
            item.Click += (_, _) =>
            {
                choosing = true;
                try { wiring.Add(offer.Id, from, to, dropped ? point : null); }
                finally { choosing = false; }
            };
            menu.Items.Add(item);
        }
        asking = true;
        list = menu;
        menu.Closed += (_, _) =>
        {
            if (list == menu) list = null;
            // After the menu gave the focus back to what had it: to the node just added, if there is one.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                asking = false;
                if (Selection is { } id) Go(id);
                else Focus(FocusState.Programmatic);
            });
        };
        var at = viewport.InView(point);
        menu.ShowAt(stage, new Point(Math.Clamp(at.X, 0, Math.Max(0, room.Width)), Math.Clamp(at.Y, 0, Math.Max(0, room.Height))));
    }

    // ---------- Pointer ----------

    static NodePoint Spot(PointerPoint point) => new(point.Position.X, point.Position.Y);

    void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(stage);
        if (point.Properties.IsRightButtonPressed) return;
        var at = Spot(point);
        var touch = e.Pointer.PointerDeviceType == PointerDeviceType.Touch;
        if (touch)
        {
            touches[e.Pointer.PointerId] = at;
            if (touches.Count == 2)
            {
                // The second finger turns whatever the first one was doing into a pinch.
                stage.CapturePointer(e.Pointer);
                Let();
                pinch = (viewport, Math.Max(1, Spread()), Middle());
                e.Handled = true;
                return;
            }
        }
        if (hold != Hold.None || pinch is not null || !stage.CapturePointer(e.Pointer)) return;
        e.Handled = true;
        holder = e.Pointer.PointerId;
        pressed = at;
        panFrom = viewport;
        dragging = false;
        if (!point.Properties.IsMiddleButtonPressed)
        {
            if (NodeLayout.PortAt(at, graph.Order.Where(ports.ContainsKey).ToList(), graph.Places, size, viewport, touch ? 20 : 12) is { } port)
            {
                (hold, heldId) = (Hold.Port, port);
                Focus(FocusState.Pointer);
                return;
            }
            if (NodeUnder(at) is { } node)
            {
                (hold, heldId) = (Hold.Node, node);
                Select(node);
                hosts[node].Focus(FocusState.Pointer);
                return;
            }
        }
        (hold, heldId) = (Hold.Background, null);
        Focus(FocusState.Pointer);
    }

    double Spread()
    {
        var two = touches.Values.Take(2).ToList();
        return two[0].DistanceTo(two[1]);
    }

    NodePoint Middle()
    {
        var two = touches.Values.Take(2).ToList();
        return new((two[0].X + two[1].X) / 2, (two[0].Y + two[1].Y) / 2);
    }

    void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        var at = Spot(e.GetCurrentPoint(stage));
        if (touches.ContainsKey(e.Pointer.PointerId)) touches[e.Pointer.PointerId] = at;
        if (pinch is { } from)
        {
            if (touches.Count < 2) return;
            var middle = Middle();
            Look(from.From.Zoomed(from.From.Scale * Spread() / from.Distance, from.Middle).Panned(middle.X - from.Middle.X, middle.Y - from.Middle.Y));
            return;
        }
        if (hold == Hold.None) { Hover(at); return; }
        if (e.Pointer.PointerId != holder) return;
        if (!dragging)
        {
            if (pressed.DistanceTo(at) < DragStart) return;
            dragging = true;
            hovered = null;
            if (hold == Hold.Node) untouched = false;
        }
        double dx = at.X - pressed.X, dy = at.Y - pressed.Y;
        switch (hold)
        {
            case Hold.Background:
                Look(panFrom.Panned(dx, dy));
                break;
            case Hold.Port when heldId is { } id:
                pulled = (id, at);
                Place();
                break;
            case Hold.Node when heldId is { } id && graph.Places.TryGetValue(id, out var place):
                var wanted = new NodePoint(place.X + dx / viewport.Scale, place.Y + dy / viewport.Scale);
                var others = graph.Order.Where(other => other != id && graph.Places.ContainsKey(other)).Select(other => graph.Places[other]).ToList();
                (var stuck, guides) = NodeLayout.Snapped(wanted, others, 6 / viewport.Scale);
                heldAt = stuck;
                Place();
                break;
        }
        ShowCursor(hold == Hold.Port ? InputSystemCursorShape.Cross : InputSystemCursorShape.SizeAll);
    }

    void OnReleased(PointerRoutedEventArgs e, bool done)
    {
        var id = e.Pointer.PointerId;
        touches.Remove(id);
        if (pinch is not null)
        {
            if (touches.Count == 0) pinch = null;
            stage.ReleasePointerCapture(e.Pointer);
            return;
        }
        if (hold == Hold.None || id != holder) return;
        var at = Spot(e.GetCurrentPoint(stage));
        var (what, node, moved, place) = (hold, heldId, dragging, heldAt);
        Let();
        stage.ReleasePointerCapture(e.Pointer);
        if (!done) return;
        switch (what)
        {
            case Hold.Background when !moved:
                Select(null, LinkUnder(at, 8));
                break;
            case Hold.Node when moved && place is { } left:
                Leave(node!, left);
                break;
            case Hold.Port when !moved:
                Ask(node, null, new(At(node!).X + size.Width / 2 + 16, At(node!).Y), false);
                break;
            case Hold.Port:
                if (NodeUnder(at) is not { } target) Ask(node, null, viewport.InCanvas(at), true);
                else if (graph.Wiring is { } wiring && wiring.Targets.TryGetValue(node!, out var takes) && takes.Contains(target)) wiring.Connect(new(node!, target));
                break;
        }
        Hover(at);
    }

    /// <summary>Lets go of what the pointer had, as if it had not moved.</summary>
    void Let()
    {
        hold = Hold.None;
        heldId = null;
        heldAt = null;
        pulled = null;
        dragging = false;
        guides = [];
        ShowCursor(InputSystemCursorShape.Arrow);
        Place();
    }

    void Leave(string id, NodePoint at)
    {
        var next = new Dictionary<string, NodePoint>(graph.Places) { [id] = new(Math.Round(at.X), Math.Round(at.Y)) };
        Moved?.Invoke(next);
    }

    void Hover(NodePoint? at)
    {
        NodeLink? link = null;
        var over = InputSystemCursorShape.Arrow;
        if (at is { } point && graph.Wiring is not null)
        {
            if (NodeLayout.PortAt(point, graph.Order.Where(ports.ContainsKey).ToList(), graph.Places, size, viewport, 12) is not null) over = InputSystemCursorShape.Cross;
            // It stays while the pointer is on the «+» in its middle.
            else if (hovered is { } same && NodeLayout.Curve(same, graph.Places, size, viewport) is { } curve && curve.Point(0.5).DistanceTo(point) <= 20) link = same;
            else if (NodeUnder(point) is null) link = LinkUnder(point, 14);
        }
        ShowCursor(over);
        if (link == hovered) return;
        hovered = link;
        Place();
    }

    void ShowCursor(InputSystemCursorShape shape)
    {
        if (shape == cursor) return;
        cursor = shape;
        ProtectedCursor = InputSystemCursor.Create(shape);
    }

    /// <summary>The wheel or two fingers move the view (Mayús, sideways); with Ctrl, which is also how a touchpad's pinch arrives, they zoom.</summary>
    void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        if (hold != Hold.None || pinch is not null) return;
        var point = e.GetCurrentPoint(stage);
        double delta = point.Properties.MouseWheelDelta;
        if (e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control))
        {
            Look(viewport.Zoomed(viewport.Scale * Math.Exp(delta * 0.0015), Spot(point)));
            return;
        }
        var step = delta * 0.4;
        Look(point.Properties.IsHorizontalMouseWheel ? viewport.Panned(-step, 0)
            : e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) ? viewport.Panned(step, 0) : viewport.Panned(0, step));
    }

    // ---------- Keyboard ----------

    static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    /// <summary>Only when the canvas or one of its nodes has the focus: its buttons, and whatever is outside, keep their keys.</summary>
    void OnKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.OriginalSource is not (NodeCanvas or NodeHost) || Down(VirtualKey.Control) || Down(VirtualKey.Menu)) return;
        (NodeDirection, double, double)? way = e.Key switch
        {
            VirtualKey.Left => (NodeDirection.Left, -ArrowStep, 0),
            VirtualKey.Right => (NodeDirection.Right, ArrowStep, 0),
            VirtualKey.Up => (NodeDirection.Up, 0, -ArrowStep),
            VirtualKey.Down => (NodeDirection.Down, 0, ArrowStep),
            _ => null,
        };
        if (way is { } move)
        {
            e.Handled = true;
            var (direction, dx, dy) = move;
            if (Selection is not { } id || !graph.Places.TryGetValue(id, out var from))
            {
                if (graph.Order.Count > 0) Go(graph.Order[0]);
            }
            else if (Down(VirtualKey.Shift))
            {
                untouched = false;
                Leave(id, new(from.X + dx, from.Y + dy));
                Reveal(id);
            }
            else if (NodeLayout.Neighbor(id, direction, graph.Places) is { } next) Go(next);
            return;
        }
        switch (e.Key)
        {
            case VirtualKey.Escape when hold != Hold.None:
                Let();
                e.Handled = true;
                break;
            case VirtualKey.Escape when Selection is not null || Picked is not null:
                Select(null);
                Focus(FocusState.Programmatic);
                e.Handled = true;
                break;
            case VirtualKey.Delete or VirtualKey.Back:
                e.Handled = true;
                if (Picked is { } link && graph.Wiring is { } wiring) { Select(null); wiring.Cut(link); }
                else if (Selection is { } node) Removing?.Invoke(node);
                break;
            case VirtualKey.Enter when Selection is not null || Picked is not null:
                e.Handled = true;
                Opened?.Invoke();
                break;
        }
    }

    /// <summary>The keyboard or Narrator reached a node: it is the picked one.</summary>
    void Reached(NodeHost host)
    {
        if (asking || host.FocusState == FocusState.Pointer) return;
        Select(host.Id);
        Reveal(host.Id);
    }

    // ---------- Its pieces ----------

    /// <summary>A node: it takes the focus, so Tab goes through them in reading order and Narrator reads each one.</summary>
    sealed partial class NodeHost : UserControl
    {
        readonly NodeCanvas canvas;
        readonly CompositeTransform place = new();
        string? key;

        public string Id { get; }

        public NodeHost(NodeCanvas canvas, string id)
        {
            this.canvas = canvas;
            Id = id;
            IsTabStop = true;
            UseSystemFocusVisuals = true;
            FocusVisualPrimaryBrush = ThemeService.Current.Brush("ink");
            FocusVisualSecondaryBrush = ThemeService.Current.Brush("canvas");
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;
            RenderTransform = place;
            GotFocus += (_, _) => canvas.Reached(this);
        }

        public bool IsPicked => canvas.Selection == Id;
        public void Pick() => canvas.Go(Id);

        public void Show(NodeFace face)
        {
            AutomationProperties.SetName(this, face.Name);
            AutomationProperties.SetHelpText(this, face.Help);
            if (face.Key == key) return;
            key = face.Key;
            Content = face.Draw();
        }

        public void Move(NodePoint at, double scale)
        {
            place.TranslateX = at.X;
            place.TranslateY = at.Y;
            place.ScaleX = place.ScaleY = scale;
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new NodePeer(this);
    }

    /// <summary>A connection: its curve and the tip of its arrow, which is never dashed.</summary>
    sealed class EdgeShape
    {
        readonly PathFigure curveFigure = new() { IsClosed = false, IsFilled = false };
        readonly BezierSegment bezier = new();
        readonly PathFigure tipFigure = new() { IsClosed = false, IsFilled = false };
        readonly LineSegment tipPoint = new(), tipEnd = new();
        readonly Shapes.Path curve, tip;
        (double Width, bool Dashed)? styled;

        public EdgeShape()
        {
            curveFigure.Segments.Add(bezier);
            tipFigure.Segments.Add(tipPoint);
            tipFigure.Segments.Add(tipEnd);
            curve = Shape(curveFigure);
            tip = Shape(tipFigure);
        }

        static Shapes.Path Shape(PathFigure figure)
        {
            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
            return new Shapes.Path
            {
                Data = geometry, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            };
        }

        public void AddTo(Canvas canvas)
        {
            canvas.Children.Add(curve);
            canvas.Children.Add(tip);
        }

        public void RemoveFrom(Canvas canvas)
        {
            canvas.Children.Remove(curve);
            canvas.Children.Remove(tip);
        }

        public void Show(bool shown) => curve.Visibility = tip.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

        public void Style(Brush brush, double opacity, double width, bool dashed)
        {
            curve.Stroke = tip.Stroke = brush;
            curve.Opacity = tip.Opacity = opacity;
            if (styled == (width, dashed)) return;
            styled = (width, dashed);
            curve.StrokeThickness = tip.StrokeThickness = width;
            // Dashes are measured in thicknesses.
            curve.StrokeDashArray = dashed ? new DoubleCollection { 3 / width, 4 / width } : new DoubleCollection();
        }

        public void Move(NodeCurve line)
        {
            static Point P(NodePoint point) => new(point.X, point.Y);
            curveFigure.StartPoint = P(line.Start);
            bezier.Point1 = P(line.Leaving);
            bezier.Point2 = P(line.Arriving);
            bezier.Point3 = P(line.End);
            var side = 5 * Math.Max(0.7, line.Scale);
            tipFigure.StartPoint = new(line.End.X - side, line.End.Y - side * 0.8);
            tipPoint.Point = P(line.End);
            tipEnd.Point = new(line.End.X - side, line.End.Y + side * 0.8);
        }
    }

    /// <summary>The graph reads as a list of its steps.</summary>
    sealed partial class CanvasPeer(NodeCanvas owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.List;
    }

    sealed partial class NodePeer : FrameworkElementAutomationPeer, ISelectionItemProvider
    {
        readonly NodeHost owner;

        public NodePeer(NodeHost host) : base(host) => owner = host;

        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

        protected override object GetPatternCore(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.SelectionItem ? this : base.GetPatternCore(patternInterface);

        public bool IsSelected => owner.IsPicked;
        public IRawElementProviderSimple SelectionContainer => null!;
        public void AddToSelection() => owner.Pick();
        public void RemoveFromSelection() { }
        public void Select() => owner.Pick();
    }
}
