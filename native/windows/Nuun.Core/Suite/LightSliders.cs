using Nu9ve.Format;

namespace Nuun.Core.Suite;

/// <summary>
/// The two sliders of a light as the suite's controls take them (nu9ve-controls-v1 §3; `LightSliders` on Mac). What moves is
/// what the agent takes (nu9ve-lights-v1 §3): percent and mirek.
/// </summary>
public static class LightSliders
{
    /// <summary>What a light that does not say its brightness, or its white, shows.</summary>
    public const double UnknownBrightness = 100, UnknownMirek = 300;

    /// <param name="label">With the light's name in it: what Narrator says.</param>
    /// <param name="reported">
    /// What the light has now. A light has no value of its own to go back to, so that is what a reset gives: with nothing
    /// moved it does nothing, and it never sends a level nobody chose.
    /// </param>
    public static ParamSpec Brightness(string label, double? reported) => Spec("light.brightness", label, 1, 100, reported ?? UnknownBrightness, "%");

    /// <summary>
    /// Cold on the left, as always. Not in kelvin, which would turn it around: an even step of mirek is already an even step
    /// for the eye.
    /// </summary>
    public static ParamSpec Temperature(string label, double? reported) => Spec("light.temperature", label, 153, 500, reported ?? UnknownMirek, "mirek");

    /// <summary>The figure of a white, in kelvin.</summary>
    public static int Kelvin(double mirek) => 1_000_000 / Math.Max(1, (int)Math.Round(mirek));

    static ParamSpec Spec(string id, string label, double min, double max, double start, string unit) =>
        new(id, label, min, max, 1, double.IsNaN(start) ? max : Math.Clamp(start, min, max), Unit: unit, LargeSteps: 10);
}
