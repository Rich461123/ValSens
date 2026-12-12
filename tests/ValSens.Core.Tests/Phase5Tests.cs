using ValSens.Core.Analysis;
using ValSens.Core.Optimization;
using ValSens.Core.Testing;
using Xunit;

namespace ValSens.Core.Tests;

/// <summary>
/// 模擬受測者：真正的最佳靈敏度為 SensStar。
/// 偏離最佳越多（r = ln(sens / SensStar)），落點散布越大；sens 過高時第一段偏長、微調來回增加，
/// sens 過低時大角度要更久、修正更多。只用於驗證最佳化流程，不代表任何真人資料。
/// </summary>
internal sealed class SimulatedPlayer(double sensStar, int seed)
{
    private readonly Random _rng = new(seed);
    public double SensStar { get; } = sensStar;
    /// <summary>每分鐘分數下降比例（模擬疲勞）。</summary>
    public double FatiguePerMinute { get; init; }

    private double Gauss()
    {
        var u1 = 1 - _rng.NextDouble();
        var u2 = _rng.NextDouble();
        return System.Math.Sqrt(-2 * System.Math.Log(u1)) * System.Math.Cos(2 * System.Math.PI * u2);
    }

    public TrialMetrics Trial(TargetSpec t, double sens, double minutes = 0)
    {
        var r = System.Math.Log(sens / SensStar);
        var tired = 1 + FatiguePerMinute * minutes;
        var d = t.AngleDeg;
        var gain = 1 + 0.6 * r + Gauss() * (0.05 + 0.3 * System.Math.Abs(r)) * tired;
        var finalSd = (0.03 * d + 0.05) * (1 + 3 * System.Math.Abs(r)) * tired;
        var along = Gauss() * finalSd;
        var lateral = Gauss() * finalSd * 0.5;
        var ux = t.TargetYaw / d;
        var uy = t.TargetPitch / d;
        var h = along * ux - lateral * uy;
        var v = along * uy + lateral * ux;
        var radial = System.Math.Sqrt(h * h + v * v);
        var corr = System.Math.Abs(gain - 1) * d > t.RadiusDeg ? 1 + (System.Math.Abs(gain - 1) * d > 4 * t.RadiusDeg ? 1 : 0) : 0;
        var slowLow = 1 + 1.2 * System.Math.Max(0, -r) * System.Math.Min(1, d / 45);
        var total = 230 + (180 + 140 * System.Math.Log2(d / t.RadiusDeg + 1)) * slowLow * tired + 160 * corr + Gauss() * 30;
        return new TrialMetrics
        {
            TargetYaw = t.TargetYaw, TargetPitch = t.TargetPitch, TargetDistance = d, TargetRadius = t.RadiusDeg,
            FinalYaw = t.TargetYaw + h, FinalPitch = t.TargetPitch + v, HorizontalError = h, VerticalError = v, RadialError = radial,
            PrimaryEndYaw = t.TargetYaw * gain, PrimaryEndPitch = t.TargetPitch * gain, PrimaryGain = gain,
            PrimaryAlongError = (gain - 1) * d, PrimaryLateralError = 0,
            Overshoot = (gain - 1) * d > t.RadiusDeg, Undershoot = (1 - gain) * d > t.RadiusDeg,
            CorrectionCount = corr, AlongAxisReversals = (int)System.Math.Round(System.Math.Max(0, 6 * r) + _rng.NextDouble()),
            ReactionTimeMs = 230, PrimaryDurationMs = 150, MovementDurationMs = total - 230, TotalDurationMs = total,
            PeakSpeedDegPerSec = 300, PathLength = d * gain, PathEfficiency = 0.9,
            HitStatus = radial <= t.RadiusDeg ? HitStatus.Effective : HitStatus.Miss, Flags = TrialClass.None,
            AccuracyScore = 100 * System.Math.Exp(-System.Math.Log(2) * System.Math.Pow(radial / t.RadiusDeg, 2)),
        };
    }

