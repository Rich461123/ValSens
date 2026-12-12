namespace ValSens.Core.Testing;

/// <summary>目標在場景中的擺放限制：目標不能落在地面以下（會被擋住而無法點擊）。</summary>
public static class TargetPlacement
{
    /// <summary>起始視角允許的最高仰角。</summary>
    public const double MaxStartPitchDeg = 12;

    /// <summary>
    /// 起始視角是否可以出目標：不低於最低目標高度、不高於 12°。
    /// 在此範圍內，向下的目標翻轉成向上後一定在地面以上，不必改變目標距離。
    /// </summary>
    public static bool StartPitchOk(double startPitch, double minTargetPitch)
        => startPitch >= minTargetPitch && startPitch <= MaxStartPitchDeg;

    /// <summary>目標的相對高度：絕對高度低於 minTargetPitch（或高於 45°）時上下翻轉；仍太低（起始視角不合規）時才拉到最低高度。</summary>
    public static double SafeRelativePitch(double startPitch, double relPitch, double minTargetPitch)
    {
        var abs = startPitch + relPitch;
        if (abs < minTargetPitch || abs > 45) relPitch = -relPitch;
        if (startPitch + relPitch < minTargetPitch) relPitch = minTargetPitch - startPitch;
        return relPitch;
    }
}
