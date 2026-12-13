using ValSens.Core.Analysis;
using ValSens.Core.Input;
using ValSens.Core.Math;
using ValSens.Core.Optimization;
using Xunit;

namespace ValSens.Core.Tests;

/// <summary>v0.8 第二階段：上下限檢查（持槍穩定、轉身提起滑鼠）與搜尋範圍限制。</summary>
public class LimitsTests
{
    private const long S = 1_000_000;

    /// <summary>保持 3 秒：每 7 ms 一個 ±amp counts 的抖動；3 秒時變綠，3.3 秒點擊（點擊前 20 ms 帶動 jerk counts），之後 150 ms 再晃 post。</summary>
    private static (List<RawMouseEvent> Ev, long Green, long Click, long End) Hold(int amp, int jerk, int post, int seed = 1)
    {
        var rng = new Random(seed);
        var ev = new List<RawMouseEvent>();
        var pos = 0;
        for (long t = S + 7000; t < S + 3_250_000; t += 7000)
        {
            var target = amp == 0 ? 0 : rng.Next(-amp, amp + 1);
            if (target != pos) { ev.Add(new RawMouseEvent(t, target - pos, 0)); pos = target; }
        }
        var click = S + 3_300_000;
        if (jerk != 0) ev.Add(new RawMouseEvent(click - 20_000, 0, jerk));
        ev.Add(new RawMouseEvent(click, 0, 0, MouseButtonChange.LeftDown));
        if (post != 0) ev.Add(new RawMouseEvent(click + 60_000, post, 0));
        return (ev, S + 3_000_000, click, click + 150_000);
    }

    [Fact]
    public void Hold_StillHand_ZeroJitter()
    {
        var (ev, g, c, e) = Hold(0, 0, 0);
        var m = HoldAnalyzer.Analyze(ev, S, g, c, e);
        Assert.Equal(0, m.TremorP95Counts, 9);
        Assert.Equal(0, m.ClickPreCounts, 9);
        Assert.Equal(300, m.ReactionMs, 6);
    }

    [Fact]
    public void Hold_MeasuresTremorClickAndPost()
    {
        var (ev, g, c, e) = Hold(3, 4, 5);
        var m = HoldAnalyzer.Analyze(ev, S, g, c, e);
        Assert.InRange(m.TremorP95Counts, 2, 4.5);
        Assert.Equal(4, m.ClickPreCounts, 6);
        Assert.InRange(m.ClickPostCounts, 4.9, 5.1);
    }

    /// <summary>轉身：以 1000 Hz 每次 dx 前進；lifts 次在途中停 120 ms 再繼續（提起重放）。</summary>
    private static List<RawMouseEvent> Turn(double sens, double angle, int lifts, int dir = 1)
    {
        var counts = (int)(angle / SensitivityModel.DegPerCount(sens));
        var ev = new List<RawMouseEvent>();
        long t = S + 200_000;
        var segments = lifts + 1;
        for (var sgm = 0; sgm < segments; sgm++)
        {
            var n = counts / segments;
            for (var i = 0; i < n; i += 20) { ev.Add(new RawMouseEvent(t, 20 * dir, 0)); t += 1000; }
            if (sgm < segments - 1) t += 120_000;
        }
        ev.Add(new RawMouseEvent(t + 50_000, 0, 0, MouseButtonChange.LeftDown));
        return ev;
    }

    [Fact]
    public void Turn_DetectsLifts()
    {
        var one = TurnAnalyzer.Analyze(Turn(0.3, 180, 1), 0.3, S, S + 9_000_000, 180, true);
        Assert.Equal(1, one.Lifts);
        Assert.InRange(one.FirstSegmentCounts / one.TravelCounts, 0.45, 0.55);
        var none = TurnAnalyzer.Analyze(Turn(0.3, 150, 0, -1), 0.3, S, S + 9_000_000, -150, true);
        Assert.Equal(0, none.Lifts);
        Assert.Equal(none.TravelCounts, none.FirstSegmentCounts, 6);
    }

    [Fact]
    public void Limits_MaxFromJitter_MinFromLifts()
    {
        var holds = Enumerable.Range(0, 6).Select(_ => new HoldMetrics(2, 4, 3, 2, 250)).ToList();
        // 半數轉身要提起，提起前移動 8000 counts（800 DPI = 25.4 cm）
        var turns = Enumerable.Range(0, 10).Select(i => new TurnMetrics(i % 2, i % 2 == 1 ? 8000 : 12000, 12000, 1200, true)).ToList();
        var l = SensLimits.Compute(800, 0.4, holds, turns)!;
        Assert.Equal(5, l.JitterCounts, 9);
        Assert.Equal(0.1 / (0.07 * 5), l.MaxSens!.Value, 9);
        Assert.Equal(25.4, l.UsableCm!.Value, 6);
        // 轉 180° 剛好 25.4 cm → cm/360 = 50.8
        Assert.Equal(50.8, SensitivityModel.CmPer360(800, l.MinSens!.Value), 6);
        Assert.NotEmpty(l.Summary().Cards);
    }

    [Fact]
    public void Limits_NoLiftsNoFloor_StillHandNoCeiling()
    {
        var holds = Enumerable.Range(0, 6).Select(_ => new HoldMetrics(0, 0, 0, 0, 250)).ToList();
        var turns = Enumerable.Range(0, 10).Select(_ => new TurnMetrics(0, 9000, 9000, 1000, true)).ToList();
        var l = SensLimits.Compute(800, 0.4, holds, turns)!;
        Assert.Null(l.MaxSens);
        Assert.Null(l.MinSens);
    }

    [Fact]
    public void Context_UsesLimits_KeepsSens0Inside()
    {
        var holds = Enumerable.Range(0, 6).Select(_ => new HoldMetrics(2, 4, 3, 2, 250)).ToList();
        var turns = Enumerable.Range(0, 10).Select(i => new TurnMetrics(i % 2, 8000, 12000, 1200, true)).ToList();
        var l = SensLimits.Compute(800, 0.4, holds, turns)!; // max ≈ 0.286、min ≈ 0.364（cm/180 = 25.4）
        var ctx = OptimizationContext.Create(0.4, 1, limits: l);
        // 兩個限制都落在原始 0.4 的另一側：範圍縮成只剩原始靈敏度附近，原始一定在範圍內
        Assert.True(ctx.MinSens <= 0.4 && ctx.MaxSens >= 0.4);
        Assert.True(ctx.FloorFromLimits);
        Assert.True(ctx.CeilingFromLimits);

        var loose = new SensLimits(800, 0.4, 6, 1, 0, 10, 0.5, 60, 1000); // max ≈ 1.43、min ≈ 0.154
        var c2 = OptimizationContext.Create(0.4, 1, limits: loose);
        Assert.Equal(0.24, c2.MinSens, 3);   // 預設 0.6× 比限制嚴
        Assert.Equal(0.64, c2.MaxSens, 3);
        Assert.False(c2.FloorFromLimits);
        Assert.False(c2.CeilingFromLimits);
        Assert.Equal("", Planner.LimitsNote(c2));

        var tight = new SensLimits(800, 0.4, 6, 2, 0, 10, 0.5, 30, 1000); // max ≈ 0.714、min ≈ 0.272
        var c3 = OptimizationContext.Create(0.4, 1, limits: tight);
        Assert.True(c3.FloorFromLimits);
        Assert.InRange(c3.MinSens, 0.27, 0.275);
        Assert.NotEqual("", Planner.LimitsNote(c3));
    }
}
