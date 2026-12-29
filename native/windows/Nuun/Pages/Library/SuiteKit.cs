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
using Nuun.Core.Localization;
using Nuun.Core.Suite;
using Nuun.Ui;

namespace Nuun.Pages.Library;

/// <summary>The pieces the suite's screens share: Controladores, its page and its lights, and Luces in Inicio.</summary>
static class SuiteKit
{
    static readonly GridLength Rest = new(1, GridUnitType.Star);

    /// <summary>A panel that fills its place and scrolls on its own.</summary>
    public static NuSurface Scrolling(UIElement content, double padding = 12) => UI.Surface(SurfaceKind.Panel, new ScrollViewer
    {
        Content = content, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        // The bar never covers what it scrolls.
        Padding = new Thickness(0, 0, Space.S12, 0),
    }, padding);

    /// <summary>A row of a list that stays selected. <paramref name="tag"/> keeps the keyboard's focus when the list is drawn again.</summary>
    public static NuToggle Row(string glyph, string title, string? detail, bool selected, string tag, Action pick, UIElement? trailing = null, string role = "muted")
    {
        var text = UI.Column(0, new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrEmpty(detail))
            text.Children.Add(new TextBlock { Text = detail, FontSize = 11, Opacity = 0.8, TextTrimming = TextTrimming.CharacterEllipsis });
        text.VerticalAlignment = VerticalAlignment.Center;
        var icon = UI.Icon(glyph, 14, role);
        // On the selected fill the icon follows the row's own foreground.
        if (selected) icon.ClearValue(IconElement.ForegroundProperty);
        var content = UI.Columns((icon, GridLength.Auto), (text, Rest), (trailing ?? new Grid(), GridLength.Auto));
        content.ColumnSpacing = Space.S8;
        var row = new NuToggle
        {
            Content = content, IsChecked = selected, Tag = tag, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6),
        };
        AutomationProperties.SetName(row, string.IsNullOrEmpty(detail) ? title : $"{title}, {detail}");
        ToolTipService.SetToolTip(row, string.IsNullOrEmpty(detail) ? title : $"{title}\n{detail}");
        row.Click += (_, _) => pick();
        return row;
    }

    /// <summary>Draws a list again and gives the keyboard back to the row that had it.</summary>
    public static void KeepingFocus(Panel panel, Action draw)
    {
        var tag = panel.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is FrameworkElement { Tag: string held } focused && Inside(panel, focused) ? held : null;
        draw();
        if (tag is null) return;
        panel.DispatcherQueue.TryEnqueue(() => Find(panel, tag)?.Focus(FocusState.Programmatic));
    }

    /// <summary>The keyboard is on <paramref name="part"/> or on something in it.</summary>
    public static bool HasFocus(FrameworkElement part) =>
        part.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is DependencyObject held && Inside(part, held);

    static bool Inside(DependencyObject panel, DependencyObject? element)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element)) if (ReferenceEquals(element, panel)) return true;
        return false;
    }

    static Control? Find(DependencyObject parent, string tag)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Control { Tag: string found } control && found == tag) return control;
            if (Find(child, tag) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>One control on a device's face: a button with its own fill, whatever the skin.</summary>
    public static Button Pad(double side, Brush fill, string name, bool round, string? text, string? glyph, Action pick)
    {
        var pad = new Button
        {
            Width = side, Height = side, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(round ? side / 2 : Math.Max(3, side / 8)), Background = fill,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
        };
        // The fill says something, so passing over it or pressing it does not change it.
        // Its edge is a brush of its own that Edge colours, the same in every state.
        var edge = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        pad.BorderBrush = edge;
        foreach (var state in new[] { "PointerOver", "Pressed", "Disabled" })
        {
            pad.Resources["ButtonBackground" + state] = fill;
            pad.Resources["ButtonBorderBrush" + state] = edge;
        }
        if (glyph is not null) pad.Content = new FontIcon { Glyph = glyph, FontSize = side * 0.38, Foreground = OnPad, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") };
        else if (text is not null) pad.Content = new TextBlock { Text = text, FontSize = Math.Max(9, side / 3), FontWeight = FontWeights.Bold, Foreground = OnPad };
        AutomationProperties.SetName(pad, name);
        ToolTipService.SetToolTip(pad, name);
        pad.Click += (_, _) => pick();
        return pad;
    }

    /// <summary>The pad's edge: selected, or the one the suite keeps.</summary>
    public static void Edge(Button pad, string? role)
    {
        if (pad.BorderBrush is SolidColorBrush edge)
            edge.Color = role is null ? Microsoft.UI.Colors.Transparent : ThemeService.Color(ThemeService.Current.Roles.ByName()[role]);
    }

    static readonly ThemeColor Dark = new(0.08, 0.08, 0.08);
    static SolidColorBrush OnPad => ThemeService.NewBrush(Dark);

    /// <summary>One of the nine colours of the controllers, as the device shows it.</summary>
    public static ThemeColor Named(string color) => ThemeColor.Hex(color switch
    {
        "red" => "#F2564B", "orange" => "#F7963B", "yellow" => "#F5D142", "green" => "#4CC466", "cyan" => "#4BC9DE",
        "blue" => "#4F8DF7", "purple" => "#A36BEB", "pink" => "#F06FB2", _ => "#F2F2F2",
    });

    public static string ColorName(string color) => color switch
    {
        "red" => Loc.T("Rojo"), "orange" => Loc.T("Naranja"), "yellow" => Loc.T("Amarillo"), "green" => Loc.T("Verde"), "cyan" => Loc.T("Cian"),
        "blue" => Loc.T("Azul"), "purple" => Loc.T("Morado"), "pink" => Loc.T("Rosa"), "white" => Loc.T("Blanco"), _ => color,
    };

    /// <summary>A round sample of a colour; hollow without one.</summary>
    public static Border Dot(string? hex, double size = 12) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size / 2), VerticalAlignment = VerticalAlignment.Center,
        BorderThickness = new Thickness(1), BorderBrush = ThemeService.Current.Brush("line"),
        Background = ThemeColor.FromHex(hex) is { } color ? ThemeService.NewBrush(color) : ThemeService.Current.Brush("raised"),
    };

    /// <summary>A choice of a few, with its name over it. <paramref name="changed"/> only hears the person.</summary>
    public static ComboBox Choice(string header, IReadOnlyList<(string Key, string Title)> options, string chosen, Action<string> changed)
    {
        var box = new ComboBox { Header = header, HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (key, title) in options) box.Items.Add(new ComboBoxItem { Content = title, Tag = key });
        for (var i = 0; i < options.Count; i++) if (options[i].Key == chosen) box.SelectedIndex = i;
        AutomationProperties.SetName(box, header);
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: string key }) changed(key); };
        return box;
    }

    /// <summary>A line of text with its name over it.</summary>
    public static TextBox Line(string header, string text, Action<string> changed, string? help = null)
    {
        var box = new TextBox { Header = header, Text = text, HorizontalAlignment = HorizontalAlignment.Stretch, IsSpellCheckEnabled = false };
        AutomationProperties.SetName(box, header);
        if (help is not null) { ToolTipService.SetToolTip(box, help); AutomationProperties.SetHelpText(box, help); }
        box.TextChanged += (_, _) => { if (box.Text != text) { text = box.Text; changed(text); } };
        return box;
    }

    public static CheckBox Check(string text, bool on, Action<bool> changed)
    {
        var box = new CheckBox { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, IsChecked = on, MinWidth = 0 };
        AutomationProperties.SetName(box, text);
        box.Click += (_, _) => changed(box.IsChecked == true);
        return box;
    }

    /// <summary>A button with the colour on it that opens the system's picker; it tells the colour once, when the picker closes.</summary>
    /// <param name="hex">The colour now: asked each time the picker opens.</param>
    public static NuButton ColorButton(string name, Func<string?> hex, Action<string> chosen)
    {
        var picker = new ColorPicker
        {
            IsAlphaEnabled = false, IsHexInputVisible = true, IsMoreButtonVisible = false,
        };
        var opened = picker.Color;
        var button = new NuButton { Content = UI.Row(Space.S8, Dot(hex(), 14), new TextBlock { Text = name }) };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        var flyout = new Flyout { Content = picker };
        flyout.Opening += (_, _) => opened = picker.Color = ThemeService.Color(ThemeColor.FromHex(hex()) ?? new ThemeColor(1, 0.8, 0.5));
        flyout.Closed += (_, _) =>
        {
            var color = picker.Color;
            if (color != opened) chosen(LightColor.Hex((color.R / 255.0, color.G / 255.0, color.B / 255.0)));
        };
        button.Flyout = flyout;
        return button;
    }

    public static TextBlock Caption(string text) => UI.Text(text, TextRole.Muted, 12);
    public static TextBlock Label(string text) => UI.Text(text, TextRole.Label, 12);

    /// <summary>«Modelo   Launchpad Pro», read as one line.</summary>
    public static Grid Fact(string name, string value)
    {
        var row = UI.Columns((UI.Text(name, TextRole.Muted, 13), GridLength.Auto), (UI.Text(value, TextRole.Body, 13), Rest));
        ((TextBlock)row.Children[1]).HorizontalAlignment = HorizontalAlignment.Right;
        ((TextBlock)row.Children[1]).TextAlignment = TextAlignment.Right;
        return row;
    }

    /// <summary>A line with its icon in a tone's colour.</summary>
    public static Grid Note(string glyph, string text, string role)
    {
        var line = UI.Columns((UI.Icon(glyph, 14, role), GridLength.Auto), (UI.Text(text, TextRole.Body, 13), Rest));
        line.ColumnSpacing = Space.S8;
        ((FontIcon)line.Children[0]).VerticalAlignment = VerticalAlignment.Top;
        return line;
    }

    public static void Announce(UIElement element) => AutomationProperties.SetLiveSetting(element, AutomationLiveSetting.Polite);

    /// <summary>«1 luz», «3 luces».</summary>
    public static string LightCount(int count) => Loc.Count(count, "{0} luz", "{0} luces");

    /// <summary>Why the lights cannot be used now, or null when they can.</summary>
    public static string? LightsMissing =>
        Nuun.Suite.SuiteServices.Serves(LightsClient.Capability) ? null
        : Nuun.Suite.SuiteServices.Link?.Record() is null ? Loc.T("Las luces las maneja el agente de la suite, y ahora no corre en esta máquina.")
        : Loc.T("El agente de esta máquina es anterior a las luces: actualízalo en Ajustes → Suite.");
}
