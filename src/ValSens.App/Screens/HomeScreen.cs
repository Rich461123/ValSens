using ValSens.Core.Optimization;
using Raylib_cs;
using ValSens.App.Drills;
using ValSens.App.Ui;
using ValSens.Core.Input;

namespace ValSens.App.Screens;

internal sealed class HomeScreen(AppHost app) : IScreen
{
    private readonly Data.SessionInfo? _unfinished = OptimizationRun.FindUnfinished(app);
    private readonly Data.SessionInfo? _completed = OptimizationRun.FindLatestCompleted(app);
    private readonly (double Sens, string? Confidence)? _latestRec = LatestRecommendation(app);
    private readonly Core.Analysis.ScopedResult? _scoped = Reanalysis.LatestScoped(app);

    private static (double, string?)? LatestRecommendation(AppHost app)
    {
        if (app.Profile == null) return null;
        var all = app.Db(db => db.GetRecommendations(app.Profile.Id));
        // 顯示「③ 建議使用」；舊紀錄沒有分層時用整體建議
        var latest = all.FirstOrDefault().SessionId;
        var r = all.Where(x => x.SessionId == latest).FirstOrDefault(x => x.Kind == "practical");
        if (r.Kind == null) r = all.FirstOrDefault(x => x.Kind == "overall");
        return r.Kind == null ? null : (r.Sens, r.Confidence);
    }

