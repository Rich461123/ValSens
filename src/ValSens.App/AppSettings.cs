using System.Text.Json;
using ValSens.Core.Testing;

namespace ValSens.App;

/// <summary>準心樣式。</summary>
internal enum CrosshairStyle { GapCross = 0, SolidCross = 1, Dot = 2, CrossDot = 3 }

/// <summary>準心設定（像素以 1080p 為基準，依解析度等比例縮放）。</summary>
internal sealed class CrosshairSettings
{
    public CrosshairStyle Style { get; set; } = CrosshairStyle.GapCross;
    /// <summary>線長（像素）。</summary>
    public int Length { get; set; } = 7;
    public int Thickness { get; set; } = 2;
    /// <summary>中心空隙（像素；實心十字忽略）。</summary>
    public int Gap { get; set; } = 3;
    /// <summary>圓點半徑（像素）。</summary>
    public int DotSize { get; set; } = 2;
    public int ColorIndex { get; set; }
    public bool Outline { get; set; } = true;

    public static string[] StyleNames => [L.T("十字（中空）"), L.T("實心十字"), L.T("圓點"), L.T("十字 + 圓點")];
    public static string[] ColorNames => [L.T("青綠"), L.T("綠"), L.T("白"), L.T("黃"), L.T("紅"), L.T("洋紅")];
    public static readonly (byte R, byte G, byte B)[] Colors =
        [(45, 246, 198), (80, 250, 80), (255, 255, 255), (250, 230, 60), (255, 70, 85), (250, 80, 250)];

    public void Clamp()
    {
        if (!Enum.IsDefined(Style)) Style = CrosshairStyle.GapCross;
        Length = Math.Clamp(Length, 1, 30);
        Thickness = Math.Clamp(Thickness, 1, 10);
        Gap = Math.Clamp(Gap, 0, 30);
        DotSize = Math.Clamp(DotSize, 1, 10);
        ColorIndex = Math.Clamp(ColorIndex, 0, Colors.Length - 1);
    }
}

/// <summary>使用者偏好，存在資料夾的 settings.json。檔案損毀或不存在時使用預設值。</summary>
internal sealed class AppSettings
{
    private string _path = "";
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>目前生效的設定（繪製準心等靜態程式使用）。</summary>
    public static AppSettings Current { get; private set; } = new();

    public TrackingLevel TrackingLevel { get; set; } = TrackingLevel.Medium;
    public CrosshairSettings Crosshair { get; set; } = new();
    /// <summary>解析度；0 = 使用螢幕原生解析度。</summary>
    public int ResolutionWidth { get; set; }
    public int ResolutionHeight { get; set; }
    /// <summary>目標顏色。</summary>
    public int TargetColorIndex { get; set; }
    public static string[] TargetColorNames => [L.T("紅（預設）"), L.T("黃"), L.T("紫"), L.T("青"), L.T("白")];
    public static readonly (byte R, byte G, byte B)[] TargetColors = [(255, 70, 85), (240, 220, 40), (200, 90, 255), (40, 220, 230), (240, 240, 240)];

    /// <summary>介面語言（BCP 47，如 zh-TW、en）；空字串 = 依系統語言。</summary>
    public string Language { get; set; } = "";

    /// <summary>每一題結束後，視角自動回到正前方（0°）。</summary>
    public bool ResetViewAfterTrial { get; set; } = true;

    public static AppSettings Load(string path)
    {
        AppSettings s;
        try
        {
            s = File.Exists(path) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path)) ?? new AppSettings() : new AppSettings();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Log.Error($"讀取設定失敗，使用預設值：{e.Message}");
            s = new AppSettings();
        }
        if (!Enum.IsDefined(s.TrackingLevel)) s.TrackingLevel = TrackingLevel.Medium;
        s.Crosshair ??= new CrosshairSettings();
        s.Crosshair.Clamp();
        s.TargetColorIndex = Math.Clamp(s.TargetColorIndex, 0, TargetColors.Length - 1);
        s.Language ??= "";
        if (s.ResolutionWidth < 640 || s.ResolutionHeight < 360) (s.ResolutionWidth, s.ResolutionHeight) = (0, 0);
        s._path = path;
        Current = s;
        return s;
    }

    public void Save()
    {
        try
        {
            File.WriteAllText(_path, JsonSerializer.Serialize(this, Indented));
        }
        catch (IOException e)
        {
            Log.Error($"儲存設定失敗：{e.Message}");
        }
    }
}
