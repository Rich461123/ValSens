using ValSens.Core.Math;

namespace ValSens.Core.Analysis;

/// <summary>
/// 主移動增益模型：區分「系統性偏差」與「距離效應（range effect）」。
///
///   gain = a + b · ln(D / Dref)
///
/// - a - 1：在參考距離 Dref（所有目標距離的幾何平均）的系統性偏差。顯著 &gt; 0 表示普遍甩過頭。
/// - b：距離效應。人類動作普遍呈現「近距離甩過頭、遠距離甩不到」（b &lt; 0），
///   這是動作控制特性，不是靈敏度造成的；若只看 overflick 比例會誤判。
///
/// 只有在 a 顯著偏離 1 時，才把它當作靈敏度訊號之一。最終決策由最佳化器綜合各測試的表現決定（Phase 5）。
/// </summary>
public static class GainModel
{
    /// <summary>|t| 超過此值視為顯著（約 95%）。</summary>
    public const double SignificanceZ = 1.96;

    public static GainAnalysis Fit(IReadOnlyList<TrialMetrics> trials)
    {
        var valid = trials
            .Where(t => !t.Flags.HasFlag(TrialClass.NoMovement) && t.TargetDistance > 0 && double.IsFinite(t.PrimaryGain))
            .ToArray();
        if (valid.Length < 3) return GainAnalysis.Insufficient(valid.Length);

        var dRef = System.Math.Exp(valid.Average(t => System.Math.Log(t.TargetDistance)));
        var x = valid.Select(t => System.Math.Log(t.TargetDistance / dRef)).ToArray();
        var y = valid.Select(t => t.PrimaryGain).ToArray();
        var fit = Statistics.LinearRegression(x, y);
        var gains = Statistics.Summarize(y.Select(g => g - 1).ToArray());

        // 所有目標距離相同時無法估計斜率，退回平均值
        var intercept = double.IsFinite(fit.Slope) ? fit.Intercept : y.Average();
        var interceptSe = double.IsFinite(fit.InterceptSe) ? fit.InterceptSe : Statistics.StdDev(y) / System.Math.Sqrt(y.Length);

        var bias = intercept - 1;
        var biasSignificant = interceptSe > 0 && System.Math.Abs(bias / interceptSe) > SignificanceZ;
        var rangeSignificant = double.IsFinite(fit.Slope) && fit.SlopeSe > 0 && System.Math.Abs(fit.Slope / fit.SlopeSe) > SignificanceZ;

        return new GainAnalysis(
            N: valid.Length,
            ReferenceDistance: dRef,
            BiasAtReference: bias,
            BiasSe: interceptSe,
            BiasSignificant: biasSignificant,
            RangeEffectSlope: fit.Slope,
            RangeEffectSe: fit.SlopeSe,
            RangeEffectSignificant: rangeSignificant,
            GainSpread: gains.StdDev,
            // 若手部「自然移動量」穩定偏差 g，將 sens 乘以 1/g 可使同樣的手部動作剛好到位。
            // 這只是理論候選值：人會適應新的靈敏度，必須實測驗證。
            GainMatchedSensFactor: biasSignificant ? 1 / intercept : 1);
    }
}

public sealed record GainAnalysis(
    int N,
    double ReferenceDistance,
    double BiasAtReference,
    double BiasSe,
    bool BiasSignificant,
    double RangeEffectSlope,
    double RangeEffectSe,
    bool RangeEffectSignificant,
    double GainSpread,
    double GainMatchedSensFactor)
{
    public bool Sufficient => N >= 3;

    public static GainAnalysis Insufficient(int n) =>
        new(n, double.NaN, double.NaN, double.NaN, false, double.NaN, double.NaN, false, double.NaN, 1);
}
