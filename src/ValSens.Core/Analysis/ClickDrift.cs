using ValSens.Core.Input;
using ValSens.Core.Math;

namespace ValSens.Core.Analysis;

/// <summary>
/// 點擊瞬間的準心偏移（click jerk）：手指按下左鍵的力道常會帶動滑鼠。
/// 只在「點擊前已經停下」的 trial 計算：點擊前 120–40 ms 之間幾乎沒有移動（路徑 ≤ 目標半徑 15% 且 ≤ 2 counts 等效），
/// 偏移 = 點擊前最後 40 ms 的淨位移（度）。點擊時還在修正中的 trial 不算（那是「邊移動邊開槍」，不是點擊造成的）。
/// 同樣的手部動作，靈敏度越高轉出的角度越大，所以這是決定靈敏度上限的因素之一。
/// </summary>
public static class ClickDrift
{
    public const double WindowMs = 40;
    public const double SettleFromMs = 120;
    public const double SettleFractionOfRadius = 0.15;

    public readonly record struct Result(bool Settled, double DriftDeg, double PreYaw, double PrePitch);

    /// <summary>
    /// events：trial 的原始事件（最後一筆是左鍵按下）。finalYaw / finalPitch：點擊時相對起點的角度。
    /// 回傳 Settled = false 表示不適用（沒有點擊、點擊前仍在移動或資料不足）。
    /// </summary>
    public static Result Measure(IReadOnlyList<RawMouseEvent> events, double sens, long startUs, long clickUs, double radiusDeg, double finalYaw, double finalPitch)
    {
        var none = new Result(false, double.NaN, double.NaN, double.NaN);
        if (events.Count == 0 || (events[^1].Buttons & MouseButtonChange.LeftDown) == 0) return none;
        var windowUs = (long)(WindowMs * 1000);
        var settleUs = (long)(SettleFromMs * 1000);
        if (clickUs - startUs < settleUs) return none;
        var deg = SensitivityModel.DegPerCount(sens);
        double settlePath = 0, dx = 0, dy = 0;
        foreach (var e in events)
        {
            if (!e.HasMotion || e.TimeUs <= startUs || e.TimeUs > clickUs) continue;
            var age = clickUs - e.TimeUs;
            if (age <= windowUs) { dx += e.Dx; dy += e.Dy; }
            else if (age <= settleUs) settlePath += System.Math.Sqrt((double)e.Dx * e.Dx + (double)e.Dy * e.Dy);
        }
        var settleDeg = settlePath * deg;
        if (settleDeg > System.Math.Max(SettleFractionOfRadius * radiusDeg, 2 * deg)) return none;
        // yaw 正 = 右（Dx 正）；pitch 正 = 上（Dy 正 = 下）
        var dYaw = dx * deg;
        var dPitch = -dy * deg;
        return new Result(true, System.Math.Sqrt(dYaw * dYaw + dPitch * dPitch), finalYaw - dYaw, finalPitch - dPitch);
    }
}

/// <summary>一組 trial 的點擊偏移統計。</summary>
public sealed record ClickDriftSummary(int Settled, double MedianDeg, double MedianRatio, double P90Ratio, int PushedOut)
{
    public static readonly ClickDriftSummary Empty = new(0, double.NaN, double.NaN, double.NaN, 0);

    /// <summary>中位偏移 ≥ 目標半徑此比例時，視為點擊偏移明顯。</summary>
    public const double NoticeableRatio = 0.2;

    public static ClickDriftSummary Of(IEnumerable<TrialMetrics> trials)
    {
        var s = trials.Where(t => double.IsFinite(t.ClickDriftDeg) && t.TargetRadius > 0).ToList();
        if (s.Count == 0) return Empty;
        var ratios = s.Select(t => t.ClickDriftDeg / t.TargetRadius).ToArray();
        return new ClickDriftSummary(s.Count, Statistics.Median(s.Select(t => t.ClickDriftDeg).ToArray()), Statistics.Median(ratios),
            Statistics.Percentile(ratios, 0.9), s.Count(t => t.ClickPushedOut));
    }

    public bool Noticeable => Settled >= 5 && MedianRatio >= NoticeableRatio;
}
