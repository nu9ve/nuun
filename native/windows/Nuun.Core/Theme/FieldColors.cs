using Nu9ve.Theme;

namespace Nuun.Core.Theme;

/// <summary>
/// What a text field or a list needs beyond the common roles, from the roles themselves (nu9ve-theme-v1 §2): an edge that
/// is seen on every surface, since the edge is what says «you can write here», and a selection its text reads on. Nothing
/// here is nüün's: it belongs in the suite's core, beside `ThemeRoles`.
/// </summary>
/// <param name="Edge">The field's outline. Outside Cristal, at least 3:1 on canvas, surface and raised (WCAG 1.4.11).</param>
/// <param name="EdgeOpacity">1, but in Cristal, whose line is translucent as on the Mac.</param>
/// <param name="Selection">Behind the selected text, which WinUI writes in white: at least 4.5:1 with it.</param>
public sealed record FieldColors(ThemeColor Edge, double EdgeOpacity, ThemeColor Selection)
{
    /// <summary>The minimum for graphics, 3:1, with room for rounding to 8 bits.</summary>
    const double Graphic = 3.1;
    const double Text = 4.6;

    public static FieldColors Of(ThemeRoles roles)
    {
        var selection = roles.Accent.Readable([ThemeColor.White], Text);
        return roles.Skin == ThemeSkin.Glass
            ? new(roles.Line, roles.LineOpacity, selection)
            : new(roles.Line.Readable([roles.Canvas, roles.Surface, roles.Raised], Graphic), 1, selection);
    }
}
