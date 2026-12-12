using ValSens.Core.Analysis;
using ValSens.Core.Math;
using ValSens.Core.Testing;

namespace ValSens.Core.Optimization;

/// <summary>
/// 總分權重（v0.7 重新評估後）：定位 50、微調 35、追蹤 15，計算時自動正規化。
/// 依據：在實際資料（18 組）中，「一致性」與甩槍分數相關 0.65、「修正效率」與甩槍相關 -0.56（只反映速度與準度的取捨，
/// 吞吐量已經包含），兩者再加權等於重複計分，所以改成只顯示、不計分。「精準」與甩槍同樣是定位動作、每組只有 8 發，
/// 單獨計分雜訊太大，改成與甩槍依發數合併為「定位」。VALORANT 以定位與微調為主、追蹤較少，權重依此分配。
/// </summary>
public sealed record ScoreWeights(double Flick = 50, double Micro = 35, double Tracking = 15)
{
    public double Total => Flick + Micro + Tracking;
}

/// <summary>各項 0–100 分。Flick = 定位（甩槍＋小目標依發數合併）。一致性 / 修正效率只供參考，不計入總分。</summary>
public sealed record ModuleScores(double Flick, double Micro, double Tracking)
{
    public static string[] Names => [L.T("定位"), L.T("微調"), L.T("追蹤")];

    /// <summary>參考用：第一段力道的一致性（增益殘差 SD，0.15 = 50 分）。</summary>
    public double Consistency { get; init; } = double.NaN;
    /// <summary>參考用：平均修正次數（1 次 = 50 分）。</summary>
    public double Correction { get; init; } = double.NaN;

    public double[] ToArray() => [Flick, Micro, Tracking];

    /// <summary>加權總分。缺資料（NaN）的項目不計入，權重重新正規化。</summary>
    public double Overall(ScoreWeights w)
    {
        double[] ws = [w.Flick, w.Micro, w.Tracking];
        var v = ToArray();
        double sum = 0, wsum = 0;
        for (var i = 0; i < v.Length; i++)
        {
            if (!double.IsFinite(v[i]) || ws[i] <= 0) continue;
            sum += v[i] * ws[i];
            wsum += ws[i];
        }
        return wsum > 0 ? sum / wsum : double.NaN;
    }
}

/// <summary>一個 block（或同一候選多個 block 合併）的原始測量結果。</summary>
public sealed record BlockData(
    IReadOnlyList<TrialMetrics> Flick,
    IReadOnlyList<TrialMetrics> Micro,
    IReadOnlyList<TrialMetrics> Precision,
    IReadOnlyList<TrackingMetrics> Tracking)
{
    public static readonly BlockData Empty = new([], [], [], []);

    public static BlockData Merge(IEnumerable<BlockData> blocks)
    {
        var list = blocks.ToList();
        return new BlockData(
            list.SelectMany(b => b.Flick).ToList(), list.SelectMany(b => b.Micro).ToList(),
            list.SelectMany(b => b.Precision).ToList(), list.SelectMany(b => b.Tracking).ToList());
    }

    public int TrialCount => Flick.Count + Micro.Count + Precision.Count + Tracking.Count;
}

/// <summary>速度分數的基準：使用者自己在原始靈敏度下的吞吐量（baseline 階段量得）。</summary>
public sealed record ScoreReference(double FlickThroughput, double MicroThroughput, double PrecisionThroughput)
{
    public static readonly ScoreReference Neutral = new(double.NaN, double.NaN, double.NaN);
}

/// <summary>
/// 把測量結果轉成 0–100 分。
/// 甩槍 / 微調 / 精準 = 50% 準確度（AccuracyScore 平均）+ 50% 速度×準度（吞吐量相對於自己 baseline，baseline = 50 分，上限 100）。
/// 因此刻意放慢求準只能拿到準確度那一半，速度不會單獨加分，也不會被忽略。
/// </summary>
public static class Scoring
{
    /// <summary>增益殘差 SD 為此值時，一致性 = 50 分。</summary>
    public const double ConsistencyHalfSd = 0.15;
    /// <summary>平均修正次數為此值時，修正效率 = 50 分。</summary>
    public const double CorrectionHalfCount = 1.0;

    public static double FlickBand(TrialMetrics t) => t.TargetDistance < 8 ? 0 : t.TargetDistance < 25 ? 1 : 2;
    public static double MicroBand(TrialMetrics t) => t.TargetDistance <= 0.5 ? 0 : t.TargetDistance <= 1.5 ? 1 : 2;
    public static double PrecisionBand(TrialMetrics t) => 0;

    public static ScoreReference ReferenceFrom(BlockData baseline) => new(
        ThroughputResult.Compute(baseline.Flick, FlickBand).Throughput,
        ThroughputResult.Compute(baseline.Micro, MicroBand).Throughput,
        ThroughputResult.Compute(baseline.Precision, PrecisionBand).Throughput);

    public static ModuleScores Score(BlockData d, ScoreReference r)
    {
        var aim = d.Flick.Concat(d.Precision).ToList();
        var all = aim.Concat(d.Micro).ToList();
        // 甩槍與小目標分開算（目標大小不同，吞吐量基準各自計算），再依發數合併
        var f = TargetScore(d.Flick, FlickBand, r.FlickThroughput);
        var p = TargetScore(d.Precision, PrecisionBand, r.PrecisionThroughput);
        var positioning = (double.IsFinite(f), double.IsFinite(p)) switch
        {
            (true, true) => (f * d.Flick.Count + p * d.Precision.Count) / (d.Flick.Count + d.Precision.Count),
            (true, false) => f,
            (false, true) => p,
            _ => double.NaN,
        };
        return new ModuleScores(positioning, TargetScore(d.Micro, MicroBand, r.MicroThroughput), TrackingScore(d.Tracking))
        {
            Consistency = aim.Count >= 4 ? HalfLife(GainResidualSd(aim), ConsistencyHalfSd) : double.NaN,
            Correction = all.Count > 0 ? HalfLife(all.Average(t => (double)t.CorrectionCount), CorrectionHalfCount) : double.NaN,
        };
    }

