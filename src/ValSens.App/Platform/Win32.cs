using System.Runtime.InteropServices;

namespace ValSens.App.Platform;

/// <summary>App 使用的少量 Win32 API：游標鎖定、前景切換、合成輸入（僅自我測試用）。</summary>
internal static unsafe partial class Win32
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ClipCursor(RECT* rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetClientRect(nint hwnd, RECT* rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ClientToScreen(nint hwnd, POINT* point);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetCursorPos(int x, int y);

    [LibraryImport("user32.dll")]
    public static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    public static partial int ShowCursor([MarshalAs(UnmanagedType.Bool)] bool show);

    // ---- 合成輸入（僅 --input-check 自我測試）----
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput { public int Dx, Dy; public uint MouseData, Flags, Time; public nint ExtraInfo; }

    [StructLayout(LayoutKind.Explicit)]
    private struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public MouseInput Mouse; }

    [LibraryImport("user32.dll")]
    private static partial uint SendInput(uint count, Input* inputs, int size);

    /// <summary>注入一筆滑鼠輸入（只給 --smoke 用）。回傳 false 表示系統拒絕（例如反作弊程式執行中會擋下模擬輸入）。</summary>
    public static bool InjectMouse(int dx, int dy, uint flags = 0x0001)
    {
        var input = new Input { Type = 0, Mouse = new MouseInput { Dx = dx, Dy = dy, Flags = flags } };
        return SendInput(1, &input, sizeof(Input)) == 1;
    }

    public const uint MouseLeftDown = 0x0002;
    public const uint MouseLeftUp = 0x0004;

    /// <summary>
    /// 把系統游標鎖在視窗中央（不使用 GLFW 的 cursor-disabled 模式，因為它會登記自己的 raw input 而搶走本程式的登記）。
    /// 視角完全由 raw input counts 決定，游標位置不參與計算。
    /// </summary>
    public static void LockCursorToCenter(nint hwnd)
    {
        RECT rc;
        if (!GetClientRect(hwnd, &rc)) return;
        var p = new POINT { X = (rc.Right - rc.Left) / 2, Y = (rc.Bottom - rc.Top) / 2 };
        ClientToScreen(hwnd, &p);
        var clip = new RECT { Left = p.X, Top = p.Y, Right = p.X + 1, Bottom = p.Y + 1 };
        ClipCursor(&clip);
        SetCursorPos(p.X, p.Y);
    }

    public static void UnlockCursor() => ClipCursor(null);
}
