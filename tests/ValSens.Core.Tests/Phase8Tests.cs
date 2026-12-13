using ValSens.Core.Analysis;
using ValSens.Core.Input;
using ValSens.Core.Optimization;
using ValSens.Core.Testing;
using Xunit;

namespace ValSens.Core.Tests;

/// <summary>v0.8 第一階段：點擊偏移、單次測試的熱身 / 疲勞、最佳化的時間校正。</summary>
public class ClickDriftTests
{
    private const long Start = 1_000_000;

    /// <summary>移到目標、停 300 ms，點擊前 jerkMs 內再移動 jerkDeg（模擬按鍵帶動滑鼠），最後一筆是左鍵按下。</summary>
    private static (List<RawMouseEvent> Events, long Click) Shot(double sens, double target, double jerkDeg, double jerkMs = 20)
    {
        var m = new SyntheticMovement(sens).Move(target, 0, 250).Pause(300);
        if (jerkDeg > 0) m.Move(0, -jerkDeg, jerkMs);
        var ev = m.Events(Start);
        var click = Start + (long)(m.EndMs * 1000) + 1000;
        ev.Add(new RawMouseEvent(click, 0, 0, MouseButtonChange.LeftDown));
        return (ev, click);
    }

    [Fact]
    public void SettledClick_MeasuresDrift()
    {
        var (ev, click) = Shot(0.4, 10, 0.3);
        var m = TrialAnalyzer.Analyze(new TrialInput(10, 0, 0.5, 0.4, Start, click, ev));
        Assert.True(double.IsFinite(m.ClickDriftDeg));
        Assert.InRange(m.ClickDriftDeg, 0.22, 0.38);
        Assert.False(m.ClickPushedOut);
    }

    [Fact]
    public void NoJerk_ZeroDrift()
    {
        var (ev, click) = Shot(0.4, 10, 0);
        var m = TrialAnalyzer.Analyze(new TrialInput(10, 0, 0.5, 0.4, Start, click, ev));
        Assert.Equal(0, m.ClickDriftDeg, 6);
    }

    [Fact]
    public void JerkOutOfSmallTarget_IsPushedOut()
    {
        var (ev, click) = Shot(0.4, 3, 0.4);
        var m = TrialAnalyzer.Analyze(new TrialInput(3, 0, 0.25, 0.4, Start, click, ev));
        Assert.True(m.ClickPushedOut);
        Assert.False(m.Hit);
    }

    [Fact]
    public void ClickWhileMoving_NotCounted()
    {
        // 移動結束就立刻點擊：點擊前 120–40 ms 還在動，不算點擊偏移
        var m0 = new SyntheticMovement(0.4).Move(10, 0, 250);
        var ev = m0.Events(Start);
        var click = Start + (long)(m0.EndMs * 1000);
        ev.Add(new RawMouseEvent(click, 0, 0, MouseButtonChange.LeftDown));
        var m = TrialAnalyzer.Analyze(new TrialInput(10, 0, 0.5, 0.4, Start, click, ev));
        Assert.True(double.IsNaN(m.ClickDriftDeg));
    }

    [Fact]
    public void Summary_FlagsNoticeable()
    {
        var trials = Enumerable.Range(0, 8).Select(_ =>
        {
            var (ev, click) = Shot(0.4, 10, 0.2);
            return TrialAnalyzer.Analyze(new TrialInput(10, 0, 0.5, 0.4, Start, click, ev));
        }).ToList();
        var s = ClickDriftSummary.Of(trials);
        Assert.Equal(8, s.Settled);
        Assert.True(s.Noticeable, $"ratio {s.MedianRatio}");
    }
}

public class SessionTrendTests
{
    [Fact]
    public void DetectsWarmupAndFatigue()
    {
        var rng = new Random(3);
        var up = Enumerable.Range(0, 30).Select(i => 50 + i * 1.0 + rng.NextDouble() * 4).ToList();
        Assert.True(SessionTrend.Of(up).WarmingUp);
        var down = up.AsEnumerable().Reverse().ToList();
        Assert.True(SessionTrend.Of(down).Fatigued);
        var flat = Enumerable.Range(0, 30).Select(_ => 60 + rng.NextDouble() * 10).ToList();
        Assert.False(SessionTrend.Of(flat).Significant);
        Assert.Null(SessionTrend.Of([1, 2, 3]).Describe());
    }
}

public class TimeCorrectionTests
{
    [Fact]
    public void TimeTrend_ClampsAndCenters()
    {
        var t = new TimeTrend(-0.5, 10);
        Assert.Equal(0, t.AdjustAt(10), 9);
        Assert.Equal(2.5, t.AdjustAt(15), 9);       // 疲勞：後測的候選往上校正
        Assert.Equal(TimeTrend.MaxAdjust, t.AdjustAt(100), 9);
        Assert.False(TimeTrend.None.Active);
    }

    [Fact]
    public void Fatigue_LaterCandidatesCorrectedUpward()
    {
        // 真正的最佳是 0.3；強烈疲勞。錨點每次都測 → 斜率顯著 → 後測的候選加分
        var ctx = OptimizationContext.Create(0.3, 21);
        var p = new SimulatedPlayer(0.3, 8) { FatiguePerMinute = 0.04 };
        var done = new List<CompletedBlock>();
        double[] order = [0.3, 0.3, 0.33, 0.3, 0.36, 0.3, 0.33, 0.3];
        for (var i = 0; i < order.Length; i++)
            done.Add(new CompletedBlock(OptStage.Coarse, order[i], i * 4, p.Block(BlockBattery.Create(21, i), order[i], i * 4)));
        var trend = Evaluation.TrendOf(done, 0.3, Evaluation.ReferenceOf(done, 0.3), ctx.Weights);
        Assert.True(trend.Active);
        Assert.True(trend.SlopePerMinute < 0);
        var c = Evaluation.EvaluateAll(done, 0.3, ctx.Weights);
        var late = c.First(x => Evaluation.SameSens(x.Sens, 0.36));
        Assert.True(late.TimeAdjust > 0);
        Assert.Equal(late.RawOverall + late.TimeAdjust, late.Overall, 9);
    }

    [Fact]
    public void NoTrend_NoCorrection()
    {
        var ctx = OptimizationContext.Create(0.3, 22);
        var p = new SimulatedPlayer(0.3, 9);
        var done = Enumerable.Range(0, 6).Select(i => new CompletedBlock(OptStage.Coarse, i % 2 == 0 ? 0.3 : 0.33, i * 3,
            p.Block(BlockBattery.Create(22, i), i % 2 == 0 ? 0.3 : 0.33))).ToList();
        var c = Evaluation.EvaluateAll(done, 0.3, ctx.Weights);
        Assert.All(c, x => Assert.Equal(0, x.TimeAdjust, 9));
    }
}
