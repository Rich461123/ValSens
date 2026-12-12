using ValSens.Core.Analysis;
using ValSens.Core.Math;

namespace ValSens.Core.Optimization;

/// <summary>
/// 動作型態：「過頭」本身不一定是壞事——可能只是還不熟這個靈敏度，或是快速過頭後一次拉回（很有效率）。
/// 所以分開看：
///   1. 適應：同一組前半與後半的第一段增益與過頭率。後半明顯改善 → 是「還在適應」，不是靈敏度不合。
///   2. 修正型態：過頭後拉回、不足後補、上下 / 橫向修正、一次到位，各佔多少。
///   3. 適應後的第一段偏差（只用後半與精準測試）：這才拿來判斷靈敏度偏高或偏低。
/// </summary>
public sealed record MotorProfile(
    int N,
    double EarlyBias,
    double LateBias,
    double EarlyOverRate,
    double LateOverRate,
    double EarlyUnderRate,
    double LateUnderRate,
    /// <summary>一次到位（沒有修正就命中）。</summary>
    double FirstShotRate,
    /// <summary>過頭後拉回。</summary>
    double OverCorrectRate,
    /// <summary>不足後補。</summary>
    double UnderCorrectRate,
    /// <summary>主要是上下 / 橫向偏離造成的修正。</summary>
    double LateralCorrectRate,
    /// <summary>適應後的第一段（甩槍後半 + 精準）。</summary>
    IReadOnlyList<TrialMetrics> Adapted)
{
    /// <summary>前半到後半的偏差改善量（|early| - |late|）。</summary>
    public double AdaptationGain => System.Math.Abs(EarlyBias) - System.Math.Abs(LateBias);

    /// <summary>後半的偏差比前半小 3 個百分點以上，或過頭率下降 15 個百分點以上 → 判定為「還在適應」。</summary>
    public bool Adapting => N >= 8 && (AdaptationGain > 0.03 || EarlyOverRate - LateOverRate > 0.15);

    public static readonly MotorProfile Empty = new(0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
        double.NaN, double.NaN, double.NaN, double.NaN, []);

    public static MotorProfile Of(IReadOnlyList<BlockData> blocks)
    {
        var early = new List<TrialMetrics>();
        var late = new List<TrialMetrics>();
        foreach (var b in blocks)
        {
            // 甩槍按完成順序；前半 = 剛換靈敏度，後半 = 已經做了 3 個適應 + 一半的正式題目
            var half = b.Flick.Count / 2;
            early.AddRange(b.Flick.Take(half));
            late.AddRange(b.Flick.Skip(half));
        }
        var targets = blocks.SelectMany(b => b.Flick.Concat(b.Precision)).ToList();
        if (targets.Count == 0) return Empty;
        var adapted = late.Concat(blocks.SelectMany(b => b.Precision)).ToList();
        static double Bias(List<TrialMetrics> t)
        {
            var g = t.Select(x => x.PrimaryGain).Where(double.IsFinite).ToArray();
            return g.Length == 0 ? double.NaN : Statistics.Median(g) - 1;
        }
        static double Rate(List<TrialMetrics> t, Func<TrialMetrics, bool> f) => t.Count == 0 ? double.NaN : t.Count(f) / (double)t.Count;
        var n = (double)targets.Count;
        return new MotorProfile(
            early.Count + late.Count,
            Bias(early), Bias(late),
            Rate(early, x => x.Overshoot), Rate(late, x => x.Overshoot),
            Rate(early, x => x.Undershoot), Rate(late, x => x.Undershoot),
            targets.Count(x => x.CorrectionCount == 0 && x.Hit) / n,
            targets.Count(x => x.CorrectionCount > 0 && x.Overshoot) / n,
            targets.Count(x => x.CorrectionCount > 0 && x.Undershoot) / n,
            targets.Count(x => x.CorrectionCount > 0 && !x.Overshoot && !x.Undershoot && System.Math.Abs(x.PrimaryLateralError) > x.TargetRadius) / n,
            adapted);
    }

    /// <summary>給使用者看的一句話摘要。</summary>
    public string Describe()
    {
        if (N == 0) return L.T("沒有甩槍資料。");
        var parts = new List<string>
        {
            L.F("一次到位 {0:0}%、過頭後拉回 {1:0}%、不足後補 {2:0}%、上下 / 橫向修正 {3:0}%。", FirstShotRate * 100, OverCorrectRate * 100, UnderCorrectRate * 100, LateralCorrectRate * 100),
        };
        if (double.IsFinite(EarlyBias) && double.IsFinite(LateBias))
            parts.Add(L.F("第一段偏差：前半 {0:+0;-0}% → 後半 {1:+0;-0}%", EarlyBias * 100, LateBias * 100) +
                      (Adapting ? L.T("（後半明顯改善：還在適應這個靈敏度）。") : L.T("（前後差不多：已適應）。")));
        return string.Join("", parts);
    }
}
