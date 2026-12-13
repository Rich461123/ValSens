using ValSens.Core.Math;

namespace ValSens.Core.Analysis;

/// <summary>
/// 單次測試內的熱身 / 疲勞：依完成順序比較前 1/3 與後 1/3 的分數（Welch 標準誤，差值 &gt; 2 SE 才算顯著）。
/// 前段明顯較差 = 還沒熱身；後段明顯較差 = 疲勞或專注度下降。兩者都會讓這次結果低估你的實力。
/// </summary>
public sealed record SessionTrend(int N, double Early, double Late, double Diff, double DiffSe)
{
    public const int MinTrials = 12;
    public static readonly SessionTrend Empty = new(0, double.NaN, double.NaN, double.NaN, double.NaN);

    public bool Significant => N >= MinTrials && double.IsFinite(DiffSe) && DiffSe > 0 && System.Math.Abs(Diff) > 2 * DiffSe;
    public bool WarmingUp => Significant && Diff > 0;
    public bool Fatigued => Significant && Diff < 0;

    /// <summary>values：依完成順序的每題分數。</summary>
    public static SessionTrend Of(IReadOnlyList<double> values)
    {
        var v = values.Where(double.IsFinite).ToArray();
        if (v.Length < MinTrials) return Empty with { N = v.Length };
        var k = v.Length / 3;
        var a = v.Take(k).ToArray();
        var b = v.Skip(v.Length - k).ToArray();
        var se = System.Math.Sqrt(System.Math.Pow(Statistics.StdDev(a), 2) / a.Length + System.Math.Pow(Statistics.StdDev(b), 2) / b.Length);
        return new SessionTrend(v.Length, a.Average(), b.Average(), b.Average() - a.Average(), se);
    }

    public string? Describe()
    {
        if (N < MinTrials) return null;
        if (WarmingUp) return L.F("後段比前段準確 {0:0} 分（前 1/3 平均 {1:0}、後 1/3 平均 {2:0}）：前幾題可能還沒熱身，正式測試前建議先暖身 1–2 分鐘。", Diff, Early, Late);
        if (Fatigued) return L.F("後段比前段下降 {0:0} 分（前 1/3 平均 {1:0}、後 1/3 平均 {2:0}）：可能疲勞或專注度下降，建議休息後再測。", -Diff, Early, Late);
        return L.T("前後段表現穩定，沒有明顯的熱身或疲勞效應。");
    }
}