    public TrackingMetrics Tracking(double sens, double minutes = 0)
    {
        var r = System.Math.Abs(System.Math.Log(sens / SensStar));
        var tired = 1 + FatiguePerMinute * minutes;
        var rms = (0.55 + 1.5 * r) * tired * (1 + 0.1 * Gauss());
        var on = System.Math.Clamp(0.85 - 0.8 * r - 0.3 * (tired - 1) + 0.04 * Gauss(), 0, 1);
        return new TrackingMetrics(5000, rms * 0.8, rms, rms * 0.7, 0.2, on, 90, 1 + 0.3 * r, 0, rms * 0.6, 0.3);
    }

    public BlockData Block(BlockBattery b, double sens, double minutes = 0) => new(
        b.Flick.Select(t => Trial(t, sens, minutes)).ToList(),
        b.Micro.Select(t => Trial(t, sens, minutes)).ToList(),
        b.Precision.Select(t => Trial(t, sens, minutes)).ToList(),
        b.TrackingSeeds.Select(_ => Tracking(sens, minutes)).ToList());
}

public class ScoringTests
{
    [Fact]
    public void HalfLife_Boundaries()
    {
        Assert.Equal(100, Scoring.HalfLife(0, 1), 9);
        Assert.Equal(50, Scoring.HalfLife(1, 1), 9);
        Assert.Equal(6.25, Scoring.HalfLife(2, 1), 9);
        Assert.True(double.IsNaN(Scoring.HalfLife(double.NaN, 1)));
    }

    [Fact]
    public void Overall_IsWeightedMean_AndSkipsMissingModules()
    {
        var s = new ModuleScores(80, 60, double.NaN) { Consistency = 0, Correction = 0 };
        var w = new ScoreWeights();
        // 一致性 / 修正效率只供參考，不影響總分
        Assert.Equal((80 * 50 + 60 * 35) / 85.0, s.Overall(w), 9);
        Assert.Equal(80, new ModuleScores(80, double.NaN, double.NaN).Overall(w), 9);
    }

    [Fact]
    public void DefaultWeights_PositioningMicroTracking()
    {
        var w = new ScoreWeights();
        Assert.Equal([50.0, 35, 15], new[] { w.Flick, w.Micro, w.Tracking });
        Assert.Equal(100, w.Total);
    }

    [Fact]
    public void BaselineSpeed_Is50_AndSpeedIsCapped()
    {
        var p = new SimulatedPlayer(0.3, 1);
        var b = BlockBattery.Create(5, 6);
        var data = p.Block(b, 0.3);
        var reference = Scoring.ReferenceFrom(data);
        var s = Scoring.Score(data, reference);
        // 定位 = 甩槍與小目標依發數合併；準確度部分即兩者所有發數的平均
        var acc = data.Flick.Concat(data.Precision).Average(t => t.AccuracyScore);
        Assert.Equal(0.5 * acc + 25, s.Flick, 6); // 自己 = 基準 → 速度 50 分
        // 基準設得極低：速度最多 100 分，不會無限加分
        var tiny = new ScoreReference(1e-3, 1e-3, 1e-3);
        Assert.Equal(0.5 * acc + 50, Scoring.Score(data, tiny).Flick, 6);
    }

    [Fact]
    public void GainResidualSd_RemovesDistanceEffect()
    {
        // 增益完全由距離決定（近距離偏長、遠距離偏短）→ 殘差為 0：一致性滿分
        var trials = new[] { 3.0, 10, 30, 90 }.Select(d => T(d, 1.2 - 0.05 * System.Math.Log(d))).ToList();
        Assert.Equal(0, Scoring.GainResidualSd(trials), 9);
        var noisy = new[] { 3.0, 10, 30, 90, 3, 10, 30, 90 }.Select((d, i) => T(d, i < 4 ? 1.1 : 0.9)).ToList();
        Assert.Equal(0.1 * System.Math.Sqrt(8.0 / 6), Scoring.GainResidualSd(noisy), 6);
    }

    internal static TrialMetrics T(double d, double gain) => new SimulatedPlayer(1, 1).Trial(new TargetSpec(0, d, d, 0, 0.75, false), 1) with { PrimaryGain = gain };
}

