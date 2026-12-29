using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Nu9ve.Theme;
using Nu9ve.WinUI;
using Nuun.Core.Theme;

namespace Nuun.Ui;

/// <summary>
/// The colors of TextBox and ComboBox that the common roles do not give (<see cref="FieldColors"/>): the outline, the
/// focus and the selection. It knows nothing of nüün and is written to move to `Nu9ve.WinUI`. WinUI's own keys point at
/// two brushes painted in place, so a change of color reaches the fields on screen; in high contrast they are the
/// system's colors.
/// </summary>
static class FieldSkin
{
    static readonly SolidColorBrush edge = new();
    static readonly SolidColorBrush selection = new();

    static readonly string[] EdgeKeys =
    [
        "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "ComboBoxBorderBrush", "ComboBoxBorderBrushPointerOver",
        "ComboBoxBorderBrushPressed",
    ];

    /// <summary>Puts the keys in <paramref name="resources"/> and follows the theme from here on. Once.</summary>
    public static void Install(ResourceDictionary resources)
    {
        foreach (var key in EdgeKeys) resources[key] = edge;
        resources["TextControlSelectionHighlightColor"] = selection;
        // The ring a ComboBox draws around itself with the keyboard on it; Fluent's is black or white, whatever the skin.
        resources["ComboBoxBackgroundBorderBrushFocused"] = ThemeService.Current.Brush("accentText");
        Paint(resources);
        ThemeService.Current.Changed += _ => Paint(resources);
    }

    static void Paint(ResourceDictionary resources)
    {
        var theme = ThemeService.Current;
        // The focus of a field: Cristal keeps Fluent's line below; the period skins frame it whole.
        resources["TextControlBorderThemeThicknessFocused"] = theme.Roles.Skin == ThemeSkin.Glass && !theme.HighContrast
            ? new Thickness(1, 1, 1, 2) : new Thickness(2);
        if (theme.HighContrast)
        {
            edge.Color = theme.Brush("ink").Color;
            selection.Color = theme.Brush("accent").Color;
            return;
        }
        var colors = FieldColors.Of(theme.Roles);
        edge.Color = ThemeService.Color(colors.Edge, colors.EdgeOpacity);
        selection.Color = ThemeService.Color(colors.Selection);
    }
}
