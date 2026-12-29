namespace Nuun.Core.Flows;

// The geometry of a canvas of nodes, with nothing of nüün in it (NuunCore/NodeCanvas.swift). It goes up to the core when
// another app uses it (docs/features/flow-editor.md §6). Places are the center of each node, in the canvas's own points.

public readonly record struct NodePoint(double X, double Y)
{
    public static readonly NodePoint Zero = new(0, 0);
    public double DistanceTo(NodePoint other) => Math.Sqrt((X - other.X) * (X - other.X) + (Y - other.Y) * (Y - other.Y));
}

public readonly record struct NodeSize(double Width, double Height);

public readonly record struct NodeRect(double X, double Y, double Width, double Height)
{
    public static readonly NodeRect Empty = new(0, 0, 0, 0);
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public double MidX => X + Width / 2;
    public double MidY => Y + Height / 2;
}

/// <summary>What part of the canvas shows, and how large. <c>Offset</c> is where the canvas's origin falls in the view.</summary>
public readonly record struct NodeViewport(double Scale, NodePoint Offset)
{
    public const double Smallest = 0.35, Largest = 2;
    public static readonly NodeViewport Actual = new(1, NodePoint.Zero);

    public NodePoint InView(NodePoint point) => new(point.X * Scale + Offset.X, point.Y * Scale + Offset.Y);
    public NodePoint InCanvas(NodePoint point) => new((point.X - Offset.X) / Scale, (point.Y - Offset.Y) / Scale);
    public NodeViewport Panned(double dx, double dy) => new(Scale, new NodePoint(Offset.X + dx, Offset.Y + dy));

    /// <summary>The point of the view under the pointer stays where it is.</summary>
    public NodeViewport Zoomed(double wanted, NodePoint anchor)
    {
        var next = Math.Clamp(wanted, Smallest, Largest);
        var still = InCanvas(anchor);
        return new(next, new NodePoint(anchor.X - still.X * next, anchor.Y - still.Y * next));
    }

    /// <summary>Everything in view, never larger than its own size.</summary>
    public static NodeViewport Fitting(NodeRect bounds, NodeSize size, double margin = 24)
    {
        if (bounds.IsEmpty || size.Width <= 0 || size.Height <= 0) return Actual;
        var room = new NodeSize(Math.Max(1, size.Width - margin * 2), Math.Max(1, size.Height - margin * 2));
        var scale = Math.Min(Math.Max(Math.Min(room.Width / bounds.Width, room.Height / bounds.Height), Smallest), 1);
        return new(scale, new NodePoint(size.Width / 2 - bounds.MidX * scale, size.Height / 2 - bounds.MidY * scale));
    }

    /// <summary>The least move that brings a rectangle of the canvas into the view; the same viewport when it already shows.</summary>
    public NodeViewport Revealing(NodeRect rect, NodeSize size, double margin = 12)
    {
        var from = InView(new NodePoint(rect.X, rect.Y));
        var to = InView(new NodePoint(rect.X + rect.Width, rect.Y + rect.Height));
        static double Move(double from, double to, double length, double margin) =>
            from < margin || to - from > length - margin * 2 ? margin - from : to > length - margin ? length - margin - to : 0;
        return Panned(Move(from.X, to.X, size.Width, margin), Move(from.Y, to.Y, size.Height, margin));
    }
}

/// <summary>The line a moved node sticks to.</summary>
public readonly record struct NodeGuide(bool Vertical, double At);

/// <summary>A connection, by the ids of its two nodes.</summary>
public readonly record struct NodeLink(string From, string To);

