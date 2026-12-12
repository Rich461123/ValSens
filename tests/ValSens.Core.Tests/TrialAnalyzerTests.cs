using ValSens.Core.Analysis;
using ValSens.Core.Input;
using ValSens.Core.Math;

namespace ValSens.Core.Tests;

public class TrialAnalyzerTests
{
    private const long StartUs = 1_000_000;

    private static TrialMetrics Run(SyntheticMovement m, double targetYaw, double targetPitch, double radius, double sens)
        => TrialAnalyzer.Analyze(new TrialInput(targetYaw, targetPitch, radius, sens,
            StartUs, StartUs + (long)((m.EndMs + 50) * 1000), m.Events(StartUs)));

    [Fact]
    public void PerfectFlick_IsAccurate()
    {
        var m = new SyntheticMovement(0.35).Move(30, 0, 250);
        var r = Run(m, 30, 0, 1.0, 0.35);
        Assert.True(r.Flags.HasFlag(TrialClass.Accurate));
        Assert.False(r.Overshoot);
        Assert.False(r.Undershoot);
        Assert.Equal(0, r.CorrectionCount);
        Assert.Equal(HitStatus.Center, r.HitStatus);
        Assert.Equal(1.0, r.PrimaryGain, 0.02);
        Assert.InRange(r.ReactionTimeMs, 170, 230);
        Assert.True(r.AccuracyScore > 95);
        Assert.True(r.PathEfficiency > 0.98);
    }

    [Fact]
    public void Overflick_ThenCorrection()
    {
        var m = new SyntheticMovement(0.35).Move(39, 0, 250).Pause(60).Move(-9, 0, 150);
        var r = Run(m, 30, 0, 1.0, 0.35);
        Assert.True(r.Overshoot);
        Assert.True(r.Flags.HasFlag(TrialClass.Overflick));
        Assert.True(r.Flags.HasFlag(TrialClass.MicroCorrection));
        Assert.False(r.Flags.HasFlag(TrialClass.Accurate));
        Assert.Equal(1, r.CorrectionCount);
        Assert.Equal(1.3, r.PrimaryGain, 0.03);
        Assert.Equal(8, r.OvershootAmount, 0.3);  // 超過目標邊緣 9 − 1 = 8°
        Assert.True(r.Hit);                        // 修正後命中
    }

    [Fact]
    public void Underflick_ThenCorrection()
    {
        var m = new SyntheticMovement(0.35).Move(24, 0, 250).Pause(60).Move(6, 0, 150);
        var r = Run(m, 30, 0, 1.0, 0.35);
        Assert.True(r.Undershoot);
        Assert.True(r.Flags.HasFlag(TrialClass.Underflick));
        Assert.Equal(1, r.CorrectionCount);
        Assert.Equal(0.8, r.PrimaryGain, 0.03);
        Assert.Equal(5, r.UndershootAmount, 0.3);
    }

    [Fact]
    public void OverlappingCorrection_WithoutFullStop_IsDetected()
    {
        // 修正在主移動尚未完全停止時就開始（真實操作常見）
        var m = new SyntheticMovement(0.35).Move(36, 0, 250).Move(-6, 0, 200);
        var r = Run(m, 30, 0, 1.0, 0.35);
        Assert.True(r.Overshoot);
        Assert.True(r.CorrectionCount >= 1);
    }

    [Fact]
    public void TwoCorrections_Counted()
    {
        var m = new SyntheticMovement(0.35).Move(36, 0, 250).Pause(60).Move(-8, 0, 150).Pause(60).Move(2, 0, 120);
        var r = Run(m, 30, 0, 1.0, 0.35);
        Assert.Equal(2, r.CorrectionCount);
        Assert.True(r.AlongAxisReversals >= 2);
    }

    [Fact]
    public void LowPollingRate_125Hz_StillClassifiesCorrectly()
    {
        var m = new SyntheticMovement(0.35, pollingHz: 125).Move(39, 0, 250).Pause(80).Move(-9, 0, 160);
        var r = Run(m, 30, 0, 1.0, 0.35);
        Assert.True(r.Overshoot);
        Assert.Equal(1, r.CorrectionCount);
    }

    [Fact]
    public void HorizontalAndVerticalErrors_AreSeparate()
    {
        var m = new SyntheticMovement(0.35).Move(32, -1.5, 250);
        var r = Run(m, 30, 0, 1.0, 0.35);
        Assert.Equal(2, r.HorizontalError, 0.05);
        Assert.Equal(-1.5, r.VerticalError, 0.05);
        Assert.Equal(2.5, r.RadialError, 0.05);
        Assert.True(r.Flags.HasFlag(TrialClass.RightDeviation));
        Assert.True(r.Flags.HasFlag(TrialClass.VerticalDeviation));
        Assert.False(r.Flags.HasFlag(TrialClass.LeftDeviation));
        Assert.Equal(HitStatus.Miss, r.HitStatus);
    }