public class BlockBatteryTests
{
    [Fact]
    public void Composition_MatchesDesign()
    {
        var b = BlockBattery.Create(10, 1);
        Assert.Equal(3, b.FlickWarmup.Count);
        Assert.Equal(18, b.Flick.Count);
        Assert.Equal(12, b.Micro.Count);
        Assert.Equal(8, b.Precision.Count);
        Assert.Equal(2, b.TrackingSeeds.Count);
        Assert.All(b.Flick, t => Assert.False(t.IsWarmup));
        Assert.Equal(Enumerable.Range(0, 18), b.Flick.Select(t => t.Index));
    }

    [Fact]
    public void SameRun_SameTargets_DifferentOrder()
    {
        var a = BlockBattery.Create(10, 1);
        var b = BlockBattery.Create(10, 2);
        static string Key(TargetSpec t) => $"{t.AngleDeg:0.###}|{t.TargetYaw:0.####}|{t.TargetPitch:0.####}";
        Assert.Equal(a.Flick.Select(Key).Order(), b.Flick.Select(Key).Order());
        Assert.Equal(a.Micro.Select(Key).Order(), b.Micro.Select(Key).Order());
        // 追蹤：都來自同一個路線池，每組 2 條不同路線
        var pool = Enumerable.Range(0, BlockBattery.TrackingPoolSize).Select(i => 10 * 31 + 7 + i * 4).ToHashSet();
        Assert.All(a.TrackingSeeds.Concat(b.TrackingSeeds), x => Assert.Contains(x, pool));
        Assert.NotEqual(a.TrackingSeeds[0], a.TrackingSeeds[1]);
        Assert.Equal(2, a.TrackingMirror.Count);
        Assert.NotEqual(a.Flick.Select(Key), b.Flick.Select(Key));
    }
}

public class GaussianProcessTests
{
    [Fact]
    public void NormalCdf_KnownValues()
    {
        Assert.Equal(0.5, GaussianProcess.NormalCdf(0), 6);
        Assert.Equal(0.841345, GaussianProcess.NormalCdf(1), 5);
        Assert.Equal(0.024998, GaussianProcess.NormalCdf(-1.96), 5);
    }

    [Fact]
    public void LowNoise_InterpolatesData_AndUncertaintyGrowsAway()
    {
        double[] x = [-0.3, 0, 0.3];
        double[] y = [60, 70, 65];
        var gp = new GaussianProcess(x, y, 0.2, 25, 1e-6);
        for (var i = 0; i < 3; i++) Assert.Equal(y[i], gp.Predict(x[i]).Mean, 3);
        Assert.True(gp.Predict(0).Sd < 0.01);
        Assert.True(gp.Predict(0.8).Sd > gp.Predict(0.15).Sd);
    }

    [Fact]
    public void ExpectedImprovement_PrefersPromisingRegion()
    {
        var gp = new GaussianProcess([-0.3, 0, 0.3], [50, 70, 65], 0.2, 25, 1);
        Assert.True(gp.ExpectedImprovement(0.12, 70) > gp.ExpectedImprovement(-0.3, 70));
    }
}

public class PlannerUnitTests
{
    [Fact]
    public void QuadraticVertex_FindsPeak_AndRejectsConvex()
    {
        double[] x = [-0.4, -0.2, 0, 0.2, 0.4];
        var y = x.Select(v => 70 - 100 * (v - 0.1) * (v - 0.1)).ToArray();
        Assert.Equal(0.1, Planner.QuadraticVertex(x, y)!.Value, 9);
        Assert.Null(Planner.QuadraticVertex(x, x.Select(v => v * v).ToArray()));
        Assert.Null(Planner.QuadraticVertex([0.0, 0.1], [1.0, 2]));
    }

    [Fact]
    public void Dominance_And_RegressionPenalty()
    {
        var a = new ModuleScores(80, 70, 60);
        var b = new ModuleScores(75, 70, 60);
        Assert.True(Evaluation.Dominates(a, b));
        Assert.False(Evaluation.Dominates(b, a));
        Assert.False(Evaluation.Dominates(a, a));
        var tradeoff = new ModuleScores(90, 60, 60);
        Assert.False(Evaluation.Dominates(tradeoff, a));

        // 微調比 baseline 少 20 分：超過 10 分容許的部分 × 0.5
        var regressed = new ModuleScores(95, 50, 60);
        Assert.Equal(5, Evaluation.RegressionPenalty(regressed, a), 9);
        Assert.Equal(0, Evaluation.RegressionPenalty(b, a), 9);
    }