/// <summary>The curve a connection is drawn with, from the right of a node to the left of another.</summary>
public readonly record struct NodeCurve(NodePoint Start, NodePoint End, double Scale = 1)
{
    public double Reach => Math.Max(18 * Scale, Math.Abs(End.X - Start.X) * 0.5);
    /// <summary>The two control points of the Bézier.</summary>
    public NodePoint Leaving => new(Start.X + Reach, Start.Y);
    public NodePoint Arriving => new(End.X - Reach, End.Y);

    public NodePoint Point(double t)
    {
        NodePoint a = Leaving, b = Arriving;
        var u = 1 - t;
        double Mix(double p, double q, double r, double s) => u * u * u * p + 3 * u * u * t * q + 3 * u * t * t * r + t * t * t * s;
        return new(Mix(Start.X, a.X, b.X, End.X), Mix(Start.Y, a.Y, b.Y, End.Y));
    }

    public double Distance(NodePoint point)
    {
        var least = double.PositiveInfinity;
        for (var step = 0; step <= 24; step++) least = Math.Min(least, Point(step / 24.0).DistanceTo(point));
        return least;
    }
}

public enum NodeDirection { Left, Right, Up, Down }

public static class NodeLayout
{
    /// <summary>Which column each node goes in: after the last of those it comes from. What goes around ends together at the end.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Stages(IEnumerable<string> nodes, IReadOnlyCollection<NodeLink> links)
    {
        var left = nodes.ToList();
        var columns = new List<IReadOnlyList<string>>();
        while (left.Count > 0)
        {
            var waiting = left.ToHashSet();
            var now = left.Where(node => !links.Any(link => link.To == node && waiting.Contains(link.From))).ToList();
            if (now.Count == 0) { columns.Add(left); break; }
            columns.Add(now);
            left = left.Where(node => !now.Contains(node)).ToList();
        }
        return columns;
    }

    /// <summary>A new node at a point. If it falls on another, what is there and to its right moves aside, so nothing is covered.</summary>
    public static Dictionary<string, NodePoint> Inserting(string id, NodePoint point, IReadOnlyDictionary<string, NodePoint> places, NodeSize node, NodeSize gap)
    {
        var next = places.ToDictionary(p => p.Key, p => p.Value);
        if (places.Values.Any(p => Math.Abs(p.X - point.X) < node.Width + gap.Width / 2 && Math.Abs(p.Y - point.Y) < node.Height + gap.Height / 2))
        {
            var step = node.Width + gap.Width;
            var right = places.Where(p => p.Value.X > point.X - node.Width / 2).ToList();
            var first = right.Count > 0 ? right.Min(p => p.Value.X) : point.X;
            // As far as it takes for the nearest one to clear the new node.
            var push = Math.Max(0, point.X + step - first);
            foreach (var (other, place) in right) next[other] = place with { X = place.X + push };
        }
        next[id] = point;
        return next;
    }

    /// <summary>Columns from left to right, each one centered: what «Ordenar los nodos» does.</summary>
    public static Dictionary<string, NodePoint> Columns(IReadOnlyList<IReadOnlyList<string>> stages, NodeSize node, NodeSize gap)
    {
        var places = new Dictionary<string, NodePoint>();
        for (var column = 0; column < stages.Count; column++)
            for (var row = 0; row < stages[column].Count; row++)
                places[stages[column][row]] = new(column * (node.Width + gap.Width), (row - (stages[column].Count - 1) / 2.0) * (node.Height + gap.Height));
        return places;
    }

    public static NodeRect Bounds(IEnumerable<NodePoint> places, NodeSize node)
    {
        double left = double.PositiveInfinity, top = left, right = double.NegativeInfinity, bottom = right;
        foreach (var center in places)
        {
            left = Math.Min(left, center.X - node.Width / 2);
            right = Math.Max(right, center.X + node.Width / 2);
            top = Math.Min(top, center.Y - node.Height / 2);
            bottom = Math.Max(bottom, center.Y + node.Height / 2);
        }
        return left > right ? NodeRect.Empty : new(left, top, right - left, bottom - top);
    }

