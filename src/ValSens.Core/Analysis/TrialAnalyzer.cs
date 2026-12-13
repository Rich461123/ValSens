using ValSens.Core.Input;

namespace ValSens.Core.Analysis;

/// <summary>單一離散目標 trial（Flick / Micro / Precision / Repeated）的輸入。目標角度相對 trial 開始時的視角。</summary>
public sealed record TrialInput(
    double TargetYaw,
    double TargetPitch,
    double TargetRadiusDeg,
    double Sens,
    long StartUs,
    long EndUs,
    IReadOnlyList<RawMouseEvent> Events);

[Flags]
public enum TrialClass
{
    None = 0,
    Accurate = 1 << 0,
    Overflick = 1 << 1,
    Underflick = 1 << 2,
    LeftDeviation = 1 << 3,
    RightDeviation = 1 << 4,
    VerticalDeviation = 1 << 5,
    MicroCorrection = 1 << 6,
    Unstable = 1 << 7,
    NoMovement = 1 << 8,
}

public enum HitStatus { Center, Near, Effective, Outer, Miss }

/// <summary>單一 trial 的分析結果。所有角度單位為度，時間為毫秒。</summary>
public sealed record TrialMetrics
{
    public required double TargetYaw { get; init; }
    public required double TargetPitch { get; init; }
    public required double TargetDistance { get; init; }
    public required double TargetRadius { get; init; }

    // 最終停止點（點擊或 trial 結束時）
    public required double FinalYaw { get; init; }
    public required double FinalPitch { get; init; }
    /// <summary>Horizontal Error = Actual Yaw - Target Yaw（正 = 偏右）。</summary>
    public required double HorizontalError { get; init; }
    /// <summary>Vertical Error = Actual Pitch - Target Pitch（正 = 偏上）。</summary>
    public required double VerticalError { get; init; }
    /// <summary>Radial Error = sqrt(H² + V²)。</summary>
    public required double RadialError { get; init; }

    // 第一段（ballistic）移動
    public required double PrimaryEndYaw { get; init; }
    public required double PrimaryEndPitch { get; init; }
    /// <summary>主移動在目標方向上的投影距離 ÷ 目標距離。&gt; 1 表示超過。</summary>
    public required double PrimaryGain { get; init; }
    /// <summary>主移動沿目標方向的誤差（正 = 超過，負 = 不足）。</summary>
    public required double PrimaryAlongError { get; init; }
    /// <summary>主移動垂直於目標方向的誤差（正 = 移動方向的左側）。</summary>
    public required double PrimaryLateralError { get; init; }
    public required bool Overshoot { get; init; }
    public required bool Undershoot { get; init; }
    public double OvershootAmount => Overshoot ? PrimaryAlongError - TargetRadius : 0;
    public double UndershootAmount => Undershoot ? -PrimaryAlongError - TargetRadius : 0;

    public required int CorrectionCount { get; init; }
    public required int AlongAxisReversals { get; init; }
    public required double ReactionTimeMs { get; init; }
    public required double PrimaryDurationMs { get; init; }
    public required double MovementDurationMs { get; init; }
    public required double TotalDurationMs { get; init; }
    public required double PeakSpeedDegPerSec { get; init; }
    public required double PathLength { get; init; }
    /// <summary>直線距離 ÷ 實際路徑長度（1 = 完全直線）。</summary>
    public required double PathEfficiency { get; init; }

    public required HitStatus HitStatus { get; init; }
    public required TrialClass Flags { get; init; }
    /// <summary>0–100：100·exp(-ln2·(radial/R)²)，目標邊緣 = 50 分。</summary>
    public required double AccuracyScore { get; init; }

    public bool Hit => RadialError <= TargetRadius;

    /// <summary>點擊前最後 40 ms 的準心偏移（度）；點擊前仍在移動或沒有點擊時為 NaN。見 <see cref="ClickDrift"/>。</summary>
    public double ClickDriftDeg { get; init; } = double.NaN;
    /// <summary>點擊前 40 ms 準心還在目標內，點擊時卻偏出目標（被點擊動作推出去）。</summary>
    public bool ClickPushedOut { get; init; }
}