    [Fact]
    public void LeftDeviation_NegativeHorizontalError()
    {
        var r = Run(new SyntheticMovement(0.35).Move(-10.8, 0, 200), -10, 0, 1.0, 0.35);
        Assert.Equal(-0.8, r.HorizontalError, 0.05);
        Assert.True(r.Flags.HasFlag(TrialClass.LeftDeviation));
    }

    [Fact]
    public void VerticalTarget_UpIsPositivePitch()
    {
        var m = new SyntheticMovement(0.5).Move(0, 12, 220);
        var events = m.Events(StartUs);
        Assert.True(events.Sum(e => e.Dy) < 0); // 往上看 = 滑鼠往前推 = Dy 負
        var r = Run(m, 0, 12, 1.0, 0.5);
        Assert.Equal(1.0, r.PrimaryGain, 0.02);
        Assert.Equal(0, r.VerticalError, 0.05);
    }

    [Fact]
    public void DiagonalTarget_GainProjectedOnTargetDirection()
    {
        var m = new SyntheticMovement(0.35).Move(12 * 1.2, 9 * 1.2, 250);
        var r = Run(m, 12, 9, 0.8, 0.35);
        Assert.Equal(15, r.TargetDistance, 1e-9);
        Assert.Equal(1.2, r.PrimaryGain, 0.02);
        Assert.Equal(0, r.PrimaryLateralError, 0.05);
    }

    [Fact]
    public void MicroAdjustment_HalfDegree()
    {
        // 0.5° @ sens 0.35 ≈ 20 counts
        var m = new SyntheticMovement(0.35).Move(0.5, 0, 120);
        var r = Run(m, 0.5, 0, 0.15, 0.35);
        Assert.False(r.Flags.HasFlag(TrialClass.NoMovement));
        Assert.Equal(1.0, r.PrimaryGain, 0.06);
        Assert.True(r.Hit);
    }

    [Fact]
    public void MicroAdjustment_HalfDegree_NoFalseCorrections()
    {
        var m = new SyntheticMovement(0.35).Move(0.5, 0, 120);
        var r = Run(m, 0.5, 0, 0.15, 0.35);
        Assert.Equal(0, r.CorrectionCount);
        Assert.True(r.Flags.HasFlag(TrialClass.Accurate));
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(500)]
    [InlineData(125)]
    public void MicroAdjustment_PointTwoDegree_AcrossPollingRates(int hz)
    {
        // 0.2° @ sens 0.35 ≈ 8 counts
        var m = new SyntheticMovement(0.35, pollingHz: hz).Move(0.2, 0, 100);
        var r = Run(m, 0.2, 0, 0.1, 0.35);
        Assert.False(r.Flags.HasFlag(TrialClass.NoMovement));
        Assert.Equal(0, r.CorrectionCount);
        Assert.InRange(r.PrimaryGain, 0.85, 1.15); // 量化誤差 ≤ 1 count ≈ 12%
    }

    [Fact]
    public void MicroAdjustment_OvershootAndCorrection()
    {
        // 1° 目標，甩到 1.5° 停住再修回
        var m = new SyntheticMovement(0.35).Move(1.5, 0, 140).Pause(80).Move(-0.5, 0, 100);
        var r = Run(m, 1.0, 0, 0.15, 0.35);
        Assert.True(r.Overshoot);
        Assert.Equal(1, r.CorrectionCount);
        Assert.Equal(1.5, r.PrimaryGain, 0.06);
        Assert.True(r.Hit);
    }

    [Fact]
    public void SameEdpi_LowDpi_CoarserButStillMeasurable()
    {
        // 400 DPI × 0.7（每 count 0.049°）：0.2° 只有 4 counts
        var m = new SyntheticMovement(0.7).Move(0.2, 0, 100);
        var r = Run(m, 0.2, 0, 0.1, 0.7);
        Assert.False(r.Flags.HasFlag(TrialClass.NoMovement));
        Assert.Equal(0.196, r.FinalYaw, 1e-9); // 4 × 0.049：受量化限制無法精確到 0.2°
    }

    [Fact]
    public void NoMovement_IsFlagged()
    {
        var r = TrialAnalyzer.Analyze(new TrialInput(10, 0, 1, 0.35, StartUs, StartUs + 500_000, []));
        Assert.True(r.Flags.HasFlag(TrialClass.NoMovement));
        Assert.False(r.Overshoot);
        Assert.Equal(HitStatus.Miss, r.HitStatus);
        Assert.Equal(10, r.RadialError, 1e-12);
    }