    /// <summary>100 × exp(-ln2 × (x / half)²)：x = 0 → 100，x = half → 50。</summary>
    public static double HalfLife(double x, double half) => double.IsFinite(x) ? 100 * System.Math.Exp(-System.Math.Log(2) * System.Math.Pow(x / half, 2)) : double.NaN;

    private static double TargetScore(IReadOnlyList<TrialMetrics> t, Func<TrialMetrics, double> band, double reference)
    {
        if (t.Count == 0) return double.NaN;
        var acc = t.Average(x => x.AccuracyScore);
        var tp = ThroughputResult.Compute(t, band).Throughput;
        if (!double.IsFinite(tp)) return acc;
        var speed = double.IsFinite(reference) && reference > 0 ? System.Math.Min(100, 50 * tp / reference) : 50;
        return 0.5 * acc + 0.5 * speed;
    }

    private static double TrackingScore(IReadOnlyList<TrackingMetrics> t)
    {
        var ok = t.Where(x => double.IsFinite(x.RmsError)).ToList();
        if (ok.Count == 0) return double.NaN;
        // 一半看貼住目標的時間比例，一半看 RMS 誤差（以目標半徑 0.9° 為 50 分）
        return ok.Average(x => 50 * x.OnTargetFraction + 0.5 * HalfLife(x.RmsError, 0.9));
    }

    /// <summary>主移動增益在扣除距離效應（g ~ a + b·ln D）後的殘差標準差：反映每次出手力道的一致性。</summary>
    public static double GainResidualSd(IReadOnlyList<TrialMetrics> trials)
    {
        var v = trials.Where(t => double.IsFinite(t.PrimaryGain) && t.TargetDistance > 0).ToList();
        if (v.Count < 4) return double.NaN;
        var x = v.Select(t => System.Math.Log(t.TargetDistance)).ToArray();
        var y = v.Select(t => t.PrimaryGain).ToArray();
        if (x.Max() - x.Min() < 1e-9) return Statistics.StdDev(y);
        var fit = Statistics.LinearRegression(x, y);
        var res = v.Select((t, i) => y[i] - (fit.Intercept + fit.Slope * x[i])).ToArray();
        return System.Math.Sqrt(res.Sum(e => e * e) / System.Math.Max(1, res.Length - 2));
    }
}

/// <summary>
/// 最佳化用的短版測驗組（約 90 秒）：甩槍 3 暖身 + 18、微調 12、精準 8、追蹤 2 段 × 6 秒。
/// 目標集合只由 runSeed 決定 → 所有候選看到完全相同的目標；順序由 blockSeed 打亂，避免背下序列。
/// </summary>
public sealed record BlockBattery(
    IReadOnlyList<TargetSpec> FlickWarmup,
    IReadOnlyList<TargetSpec> Flick,
    IReadOnlyList<TargetSpec> Micro,
    IReadOnlyList<TargetSpec> Precision,
    IReadOnlyList<int> TrackingSeeds)
{
    /// <summary>每段追蹤是否左右鏡像（與 TrackingSeeds 對應）。</summary>
    public IReadOnlyList<bool> TrackingMirror { get; init; } = [];

    /// <summary>每次最佳化的追蹤路線池大小：每組從中抽 2 條，再隨機鏡像。</summary>
    public const int TrackingPoolSize = 6;

    public static readonly IReadOnlyList<double> PrecisionAngles = [4, 6, 10, 12];
    public const double TrackingDurationMs = 6000;

    public int MeasuredCount => Flick.Count + Micro.Count + Precision.Count + TrackingSeeds.Count;

    public static BlockBattery Create(int runSeed, int blockSeed)
    {
        var flick = TargetPlan.Create(runSeed, new TargetPlanOptions(FlickPlan.StandardAngles, 2, FlickPlan.WarmupAngles, _ => FlickPlan.DefaultRadiusDeg));
        var micro = TargetPlan.Create(runSeed + 1, new TargetPlanOptions(MicroPlan.StandardAngles, 2, [], MicroPlan.RadiusFor, DirectionMode.Any));
        var prec = TargetPlan.Create(runSeed + 2, new TargetPlanOptions(PrecisionAngles, 2, [], _ => PrecisionPlan.RadiusDeg));
        var rng = new Random(blockSeed);
        // 路線池由 runSeed 決定（所有候選共用同一池）；每組抽 2 條不同的、各自隨機鏡像
        var pool = Enumerable.Range(0, TrackingPoolSize).Select(i => unchecked(runSeed * 31 + 7 + i * 4)).ToList();
        var a = rng.Next(pool.Count);
        var b = (a + 1 + rng.Next(pool.Count - 1)) % pool.Count;
        int[] tracking = [pool[a], pool[b]];
        bool[] mirror = [rng.Next(2) == 0, rng.Next(2) == 0];
        return new BlockBattery(
            Reindex(flick.Where(s => s.IsWarmup)),
            Reindex(Shuffle(flick.Where(s => !s.IsWarmup), rng)),
            Reindex(Shuffle(micro, rng)),
            Reindex(Shuffle(prec, rng)),
            tracking) { TrackingMirror = mirror };
    }

    private static List<TargetSpec> Shuffle(IEnumerable<TargetSpec> items, Random rng)
    {
        var list = items.ToList();
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }

    private static List<TargetSpec> Reindex(IEnumerable<TargetSpec> items) => items.Select((s, i) => s with { Index = i }).ToList();
}