/// <summary>
/// 離散目標 trial 分析器。
/// 演算法（詳見 docs/phase2-architecture.md §4）：
/// 1. 重建視角軌跡與角速度。
/// 2. 起動點：速度首次超過 max(10% 峰值, 雜訊下限)。
/// 3. 主移動 = 第一個峰值超過 50% 全域峰值的子移動；結束於下列最早者：
///    速度「持續」&lt; 10% 主峰值（max(20ms, 2×速度視窗)）、沿目標方向明確反向、
///    或出現「低谷後再加速」的重疊修正（加速幅度需超過量化雜訊）。
/// 4. 主移動終點判定 overflick / underflick（容許範圍 = 目標半徑）。
/// 5. 主移動之後每次「低於低門檻 → 高於高門檻」計為一次修正（遲滯門檻避免雜訊重複計數）。
/// </summary>
public static class TrialAnalyzer
{
    public const double OnsetFraction = 0.10;
    public const double PrimaryPeakFraction = 0.50;
    public const double PrimaryEndFraction = 0.10;
    public const double OverlapDipFraction = 0.50;
    public const double OverlapRiseFraction = 0.15;
    public const double OverlapLookaheadMs = 60;
    public const double CorrectionHighFraction = 0.05;
    public const double DeviationFractionOfRadius = 0.5;
    public const double UnstablePathEfficiency = 0.6;
    public const int UnstableReversals = 3;
    /// <summary>判定停止所需的最短持續時間（毫秒）；實際為 max(此值, 2 × 速度視窗)。</summary>
    public const double StopHoldMinMs = 20;

    private enum PrimaryEnd { TrialEnd, Stop, Reversal, Overlap }

    public static TrialMetrics Analyze(TrialInput input)
    {
        var m = AnalyzeMotion(input);
        var c = ClickDrift.Measure(input.Events, input.Sens, input.StartUs, input.EndUs, input.TargetRadiusDeg, m.FinalYaw, m.FinalPitch);
        if (!c.Settled) return m;
        var preErr = System.Math.Sqrt(System.Math.Pow(c.PreYaw - m.TargetYaw, 2) + System.Math.Pow(c.PrePitch - m.TargetPitch, 2));
        return m with { ClickDriftDeg = c.DriftDeg, ClickPushedOut = preErr <= m.TargetRadius && !m.Hit };
    }

