using ValSens.Core.Input;
using ValSens.Core.Math;

namespace ValSens.Core.Analysis;

/// <summary>
/// 由原始事件重建視角軌跡，並在均勻時間格點上估計角速度。
/// 視角：yaw 正 = 右；pitch 正 = 上（滑鼠 Dy 正 = 下 → pitch 減少，非反轉 Y 軸）。
/// </summary>
public sealed class AngleTrajectory
{
    /// <summary>格點間隔（毫秒）。</summary>
    public const double GridMs = 1.0;

    public double Sens { get; }
    /// <summary>格點時間（毫秒，相對 trial 開始）。</summary>
    public double[] T { get; }
    public double[] Yaw { get; }
    public double[] Pitch { get; }
    public double[] VYaw { get; }
    public double[] VPitch { get; }
    public double[] Speed { get; }
    /// <summary>速度估計的中央差分視窗（毫秒），依回報率自動調整。</summary>
    public double WindowMs { get; }
    /// <summary>一個 count 在視窗內造成的速度（度/秒），作為雜訊下限。</summary>
    public double NoiseFloorDegPerSec { get; }

    private AngleTrajectory(double sens, double[] t, double[] yaw, double[] pitch, double windowMs)
    {
        Sens = sens;
        T = t; Yaw = yaw; Pitch = pitch; WindowMs = windowMs;
        var n = t.Length;
        VYaw = new double[n]; VPitch = new double[n]; Speed = new double[n];
        var half = System.Math.Max(1, (int)System.Math.Round(windowMs / 2 / GridMs));
        for (var i = 0; i < n; i++)
        {
            int a = System.Math.Max(0, i - half), b = System.Math.Min(n - 1, i + half);
            var dt = (t[b] - t[a]) / 1000.0;
            if (dt <= 0) continue;
            VYaw[i] = (yaw[b] - yaw[a]) / dt;
            VPitch[i] = (pitch[b] - pitch[a]) / dt;
            Speed[i] = System.Math.Sqrt(VYaw[i] * VYaw[i] + VPitch[i] * VPitch[i]);
        }
        NoiseFloorDegPerSec = 1.5 * SensitivityModel.DegPerCount(sens) / (windowMs / 1000.0);
    }

    /// <summary>
    /// 建立軌跡。events 的 TimeUs 為絕對時間；startUs / endUs 為 trial 的時間範圍。
    /// 位置以「零階保持」重建（事件發生時跳到新位置），符合遊戲每個封包立即套用的行為。
    /// </summary>
    public static AngleTrajectory Build(IReadOnlyList<RawMouseEvent> events, double sens, long startUs, long endUs)
    {
        SensitivityModel.RequirePositive(sens, nameof(sens));
        if (endUs < startUs) throw new ArgumentException("endUs 早於 startUs");
        var degX = SensitivityModel.DegPerCount(sens, Axis.Yaw);
        var degY = SensitivityModel.DegPerCount(sens, Axis.Pitch);

        var inRange = events.Where(e => e.TimeUs > startUs && e.TimeUs <= endUs && e.HasMotion).OrderBy(e => e.TimeUs).ToList();
        var rate = InputAnalysis.EventRate(inRange);
        var windowMs = double.IsFinite(rate.MedianIntervalMs) ? System.Math.Max(8, 3 * rate.MedianIntervalMs) : 8;

        var durationMs = (endUs - startUs) / 1000.0;
        var n = (int)System.Math.Floor(durationMs / GridMs) + 1;
        var t = new double[n];
        var yaw = new double[n];
        var pitch = new double[n];
        long cx = 0, cy = 0;
        var k = 0;
        for (var i = 0; i < n; i++)
        {
            t[i] = i * GridMs;
            var gridUs = startUs + (long)(t[i] * 1000);
            while (k < inRange.Count && inRange[k].TimeUs <= gridUs)
            {
                cx += inRange[k].Dx;
                cy += inRange[k].Dy;
                k++;
            }
            yaw[i] = cx * degX;
            pitch[i] = -cy * degY;
        }
        // 最後一個格點對齊 endUs，納入所有事件
        while (k < inRange.Count) { cx += inRange[k].Dx; cy += inRange[k].Dy; k++; }
        if (n > 0) { yaw[n - 1] = cx * degX; pitch[n - 1] = -cy * degY; }
        return new AngleTrajectory(sens, t, yaw, pitch, windowMs);
    }

    public int Length => T.Length;

    /// <summary>路徑總長（度）。</summary>
    public double PathLength()
    {
        double sum = 0;
        for (var i = 1; i < Length; i++)
            sum += System.Math.Sqrt(System.Math.Pow(Yaw[i] - Yaw[i - 1], 2) + System.Math.Pow(Pitch[i] - Pitch[i - 1], 2));
        return sum;
    }
}
