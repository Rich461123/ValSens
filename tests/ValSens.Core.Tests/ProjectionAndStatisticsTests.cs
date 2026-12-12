using ValSens.Core.Math;
using P = ValSens.Core.Math.Projection;

namespace ValSens.Core.Tests;

public class ProjectionTests
{
    private const double W = 1920, H = 103;

    [Fact] public void Vfov_103At16x9() => Assert.Equal(70.5328, P.ValorantVfov, 1e-3);
    [Fact] public void Fov_RoundTrip() => Assert.Equal(103, P.HorizontalFov(P.VerticalFov(103, 16.0 / 9), 16.0 / 9), 1e-9);
    [Fact] public void Fov_SquareAspect() => Assert.Equal(90, P.VerticalFov(90, 1), 1e-9);

    [Fact]
    public void Center_IsOrigin()
    {
        var o = P.AngleToScreenOffset(0, 0, W, H)!.Value;
        Assert.Equal(0, o.X, 1e-9);
        Assert.Equal(0, o.Y, 1e-9);
    }

    [Fact] public void HalfFov_IsRightEdge() => Assert.Equal(W / 2, P.AngleToScreenOffset(51.5, 0, W, H)!.Value.X, 1e-6);
    [Fact] public void PitchUp_ScreenYNegative() => Assert.True(P.AngleToScreenOffset(0, 10, W, H)!.Value.Y < 0);
    [Fact] public void BeyondNinety_NotVisible() => Assert.Null(P.AngleToScreenOffset(95, 0, W, H));

    [Theory]
    [InlineData(3, 0)]
    [InlineData(-20, 5)]
    [InlineData(40, -15)]
    [InlineData(0.2, 0.1)]
    public void Projection_RoundTrip(double yaw, double pitch)
    {
        var o = P.AngleToScreenOffset(yaw, pitch, W, H)!.Value;
        var a = P.ScreenOffsetToAngle(o.X, o.Y, W, H);
        Assert.Equal(yaw, a.Yaw, 1e-9);
        Assert.Equal(pitch, a.Pitch, 1e-9);
    }

    [Fact] public void GreatCircle_YawOnly() => Assert.Equal(30, P.AngularDistance(0, 0, 30, 0), 1e-9);
    [Fact] public void GreatCircle_PitchOnly() => Assert.Equal(4, P.AngularDistance(10, 0, 10, 4), 1e-9);
    [Fact] public void GreatCircle_SmallAngleApprox() => Assert.Equal(0.5, P.AngularDistance(0, 0, 0.3, 0.4), 1e-4);
    [Fact] public void AngularSize_90() => Assert.Equal(90, P.AngularSize(2, 1), 1e-9);
}

public class StatisticsTests
{
    [Fact] public void Median_Odd() => Assert.Equal(2, Statistics.Median([3.0, 1, 2]));
    [Fact] public void Percentile_Interpolates() => Assert.Equal(2.5, Statistics.Percentile([0.0, 10], 0.25), 1e-12);
    [Fact] public void StdDev_Sample() => Assert.Equal(System.Math.Sqrt(2.5), Statistics.StdDev([1.0, 2, 3, 4, 5]), 1e-12);

    [Fact]
    public void TrimmedMean_IgnoresOutlier()
    {
        double[] v = [1, 1, 1, 1, 1, 1, 1, 1, 1, 100];
        Assert.Equal(1, Statistics.TrimmedMean(v, 0.1), 1e-12);
    }

    [Fact]
    public void Summarize_SeparatesBiasFromSpread()
    {
        var s = Statistics.Summarize([1.0, 3, 1, 3]);
        Assert.Equal(2, s.Mean, 1e-12);       // 系統性偏差
        Assert.Equal(2, s.MeanAbs, 1e-12);
        Assert.Equal(System.Math.Sqrt(4.0 / 3), s.StdDev, 1e-12); // 隨機誤差
        Assert.Equal(3, s.MaxAbs);
        Assert.Equal(System.Math.Sqrt(5), s.Rmse, 1e-12); // RMSE² = 4 + 1（母體變異）
    }

    [Fact]
    public void Summarize_Empty() => Assert.Equal(0, Statistics.Summarize([]).Count);

    [Fact]
    public void BootstrapCi_ContainsTrueMean_AndIsDeterministic()
    {
        var rng = new Random(1);
        var sample = Enumerable.Range(0, 200).Select(_ => 5 + Gaussian(rng)).ToArray();
        var ci1 = Statistics.BootstrapCi(sample, Statistics.Mean);
        var ci2 = Statistics.BootstrapCi(sample, Statistics.Mean);
        Assert.True(ci1.Contains(5));
        Assert.Equal(ci1, ci2);
        Assert.True(ci1.Width < 0.4);
    }

    [Fact]
    public void BootstrapDifference_SameDistribution_IncludesZero()
    {
        var rng = new Random(2);
        var a = Enumerable.Range(0, 100).Select(_ => Gaussian(rng)).ToArray();
        var b = Enumerable.Range(0, 100).Select(_ => Gaussian(rng)).ToArray();
        Assert.True(Statistics.BootstrapDifferenceCi(a, b, Statistics.Mean).Contains(0));
    }

    [Fact]
    public void BootstrapDifference_ShiftedDistribution_ExcludesZero()
    {
        var rng = new Random(3);
        var a = Enumerable.Range(0, 100).Select(_ => Gaussian(rng)).ToArray();
        var b = Enumerable.Range(0, 100).Select(_ => 1 + Gaussian(rng)).ToArray();
        var ci = Statistics.BootstrapDifferenceCi(a, b, Statistics.Mean);
        Assert.False(ci.Contains(0));
        Assert.True(ci.Low > 0.5);
    }

    [Fact]
    public void LinearRegression_ExactLine()
    {
        double[] x = [0, 1, 2, 3, 4];
        var fit = Statistics.LinearRegression(x, x.Select(v => 2 + 3 * v).ToArray());
        Assert.Equal(2, fit.Intercept, 1e-12);
        Assert.Equal(3, fit.Slope, 1e-12);
        Assert.Equal(0, fit.SlopeSe, 1e-12);
    }

    internal static double Gaussian(Random r)
        => System.Math.Sqrt(-2 * System.Math.Log(1 - r.NextDouble())) * System.Math.Cos(2 * System.Math.PI * r.NextDouble());
}
