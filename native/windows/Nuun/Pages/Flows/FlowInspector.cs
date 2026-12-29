using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Engine;
using Nuun.Core.Flows;
using Nuun.Core.Library;
using Nuun.Core.Localization;
using Nuun.Core.Shell;
using Nuun.Pages.Library;
using Nuun.Ui;
using Shapes = Microsoft.UI.Xaml.Shapes;

namespace Nuun.Pages.Flows;

/// <summary>
/// The pieces of the flow editor that only draw: a node's face (`FlowNode`), the options of a block (`FlowBlockPanel`) and
/// a trial's groups, as in FlowEditor.swift. What each block admits comes from the recipe (`editable`), never from here.
/// </summary>
static class FlowInspector
{
    static readonly GridLength Rest = new(1, GridUnitType.Star);

    // ---------- Small pieces ----------

    public static StackPanel Header(string title)
    {
        var header = SectionHeader.Build(title);
        header.Margin = new Thickness(0);
        return header;
    }

    public static TextBlock Caption(string text) => UI.Text(text, TextRole.Muted, 12);

    public static StackPanel Group(string title, params UIElement?[] content)
    {
        var column = UI.Column(6, Header(title));
        foreach (var element in content) if (element is not null) column.Children.Add(element);
        return column;
    }

    /// <summary>A small button at the left. <paramref name="tag"/> keeps the keyboard on it when the panel is drawn again.</summary>
    public static NuButton Small(string text, Action click, string? glyph = null, bool destructive = false, string? tag = null)
    {
        var button = UI.Button(text, click, glyph: glyph, destructive: destructive);
        button.Padding = new Thickness(8, 3, 8, 3);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Tag = tag ?? text;
        return button;
    }

