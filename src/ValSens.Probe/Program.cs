using System.Globalization;
using System.Text;
using System.Text.Json;
using ValSens.Core.Input;
using ValSens.Core.Math;
using ValSens.Input.Windows;

// ValSens 原生滑鼠輸入診斷工具（Phase 2）
// 以 Windows Raw Input 讀取滑鼠原始 counts，驗證回報率、DPI 與轉向換算。
// 本工具與 VALORANT 完全獨立：不讀取、不修改遊戲任何資料。

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

if (args.Contains("--selftest")) return ValSens.Probe.SelfTest.Run();

Console.WriteLine("ValSens 原生滑鼠輸入診斷（Windows Raw Input）");
Console.WriteLine("──────────────────────────────────────────────");
Console.WriteLine("以下每一題：輸入數字後按 Enter；直接按 Enter = 使用 [ ] 內的預設值。");
Console.WriteLine();
var dpi = Ask("Mouse DPI", 800);
var sens = Ask("VALORANT Sensitivity", 0.35);
var poll = (int)Ask("Polling Rate (Hz)", 1000);
Console.WriteLine();
Console.WriteLine("  DPI 校準：稍後把尺放在滑鼠墊上，讓「滑鼠本體」沿尺移動固定距離（不是游標），量出滑鼠的實際 DPI。");
Console.WriteLine("  請輸入每次要移動的距離。滑鼠墊放得下就好，越長越準（建議 15–20 cm）。");
var calCm = Ask("DPI 校準每次移動距離 (cm)", 10);

using var capture = new RawInputCapture(CaptureWindowMode.ForegroundWindow);
capture.Start();
capture.BringToFront();

var all = new List<RawMouseEvent>(1 << 16);
var recent = new List<RawMouseEvent>(1 << 14);
var calTrials = new List<DpiCalibrationTrial>();
long cumX = 0, cumY = 0, buttonEvents = 0;
var perDevice = new Dictionary<long, (long Events, long X, long Y)>();
(long X, long Y)? calStart = null;
var status = "準備就緒：先快速移動滑鼠 2–3 秒看回報率；要校準 DPI 時再按空白鍵";
var batch = new List<RawMouseEvent>(4096);
var exportDir = Path.Combine(AppContext.BaseDirectory, "probe-exports");

Console.CursorVisible = false;
Console.Clear();
try
{
    var running = true;
    while (running)
    {
        batch.Clear();
        capture.Drain(batch);
        foreach (var e in batch)
        {
            all.Add(e);
            if (e.HasMotion && !e.Background) recent.Add(e); // 回報率只用前景封包計算
            if (e.Buttons != MouseButtonChange.None) buttonEvents++;
            cumX += e.Dx;
            cumY += e.Dy;
            perDevice.TryGetValue(e.DeviceId, out var d);
            perDevice[e.DeviceId] = (d.Events + 1, d.X + e.Dx, d.Y + e.Dy);
        }
        // 只保留最近 3 秒供回報率估計
        var cutoff = capture.NowUs - 3_000_000;
        recent.RemoveAll(e => e.TimeUs < cutoff);

        var keys = new List<ConsoleKey>();
        while (Console.KeyAvailable) keys.Add(Console.ReadKey(intercept: true).Key);
        while (capture.TryReadKey(out var vk)) keys.Add((ConsoleKey)vk); // Win32 虛擬鍵碼與 ConsoleKey 數值相同
        if (capture.CloseRequested) running = false;
        foreach (var key in keys)
        {
            switch (key)
            {
                case ConsoleKey.Spacebar when calStart is null:
                    calStart = (cumX, cumY);
                    status = $"校準中：沿尺移動 {calCm} cm 後再按空白鍵";
                    break;
                case ConsoleKey.Spacebar:
                    var t = new DpiCalibrationTrial(calCm, cumX - calStart.Value.X, cumY - calStart.Value.Y);
                    calTrials.Add(t);
                    calStart = null;
                    status = $"已記錄第 {calTrials.Count} 次：位移 {t.DisplacementCounts:0} counts（X {t.CountsX} / Y {t.CountsY}）";
                    break;
                case ConsoleKey.C:
                    calTrials.Clear();
                    calStart = null;
                    status = "已清除校準";
                    break;
                case ConsoleKey.R:
                    cumX = cumY = 0;
                    all.Clear();
                    recent.Clear();
                    perDevice.Clear();
                    buttonEvents = 0;
                    status = "已重設統計";
                    break;
                case ConsoleKey.E:
                    status = $"已匯出：{Export()}";
                    break;
                case ConsoleKey.Q:
                case ConsoleKey.Escape:
                    running = false;
                    break;
            }
        }

        Render();
        Thread.Sleep(100);
    }
}
finally
{
    Console.CursorVisible = true;
    capture.Stop();
}
Console.WriteLine();
Console.WriteLine("已結束。");
return 0;

