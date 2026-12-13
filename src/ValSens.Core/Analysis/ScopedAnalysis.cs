using System.Globalization;
using ValSens.Core.Math;
using ValSens.Core.Optimization;
using ValSens.Core.Testing;

namespace ValSens.Core.Analysis;

/// <summary>
/// 使用者在 VALORANT 練習場實際量到的轉一圈距離（同一組 DPI / 靈敏度 / 開鏡倍率）。
/// 官方沒有公布開鏡時的換算公式，所以不套用網路上的公式，改用實測的「腰射 ÷ 開鏡」比值：
/// 開鏡時每 count 的角度 = 腰射每 count 的角度 × K × 開鏡倍率，K = (腰射 cm ÷ 開鏡 cm) ÷ 量測時的倍率。
/// 兩次量測用同一把尺、同一個滑鼠，尺量與 DPI 的誤差大部分會在比值中抵消。
/// </summary>
public sealed record ScopedCalibration(double HipCm, double ScopedCm, double Multiplier)
{
    /// <summary>開鏡 / 腰射 每 count 角度的比值，在倍率 = 1 時的值。</summary>
    public double K => HipCm / (ScopedCm * Multiplier);

    /// <summary>數值是否合理：都為正，且開鏡時每 count 的角度在腰射的 5%–200% 之間。</summary>
    public bool IsPlausible => HipCm > 0 && ScopedCm > 0 && Multiplier > 0 && HipCm / ScopedCm is >= 0.05 and <= 2;

    /// <summary>實測腰射距離與理論值的相對誤差（理論值 = 360 ÷ (0.07 × sens) ÷ DPI × 2.54）。用來判斷尺量是否可靠。</summary>
    public double HipError(double dpi, double sens) => HipCm / SensitivityModel.CmPer360(dpi, sens) - 1;
}

/// <summary>開鏡換算。只依賴實測的 K，不假設遊戲內部的公式。</summary>
public static class ScopedModel
{
    /// <summary>Operator 第一段開鏡的放大倍數（遊戲內武器資訊標示 2.5x）。只用於畫面顯示，不參與換算。</summary>
    public const double OperatorZoom = 2.5;

    /// <summary>測試場景中「等效腰射靈敏度」：讓本工具以腰射公式（0.07° × sens）重現開鏡時每 count 的角度。</summary>
    public static double EffectiveSens(double sens, double k, double multiplier) => sens * k * multiplier;

    /// <summary>開鏡時轉一圈的距離（cm）。</summary>
    public static double ScopedCmPer360(double dpi, double sens, double k, double multiplier)
        => SensitivityModel.CmPer360(dpi, sens) / (k * multiplier);

    /// <summary>要在這組 DPI × 靈敏度下得到指定的開鏡轉圈距離，需要的開鏡倍率（取到 0.001，VALORANT 可輸入的精度）。</summary>
    public static double MultiplierFor(double scopedCmPer360, double dpi, double sens, double k)
        => System.Math.Round(SensitivityModel.CmPer360(dpi, sens) / (scopedCmPer360 * k), 3);

    /// <summary>
    /// 參考值：讓準心附近的畫面移動速度與腰射相同的倍率（每 count 的角度縮小為 1 / 放大倍數）。
    /// 只是參考；社群各種「1:1」換算方式結果不同，本工具以測試表現為準。
    /// </summary>
    public static double ZoomMatchMultiplier(double k, double zoom = OperatorZoom) => System.Math.Round(1 / (zoom * k), 3);

    /// <summary>開鏡畫面的垂直 FOV（度）：放大倍數以 tan(FOV/2) 的比值計算。</summary>
    public static double ZoomedVfov(double vfovDeg, double zoom)
        => System.Math.Atan(System.Math.Tan(vfovDeg * System.Math.PI / 360) / zoom) * 360 / System.Math.PI;
}

/// <summary>開鏡甩槍的測試排程：五個候選倍率（相對於目前倍率），每個候選兩組，順序為隨機排列 + 反向（ABCDE EDCBA），抵銷熱身與疲勞。</summary>
public static class ScopedPlan
{
    /// <summary>候選倍率相對於目前倍率的比例（對數上大致等距）。</summary>
    public static readonly IReadOnlyList<double> Ratios = [0.7, 0.84, 1.0, 1.19, 1.42];
    public static readonly IReadOnlyList<double> Angles = [2, 4, 6, 9, 13, 18];
    public const double RadiusDeg = 0.6;
    public const int WarmupPerSet = 2;