    private static TrialMetrics AnalyzeMotion(TrialInput input)
    {
        if (input.TargetRadiusDeg <= 0) throw new ArgumentOutOfRangeException(nameof(input), "TargetRadiusDeg 必須 > 0");
        var tr = AngleTrajectory.Build(input.Events, input.Sens, input.StartUs, input.EndUs);
        var n = tr.Length;
        var tYaw = input.TargetYaw;
        var tPitch = input.TargetPitch;
        var dist = System.Math.Sqrt(tYaw * tYaw + tPitch * tPitch);
        double ux = dist > 0 ? tYaw / dist : 1, uy = dist > 0 ? tPitch / dist : 0;

        var finalYaw = tr.Yaw[n - 1];
        var finalPitch = tr.Pitch[n - 1];
        var h = finalYaw - tYaw;
        var v = finalPitch - tPitch;
        var radial = System.Math.Sqrt(h * h + v * v);
        var totalMs = tr.T[n - 1];

        var peak = 0.0;
        for (var i = 0; i < n; i++) peak = System.Math.Max(peak, tr.Speed[i]);
        var floor = tr.NoiseFloorDegPerSec;

        // ---- 無有效移動 ----
        if (peak <= floor)
        {
            return Build(input, dist, finalYaw, finalPitch, h, v, radial,
                primaryYaw: finalYaw, primaryPitch: finalPitch, ux, uy,
                corrections: 0, reversals: 0, reaction: totalMs, primaryDur: 0, moveDur: 0, total: totalMs,
                peak, pathLength: tr.PathLength(), extraClass: TrialClass.NoMovement);
        }

        // ---- 起動點 ----
        var onsetThr = System.Math.Max(OnsetFraction * peak, floor);
        var onset = 0;
        while (onset < n && tr.Speed[onset] <= onsetThr) onset++;

        // ---- 主移動峰值：第一段超過 50% 全域峰值的區間內的最大值 ----
        var hiThr = PrimaryPeakFraction * peak;
        var j = onset;
        while (j < n && tr.Speed[j] < hiThr) j++;
        var pPeakIdx = j;
        while (j < n && tr.Speed[j] >= hiThr)
        {
            if (tr.Speed[j] > tr.Speed[pPeakIdx]) pPeakIdx = j;
            j++;
        }
        var pPeak = tr.Speed[pPeakIdx];

        // ---- 主移動結束 ----
        // 停止必須「持續」低於門檻：count 稀疏時（微調、低回報率）速度會短暫歸零，不能當作停止。
        var endThr = System.Math.Max(PrimaryEndFraction * pPeak, floor);
        var hold = (int)System.Math.Ceiling(System.Math.Max(StopHoldMinMs, 2 * tr.WindowMs) / AngleTrajectory.GridMs);
        var lookahead = (int)(OverlapLookaheadMs / AngleTrajectory.GridMs);
        // 反向與重疊修正都必須超過量化雜訊，避免把單一 count 的跳動誤判為修正
        var reverseThr = -0.5 * floor;
        var overlapRise = System.Math.Max(OverlapRiseFraction * pPeak, 2 * floor);
        var end = n - 1;
        var endpoint = n - 1;
        var reason = PrimaryEnd.TrialEnd;
        for (var i = pPeakIdx + 1; i < n; i++)
        {
            var along = tr.VYaw[i] * ux + tr.VPitch[i] * uy;
            if (along < reverseThr) { end = endpoint = i; reason = PrimaryEnd.Reversal; break; }
            if (tr.Speed[i] < endThr)
            {
                var last = System.Math.Min(n - 1, i + hold);
                var sustained = true;
                for (var k = i; k <= last && sustained; k++) sustained = tr.Speed[k] < endThr;
                // 停止期間仍可能收到減速尾段的少量 count，終點取持續停止區間的結尾
                if (sustained) { end = i; endpoint = last; reason = PrimaryEnd.Stop; break; }
                continue;
            }
            var isLocalMin = tr.Speed[i] <= tr.Speed[i - 1] && i + 1 < n && tr.Speed[i] < tr.Speed[i + 1];
            if (isLocalMin && tr.Speed[i] < OverlapDipFraction * pPeak)
            {
                var maxAhead = 0.0;
                for (var k = i + 1; k < System.Math.Min(n, i + 1 + lookahead); k++) maxAhead = System.Math.Max(maxAhead, tr.Speed[k]);
                if (maxAhead > tr.Speed[i] + overlapRise) { end = endpoint = i; reason = PrimaryEnd.Overlap; break; }
            }
        }

        // ---- 修正次數（遲滯門檻）----
        // 反向或重疊結束時，接下來的移動本身就是第一次修正
        var corrHi = System.Math.Max(CorrectionHighFraction * pPeak, floor);
        var corrLo = corrHi * 0.5;
        var correctionInProgress = reason is PrimaryEnd.Reversal or PrimaryEnd.Overlap;
        var corrections = correctionInProgress ? 1 : 0;
        var moving = correctionInProgress;
        for (var i = endpoint + 1; i < n; i++)
        {
            if (moving && tr.Speed[i] < corrLo) moving = false;
            else if (!moving && tr.Speed[i] > corrHi) { moving = true; corrections++; }
        }

        // ---- 沿目標方向的反轉次數（震盪）----
        var reversals = 0;
        var lastSign = 0;
        for (var i = onset; i < n; i++)
        {
            var along = tr.VYaw[i] * ux + tr.VPitch[i] * uy;
            if (System.Math.Abs(along) < corrHi) continue;
            var s = System.Math.Sign(along);
            if (lastSign != 0 && s != lastSign) reversals++;
            lastSign = s;
        }

        // 最後一次有效移動的時間
        var lastMove = n - 1;
        while (lastMove > onset && tr.Speed[lastMove] <= floor) lastMove--;

        return Build(input, dist, finalYaw, finalPitch, h, v, radial,
            primaryYaw: tr.Yaw[endpoint], primaryPitch: tr.Pitch[endpoint], ux, uy,
            corrections, reversals,
            reaction: tr.T[System.Math.Min(onset, n - 1)],
            primaryDur: tr.T[end] - tr.T[System.Math.Min(onset, n - 1)],
            moveDur: System.Math.Max(0, tr.T[lastMove] - tr.T[System.Math.Min(onset, n - 1)]),
            total: totalMs, peak, pathLength: tr.PathLength(), extraClass: TrialClass.None);
    }

