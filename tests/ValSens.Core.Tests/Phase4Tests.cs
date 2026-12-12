using ValSens.Core.Analysis;
using ValSens.Core.Input;
using ValSens.Core.Math;
using ValSens.Core.Testing;

namespace ValSens.Core.Tests;

public class ModulePlanTests
{
    [Fact]
    public void Micro_CoversAnglesWithScaledRadius()
    {
        var plan = MicroPlan.Create(9);
        Assert.Equal(3 + 24, plan.Count);
        foreach (var a in MicroPlan.StandardAngles)
            Assert.Equal(4, plan.Count(p => !p.IsWarmup && p.AngleDeg == a));
        Assert.All(plan, p => Assert.Equal(System.Math.Clamp(0.3 * p.AngleDeg, 0.06, 0.3), p.RadiusDeg, 12));
        Assert.All(plan, p => Assert.Equal(p.AngleDeg, System.Math.Sqrt(p.TargetYaw * p.TargetYaw + p.TargetPitch * p.TargetPitch), 9));
    }

    [Fact]
    public void Micro_DirectionsCoverAllQuadrants()
    {
        var plan = MicroPlan.Create(4).Where(p => !p.IsWarmup).ToList();
        Assert.Contains(plan, p => p.TargetYaw > 0 && p.TargetPitch > 0);
        Assert.Contains(plan, p => p.TargetYaw < 0 && p.TargetPitch > 0);
        Assert.Contains(plan, p => p.TargetYaw < 0 && p.TargetPitch < 0);
        Assert.Contains(plan, p => p.TargetYaw > 0 && p.TargetPitch < 0);
    }

    [Fact]
    public void Precision_Deterministic_AndSmallTargets()
    {
        Assert.Equal(PrecisionPlan.Create(3), PrecisionPlan.Create(3));
        var plan = PrecisionPlan.Create(3);
        Assert.Equal(2 + 20, plan.Count);
        Assert.All(plan, p => Assert.Equal(PrecisionPlan.RadiusDeg, p.RadiusDeg));
    }
}

public class TrackingPathTests
{
    [Fact]
    public void SameSeed_SamePath_DifferentSeed_Different()
    {
        var a = TrackingPath.Generate(5);
        var b = TrackingPath.Generate(5);
        var c = TrackingPath.Generate(6);
        Assert.Equal(a.At(4321.5), b.At(4321.5));
        Assert.NotEqual(a.At(4321.5), c.At(4321.5));
    }

    [Fact]
    public void StaticDuringLeadIn_AndBoundedSpeedAndOffset()
    {
        var o = new TrackingOptions();
        for (var seed = 0; seed < 20; seed++)
        {
            var p = TrackingPath.Generate(seed, o);
            Assert.Equal((0.0, 0.0), p.At(o.LeadInMs - 1));
            for (var t = 0.0; t <= o.DurationMs; t += 5)
            {
                Assert.True(System.Math.Abs(p.YawVelocity(t)) <= o.MaxSpeed + 1, $"seed {seed} t {t}");
                Assert.True(System.Math.Abs(p.At(t).Yaw) <= o.MaxOffsetDeg + 2, $"seed {seed} t {t}");
                Assert.True(System.Math.Abs(p.At(t).Pitch) <= o.VerticalAmplitudeDeg + 1e-9);
            }
        }
    }

    [Theory]
    [InlineData(TrackingLevel.Slow)]
    [InlineData(TrackingLevel.Medium)]
    [InlineData(TrackingLevel.Fast)]
    public void Levels_RespectSpeedBound_AndAreOrdered(TrackingLevel level)
    {
        var o = TrackingOptions.For(level);
        double peak = 0, sum = 0;
        var n = 0;
        for (var seed = 1; seed <= 10; seed++)
        {
            var p = TrackingPath.Generate(seed, o);
            for (var t = o.LeadInMs + 10; t < p.DurationMs - 10; t += 5)
            {
                var v = System.Math.Abs(p.YawVelocity(t));
                Assert.True(v <= o.MaxSpeed + 1, $"seed {seed} t {t} v {v}");
                peak = System.Math.Max(peak, v);
                sum += v;
                n++;
            }
        }
        Assert.True(peak > o.MaxSpeed * 0.8, $"peak {peak}");
        if (level != TrackingLevel.Fast)
            Assert.True(o.MaxSpeed < TrackingOptions.For(level + 1).MaxSpeed && o.MinSegmentMs > TrackingOptions.For(level + 1).MinSegmentMs);
        Assert.InRange(sum / n, o.MinSpeed * 0.4, o.MaxSpeed);
    }