    [Fact]
    public void Context_DefaultRange_AndUsableDistanceFloor()
    {
        var c = OptimizationContext.Create(0.4, 1);
        Assert.Equal(0.24, c.MinSens, 9);
        Assert.Equal(0.64, c.MaxSens, 9);
        // 800 DPI、可用 20 cm：cm/180 ≤ 20 → cm/360 ≤ 40 → sens ≥ 360×2.54/(800×0.07×40) = 0.408…；但不高於原始 0.4
        var limited = OptimizationContext.Create(0.4, 1, usableCm: 20, dpi: 800);
        Assert.Equal(0.4, limited.MinSens, 9);
        var loose = OptimizationContext.Create(0.4, 1, usableCm: 40, dpi: 800);
        Assert.Equal(0.24, loose.MinSens, 9); // 0.204 < 0.24：預設下限較嚴
    }

    [Fact]
    public void Coarse_UsesFiveFactors_BlindCodesHideValues()
    {
        var ctx = OptimizationContext.Create(0.3, 42);
        var plan = Planner.Next(OptStage.Coarse, ctx, []);
        Assert.Equal(new[] { 0.21, 0.252, 0.3, 0.357, 0.423 }, plan.Blocks.Select(b => b.Sens).Order().ToArray());
        Assert.Equal(5, plan.Blocks.Select(b => b.BlindCode).Distinct().Count());
        Assert.All(plan.Blocks, b => Assert.Matches("^[A-Z]$", b.BlindCode));
        Assert.Single(plan.Blocks, b => b.IsAnchor);
    }

    [Fact]
    public void Validation_IsAbba_WithBestAndBaseline()
    {
        var ctx = OptimizationContext.Create(0.3, 7);
        var p = new SimulatedPlayer(0.4, 3);
        var done = RunStages(ctx, p, OptStage.Fine);
        var plan = Planner.Next(OptStage.Validation, ctx, done);
        Assert.Equal(4, plan.Blocks.Count);
        Assert.Equal(plan.Blocks[0].Sens, plan.Blocks[3].Sens);
        Assert.Equal(plan.Blocks[1].Sens, plan.Blocks[2].Sens);
        Assert.NotEqual(plan.Blocks[0].Sens, plan.Blocks[1].Sens);
        Assert.Contains(plan.Blocks, b => Evaluation.SameSens(b.Sens, 0.3));
    }

    [Fact]
    public void Drift_DetectsFatigue()
    {
        var ctx = OptimizationContext.Create(0.3, 9);
        var p = new SimulatedPlayer(0.3, 4) { FatiguePerMinute = 0.03 };
        var blocks = Enumerable.Range(0, 5).Select(i => new CompletedBlock(OptStage.Coarse, 0.3, i * 6, p.Block(BlockBattery.Create(9, i), 0.3, i * 6))).ToList();
        var r = Evaluation.ReferenceOf(blocks, 0.3);
        var d = DriftAnalysis.Of(blocks, 0.3, r, ctx.Weights);
        Assert.Equal(5, d.Anchors);
        Assert.True(d.SlopePerMinute < 0);
        Assert.True(d.Fatigued, $"first {d.FirstScore} last {d.LastScore}");

        var fresh = new SimulatedPlayer(0.3, 4);
        var ok = Enumerable.Range(0, 5).Select(i => new CompletedBlock(OptStage.Coarse, 0.3, i * 6, fresh.Block(BlockBattery.Create(9, i), 0.3))).ToList();
        Assert.False(DriftAnalysis.Of(ok, 0.3, Evaluation.ReferenceOf(ok, 0.3), ctx.Weights).Fatigued);
    }