    /// <summary>What is wrong, with its icon; the text says it, so color is not alone.</summary>
    public static Grid Warning(string text, double size = 13)
    {
        var words = UI.Colored(text, "warning", size);
        words.TextWrapping = TextWrapping.Wrap;
        var icon = UI.Icon("\uE7BA", size, "warning");
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 2, 0, 0);
        var line = UI.Columns((icon, GridLength.Auto), (words, Rest));
        line.ColumnSpacing = Space.S8;
        return line;
    }

    // ---------- A node ----------

    /// <summary>A block on the canvas: what it is, what happens there and what this flow changes.</summary>
    public static NodeFace Face(string id, FlowBlock? block, string note, bool off, bool picked, string problem)
    {
        if (block is null) return new(id, id, "", () => UI.Text(id, TextRole.Muted, 12));
        var body = note.Length > 0 ? note : block.Detail;
        var name = string.Join(". ", new[] { block.Title, body, block.Step.Title() }.Where(text => text.Length > 0));
        var key = string.Join("\n", block.Glyph, block.Title, note, block.Detail, block.Step, off, picked, problem.Length > 0);
        return new(key, name, problem, () => Draw(block, note, off, picked, problem.Length > 0));
    }

    static UIElement Draw(FlowBlock block, string note, bool off, bool picked, bool wrong)
    {
        var theme = ThemeService.Current;
        var quiet = off || block.Step == FlowStep.Missing;
        var radius = theme.Roles.Skin.PanelRadius();
        // Two fills: the grid and the lines never show through a node.
        var fill = new Shapes.Rectangle { Fill = theme.Brush("canvas"), RadiusX = radius, RadiusY = radius };
        var raised = new Shapes.Rectangle { Fill = theme.Brush("raised"), Opacity = 0.45, RadiusX = radius, RadiusY = radius };
        var edge = new Shapes.Rectangle
        {
            Stroke = theme.Brush(wrong ? "warning" : picked ? "accentText" : "ink"), StrokeThickness = picked ? 2 : Math.Max(1, theme.Roles.Skin.LineWidth()),
            Opacity = wrong || picked ? 1 : quiet ? 0.4 : 0.25, RadiusX = radius, RadiusY = radius,
        };
        if (quiet && !picked) edge.StrokeDashArray = new DoubleCollection { 4, 3 };

        var title = UI.Text(block.Title, TextRole.Body, 13);
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        title.MaxLines = 2;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        if (quiet) title.Foreground = theme.Brush("muted");
        var head = new Grid { ColumnSpacing = 6 };
        foreach (var width in new[] { GridLength.Auto, Rest, GridLength.Auto }) head.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        head.Children.Add(UI.Icon(block.Glyph, 14, quiet ? "muted" : "accentText"));
        Grid.SetColumn(title, 1);
        head.Children.Add(title);
        if (wrong)
        {
            var mark = UI.Icon("\uE7BA", 13, "warning");
            Grid.SetColumn(mark, 2);
            head.Children.Add(mark);
        }

        var content = new Grid { Padding = new Thickness(10, 8, 10, 8) };
        foreach (var height in new[] { GridLength.Auto, Rest, GridLength.Auto }) content.RowDefinitions.Add(new RowDefinition { Height = height });
        content.Children.Add(head);
        if (note.Length > 0 || block.Detail.Length > 0)
        {
            var body = note.Length > 0 ? UI.Colored(note, off ? "muted" : "accentText", 11) : UI.Text(block.Detail, TextRole.Muted, 11);
            body.TextWrapping = TextWrapping.Wrap;
            body.MaxLines = 2;
            body.TextTrimming = TextTrimming.CharacterEllipsis;
            body.Margin = new Thickness(0, Space.S4, 0, 0);
            Grid.SetRow(body, 1);
            content.Children.Add(body);
        }
        var step = UI.Text(block.Step.Title(), TextRole.Muted, 10);
        step.TextWrapping = TextWrapping.NoWrap;
        step.TextTrimming = TextTrimming.CharacterEllipsis;
        var foot = UI.Columns((UI.Icon(block.Step.Glyph(), 10, "muted"), GridLength.Auto), (step, Rest));
        foot.ColumnSpacing = Space.S4;
        Grid.SetRow(foot, 2);
        content.Children.Add(foot);

        var host = new Grid();
        foreach (var layer in new UIElement[] { fill, raised, content, edge }) host.Children.Add(layer);
        // The node's own name says all of it.
        AutomationProperties.SetAccessibilityView(content, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        return host;
    }

    // ---------- The panel of a block ----------

    /// <summary>What it does, what can change, what it needs and what happens without it.</summary>
    /// <param name="set">An option and its new value; null goes back to the one Ingreso chooses.</param>
    public static IEnumerable<UIElement> Block(AppState state, JsonNode? block, FlowBlock? shown, FlowDraft draft, bool plannable,
        IEnumerable<UIElement> problems, Action<string, JsonNode?> set, Action restore)
    {
        var id = J.S(block, "id");
        var options = J.Strings(block, "editable");
        var off = draft.IsOff(block);
        var enabled = !FlowStore.Saving;

        var title = UI.Text(FlowStore.Text(block, "title"), TextRole.Heading, 15);
        var head = UI.Columns((UI.Icon(FlowWords.Glyph(J.S(block, "symbol")), 15, "accentText"), GridLength.Auto), (title, Rest));
        head.ColumnSpacing = Space.S8;
        yield return UI.Column(6, head,
            shown is null ? null : UI.Row(Space.S4, UI.Icon(shown.Step.Glyph(), 11, "muted"), Caption(shown.Step.Title())),
            UI.Text(FlowStore.Text(block, "detail"), TextRole.Body, 13));
        foreach (var problem in problems) yield return problem;

        if (options.Count > 0)
        {
            var column = UI.Column(10, Header(Loc.T("Opciones")));
            void Check(string text, string option, bool on, Action<bool> changed, bool works = true)
            {
                var box = SuiteKit.Check(text, on, changed);
                box.Tag = option;
                box.IsEnabled = enabled && works;
                column.Children.Add(box);
            }
            void Choose(string text, string option, IReadOnlyList<(string Key, string Title)> values, bool works = true)
            {
                var box = Choice(text, values, J.S(draft.Value(option, block)), key => set(option, key.Length == 0 ? null : JsonValue.Create(key)));
                box.Tag = option;
                box.IsEnabled = enabled && works;
                column.Children.Add(box);
            }
            void Passes(string text, string kind) => Check(text, kind, J.B(draft.Value(kind, block)), on => set(kind, JsonValue.Create(on)));

            if (options.Contains("off"))
                Check(J.S(block, "kind") == "copy" ? Loc.T("Hacer esta copia") : Loc.T("Ofrecer la limpieza"), "off", !off, on => set("off", JsonValue.Create(!on)));
            if (options.Contains("video"))
            {
                Passes(Loc.T("Video"), "video");
                Passes(Loc.T("Fotos"), "photo");
                if (J.B(draft.Value("photo", block)))
                    Choose(Loc.T("De las fotos"), "photos", [("both", Loc.T("RAW y JPG")), ("jpg", Loc.T("Sólo JPG")), ("raw", Loc.T("Sólo RAW"))]);
                Passes(Loc.T("Audio"), "audio");
            }
            if (options.Contains("volume")) Choose(Loc.T("Disco"), "volume", Disks(state, block, draft), !off);
            if (options.Contains("start"))
            {
                if (J.OptionalBool(block, "options", "start") is not null)
                    Check(Loc.T("Llega marcada"), "start", J.B(draft.Value("start", block)), on => set("start", JsonValue.Create(on)), !off);
                else
                    Choose(Loc.T("Al empezar"), "start",
                        [("all", Loc.T("Todo el lote")), ("some", Loc.T("Elegir archivos")), ("none", Loc.T("Ninguno · sólo respaldo"))], !off);
            }
            if (options.Contains("absent"))
                Choose(Loc.T("Si falta el disco"), "absent", [("defer", Loc.T("Respaldar y dejarla pendiente")), ("wait", Loc.T("Esperar a que esté"))], !off);
            if (draft.Blocks.ContainsKey(id))
            {
                var back = Small(Loc.T("Volver al preset"), restore);
                back.IsEnabled = enabled;
                column.Children.Add(back);
            }
            yield return column;
        }

        var facts = Group(Loc.T("Cómo se comporta"));
        foreach (var fact in Facts(block, id, off, plannable, options.Count == 0)) facts.Children.Add(Caption(fact));
        if (shown?.Recognizes is { Count: > 0 } recognizes) facts.Children.Add(Caption(Loc.F("Reconoce: {0}", string.Join(" · ", recognizes))));
        yield return facts;
    }

    /// <summary>A choice that tells what was chosen once its list is closed, so the panel can be drawn again without taking the keyboard.</summary>
    public static ComboBox Choice(string header, IReadOnlyList<(string Key, string Title)> options, string chosen, Action<string> changed)
    {
        string? waiting = null;
        ComboBox? box = null;
        box = SuiteKit.Choice(header, options, chosen, key =>
        {
            if (box is { IsDropDownOpen: true }) waiting = key;
            else changed(key);
        });
        box.DropDownClosed += (_, _) =>
        {
            if (waiting is not { } key) return;
            waiting = null;
            changed(key);
        };
        return box;
    }

    static IReadOnlyList<(string Key, string Title)> Disks(AppState state, JsonNode? block, FlowDraft draft)
    {
        var role = J.S(block, "disk") == "archive" ? VolumeRole.Archive : VolumeRole.Work;
        var found = new List<(string Key, string Title)> { ("", Loc.T("El elegido en Ingreso")) };
        found.AddRange(state.Volumes.Where(volume => volume.Role == role && volume.Id.Length > 0).Select(volume => (volume.Id, volume.Name)));
        var chosen = J.S(draft.Value("volume", block));
        if (found.All(disk => disk.Key != chosen)) found.Add((chosen, Loc.T("Un disco que este PC no conoce")));
        return found;
    }

    /// <summary>What it needs and what happens without it, by the kind of block; nothing here is a setting.</summary>
    static IEnumerable<string> Facts(JsonNode? block, string id, bool off, bool plannable, bool fixedStep)
    {
        var backup = J.S(block, "disk") == "archive";
        switch (J.S(block, "kind"))
        {
            case "source":
                yield return Loc.T("Aquí empieza el flujo. Sólo se lee: nada cambia en el origen hasta el final.");
                break;
            case "filter" when id == "type":
                yield return Loc.T("Decide qué llega a la copia para editar. El respaldo siempre recibe todo.");
                yield return Loc.T("Lo que marcas a mano en Ingreso se copia aunque el filtro no lo deje pasar.");
                break;
            case "filter":
                yield return Loc.T("Separa lo que sigue de lo que no, sin mover nada.");
                break;
            case "copy":
                yield return backup && plannable ? Loc.T("Es la copia obligatoria: sin su disco, el flujo no empieza.") : Loc.T("Necesita su disco conectado.");
                yield return Loc.T("Cada archivo se lee de nuevo y se compara con el original. Si no coincide, no cuenta como copiado.");
                break;
            case "exit":
                yield return Loc.T("Sólo después de verificar todas las copias requeridas, y cuando lo confirmas en el plan.");
                if (off) yield return Loc.T("Apagada: la tarjeta queda como está.");
                break;
            default:
                yield return Loc.T("Un paso entre copias: no toca los archivos ya respaldados.");
                break;
        }
        if (plannable && fixedStep) yield return Loc.T("Este paso no tiene opciones.");
    }

    // ---------- A trial ----------

    /// <summary>What a trial found: a row per kind of file, and an example of the picked one.</summary>
    public static IEnumerable<UIElement> Trial(FlowTrial trial, string group, Action<string> pick)
    {
        var name = UI.Text($"{trial.Source} · {Presentation.Bytes((long)trial.Bytes)}", TextRole.Body, 13);
        name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        yield return UI.Column(6, name, Caption(Loc.T("Sólo es el plan: no se copió ni se borró nada.")));
        var rows = UI.Column(Space.S4);
        foreach (var way in trial.Groups) rows.Children.Add(Way(way, way.Id == group, () => pick(way.Id)));
        yield return rows;
        if (trial.Groups.FirstOrDefault(way => way.Id == group) is { } picked)
            yield return Group(Loc.T("Por ejemplo"), Path(Loc.T("Respaldo"), J.S(picked.Example, "archive")),
                picked.Work ? Path(Loc.T("Edición"), J.S(picked.Example, "work")) : null);
        if (trial.Pending) yield return Caption(Loc.T("El disco de edición no está conectado: esa copia quedaría pendiente."));
        if (trial.Retained > 0) yield return Caption(Loc.F("Sin clasificar, se quedan en la fuente: {0}", trial.Retained));
    }

    static StackPanel Path(string label, string path)
    {
        var text = UI.Text(path, TextRole.Mono, 11);
        text.IsTextSelectionEnabled = true;
        text.MaxLines = 4;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        ToolTipService.SetToolTip(text, path);
        return UI.Column(1, Caption(label), text);
    }

    static NuToggle Way(FlowTrialGroup way, bool selected, Action pick)
    {
        var (name, glyph) = way.Kind switch
        {
            "session" => (Loc.T("Sesiones de devyat"), "record.circle"),
            "video" => (Loc.T("Video"), "video"),
            "image" => (Loc.T("Fotos JPG"), "photo"),
            "raw_image" => (Loc.T("Fotos RAW"), "camera.aperture"),
            "audio" => (Loc.T("Audio"), "waveform"),
            _ => (Loc.T("Índices y miniaturas"), "doc"),
        };
        var size = Loc.F("Archivos: {0} · {1}", way.Files, Presentation.Bytes((long)way.Bytes));
        var goes = way.Work ? Loc.T("Respaldo y edición") : way.Stopped ? Loc.T("Sólo respaldo: lo detiene el filtro") : Loc.T("Sólo respaldo");
        // Every line follows the row's own foreground, so it reads on the selected fill of any skin.
        static TextBlock Line(string text, double size, double opacity) => new() { Text = text, FontSize = size, Opacity = opacity, TextWrapping = TextWrapping.Wrap };
        var icon = UI.Icon(FlowWords.Glyph(glyph), 14, "accentText");
        if (selected) icon.ClearValue(IconElement.ForegroundProperty);
        var title = Line(name, 13, 1);
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        var content = UI.Columns((icon, new GridLength(18)), (UI.Column(1, title, Line(size, 12, 0.8), Line(goes, 12, 0.8)), Rest));
        content.ColumnSpacing = Space.S8;
        var row = new NuToggle
        {
            Card = true, Content = content, IsChecked = selected, Tag = "way." + way.Id, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8),
        };
        AutomationProperties.SetName(row, $"{name}. {size}. {goes}");
        row.Click += (_, _) => { row.IsChecked = true; pick(); };
        return row;
    }
}