    [Fact]
    public void ActuallyMovesAndReverses()
    {
        var p = TrackingPath.Generate(1);
        var signs = new HashSet<int>();
        for (var t = 700.0; t < 8000; t += 10)
        {
            var v = p.YawVelocity(t);
            if (System.Math.Abs(v) > 5) signs.Add(System.Math.Sign(v));
        }
        Assert.Equal(2, signs.Count);
    }

    [Fact]
    public void FromSamples_1ms_IsExact()
    {
        var p = TrackingPath.Generate(11);
        var q = TrackingPath.FromSamples(p.Samples(1).ToList(), p.LeadInMs);
        for (var t = 0.0; t <= p.DurationMs; t += 7.3)
        {
            Assert.True(System.Math.Abs(p.At(t).Yaw - q.At(t).Yaw) < 1e-9, $"yaw t={t}");
            Assert.True(System.Math.Abs(p.At(t).Pitch - q.At(t).Pitch) < 1e-9, $"pitch t={t}");
        }
    }

    [Fact]
    public void FromSamples_2ms_WithinInterpolationBound()
    {
        // 線性內插誤差上限 = 加速度 × dt² / 8 ≈ (30°/s ÷ 60 ms) × (2 ms)² / 8 = 2.5e-4°（遠小於一個 count）
        var p = TrackingPath.Generate(11);
        var q = TrackingPath.FromSamples(p.Samples(2).ToList(), p.LeadInMs);
        for (var t = 0.0; t <= p.DurationMs; t += 7.3)
            Assert.True(System.Math.Abs(p.At(t).Yaw - q.At(t).Yaw) <= 3e-4, $"yaw t={t}");
    }
}

public class TrackingAnalyzerTests
{
    private const double Sens = 0.35;

    /// <summary>依指定的視角函數產生原始事件（固定回報率，counts 取整並累積誤差）。</summary>
    private static List<RawMouseEvent> Follow(Func<double, (double Yaw, double Pitch)> view, double durationMs, int hz = 1000, long startUs = 1_000_000)
    {
        var k = SensitivityModel.DegPerCount(Sens, Axis.Yaw);
        var list = new List<RawMouseEvent>();
        long cx = 0, cy = 0;
        var step = 1000.0 / hz;
        for (var t = step; t <= durationMs; t += step)
        {
            var (y, p) = view(t);
            var tx = (long)System.Math.Round(y / k);
            var ty = (long)System.Math.Round(-p / k);
            if (tx != cx || ty != cy) list.Add(new RawMouseEvent(startUs + (long)(t * 1000), (int)(tx - cx), (int)(ty - cy)));
            cx = tx;
            cy = ty;
        }
        return list;
    }

    [Fact]
    public void PerfectTracker_ZeroLag_UnitGain_FullyOnTarget()
    {
        var path = TrackingPath.Generate(3);
        var ev = Follow(path.At, path.DurationMs);
        var m = TrackingAnalyzer.Analyze(ev, Sens, 1_000_000, 1_000_000 + (long)(path.DurationMs * 1000), path, 0.9);
        Assert.True(m.RmsError < 0.05, $"rms {m.RmsError}");
        Assert.True(m.LagMs <= 4, $"lag {m.LagMs}");
        Assert.InRange(m.VelocityGain, 0.97, 1.03);
        Assert.Equal(1.0, m.OnTargetFraction, 3);
        Assert.True(System.Math.Abs(m.LeadBias) < 0.03);
    }

