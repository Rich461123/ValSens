using ValSens.Core.Math;

namespace ValSens.Core.Input;

/// <summary>原始輸入品質分析：回報率、DPI 校準、方向反轉。</summary>
public static class InputAnalysis
{
    /// <summary>
    /// 由有移動的事件間隔估計實際回報率。間隔 &gt; gapMs 視為停頓並排除。
    /// </summary>
    public static EventRateStats EventRate(IReadOnlyList<RawMouseEvent> events, double gapMs = 50)
    {
        var intervals = new List<double>();
        RawMouseEvent? prev = null;
        var moving = 0;
        foreach (var e in events)
        {
            if (!e.HasMotion) continue;
            moving++;
            if (prev is { } p)
            {
                var d = (e.TimeUs - p.TimeUs) / 1000.0;
                if (d > 0 && d <= gapMs) intervals.Add(d);
            }
            prev = e;
        }
        var median = Statistics.Median(intervals);
        return new EventRateStats(
            moving, intervals.Count, median,
            Statistics.Percentile(intervals, 0.1), Statistics.Percentile(intervals, 0.9),
            intervals.Count > 0 ? 1000 / median : double.NaN);
    }

    /// <summary>
    /// DPI 實測：使用者沿尺移動已知距離。使用直線位移長度 sqrt(X² + Y²)：
    /// 握滑鼠時感測器常與尺有夾角，只看單一軸會低估。
    /// </summary>
    public static DpiCalibrationResult? EstimateDpi(IReadOnlyList<DpiCalibrationTrial> trials, double declaredDpi)
    {
        var est = trials
            .Where(t => t.DistanceCm > 0 && t.DisplacementCounts > 0)
            .Select(t => t.DisplacementCounts / t.DistanceCm * SensitivityModel.CmPerInch)
            .ToArray();
        if (est.Length == 0) return null;
        var mean = est.Average();
        var sd = Statistics.StdDev(est);
        var cv = sd / mean;
        var conf = est.Length >= 3 && cv < 0.03 ? CalibrationConfidence.High
                 : est.Length >= 2 && cv < 0.06 ? CalibrationConfidence.Medium
                 : CalibrationConfidence.Low;
        double? dev = declaredDpi > 0 ? (mean - declaredDpi) / declaredDpi : null;
        return new DpiCalibrationResult(est, mean, sd, cv, dev, conf);
    }

    /// <summary>單軸方向反轉次數（忽略 |delta| &lt; minCounts 的雜訊）。</summary>
    public static int DirectionChanges(IEnumerable<RawMouseEvent> events, Axis axis, int minCounts = 1)
    {
        var last = 0;
        var changes = 0;
        foreach (var e in events)
        {
            var v = axis == Axis.Yaw ? e.Dx : e.Dy;
            if (System.Math.Abs(v) < minCounts) continue;
            var s = System.Math.Sign(v);
            if (last != 0 && s != last) changes++;
            last = s;
        }
        return changes;
    }
}

public readonly record struct EventRateStats(
    int MovingEvents, int Intervals, double MedianIntervalMs, double P10IntervalMs, double P90IntervalMs, double EstimatedHz);

public readonly record struct DpiCalibrationTrial(double DistanceCm, long CountsX, long CountsY)
{
    /// <summary>直線位移長度（counts）。</summary>
    public double DisplacementCounts => System.Math.Sqrt((double)CountsX * CountsX + (double)CountsY * CountsY);

    /// <summary>移動方向與感測器 X 軸的夾角（度）。</summary>
    public double AngleDeg => System.Math.Atan2(-CountsY, CountsX) * 180 / System.Math.PI;
}

public enum CalibrationConfidence { Low, Medium, High }

public sealed record DpiCalibrationResult(
    IReadOnlyList<double> Estimates, double MeanDpi, double StdDevDpi, double Cv,
    double? DeviationFromDeclared, CalibrationConfidence Confidence)
{
    /// <summary>偏差在 ±3% 內且可信度高，才視為校準通過。</summary>
    public bool Passed => Confidence == CalibrationConfidence.High && DeviationFromDeclared is { } d && System.Math.Abs(d) <= 0.03;
}
