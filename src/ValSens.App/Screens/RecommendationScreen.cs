using Raylib_cs;
using ValSens.App.Drills;
using ValSens.App.Ui;
using ValSens.Core.Math;
using ValSens.Core.Optimization;

namespace ValSens.App.Screens;

/// <summary>
/// 最佳化結果：揭曉候選數值、三層建議（測試最佳 / 綜合推算 / 建議使用）、信賴區間、相近範圍、手感分析、加測與疲勞分析。
/// 所有數字都從資料庫的原始輸入重新計算。
/// </summary>
internal sealed class RecommendationScreen : IScreen
{
    private readonly AppHost _app;
    private readonly OptimizationRun _run;
    private readonly List<Recommendation> _recs;
    private readonly List<CandidateResult> _cands;
    private readonly RoundSummary _summary;
    private readonly DriftAnalysis _drift;
    /// <summary>最近一次開鏡甩槍的結果：腰射靈敏度改變時，開鏡倍率依「開鏡轉一圈的距離」換算。</summary>
    private readonly Core.Analysis.ScopedResult? _scoped;
    private int _tab;
    private static string[] Columns => ["sens", .. ModuleScores.Names, L.T("組")];

    public RecommendationScreen(AppHost app, long sessionId, List<Recommendation>? recs = null)
    {
        _app = app;
        _run = OptimizationRun.Load(app, sessionId);
        _cands = Evaluation.EvaluateAll(_run.Done, _run.Context.Sens0, _run.Context.Weights);
        _recs = recs ?? (_cands.Count >= 1 ? Planner.Recommend(_run.Context, _run.Done) : []);
        _summary = Planner.Summarize(OptStage.Validation, _run.Context, _run.Done);
        _drift = _run.Drift();
        _scoped = Reanalysis.LatestScoped(app);
    }

    /// <summary>最佳化尚未完成：結果是暫定的（沒有經過盲測驗證）。</summary>
    private bool Provisional => _run.Stage != OptStage.Done;
    /// <summary>至少要 3 個不同的靈敏度才能看出趨勢。</summary>
    private bool Enough => _cands.Count >= 3;

    internal void SelectTab(int tab) => _tab = tab;

