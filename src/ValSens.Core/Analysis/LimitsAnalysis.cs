using System.Globalization;
using ValSens.Core.Input;
using ValSens.Core.Math;

namespace ValSens.Core.Analysis;

/// <summary>
/// 持槍穩定度的一題：對準一個點保持不動，點變綠後點擊。
/// 單位一律是 counts（滑鼠回報的原始距離）：手的抖動與按鍵帶動是物理量，與靈敏度無關，
/// 換到任何靈敏度的角度 = counts × 0.07° × sens。
/// </summary>
public sealed record HoldMetrics(
    /// <summary>保持期間（開始 0.5 秒後到變綠）準心離平均位置的 RMS 距離。</summary>
    double TremorRmsCounts,
    /// <summary>保持期間離中位位置的第 95 百分位距離。</summary>
    double TremorP95Counts,
    /// <summary>點擊前 40 ms 的位移（按下左鍵帶動）。</summary>
    double ClickPreCounts,
    /// <summary>點擊後 150 ms 內離點擊位置的最大距離（連點時會影響下一槍）。</summary>
    double ClickPostCounts,
    /// <summary>變綠到點擊的時間。</summary>
    double ReactionMs);

public static class HoldAnalyzer
{
    public const double SettleMs = 500;
    public const double PreClickMs = 40;
    public const double PostClickMs = 150;

    /// <summary>events：時間遞增的原始事件；startUs = 點出現，greenUs = 變綠，clickUs = 左鍵按下，endUs = 記錄結束（點擊後 150 ms）。</summary>
    public static HoldMetrics Analyze(IReadOnlyList<RawMouseEvent> events, long startUs, long greenUs, long clickUs, long endUs)
    {
        var motion = events.Where(e => e.HasMotion && e.TimeUs > startUs && e.TimeUs <= endUs).OrderBy(e => e.TimeUs).ToList();
        (double X, double Y) At(long t)
        {
            double x = 0, y = 0;
            foreach (var e in motion)
            {
                if (e.TimeUs > t) break;
                x += e.Dx;
                y += e.Dy;
            }
            return (x, y);
        }
        // 保持期間以 2 ms 格點取樣（零階保持），依時間加權
        var from = startUs + (long)(SettleMs * 1000);
        var samples = new List<(double X, double Y)>();
        for (var t = from; t <= greenUs; t += 2000) samples.Add(At(t));
        double rms = double.NaN, p95 = double.NaN;
        if (samples.Count >= 10)
        {
            var mx = samples.Average(p => p.X);
            var my = samples.Average(p => p.Y);
            rms = System.Math.Sqrt(samples.Average(p => (p.X - mx) * (p.X - mx) + (p.Y - my) * (p.Y - my)));
            var medX = Statistics.Median(samples.Select(p => p.X).ToArray());
            var medY = Statistics.Median(samples.Select(p => p.Y).ToArray());
            p95 = Statistics.Percentile(samples.Select(p => System.Math.Sqrt((p.X - medX) * (p.X - medX) + (p.Y - medY) * (p.Y - medY))).ToArray(), 0.95);
        }
        var c = At(clickUs);
        var b = At(clickUs - (long)(PreClickMs * 1000));
        var pre = System.Math.Sqrt((c.X - b.X) * (c.X - b.X) + (c.Y - b.Y) * (c.Y - b.Y));
        var post = 0.0;
        foreach (var e in motion.Where(e => e.TimeUs > clickUs && e.TimeUs <= System.Math.Min(endUs, clickUs + (long)(PostClickMs * 1000))))
        {
            var p = At(e.TimeUs);
            post = System.Math.Max(post, System.Math.Sqrt((p.X - c.X) * (p.X - c.X) + (p.Y - c.Y) * (p.Y - c.Y)));
        }
        return new HoldMetrics(rms, p95, pre, post, (clickUs - greenUs) / 1000.0);
    }
}

/// <summary>大角度轉身（120°–180°）的一題：中途提起滑鼠重放（lift）的次數與每段的物理距離。</summary>
public sealed record TurnMetrics(int Lifts, double FirstSegmentCounts, double TravelCounts, double TotalMs, bool Hit);

