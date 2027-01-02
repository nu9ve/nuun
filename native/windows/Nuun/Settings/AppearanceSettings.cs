using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Nu9ve.Format;
using Nu9ve.Sound;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nu9ve.WinUI.Controls;
using Nuun.Core.Theme;
using Nuun.Platform;
using Nuun.Core.Localization;
using Nuun.Ui;
using static Nuun.Settings.SettingsKit;

namespace Nuun.Settings;

/// <summary>
/// Apariencia, one to one with the Mac (Appearance.swift) and in its four parts: Skin with its cards as preview and Época
/// for the period skins; Color, with the theme, the presets, H/S/V and «Restaurar claro · #FFBB5C»; Ícono; and Sonidos.
/// Every control changes what is on screen at once, in both windows.
/// </summary>
static class AppearanceSettings
{
    /// <summary>In the Mac's four parts; `appearance.sounds` opens the last one.</summary>
    public static UIElement Build(SettingsContext context) =>
        Paged("appearance", Glyphs.Appearance, Loc.T("Apariencia"),
            [("skin", Loc.T("Skin")), ("color", Loc.T("Color")), ("icon", Loc.T("Ícono")), ("sounds", Loc.T("Sonidos"))],
            part => part switch { "color" => ColorPart(context), "icon" => IconPart(), "sounds" => SoundsPart(), _ => SkinPart() });

    static UIElement IconPart()
    {
        var theme = ThemeService.Current;
        var prefs = theme.Preferences;
        var column = UI.Column(Space.S12);
        // Ícono (nu9ve-icon-v1 §5): Bender, the default, or the throwback Original; applied to the windows at once.
        var icons = UI.Row(Space.S12);
        foreach (var style in new[] { AppIconStyle.Bender, AppIconStyle.Original })
        {
            var picture = new Image { Width = 56, Height = 56 };
            var path = style.IcoPath(Path.Combine(AppContext.BaseDirectory, "Assets", "icons"));
            var png = Path.ChangeExtension(path, ".png");
            if (File.Exists(png)) picture.Source = new BitmapImage(new Uri(png));
            var label = UI.Text(style == AppIconStyle.Bender ? "MediaBender" : "nüün", TextRole.Body, 12);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var stack = UI.Column(Space.S4, picture.Source is null ? null : picture, label);
            var toggle = new NuToggle { Card = true, Content = stack, IsChecked = prefs.Icon == style, Padding = new Thickness(6) };
            AutomationProperties.SetName(toggle, style.Title());
            toggle.Click += (_, _) => theme.Update(theme.Preferences with { Icon = style });
            icons.Children.Add(toggle);
        }
        column.Children.Add(icons);
        column.Children.Add(Caption(Loc.T("Se ve en la barra de tareas, en el área de notificación y al cambiar de app mientras nüün está abierta; el ejecutable muestra siempre MediaBender.")));
        return column;
    }

    /// <summary>
    /// Where the three sliders stand: the record keeps #RRGGBB, which forgets the hue of a gray, and this window does not.
    /// </summary>
    static ColorDraft draft = ColorDraft.Of(NuunTheme.Defaults.Seed);

