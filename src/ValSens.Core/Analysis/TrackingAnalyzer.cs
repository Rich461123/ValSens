using ValSens.Core.Input;
using ValSens.Core.Math;
using ValSens.Core.Testing;

namespace ValSens.Core.Analysis;

/// <summary>單次追蹤 trial 的指標。誤差 = 準心 - 目標（度）。</summary>
public sealed record TrackingMetrics(
    int Samples,
    /// <summary>平均徑向誤差。</summary>
    double MeanError,
    double RmsError,
    double MeanAbsYawError,
    double MeanAbsPitchError,
    /// <summary>準心在目標半徑內的時間比例。</summary>
    double OnTargetFraction,
    /// <summary>準心速度相對目標速度的延遲（毫秒；正 = 落後）。</summary>
    double LagMs,
    /// <summary>準心水平速度 ÷ 目標水平速度（扣除延遲後的回歸斜率；1 = 跟得剛好）。</summary>
    double VelocityGain,
    /// <summary>沿目標移動方向的平均誤差（正 = 超前、負 = 落後），反映系統性偏差。</summary>
    double LeadBias,
    /// <summary>水平誤差的標準差，反映隨機抖動。</summary>
    double YawErrorSd,
    /// <summary>目標換向後 300 ms 內，準心沿舊方向衝過頭的平均最大量（度）。</summary>
    double ReversalOvershoot);

public static class TrackingAnalyzer
{
    /// <summary>目標開始移動後略過的時間（反應期，不計入）。</summary>
    public const double SkipMs = 300;
    public const double MaxLagMs = 300;

    public static TrackingMetrics Analyze(IReadOnlyList<RawMouseEvent> events, double sens, long startUs, long endUs,
        TrackingPath path, double radiusDeg)
    {
        var tr = AngleTrajectory.Build(events, sens, startUs, endUs);
        var from = path.LeadInMs + SkipMs;
        var idx = Enumerable.Range(0, tr.Length).Where(i => tr.T[i] >= from && tr.T[i] <= path.DurationMs).ToArray();
        if (idx.Length < 100)
            return new TrackingMetrics(idx.Length, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);

        var ey = new double[idx.Length];
        var ep = new double[idx.Length];
        var er = new double[idx.Length];
        var leads = new List<double>();
        var on = 0;
        for (var k = 0; k < idx.Length; k++)
        {
            var i = idx[k];
            var (py, pp) = path.At(tr.T[i]);
            ey[k] = tr.Yaw[i] - py;
            ep[k] = tr.Pitch[i] - pp;
            er[k] = System.Math.Sqrt(ey[k] * ey[k] + ep[k] * ep[k]);
            if (er[k] <= radiusDeg) on++;
            var tv = path.YawVelocity(tr.T[i]);
            if (System.Math.Abs(tv) > 3) leads.Add(ey[k] * System.Math.Sign(tv));
        }

        // 延遲：找使準心速度與（延遲後的）目標速度誤差平方和最小的 lag
        double bestLag = 0, bestSse = double.MaxValue;
        for (var lag = 0.0; lag <= MaxLagMs; lag += 2)
        {
            double sse = 0;
            foreach (var i in idx)
            {
                var d = tr.VYaw[i] - path.YawVelocity(tr.T[i] - lag);
                sse += d * d;
            }
            if (sse < bestSse)
            {
                bestSse = sse;
                bestLag = lag;
            }
        }
        var xs = idx.Select(i => path.YawVelocity(tr.T[i] - bestLag)).ToArray();
        var ys = idx.Select(i => tr.VYaw[i]).ToArray();
        var gain = ThroughOriginSlope(xs, ys);

        return new TrackingMetrics(
            idx.Length,
            er.Average(),
            System.Math.Sqrt(er.Average(x => x * x)),
            ey.Average(System.Math.Abs),
            ep.Average(System.Math.Abs),
            on / (double)idx.Length,
            bestLag,
            gain,
            leads.Count > 0 ? leads.Average() : double.NaN,
            Statistics.StdDev(ey),
            ReversalOvershootOf(tr, path, from));
    }

