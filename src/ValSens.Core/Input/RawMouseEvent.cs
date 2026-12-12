namespace ValSens.Core.Input;

/// <summary>
/// 一筆原始滑鼠輸入（平台無關）。
/// TimeUs：相對於擷取開始的微秒（Windows 上由 QueryPerformanceCounter 取得，是收到訊息的時間，不是硬體時間）。
/// Dx / Dy：原始 counts。Dx 正 = 右；Dy 正 = 下（Windows 慣例）。
/// Background：本程式不在前景時收到的封包。Windows 11 會把背景接收限速在約 125 Hz 並合併封包，
/// 總量正確但時間解析度不足，測試資料中必須標記。
/// </summary>
public readonly record struct RawMouseEvent(
    long TimeUs, int Dx, int Dy, MouseButtonChange Buttons = MouseButtonChange.None, long DeviceId = 0, bool Background = false)
{
    public double TimeMs => TimeUs / 1000.0;
    public bool HasMotion => Dx != 0 || Dy != 0;
}

[Flags]
public enum MouseButtonChange : ushort
{
    None = 0,
    LeftDown = 0x0001,
    LeftUp = 0x0002,
    RightDown = 0x0004,
    RightUp = 0x0008,
    MiddleDown = 0x0010,
    MiddleUp = 0x0020,
    Button4Down = 0x0040,
    Button4Up = 0x0080,
    Button5Down = 0x0100,
    Button5Up = 0x0200,
    Wheel = 0x0400,
}

/// <summary>輸入來源的品質分級，每個 Session 都會記錄。</summary>
public enum InputQuality
{
    /// <summary>原生 Raw Input，相對移動，DPI 校準通過。</summary>
    VerifiedRaw,
    /// <summary>原生 Raw Input，但尚未校準或校準偏差過大。</summary>
    RawUncalibrated,
    /// <summary>非 raw 來源或偵測到絕對座標輸入（遠端桌面、繪圖板等），僅供參考。</summary>
    Reference,
}
