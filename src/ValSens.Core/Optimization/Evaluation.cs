using ValSens.Core.Analysis;
using ValSens.Core.Math;

namespace ValSens.Core.Optimization;

/// <summary>最佳化的階段。</summary>
public enum OptStage { Baseline, Coarse, Bracket, Fine, Validation, Done, Retest }

/// <summary>一個已完成的 block。Minutes = 距離整個最佳化開始的分鐘數（估計疲勞 / 熱身用）。</summary>
public sealed record CompletedBlock(OptStage Stage, double Sens, double Minutes, BlockData Data, string BlindCode = "");

/// <summary>某一靈敏度候選的彙總結果（合併該候選所有 block 的 trial）。</summary>
public sealed record CandidateResult(
    double Sens,
    int Blocks,
    int Trials,
    ModuleScores Scores,
    double Overall,
    ConfidenceInterval OverallCi,
    /// <summary>排序用分數 = Overall - 退步懲罰（任何模組比 baseline 差超過 10 分）。</summary>
    double RankScore,
    double Penalty,
    bool Dominated,
    double OverRate,
    double UnderRate,
    double MeanError,
    GainAnalysis Gain,
    double MicroReversals,
    double LargeAngleCorrections,
    double LargeAngleTimeMs,
    /// <summary>各 block 的總分（看 block 間的穩定性）。</summary>
    IReadOnlyList<double> BlockScores,
    /// <summary>適應與修正型態。Gain 只用適應後的資料擬合。</summary>
    MotorProfile Motor)
{
    /// <summary>點擊瞬間的準心偏移（甩槍 + 微調 + 小目標中點擊前已停下的 trial）。</summary>
    public ClickDriftSummary ClickDrift { get; init; } = ClickDriftSummary.Empty;
    /// <summary>
    /// 測試時間校正（分）：錨點分數隨時間顯著上升（熱身）或下降（疲勞）時，
    /// 依這個候選的平均測試時間把 Overall / CI / BlockScores 校正到同一時間點。0 = 沒有校正。
    /// </summary>
    public double TimeAdjust { get; init; }
    /// <summary>校正前的實測總分。</summary>
    public double RawOverall { get; init; } = double.NaN;
}

/// <summary>錨點（原始靈敏度）分數隨時間的線性趨勢；只有顯著時才用來校正。</summary>
public sealed record TimeTrend(double SlopePerMinute, double CenterMinutes)
{
    public static readonly TimeTrend None = new(0, 0);
    /// <summary>單一候選的校正上限（分）：避免少數錨點的雜訊造成過度校正。</summary>
    public const double MaxAdjust = 6;
    public bool Active => SlopePerMinute != 0;
    /// <summary>把在 minutes 時測得的分數校正到中心時間點。</summary>
    public double AdjustAt(double minutes) => System.Math.Clamp(-SlopePerMinute * (minutes - CenterMinutes), -MaxAdjust, MaxAdjust);
}

public static class Evaluation
{
    public const int BootstrapResamples = 400;
    /// <summary>任何模組比 baseline 退步超過此分數即開始扣分。</summary>
    public const double RegressionTolerance = 10;
    public const double RegressionPenaltyFactor = 0.5;