    static UIElement ColorPart(SettingsContext context)
    {
        var theme = ThemeService.Current;
        var prefs = theme.Preferences;
        var column = UI.Column(Space.S12);
        // Tema: off while the skin decides light or dark for its period (forcedDark with the era).
        var forced = prefs.Skin.ForcedDark(prefs.Era);
        var modes = UI.Row(Space.S4);
        AutomationProperties.SetName(modes, Loc.T("Tema"));
        foreach (var (mode, label) in new[] { (ThemeMode.Light, Loc.T("Claro")), (ThemeMode.Dark, Loc.T("Oscuro")), (ThemeMode.System, Loc.T("Sistema")) })
        {
            var toggle = UI.Toggle(label, prefs.Mode == mode, () => theme.Update(theme.Preferences with { Mode = mode }));
            toggle.IsEnabled = forced is null;
            modes.Children.Add(toggle);
        }
        column.Children.Add(Subheading(Loc.T("Tema")));
        column.Children.Add(modes);
        if (forced is { } dark)
            column.Children.Add(Caption(dark ? Loc.F("{0} siempre es oscuro; tu tema vuelve al elegir otro skin.", prefs.Skin.Name()) : Loc.F("{0} siempre es claro; tu tema vuelve al elegir otro skin.", prefs.Skin.Name())));
        else if (prefs.Mode == ThemeMode.System)
            column.Children.Add(Caption(Loc.T("«Sistema» sigue el modo de Windows sin cambiar el color de nüün.")));
        column.Children.Add(UI.Rule());

        // Color.
        column.Children.Add(Caption(Loc.T("El color base coordina fondo, superficies, controles y barra de título.")));
        var presets = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal };
        var chips = new List<(NuToggle Chip, string Hex)>();
        foreach (var preset in NuunTheme.Presets)
        {
            var swatch = new Border
            {
                Width = 16, Height = 16, CornerRadius = new CornerRadius(4), Background = ThemeService.NewBrush(preset.Color),
                BorderBrush = theme.Brush("line"), BorderThickness = new Thickness(1),
            };
            var toggle = UI.Toggle(preset.Name(), prefs.Seed.ToHex() == preset.Hex, () => theme.Update(theme.Preferences with { Base = preset.Hex }));
            toggle.Content = UI.Row(6, swatch, new TextBlock { Text = preset.Name() });
            toggle.Margin = new Thickness(0, 0, Space.S8, Space.S8);
            ToolTipService.SetToolTip(toggle, preset.Hex);
            presets.Children.Add(toggle);
            chips.Add((toggle, preset.Hex));
        }
        column.Children.Add(presets);
        draft = draft.Following(prefs.Seed);
        var start = ColorDraft.Of(NuunTheme.Defaults.Seed);
        // What the sliders make, while they move; the windows take it when the person lets go.
        var sample = new Border { Width = 32, Height = 24, CornerRadius = Space.Control, Background = ThemeService.NewBrush(draft.Color), BorderBrush = theme.Brush("line"), BorderThickness = new Thickness(1) };
        var refresh = new List<Action>();
        NuSliderRow Channel(string id, string label, double scale, double minimum, string unit, Func<ColorDraft, double> get, Func<ColorDraft, double, ColorDraft> set)
        {
            var row = new NuSliderRow(new ParamSpec("color." + id, label, minimum * scale, scale, 1, get(start) * scale, Unit: unit), ColorLabel)
            {
                Value = get(draft) * scale, Width = RowWidth, HorizontalAlignment = HorizontalAlignment.Left,
            };
            refresh.Add(() => row.Value = get(draft) * scale);
            row.Moved += (_, value) =>
            {
                draft = set(draft, value / scale);
                sample.Background = ThemeService.NewBrush(draft.Color);
            };
            row.Editing += (_, open) =>
            {
                if (!open && draft.Color.ToHex() is var hex && hex != theme.Preferences.Seed.ToHex()) theme.Update(theme.Preferences with { Base = hex });
            };
            return row;
        }
        column.Children.Add(Channel("hue", Loc.T("Matiz (H)"), 360, 0, "°", d => d.Hue, (d, value) => d with { Hue = value }));
        column.Children.Add(Channel("saturation", Loc.T("Saturación (S)"), 100, 0, "%", d => d.Saturation, (d, value) => d with { Saturation = value }));
        column.Children.Add(Channel("brightness", Loc.T("Brillo (V)"), 100, ColorDraft.MinimumValue, "%", d => d.Value, (d, value) => d with { Value = value }));
        context.Window.OnColor(() =>
        {
            var seed = theme.Preferences.Seed;
            draft = draft.Following(seed);
            sample.Background = ThemeService.NewBrush(draft.Color);
            foreach (var update in refresh) update();
            foreach (var (chip, hex) in chips) chip.IsChecked = hex == seed.ToHex();
        });
        var restore = UI.Button(Loc.F("Restaurar claro · {0}", NuunTheme.Defaults.Base), () =>
            theme.Update((theme.Preferences with { Mode = ThemeMode.Light, Base = NuunTheme.Defaults.Base }).WithSkin(ThemeSkin.Glass)));
        column.Children.Add(UI.Row(Space.S8, sample, restore));
        if (theme.HighContrast)
            column.Children.Add(Caption(Loc.T("Alto contraste de Windows activo: mandan los colores del sistema.")));
        return column;
    }

    static UIElement SkinPart()
    {
        var theme = ThemeService.Current;
        var prefs = theme.Preferences;
        var column = UI.Column(Space.S12);
        // Skin cards, each painted with its own palette (theme §4 «Conviene»).
        column.Children.Add(Caption(Loc.T("Cristal es el de todos los días. Los demás cambian la ventana completa: barra, controles, botones y letra de títulos. En Windows la ventana y sus botones siguen siendo del sistema.")));
        var skins = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 200 };
        foreach (var skin in ThemeSkinInfo.All) skins.Children.Add(SkinCard(skin, prefs));
        column.Children.Add(skins);

        // Época (theme §4): only Macintosh and Windows 9x; the skin's measures never change.
        if (prefs.Skin.HasEra())
        {
            var eras = UI.Row(Space.S4);
            AutomationProperties.SetName(eras, Loc.T("Época"));
            foreach (var (era, label) in new[] { (ThemeEra.Original, Loc.T("Original")), (ThemeEra.Tinted, Loc.T("Con tu color")) })
                eras.Children.Add(UI.Toggle(label, prefs.Era == era, () => theme.Update(theme.Preferences with { Era = era })));
            column.Children.Add(Subheading(Loc.T("Época")));
            column.Children.Add(eras);
            column.Children.Add(Caption(prefs.Era == ThemeEra.Tinted
                ? Loc.T("El papel, las reglas y la tinta salen de tu color, y sigue tu tema claro u oscuro.")
                : Loc.T("La paleta de la época, siempre clara; tu color queda en el acento.")));
        }
        return column;
    }

    /// <summary>
    /// nu9ve-sound-v1 §7, the core's `SoundSettingsRows` of the Mac: on or muted, the master volume, the mix per channel, and
    /// what happens while nüün plays and while this machine records. On and off travels with the appearance record; the
    /// levels are this window's.
    /// </summary>
    static UIElement SoundsPart()
    {
        var on = !Sounds.Muted;
        var saved = Sounds.Settings;
        UIElement Mix(SoundCategory channel, string name) =>
            Level(channel.Name, name, SoundSettings.Default.LevelOf(channel), saved.LevelOf(channel), on, (settings, value) => settings.WithMix(channel, value));
        var column = UI.Column(Space.S12, Switch(Loc.T("Sonidos de interfaz"), on, now => { if (now == Sounds.Muted) Sounds.ToggleMuted(); }),
            Caption(Loc.T("Silenciar está a un paso: Ctrl+Alt+S o el menú del ícono en el área de notificación.")));
        if (!Sounds.HasFiles) column.Children.Add(Caption(Loc.T("Esta copia de nüün no trae los archivos de sonido, así que calla aunque estén encendidos aquí.")));
        if (Sounds.SystemSchemeSilent)
            column.Children.Add(Caption(Loc.T("Windows tiene el esquema de sonido «Sin sonidos» (Configuración › Sistema › Sonido › Más opciones), así que nüün calla aunque estén encendidos aquí.")));
        column.Children.Add(UI.Column(Space.S8,
            Level("volume", Loc.T("Volumen general"), SoundSettings.Default.Volume, saved.Volume, on, (settings, value) => settings with { Volume = value }),
            Mix(SoundCategory.Interface, Loc.T("Interfaz")), Mix(SoundCategory.Alerts, Loc.T("Resultados")), Mix(SoundCategory.Notifications, Loc.T("Avisos")),
            Choice(Loc.T("Al reproducir o grabar"), on, saved.QuietWhilePlaying ? "quiet" : "keep",
                [("keep", Loc.T("Seguir sonando")), ("quiet", Loc.T("Callar"))], id => Sounds.Change(settings => settings with { QuietWhilePlaying = id == "quiet" })),
            Choice(Loc.T("Mientras se graba"), on, saved.WhileRecording.Code(),
                [("keep_playing", Loc.T("Seguir sonando")), ("quiet_interface", Loc.T("Callar la interfaz")), ("quiet_all", Loc.T("Callar todo"))],
                id => Sounds.Change(settings => settings with { WhileRecording = SoundCodes.Policy(id) ?? settings.WhileRecording }))));
        column.Children.Add(Caption(Loc.T("Vale cuando graba cualquier app de la suite. Callar la interfaz deja sonar los resultados y los avisos.")));
        column.Children.Add(Caption(Loc.T("El volumen de los avisos lo pone Windows; en 0 %, nüün los manda sin sonido.")));
        return column;
    }

    static UIElement Choice(string name, bool enabled, string chosen, (string Id, string Title)[] options, Action<string> choose)
    {
        var box = new ComboBox { MinWidth = 220, IsEnabled = enabled };
        AutomationProperties.SetName(box, name);
        foreach (var (id, title) in options)
        {
            var item = new ComboBoxItem { Content = title, Tag = id };
            box.Items.Add(item);
            if (id == chosen) box.SelectedItem = item;
        }
        box.SelectionChanged += (_, _) => { if ((box.SelectedItem as ComboBoxItem)?.Tag is string id) choose(id); };
        return Labeled(name, box, SoundLabel);
    }

    /// <summary>The widest label of Sonidos, so its controls start at the same place.</summary>
    const double SoundLabel = 190;

    const double ColorLabel = 105, RowWidth = 440;

    /// <summary>A 0…100 % level of the sounds, saved when the person lets go (not on every step of the drag).</summary>
    static NuSliderRow Level(string id, string name, double start, double value, bool enabled, Func<SoundSettings, double, SoundSettings> edit)
    {
        var row = new NuSliderRow(new ParamSpec("sound." + id, name, 0, 100, 1, start * 100, Unit: "%"), SoundLabel + Space.S12)
        {
            Value = value * 100, IsEnabled = enabled, Width = RowWidth, HorizontalAlignment = HorizontalAlignment.Left,
        };
        row.Editing += (_, open) => { if (!open) Sounds.Change(settings => edit(settings, row.Value / 100)); };
        return row;
    }

    static UIElement Labeled(string label, FrameworkElement control, double width = 105)
    {
        control.VerticalAlignment = VerticalAlignment.Center;
        return UI.Row(Space.S12, new TextBlock { Text = label, Width = width, VerticalAlignment = VerticalAlignment.Center, Foreground = ThemeService.Current.Brush("muted") }, control);
    }

    /// <summary>A card that previews the skin with its own roles (not the current ones).</summary>
    static UIElement SkinCard(ThemeSkin skin, ThemePreferences prefs)
    {
        var theme = ThemeService.Current;
        var roles = ThemeRoles.From(skin, theme.Roles.Dark, prefs.Seed);
        var selected = prefs.Skin == skin && prefs.AppSkin is null;
        var strip = new Border
        {
            Height = 18,
            Background = skin == ThemeSkin.Win9x
                ? new LinearGradientBrush { StartPoint = new(0, 0.5), EndPoint = new(1, 0.5), GradientStops = { new GradientStop { Color = ThemeService.Color(roles.Win9xCaption().Start) }, new GradientStop { Color = ThemeService.Color(roles.Win9xCaption().End), Offset = 1 } } }
                : ThemeService.NewBrush(roles.Surface),
            BorderBrush = ThemeService.NewBrush(roles.Line, roles.LineOpacity), BorderThickness = new Thickness(0, 0, 0, 1),
        };
        var preview = new Border
        {
            Background = ThemeService.NewBrush(roles.Canvas), CornerRadius = new CornerRadius(skin.PanelRadius()),
            BorderBrush = ThemeService.NewBrush(roles.Line, roles.LineOpacity), BorderThickness = new Thickness(skin == ThemeSkin.Win9x ? 2 : 1),
            Child = new StackPanel
            {
                Children =
                {
                    strip,
                    new StackPanel
                    {
                        Padding = new Thickness(10, 8, 10, 10), Spacing = 4,
                        Children =
                        {
                            new TextBlock { Text = skin.Name(), FontFamily = new FontFamily(skin.DisplayFamily()), FontSize = 16, Foreground = ThemeService.NewBrush(roles.Ink) },
                            new TextBlock { Text = skin.Summary(), FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = ThemeService.NewBrush(roles.Muted), Height = 44 },
                            new Border { Height = 18, Width = 70, HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(Math.Min(9, skin.ControlRadius())), Background = ThemeService.NewBrush(roles.Accent) },
                        },
                    },
                },
            },
        };
        var toggle = new NuToggle { Card = true, Content = preview, IsChecked = selected, Padding = new Thickness(4), Margin = new Thickness(0, 0, 10, 10), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(toggle, $"Skin {skin.Name()}: {skin.Summary()}");
        toggle.Click += (_, _) => theme.Update(theme.Preferences.WithSkin(skin));
        return toggle;
    }
}
