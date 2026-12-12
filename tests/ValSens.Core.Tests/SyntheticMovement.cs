using ValSens.Core.Input;
using ValSens.Core.Math;

namespace ValSens.Core.Tests;

/// <summary>
/// 單元測試用的合成滑鼠移動產生器（minimum-jerk 軌跡，人類手臂移動的標準模型）。
/// 僅用於驗證演算法，不會出現在任何使用者資料或推薦結果中。
/// </summary>
internal sealed class SyntheticMovement
{
    private readonly double _sens;
    private readonly int _pollingHz;
    private readonly List<(double StartMs, double DurMs, double DYaw, double DPitch)> _segments = [];
    private double _cursorMs;

    public SyntheticMovement(double sens, int pollingHz = 1000, double reactionMs = 180)
    {
        _sens = sens;
        _pollingHz = pollingHz;
        _cursorMs = reactionMs;
    }

    /// <summary>加入一段移動（角度相對目前位置）。</summary>
    public SyntheticMovement Move(double dYaw, double dPitch, double durationMs)
    {
        _segments.Add((_cursorMs, durationMs, dYaw, dPitch));
        _cursorMs += durationMs;
        return this;
    }

    public SyntheticMovement Pause(double ms)
    {
        _cursorMs += ms;
        return this;
    }

    public double EndMs => _cursorMs;

    /// <summary>以回報率取樣，累積位置四捨五入成整數 counts（如同真實感測器）。</summary>
    public List<RawMouseEvent> Events(long startUs = 1_000_000)
    {
        var degX = SensitivityModel.DegPerCount(_sens, Axis.Yaw);
        var degY = SensitivityModel.DegPerCount(_sens, Axis.Pitch);
        var period = 1000.0 / _pollingHz;
        var events = new List<RawMouseEvent>();
        long lastX = 0, lastY = 0;
        for (var t = period; t <= _cursorMs + period; t += period)
        {
            var (yaw, pitch) = PositionAt(t);
            var cx = (long)System.Math.Round(yaw / degX);
            var cy = (long)System.Math.Round(-pitch / degY);
            int dx = (int)(cx - lastX), dy = (int)(cy - lastY);
            if (dx != 0 || dy != 0)
                events.Add(new RawMouseEvent(startUs + (long)(t * 1000), dx, dy));
            lastX = cx; lastY = cy;
        }
        return events;
    }

    private (double Yaw, double Pitch) PositionAt(double t)
    {
        double yaw = 0, pitch = 0;
        foreach (var s in _segments)
        {
            var tau = System.Math.Clamp((t - s.StartMs) / s.DurMs, 0, 1);
            var f = 10 * System.Math.Pow(tau, 3) - 15 * System.Math.Pow(tau, 4) + 6 * System.Math.Pow(tau, 5);
            yaw += s.DYaw * f;
            pitch += s.DPitch * f;
        }
        return (yaw, pitch);
    }
}