    private static TrialMetrics Build(
        TrialInput input, double dist, double finalYaw, double finalPitch, double h, double v, double radial,
        double primaryYaw, double primaryPitch, double ux, double uy,
        int corrections, int reversals, double reaction, double primaryDur, double moveDur, double total,
        double peak, double pathLength, TrialClass extraClass)
    {
        var R = input.TargetRadiusDeg;
        var alongPos = primaryYaw * ux + primaryPitch * uy;
        var alongErr = alongPos - dist;
        var lateral = ux * primaryPitch - uy * primaryYaw;
        var noMove = extraClass.HasFlag(TrialClass.NoMovement);
        var over = !noMove && alongErr > R;
        var under = !noMove && alongErr < -R;
        var gain = dist > 0 ? alongPos / dist : double.NaN;
        var efficiency = pathLength > 0 ? System.Math.Sqrt(finalYaw * finalYaw + finalPitch * finalPitch) / pathLength : 0;

        var flags = extraClass;
        if (over) flags |= TrialClass.Overflick;
        if (under) flags |= TrialClass.Underflick;
        if (h < -DeviationFractionOfRadius * R) flags |= TrialClass.LeftDeviation;
        if (h > DeviationFractionOfRadius * R) flags |= TrialClass.RightDeviation;
        if (System.Math.Abs(v) > DeviationFractionOfRadius * R) flags |= TrialClass.VerticalDeviation;
        if (corrections > 0) flags |= TrialClass.MicroCorrection;
        if (!noMove && (efficiency < UnstablePathEfficiency || reversals >= UnstableReversals)) flags |= TrialClass.Unstable;
        if (radial <= R && corrections == 0 && !over && !under && !noMove) flags |= TrialClass.Accurate;

        var hit = radial <= 0.25 * R ? HitStatus.Center
                : radial <= 0.5 * R ? HitStatus.Near
                : radial <= R ? HitStatus.Effective
                : radial <= 1.5 * R ? HitStatus.Outer
                : HitStatus.Miss;

        return new TrialMetrics
        {
            TargetYaw = input.TargetYaw,
            TargetPitch = input.TargetPitch,
            TargetDistance = dist,
            TargetRadius = R,
            FinalYaw = finalYaw,
            FinalPitch = finalPitch,
            HorizontalError = h,
            VerticalError = v,
            RadialError = radial,
            PrimaryEndYaw = primaryYaw,
            PrimaryEndPitch = primaryPitch,
            PrimaryGain = gain,
            PrimaryAlongError = alongErr,
            PrimaryLateralError = lateral,
            Overshoot = over,
            Undershoot = under,
            CorrectionCount = corrections,
            AlongAxisReversals = reversals,
            ReactionTimeMs = reaction,
            PrimaryDurationMs = primaryDur,
            MovementDurationMs = moveDur,
            TotalDurationMs = total,
            PeakSpeedDegPerSec = peak,
            PathLength = pathLength,
            PathEfficiency = efficiency,
            HitStatus = hit,
            Flags = flags,
            AccuracyScore = 100 * System.Math.Exp(-System.Math.Log(2) * System.Math.Pow(radial / R, 2)),
        };
    }
}
