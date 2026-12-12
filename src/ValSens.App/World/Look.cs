using System.Numerics;
using ValSens.Core.Input;
using ValSens.Core.Math;

namespace ValSens.App.World;

/// <summary>
/// 視角狀態，完全由 raw input counts 決定：yaw += dx × sens × 0.07，pitch -= dy × sens × 0.07（非反轉 Y 軸）。
/// 與 TrialAnalyzer 的座標系一致：yaw 正 = 右，pitch 正 = 上。pitch 限制在 ±89°（與 FPS 遊戲相同）。
/// </summary>
internal sealed class Look
{
    public double Sens { get; set; } = 0.35;
    public double Yaw { get; private set; }
    public double Pitch { get; private set; }
    public long CountsX { get; private set; }
    public long CountsY { get; private set; }

    /// <summary>是否曾碰到 pitch 上下限（此時角度與 counts 不再線性對應，trial 需標記）。</summary>
    public bool PitchClamped { get; private set; }

    public void Apply(in RawMouseEvent e)
    {
        if (!e.HasMotion) return;
        CountsX += e.Dx;
        CountsY += e.Dy;
        Yaw += SensitivityModel.CountsToDegrees(e.Dx, Sens, Axis.Yaw);
        var p = Pitch - SensitivityModel.CountsToDegrees(e.Dy, Sens, Axis.Pitch);
        if (p > 89 || p < -89) PitchClamped = true;
        Pitch = Math.Clamp(p, -89, 89);
    }

    public void ResetClampFlag() => PitchClamped = false;

    public void Reset(double yaw = 0, double pitch = 0)
    {
        Yaw = yaw;
        Pitch = pitch;
        PitchClamped = false;
    }

    public Vector3 Forward => Direction(Yaw, Pitch);

    /// <summary>yaw / pitch（度）→ 單位方向向量。yaw 0 = -Z 方向，正 = 右（+X），pitch 正 = 上（+Y）。</summary>
    public static Vector3 Direction(double yawDeg, double pitchDeg)
    {
        var y = yawDeg * Math.PI / 180;
        var p = pitchDeg * Math.PI / 180;
        return new Vector3((float)(Math.Sin(y) * Math.Cos(p)), (float)Math.Sin(p), (float)(-Math.Cos(y) * Math.Cos(p)));
    }
}
