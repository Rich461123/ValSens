using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ValSens.Core.Input;
using static ValSens.Input.Windows.NativeMethods;

namespace ValSens.Input.Windows;

/// <summary>擷取視窗的形式。</summary>
public enum CaptureWindowMode
{
    /// <summary>
    /// 自有的可見視窗。只有本程式的視窗在前景時，Windows 11 才會送出完整回報率的 raw input；
    /// 背景程式會被系統限制在約 125 Hz 並合併封包（KB5028185 起）。量測一律使用此模式。
    /// </summary>
    ForegroundWindow,

    /// <summary>隱藏的僅訊息視窗，永遠是背景接收（會被限速）。僅供自動測試使用。</summary>
    MessageOnly,
}

/// <summary>
/// Windows Raw Input 滑鼠擷取。
/// - 在專屬執行緒上建立視窗並註冊滑鼠 raw input（RIDEV_INPUTSINK：背景時也接收，但會被標記）。
/// - 每個 WM_INPUT 封包立即以 QueryPerformanceCounter 打時間戳，放入無鎖佇列；與畫面更新率完全無關。
/// - 每個封包依 WM_INPUT 的 wParam（RIM_INPUT / RIM_INPUTSINK）標記是否為前景接收。
/// - 只讀取相對移動 counts，與 VALORANT 讀取滑鼠的方式相同；不經過 Windows 指標速度或加速。
/// 同一時間只能有一個實例（Win32 視窗程序為靜態回呼）。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class RawInputCapture : IDisposable
{
    private const string ClassName = "ValSensRawInputWindow";
    private static RawInputCapture? s_active;

    private readonly CaptureWindowMode _mode;
    private readonly string _title;
    private readonly string _message;
    private readonly ConcurrentQueue<RawMouseEvent> _queue = new();
    private readonly ConcurrentQueue<int> _keys = new();
    private readonly ConcurrentDictionary<long, string> _deviceNames = new();
    private readonly ManualResetEventSlim _ready = new();
    private Thread? _thread;
    private nint _hwnd;
    private long _startTicks;
    private Exception? _startError;
    private long _absoluteEvents;
    private long _totalPackets;
    private long _backgroundPackets;
    private volatile bool _closeRequested;

    public const string BackendName = "win32-rawinput";

    public RawInputCapture(CaptureWindowMode mode = CaptureWindowMode.ForegroundWindow,
        string title = "ValSens 輸入擷取視窗", string? message = null)
    {
        _mode = mode;
        _title = title;
        _message = message ?? "量測時請點一下這個視窗，讓它保持在前景。\r\n\r\n"
            + "Windows 11 只會把完整回報率的滑鼠訊號送給前景視窗；\r\n"
            + "背景程式會被限制在約 125 Hz。\r\n\r\n"
            + "在此視窗中按鍵：空白 = 校準開始/結束　C = 清除校準\r\nR = 歸零　E = 匯出 JSON　Q = 結束";
    }

    /// <summary>擷取開始時的 Stopwatch 時間戳；RawMouseEvent.TimeUs 以此為 0。</summary>
    public long StartTimestamp => _startTicks;

    /// <summary>收到的絕對座標封包數（遠端桌面、繪圖板、部分虛擬機）。&gt; 0 表示輸入品質只能列為 Reference。</summary>
    public long AbsoluteEventCount => Interlocked.Read(ref _absoluteEvents);

    public long TotalPackets => Interlocked.Read(ref _totalPackets);

    /// <summary>在背景接收（被 Windows 限速合併）的封包數。</summary>
    public long BackgroundPackets => Interlocked.Read(ref _backgroundPackets);

    public IReadOnlyDictionary<long, string> DeviceNames => _deviceNames;

    public bool IsRunning => _thread is { IsAlive: true };

    /// <summary>使用者是否關閉了擷取視窗。</summary>
    public bool CloseRequested => _closeRequested;

    /// <summary>擷取視窗目前是否為前景視窗。</summary>
    public bool IsForeground => _hwnd != 0 && GetForegroundWindow() == _hwnd;

    /// <summary>目前時間（相對擷取開始的微秒），與事件時間戳同一時基。</summary>
    public long NowUs => ToUs(Stopwatch.GetTimestamp());

    public void Start()
    {
        if (Interlocked.CompareExchange(ref s_active, this, null) != null)
            throw new InvalidOperationException("同一時間只能有一個 RawInputCapture");
        _startTicks = Stopwatch.GetTimestamp();
        _thread = new Thread(MessageLoop) { IsBackground = true, Name = "RawInput", Priority = ThreadPriority.Highest };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait();
        if (_startError != null)
        {
            s_active = null;
            throw new InvalidOperationException("無法啟動 Raw Input 擷取", _startError);
        }
    }

    /// <summary>取出目前佇列中的所有事件（依時間順序）。</summary>
    public int Drain(ICollection<RawMouseEvent> into)
    {
        var n = 0;
        while (_queue.TryDequeue(out var e)) { into.Add(e); n++; }
        return n;
    }

    /// <summary>取出擷取視窗收到的按鍵（Win32 虛擬鍵碼）。</summary>
    public bool TryReadKey(out int virtualKey) => _keys.TryDequeue(out virtualKey);

    /// <summary>嘗試把擷取視窗帶到前景（Windows 可能拒絕，需使用者點一下視窗）。</summary>
    public bool BringToFront() => _hwnd != 0 && SetForegroundWindow(_hwnd);

    public void Stop()
    {
        if (_hwnd != 0) PostMessageW(_hwnd, WM_APP_STOP, 0, 0);
        _thread?.Join(2000);
        _thread = null;
        Interlocked.CompareExchange(ref s_active, null, this);
    }

    public void Dispose()
    {
        Stop();
        _ready.Dispose();
    }

    private long ToUs(long ticks) => (ticks - _startTicks) * 1_000_000 / Stopwatch.Frequency;

    private void MessageLoop()
    {
        var hInstance = GetModuleHandleW(null);
        var classPtr = Marshal.StringToHGlobalUni(ClassName);
        try
        {
            var wc = new WNDCLASSEXW
            {
                Size = (uint)sizeof(WNDCLASSEXW),
                WndProc = &WndProc,
                Instance = hInstance,
                Cursor = LoadCursorW(0, IDC_ARROW),
                Background = COLOR_WINDOW + 1,
                ClassName = (char*)classPtr,
            };
            if (RegisterClassExW(wc) == 0 && Marshal.GetLastPInvokeError() != 1410 /* ERROR_CLASS_ALREADY_EXISTS */)
                throw new InvalidOperationException($"RegisterClassEx 失敗：{Marshal.GetLastPInvokeError()}");

            _hwnd = _mode == CaptureWindowMode.MessageOnly
                ? CreateWindowExW(0, ClassName, _title, 0, 0, 0, 0, 0, HWND_MESSAGE, 0, hInstance, 0)
                : CreateWindowExW(WS_EX_TOPMOST, ClassName, _title, WS_OVERLAPPEDWINDOW | WS_VISIBLE,
                    CW_USEDEFAULT, CW_USEDEFAULT, 560, 260, 0, 0, hInstance, 0);
            if (_hwnd == 0) throw new InvalidOperationException($"CreateWindowEx 失敗：{Marshal.GetLastPInvokeError()}");
            if (_mode == CaptureWindowMode.ForegroundWindow) SetForegroundWindow(_hwnd);

            if (!Register())
                throw new InvalidOperationException($"RegisterRawInputDevices 失敗：{Marshal.GetLastPInvokeError()}");
        }
        catch (Exception ex)
        {
            _startError = ex;
            _ready.Set();
            Marshal.FreeHGlobal(classPtr);
            return;
        }
        _ready.Set();

        while (GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            TranslateMessage(msg);
            DispatchMessageW(msg);
        }

        var remove = new RAWINPUTDEVICE { UsagePage = 0x01, Usage = 0x02, Flags = RIDEV_REMOVE, Target = 0 };
        RegisterRawInputDevices(&remove, 1, (uint)sizeof(RAWINPUTDEVICE));
        if (_hwnd != 0) DestroyWindow(_hwnd);
        _hwnd = 0;
        UnregisterClassW(ClassName, hInstance);
        Marshal.FreeHGlobal(classPtr);
    }

    [UnmanagedCallersOnly]
    private static nint WndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        var self = s_active;
        if (self == null) return DefWindowProcW(hwnd, msg, wParam, lParam);
        switch (msg)
        {
            case WM_INPUT:
                self.OnRawInput(lParam, background: wParam == RIM_INPUTSINK);
                return DefWindowProcW(hwnd, msg, wParam, lParam); // 必須呼叫以讓系統釋放 raw input 資源
            case WM_KEYDOWN:
                self._keys.Enqueue((int)wParam);
                return 0;
            case WM_PAINT:
                self.Paint(hwnd);
                return 0;
            case WM_CLOSE:
                // 使用者關閉視窗：通知主程式結束，由 Stop() 統一清理
                self._closeRequested = true;
                return 0;
            case WM_APP_STOP:
                PostQuitMessage(0);
                return 0;
            case WM_APP_REREGISTER:
                self.Register();
                return 0;
            default:
                return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
    }

    private bool Register()
    {
        var dev = new RAWINPUTDEVICE { UsagePage = 0x01, Usage = 0x02, Flags = RIDEV_INPUTSINK, Target = _hwnd };
        return RegisterRawInputDevices(&dev, 1, (uint)sizeof(RAWINPUTDEVICE));
    }

    /// <summary>
    /// 檢查本程式的滑鼠 raw input 是否仍登記在擷取視窗上。
    /// Windows 每個程式每種裝置只能有一個目標視窗；其他元件（例如 GLFW 的游標鎖定）登記時會搶走。
    /// </summary>
    public bool IsRegistered
    {
        get
        {
            const int Max = 16;
            var buf = stackalloc RAWINPUTDEVICE[Max];
            uint count = Max;
            var n = GetRegisteredRawInputDevices(buf, ref count, (uint)sizeof(RAWINPUTDEVICE));
            if (n == uint.MaxValue) return false;
            for (var i = 0; i < n; i++)
                if (buf[i].UsagePage == 0x01 && buf[i].Usage == 0x02) return buf[i].Target == _hwnd && _hwnd != 0;
            return false;
        }
    }

    /// <summary>若登記被搶走則在擷取執行緒上重新登記；回傳呼叫前是否仍正常。</summary>
    public bool EnsureRegistered()
    {
        if (IsRegistered) return true;
        Interlocked.Increment(ref _reRegistrations);
        if (_hwnd != 0) PostMessageW(_hwnd, WM_APP_REREGISTER, 0, 0);
        return false;
    }

    private long _reRegistrations;

    /// <summary>登記被搶走而重新登記的次數（應為 0）。</summary>
    public long ReRegistrations => Interlocked.Read(ref _reRegistrations);

    private void Paint(nint hwnd)
    {
        PAINTSTRUCT ps;
        var hdc = BeginPaint(hwnd, &ps);
        RECT rc;
        GetClientRect(hwnd, &rc);
        rc.Left += 16; rc.Top += 16; rc.Right -= 16; rc.Bottom -= 16;
        fixed (char* text = _message)
            _ = DrawTextW(hdc, text, _message.Length, &rc, DT_WORDBREAK);
        EndPaint(hwnd, &ps);
    }

    private void OnRawInput(nint hRawInput, bool background)
    {
        var ts = Stopwatch.GetTimestamp();
        const int BufSize = 64;
        var buf = stackalloc byte[BufSize];
        uint size = BufSize;
        var got = GetRawInputData(hRawInput, RID_INPUT, buf, ref size, (uint)sizeof(RAWINPUTHEADER));
        if (got == uint.MaxValue || got < sizeof(RAWINPUTHEADER) + sizeof(RAWMOUSE)) return;

        var header = (RAWINPUTHEADER*)buf;
        if (header->Type != RIM_TYPEMOUSE) return;
        var mouse = (RAWMOUSE*)(buf + sizeof(RAWINPUTHEADER));
        Interlocked.Increment(ref _totalPackets);
        if (background) Interlocked.Increment(ref _backgroundPackets);

        var deviceId = (long)header->Device;
        if (!_deviceNames.ContainsKey(deviceId)) _deviceNames[deviceId] = QueryDeviceName(header->Device);

        int dx = 0, dy = 0;
        if ((mouse->Flags & MOUSE_MOVE_ABSOLUTE) != 0)
            Interlocked.Increment(ref _absoluteEvents); // 絕對座標不是 counts，不納入
        else
        {
            dx = mouse->LastX;
            dy = mouse->LastY;
        }
        var buttons = (MouseButtonChange)(mouse->ButtonFlags & 0x07FF);
        if (dx == 0 && dy == 0 && buttons == MouseButtonChange.None) return;
        _queue.Enqueue(new RawMouseEvent(ToUs(ts), dx, dy, buttons, deviceId, background));
    }

    private static string QueryDeviceName(nint device)
    {
        if (device == 0) return "(合成或未知裝置)";
        uint chars = 0;
        GetRawInputDeviceInfoW(device, RIDI_DEVICENAME, null, ref chars);
        if (chars == 0 || chars > 1024) return $"0x{device:X}";
        var buf = stackalloc char[(int)chars];
        var n = GetRawInputDeviceInfoW(device, RIDI_DEVICENAME, buf, ref chars);
        return n == uint.MaxValue ? $"0x{device:X}" : new string(buf).TrimEnd('\0');
    }
}