void Render()
{
    var rate = InputAnalysis.EventRate(recent);
    var cal = InputAnalysis.EstimateDpi(calTrials, dpi);
    var countsPer360 = SensitivityModel.DegreesToCounts(360, sens);
    var sb = new StringBuilder();
    void L(string s = "") => sb.Append(s).Append(' ', Math.Max(0, Console.WindowWidth - 1 - Width(s))).Append('\n');

    L("ValSens 原生滑鼠輸入診斷（Windows Raw Input）  ·  與 VALORANT 完全獨立");
    L("─────────────────────────────────────────────────────────────────────");
    L($"設定  DPI {dpi:0}  ·  Sens {sens:0.###}  ·  eDPI {SensitivityModel.Edpi(dpi, sens):0.#}  ·  cm/360° {SensitivityModel.CmPer360(dpi, sens):0.00}  ·  每 count {SensitivityModel.DegPerCount(sens):0.0000}°");
    L();
    L("【輸入品質】");
    L($"  後端                {RawInputCapture.BackendName}（相對移動 counts，不受 Windows 指標速度 / 加速影響）");
    L(capture.IsForeground
        ? "  擷取視窗            ✔ 在前景（完整回報率）"
        : "  擷取視窗            ⚠ 不在前景！請點一下「ValSens 輸入擷取視窗」（Windows 11 會把背景程式限制在約 125 Hz）");
    var bgRatio = capture.TotalPackets > 0 ? (double)capture.BackgroundPackets / capture.TotalPackets : 0;
    L($"  收到封包            {capture.TotalPackets:N0}（背景接收 {bgRatio * 100:0}%，按鍵事件 {buttonEvents:N0}）");
    var hzOk = double.IsFinite(rate.EstimatedHz) && rate.EstimatedHz >= poll * 0.85;
    L($"  估計回報率          {(double.IsFinite(rate.EstimatedHz) ? $"{rate.EstimatedHz:0} Hz  {(hzOk ? "✔" : "⚠ 低於設定值，請持續快速移動滑鼠再看")}" : (capture.IsForeground ? "請持續快速移動滑鼠 2–3 秒" : "擷取視窗在前景時才會量測"))}");
    L($"  間隔 中位 / P10 / P90  {Fmt(rate.MedianIntervalMs)} / {Fmt(rate.P10IntervalMs)} / {Fmt(rate.P90IntervalMs)} ms");
    L($"  絕對座標封包        {capture.AbsoluteEventCount}{(capture.AbsoluteEventCount > 0 ? "  ⚠ 偵測到遠端桌面 / 繪圖板等非相對輸入" : "  ✔")}");
    L();
    L("【裝置】");
    foreach (var (id, d) in perDevice.OrderByDescending(kv => kv.Value.Events).Take(4))
    {
        var name = capture.DeviceNames.TryGetValue(id, out var n) ? Shorten(n, 70) : $"0x{id:X}";
        L($"  {name}");
        L($"      事件 {d.Events:N0}  ·  累計 X {d.X:N0} / Y {d.Y:N0}");
    }
    if (perDevice.Count > 1) L("  ⚠ 偵測到多個滑鼠裝置，測試時請只使用一個");
    L();
    L("【累計移動】（即時統計，滑鼠一動就會變；不是校準。按 R 歸零）");
    L($"  counts X / Y        {cumX:N0} / {cumY:N0}");
    L($"  依宣稱 DPI 換算     X {SensitivityModel.CountsToCm(cumX, dpi):0.00} cm  ·  Y {SensitivityModel.CountsToCm(cumY, dpi):0.00} cm");
    L($"  依目前 sens 換算    水平轉向 {SensitivityModel.CountsToDegrees(cumX, sens):0.00}°  ·  360° 進度 {Math.Abs(cumX) / countsPer360 * 100:0.0}%");
    L();
    L($"【DPI 實測校準】每次 {calCm} cm  ·  空白鍵 開始/結束  ·  C 清除");
    L(calStart is null
        ? $"  狀態                ⏸ 尚未開始。把滑鼠對齊尺的 0 刻度，按【空白鍵】開始第 {calTrials.Count + 1} 次"
        : $"  狀態                ● 量測中… 移動到 {calCm} cm 刻度後按【空白鍵】結束（目前 {Math.Max(Math.Abs(cumX - calStart.Value.X), Math.Abs(cumY - calStart.Value.Y)):N0} counts）");
    for (var i = 0; i < calTrials.Count; i++)
    {
        var t = calTrials[i];
        L($"  第 {i + 1,2} 次            位移 {t.DisplacementCounts:N0} counts → {t.DisplacementCounts / t.DistanceCm * 2.54:0} DPI（移動方向與感測器夾角 {t.AngleDeg:0.0}°）");
    }
    if (cal != null)
    {
        L($"  平均實測 DPI        {cal.MeanDpi:0} ± {cal.StdDevDpi:0}   偏差 {cal.DeviationFromDeclared * 100:+0.0;-0.0}%   可信度 {cal.Confidence}");
        L($"  結果                {(cal.Passed ? "✔ 校準通過（Verified Raw）" : cal.Confidence == CalibrationConfidence.High ? $"ℹ 滑鼠實際約 {cal.MeanDpi:0} DPI（與標示差 {cal.DeviationFromDeclared * 100:+0;-0}%，常見）。不影響找最佳 sens；cm/360° 將以實測值換算：{SensitivityModel.CmPer360(cal.MeanDpi, sens):0.0} cm" : "請再做幾次（至少 3 次且結果一致；對齊刻度時盡量精準，用較長距離可降低誤差）")}");
    }
    L();
    L($"狀態：{status}");
    L("按鍵（在「ValSens 輸入擷取視窗」或本視窗皆可）：空白=校準  C=清除校準  R=歸零  E=匯出 JSON  Q=結束");
    for (var i = 0; i < 3; i++) L();

    Console.SetCursorPosition(0, 0);
    Console.Write(sb.ToString());
}

