using ValSens.Core.Analysis;
using ValSens.Core.Math;
using ValSens.Core.Testing;
using Xunit;

namespace ValSens.Core.Tests;

public class ScopedTests
{
    [Fact]
    public void Calibration_UsesMeasuredRatioOnly()
    {
        // 腰射 40 cm、開鏡 100 cm，量測時倍率 0.8 → 開鏡每 count 的角度 = 腰射 × 0.4，K = 0.4 / 0.8 = 0.5
        var c = new ScopedCalibration(40, 100, 0.8);
        Assert.Equal(0.5, c.K, 9);
        Assert.True(c.IsPlausible);
        Assert.False(new ScopedCalibration(40, 1000, 1).IsPlausible); // 開鏡慢到 4%：不合理
        Assert.False(new ScopedCalibration(100, 40, 1).IsPlausible);  // 開鏡比腰射快 2.5 倍：不合理
        // 腰射理論值：800 DPI × 0.35 → 360 / (0.07 × 0.35) / 800 × 2.54
        var theory = SensitivityModel.CmPer360(800, 0.35);
        Assert.Equal(0.05, new ScopedCalibration(theory * 1.05, 100, 1).HipError(800, 0.35), 9);
    }

    [Fact]
    public void Multiplier_RoundTripsAndFollowsHipfireSens()
    {
        const double k = 0.42;
        var cm = ScopedModel.ScopedCmPer360(800, 0.35, k, 0.9);
        Assert.Equal(0.9, ScopedModel.MultiplierFor(cm, 800, 0.35, k), 3);
        // 腰射靈敏度變為兩倍時，要維持相同開鏡手感，倍率減半
        Assert.Equal(0.45, ScopedModel.MultiplierFor(cm, 800, 0.70, k), 3);
        // DPI 變為兩倍也一樣
        Assert.Equal(0.45, ScopedModel.MultiplierFor(cm, 1600, 0.35, k), 3);
        Assert.Equal(0.35 * k * 0.9, ScopedModel.EffectiveSens(0.35, k, 0.9), 12);
        Assert.Equal(System.Math.Round(1 / (2.5 * k), 3), ScopedModel.ZoomMatchMultiplier(k));
    }

    [Fact]
    public void ZoomedFov_UsesTangentRatio()
    {
        var v = ScopedModel.ZoomedVfov(70.53, 2.5);
        Assert.Equal(System.Math.Tan(70.53 * System.Math.PI / 360) / 2.5, System.Math.Tan(v * System.Math.PI / 360), 9);
        Assert.Equal(70.53, ScopedModel.ZoomedVfov(70.53, 1), 9);
    }

    [Fact]
    public void Plan_IsBalancedAndCounterbalanced()
    {
        var order = ScopedPlan.SetOrder(123);
        Assert.Equal(ScopedPlan.Sets, order.Count);
        Assert.All(Enumerable.Range(0, ScopedPlan.Ratios.Count), c => Assert.Equal(2, order.Count(o => o == c)));
        Assert.Equal(order.Take(5), order.Skip(5).Reverse());
        var a = ScopedPlan.SetTargets(7, 0);
        var b = ScopedPlan.SetTargets(7, 3);
        Assert.Equal(ScopedPlan.WarmupPerSet, a.Count(t => t.IsWarmup));
        Assert.True(a.Take(2).All(t => t.IsWarmup));
        Assert.Equal(a.Where(t => !t.IsWarmup).Select(t => t.AngleDeg).Order(), b.Where(t => !t.IsWarmup).Select(t => t.AngleDeg).Order());
        Assert.Equal(1.0, ScopedPlan.Ratios[ScopedResult.CurrentIndex]);
        Assert.Equal(0.84, ScopedPlan.Multiplier(1, 1), 9);
    }

    private static TrialMetrics T(double acc, double ms) => ScoringTests.T(6, 1) with { AccuracyScore = acc, TotalDurationMs = ms, RadialError = acc > 50 ? 0.1 : 5 };

    private static List<ScopedTrial> Trials(Func<int, double> mean, double noise, int perCandidate = 12, int seed = 1)
    {
        var rng = new Random(seed);
        var list = new List<ScopedTrial>();
        for (var c = 0; c < ScopedPlan.Ratios.Count; c++)
            for (var i = 0; i < perCandidate; i++)
                list.Add(new ScopedTrial(c, T(System.Math.Clamp(mean(c) + noise * (rng.NextDouble() * 2 - 1), 0, 100), 600), false));
        return list;
    }

    [Fact]
    public void Compute_RecommendsClearlyBetterCandidate()
    {
        var cal = new ScopedCalibration(40, 100, 1);
        // 候選 3（1.19×）明顯最好
        var r = ScopedResult.Compute(800, 0.35, 1, cal, Trials(c => c == 3 ? 85 : c == 2 ? 70 : 60, 4))!;
        Assert.Equal(3, r.BestIndex);
        Assert.True(r.Changed);
        Assert.InRange(r.RecommendedRatio, 1.0, 1.42);
        var mult = r.MultiplierAt(800, 0.35);
        Assert.InRange(mult, 1.0, 1.42);
        // 推薦保存為開鏡轉一圈的距離：換腰射靈敏度後倍率反比換算
        Assert.Equal(mult / 2, r.MultiplierAt(800, 0.70), 2);
        Assert.NotEmpty(r.Summary(800, 0.35).Cards);
    }

    [Fact]
    public void Compute_KeepsCurrentWhenDifferenceIsNoise()
    {
        var cal = new ScopedCalibration(40, 100, 1);
        var r = ScopedResult.Compute(800, 0.35, 1, cal, Trials(c => c == 4 ? 72 : 70, 30, seed: 5))!;
        Assert.False(r.Changed);
        Assert.Equal(1.0, r.RecommendedRatio);
        Assert.Equal(1.0, r.MultiplierAt(800, 0.35), 2);
    }

    [Fact]
    public void Compute_TimeoutsCountAsZero()
    {
        var cal = new ScopedCalibration(40, 100, 1);
        var trials = Trials(_ => 80, 0);
        // 候選 0 有一半逾時（太快、甩不到）
        trials = [.. trials.Select((t, i) => t.Candidate == 0 && i % 2 == 0 ? t with { TimedOut = true } : t)];
        var r = ScopedResult.Compute(800, 0.35, 1, cal, trials)!;
        Assert.True(r.Candidates[0].Score < r.Candidates[2].Score - 20);
        Assert.Equal(0.5, r.Candidates[0].HitRate, 9);
    }

    [Fact]
    public void ModelPeak_FindsVertexOfLogQuadratic()
    {
        var peak = 1.1;
        var c = ScopedPlan.Ratios.Select(r => new ScopedCandidate(r, r, 0, 10, 80 - 100 * System.Math.Pow(System.Math.Log(r / peak), 2), 1, 0, 0, 1, 0)).ToList();
        Assert.Equal(peak, ScopedResult.ModelPeak(c)!.Value, 6);
        var flat = ScopedPlan.Ratios.Select(r => new ScopedCandidate(r, r, 0, 10, 50 + 10 * System.Math.Log(r), 1, 0, 0, 1, 0)).ToList();
        Assert.Null(ScopedResult.ModelPeak(flat)); // 單調：沒有頂點
    }

    [Fact]
    public void Compute_RejectsImplausibleCalibration()
    {
        Assert.Null(ScopedResult.Compute(800, 0.35, 1, new ScopedCalibration(40, 1000, 1), Trials(_ => 80, 0)));
    }
}
