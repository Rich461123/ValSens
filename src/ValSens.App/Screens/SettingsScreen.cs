using System.Diagnostics;
using System.Numerics;
using Raylib_cs;
using ValSens.App.Ui;
using ValSens.App.World;
using ValSens.Core.Testing;

namespace ValSens.App.Screens;

/// <summary>
/// 設定，分成四個分頁：一般（語言、解析度）、準心、目標與場景、測試。右側即時預覽。
/// 語言與解析度需要重新啟動才會生效。
/// </summary>
internal sealed class SettingsScreen(AppHost app) : IScreen
{
    private static readonly (int W, int H)[] CommonResolutions = [(1280, 720), (1600, 900), (1920, 1080), (2560, 1440), (3840, 2160)];

    private readonly int _startW = app.Settings.ResolutionWidth, _startH = app.Settings.ResolutionHeight;
    private readonly string _startLang = app.Settings.Language;
    private int _tab;
    internal void SelectTab(int i) => _tab = i;

    private static string[] Tabs => [L.T("一般"), L.T("準心"), L.T("目標與場景"), L.T("測試")];

    public void Update()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.Escape)) Leave();
    }

    private void Leave()
    {
        app.Settings.Save();
        app.Go(new HomeScreen(app));
    }

    private bool NeedsRestart => (app.Settings.ResolutionWidth, app.Settings.ResolutionHeight) != (_startW, _startH) || app.Settings.Language != _startLang;

    private static (int W, int H)[] Resolutions()
    {
        var mon = Raylib.GetCurrentMonitor();
        var mw = Raylib.GetMonitorWidth(mon);
        var mh = Raylib.GetMonitorHeight(mon);
        return [(0, 0), .. CommonResolutions.Where(r => r.W <= mw && r.H <= mh && (r.W, r.H) != (mw, mh))];
    }

    public void Draw()
    {
        var s = Gui.S;
        var look = new Look();
        var cam = Arena.Camera(look);
        Raylib.BeginMode3D(cam);
        Arena.DrawWorld();
        Raylib.EndMode3D();
        Arena.DrawDirectionLabels(cam, look);

        var panel = new Rectangle(40 * s, 40 * s, 1060 * s, AppHost.H - 80 * s);
        Gui.Panel(panel, new Color(17, 24, 33, 240));
        Gui.Text(L.T("設定"), panel.X + 30 * s, panel.Y + 26 * s, Gui.Large, Theme.Text);

        // 左側分頁
        var nx = panel.X + 24 * s;
        var ny = panel.Y + 110 * s;
        var tabs = Tabs;
        for (var i = 0; i < tabs.Length; i++)
        {
            if (Gui.Button(new Rectangle(nx, ny, 220 * s, 58 * s), tabs[i], true, _tab == i)) _tab = i;
            ny += 70 * s;
        }

        var lx = panel.X + 280 * s;
        var cw = panel.X + panel.Width - 30 * s - lx;
        var y = panel.Y + 110 * s;
        switch (_tab)
        {
            case 0: DrawGeneral(lx, y, cw); break;
            case 1: DrawCrosshairTab(lx, y, cw); break;
            case 2: DrawTargetTab(lx, y, cw); break;
            default: DrawTestTab(lx, y, cw); break;
        }

        // 底部按鈕
        var by = panel.Y + panel.Height - 90 * s;
        if (NeedsRestart)
        {
            Gui.Text(L.T("語言或解析度已變更，重新啟動後生效。"), lx, by - 46 * s, Gui.Small, Theme.Warn);
            if (Gui.Button(new Rectangle(lx, by, 360 * s, 60 * s), L.T("儲存並重新啟動"), true, true))
            {
                app.Settings.Save();
                Restart();
            }
        }
        if (Gui.Button(new Rectangle(NeedsRestart ? lx + 380 * s : lx, by, 300 * s, 60 * s), L.T("完成（Esc）"), true, !NeedsRestart)) Leave();

        if (_tab is 1 or 2) DrawPreview(panel);
    }

    // ------------------------------------------------------------ 分頁

    private void DrawGeneral(float lx, float y, float cw)
    {
        var s = Gui.S;
        Section(L.T("語言"), lx, ref y);
        var langs = L.Languages;
        string[] names = [L.F("自動（系統語言：{0}）", langs.First(l => l.Code == L.Resolve("")).NativeName), .. langs.Select(l => l.NativeName)];
        var li = Math.Max(0, langs.ToList().FindIndex(l => l.Code == app.Settings.Language) + 1);
        Row(L.T("介面語言"), lx, ref y, w => { if (Gui.Cycle(new Rectangle(lx + 260 * s, y - 6 * s, w, 52 * s), names, ref li)) app.Settings.Language = li == 0 ? "" : langs[li - 1].Code; }, 460);
        y += Gui.Wrapped(L.T("翻譯檔在 src/ValSens.Core/Localization/strings.tsv，歡迎在 GitHub 上協助修正或新增語言。"), lx, y, cw, Gui.Small, Theme.Muted) + 30 * s;

        Section(L.T("解析度"), lx, ref y);
        var res = Resolutions();
        var mon = Raylib.GetCurrentMonitor();
        var names2 = res.Select(r => r.W == 0
            ? L.F("螢幕原生（{0}×{1}）", Raylib.GetMonitorWidth(mon), Raylib.GetMonitorHeight(mon))
            : L.F("{0}×{1}（視窗置中）", r.W, r.H)).ToArray();
        var ri = Math.Max(0, Array.FindIndex(res, r => r.W == app.Settings.ResolutionWidth && r.H == app.Settings.ResolutionHeight));
        Row(L.T("解析度"), lx, ref y, w => { if (Gui.Cycle(new Rectangle(lx + 260 * s, y - 6 * s, w, 52 * s), names2, ref ri)) (app.Settings.ResolutionWidth, app.Settings.ResolutionHeight) = res[ri]; }, 460);
        Gui.Wrapped(L.F("目前：{0}×{1}。視角換算只看角度（水平 103°，與 VALORANT 相同），解析度不影響分數。", AppHost.W, AppHost.H), lx, y, cw, Gui.Small, Theme.Muted);
    }

    private void DrawCrosshairTab(float lx, float y, float cw)
    {
        var s = Gui.S;
        var x = app.Settings.Crosshair;
        Section(L.T("準心"), lx, ref y);
        var style = (int)x.Style;
        Row(L.T("樣式"), lx, ref y, w => { if (Gui.Cycle(new Rectangle(lx + 260 * s, y - 6 * s, w, 52 * s), CrosshairSettings.StyleNames, ref style)) x.Style = (CrosshairStyle)style; });
        if (x.Style != CrosshairStyle.Dot)
        {
            Stepper(L.T("線長"), lx, ref y, x.Length, v => x.Length = v, 1, 30);
            Stepper(L.T("粗細"), lx, ref y, x.Thickness, v => x.Thickness = v, 1, 10);
            if (x.Style != CrosshairStyle.SolidCross) Stepper(L.T("中心空隙"), lx, ref y, x.Gap, v => x.Gap = v, 0, 30);
        }
        if (x.Style is CrosshairStyle.Dot or CrosshairStyle.CrossDot) Stepper(L.T("圓點大小"), lx, ref y, x.DotSize, v => x.DotSize = v, 1, 10);
        var color = x.ColorIndex;
        Row(L.T("顏色"), lx, ref y, w => { if (Gui.Cycle(new Rectangle(lx + 260 * s, y - 6 * s, w, 52 * s), CrosshairSettings.ColorNames, ref color)) x.ColorIndex = color; });
        var outline = x.Outline ? 0 : 1;
        Row(L.T("黑色外框"), lx, ref y, w => { if (Gui.Cycle(new Rectangle(lx + 260 * s, y - 6 * s, w, 52 * s), OnOff(), ref outline)) x.Outline = outline == 0; });
        if (Gui.Button(new Rectangle(lx, y, 260 * s, 52 * s), L.T("恢復預設"), true))
            app.Settings.Crosshair = new CrosshairSettings();
        y += 70 * s;
        Gui.Wrapped(L.T("像素以 1080p 為基準，依解析度等比例放大。微調 / 小目標測試中，圓點會自動改成空心圈，避免蓋住很小的目標。"), lx, y, cw, Gui.Small, Theme.Muted);
    }

    private void DrawTargetTab(float lx, float y, float cw)
    {
        var s = Gui.S;
        Section(L.T("目標"), lx, ref y);
        var tc = app.Settings.TargetColorIndex;
        Row(L.T("目標顏色"), lx, ref y, w => { if (Gui.Cycle(new Rectangle(lx + 260 * s, y - 6 * s, w, 52 * s), AppSettings.TargetColorNames, ref tc)) app.Settings.TargetColorIndex = tc; });
        y += Gui.Wrapped(L.T("對應 VALORANT 的敵人外框顏色（紅 / 黃 / 紫）。建議和遊戲中使用的顏色相同。場景中的柱子都是冷色系，不會和目標混淆。"), lx, y, cw, Gui.Small, Theme.Muted) + 30 * s;
        Section(L.T("方向標示"), lx, ref y);
        Gui.Wrapped(L.T("場景每 15° 一根柱子；0°（起點，頂端金色）、90° 右、180° 後、270° 左的柱子較亮，上方有角度標籤。目標方向永遠以當下準心為準。"), lx, y, cw, Gui.Small, Theme.Muted);
    }

    private void DrawTestTab(float lx, float y, float cw)
    {
        var s = Gui.S;
        Section(L.T("測試"), lx, ref y);
        var reset = app.Settings.ResetViewAfterTrial ? 0 : 1;
        Row(L.T("每題後視角回 0°"), lx, ref y, w => { if (Gui.Cycle(new Rectangle(lx + 260 * s, y - 6 * s, w, 52 * s), OnOff(), ref reset)) app.Settings.ResetViewAfterTrial = reset == 0; });
        y += Gui.Wrapped(L.T("開啟時，每一題結束後視角自動回到 0° 起點，不用自己找回去；滑鼠可以拿起來放回墊子中央。"), lx, y, cw, Gui.Small, Theme.Muted) + 20 * s;
        var level = (int)app.Settings.TrackingLevel;
        string[] levelNames = [L.T("慢（最高 12°/s）"), L.T("中（最高 18°/s）"), L.T("快（最高 30°/s）")];
        Row(L.T("追蹤速度"), lx, ref y, w => { if (Gui.Cycle(new Rectangle(lx + 260 * s, y - 6 * s, w, 52 * s), levelNames, ref level)) app.Settings.TrackingLevel = (TrackingLevel)level; });
        Gui.Wrapped(L.T("追蹤速度只影響之後開始的測試；進行中的最佳化固定使用建立時的速度。"), lx, y, cw, Gui.Small, Theme.Muted);
    }

    // ------------------------------------------------------------ 預覽

    private void DrawPreview(Rectangle panel)
    {
        var s = Gui.S;
        var x = app.Settings.Crosshair;
        var left = panel.X + panel.Width;
        var center = new Vector2((left + AppHost.W) / 2f, AppHost.H * 0.3f);
        var box = new Rectangle(center.X - 220 * s, center.Y - 170 * s, 440 * s, 400 * s);
        Raylib.DrawRectangleRounded(box, 0.05f, 8, new Color(10, 14, 20, 220));
        // 放大 4 倍的準心，旁邊一個同樣放大的頭部大小目標
        var headPx = (float)Arena.AngleToPixels(0.35, AppHost.H * 4);
        Raylib.DrawCircleV(center + new Vector2(110 * s, -70 * s), headPx, Theme.Target);
        Arena.DrawCrosshair(AppHost.W, AppHost.H * 4, x, at: center);
        Gui.TextCentered(L.T("放大 4 倍（右上 = 頭部大小的目標）"), center.X, box.Y + box.Height - 90 * s, Gui.Small, Theme.Muted);
        Gui.TextCentered(L.T("畫面正中央是實際大小"), center.X, box.Y + box.Height - 56 * s, Gui.Small, Theme.Muted);
        Arena.DrawCrosshair(AppHost.W, AppHost.H, x);
        var px = (float)Arena.AngleToPixels(1.0, AppHost.H);
        Raylib.DrawCircleV(new Vector2(AppHost.W / 2f + px, AppHost.H / 2f - px * 0.6f), Math.Max(2f * s, (float)Arena.AngleToPixels(0.15, AppHost.H)), Theme.Target);
    }

    // ------------------------------------------------------------ 元件

    private static string[] OnOff() => [L.T("開"), L.T("關")];

    private void Restart()
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in Environment.GetCommandLineArgs().Skip(1)) psi.ArgumentList.Add(a);
        Process.Start(psi);
        app.QuitRequested = true;
    }

    private static void Section(string title, float lx, ref float y)
    {
        Gui.Text(L.T(title), lx, y, Gui.Body, Theme.Accent);
        y += 54 * Gui.S;
    }

    private static void Row(string label, float lx, ref float y, Action<float> control, float width = 400)
    {
        Gui.Label(L.T(label), lx, y, 250 * Gui.S, Gui.Body, Theme.Text);
        control(width * Gui.S);
        y += 66 * Gui.S;
    }

    private static void Stepper(string label, float lx, ref float y, int value, Action<int> set, int min, int max)
    {
        var s = Gui.S;
        Gui.Label(L.T(label), lx, y, 250 * s, Gui.Body, Theme.Text);
        if (Gui.Button(new Rectangle(lx + 260 * s, y - 6 * s, 64 * s, 52 * s), "-", value > min)) set(value - 1);
        Gui.TextCentered($"{value}", lx + 260 * s + 120 * s, y, Gui.Body, Theme.Text);
        if (Gui.Button(new Rectangle(lx + 260 * s + 176 * s, y - 6 * s, 64 * s, 52 * s), "+", value < max)) set(value + 1);
        y += 66 * s;
    }
}