string Export()
{
    Directory.CreateDirectory(exportDir);
    var path = Path.Combine(exportDir, $"probe-{DateTime.Now:yyyyMMdd-HHmmss}.json");
    var payload = new
    {
        exportedAt = DateTimeOffset.UtcNow,
        backend = RawInputCapture.BackendName,
        settings = new { dpi, sens, pollingRateHz = poll },
        absoluteEvents = capture.AbsoluteEventCount,
        backgroundPackets = capture.BackgroundPackets,
        totalPackets = capture.TotalPackets,
        devices = capture.DeviceNames,
        calibration = calTrials,
        calibrationResult = InputAnalysis.EstimateDpi(calTrials, dpi),
        eventRateForeground = InputAnalysis.EventRate(all.Where(e => !e.Background).ToList()),
        events = all.Select(e => new { t = e.TimeUs, dx = e.Dx, dy = e.Dy, b = (int)e.Buttons, dev = e.DeviceId, bg = e.Background }),
    };
    File.WriteAllText(path, JsonSerializer.Serialize(payload, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
    return path;
}

static double Ask(string label, double def)
{
    while (true)
    {
        Console.Write($"{label} [{def.ToString(CultureInfo.InvariantCulture)}]: ");
        var s = Console.ReadLine();
        if (string.IsNullOrWhiteSpace(s)) return def;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v > 0) return v;
        Console.WriteLine("  請輸入正數");
    }
}

static string Fmt(double v) => double.IsFinite(v) ? v.ToString("0.000", CultureInfo.InvariantCulture) : "—";

static string Shorten(string s, int max) => s.Length <= max ? s : "…" + s[^(max - 1)..];

// 全形字元佔兩格寬
static int Width(string s)
{
    var w = 0;
    foreach (var c in s) w += c >= 0x1100 && (c <= 0x115F || (c >= 0x2E80 && c <= 0xA4CF) || (c >= 0xAC00 && c <= 0xD7A3) || (c >= 0xF900 && c <= 0xFAFF) || (c >= 0xFE30 && c <= 0xFE4F) || (c >= 0xFF00 && c <= 0xFF60) || (c >= 0xFFE0 && c <= 0xFFE6)) ? 2 : 1;
    return w;
}
