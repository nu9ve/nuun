using Nu9ve.Format;
using Nuun.Core.Suite;
using Xunit;

namespace Nuun.Core.Tests;

/// <summary>The sliders of a light (pair of the Mac's AdjustmentsTests).</summary>
public class LightSlidersTests
{
    [Fact]
    public void AResetGoesBackToWhatTheLightHad()
    {
        var gesture = new ParamGesture(LightSliders.Brightness("Brillo de Estudio", 42));
        var sent = 0;
        gesture.Editing += open => sent += open ? 0 : 1;
        // Nothing moved: nothing to send.
        gesture.Reset();
        Assert.Equal((42, 0), (gesture.Value, sent));
        gesture.Step(ParamStep.Large, 1);
        gesture.Finish();
        Assert.Equal((52, 1), (gesture.Value, sent));
        gesture.Reset();
        Assert.Equal((42, 2), (gesture.Value, sent));
    }

    [Theory]
    [InlineData(null, 100, 300)]
    [InlineData(0.0, 1, 153)]
    [InlineData(900.0, 100, 500)]
    [InlineData(double.NaN, 100, 500)]
    public void WhatALightSaysStaysInsideTheRange(double? reported, double brightness, double mirek)
    {
        var (level, white) = (LightSliders.Brightness("a", reported), LightSliders.Temperature("b", reported));
        Assert.True(level.IsValid && white.IsValid);
        Assert.Equal((brightness, mirek), (level.DefaultValue, white.DefaultValue));
    }

    [Theory]
    [InlineData(153, 6535)]
    [InlineData(500, 2000)]
    [InlineData(250.4, 4000)]
    [InlineData(0, 1_000_000)]
    public void AWhiteReadsInKelvin(double mirek, int kelvin) => Assert.Equal(kelvin, LightSliders.Kelvin(mirek));
}