    public void Update()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.Escape)) _app.Go(new HomeScreen(_app));
    }

    public void Draw()
    {
        var s = Gui.S;
        var x = 80 * s;
        var y = 50 * s;
        var w = AppHost.W - 2 * x;
        Gui.Text(Provisional ? L.T("暫定結果") : L.T("靈敏度建議"), x, y, Gui.Huge, Provisional ? Theme.Warn : Theme.Accent);
        if (Provisional && !Enough)
        {
            Gui.Wrapped(L.F("目前完成 {0} 組，只測了 {1} 個不同的靈敏度（{2}）。\n\n", _run.Done.Count, _cands.Count, string.Join(L.T("、"), _cands.Select(c => c.Sens.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))) +
                        L.T("至少要 3 個不同的靈敏度，才能看出分數往哪個方向變好。完成粗搜（再約 ") +
                        L.F("{0} 組）後就可以看暫定結果。\n\n按 Esc 回首頁。", Math.Max(1, 7 - _run.Done.Count)),
                x, y + 130 * s, w * 0.7f, Gui.Body, Theme.Text);
            return;
        }
        Gui.TextRight(L.F("{0} 組 · {1} 個有效項目 · DPI {2:0}", _run.Done.Count, _cands.Sum(c => c.Trials), _run.Dpi) + (_run.Quick ? L.T(" · 自動測試縮短版") : ""),
            x + w, y + 30 * s, Gui.Body, Theme.Muted);
        y += 110 * s;
        if (Provisional)
        {
            Gui.Text(L.F("最佳化進行中（{0}，已完成 {1} 組）：以下是目前資料的暫定結果，還沒有經過盲測驗證，可能會變。", OptimizationRun.StageName(_run.Stage), _run.Done.Count) +
                     L.T("看過數值後，之後的盲測代號仍不會透露對應的靈敏度。"), x, y - 40 * s, Gui.Small, Theme.Warn);
            y += 10 * s;
        }

        // 三層建議卡：① 測試中表現最好 ② 依全部結果推算的最佳點 ③ 依表現觀察、建議實際使用
        var cardW = (w - 40 * s) / 3;
        var cardH = ((_app.MeasuredDpi != null ? 350 : 316) + (_scoped != null ? 34 : 0)) * s;
        string[] kinds = ["overall", "model", "practical"];
        string[] titles = [L.T("① 測試表現最佳"), L.T("② 綜合推算（加減後）"), L.T("③ 建議實際使用")];
        for (var i = 0; i < 3; i++)
            if (_recs.FirstOrDefault(r => r.Kind == kinds[i]) is { } rec)
                DrawCard(rec, titles[i], new Rectangle(x + i * (cardW + 20 * s), y, cardW, cardH), primary: i == 2);
        y += cardH + 24 * s;

        string[] tabs = [L.T("各候選比較"), L.T("判斷依據"), L.T("手感分析"), L.T("加測 / 重測"), L.T("使用方式")];
        var tx = x;
        for (var i = 0; i < tabs.Length; i++)
        {
            var bw = 210 * s;
            if (Gui.Button(new Rectangle(tx, y, bw, 56 * s), tabs[i], true, _tab == i)) _tab = i;
            tx += bw + 14 * s;
        }
        if (Gui.Button(new Rectangle(x + w - 220 * s, y, 220 * s, 56 * s), L.T("回首頁（Esc）"))) _app.Go(new HomeScreen(_app));
        y += 76 * s;
        var panel = new Rectangle(x, y, w, AppHost.H - y - 40 * s);
        Gui.Panel(panel);
        var px = panel.X + 30 * s;
        var py = panel.Y + 24 * s;
        var pw = panel.Width - 60 * s;
        switch (_tab)
        {
            case 0: DrawCompare(px, py, pw, panel.Y + panel.Height - 16 * s); break;
            case 1: DrawReasons(px, py, pw); break;
            case 2: DrawMotor(px, py, pw, panel.Y + panel.Height - 16 * s); break;
            case 3: DrawRetest(px, py, pw, panel.Y + panel.Height - 16 * s); break;
            default: DrawUsage(px, py, pw, panel.Y + panel.Height - 16 * s); break;
        }
    }

    private void DrawCard(Recommendation r, string title, Rectangle rect, bool primary)
    {
        var s = Gui.S;
        Gui.Panel(rect);
        var tx = rect.X + 26 * s;
        var ty = rect.Y + 20 * s;
        Gui.Text(title, tx, ty, Gui.Body, Theme.Muted);
        ty += 44 * s;
        var same = Evaluation.SameSens(r.Sens, _run.Context.Sens0);
        Gui.Text($"{r.Sens:0.###}", tx, ty, Gui.Huge, primary ? Theme.Accent : Theme.Text);
        Gui.Text(same ? L.T("（= 原始）") : L.F("（原始 {0:0.###}，{1}）", _run.Context.Sens0, Pct(r.Sens, _run.Context.Sens0)),
            tx + Gui.Measure($"{r.Sens:0.###}", Gui.Huge).X + 16 * s, ty + 30 * s, Gui.Small, Theme.Muted);
        ty += 86 * s;
        var best = _recs.FirstOrDefault(x => x.Kind == "overall");
        if (best != null && r.Kind != "overall")
        {
            Gui.Text(Evaluation.SameSens(r.Sens, best.Sens) ? L.T("與測試最佳相同") : L.F("相對測試最佳 {0:0.###}：{1}", best.Sens, Pct(r.Sens, best.Sens)), tx, ty, Gui.Small, Theme.Cyan);
            ty += 34 * s;
        }
        else
        {
            Gui.Text(L.F("總分 {0}（95% {1}–{2}）", Gui.F(r.Score, "0.0"), Gui.F(r.ScoreCi.Low, "0"), Gui.F(r.ScoreCi.High, "0")), tx, ty, Gui.Small, Theme.Cyan);
            ty += 34 * s;
        }
        Gui.Text($"eDPI {SensitivityModel.Edpi(_run.Dpi, r.Sens):0} · {SensitivityModel.CmPer360(_run.Dpi, r.Sens):0.0} cm/360°", tx, ty, Gui.Small, Theme.Text);
        ty += 34 * s;
        if (_app.MeasuredDpi is { } md)
        {
            Gui.Text(L.F("（以實測 {0:0} DPI 計：{1:0.0} cm/360°）", md, SensitivityModel.CmPer360(md, r.Sens)), tx, ty, Gui.Small, Theme.Cyan);
            ty += 34 * s;
        }
        Gui.Text(L.F("相近範圍 {0:0.###}–{1:0.###}", r.RangeLow, r.RangeHigh), tx, ty, Gui.Small, Theme.Text);
        ty += 34 * s;
        if (_scoped != null)
        {
            Gui.TextFit(L.F("開鏡倍率 {0:0.###}（開鏡 {1:0.0} cm/360°）", _scoped.MultiplierAt(_run.Dpi, r.Sens), _scoped.RecommendedScopedCm), tx, ty, rect.Width - 52 * s, Gui.Small, Theme.Text);
            ty += 34 * s;
        }
        Gui.Text(Provisional ? L.F("信心：暫定（目前資料：{0}）", Planner.ConfidenceLabel(r.Confidence)) : L.F("信心：{0}", Planner.ConfidenceLabel(r.Confidence)), tx, ty, Gui.Small, r.Confidence.StartsWith('高') ? Theme.Good : r.Confidence.StartsWith('中') ? Theme.Text : Theme.Warn);
    }

    private static string Pct(double a, double b) => $"{(a / b - 1) * 100:+0.0;-0.0;0}%";

    private void DrawCompare(float px, float py, float pw, float bottom)
    {
        var s = Gui.S;
        Gui.Text(L.T("總分與 95% 信賴區間（綠 = 整體建議；灰 = 被其他候選在所有模組上超越）"), px, py, Gui.Small, Theme.Muted);
        py += 44 * s;
        var half = pw * 0.55f;
        var rowH = Math.Min(44 * s, (bottom - py) / (_cands.Count + 1));
        OptimizationScreen.DrawCandidateBars(_cands, _run.CodeMap(), px, py, half, reveal: true, rowH, _recs[0].Sens);

        // 右側：各模組分數表
        var tx = px + half + 40 * s;
        var cols = Columns;
        var colW = (pw - half - 40 * s) / cols.Length;
        var ty = py;
        Gui.Header(cols, [.. Enumerable.Range(0, cols.Length).Select(i => tx + i * colW)], tx + cols.Length * colW, ty, Gui.Small, Theme.Muted);
        ty += rowH;
        var baseScores = _cands.FirstOrDefault(c => Evaluation.SameSens(c.Sens, _run.Context.Sens0))?.Scores;
        foreach (var c in _cands.OrderBy(c => c.Sens))
        {
            var v = c.Scores.ToArray();
            Gui.Text($"{c.Sens:0.###}", tx, ty, Gui.Small, Evaluation.SameSens(c.Sens, _run.Context.Sens0) ? Theme.Cyan : Theme.Text);
            for (var i = 0; i < v.Length; i++)
            {
                var b = baseScores?.ToArray()[i] ?? double.NaN;
                var color = double.IsFinite(b) && double.IsFinite(v[i]) ? (v[i] - b > 3 ? Theme.Good : b - v[i] > 10 ? Theme.Bad : Theme.Text) : Theme.Text;
                Gui.Text(Gui.F(v[i], "0"), tx + (i + 1) * colW, ty, Gui.Small, color);
            }
            Gui.Text($"{c.Blocks}", tx + (cols.Length - 1) * colW, ty, Gui.Small, Theme.Muted);
            ty += rowH;
        }
        ty += 16 * s;
        Gui.WrappedFit(L.T("綠 = 比原始高 3 分以上；紅 = 比原始低 10 分以上（會扣分）。計分方式見「判斷依據」。"),
            tx, ty, pw - half - 40 * s, bottom - ty, Gui.Small, Theme.Muted);
    }

    private void DrawReasons(float px, float py, float pw)
    {
        var s = Gui.S;
        foreach (var r in _recs)
        {
            var name = r.Kind switch
            {
                "overall" => L.T("① 測試表現最佳"),
                "model" => L.T("② 綜合推算"),
                "practical" => L.T("③ 建議使用"),
                "micro" => L.T("（參考）微調最好"),
                _ => L.T("（參考）定位最好"),
            };
            var secondary = r.Kind is "micro" or "flick";
            py += Gui.Wrapped(L.F("{0}{1}：{2}", name, (secondary ? $" {r.Sens:0.###}" : ""), r.Explanation), px, py, pw, secondary ? Gui.Small : Gui.Body, secondary ? Theme.Muted : Theme.Text) + 12 * s;
        }
        py += 10 * s;
        var signals = _summary.Signals.Count > 0 ? _summary.Signals : [L.T("沒有明顯的方向訊號。")];
        py += Gui.Wrapped(L.T("方向訊號：") + string.Join(" ", signals), px, py, pw, Gui.Small, Theme.Muted) + 10 * s;
        var drift = _drift.Anchors < 2
            ? L.T("錨點不足，無法估計疲勞或熱身效應。")
            : L.F("疲勞 / 熱身：原始靈敏度測了 {0} 次，分數 {1} → {2}", _drift.Anchors, Gui.F(_drift.FirstScore, "0.0"), Gui.F(_drift.LastScore, "0.0")) +
              (double.IsFinite(_drift.SlopePerMinute) ? L.F("，每分鐘 {0:+0.00;-0.00} 分{1}", _drift.SlopePerMinute, (_drift.Significant ? L.T("（顯著）") : L.T("（不顯著）"))) : "") +
              (_drift.Fatigued ? L.T("。後段分數明顯下降，後段候選可能被低估。") : L.T("。")) +
              (_drift.Significant && _drift.Anchors >= 3 ? L.T("趨勢顯著，各候選分數已依測試時間校正（見方向訊號）。") : "");
        Gui.Wrapped(drift, px, py, pw, Gui.Small, _drift.Fatigued ? Theme.Warn : Theme.Muted);
    }

    /// <summary>手感分析：過頭 / 不足是「還在適應」還是持續性的，以及修正方式。</summary>
    private static string Verdict(MotorProfile m)
    {
        if (m.N < 8) return L.T("資料太少");
        if (m.Adapting) return m.EarlyBias > 0 ? L.T("適應中：前半過頭、後半變準") : L.T("適應中：後半變準");
        return m.LateBias switch
        {
            > 0.06 => L.T("持續過頭（偏快）"),
            < -0.06 => L.T("持續不足（偏慢）"),
            _ => L.T("已適應、距離感剛好"),
        };
    }

    private void DrawMotor(float px, float py, float pw, float bottom)
    {
        var s = Gui.S;
        py += Gui.Wrapped(L.T("過頭不一定代表靈敏度太高：如果只在前半段過頭、後半段就準了，是還不習慣這個靈敏度（適應中）；") +
                          L.T("如果整組都過頭、而且要往回修正，才是真的偏快。下表把每個候選的甩槍分成前半 / 後半，並統計修正方式。") +
                          L.T("方向判斷與「② 綜合推算」只採用適應後的資料。"), px, py, pw, Gui.Small, Theme.Muted) + 18 * s;
        string[] cols = ["sens", L.T("前半 偏差"), L.T("後半 偏差"), L.T("一次到位"), L.T("過頭拉回"), L.T("不足補"), L.T("上下修正"), L.T("點擊偏移"), L.T("判讀")];
        float[] at = [0, 0.09f, 0.18f, 0.27f, 0.35f, 0.43f, 0.51f, 0.59f, 0.68f];
        Gui.Header(cols, [.. at.Select(a => px + a * pw)], px + pw, py, Gui.Small, Theme.Muted);
        py += 40 * s;
        static string Bias(double b) => double.IsFinite(b) ? $"{b * 100:+0;-0;0}%" : "—";
        static string P(double v) => double.IsFinite(v) ? $"{v * 100:0}%" : "—";
        var rowH = Math.Min(40 * s, (bottom - py - 60 * s) / Math.Max(1, _cands.Count));
        foreach (var c in _cands.OrderBy(c => c.Sens))
        {
            var m = c.Motor;
            var orig = Evaluation.SameSens(c.Sens, _run.Context.Sens0);
            Gui.Text($"{c.Sens:0.###}", px, py, Gui.Small, orig ? Theme.Cyan : Theme.Text);
            Gui.Text(Bias(m.EarlyBias), px + at[1] * pw, py, Gui.Small, Theme.Text);
            Gui.Text(Bias(m.LateBias), px + at[2] * pw, py, Gui.Small, Math.Abs(m.LateBias) > 0.06 ? Theme.Warn : Theme.Text);
            Gui.Text(P(m.FirstShotRate), px + at[3] * pw, py, Gui.Small, Theme.Text);
            Gui.Text(P(m.OverCorrectRate), px + at[4] * pw, py, Gui.Small, Theme.Text);
            Gui.Text(P(m.UnderCorrectRate), px + at[5] * pw, py, Gui.Small, Theme.Text);
            Gui.Text(P(m.LateralCorrectRate), px + at[6] * pw, py, Gui.Small, Theme.Text);
            var cd = c.ClickDrift;
            Gui.Text(cd.Settled >= 5 ? $"{cd.MedianRatio * 100:0}%" : "—", px + at[7] * pw, py, Gui.Small, cd.Noticeable ? Theme.Warn : Theme.Text);
            Gui.TextFit(Verdict(m) + (c.Blocks < 2 ? L.T("（1 組，僅供參考）") : ""), px + at[8] * pw, py, pw * (1 - at[8]), Gui.Small, m.Adapting ? Theme.Good : Math.Abs(m.LateBias) > 0.06 ? Theme.Warn : Theme.Muted);
            py += rowH;
        }
        py += 12 * s;
        Gui.Wrapped(L.T("偏差 = 第一段移動距離 / 目標距離 - 1（+ 過頭、- 不足）。上下修正 = 第一段方向偏上 / 偏下，需要垂直補一下。") +
                    L.T("點擊偏移 = 點擊前已停下時，按下左鍵那一瞬間準心移動的距離（中位數，以目標半徑的 % 表示）；超過 20% 標黃。"),
            px, py, pw, Gui.Small, Theme.Muted);
    }

    /// <summary>加測：某個靈敏度的某一組被失誤拉低時，可以多測一組（盲測代號、資料合併計算）。</summary>
    private void DrawRetest(float px, float py, float pw, float bottom)
    {
        var s = Gui.S;
        if (Provisional)
        {
            Gui.Wrapped(L.T("最佳化進行中。每組結束時都可以按 R 作廢那一組並重測；最佳化完成後，這裡可以替任何候選加測一組。"),
                px, py, pw, Gui.Body, Theme.Text);
            return;
        }
        py += Gui.Wrapped(L.T("如果某個候選有一組明顯失常（誤點、分心、手滑），可以替它加測一組。新的一組會用新的盲測代號，") +
                          L.T("和原本的資料合併後重新計算所有建議。每組分數差很多（例如 60 和 35）通常代表有一組失常。"), px, py, pw, Gui.Small, Theme.Muted) + 18 * s;
        // 兩欄排列
        var list = _cands.OrderBy(c => c.Sens).ToList();
        var perCol = (list.Count + 1) / 2;
        var colW = (pw - 40 * s) / 2;
        var rowH = Math.Min(64 * s, (bottom - py) / Math.Max(1, perCol));
        var bh = Math.Min(52 * s, rowH - 8 * s);
        for (var i = 0; i < list.Count; i++)
        {
            var c = list[i];
            var cx = px + (i / perCol) * (colW + 40 * s);
            var cy = py + (i % perCol) * rowH;
            var scores = string.Join(L.T("、"), c.BlockScores.Select(v => Gui.F(v, "0")));
            var spread = c.BlockScores.Count >= 2 ? c.BlockScores.Max() - c.BlockScores.Min() : 0;
            Gui.Text($"{c.Sens:0.###}", cx, cy + 6 * s, Gui.Body, Evaluation.SameSens(c.Sens, _run.Context.Sens0) ? Theme.Cyan : Theme.Text);
            Gui.Text(L.F("{0} 組：{1}", c.Blocks, scores) + (spread > 15 ? L.T("（差距大）") : c.Blocks < 2 ? L.T("（只測 1 組）") : ""),
                cx + 130 * s, cy + 10 * s, Gui.Small, spread > 15 ? Theme.Warn : Theme.Text);
            if (Gui.Button(new Rectangle(cx + colW - 200 * s, cy, 200 * s, bh), L.T("加測一組")))
                _app.Go(new OptimizationScreen(_app, _run, resumed: true, retestSens: c.Sens));
        }
    }

    private void DrawUsage(float px, float py, float pw, float bottom)
    {
        var overall = _recs.FirstOrDefault(r => r.Kind == "practical") ?? _recs[0];
        Gui.WrappedFit(
            L.F("• 本工具不會修改遊戲設定。若要嘗試，請自行在 VALORANT 設定 → 一般 → 滑鼠靈敏度輸入 {0:0.###}（③ 建議使用；DPI 維持 {1:0}）。\n", overall.Sens, _run.Dpi) +
            (_scoped != null
                ? L.F("• 開鏡倍率：改用 {0:0.###} 時，開鏡倍率請改為 {1:0.###}，開鏡手感（{2:0.0} cm/360°）才會和開鏡甩槍測出的建議一致。每張卡片都列出對應的倍率。\n", overall.Sens, _scoped.MultiplierAt(_run.Dpi, overall.Sens), _scoped.RecommendedScopedCm)
                : L.T("• 開鏡倍率：腰射靈敏度改變後，開鏡的手感也會跟著改變。做一次「開鏡甩槍」測試，這裡就會列出每個建議對應的開鏡倍率。\n")) +
            L.T("• 三層建議怎麼選：① 是這次測試中分數最高的；② 是把所有候選的分數連成曲線後推算的頂點（可能落在兩個測過的值之間）；") +
            L.T("③ 是在表現相近的候選中，挑過頭 / 不足最少、一次到位最多、點擊偏移最小、分數最穩定、而且離原始最近的值。不確定就用 ③。\n") +
            L.T("• 熱身 / 疲勞：原始靈敏度會在不同時間重測多次；如果分數隨時間明顯上升或下降，各候選分數會依測試時間校正，避免先測或後測的候選吃虧。\n") +
            L.T("• 計分：各項 0-100 分。定位（甩槍＋小目標）/ 微調 = 一半準確度 + 一半速度×準度（以你原始靈敏度為 50 分）；權重 定位 50、微調 35、追蹤 15；任何一項比原始低 10 分以上會扣分。一致性與修正次數只顯示、不重複計分。\n") +
            L.T("• 換靈敏度後通常需要幾天適應。建議先在練習場和死鬥用 3–7 天，再決定是否保留；不習慣隨時可以改回原始值。\n") +
            L.F("• 信心為「低（表現相近）」時，代表 {0:0.###}–{1:0.###} 之間的差異在統計上分不出來。選你覺得順手的即可，不必勉強改。\n", overall.RangeLow, overall.RangeHigh) +
            L.T("• 結果是在本工具的測試場景中量得，不等於實戰表現，也不保證提升勝率或爆頭率。\n") +
            L.T("• 測試場景使用與遊戲相同的換算（counts × sens × 0.07°）和水平 103° 視角，但畫面、目標、壓力都和實戰不同。\n") +
            L.T("• 想更確定：過幾天再做一次最佳化。兩次結果相近，就比較可信。"),
            px, py, pw, bottom - py, Gui.Body, Theme.Text);
    }
}
