using Raylib_cs;
using ValSens.App.Platform;
using ValSens.Core.Input;
using ValSens.Input.Windows;

namespace ValSens.App.Diagnostics;

/// <summary>
/// --input-check：在真實的 raylib 視窗中驗證輸入管線（自動化，不需使用者操作）。
/// 1. raylib 視窗在前景時，擷取執行緒（另一個隱藏視窗）收到的封包是否為前景、完整、不合併。
/// 2. 自製的游標鎖定（ClipCursor）不會影響 raw input 登記。
/// 3. raylib 的 DisableCursor() 是否會搶走登記（若會，必須避免使用），以及 EnsureRegistered 能否修復。
/// 4. 合成點擊的按鍵事件能被收到。
/// </summary>
internal static unsafe class InputCheck
{
    public static int Run(string reportPath)
    {
        var lines = new List<string>();
        var ok = true;
        void Check(string name, bool pass, string detail = "")
        {
            ok &= pass;
            lines.Add($"{(pass ? "PASS" : "FAIL")}  {name}  {detail}");
        }
        void Info(string s) => lines.Add($"INFO  {s}");

        Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
        Raylib.InitWindow(800, 500, "ValSens input check");
        var hwnd = (nint)Raylib.GetWindowHandle();
        using var cap = new RawInputCapture(CaptureWindowMode.MessageOnly);
        cap.Start();
        Win32.SetForegroundWindow(hwnd);
        PumpFrames(30);
        Info($"raylib 視窗在前景：{Win32.GetForegroundWindow() == hwnd}");
        Check("初始登記在擷取視窗", cap.IsRegistered);

        // ---- 1. 自製游標鎖定 + 快速注入 ----
        Win32.LockCursorToCenter(hwnd);
        Raylib.HideCursor();
        PumpFrames(5);
        Check("自製游標鎖定後登記仍正常", cap.IsRegistered);
        Drain(cap);
        var fast = Inject(cap, Enumerable.Repeat((7, 0), 80).Concat(Enumerable.Repeat((-7, 0), 80)).ToList(), 1);
        var fg = fast.Count(e => !e.Background);
        Check("快速注入：總量守恆", fast.Where(e => e.Dx > 0).Sum(e => e.Dx) == 560 && fast.Where(e => e.Dx < 0).Sum(e => e.Dx) == -560,
            $"+{fast.Where(e => e.Dx > 0).Sum(e => e.Dx)} / {fast.Where(e => e.Dx < 0).Sum(e => e.Dx)}");
        Check("快速注入：全部為前景封包（未被 Windows 限速）", fast.Count > 0 && fg == fast.Count, $"前景 {fg} / {fast.Count}");
        Check("快速注入：封包未被合併", fast.Count == 160, $"送出 160，收到 {fast.Count}");

        // ---- 2. 合成點擊 ----
        Drain(cap);
        Win32.InjectMouse(0, 0, Win32.MouseLeftDown);
        Win32.InjectMouse(0, 0, Win32.MouseLeftUp);
        var clicks = Collect(cap, 150);
        Check("點擊事件可收到（按下 / 放開）",
            clicks.Any(e => e.Buttons.HasFlag(MouseButtonChange.LeftDown)) && clicks.Any(e => e.Buttons.HasFlag(MouseButtonChange.LeftUp)));

        // ---- 3. raylib DisableCursor 的影響 ----
        Win32.UnlockCursor();
        Raylib.DisableCursor();
        PumpFrames(5);
        var stolen = !cap.IsRegistered;
        Info($"raylib DisableCursor() 搶走登記：{stolen}（若為 true，App 必須改用自製游標鎖定）");
        Raylib.EnableCursor();
        PumpFrames(5);
        cap.EnsureRegistered();
        PumpFrames(5);
        Check("EnsureRegistered 可修復登記", cap.IsRegistered);
        Drain(cap);
        var after = Inject(cap, [(5, 0), (-5, 0)], 20);
        Check("修復後仍可收到封包", after.Sum(e => Math.Abs(e.Dx)) == 10, $"{after.Count} 筆");

        cap.Stop();
        Raylib.CloseWindow();
        lines.Add(ok ? "RESULT PASS" : "RESULT FAIL");
        File.WriteAllLines(reportPath, lines);
        return ok ? 0 : 1;
    }

    private static void PumpFrames(int n)
    {
        for (var i = 0; i < n; i++)
        {
            Raylib.BeginDrawing();
            Raylib.ClearBackground(Color.DarkGray);
            Raylib.EndDrawing();
        }
    }

    private static void Drain(RawInputCapture cap)
    {
        Thread.Sleep(50);
        PumpFrames(2);
        cap.Drain(new List<RawMouseEvent>());
    }

    private static List<RawMouseEvent> Inject(RawInputCapture cap, List<(int Dx, int Dy)> plan, int delayMs)
    {
        // 注入在背景執行緒進行，主執行緒持續繪製（模擬真實 App 的情況）
        var task = Task.Run(() =>
        {
            foreach (var (dx, dy) in plan)
            {
                Win32.InjectMouse(dx, dy);
                Thread.Sleep(delayMs);
            }
        });
        while (!task.IsCompleted) PumpFrames(1);
        return Collect(cap, 150).Where(e => e.HasMotion && e.DeviceId == 0).ToList();
    }

    private static List<RawMouseEvent> Collect(RawInputCapture cap, int waitMs)
    {
        var end = Environment.TickCount64 + waitMs;
        while (Environment.TickCount64 < end) PumpFrames(1);
        var list = new List<RawMouseEvent>();
        cap.Drain(list);
        return list;
    }
}
