using ValSens.Core.Math;

namespace ValSens.Core.Analysis;

/// <summary>A↔B 來回測試的一次移動。Side：0 = 往 A（左），1 = 往 B（右）。Rep：該方向的第幾次（從 0 起）。</summary>
public sealed record RepeatedMove(double DistanceDeg, int Side, int Rep, TrialMetrics Metrics);

/// <summary>單一方向（同一個目標）的落點統計。</summary>
public sealed record RepeatedSideStats(
    int Side, int N,
    /// <summary>沿移動方向的平均最終誤差（正 = 停在目標之後、負 = 停在目標之前）。</summary>
    double MeanAlongError,
    double SdHorizontal,
    double SdVertical,
    /// <summary>沿移動方向誤差隨重複次數的變化（度/次）；顯著時代表手感在測試中漂移。</summary>
    double DriftPerRep,
    double DriftSe);

/// <summary>某一距離的 A↔B 彙總。</summary>
public sealed record RepeatedSummary(
    double DistanceDeg, int N, double HitRate, double MeanRadialError,
    /// <summary>兩側合併的落點標準差（度，水平與垂直合成）：反映重複同一動作的一致性。</summary>
    double EndpointSd,
    double MedianGain,
    /// <summary>第一段甩槍增益的標準差：越小代表每次出手的力道越一致。</summary>
    double GainSd,
    double MeanCorrections,
    double MedianTimeMs,
    IReadOnlyList<RepeatedSideStats> Sides,
    bool DriftSignificant,
    /// <summary>Fitts 有效吞吐量（bits/s）。</summary>
    double Throughput)
{
    public static RepeatedSummary Create(double distanceDeg, IReadOnlyList<RepeatedMove> moves)
    {
        var m = moves.Where(x => System.Math.Abs(x.DistanceDeg - distanceDeg) < 1e-6).ToList();
        if (m.Count == 0)
            return new RepeatedSummary(distanceDeg, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, [], false, double.NaN);

        var sides = m.GroupBy(x => x.Side).OrderBy(g => g.Key).Select(g =>
        {
            var list = g.OrderBy(x => x.Rep).ToList();
            var along = list.Select(x => x.Metrics.HorizontalError * System.Math.Sign(x.Metrics.TargetYaw)).ToArray();
            double drift = double.NaN, se = double.NaN;
            if (list.Count >= 3)
            {
                var fit = Statistics.LinearRegression(list.Select(x => (double)x.Rep).ToArray(), along);
                drift = fit.Slope;
                se = fit.SlopeSe;
            }
            return new RepeatedSideStats(g.Key, list.Count, along.Average(),
                Statistics.StdDev(list.Select(x => x.Metrics.HorizontalError).ToArray()),
                Statistics.StdDev(list.Select(x => x.Metrics.VerticalError).ToArray()), drift, se);
        }).ToList();

        // 合併標準差：各側變異數依自由度加權
        double ss = 0;
        var df = 0;
        foreach (var s in sides.Where(s => s.N >= 2))
        {
            ss += (s.N - 1) * (s.SdHorizontal * s.SdHorizontal + s.SdVertical * s.SdVertical);
            df += s.N - 1;
        }
        var gains = m.Select(x => x.Metrics.PrimaryGain).Where(double.IsFinite).ToArray();
        return new RepeatedSummary(distanceDeg, m.Count,
            m.Count(x => x.Metrics.Hit) / (double)m.Count,
            m.Average(x => x.Metrics.RadialError),
            df > 0 ? System.Math.Sqrt(ss / df) : double.NaN,
            Statistics.Median(gains),
            Statistics.StdDev(gains),
            m.Average(x => (double)x.Metrics.CorrectionCount),
            Statistics.Median(m.Select(x => x.Metrics.TotalDurationMs).ToArray()),
            sides,
            sides.Any(s => double.IsFinite(s.DriftSe) && s.DriftSe > 0 && System.Math.Abs(s.DriftPerRep) > 1.96 * s.DriftSe),
            ThroughputResult.Compute(m.Select(x => x.Metrics).ToList()).Throughput);
    }
}