    internal static List<CompletedBlock> RunStages(OptimizationContext ctx, SimulatedPlayer p, OptStage until)
    {
        var done = new List<CompletedBlock>();
        var minutes = 0.0;
        var blockIndex = 0;
        for (var s = OptStage.Baseline; s <= until; s = Planner.After(s))
        {
            var plan = Planner.Next(s, ctx, done);
            foreach (var b in plan.Blocks)
            {
                var battery = BlockBattery.Create(ctx.Seed, ctx.Seed * 1000 + blockIndex++);
                done.Add(new CompletedBlock(s, b.Sens, minutes, p.Block(battery, b.Sens, minutes), b.BlindCode));
                minutes += 1.7;
            }
        }
        return done;
    }
}

public class OptimizationEndToEndTests
{
    [Theory]
    [InlineData(0.30, 0.30)]   // 原本就是最佳
    [InlineData(0.30, 0.36)]   // 最佳較高（×1.2）
    [InlineData(0.30, 0.24)]   // 最佳較低（×0.8）
    [InlineData(0.50, 0.70)]   // 最佳較高（×1.4，接近粗搜邊緣）
    public void FindsSimulatedOptimum(double sens0, double sensStar)
    {
        var hits = 0;
        var details = new List<string>();
        for (var seed = 1; seed <= 5; seed++)
        {
            var ctx = OptimizationContext.Create(sens0, seed);
            var p = new SimulatedPlayer(sensStar, seed * 17);
            var done = PlannerUnitTests.RunStages(ctx, p, OptStage.Validation);
            var rec = Planner.Recommend(ctx, done);
            var overall = rec.Single(r => r.Kind == "overall");
            var err = System.Math.Abs(System.Math.Log(overall.Sens / sensStar));
            details.Add($"seed {seed}: {overall.Sens:0.###} ({err:P0}) [{overall.RangeLow:0.###}–{overall.RangeHigh:0.###}] {overall.Confidence}");
            if (err <= 0.10 || (overall.RangeLow <= sensStar && sensStar <= overall.RangeHigh && err <= 0.2)) hits++;
            Assert.Equal(["overall", "model", "practical", "micro", "flick"], rec.Select(r => r.Kind));
            Assert.Contains(done.Where(b => b.Stage == OptStage.Validation), b => Evaluation.SameSens(b.Sens, overall.Sens)); // 建議必須通過驗證
            Assert.InRange(done.Count, 14, 20);
            // 不同候選永遠不共用盲測代號
            Assert.All(done.GroupBy(b => b.BlindCode), g => Assert.Single(g.Select(b => b.Sens).Distinct()));
        }
        Assert.True(hits >= 4, string.Join("\n", details));
    }

    [Fact]
    public void RoundSummary_DirectionPointsTowardOptimum_AfterCoarse()
    {
        var ups = 0;
        var downs = 0;
        var log = new List<string>();
        for (var seed = 1; seed <= 5; seed++)
        {
            var ctx = OptimizationContext.Create(0.3, seed);
            var done = PlannerUnitTests.RunStages(ctx, new SimulatedPlayer(0.55, seed), OptStage.Coarse); // 最佳超出粗搜上緣（0.423）
            var s = Planner.Summarize(OptStage.Coarse, ctx, done.Where(b => b.Stage == OptStage.Coarse || b.Stage == OptStage.Baseline).ToList());
            if (s.Direction > 0) ups++;
            if (s.Direction < 0) downs++;
            log.Add($"best {s.BestSens} dir {s.Direction} gain {s.Candidates.First(c => c.Sens == s.BestSens).Gain.BiasAtReference:0.000} sig {s.Candidates.First(c => c.Sens == s.BestSens).Gain.BiasSignificant}: " + string.Join(" / ", s.Signals));
            Assert.NotEmpty(s.Reason);
        }
        Assert.Equal(0, downs); // 永遠不能指錯方向
        Assert.True(ups >= 2, $"ups {ups}\n" + string.Join("\n", log));
    }

