using ValSens.Core.Math;

namespace ValSens.Core.Analysis;

/// <summary>一組目標的 Fitts 統計。距離與寬度以「相對目標距離」計算，因此同組內可以混合不同距離。</summary>
public sealed record ThroughputGroup(double Key, int N, double MeanDistanceDeg, double RelativeEffectiveWidth, double EffectiveId, double MeanTimeMs, double Throughput)
{
    /// <summary>以度表示的有效寬度（相對寬度 × 平均距離），方便顯示。</summary>
    public double EffectiveWidth => RelativeEffectiveWidth * MeanDistanceDeg;
}

/// <summary>
/// Fitts 有效吞吐量（ISO 9241-9 的 effective throughput，bits/s）：把速度與準度合成單一指標。
///   r   = 沿目標方向的落點誤差 ÷ 目標距離（相對誤差）
///   We  = 4.133 × SD(r)                    —— 實際散布的相對寬度，而非畫出來的目標大小
///   De  = 1 + mean(r)                      —— 實際移動的相對距離
///   IDe = log2(De / We + 1)
///   TP  = IDe / MT（MT = 目標出現到點擊扣除反應時間，秒）
/// 同一組內距離都相同時，與標準公式 log2(De/We + 1)（以度計）完全相同；
/// 以相對誤差計算則能把相近距離併成一組（誤差大致與距離成正比），讓小樣本也能估計。
/// 慢慢瞄很準（We 小、MT 大）或很快亂甩（MT 小、We 大）都不會讓吞吐量虛高。
/// </summary>
public sealed record ThroughputResult(double Throughput, int N, IReadOnlyList<ThroughputGroup> Groups)
{
    /// <summary>4.133 = 2 × 2.066，對應常態分布 96% 的命中寬度（ISO 9241-9）。</summary>
    public const double WidthFactor = 4.133;

    /// <summary>每組至少需要的 trial 數（估計標準差）。</summary>
    public const int MinPerGroup = 3;

    /// <summary>相對有效寬度下限：避免完全相同的落點造成 log 爆掉。</summary>
    public const double MinRelativeWidth = 0.002;

    public static readonly ThroughputResult Empty = new(double.NaN, 0, []);

    /// <summary>依 groupKey 分組（預設：目標距離取到 0.1°），回傳各組吞吐量的平均。</summary>
    public static ThroughputResult Compute(IReadOnlyList<TrialMetrics> trials, Func<TrialMetrics, double>? groupKey = null)
    {
        groupKey ??= t => System.Math.Round(t.TargetDistance, 1);
        var groups = new List<ThroughputGroup>();
        foreach (var g in trials.Where(t => t.TargetDistance > 0 && double.IsFinite(t.TotalDurationMs)).GroupBy(groupKey).OrderBy(g => g.Key))
        {
            var list = g.ToList();
            if (list.Count < MinPerGroup) continue;
            var rel = list.Select(t => AlongError(t) / t.TargetDistance).ToArray();
            var we = System.Math.Max(MinRelativeWidth, WidthFactor * Statistics.StdDev(rel));
            var de = 1 + rel.Average();
            var mt = list.Average(MovementTimeMs);
            if (de <= 0 || mt <= 0) continue;
            var ide = System.Math.Log2(de / we + 1);
            groups.Add(new ThroughputGroup(g.Key, list.Count, list.Average(t => t.TargetDistance), we, ide, mt, ide / (mt / 1000)));
        }
        return groups.Count == 0 ? Empty with { N = trials.Count } : new ThroughputResult(groups.Average(x => x.Throughput), trials.Count, groups);
    }

    /// <summary>最終落點沿目標方向的誤差（度；正 = 停在目標之後）。</summary>
    public static double AlongError(TrialMetrics t)
        => t.TargetDistance > 0 ? (t.HorizontalError * t.TargetYaw + t.VerticalError * t.TargetPitch) / t.TargetDistance : 0;

    /// <summary>移動時間：目標出現到點擊，扣除反應時間（包含所有修正與點擊前的停頓）。</summary>
    public static double MovementTimeMs(TrialMetrics t)
        => double.IsFinite(t.ReactionTimeMs) ? t.TotalDurationMs - t.ReactionTimeMs : t.TotalDurationMs;
}