    [Fact]
    public void DelayedTracker_LagDetected_AndBehind()
    {
        var path = TrackingPath.Generate(8);
        var ev = Follow(t => path.At(t - 120), path.DurationMs);
        var m = TrackingAnalyzer.Analyze(ev, Sens, 1_000_000, 1_000_000 + (long)(path.DurationMs * 1000), path, 0.9);
        Assert.InRange(m.LagMs, 110, 130);
        Assert.True(m.LeadBias < -0.5, $"lead {m.LeadBias}"); // 落後 → 負
        Assert.True(m.OnTargetFraction < 1);
        Assert.InRange(m.VelocityGain, 0.95, 1.05);
    }

    [Fact]
    public void OverGainTracker_GainAboveOne()
    {
        var path = TrackingPath.Generate(2);
        var ev = Follow(t => { var (y, p) = path.At(t); return (y * 1.2, p); }, path.DurationMs);
        var m = TrackingAnalyzer.Analyze(ev, Sens, 1_000_000, 1_000_000 + (long)(path.DurationMs * 1000), path, 0.9);
        Assert.InRange(m.VelocityGain, 1.15, 1.25);
    }

    [Fact]
    public void ConstantOffset_IsErrorButNotLag()
    {
        var path = TrackingPath.Generate(4);
        var ev = Follow(t => { var (y, p) = path.At(t); return (y, p + 0.5); }, path.DurationMs);
        var m = TrackingAnalyzer.Analyze(ev, Sens, 1_000_000, 1_000_000 + (long)(path.DurationMs * 1000), path, 0.9);
        Assert.Equal(0.5, m.MeanError, 1);
        Assert.Equal(0.5, m.MeanAbsPitchError, 1);
        Assert.True(m.LagMs <= 4);
    }

    [Fact]
    public void ReversalOvershoot_ZeroForPerfect_PositiveForOvershooter()
    {
        var path = TrackingPath.Generate(3);
        var end = 1_000_000 + (long)(path.DurationMs * 1000);
        var perfect = TrackingAnalyzer.Analyze(Follow(path.At, path.DurationMs), Sens, 1_000_000, end, path, 0.9);
        Assert.True(double.IsFinite(perfect.ReversalOvershoot), "perfect tracker should still detect reversals");
        Assert.True(perfect.ReversalOvershoot < 0.05, $"perfect {perfect.ReversalOvershoot}");

        // 延遲 80 ms 的追蹤者在換向時會沿舊方向多走一段
        var late = TrackingAnalyzer.Analyze(Follow(t => path.At(t - 80), path.DurationMs), Sens, 1_000_000, end, path, 0.9);
        Assert.True(late.ReversalOvershoot > 0.3, $"late {late.ReversalOvershoot}");
    }

    [Fact]
    public void TooShort_ReturnsNaN()
    {
        var path = TrackingPath.Generate(4);
        var m = TrackingAnalyzer.Analyze([], Sens, 0, 500_000, path, 0.9);
        Assert.True(double.IsNaN(m.RmsError));
        Assert.Equal(0, TrackingSummary.Create([m]).N);
    }
}

public class RepeatedSummaryTests
{
    private static TrialMetrics M(double targetYaw, double h, double v = 0, double gain = 1) => new()
    {
        TargetYaw = targetYaw, TargetPitch = 0, TargetDistance = System.Math.Abs(targetYaw), TargetRadius = 0.75,
        FinalYaw = targetYaw + h, FinalPitch = v, HorizontalError = h, VerticalError = v, RadialError = System.Math.Sqrt(h * h + v * v),
        PrimaryEndYaw = targetYaw * gain, PrimaryEndPitch = 0, PrimaryGain = gain, PrimaryAlongError = 0, PrimaryLateralError = 0,
        Overshoot = false, Undershoot = false, CorrectionCount = 0, AlongAxisReversals = 0, ReactionTimeMs = 100, PrimaryDurationMs = 150,
        MovementDurationMs = 200, TotalDurationMs = 300, PeakSpeedDegPerSec = 100, PathLength = 10, PathEfficiency = 1,
        HitStatus = HitStatus.Center, Flags = TrialClass.None, AccuracyScore = 100,
    };

