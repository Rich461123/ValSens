using Raylib_cs;
using ValSens.App.Diagnostics;
using ValSens.App.Screens;
using ValSens.App.Ui;

namespace ValSens.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var i = Array.IndexOf(args, "--input-check");
        if (i >= 0) return InputCheck.Run(i + 1 < args.Length ? args[i + 1] : "input-check.txt");

        var d = Array.IndexOf(args, "--data");
        var dataDir = Path.GetFullPath(d >= 0 && d + 1 < args.Length ? args[d + 1] : Path.Combine(AppContext.BaseDirectory, "data"));
        Directory.CreateDirectory(dataDir);
        Log.Init(dataDir);
        Log.Info($"啟動 v{AppHost.AppVersion}，資料夾 {dataDir}");

        try
        {
            var sm = Array.IndexOf(args, "--smoke");
            // --lang xx：只在這次執行改用指定語言（截圖 / 檢查翻譯用），不寫入設定
            var lg = Array.IndexOf(args, "--lang");
            Run(dataDir, sm >= 0, sm >= 0 && sm + 1 < args.Length && !args[sm + 1].StartsWith("--", StringComparison.Ordinal) ? args[sm + 1] : null,
                lg >= 0 && lg + 1 < args.Length ? args[lg + 1] : null);
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("未處理的例外", ex);
            throw;
        }
    }

    private static unsafe void Run(string dataDir, bool smoke, string? smokeModule, string? langOverride)
    {
        Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
        Raylib.SetConfigFlags(ConfigFlags.Msaa4xHint | ConfigFlags.UndecoratedWindow);
        Raylib.InitWindow(1280, 720, "ValSens");
        var mon = Raylib.GetCurrentMonitor();
        var mw = Raylib.GetMonitorWidth(mon);
        var mh = Raylib.GetMonitorHeight(mon);
        var pos = Raylib.GetMonitorPosition(mon);
        // 解析度：預設螢幕原生；自訂時以該大小置中（比螢幕大則用原生）
        var settings = AppSettings.Load(Path.Combine(dataDir, "settings.json"));
        L.SetLanguage(L.Resolve(langOverride ?? settings.Language), Path.Combine(AppContext.BaseDirectory, "lang"));
        Log.Info($"語言 {L.Language}");
        var (ww, wh) = settings.ResolutionWidth > 0 && settings.ResolutionWidth <= mw && settings.ResolutionHeight <= mh
            ? (settings.ResolutionWidth, settings.ResolutionHeight) : (mw, mh);
        Raylib.SetWindowSize(ww, wh);
        Raylib.SetWindowPosition((int)pos.X + (mw - ww) / 2, (int)pos.Y + (mh - wh) / 2);
        Log.Info($"視窗 {ww}×{wh}（螢幕 {mw}×{mh}）");
        Raylib.SetExitKey(KeyboardKey.Null);
        var refresh = Math.Max(60, Raylib.GetMonitorRefreshRate(mon));

        Gui.S = wh / 1080f;
        Fonts.Init(Gui.S, L.Language);
        if (Fonts.SourcePath == null) Log.Error("找不到中文字型，文字將無法正確顯示");

        var hwnd = (nint)Raylib.GetWindowHandle();
        using var app = new AppHost(dataDir, hwnd);
        app.Go(new HomeScreen(app));
        Platform.Win32.SetForegroundWindow(hwnd);
        ISmokeDriver? auto = !smoke ? null : smokeModule == "optimize" ? new OptimizeSmoke(app) : smokeModule == "view" ? new ViewSmoke(app) : new Smoke(app, smokeModule);
        Log.Verbose = smoke;

        while (!Raylib.WindowShouldClose() && !app.QuitRequested)
        {
            app.BeginFrame();
            // 3D 測試畫面不限幀率（減少輸入到畫面的延遲）；選單限制在螢幕更新率
            Raylib.SetTargetFPS(app.Screen.LockCursor ? 0 : refresh);
            Raylib.SetMouseCursor(MouseCursor.Default);
            Gui.BeginFrame();
            var screen = app.Screen;
            screen.Update();
            auto?.AfterUpdate();

            Fonts.RebuildIfDirty();
            Raylib.BeginDrawing();
            Raylib.ClearBackground(Theme.Background);
            if (ReferenceEquals(screen, app.Screen)) screen.Draw();
            Gui.EndFrame();
            Raylib.EndDrawing();
            if (auto is { Finished: true })
            {
                File.WriteAllText(Path.Combine(dataDir, "smoke-report.txt"), auto.Report);
                break;
            }
        }

        Fonts.Unload();
        Raylib.CloseWindow();
    }
}