    private static double ThroughOriginSlope(double[] x, double[] y)
    {
        double sxy = 0, sxx = 0;
        for (var i = 0; i < x.Length; i++)
        {
            sxy += x[i] * y[i];
            sxx += x[i] * x[i];
        }
        return sxx > 0 ? sxy / sxx : double.NaN;
    }

    /// <summary>
    /// 目標從明確移動（|v| &gt; 5°/s）變成停下或換向時，準心在接下來 300 ms 內沿「舊方向」超出目標的最大量，取平均。
    /// 以 5 ms 取樣；速度斜坡每 5 ms 最多變化約 2.5°/s，因此「|v| &lt; 2」的判定不會被跳過。
    /// </summary>
    private static double ReversalOvershootOf(AngleTrajectory tr, TrackingPath path, double fromMs)
    {
        var amounts = new List<double>();
        var lastDir = 0;
        for (var t = fromMs; t < path.DurationMs - 300; t += 5)
        {
            var v = path.YawVelocity(t);
            if (System.Math.Abs(v) > 5)
            {
                var d = System.Math.Sign(v);
                if (lastDir == 0 || d == lastDir)
                {
                    lastDir = d;
                    continue;
                }
            }
            else if (lastDir == 0 || System.Math.Abs(v) >= 2) continue;

            // 換向或急停：量測準心沿舊方向超出目標多少
            double max = 0;
            for (var u = t; u < t + 300; u += 2)
            {
                var i = (int)System.Math.Round(u / AngleTrajectory.GridMs);
                if (i >= tr.Length) break;
                max = System.Math.Max(max, (tr.Yaw[i] - path.At(u).Yaw) * lastDir);
            }
            amounts.Add(max);
            lastDir = 0;
        }
        return amounts.Count > 0 ? amounts.Average() : double.NaN;
    }
}

/// <summary>多次追蹤 trial 的彙總。</summary>
public sealed record TrackingSummary(
    int N, double MeanError, double RmsError, double OnTargetFraction, double LagMs, double VelocityGain,
    double LeadBias, double YawErrorSd, double ReversalOvershoot, ConfidenceInterval RmsCi, IReadOnlyList<string> Insights)
{
    public static TrackingSummary Create(IReadOnlyList<TrackingMetrics> trials)
    {
        var t = trials.Where(x => x.Samples >= 100).ToList();
        if (t.Count == 0)
            return new TrackingSummary(0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
                new ConfidenceInterval(double.NaN, double.NaN, double.NaN, 0.95), [L.T("尚無有效資料")]);
        var rms = t.Select(x => x.RmsError).ToArray();
        var s = new TrackingSummary(t.Count, t.Average(x => x.MeanError), rms.Average(), t.Average(x => x.OnTargetFraction),
            Statistics.Median(t.Select(x => x.LagMs).ToArray()), t.Average(x => x.VelocityGain), t.Average(x => x.LeadBias),
            t.Average(x => x.YawErrorSd), t.Where(x => double.IsFinite(x.ReversalOvershoot)).Select(x => x.ReversalOvershoot).DefaultIfEmpty(double.NaN).Average(),
            Statistics.BootstrapCi(rms, Statistics.Mean), []);
        var ins = new List<string>
        {
            L.F("準心平均落後目標約 {0:0} ms（人類視覺追蹤通常 100–200 ms）。", s.LagMs),
            s.VelocityGain switch
            {
                > 1.08 => L.F("準心速度平均是目標的 {0:0.00} 倍：傾向跟過頭再拉回。", s.VelocityGain),
                < 0.92 => L.F("準心速度平均只有目標的 {0:0.00} 倍：傾向跟不上。", s.VelocityGain),
                _ => L.F("準心速度與目標相近（{0:0.00} 倍）。", s.VelocityGain),
            },
            double.IsFinite(s.ReversalOvershoot) ? L.F("目標換向或急停時，準心平均沿原方向衝過頭 {0:0.00}°。", s.ReversalOvershoot) : L.T("這幾段沒有可分析的換向。"),
            L.T("以上為單一靈敏度的基準觀察；是否該調整，需在之後比較不同靈敏度的實測結果才能判斷。"),
        };
        return s with { Insights = ins };
    }
}