    [Fact]
    public void AlongError_SignedByDirection_AndPooledSd()
    {
        // 往右（+30）停在目標右邊 0.2 = 衝過頭；往左（−30）停在目標左邊 0.2（h = −0.2）也是衝過頭
        List<RepeatedMove> moves =
        [
            new(30, 1, 0, M(30, 0.1)), new(30, 1, 1, M(30, 0.3)), new(30, 1, 2, M(30, 0.2)),
            new(30, 0, 0, M(-30, -0.1)), new(30, 0, 1, M(-30, -0.3)), new(30, 0, 2, M(-30, -0.2)),
        ];
        var s = RepeatedSummary.Create(30, moves);
        Assert.Equal(6, s.N);
        Assert.All(s.Sides, x => Assert.Equal(0.2, x.MeanAlongError, 12));
        Assert.Equal(0.1, s.EndpointSd, 12);
        Assert.Equal(0, RepeatedSummary.Create(8, moves).N);
    }

    [Fact]
    public void Drift_DetectedWhenSystematic()
    {
        var moves = Enumerable.Range(0, 8).Select(r => new RepeatedMove(30, 1, r, M(30, 0.1 * r + (r % 2 == 0 ? 0.01 : -0.01)))).ToList();
        var s = RepeatedSummary.Create(30, moves);
        Assert.Equal(0.1, s.Sides[0].DriftPerRep, 2);
        Assert.True(s.DriftSignificant);

        var flat = Enumerable.Range(0, 8).Select(r => new RepeatedMove(30, 1, r, M(30, r % 2 == 0 ? 0.1 : -0.1))).ToList();
        Assert.False(RepeatedSummary.Create(30, flat).DriftSignificant);
    }

    [Fact]
    public void MicroAngles_GroupedByTenth()
    {
        var t = new[] { 0.2, 0.2, 0.5, 0.5, 1.5 }.Select(a => M(a, 0.01)).ToList();
        var s = FlickSummary.Create(t, "修正");
        Assert.Equal([0.2, 0.5, 1.5], s.ByAngle.Select(r => r.AngleDeg));
    }
}

public class ThroughputTests
{
    private static TrialMetrics M(double dist, double along, double totalMs, double reactionMs = 200, double dirYaw = 1, double dirPitch = 0)
    {
        var ty = dist * dirYaw;
        var tp = dist * dirPitch;
        var h = along * dirYaw;
        var v = along * dirPitch;
        return new TrialMetrics
        {
            TargetYaw = ty, TargetPitch = tp, TargetDistance = dist, TargetRadius = 0.75,
            FinalYaw = ty + h, FinalPitch = tp + v, HorizontalError = h, VerticalError = v, RadialError = System.Math.Abs(along),
            PrimaryEndYaw = ty, PrimaryEndPitch = tp, PrimaryGain = 1, PrimaryAlongError = 0, PrimaryLateralError = 0,
            Overshoot = false, Undershoot = false, CorrectionCount = 0, AlongAxisReversals = 0,
            ReactionTimeMs = reactionMs, PrimaryDurationMs = 100, MovementDurationMs = 100, TotalDurationMs = totalMs,
            PeakSpeedDegPerSec = 100, PathLength = dist, PathEfficiency = 1,
            HitStatus = HitStatus.Center, Flags = TrialClass.None, AccuracyScore = 100,
        };
    }

    private static List<TrialMetrics> Group(double dist, double sd, double totalMs) =>
        [M(dist, -sd, totalMs), M(dist, 0, totalMs), M(dist, sd, totalMs), M(dist, 0, totalMs)];