    [Fact]
    public void NoRealDifference_ReportsSimilar_NotFalseConfidence()
    {
        // 平坦的受測者：靈敏度完全不影響表現 → 不應該宣稱「高」信心
        var high = 0;
        for (var seed = 1; seed <= 6; seed++)
        {
            var ctx = OptimizationContext.Create(0.3, seed);
            var flat = new FlatPlayer(seed);
            var done = new List<CompletedBlock>();
            var i = 0;
            for (var s = OptStage.Baseline; s <= OptStage.Validation; s = Planner.After(s))
                foreach (var b in Planner.Next(s, ctx, done).Blocks)
                    done.Add(new CompletedBlock(s, b.Sens, i * 1.7, flat.Block(BlockBattery.Create(seed, i++)), b.BlindCode));
            if (Planner.Recommend(ctx, done)[0].Confidence == "高") high++;
        }
        Assert.True(high <= 1, $"high {high}");
    }

    private sealed class FlatPlayer(int seed)
    {
        private readonly SimulatedPlayer _p = new(1, seed);
        public BlockData Block(BlockBattery b) => _p.Block(b, 1);
    }
}

public class MotorProfileTests
{
    private static TrialMetrics T(double d, double gain, int corr = 0, bool hit = true)
    {
        var t = new SimulatedPlayer(1, 1).Trial(new TargetSpec(0, d, d, 0, 0.75, false), 1);
        var along = (gain - 1) * d;
        return t with
        {
            PrimaryGain = gain, PrimaryAlongError = along, Overshoot = along > 0.75, Undershoot = -along > 0.75, CorrectionCount = corr,
            PrimaryLateralError = 0, HorizontalError = hit ? 0.1 : 2, RadialError = hit ? 0.1 : 2,
            HitStatus = hit ? HitStatus.Center : HitStatus.Miss,
        };
    }

    [Fact]
    public void OvershootOnlyEarly_IsAdaptation_AndAdaptedBiasIsNeutral()
    {
        // 前半一直過頭 20%，後半剛好：是「還在適應」，不是靈敏度太高
        var flick = Enumerable.Range(0, 18).Select(i => T(20, i < 9 ? 1.2 : 1.0, i < 9 ? 1 : 0)).ToList();
        var m = MotorProfile.Of([new BlockData(flick, [], [], [])]);
        Assert.Equal(0.2, m.EarlyBias, 9);
        Assert.Equal(0, m.LateBias, 9);
        Assert.Equal(1, m.EarlyOverRate, 9);
        Assert.Equal(0, m.LateOverRate, 9);
        Assert.True(m.Adapting);
        Assert.All(m.Adapted, t => Assert.Equal(1.0, t.PrimaryGain, 9));
        Assert.Contains("還在適應", m.Describe());
    }

    [Fact]
    public void PersistentOvershoot_IsNotAdaptation()
    {
        var flick = Enumerable.Range(0, 18).Select(_ => T(20, 1.15, 1)).ToList();
        var m = MotorProfile.Of([new BlockData(flick, [], [], [])]);
        Assert.False(m.Adapting);
        Assert.Equal(0.15, m.LateBias, 9);
        Assert.Equal(1, m.OverCorrectRate, 9);
        Assert.Equal(0, m.FirstShotRate, 9);
    }

    [Fact]
    public void CorrectionPatterns_AreSeparated()
    {
        List<TrialMetrics> t =
        [
            T(20, 1.0, 0), T(20, 1.0, 0),                // 一次到位
            T(20, 1.1, 1),                                // 過頭後拉回
            T(20, 0.9, 1),                                // 不足後補
            T(20, 1.0, 1) with { PrimaryLateralError = 1.5 }, // 上下 / 橫向
        ];
        var m = MotorProfile.Of([new BlockData(t, [], [], [])]);
        Assert.Equal((0.4, 0.2, 0.2, 0.2), (m.FirstShotRate, m.OverCorrectRate, m.UnderCorrectRate, m.LateralCorrectRate));
    }

    [Fact]
    public void EvaluationGain_UsesAdaptedTrialsOnly()
    {
        // 每組前半過頭 25%、後半剛好 → 方向判斷不應該認為 sens 太高
        var blocks = Enumerable.Range(0, 2).Select(_ => new BlockData(
            Enumerable.Range(0, 18).Select(i => T(new[] { 5.0, 20, 60 }[i % 3], i < 9 ? 1.25 : 1.0)).ToList(), [], [], [])).ToList();
        var c = Evaluation.Evaluate(0.3, blocks, ScoreReference.Neutral, new ScoreWeights());
        Assert.True(c.Motor.Adapting);
        Assert.False(c.Gain.BiasSignificant && c.Gain.BiasAtReference > 0.05, $"bias {c.Gain.BiasAtReference}");
    }
}