    [Fact]
    public void EventsOutsideTrialWindow_Ignored()
    {
        var m = new SyntheticMovement(0.35).Move(10, 0, 200);
        var events = m.Events(StartUs).ToList();
        events.Insert(0, new RawMouseEvent(StartUs - 5000, 999, 0));           // trial 開始前
        events.Add(new RawMouseEvent(StartUs + 10_000_000, 999, 0));            // trial 結束後
        var r = TrialAnalyzer.Analyze(new TrialInput(10, 0, 1, 0.35, StartUs, StartUs + 600_000, events));
        Assert.Equal(0, r.HorizontalError, 0.05);
    }

    [Fact]
    public void HitStatus_Bands()
    {
        Assert.Equal(HitStatus.Near, Run(new SyntheticMovement(0.35).Move(10.4, 0, 200), 10, 0, 1, 0.35).HitStatus);
        Assert.Equal(HitStatus.Effective, Run(new SyntheticMovement(0.35).Move(10.8, 0, 200), 10, 0, 1, 0.35).HitStatus);
        Assert.Equal(HitStatus.Outer, Run(new SyntheticMovement(0.35).Move(11.3, 0, 200), 10, 0, 1, 0.35).HitStatus);
    }

    [Fact]
    public void AccuracyScore_FiftyAtTargetEdge()
    {
        var r = Run(new SyntheticMovement(0.35).Move(11, 0, 200), 10, 0, 1, 0.35);
        Assert.Equal(1, r.RadialError, 0.03);
        Assert.Equal(50, r.AccuracyScore, 2.5);
    }
}

public class GainModelTests
{
    private static TrialMetrics Metric(double distance, double gain) => new()
    {
        TargetYaw = distance, TargetPitch = 0, TargetDistance = distance, TargetRadius = 1,
        FinalYaw = distance, FinalPitch = 0, HorizontalError = 0, VerticalError = 0, RadialError = 0,
        PrimaryEndYaw = distance * gain, PrimaryEndPitch = 0, PrimaryGain = gain,
        PrimaryAlongError = distance * (gain - 1), PrimaryLateralError = 0,
        Overshoot = gain > 1, Undershoot = gain < 1, CorrectionCount = 0, AlongAxisReversals = 0,
        ReactionTimeMs = 0, PrimaryDurationMs = 0, MovementDurationMs = 0, TotalDurationMs = 0,
        PeakSpeedDegPerSec = 1, PathLength = distance, PathEfficiency = 1,
        HitStatus = HitStatus.Center, Flags = TrialClass.None, AccuracyScore = 100,
    };

    private static readonly double[] Distances = [3, 5, 10, 15, 20, 30, 45, 60, 90];

    [Fact]
    public void ConsistentOvershoot_IsSignificantBias()
    {
        var rng = new Random(7);
        var trials = Enumerable.Range(0, 90)
            .Select(i => Metric(Distances[i % 9], 1.1 + 0.03 * StatisticsTests.Gaussian(rng))).ToList();
        var g = GainModel.Fit(trials);
        Assert.True(g.BiasSignificant);
        Assert.Equal(0.1, g.BiasAtReference, 0.02);
        Assert.False(g.RangeEffectSignificant);
        Assert.Equal(1 / 1.1, g.GainMatchedSensFactor, 0.02);
    }

    [Fact]
    public void RangeEffect_IsNotMistakenForSensitivityBias()
    {
        // 近距離甩過頭、遠距離甩不到，但整體無偏差 → 不應建議改 sens
        var rng = new Random(8);
        var dRef = System.Math.Exp(Distances.Average(System.Math.Log));
        var trials = Enumerable.Range(0, 90).Select(i =>
        {
            var d = Distances[i % 9];
            return Metric(d, 1 - 0.08 * System.Math.Log(d / dRef) + 0.03 * StatisticsTests.Gaussian(rng));
        }).ToList();

        var overRate = trials.Count(t => t.Overshoot) / (double)trials.Count;
        Assert.InRange(overRate, 0.3, 0.7); // 光看 overflick 比例看不出問題
        var g = GainModel.Fit(trials);
        Assert.True(g.RangeEffectSignificant);
        Assert.Equal(-0.08, g.RangeEffectSlope, 0.02);
        Assert.False(g.BiasSignificant);
        Assert.Equal(1, g.GainMatchedSensFactor);
    }

    [Fact]
    public void TooFewTrials_Insufficient()
    {
        var g = GainModel.Fit([Metric(10, 1.2), Metric(20, 1.2)]);
        Assert.False(g.Sufficient);
        Assert.Equal(1, g.GainMatchedSensFactor);
    }
}