    public static CandidateResult Evaluate(double sens, IReadOnlyList<BlockData> blocks, ScoreReference reference, ScoreWeights w,
        ModuleScores? baseline = null, int seed = 12345, IReadOnlyList<double>? minutes = null, TimeTrend? trend = null)
    {
        trend ??= TimeTrend.None;
        var blockAdj = blocks.Select((_, i) => trend.Active && minutes != null && i < minutes.Count ? trend.AdjustAt(minutes[i]) : 0).ToList();
        var adj = blockAdj.Count > 0 ? blockAdj.Average() : 0;
        var merged = BlockData.Merge(blocks);
        var scores = Scoring.Score(merged, reference);
        var overall = scores.Overall(w);
        var boot = Bootstrap(merged, reference, w, seed);
        var penalty = baseline == null ? 0 : RegressionPenalty(scores, baseline);
        var targets = merged.Flick.Concat(merged.Precision).ToList();
        var large = merged.Flick.Where(t => t.TargetDistance >= 45).ToList();
        var motor = MotorProfile.Of(blocks);
        // 方向判斷用「適應後」的第一段：剛換靈敏度時的過頭 / 不足多半是不習慣，不代表靈敏度不合
        var gain = motor.Adapted.Count >= 6 ? GainModel.Fit(motor.Adapted) : GainModel.Fit(targets);
        var raw = overall;
        overall += adj;
        return new CandidateResult(
            sens, blocks.Count, merged.TrialCount, scores, overall,
            boot.Length == 0 ? new ConfidenceInterval(overall, double.NaN, double.NaN, 0.95)
                : new ConfidenceInterval(overall, Statistics.Percentile(boot, 0.025) + adj, Statistics.Percentile(boot, 0.975) + adj, 0.95),
            overall - penalty, penalty, false,
            targets.Count > 0 ? targets.Count(t => t.Overshoot) / (double)targets.Count : double.NaN,
            targets.Count > 0 ? targets.Count(t => t.Undershoot) / (double)targets.Count : double.NaN,
            targets.Count > 0 ? targets.Average(t => t.RadialError) : double.NaN,
            gain,
            merged.Micro.Count > 0 ? merged.Micro.Average(t => (double)t.AlongAxisReversals) : double.NaN,
            large.Count > 0 ? large.Average(t => (double)t.CorrectionCount) : double.NaN,
            large.Count > 0 ? Statistics.Median(large.Select(t => t.TotalDurationMs).ToArray()) : double.NaN,
            blocks.Select((b, i) => Scoring.Score(b, reference).Overall(w) + blockAdj[i]).ToList(),
            motor)
        {
            ClickDrift = ClickDriftSummary.Of(merged.Flick.Concat(merged.Micro).Concat(merged.Precision)),
            TimeAdjust = adj,
            RawOverall = raw,
        };
    }

    /// <summary>依 sens 分組評估所有候選，並標記被 Pareto 支配的候選。</summary>
    public static List<CandidateResult> EvaluateAll(IReadOnlyList<CompletedBlock> blocks, double sens0, ScoreWeights w, int seed = 12345)
    {
        var reference = ReferenceOf(blocks, sens0);
        var baseScores = Scoring.Score(BlockData.Merge(blocks.Where(b => SameSens(b.Sens, sens0)).Select(b => b.Data)), reference);
        var trend = TrendOf(blocks, sens0, reference, w);
        var list = blocks.GroupBy(b => System.Math.Round(b.Sens, 4)).OrderBy(g => g.Key)
            .Select(g => Evaluate(g.Key, g.Select(b => b.Data).ToList(), reference, w, SameSens(g.Key, sens0) ? null : baseScores, seed,
                g.Select(b => b.Minutes).ToList(), trend))
            .ToList();
        return list.Select(c => c with { Dominated = list.Any(o => !ReferenceEquals(o, c) && Dominates(o.Scores, c.Scores)) }).ToList();
    }

    /// <summary>
    /// 熱身 / 疲勞的時間趨勢：錨點（原始靈敏度，至少 3 組）分數對時間的斜率顯著（|斜率| &gt; 2 SE）才採用。
    /// 候選是在不同時間測的（粗搜在前、精搜在後），不校正的話，熱身會讓後測的候選佔便宜、疲勞則相反。
    /// 驗證階段的 ABBA 順序本身已抵銷時間效應，這裡的校正主要影響搜尋與排序。
    /// </summary>
    public static TimeTrend TrendOf(IReadOnlyList<CompletedBlock> blocks, double sens0, ScoreReference reference, ScoreWeights w)
    {
        var d = DriftAnalysis.Of(blocks, sens0, reference, w);
        if (!d.Significant || !double.IsFinite(d.SlopePerMinute) || blocks.Count == 0) return TimeTrend.None;
        return new TimeTrend(d.SlopePerMinute, blocks.Average(b => b.Minutes));
    }

    /// <summary>速度基準 = 原始靈敏度（錨點）所有 block 的吞吐量。</summary>
    public static ScoreReference ReferenceOf(IReadOnlyList<CompletedBlock> blocks, double sens0)
    {
        var baseBlocks = blocks.Where(b => SameSens(b.Sens, sens0)).Select(b => b.Data).ToList();
        return baseBlocks.Count == 0 ? ScoreReference.Neutral : Scoring.ReferenceFrom(BlockData.Merge(baseBlocks));
    }

    public static bool SameSens(double a, double b) => System.Math.Abs(a - b) < 5e-4;

