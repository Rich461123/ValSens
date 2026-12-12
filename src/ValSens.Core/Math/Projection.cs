namespace ValSens.Core.Math;

/// <summary>
/// 角度 ↔ 畫面座標（直線透視投影）。本工具自繪場景使用 VALORANT 的 103° 水平 FOV（16:9）。
/// 誤差一律在角度空間計算，像素只用於繪圖。yaw 正 = 右，pitch 正 = 上；螢幕 y 向下為正。
/// </summary>
public static class Projection
{
    private const double Deg = System.Math.PI / 180;

    public const double ValorantHfov16x9 = 103;

    public static readonly double ValorantVfov = VerticalFov(ValorantHfov16x9, 16.0 / 9.0);

    public static double VerticalFov(double hfovDeg, double aspect)
        => 2 * System.Math.Atan(System.Math.Tan(hfovDeg * Deg / 2) / aspect) / Deg;

    public static double HorizontalFov(double vfovDeg, double aspect)
        => 2 * System.Math.Atan(System.Math.Tan(vfovDeg * Deg / 2) * aspect) / Deg;

    public static double FocalLengthPx(double widthPx, double hfovDeg)
        => widthPx / 2 / System.Math.Tan(hfovDeg * Deg / 2);

    /// <summary>相對準星 (yaw, pitch) 的方向投影到螢幕的偏移（像素，相對畫面中心）；不可見時回傳 null。</summary>
    public static (double X, double Y)? AngleToScreenOffset(double yawDeg, double pitchDeg, double widthPx, double hfovDeg)
    {
        if (System.Math.Abs(yawDeg) >= 90 || System.Math.Abs(pitchDeg) >= 90) return null;
        var f = FocalLengthPx(widthPx, hfovDeg);
        double y = yawDeg * Deg, p = pitchDeg * Deg;
        var dx = System.Math.Sin(y) * System.Math.Cos(p);
        var dy = System.Math.Sin(p);
        var dz = System.Math.Cos(y) * System.Math.Cos(p);
        if (dz <= 0) return null;
        return (f * dx / dz, -f * dy / dz);
    }

    public static (double Yaw, double Pitch) ScreenOffsetToAngle(double xPx, double yPx, double widthPx, double hfovDeg)
    {
        var f = FocalLengthPx(widthPx, hfovDeg);
        var yaw = System.Math.Atan2(xPx, f);
        var pitch = System.Math.Atan2(-yPx, System.Math.Sqrt(xPx * xPx + f * f));
        return (yaw / Deg, pitch / Deg);
    }

    /// <summary>兩個視線方向之間的大圓夾角（度）。</summary>
    public static double AngularDistance(double yaw1, double pitch1, double yaw2, double pitch2)
    {
        double p1 = pitch1 * Deg, p2 = pitch2 * Deg, dy = (yaw2 - yaw1) * Deg;
        var c = System.Math.Sin(p1) * System.Math.Sin(p2) + System.Math.Cos(p1) * System.Math.Cos(p2) * System.Math.Cos(dy);
        return System.Math.Acos(System.Math.Clamp(c, -1, 1)) / Deg;
    }

    /// <summary>物體實際大小 → 視角大小（度）。</summary>
    public static double AngularSize(double size, double distance)
        => 2 * System.Math.Atan(size / 2 / distance) / Deg;
}
