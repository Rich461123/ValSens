using ValSens.Core.Domain;
using ValSens.Core.Math;
using S = ValSens.Core.Math.SensitivityModel;

namespace ValSens.Core.Tests;

public class SensitivityModelTests
{
    private const double Eps = 1e-9;

    // ---- eDPI ----
    [Fact] public void Edpi_800x035_Is280() => Assert.Equal(280, S.Edpi(800, 0.35), Eps);

    [Fact]
    public void Edpi_EquivalentAcrossDpi()
    {
        Assert.Equal(280, S.Edpi(400, 0.7), Eps);
        Assert.Equal(280, S.Edpi(1600, 0.175), Eps);
    }

    [Theory]
    [InlineData(0, 0.4)]
    [InlineData(800, -1)]
    [InlineData(double.NaN, 0.4)]
    [InlineData(800, double.PositiveInfinity)]
    public void Edpi_RejectsInvalid(double dpi, double sens)
        => Assert.Throws<ArgumentOutOfRangeException>(() => S.Edpi(dpi, sens));

    // ---- cm/360 ----
    [Fact] public void CmPer360_800x04_MatchesPublishedValue() => Assert.Equal(914.4 / 22.4, S.CmPer360(800, 0.4), Eps);
    [Fact] public void CmPer360_800x035() => Assert.Equal(46.653, S.CmPer360(800, 0.35), 1e-3);
    [Fact] public void CmPer360_SameEdpiSameDistance() => Assert.Equal(S.CmPer360(400, 0.7), S.CmPer360(1600, 0.175), Eps);
    [Fact] public void SensForCmPer360_IsInverse() => Assert.Equal(0.327, S.SensForCmPer360(800, S.CmPer360(800, 0.327)), 1e-12);
    [Fact] public void InchPer360_IsCmDividedBy254() => Assert.Equal(S.CmPer360(800, 0.4) / 2.54, S.InchPer360(800, 0.4), 1e-12);

    // ---- 角度 ----
    [Fact] public void OneCountAtSens1_Is007() => Assert.Equal(0.07, S.CountsToDegrees(1, 1), 1e-12);
    [Fact] public void HundredCountsAt035_Is245() => Assert.Equal(2.45, S.CountsToDegrees(100, 0.35), 1e-12);
    [Fact] public void NegativeCounts_NegativeAngle() => Assert.Equal(-0.35, S.CountsToDegrees(-10, 0.5), 1e-12);
    [Fact] public void DegreesToCounts_IsInverse() => Assert.Equal(1234, S.DegreesToCounts(S.CountsToDegrees(1234, 0.41), 0.41), Eps);
    [Fact] public void Cm360_EqualsDegreesToCm360() => Assert.Equal(S.CmPer360(800, 0.35), S.DegreesToCm(360, 800, 0.35), Eps);
    [Fact] public void CmToDegrees_OfCm360_Is360() => Assert.Equal(360, S.CmToDegrees(S.CmPer360(1600, 0.2), 1600, 0.2), Eps);
    [Fact] public void PitchCoefficient_EqualsYawForNow() => Assert.Equal(S.DegPerCount(0.5, Axis.Yaw), S.DegPerCount(0.5, Axis.Pitch), 1e-15);

    // ---- 距離 ----
    [Fact] public void Counts800At800Dpi_Is254cm() => Assert.Equal(2.54, S.CountsToCm(800, 800), 1e-12);
    [Fact] public void CmToCounts_IsInverse() => Assert.Equal(555, S.CmToCounts(S.CountsToCm(555, 1600), 1600), Eps);

    // ---- 模式 B ----
    [Fact] public void SensForEdpi_1600_280() => Assert.Equal(0.175, S.SensForEdpi(1600, 280), 1e-12);

    [Fact]
    public void SpeedRatio_CrossDpi()
    {
        Assert.Equal(1, S.SpeedRatio(new(800, 0.35), new(1600, 0.175)), 1e-12);
        Assert.Equal(1.2, S.SpeedRatio(new(800, 0.3), new(800, 0.36)), 1e-12);
    }

    [Fact]
    public void SameEdpi_HigherDpi_FinerAngularStep()
    {
        var lo = S.DegPerCount(S.SensForEdpi(400, 280));
        var hi = S.DegPerCount(S.SensForEdpi(1600, 280));
        Assert.Equal(0.049, lo, 1e-12);
        Assert.Equal(0.01225, hi, 1e-12);
        Assert.Equal(4, lo / hi, Eps);
    }

    // ---- 量化 ----
    [Fact]
    public void Quantize_02DegAt400x07()
    {
        var q = S.Quantize(0.2, 0.7);
        Assert.Equal(0.049, q.StepDeg, 1e-12);
        Assert.Equal(4, q.Counts);
        Assert.Equal(0.196, q.ReachableDeg, 1e-12);
        Assert.Equal(-0.004, q.QuantizationErrorDeg, 1e-12);
    }

    [Theory]
    [InlineData(0.13)]
    [InlineData(0.5)]
    [InlineData(1.07)]
    [InlineData(2.333)]
    [InlineData(45.01)]
    public void Quantize_ErrorWithinHalfStep(double deg)
    {
        var q = S.Quantize(deg, 0.35);
        Assert.True(System.Math.Abs(q.QuantizationErrorDeg) <= q.StepDeg / 2 + 1e-12);
    }

    [Theory]
    [InlineData(0.3254, 0.325)]
    [InlineData(0.3256, 0.326)]
    [InlineData(1.0, 1.0)]
    public void RoundToGameStep(double input, double expected) => Assert.Equal(expected, S.RoundToGameStep(input), 1e-12);

    // ---- Baseline ----
    [Fact]
    public void Baseline_DerivedValues()
    {
        var b = new BaselineSettings(800, 0.35, 1, 1000);
        Assert.Equal(280, b.Edpi, Eps);
        Assert.Equal(S.CmPer360(800, 0.35), b.CmPer360, 1e-12);
        Assert.Equal(0.0245, b.DegPerCountYaw, 1e-12);
        Assert.Equal(b.CmPer360 / 360, b.CmPerDegree, 1e-12);
        Assert.Equal(800 / 2.54, b.CountsPerCm, Eps);
    }

    [Fact]
    public void Baseline_CoreValuesHaveNoSetters()
    {
        foreach (var name in new[] { nameof(BaselineSettings.Dpi), nameof(BaselineSettings.Sens), nameof(BaselineSettings.ScopedMultiplier), nameof(BaselineSettings.PollingRateHz) })
            Assert.Null(typeof(BaselineSettings).GetProperty(name)!.SetMethod);
    }

    [Fact]
    public void Baseline_Warnings()
    {
        Assert.NotEmpty(new BaselineSettings(800, 12, 1, 1000).Warnings());
        Assert.NotEmpty(new BaselineSettings(800, 0.4, 1, 999).Warnings());
        Assert.Empty(new BaselineSettings(800, 0.4, 1, 1000).Warnings());
    }

    [Fact]
    public void Baseline_RejectsInvalid()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BaselineSettings(0, 0.4, 1, 1000));
        Assert.Throws<ArgumentOutOfRangeException>(() => new BaselineSettings(800, 0.4, 1, 0));
    }

    [Fact]
    public void Baseline_CompareTable()
    {
        var t = new BaselineSettings(800, 0.35, 1, 1000).CompareTable([0.3, 0.35, 0.42]);
        Assert.Equal(1, t[1].RatioToBaseline, 1e-12);
        Assert.Equal(1.2, t[2].RatioToBaseline, 1e-12);
        Assert.Equal(t[0].CmPer360 / 2, t[0].CmPer180, 1e-12);
    }
}