    /// <summary>a 在每個模組都不差於 b，且至少一個模組明顯較好（&gt; 2 分）→ a 支配 b。</summary>
    public static bool Dominates(ModuleScores a, ModuleScores b)
    {
        var x = a.ToArray();
        var y = b.ToArray();
        var better = false;
        for (var i = 0; i < x.Length; i++)
        {
            if (!double.IsFinite(x[i]) || !double.IsFinite(y[i])) continue;
            if (x[i] < y[i] - 1e-9) return false;
            if (x[i] > y[i] + 2) better = true;
        }
        return better;
    }

    public static double RegressionPenalty(ModuleScores s, ModuleScores baseline)
    {
        var a = s.ToArray();
        var b = baseline.ToArray();
        double p = 0;
        for (var i = 0; i < a.Length; i++)
            if (double.IsFinite(a[i]) && double.IsFinite(b[i]) && b[i] - a[i] > RegressionTolerance)
                p += (b[i] - a[i] - RegressionTolerance) * RegressionPenaltyFactor;
        return p;
    }

    /// <summary>重抽 trial（各模組分開、甩槍依角度區間分層）後重新計分，得到總分的抽樣分布。</summary>
    public static double[] Bootstrap(BlockData d, ScoreReference r, ScoreWeights w, int seed, int resamples = BootstrapResamples)
    {
        if (d.TrialCount < 6) return [];
        var rng = new Random(seed);
        var res = new double[resamples];
        for (var k = 0; k < resamples; k++)
        {
            var s = new BlockData(
                Stratified(d.Flick, Scoring.FlickBand, rng), Stratified(d.Micro, Scoring.MicroBand, rng),
                Resample(d.Precision, rng), Resample(d.Tracking, rng));
            res[k] = Scoring.Score(s, r).Overall(w);
        }
        return res.Where(double.IsFinite).ToArray();
    }

    /// <summary>兩候選總分差（a - b）的 bootstrap 信賴區間。</summary>
    /// <param name="shift">加到差值上的固定量（例如兩者時間校正的差）。</param>
    public static ConfidenceInterval DifferenceCi(BlockData a, BlockData b, ScoreReference r, ScoreWeights w, int seed = 777, double shift = 0)
    {
        var est = Scoring.Score(a, r).Overall(w) - Scoring.Score(b, r).Overall(w) + shift;
        var ba = Bootstrap(a, r, w, seed);
        var bb = Bootstrap(b, r, w, seed + 1);
        var n = System.Math.Min(ba.Length, bb.Length);
        if (n == 0) return new ConfidenceInterval(est, double.NaN, double.NaN, 0.95);
        var diff = Enumerable.Range(0, n).Select(i => ba[i] - bb[i] + shift).ToArray();
        return new ConfidenceInterval(est, Statistics.Percentile(diff, 0.025), Statistics.Percentile(diff, 0.975), 0.95);
    }

    private static List<T> Resample<T>(IReadOnlyList<T> v, Random rng)
    {
        var list = new List<T>(v.Count);
        for (var i = 0; i < v.Count; i++) list.Add(v[rng.Next(v.Count)]);
        return list;
    }

    private static List<TrialMetrics> Stratified(IReadOnlyList<TrialMetrics> v, Func<TrialMetrics, double> band, Random rng)
        => v.GroupBy(band).SelectMany(g => Resample(g.ToList(), rng)).ToList();
}

/// <summary>疲勞 / 熱身：原始靈敏度（錨點）的 block 分數隨時間的變化。</summary>
public sealed record DriftAnalysis(int Anchors, double SlopePerMinute, double SlopeSe, bool Significant, double FirstScore, double LastScore, bool Fatigued)
{
    /// <summary>錨點分數比第一次下降超過此比例 → 建議休息或結束。</summary>
    public const double FatigueDrop = 0.15;

    public static DriftAnalysis Of(IReadOnlyList<CompletedBlock> blocks, double sens0, ScoreReference r, ScoreWeights w)
    {
        var anchors = blocks.Where(b => Evaluation.SameSens(b.Sens, sens0)).OrderBy(b => b.Minutes).ToList();
        var scores = anchors.Select(b => Scoring.Score(b.Data, r).Overall(w)).ToArray();
        if (anchors.Count < 2)
            return new DriftAnalysis(anchors.Count, double.NaN, double.NaN, false, scores.FirstOrDefault(double.NaN), scores.LastOrDefault(double.NaN), false);
        double slope = double.NaN, se = double.NaN;
        var sig = false;
        if (anchors.Count >= 3)
        {
            var fit = Statistics.LinearRegression(anchors.Select(b => b.Minutes).ToArray(), scores);
            slope = fit.Slope;
            se = fit.SlopeSe;
            sig = double.IsFinite(se) && se > 0 && System.Math.Abs(slope) > 2 * se;
        }
        var fatigued = scores[0] > 0 && scores[^1] < (1 - FatigueDrop) * scores[0];
        return new DriftAnalysis(anchors.Count, slope, se, sig, scores[0], scores[^1], fatigued);
    }
}