public static class TurnAnalyzer
{
    /// <summary>移動中停頓超過此時間、之後繼續朝同方向移動 → 視為提起滑鼠重放。</summary>
    public const double LiftGapMs = 60;
    /// <summary>離目標還有這麼遠才算（最後的停頓是減速與瞄準，不是提起）。</summary>
    public const double RemainingDeg = 20;
    /// <summary>已經朝目標移動這麼遠之後才算（排除反應時間）。</summary>
    public const double StartedDeg = 5;

    public static TurnMetrics Analyze(IReadOnlyList<RawMouseEvent> events, double sens, long startUs, long endUs, double targetYaw, bool hit)
    {
        var deg = SensitivityModel.DegPerCount(sens);
        var dir = System.Math.Sign(targetYaw) is var s && s != 0 ? s : 1;
        var target = System.Math.Abs(targetYaw);
        var motion = events.Where(e => e.HasMotion && e.TimeUs > startUs && e.TimeUs <= endUs).OrderBy(e => e.TimeUs).ToList();
        double along = 0, travel = 0, first = double.NaN;
        var lifts = 0;
        long last = -1;
        for (var i = 0; i < motion.Count; i++)
        {
            var e = motion[i];
            var gap = last < 0 ? 0 : (e.TimeUs - last) / 1000.0;
            if (gap >= LiftGapMs && along * deg >= StartedDeg && along * deg <= target - RemainingDeg)
            {
                // 停頓後 30 ms 內仍朝目標方向前進才算提起重放（不是停下來修正）
                double ahead = 0;
                for (var k = i; k < motion.Count && motion[k].TimeUs <= e.TimeUs + 30_000; k++) ahead += motion[k].Dx * dir;
                if (ahead > 0)
                {
                    lifts++;
                    if (double.IsNaN(first)) first = travel;
                }
            }
            along += e.Dx * dir;
            if (e.Dx * dir > 0) travel += e.Dx * dir;
            last = e.TimeUs;
        }
        return new TurnMetrics(lifts, double.IsNaN(first) ? travel : first, travel, (endUs - startUs) / 1000.0, hit);
    }
}