    [Fact]
    public void MatchesHandComputedIsoFormula()
    {
        var t = Group(20, 0.5, 700); // along = [-0.5, 0, 0.5, 0]：SD = sqrt(0.5/3)，平均 0
        var r = ThroughputResult.Compute(t);
        var we = 4.133 * System.Math.Sqrt(0.5 / 3);
        var expected = System.Math.Log2(20 / we + 1) / 0.5; // MT = 700 − 200 ms
        Assert.Single(r.Groups);
        Assert.Equal(we, r.Groups[0].EffectiveWidth, 9);
        Assert.Equal(expected, r.Throughput, 9);
    }

    [Fact]
    public void SlowButAccurate_IsNotRewardedOverFastSlightlyLessAccurate()
    {
        // 慢：散布小一半但時間多一倍；快：散布大一倍但時間只有一半 → 快的吞吐量較高
        var slow = ThroughputResult.Compute(Group(20, 0.25, 1400)).Throughput;
        var fast = ThroughputResult.Compute(Group(20, 0.5, 700)).Throughput;
        Assert.True(fast > slow, $"fast {fast} slow {slow}");
    }

    [Fact]
    public void SameTime_TighterSpread_IsBetter_AndSameSpread_FasterIsBetter()
    {
        Assert.True(ThroughputResult.Compute(Group(20, 0.3, 700)).Throughput > ThroughputResult.Compute(Group(20, 0.6, 700)).Throughput);
        Assert.True(ThroughputResult.Compute(Group(20, 0.3, 600)).Throughput > ThroughputResult.Compute(Group(20, 0.3, 900)).Throughput);
    }

    [Fact]
    public void AlongError_UsesTargetDirection_AndSmallGroupsSkipped()
    {
        var up = M(10, 0.4, 500, dirYaw: 0, dirPitch: 1);
        Assert.Equal(0.4, ThroughputResult.AlongError(up), 12);
        var left = M(10, 0.4, 500, dirYaw: -1);
        Assert.Equal(0.4, ThroughputResult.AlongError(left), 12);
        var r = ThroughputResult.Compute([M(10, 0, 500), M(10, 0.1, 500)]);
        Assert.True(double.IsNaN(r.Throughput));
    }

    [Fact]
    public void Summaries_ExposeThroughput()
    {
        var t = Group(20, 0.5, 700).Concat(Group(5, 0.2, 400)).ToList();
        Assert.Equal(2, FlickSummary.Create(t).Throughput.Groups.Count);
        var moves = Group(20, 0.5, 700).Select((m, i) => new RepeatedMove(20, 1, i, m)).ToList();
        Assert.True(RepeatedSummary.Create(20, moves).Throughput > 0);
    }
}

public class TargetPlacementTests
{
    [Theory]
    [InlineData(0, -6.9, 6.9)]     // 使用者遇到的情況：−6.9° 會埋進地面 → 翻到上方
    [InlineData(-1.2, -4.2, 4.2)]
    [InlineData(0, -2, -2)]        // 地面以上：不變
    [InlineData(0, 5, 5)]
    [InlineData(-3, -0.5, 0.5)]    // 允許的最低起點 + 微調目標：翻轉即可，距離不變
    [InlineData(40, 8, -8)]        // 太高：翻到下方
    public void FlipsBelowGround_KeepsDistance(double start, double rel, double expected)
        => Assert.Equal(expected, TargetPlacement.SafeRelativePitch(start, rel, -3), 9);

    [Fact]
    public void AllowedStarts_AlwaysGiveVisibleTargetWithSameDistance()
    {
        for (var start = -3.0; start <= TargetPlacement.MaxStartPitchDeg; start += 0.25)
            foreach (var rel in new[] { -8.0, -6.9, -3, -0.2, 0, 0.2, 3, 8 })
            {
                Assert.True(TargetPlacement.StartPitchOk(start, -3));
                var r = TargetPlacement.SafeRelativePitch(start, rel, -3);
                Assert.True(start + r >= -3 - 1e-9, $"start {start} rel {rel}");
                Assert.Equal(System.Math.Abs(rel), System.Math.Abs(r), 9);
            }
        Assert.False(TargetPlacement.StartPitchOk(-3.5, -3));
        Assert.False(TargetPlacement.StartPitchOk(13, -3));
    }
}

