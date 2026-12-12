using Raylib_cs;

namespace ValSens.App.Ui;

/// <summary>深色 FPS 電競風格配色。</summary>
internal static class Theme
{
    public static readonly Color Background = new(15, 25, 35, 255);
    public static readonly Color Panel = new(24, 34, 46, 255);
    public static readonly Color PanelLight = new(32, 45, 60, 255);
    public static readonly Color Line = new(52, 66, 82, 255);
    public static readonly Color Text = new(236, 232, 225, 255);
    public static readonly Color Muted = new(139, 151, 163, 255);
    public static readonly Color Accent = new(255, 70, 85, 255);
    public static readonly Color AccentDark = new(190, 45, 60, 255);
    public static readonly Color Good = new(74, 222, 128, 255);
    public static readonly Color Warn = new(250, 204, 21, 255);
    public static readonly Color Orange = new(251, 146, 60, 255);
    public static readonly Color Bad = new(248, 113, 113, 255);
    public static readonly Color Cyan = new(45, 212, 191, 255);
    public static readonly Color Crosshair = new(45, 246, 198, 255);
    /// <summary>目標顏色（設定可改，對應 VALORANT 的敵人外框色：紅 / 黃 / 紫）。</summary>
    public static Color Target
    {
        get
        {
            var (r, g, b) = AppSettings.TargetColors[Math.Clamp(AppSettings.Current.TargetColorIndex, 0, AppSettings.TargetColors.Length - 1)];
            return new Color(r, g, b, (byte)255);
        }
    }
    public static readonly Color Overlay = new(0, 0, 0, 170);
}