/// <summary>
/// 靈敏度上下限（由「上下限檢查」測得）。
/// 上限（穩定度）：保持不動時的抖動（P95）與點擊帶動合成後，在該靈敏度下轉出的角度不超過 <see cref="StabilityLimitDeg"/>。
/// 下限（滑鼠墊空間）：120°–180° 轉身中有 ≥ 25% 需要中途提起滑鼠時，以提起前一段的物理距離（中位數）當可用距離，
/// 要求轉 180° 所需距離不超過它。沒有提起時不設下限（空間足夠）。
/// </summary>
public sealed record SensLimits(double Dpi, double Sens0, int Holds, double TremorP95Counts, double ClickJerkCounts,
    int Turns, double LiftRate, double? UsableCm, double MedianTurnMs)
{
    /// <summary>穩定度上限：抖動 + 點擊帶動在此角度內（頭部半徑 0.35° 的約 30%）。</summary>
    public const double StabilityLimitDeg = 0.1;
    public const double LiftRateThreshold = 0.25;
    public const int MinHolds = 4;
    public const int MinTurns = 4;

    /// <summary>抖動與點擊帶動合成（counts）。</summary>
    public double JitterCounts => System.Math.Sqrt(TremorP95Counts * TremorP95Counts + ClickJerkCounts * ClickJerkCounts);

    /// <summary>穩定度允許的最高靈敏度；抖動小於 0.5 count（幾乎不動）時沒有上限。</summary>
    public double? MaxSens => Holds >= MinHolds && double.IsFinite(JitterCounts) && JitterCounts >= 0.5
        ? StabilityLimitDeg / (SensitivityModel.YawDegPerCount * JitterCounts) : null;

    /// <summary>滑鼠墊空間允許的最低靈敏度（轉 180° 所需距離 = 可用距離）。</summary>
    public double? MinSens => Turns >= MinTurns && UsableCm is > 0 ? SensitivityModel.SensForCmPer360(Dpi, 2 * UsableCm.Value) : null;

    /// <summary>某靈敏度下的抖動角度（度）。</summary>
    public double JitterDegAt(double sens) => JitterCounts * SensitivityModel.YawDegPerCount * sens;

    public static SensLimits? Compute(double dpi, double sens0, IReadOnlyList<HoldMetrics> holds, IReadOnlyList<TurnMetrics> turns)
    {
        if (holds.Count == 0 && turns.Count == 0) return null;
        var tremor = holds.Select(h => h.TremorP95Counts).Where(double.IsFinite).ToArray();
        var click = holds.Select(h => h.ClickPreCounts).Where(double.IsFinite).ToArray();
        var lifted = turns.Where(t => t.Lifts > 0).ToList();
        var rate = turns.Count == 0 ? double.NaN : lifted.Count / (double)turns.Count;
        double? usable = turns.Count >= MinTurns && rate >= LiftRateThreshold
            ? SensitivityModel.CountsToCm(Statistics.Median(lifted.Select(t => t.FirstSegmentCounts).ToArray()), dpi) : null;
        return new SensLimits(dpi, sens0, tremor.Length,
            tremor.Length > 0 ? Statistics.Median(tremor) : double.NaN,
            click.Length > 0 ? Statistics.Median(click) : 0,
            turns.Count, rate, usable,
            turns.Count > 0 ? Statistics.Median(turns.Select(t => t.TotalMs).ToArray()) : double.NaN);
    }

    /// <summary>結果頁的摘要。</summary>
    public ScenarioSummary Summary()
    {
        static string F(double v, string fmt) => double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "—";
        var mmPerCount = 25.4 / Dpi;
        var cm180 = SensitivityModel.CmPer360(Dpi, Sens0) / 2;
        List<ScenarioStat> cards =
        [
            new(L.T("持槍抖動"), F(JitterDegAt(Sens0), "0.000") + "°",
                L.F("目前靈敏度下（{0} counts，約 {1} mm）", F(JitterCounts, "0.0"), F(JitterCounts * mmPerCount, "0.00"))),
            new(L.T("穩定度上限"), MaxSens is { } mx ? F(mx, "0.###") : L.T("無"),
                MaxSens is { } m2 ? L.F("抖動不超過 {0:0.0#}° 的最高靈敏度（目前的 {1:0.0}×）", StabilityLimitDeg, m2 / Sens0) : L.T("手非常穩，不限制上限")),
            new(L.T("轉身需提滑鼠"), double.IsFinite(LiftRate) ? F(LiftRate * 100, "0") + "%" : "—",
                L.F("120°–180° 轉身；目前 180° 需 {0} cm", F(cm180, "0.0"))),
            new(L.T("滑鼠墊下限"), MinSens is { } mn ? F(mn, "0.###") : L.T("無"),
                UsableCm is { } u ? L.F("可用距離約 {0} cm（提起前的移動距離）", F(u, "0.0")) : L.T("轉 180° 不需要提起，空間足夠")),
        ];
        var details = new List<(string, string)>
        {
            (L.T("保持時抖動 P95"), $"{F(TremorP95Counts, "0.0")} counts"),
            (L.T("點擊帶動（點擊前 40 ms）"), $"{F(ClickJerkCounts, "0.0")} counts"),
            (L.T("轉身用時（中位數）"), double.IsFinite(MedianTurnMs) ? $"{MedianTurnMs:0} ms" : "—"),
            (L.T("樣本"), L.F("保持 {0} 題、轉身 {1} 題", Holds, Turns)),
        };
        var notes = new List<string>();
        if (MaxSens is { } max && max < Sens0)
            notes.Add(L.F("目前靈敏度已超過穩定度上限：保持不動時準心抖動約 {0:0.000}°，對遠距離的頭來說偏大。最佳化會以目前靈敏度為上限，不再往上搜尋。", JitterDegAt(Sens0)));
        else if (MaxSens is { } max2)
            notes.Add(L.F("最佳化搜尋範圍的上限會限制在 {0:0.###} 以內（再高的話，手的抖動與點擊帶動會讓準心晃出遠距離的頭）。", max2));
        if (MinSens is { } min && min > Sens0)
            notes.Add(L.F("目前靈敏度轉 180° 常要提起滑鼠（{0:0}%）。最佳化不會再往更低的靈敏度搜尋。", LiftRate * 100));
        else if (MinSens is { } min2)
            notes.Add(L.F("最佳化搜尋範圍的下限會限制在 {0:0.###} 以上（再低的話，轉 180° 需要中途提起滑鼠）。", min2));
        notes.Add(L.T("這兩個限制只影響最佳化的搜尋範圍；換滑鼠、滑鼠墊或 DPI 後請重新檢查。"));
        return new ScenarioSummary(cards, details, notes);
    }
}
