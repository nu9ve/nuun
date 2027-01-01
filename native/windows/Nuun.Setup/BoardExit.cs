using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.Graphics.Canvas.Geometry;
using Nu9ve.Stage;
using Windows.Foundation;

namespace Nuun.Setup;

sealed partial class BoardScene
{
    // Seconds from the trimmed attack of the two open takes, as on the Mac.
    static readonly double[] clicks = [0, 0.20, 0.375, 0.53, 0.66, 0.775, 0.875, 0.96, 1.035, 1.10, 1.16, 1.215, 1.27, 1.325, 1.38];
    static readonly double[] cuts = [0, 109, 237, 282, 385, 489, 596, 681, 770];

    static double Ease(double value)
    {
        var p = Math.Clamp(value, 0, 1);
        return p * p * (3 - 2 * p);
    }

    public void Depart(CanvasDrawingSession session, StageDeparture exit)
    {
        var hit = Math.Min(1.50, exit.Duration / 2);
        var tail = Math.Clamp((exit.Seconds - hit) / Math.Max(0.001, exit.Duration - hit), 0, 1);
        if (poster) PosterExit(session, exit, hit, tail);
        else SteelExit(session, exit, hit, tail);
    }

    // Blank the actual cards to the clicks without changing their state if launching fails.
    void SteelExit(CanvasDrawingSession session, StageDeparture exit, double hit, double tail)
    {
        using var sheet = new CanvasCommandList(session);
        using (var draw = sheet.CreateDrawingSession())
        {
            draw.DrawImage(exit.Window);
            foreach (var flap in flaps)
            {
                var start = flap.Big ? clicks[Math.Clamp((int)((flap.X - 72) / 91), 0, 4)]
                    : flap.H == 25 ? clicks[5] + (flap.X - 74) * 0.00042
                    : clicks[8 + 2 * Math.Clamp((int)((flap.Y - 608) / 39), 0, 2)] + (flap.X - 74) * 0.00018;
                var turn = Ease((exit.Seconds - start) / (flap.Big ? 0.21 : 0.11));
                if (turn > 0) Card(draw, flap, turn);
            }
            for (var i = 0; i < rows.Length; i++)
                Lamp(draw, rows[i], exit.Frame, Ease((exit.Seconds - clicks[8 + 2 * i]) / 0.09));
        }
        if (exit.Seconds < hit)
        {
            session.DrawImage(sheet);
            return;
        }
        // Split the entire board at its hinges. SourceAtop keeps the steel inside the silhouette.
        using var steel = new CanvasLinearGradientBrush(session, [
            new() { Position = 0, Color = Rgb(0x101113) }, new() { Position = 0.33f, Color = Rgb(0x44484B) },
            new() { Position = 0.67f, Color = Rgb(0x232629) }, new() { Position = 1, Color = Rgb(0x0D0E10) }]);
        using var faces = new CanvasCommandList(session);
        using (var draw = faces.CreateDrawingSession())
        {
            for (int i = 0; i + 1 < cuts.Length; i++)
            {
                double mid = (cuts[i] + cuts[i + 1]) / 2, progress = (tail - i * 0.069) / 0.51;
                var close = Ease(progress / 0.44);
                var open = Math.Cos(Ease((progress - 0.44) / 0.56) * Math.PI / 2);
                var reach = (mid - cuts[i]) * open;
                if (reach <= 0.05) continue;
                var slice = new Rect(0, mid - reach, exit.Place.Width, 2 * reach);
                session.DrawImage(sheet, slice, slice);
                if (close <= 0) continue;
                for (int side = -1; side <= 1; side += 2)
                {
                    double edge = mid + side * reach, lip = edge - side * reach * close;
                    steel.StartPoint = new(0, (float)edge);
                    steel.EndPoint = new(0, (float)lip);
                    draw.FillRectangle(new Rect(0, Math.Min(edge, lip), slice.Width, reach * close), steel);
                    draw.FillRectangle(new Rect(0, lip - 0.8, slice.Width, 1.6), Rgb(0xFFB446, open * Math.Min(1, close * 4)));
                }
            }
        }
        session.DrawImage(faces, exit.Place, exit.Place, 1, CanvasImageInterpolation.Linear, CanvasComposite.SourceAtop);
        if (tail < 1.0 / 9)
        {
            using var light = new ColorSourceEffect { Color = Rgb(0xFFFFFF) };
            session.DrawImage(light, exit.Place, exit.Place, (float)(0.085 * (1 - tail * 9)), CanvasImageInterpolation.Linear, CanvasComposite.SourceAtop);
        }
    }

    // Overprint the poster on the three original diagonals. The sun advances one notch per click.
    void PosterExit(CanvasDrawingSession session, StageDeparture exit, double hit, double tail)
    {
        var spread = Ease(tail / 0.10);
        var sweep = Ease((tail - 0.07) / 0.93);
        var offset = -1350 * sweep;
        var corner = 410 + (exit.Place.Width - 410) * (1 - spread) + offset;
        var height = exit.Place.Height;
        if (tail >= 1) return;
        using var path = new CanvasPathBuilder(session);
        path.BeginFigure(-1000, 0);
        path.AddLine((float)corner, 0);
        path.AddLine((float)(corner + height), (float)height);
        path.AddLine(-1000, (float)height);
        path.EndFigure(CanvasFigureLoop.Closed);
        using var paper = CanvasGeometry.CreatePath(path);
        if (corner + height >= 0)
        using (session.CreateLayer(1, paper))
        {
            session.DrawImage(exit.Window);
            // Restore only the original sun and rail area. Leave controls and the printed cards untouched.
            var patch = new Rect(299, 0, 282, 215);
            session.DrawImage(board!.Image, patch, board.Source(patch));
            foreach (var flap in title) Card(session, flap);
            session.DrawImage(seams!.Image, patch, seams.Source(patch));
        }

        void Stripe(double x, double end, double width, uint color)
        {
            if (width > 0) session.DrawLine((float)(x - 60), -60, (float)(x + end), (float)end, Rgb(color), (float)width);
        }
        double length, weight;
        if (exit.Seconds < hit)
        {
            double run = 0, pulse = 0;
            foreach (var click in clicks)
            {
                var t = (exit.Seconds - click) / 0.105;
                if (t < 0) break;
                run += 3 * Ease(t);
                pulse = Math.Sin(Math.PI * Math.Min(1, t));
            }
            var up = Math.Max(Ease(exit.Seconds / 0.45), step == StageStep.Done ? 1 - Math.Pow(1 - Math.Clamp((since - 1.1) / 1.3, 0, 1), 3) : 0);
            var down = 0.86 + 0.14 * up;
            Sun(session, 372 + down * 130 + run, 36 + down * 120 + run, 30 + 25 * up + 6 * pulse);
            length = 204 + run;
            weight = 11 + 2 * pulse;
        }
        else
        {
            Stripe(354 + offset, height + 60, 84 * spread, 0xEEEAE0);
            Stripe(440 + offset + 62 * Math.Sin(Math.PI * sweep), height + 60, 30 * spread, 0xF2A93B);
            var y = 201 + 546 * sweep;
            Sun(session, y + 346 + offset, y, 55 + spread * 54);
            length = 249 + spread * height;
            weight = 11 + 6 * spread;
        }
        for (int i = 0; i < 3; i++) Stripe(308 + 30 * i + offset, length, weight, 0x141414);
    }
}
