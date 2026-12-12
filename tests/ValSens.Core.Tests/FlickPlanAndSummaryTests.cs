using ValSens.Core.Analysis;
using ValSens.Core.Testing;

namespace ValSens.Core.Tests;

public class FlickPlanTests
{
    [Fact]
    public void SameSeed_SameSequence() => Assert.Equal(FlickPlan.Create(42), FlickPlan.Create(42));

    [Fact]
    public void DifferentSeed_DifferentOrder() => Assert.NotEqual(FlickPlan.Create(1), FlickPlan.Create(2));

    [Fact]
    public void CoversAllAnglesWithRepetitions()
    {
        var plan = FlickPlan.Create(7, repetitions: 3, warmup: 3);
        Assert.Equal(30, plan.Count);
        Assert.Equal(3, plan.Count(p => p.IsWarmup));
        Assert.True(plan.Take(3).All(p => p.IsWarmup)); // 暖身在最前面
        foreach (var a in FlickPlan.StandardAngles)
            Assert.Equal(3, plan.Count(p => !p.IsWarmup && p.AngleDeg == a));
        Assert.Equal(Enumerable.Range(0, 30), plan.Select(p => p.Index));
    }

    [Fact]
    public void AngularDistanceEqualsSpecifiedAngle()
    {
        foreach (var p in FlickPlan.Create(3))
            Assert.Equal(p.AngleDeg, System.Math.Sqrt(p.TargetYaw * p.TargetYaw + p.TargetPitch * p.TargetPitch), 1e-9);
    }

    [Fact]
    public void ElevationIsBounded()
    {
        foreach (var p in FlickPlan.Create(11))
            Assert.True(System.Math.Abs(p.TargetPitch) <= System.Math.Min(FlickPlan.MaxElevationDeg, 0.25 * p.AngleDeg) + 1e-12);
    }

    [Fact]
    public void DirectionsAreBalanced()
    {
        var plan = FlickPlan.Create(5, repetitions: 4).Where(p => !p.IsWarmup).ToList();
        Assert.Equal(plan.Count / 2, plan.Count(p => p.TargetYaw > 0));
        foreach (var a in FlickPlan.StandardAngles)
            Assert.Equal(2, plan.Count(p => p.AngleDeg == a && p.TargetYaw < 0));
    }
}

public class FlickSummaryTests
{
    private static TrialMetrics M(double dist, double gain, double h, double v, int corrections = 0, double radius = 0.75)
    {
        var radial = System.Math.Sqrt(h * h + v * v);
        return new TrialMetrics
        {
            TargetYaw = dist, TargetPitch = 0, TargetDistance = dist, TargetRadius = radius,
            FinalYaw = dist + h, FinalPitch = v, HorizontalError = h, VerticalError = v, RadialError = radial,
            PrimaryEndYaw = dist * gain, PrimaryEndPitch = 0, PrimaryGain = gain,
            PrimaryAlongError = dist * (gain - 1), PrimaryLateralError = 0,
            Overshoot = dist * (gain - 1) > radius, Undershoot = dist * (gain - 1) < -radius,
            CorrectionCount = corrections, AlongAxisReversals = corrections,
            ReactionTimeMs = 200, PrimaryDurationMs = 200, MovementDurationMs = 300, TotalDurationMs = 500,
            PeakSpeedDegPerSec = 100, PathLength = dist, PathEfficiency = 1,
            HitStatus = radial <= radius ? HitStatus.Center : HitStatus.Miss, Flags = TrialClass.None,
            AccuracyScore = 100 * System.Math.Exp(-System.Math.Log(2) * System.Math.Pow(radial / radius, 2)),
        };
    }

    [Fact]
    public void Empty_IsSafe()
    {
        var s = FlickSummary.Create([]);
        Assert.Equal(0, s.N);
        Assert.NotEmpty(s.Insights);
    }

    [Fact]
    public void Rates_AndPerAngleRows()
    {
        List<TrialMetrics> t =
        [
            M(10, 1.2, 0.1, 0, 1), M(10, 1.0, 0.2, 0), M(10, 0.8, 1.0, 0, 1),
            M(30, 1.0, 0.1, 0.1), M(30, 1.1, 0.3, 0, 1), M(30, 0.9, -2, 0, 1),
        ];
        var s = FlickSummary.Create(t);
        Assert.Equal(6, s.N);
        Assert.Equal(4 / 6.0, s.HitRate, 1e-12);
        Assert.Equal(2 / 6.0, s.OverRate, 1e-12);       // 10°×1.2 超過 2°、30°×1.1 超過 3°
        Assert.Equal(2 / 6.0, s.UnderRate, 1e-12);
        Assert.Equal(2, s.ByAngle.Count);
        Assert.Equal(10, s.ByAngle[0].AngleDeg);
        Assert.Equal(3, s.ByAngle[0].N);
        Assert.Equal(1.0, s.ByAngle[0].MedianGain, 1e-12);
        Assert.Equal(2 / 6.0, s.FirstTryRate, 1e-12);
    }

    [Fact]
    public void ConsistentRightBias_IsReported()
    {
        var t = Enumerable.Range(0, 20).Select(i => M(5 + i % 5 * 10, 1.0, 0.4 + 0.02 * (i % 3), 0)).ToList();
        var s = FlickSummary.Create(t);
        Assert.Contains(s.Insights, x => x.Contains("偏右", StringComparison.Ordinal));
    }

    [Fact]
    public void Insights_NeverClaimSensitivityVerdictFromBaselineAlone()
    {
        var t = Enumerable.Range(0, 30).Select(i => M(5 + i % 6 * 15, 1.25 + 0.01 * (i % 3), 0, 0, 1)).ToList();
        var s = FlickSummary.Create(t);
        Assert.Contains(s.Insights, x => x.Contains("偏長", StringComparison.Ordinal));
        Assert.Contains(s.Insights, x => x.Contains("比較不同靈敏度", StringComparison.Ordinal));
        Assert.DoesNotContain(s.Insights, x => x.Contains("降低靈敏度", StringComparison.Ordinal) || x.Contains("提高靈敏度", StringComparison.Ordinal));
    }
}