    public void Update()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.Escape)) app.QuitRequested = true;
    }

    public void Draw()
    {
        var s = Gui.S;
        var w = AppHost.W;
        var x = 120 * s;
        Gui.Text("ValSens", x, 80 * s, Gui.Huge, Theme.Accent);
        Gui.Text(L.T("VALORANT 個人靈敏度分析工具"), x, 155 * s, Gui.Large, Theme.Text);
        Gui.Text(L.F("v{0} · Phase 5：設定 → 校準 → 測試模組 → 靈敏度最佳化 → 建議", AppHost.AppVersion), x, 210 * s, Gui.Body, Theme.Muted);

        // 左：流程按鈕
        var bw = 520 * s;
        var bh = 70 * s;
        var y = 290 * s;
        var hasBaseline = app.Baseline != null;
        if (Gui.Button(new Rectangle(x, y, bw, bh), hasBaseline ? L.T("1. 設定（已建立基準）") : L.T("1. 建立設定與基準"), true, !hasBaseline))
            app.Go(new SetupScreen(app));
        y += bh + 18 * s;
        if (Gui.Button(new Rectangle(x, y, bw, bh), L.T("2. 校準（DPI / 90·180·360° 轉身）"), hasBaseline))
            app.Go(new CalibrationScreen(app));
        y += bh + 18 * s;
        if (Gui.Button(new Rectangle(x, y, bw, bh), L.T("3. 測試模組（基礎 / VALORANT 情境）"), hasBaseline, hasBaseline))
            app.Go(new ModulesScreen(app));
        y += bh + 18 * s;
        if (_unfinished != null)
        {
            var half = (bw - 14 * s) / 2;
            if (Gui.Button(new Rectangle(x, y, half, bh), L.T("4. 接續最佳化"), hasBaseline, true))
                app.Go(new OptimizationScreen(app, OptimizationRun.Load(app, _unfinished.Id), resumed: true));
            if (Gui.Button(new Rectangle(x + half + 14 * s, y, half, bh), L.T("重新開始"), hasBaseline))
                app.Go(new OptimizationScreen(app, OptimizationRun.Create(app), resumed: false));
            y += bh + 18 * s;
            if (Gui.Button(new Rectangle(x, y, bw, bh), L.T("查看目前暫定結果（尚未驗證）"), hasBaseline))
                app.Go(new RecommendationScreen(app, _unfinished.Id));
        }
        else if (Gui.Button(new Rectangle(x, y, bw, bh), L.T("4. 找出最佳靈敏度（約 30–40 分鐘）"), hasBaseline, hasBaseline && _completed == null))
            app.Go(new OptimizationScreen(app, OptimizationRun.Create(app), resumed: false));
        y += bh + 18 * s;
        if (_completed != null)
        {
            if (Gui.Button(new Rectangle(x, y, bw, bh), L.T("5. 查看靈敏度建議"), hasBaseline, true))
                app.Go(new RecommendationScreen(app, _completed.Id));
            y += bh + 18 * s;
        }
        if (Gui.Button(new Rectangle(x, y, bw, bh), _completed != null ? L.T("6. 模組結果與歷史") : L.T("5. 模組結果與歷史"), hasBaseline))
            app.Go(new ResultsScreen(app, null, "flick"));
        y += bh + 18 * s;
        var hw = (bw - 14 * s) / 2;
        if (Gui.Button(new Rectangle(x, y, hw, bh), L.T("設定（準心 / 解析度）")))
            app.Go(new SettingsScreen(app));
        if (Gui.Button(new Rectangle(x + hw + 14 * s, y, hw, bh), L.T("離開（Esc）")))
            app.QuitRequested = true;

        // 右：狀態
        var px = x + bw + 80 * s;
        var pw = w - px - 120 * s;
        var panel = new Rectangle(px, 290 * s, pw, 580 * s);
        Gui.Panel(panel);
        var ty = panel.Y + 24 * s;
        var tx = panel.X + 28 * s;
        // 標籤欄寬依最長的標籤（各語言長度差很多）
        string[] rowLabels = [L.T("cm/360°（實測 DPI）"), L.T("cm/360°（標示 DPI）"), L.T("基準 DPI × Sens"), L.T("建議使用 Sens"), L.T("滑鼠回報率（即時）"), L.T("設定檔"), L.T("輸入品質"), L.T("靈敏度最佳化"), L.T("建議開鏡倍率")];
        var labelW = Math.Max(260 * s, rowLabels.Max(l => Gui.Measure(l, Gui.Body).X) + 30 * s);
        void Row(string k, string v, Color c)
        {
            Gui.Text(k, tx, ty, Gui.Body, Theme.Muted);
            Gui.Text(v, tx + labelW, ty, Gui.Body, c);
            ty += 42 * s;
        }
        Gui.Text(L.T("目前狀態"), tx, ty, Gui.Large, Theme.Text);
        ty += 60 * s;
        if (app.Baseline is { } b)
        {
            Row(L.T("設定檔"), app.Profile!.Name, Theme.Text);
            Row(L.T("基準 DPI × Sens"), $"{b.Dpi:0} × {b.Sens:0.###}", Theme.Text);
            Row("eDPI", $"{b.Edpi:0.#}", Theme.Text);
            Row(L.T("cm/360°（標示 DPI）"), $"{b.CmPer360:0.0} cm", Theme.Text);
            if (app.MeasuredDpi is { } md)
                Row(L.T("cm/360°（實測 DPI）"), L.F("{0:0.0} cm（約 {1:0} DPI）", Core.Math.SensitivityModel.CmPer360(md, b.Sens), md), Theme.Cyan);
        }
        else Row(L.T("設定檔"), L.T("尚未建立 — 請先完成步驟 1"), Theme.Warn);
        if (_latestRec is { } rec)
            Row(L.T("建議使用 Sens"), L.F("{0:0.###}（信心：{1}）", rec.Sens, Planner.ConfidenceLabel(rec.Confidence)), Theme.Accent);
        else if (_unfinished != null)
            Row(L.T("靈敏度最佳化"), L.T("進行中，可接續"), Theme.Cyan);
        // 開鏡倍率換算到「建議使用」的靈敏度（沒有建議時用目前基準）
        if (_scoped != null && app.Baseline is { } bs)
            Row(L.T("建議開鏡倍率"), $"{_scoped.MultiplierAt(bs.Dpi, _latestRec?.Sens ?? bs.Sens):0.###}", Theme.Accent);

        var q = app.CurrentQuality();
        Row(L.T("輸入品質"), q switch
        {
            InputQuality.VerifiedRaw => L.T("Raw Input · DPI 已校準"),
            InputQuality.RawUncalibrated => L.T("Raw Input · DPI 未校準"),
            _ => L.T("參考等級（偵測到絕對座標裝置）"),
        }, q == InputQuality.VerifiedRaw ? Theme.Good : Theme.Warn);
        Row(L.T("滑鼠回報率（即時）"), double.IsFinite(app.RecentHz) ? $"{app.RecentHz:0} Hz" : L.T("移動滑鼠以偵測"), Theme.Text);
        ty += 10 * s;
        Gui.Wrapped(L.T("本工具只讀取滑鼠原始輸入（與遊戲讀取相同的 counts），不讀寫遊戲記憶體、不注入、不修改任何遊戲設定。") +
                    L.T("結果是在本工具中的測量，不保證提升勝率或爆頭率。"), tx, ty, pw - 56 * s, Gui.Small, Theme.Muted);
    }
}
