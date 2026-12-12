using System.Runtime.InteropServices;
using ValSens.Core.Input;
using ValSens.Input.Windows;

namespace ValSens.Probe;

/// <summary>
/// 端對端自我測試：以 SendInput 注入已知的相對移動，驗證 Raw Input 擷取管線。
///
/// 注意：Windows 會把「快速連續注入」的移動合併成較少的封包（總量不變），
/// 因此本測試分兩部分：
///   1. 守恆測試：快速注入，驗證各方向 counts 總量完全一致（無遺失、無重複）。
///   2. 逐筆測試：放慢注入，驗證每個封包的數值與順序完全一致。
/// 實體滑鼠每個 USB 回報各自產生一個封包，其回報率需以實際滑鼠在診斷畫面中驗證。
/// 注入的移動正負相抵，游標最後回到原處附近。測試期間請勿移動滑鼠。
/// </summary>
internal static partial class SelfTest
{
    public static int Run()
    {
        Console.WriteLine("Raw Input 端對端自我測試（SendInput 注入 → WM_INPUT 擷取）");
        Console.WriteLine("測試期間請勿移動滑鼠。");
        using var cap = new RawInputCapture(CaptureWindowMode.ForegroundWindow, "ValSens 自我測試", "自我測試中，請勿移動滑鼠…");
        cap.Start();
        cap.BringToFront();
        Thread.Sleep(300);
        Console.WriteLine(cap.IsForeground ? "  擷取視窗：前景" : "  擷取視窗：背景（Windows 未允許切到前景，封包會被合併，但總量仍須正確）");
        cap.Drain(new List<RawMouseEvent>());

        var checks = new List<(string Name, bool Ok, string Detail)>();

        // ---- 1. 守恆測試：X +7 ×40、Y −5 ×40、X −7 ×40、Y +5 ×40，每 ~1 ms 一筆 ----
        var fast = new List<(int Dx, int Dy)>();
        fast.AddRange(Enumerable.Repeat((7, 0), 40));
        fast.AddRange(Enumerable.Repeat((0, -5), 40));
        fast.AddRange(Enumerable.Repeat((-7, 0), 40));
        fast.AddRange(Enumerable.Repeat((0, 5), 40));
        var got = Inject(cap, fast, delayMs: 1);
        checks.Add(("守恆：X 正向總量 = +280", got.Where(e => e.Dx > 0).Sum(e => e.Dx) == 280, $"{got.Where(e => e.Dx > 0).Sum(e => e.Dx)}"));
        checks.Add(("守恆：X 負向總量 = −280", got.Where(e => e.Dx < 0).Sum(e => e.Dx) == -280, $"{got.Where(e => e.Dx < 0).Sum(e => e.Dx)}"));
        checks.Add(("守恆：Y 正向總量 = +200", got.Where(e => e.Dy > 0).Sum(e => e.Dy) == 200, $"{got.Where(e => e.Dy > 0).Sum(e => e.Dy)}"));
        checks.Add(("守恆：Y 負向總量 = −200", got.Where(e => e.Dy < 0).Sum(e => e.Dy) == -200, $"{got.Where(e => e.Dy < 0).Sum(e => e.Dy)}"));
        checks.Add(("守恆：無重複封包", got.Count <= fast.Count, $"送出 {fast.Count}，收到 {got.Count}，其中背景 {got.Count(e => e.Background)}"));
        checks.Add(("守恆：時間戳單調遞增", Monotonic(got), ""));

        // ---- 2. 逐筆測試：每 25 ms 一筆，數值各不相同 ----
        var slow = new List<(int Dx, int Dy)> { (3, 0), (-1, 0), (0, 4), (0, -2), (11, -6), (-13, 4), (1, 1), (-1, -1) };
        var got2 = Inject(cap, slow, delayMs: 25);
        checks.Add(("逐筆：封包數一致", got2.Count == slow.Count, $"送出 {slow.Count}，收到 {got2.Count}"));
        checks.Add(("逐筆：數值與順序完全一致", got2.Select(e => (e.Dx, e.Dy)).SequenceEqual(slow), string.Join(" ", got2.Select(e => $"({e.Dx},{e.Dy})"))));
        checks.Add(("逐筆：時間間隔約 25 ms", got2.Count >= 2 && Intervals(got2).All(d => d is > 15 and < 60), string.Join(" ", Intervals(got2).Select(d => $"{d:0.0}"))));

        checks.Add(("無絕對座標封包", cap.AbsoluteEventCount == 0, $"{cap.AbsoluteEventCount}"));
        cap.Stop();

        foreach (var (name, ok, detail) in checks)
            Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {name}  {detail}");
        var allOk = checks.All(c => c.Ok);
        Console.WriteLine(allOk ? "結果：全部通過" : "結果：有項目失敗");
        return allOk ? 0 : 1;
    }

    /// <summary>注入並收集裝置代號 0（SendInput）的移動封包；實體裝置封包另外回報並排除。</summary>
    private static List<RawMouseEvent> Inject(RawInputCapture cap, List<(int Dx, int Dy)> plan, int delayMs)
    {
        foreach (var (dx, dy) in plan)
        {
            Send(dx, dy);
            Thread.Sleep(delayMs);
        }
        Thread.Sleep(150);
        var sink = new List<RawMouseEvent>();
        cap.Drain(sink);
        var others = sink.Count(e => e.DeviceId != 0);
        if (others > 0) Console.WriteLine($"  （排除實體裝置封包 {others} 筆；請勿在測試期間移動滑鼠）");
        if (Environment.GetEnvironmentVariable("VALSENS_SELFTEST_DUMP") == "1")
            foreach (var e in sink) Console.WriteLine($"    t={e.TimeUs} dx={e.Dx} dy={e.Dy} dev={e.DeviceId:X}");
        return sink.Where(e => e.HasMotion && e.DeviceId == 0).ToList();
    }

    private static bool Monotonic(List<RawMouseEvent> e) => e.Zip(e.Skip(1)).All(p => p.Second.TimeUs >= p.First.TimeUs);

    private static IEnumerable<double> Intervals(List<RawMouseEvent> e) => e.Zip(e.Skip(1)).Select(p => (p.Second.TimeUs - p.First.TimeUs) / 1000.0);

    private const uint InputMouse = 0;
    private const uint MouseEventMove = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public MouseInput Mouse;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial uint SendInput(uint count, [In] Input[] inputs, int size);

    private static void Send(int dx, int dy)
    {
        var input = new[] { new Input { Type = InputMouse, Mouse = new MouseInput { Dx = dx, Dy = dy, Flags = MouseEventMove } } };
        if (SendInput(1, input, Marshal.SizeOf<Input>()) != 1)
            throw new InvalidOperationException($"SendInput 失敗：{Marshal.GetLastPInvokeError()}");
    }
}