public class RecommendationTierTests
{
    [Fact]
    public void ModelTier_FindsPeakBetweenTestedPoints_AndStaysInRange()
    {
        var hits = 0;
        for (var seed = 1; seed <= 4; seed++)
        {
            var ctx = OptimizationContext.Create(0.3, seed);
            var p = new SimulatedPlayer(0.33, seed * 5);
            var done = PlannerUnitTests.RunStages(ctx, p, OptStage.Validation);
            var rec = Planner.Recommend(ctx, done);
            var model = rec.Single(r => r.Kind == "model");
            var tested = done.Select(b => b.Sens).ToList();
            Assert.InRange(model.Sens, tested.Min() - 1e-9, tested.Max() + 1e-9);
            Assert.InRange(model.Sens, model.RangeLow - 1e-9, model.RangeHigh + 1e-9);
            if (System.Math.Abs(System.Math.Log(model.Sens / 0.33)) <= 0.1) hits++;
            var practical = rec.Single(r => r.Kind == "practical");
            Assert.Contains(done, b => Evaluation.SameSens(b.Sens, practical.Sens)); // 建議使用一定是實際測過的值
            Assert.NotEmpty(practical.Explanation);
        }
        Assert.True(hits >= 3, $"hits {hits}");
    }

    [Fact]
    public void PracticalTier_PrefersOriginal_WhenEverythingIsEqual()
    {
        // 表現完全不受 sens 影響：建議使用應該是原始（或非常接近），不要叫人無故改
        var near = 0;
        for (var seed = 1; seed <= 5; seed++)
        {
            var ctx = OptimizationContext.Create(0.3, seed);
            var flat = new SimulatedPlayer(1, seed);
            var done = new List<CompletedBlock>();
            var i = 0;
            for (var s = OptStage.Baseline; s <= OptStage.Validation; s = Planner.After(s))
                foreach (var b in Planner.Next(s, ctx, done).Blocks)
                    done.Add(new CompletedBlock(s, b.Sens, i * 1.7, flat.Block(BlockBattery.Create(seed, i++), 1), b.BlindCode));
            var practical = Planner.Recommend(ctx, done).Single(r => r.Kind == "practical");
            if (System.Math.Abs(System.Math.Log(practical.Sens / 0.3)) <= 0.1) near++;
        }
        Assert.True(near >= 3, $"near {near}");
    }

    [Fact]
    public void PracticalTier_StillMoves_WhenOptimumIsClearlyDifferent()
    {
        var moved = 0;
        for (var seed = 1; seed <= 4; seed++)
        {
            var ctx = OptimizationContext.Create(0.3, seed);
            var done = PlannerUnitTests.RunStages(ctx, new SimulatedPlayer(0.4, seed * 3), OptStage.Validation);
            var practical = Planner.Recommend(ctx, done).Single(r => r.Kind == "practical");
            if (practical.Sens >= 0.34) moved++;
        }
        Assert.True(moved >= 3, $"moved {moved}");
    }

    [Fact]
    public void Tracking_VariesAcrossBlocks_AndMirrorKeepsDifficulty()
    {
        var variants = Enumerable.Range(0, 20).SelectMany(i =>
        {
            var b = BlockBattery.Create(10, i);
            return b.TrackingSeeds.Select((x, k) => (x, b.TrackingMirror[k]));
        }).Distinct().Count();
        Assert.True(variants >= 8, $"variants {variants}"); // 6 條路線 × 鏡像 = 12 種
        var p = TrackingPath.Generate(5);
        var m = p.Mirrored();
        for (var t = 0.0; t < p.DurationMs; t += 37)
        {
            Assert.Equal(-p.At(t).Yaw, m.At(t).Yaw, 12);
            Assert.Equal(p.At(t).Pitch, m.At(t).Pitch, 12);
            Assert.Equal(System.Math.Abs(p.YawVelocity(t)), System.Math.Abs(m.YawVelocity(t)), 9);
        }
    }
}