    /// <summary>每組的候選索引（Ratios 的索引）。</summary>
    public static IReadOnlyList<int> SetOrder(int seed)
    {
        var rng = new Random(seed);
        var order = Enumerable.Range(0, Ratios.Count).OrderBy(_ => rng.Next()).ToList();
        return [.. order, .. Enumerable.Reverse(order)];
    }

    /// <summary>一組的目標：每組角度相同（公平比較），順序依組別打亂；前面加兩題暖身（換倍率後先適應）。</summary>
    public static IReadOnlyList<TargetSpec> SetTargets(int seed, int set)
    {
        var plan = TargetPlan.Create(seed, new TargetPlanOptions(Angles, 1, [5, 10], _ => RadiusDeg, MaxElevationDeg: 3));
        var warm = plan.Where(p => p.IsWarmup).ToList();
        var rng = new Random(seed ^ (set * 7919 + 1));
        var measured = plan.Where(p => !p.IsWarmup).OrderBy(_ => rng.Next()).ToList();
        return [.. warm.Concat(measured).Select((p, i) => p with { Index = i })];
    }

    /// <summary>候選倍率（取到 0.001）。</summary>
    public static double Multiplier(double current, int index) => System.Math.Max(0.01, System.Math.Round(current * Ratios[index], 3));

    public static int MeasuredPerSet => Angles.Count;
    public static int Sets => Ratios.Count * 2;
}

/// <summary>開鏡甩槍的一題（逾時算 0 分）。</summary>
public sealed record ScopedTrial(int Candidate, TrialMetrics Metrics, bool TimedOut);

/// <summary>一個候選倍率的結果。</summary>
public sealed record ScopedCandidate(double Ratio, double Multiplier, double ScopedCm, int N, double Score, double Se, double Accuracy, double MedianMs, double HitRate, double ClickDrift);