    /// <summary>A node being moved sticks to the line of another one when it passes near, and says which lines to draw.</summary>
    public static (NodePoint Point, IReadOnlyList<NodeGuide> Guides) Snapped(NodePoint point, IReadOnlyCollection<NodePoint> others, double reach)
    {
        var guides = new List<NodeGuide>();
        if (others.Count == 0) return (point, guides);
        var x = others.MinBy(o => Math.Abs(o.X - point.X)).X;
        var y = others.MinBy(o => Math.Abs(o.Y - point.Y)).Y;
        var result = point;
        if (Math.Abs(x - point.X) <= reach) { result = result with { X = x }; guides.Add(new(true, x)); }
        if (Math.Abs(y - point.Y) <= reach) { result = result with { Y = y }; guides.Add(new(false, y)); }
        return (result, guides);
    }

    /// <summary>The node an arrow key goes to: the nearest that way, and what is off to the side counts double.</summary>
    public static string? Neighbor(string id, NodeDirection direction, IReadOnlyDictionary<string, NodePoint> places)
    {
        if (!places.TryGetValue(id, out var from)) return null;
        string? best = null;
        var least = double.PositiveInfinity;
        foreach (var (key, to) in places.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (key == id) continue;
            double dx = to.X - from.X, dy = to.Y - from.Y;
            var (ahead, aside) = direction switch
            {
                NodeDirection.Left => (-dx, dy),
                NodeDirection.Right => (dx, dy),
                NodeDirection.Up => (-dy, dx),
                _ => (dy, dx),
            };
            if (ahead <= 1) continue;
            var cost = ahead + Math.Abs(aside) * 2;
            if (cost < least) (best, least) = (key, cost);
        }
        return best;
    }

    /// <summary>The node under a point of the canvas: the last drawn, which is the one on top.</summary>
    public static string? NodeAt(NodePoint point, IReadOnlyList<string> order, IReadOnlyDictionary<string, NodePoint> places, NodeSize node)
    {
        for (var at = order.Count - 1; at >= 0; at--)
            if (places.TryGetValue(order[at], out var center) && Math.Abs(center.X - point.X) <= node.Width / 2 && Math.Abs(center.Y - point.Y) <= node.Height / 2)
                return order[at];
        return null;
    }

    /// <summary>The node whose port (the middle of its right side) is under a point of the view, within <paramref name="reach"/>.</summary>
    public static string? PortAt(NodePoint inView, IReadOnlyList<string> order, IReadOnlyDictionary<string, NodePoint> places, NodeSize node, NodeViewport viewport, double reach)
    {
        string? best = null;
        var least = reach;
        foreach (var id in order)
        {
            if (!places.TryGetValue(id, out var center)) continue;
            var distance = viewport.InView(new(center.X + node.Width / 2, center.Y)).DistanceTo(inView);
            if (distance <= least) (best, least) = (id, distance);
        }
        return best;
    }

    /// <summary>How a connection is drawn in the view, or null when one of its nodes has no place.</summary>
    public static NodeCurve? Curve(NodeLink link, IReadOnlyDictionary<string, NodePoint> places, NodeSize node, NodeViewport viewport) =>
        places.TryGetValue(link.From, out var from) && places.TryGetValue(link.To, out var to)
            ? new NodeCurve(viewport.InView(new(from.X + node.Width / 2, from.Y)), viewport.InView(new(to.X - node.Width / 2, to.Y)), viewport.Scale)
            : null;

    /// <summary>The connection nearest to a point of the view, within <paramref name="reach"/>.</summary>
    public static NodeLink? LinkAt(NodePoint inView, IEnumerable<NodeLink> links, IReadOnlyDictionary<string, NodePoint> places, NodeSize node, NodeViewport viewport, double reach)
    {
        NodeLink? best = null;
        var least = reach;
        foreach (var link in links)
        {
            if (Curve(link, places, node, viewport) is not { } curve) continue;
            var distance = curve.Distance(inView);
            if (distance <= least) (best, least) = (link, distance);
        }
        return best;
    }
}
