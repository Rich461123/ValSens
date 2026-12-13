using ValSens.Core.Math;

namespace ValSens.Core.Analysis;

/// <summary>單一角度的統計列。</summary>
public sealed record FlickAngleRow(
    double AngleDeg, int N, double HitRate, double MeanRadialError, double MedianGain,
    double OverRate, double UnderRate, double MeanCorrections, double MedianTimeMs);

/// <summary>一組甩槍 trial 的完整統計（不含暖身與無效 trial）。</summary>
public sealed record FlickSummary(
    int N,
    double HitRate,
    ErrorSummary Radial,
    ErrorSummary Horizontal,
    ErrorSummary Vertical,
    ConfidenceInterval RadialMeanCi,
    double OverRate,
    double UnderRate,
    double MeanCorrections,
    double FirstTryRate,
    double MedianReactionMs,
    double MedianTotalMs,
    double MeanAccuracyScore,
    GainAnalysis Gain,
    /// <summary>Fitts 有效吞吐量（bits/s）：速度與準度的合成指標。</summary>
    ThroughputResult Throughput,
    IReadOnlyList<FlickAngleRow> ByAngle,
    IReadOnlyList<string> Insights)
{
    public static FlickSummary Create(IReadOnlyList<TrialMetrics> trials, string? movement = null)
    {
        movement ??= L.T("甩槍");
        var n = trials.Count;
        if (n == 0)
            return new FlickSummary(0, double.NaN, ErrorSummary.Empty, ErrorSummary.Empty, ErrorSummary.Empty,
                new ConfidenceInterval(double.NaN, double.NaN, double.NaN, 0.95), double.NaN, double.NaN, double.NaN,
                double.NaN, double.NaN, double.NaN, double.NaN, GainAnalysis.Insufficient(0), ThroughputResult.Empty, [], [L.T("尚無有效資料")]);

        var radial = trials.Select(t => t.RadialError).ToArray();
        var gain = GainModel.Fit(trials);
        var byAngle = trials
            .GroupBy(t => System.Math.Round(t.TargetDistance, t.TargetDistance < 5 ? 1 : 0))
            .OrderBy(g => g.Key)
            .Select(g => new FlickAngleRow(
                g.Key, g.Count(),
                g.Count(t => t.Hit) / (double)g.Count(),
                g.Average(t => t.RadialError),
                Statistics.Median(g.Select(t => t.PrimaryGain).Where(double.IsFinite).ToArray()),
                g.Count(t => t.Overshoot) / (double)g.Count(),
                g.Count(t => t.Undershoot) / (double)g.Count(),
                g.Average(t => (double)t.CorrectionCount),
                Statistics.Median(g.Select(t => t.TotalDurationMs).ToArray())))
            .ToList();

        var s = new FlickSummary(
            N: n,
            HitRate: trials.Count(t => t.Hit) / (double)n,
            Radial: Statistics.Summarize(radial),
            Horizontal: Statistics.Summarize(trials.Select(t => t.HorizontalError).ToArray()),
            Vertical: Statistics.Summarize(trials.Select(t => t.VerticalError).ToArray()),
            RadialMeanCi: Statistics.BootstrapCi(radial, Statistics.Mean),
            OverRate: trials.Count(t => t.Overshoot) / (double)n,
            UnderRate: trials.Count(t => t.Undershoot) / (double)n,
            MeanCorrections: trials.Average(t => (double)t.CorrectionCount),
            FirstTryRate: trials.Count(t => t.Hit && t.CorrectionCount == 0) / (double)n,
            MedianReactionMs: Statistics.Median(trials.Select(t => t.ReactionTimeMs).ToArray()),
            MedianTotalMs: Statistics.Median(trials.Select(t => t.TotalDurationMs).ToArray()),
            MeanAccuracyScore: trials.Average(t => t.AccuracyScore),
            Gain: gain,
            Throughput: ThroughputResult.Compute(trials),
            ByAngle: byAngle,
            Insights: []);
        return s with { Insights = BuildInsights(s, trials, movement) };
    }

    /// <summary>
    /// 以數據描述觀察結果。只描述現象，不據此單次 baseline 斷言靈敏度好壞：
    /// 是否該調整必須比較不同 sensitivity 的實測結果（Phase 5）。
    /// </summary>
    private static string Signed(double v, string fmt)
    {
        var text = System.Math.Abs(v).ToString(fmt, System.Globalization.CultureInfo.InvariantCulture);
        var zero = double.Parse(text, System.Globalization.CultureInfo.InvariantCulture) == 0;
        return (v < 0 && !zero ? "-" : "+") + text;
    }

    private static List<string> BuildInsights(FlickSummary s, IReadOnlyList<TrialMetrics> trials, string movement)
    {
        var list = new List<string>();
        var g = s.Gain;
        if (g.Sufficient)
        {
            if (g.BiasSignificant)
                list.Add(g.BiasAtReference > 0
                    ? L.F("第一段{0}整體偏長：在 {1:0.#}° 左右的目標平均超過 {2:0}%（統計上顯著）。", movement, g.ReferenceDistance, g.BiasAtReference * 100)
                    : L.F("第一段{0}整體偏短：在 {1:0.#}° 左右的目標平均不足 {2:0}%（統計上顯著）。", movement, g.ReferenceDistance, -g.BiasAtReference * 100));
            else
                list.Add(L.F("第一段{0}沒有顯著的整體偏長或偏短（平均偏差 {1}% ± {2:0}%）。", movement, Signed(g.BiasAtReference * 100, "0"), g.BiasSe * 196));

            if (g.RangeEffectSignificant && g.RangeEffectSlope < 0)
                list.Add(L.T("呈現「近距離甩過頭、遠距離甩不到」的距離效應。這是人類動作的普遍特性，不代表靈敏度有問題。"));
            else if (g.RangeEffectSignificant)
                list.Add(L.T("遠距離目標的移動相對偏長、近距離相對偏短（與一般距離效應相反）。"));
        }
        else list.Add(L.F("有效 trial 太少，無法分析{0}增益。", movement));

        if (s.Horizontal.Count > 0 && System.Math.Abs(s.Horizontal.Mean) > 2 * s.Horizontal.StdDev / System.Math.Sqrt(s.Horizontal.Count) && System.Math.Abs(s.Horizontal.Mean) > 0.1)
            list.Add(L.F("最終停點有固定的水平偏移：平均偏{0} {1:0.00}°。", (s.Horizontal.Mean > 0 ? L.T("右") : L.T("左")), System.Math.Abs(s.Horizontal.Mean)));
        if (s.Vertical.Count > 0 && System.Math.Abs(s.Vertical.Mean) > 2 * s.Vertical.StdDev / System.Math.Sqrt(s.Vertical.Count) && System.Math.Abs(s.Vertical.Mean) > 0.1)
            list.Add(L.F("最終停點有固定的垂直偏移：平均偏{0} {1:0.00}°。", (s.Vertical.Mean > 0 ? L.T("上") : L.T("下")), System.Math.Abs(s.Vertical.Mean)));

        var small = trials.Where(t => t.TargetDistance <= 10).ToList();
        var large = trials.Where(t => t.TargetDistance >= 45).ToList();
        if (small.Count >= 3 && large.Count >= 3)
        {
            var revSmall = small.Average(t => (double)t.AlongAxisReversals);
            var corrLarge = large.Average(t => (double)t.CorrectionCount);
            list.Add(L.F("10° 以內的小角度平均來回 {0:0.0} 次；45° 以上的大角度平均修正 {1:0.0} 次。", revSmall, corrLarge));
        }
        var click = ClickDriftSummary.Of(trials);
        if (click.Settled >= 5)
            list.Add(L.F("點擊瞬間準心中位偏移 {0:0.00}°（目標半徑的 {1:0}%，{2} 次點擊前已停下的樣本），其中 {3} 次因此偏出目標。", click.MedianDeg, click.MedianRatio * 100, click.Settled, click.PushedOut) +
                     (click.Noticeable ? L.T("偏移明顯：同樣的按鍵力道，靈敏度越高偏得越多，可以試著放輕按鍵力道。") : ""));
        if (SessionTrend.Of(trials.Select(t => t.AccuracyScore).ToList()).Describe() is { } trend) list.Add(trend);
        list.Add(L.T("以上為單一靈敏度的基準觀察；是否該調整，需在之後比較不同靈敏度的實測結果才能判斷。"));
        return list;
    }
}