/// <summary>
/// 一維 Gaussian Process（RBF 核）。x = ln(sens / sens0)。
/// 觀測為「每個 block 的總分」，雜訊變異數由同一候選 block 間的差異估計。
/// </summary>
public sealed class GaussianProcess
{
    private readonly double[] _x;
    private readonly double[] _alpha;
    private readonly double[,] _l; // Cholesky 下三角
    private readonly double _mean, _signalVar, _length;

    public GaussianProcess(IReadOnlyList<double> x, IReadOnlyList<double> y, double length, double signalVar, double noiseVar)
    {
        var n = x.Count;
        _x = [.. x];
        _length = length;
        _signalVar = signalVar;
        _mean = y.Average();
        var k = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j < n; j++)
                k[i, j] = Kernel(x[i], x[j]) + (i == j ? noiseVar : 0);
        _l = Cholesky(k);
        var yc = y.Select(v => v - _mean).ToArray();
        _alpha = SolveUpper(_l, SolveLower(_l, yc));
    }

    private double Kernel(double a, double b) => _signalVar * System.Math.Exp(-(a - b) * (a - b) / (2 * _length * _length));

    public (double Mean, double Sd) Predict(double x)
    {
        var n = _x.Length;
        var ks = new double[n];
        for (var i = 0; i < n; i++) ks[i] = Kernel(x, _x[i]);
        var mean = _mean + ks.Select((v, i) => v * _alpha[i]).Sum();
        var v2 = SolveLower(_l, ks);
        var variance = System.Math.Max(1e-12, _signalVar - v2.Sum(e => e * e));
        return (mean, System.Math.Sqrt(variance));
    }

    /// <summary>Expected Improvement（最大化）。</summary>
    public double ExpectedImprovement(double x, double best, double xi = 0.5)
    {
        var (m, s) = Predict(x);
        if (s < 1e-9) return 0;
        var z = (m - best - xi) / s;
        return (m - best - xi) * NormalCdf(z) + s * NormalPdf(z);
    }

    public static double NormalPdf(double z) => System.Math.Exp(-z * z / 2) / System.Math.Sqrt(2 * System.Math.PI);

    /// <summary>標準常態 CDF（Abramowitz–Stegun 7.1.26，誤差 &lt; 1.5e-7）。</summary>
    public static double NormalCdf(double z)
    {
        var t = 1 / (1 + 0.3275911 * System.Math.Abs(z) / System.Math.Sqrt(2));
        var erf = 1 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * System.Math.Exp(-z * z / 2);
        return z >= 0 ? 0.5 * (1 + erf) : 0.5 * (1 - erf);
    }

    private static double[,] Cholesky(double[,] a)
    {
        var n = a.GetLength(0);
        var l = new double[n, n];
        for (var i = 0; i < n; i++)
            for (var j = 0; j <= i; j++)
            {
                var sum = a[i, j];
                for (var k = 0; k < j; k++) sum -= l[i, k] * l[j, k];
                l[i, j] = i == j ? System.Math.Sqrt(System.Math.Max(sum, 1e-10)) : sum / l[j, j];
            }
        return l;
    }

    private static double[] SolveLower(double[,] l, double[] b)
    {
        var n = b.Length;
        var x = new double[n];
        for (var i = 0; i < n; i++)
        {
            var s = b[i];
            for (var k = 0; k < i; k++) s -= l[i, k] * x[k];
            x[i] = s / l[i, i];
        }
        return x;
    }

    private static double[] SolveUpper(double[,] l, double[] b)
    {
        var n = b.Length;
        var x = new double[n];
        for (var i = n - 1; i >= 0; i--)
        {
            var s = b[i];
            for (var k = i + 1; k < n; k++) s -= l[k, i] * x[k];
            x[i] = s / l[i, i];
        }
        return x;
    }
}