/// <summary>
/// 開鏡甩槍的結果與推薦。每題分數 = 0.5 × 準度分數 + 0.5 × 速度分數（用時等於全部中位數時 50 分）；
/// 最佳候選比目前倍率高出 2 個標準誤以上才建議更改，否則維持目前倍率。
/// 推薦值保存為「開鏡轉一圈的距離」（實際手感），換算到任何腰射靈敏度時，開鏡倍率都會跟著換算。
/// </summary>
public sealed record ScopedResult(double Dpi, double Sens0, double Multiplier0, ScopedCalibration Calibration,
    IReadOnlyList<ScopedCandidate> Candidates, int BestIndex, double? ModelRatio, double RecommendedRatio, bool Changed, double Diff, double DiffSe)
{
    public const int CurrentIndex = 2;
    public double K => Calibration.K;

    /// <summary>推薦的開鏡轉一圈距離（cm）：與腰射靈敏度無關的實際手感。</summary>
    public double RecommendedScopedCm => ScopedModel.ScopedCmPer360(Dpi, Sens0, K, Multiplier0 * RecommendedRatio);

    /// <summary>在指定的 DPI × 腰射靈敏度下，維持推薦開鏡手感所需的倍率。</summary>
    public double MultiplierAt(double dpi, double sens) => ScopedModel.MultiplierFor(RecommendedScopedCm, dpi, sens, K);

    public static ScopedResult? Compute(double dpi, double sens0, double multiplier0, ScopedCalibration cal, IReadOnlyList<ScopedTrial> trials)
    {
        if (trials.Count == 0 || !cal.IsPlausible) return null;
        var times = trials.Where(t => !t.TimedOut).Select(t => t.Metrics.TotalDurationMs).Where(double.IsFinite).ToArray();
        if (times.Length == 0) return null;
        var medianAll = Statistics.Median(times);
        double TrialScore(ScopedTrial t) => t.TimedOut ? 0 : 0.5 * t.Metrics.AccuracyScore + 0.5 * Scoring.HalfLife(t.Metrics.TotalDurationMs, medianAll);

        var candidates = new List<ScopedCandidate>();
        for (var i = 0; i < ScopedPlan.Ratios.Count; i++)
        {
            var ratio = ScopedPlan.Ratios[i];
            var mult = ScopedPlan.Multiplier(multiplier0, i);
            var g = trials.Where(t => t.Candidate == i).ToList();
            var s = g.Select(TrialScore).ToArray();
            var ok = g.Where(t => !t.TimedOut).ToList();
            var drift = ok.Select(t => t.Metrics.ClickDriftDeg).Where(double.IsFinite).ToArray();
            candidates.Add(new ScopedCandidate(ratio, mult, ScopedModel.ScopedCmPer360(dpi, sens0, cal.K, mult), g.Count,
                s.Length == 0 ? double.NaN : s.Average(),
                s.Length < 2 ? double.NaN : Statistics.StdDev(s) / System.Math.Sqrt(s.Length),
                ok.Count == 0 ? double.NaN : ok.Average(t => t.Metrics.AccuracyScore),
                ok.Count == 0 ? double.NaN : Statistics.Median(ok.Select(t => t.Metrics.TotalDurationMs).ToArray()),
                g.Count == 0 ? double.NaN : g.Count(t => !t.TimedOut && t.Metrics.Hit) / (double)g.Count,
                drift.Length == 0 ? double.NaN : Statistics.Median(drift)));
        }
        var valid = candidates.Select((c, i) => (c, i)).Where(x => x.c.N >= 3 && double.IsFinite(x.c.Score)).ToList();
        if (valid.Count == 0) return null;
        var best = valid.MaxBy(x => x.c.Score).i;
        var cur = candidates[CurrentIndex];
        var model = ModelPeak(valid.Select(x => x.c).ToList());

        double diff = double.NaN, se = double.NaN;
        var changed = false;
        var recommended = 1.0;
        if (best != CurrentIndex && cur.N >= 3 && double.IsFinite(cur.Score))
        {
            diff = candidates[best].Score - cur.Score;
            se = System.Math.Sqrt(Sq(candidates[best].Se) + Sq(cur.Se));
            changed = double.IsFinite(se) && diff > 2 * se;
            if (changed)
            {
                recommended = candidates[best].Ratio;
                // 曲線的頂點落在最佳候選與相鄰候選之間時，取頂點（比只取測過的點更接近真正的最佳值）
                if (model is { } m)
                {
                    var lo = candidates[System.Math.Max(0, best - 1)].Ratio;
                    var hi = candidates[System.Math.Min(candidates.Count - 1, best + 1)].Ratio;
                    if (m >= lo && m <= hi) recommended = m;
                }
            }
        }
        else if (best == CurrentIndex) diff = 0;
        return new ScopedResult(dpi, sens0, multiplier0, cal, candidates, best, model, recommended, changed, diff, se);
    }

    private static double Sq(double x) => double.IsFinite(x) ? x * x : double.NaN;

    /// <summary>以 log(比例) 對分數做加權二次擬合；開口向下且頂點在測試範圍內時回傳頂點的比例。</summary>
    public static double? ModelPeak(IReadOnlyList<ScopedCandidate> c)
    {
        if (c.Count < 4) return null;
        double s0 = 0, s1 = 0, s2 = 0, s3 = 0, s4 = 0, t0 = 0, t1 = 0, t2 = 0;
        foreach (var x in c)
        {
            var u = System.Math.Log(x.Ratio);
            var w = (double)x.N;
            s0 += w; s1 += w * u; s2 += w * u * u; s3 += w * u * u * u; s4 += w * u * u * u * u;
            t0 += w * x.Score; t1 += w * u * x.Score; t2 += w * u * u * x.Score;
        }
        // 解 [s4 s3 s2; s3 s2 s1; s2 s1 s0] [a b c]ᵀ = [t2 t1 t0]ᵀ（克拉瑪公式）
        static double Det(double a, double b, double cc, double d, double e, double f, double g, double h, double i)
            => a * (e * i - f * h) - b * (d * i - f * g) + cc * (d * h - e * g);
        var det = Det(s4, s3, s2, s3, s2, s1, s2, s1, s0);
        if (System.Math.Abs(det) < 1e-12) return null;
        var a = Det(t2, s3, s2, t1, s2, s1, t0, s1, s0) / det;
        var b = Det(s4, t2, s2, s3, t1, s1, s2, t0, s0) / det;
        if (a >= 0) return null;
        var peak = System.Math.Exp(-b / (2 * a));
        return peak >= c.Min(x => x.Ratio) && peak <= c.Max(x => x.Ratio) ? peak : null;
    }

    /// <summary>結果頁的摘要。sensNow：目前（或建議）的腰射靈敏度，用來換算要輸入遊戲的倍率。</summary>
    public ScenarioSummary Summary(double dpiNow, double sensNow)
    {
        static string F(double v, string fmt) => double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "—";
        var multNow = MultiplierAt(dpiNow, sensNow);
        var b = Candidates[BestIndex];
        List<ScenarioStat> cards =
        [
            new(L.T("建議開鏡倍率"), F(multNow, "0.###"),
                Changed ? L.F("目前 {0:0.###}；開鏡轉一圈 {1:0.0} cm", Multiplier0, RecommendedScopedCm) : L.F("維持目前倍率；開鏡轉一圈 {0:0.0} cm", RecommendedScopedCm)),
            new(L.T("表現最佳的候選"), F(b.Multiplier, "0.###"), L.F("分數 {0:0.0}（目前倍率 {1:0.0}）", b.Score, Candidates[CurrentIndex].Score)),
            new(L.T("差異"), double.IsFinite(Diff) ? Signs(Diff) : "—",
                double.IsFinite(DiffSe) ? L.F("標準誤 {0:0.0}；超過 2 倍才建議更改", DiffSe) : L.T("目前倍率就是最佳")),
            new(L.T("開鏡 / 腰射"), F(K * Multiplier0, "0.000") + "×",
                L.F("依你的實測：開鏡時每 count 轉的角度是腰射的 {0:0.000} 倍", K * Multiplier0)),
        ];
        var details = new List<(string, string)>();
        foreach (var c in Candidates)
            details.Add((L.F("倍率 {0:0.###}（{1:0.0} cm）", c.Multiplier, c.ScopedCm),
                L.F("{0} ± {1} 分 · {2} ms · 命中 {3}%", F(c.Score, "0.0"), F(c.Se, "0.0"), F(c.MedianMs, "0"), F(c.HitRate * 100, "0"))));
        details.Add((L.T("參考：畫面同速倍率"), F(ScopedModel.ZoomMatchMultiplier(K), "0.###")));
        var hipErr = Calibration.HipError(Dpi, Sens0);
        details.Add((L.T("腰射實測與理論差"), double.IsFinite(hipErr) ? Signs(hipErr * 100) + "%" : "—"));
        var notes = new List<string>();
        if (Changed)
            notes.Add(L.F("倍率 {0:0.###} 的表現明顯比目前的 {1:0.###} 好（高出 {2:0.0} 分，標準誤 {3:0.0}）。", b.Multiplier, Multiplier0, Diff, DiffSe));
        else if (BestIndex != CurrentIndex)
            notes.Add(L.F("倍率 {0:0.###} 分數略高，但差異在誤差範圍內，維持目前的 {1:0.###}。", b.Multiplier, Multiplier0));
        else notes.Add(L.T("目前的開鏡倍率在測試的五個候選中表現最好。"));
        if (Changed && (BestIndex == 0 || BestIndex == Candidates.Count - 1))
            notes.Add(L.T("最佳候選在測試範圍的邊緣，真正的最佳值可能更遠；套用後可以再測一次。"));
        if (System.Math.Abs(sensNow - Sens0) > 1e-9)
            notes.Add(L.F("你的腰射靈敏度從 {0:0.###} 改為 {1:0.###}，開鏡倍率已依「開鏡轉一圈的距離」換算，維持相同的開鏡手感。", Sens0, sensNow));
        if (System.Math.Abs(hipErr) > 0.1)
            notes.Add(L.F("腰射的實測距離與理論值差 {0:0}%，尺量可能不準；建議重新量測後再測一次。", hipErr * 100));
        notes.Add(L.T("開鏡換算來自你在遊戲中的實測，不是官方公式；改了開鏡設定或 DPI 請重新量測。"));
        return new ScenarioSummary(cards, details, notes);
    }

    private static string Signs(double v)
    {
        var text = System.Math.Abs(v).ToString("0.0", CultureInfo.InvariantCulture);
        return (v < 0 && text != "0.0" ? "-" : "+") + text;
    }
}
