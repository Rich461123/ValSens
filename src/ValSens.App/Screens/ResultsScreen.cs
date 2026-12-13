using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Raylib_cs;
using ValSens.App.Ui;
using ValSens.Core.Analysis;
using ValSens.Core.Input;
using ValSens.Core.Testing;
using ValSens.Data;

namespace ValSens.App.Screens;

/// <summary>
/// 結果與歷史（依模組分頁）。一律從資料庫的原始輸入重新分析（不依賴當初保存的計算值），
/// 所以分析演算法改進後，舊資料也會得到新結果。
/// </summary>
internal sealed class ResultsScreen : IScreen
{
    // 「精準」「A–B 來回」「一次定位（舊版）」已從測試清單移除，只有在有舊紀錄時才顯示分頁
    private static readonly string[] Legacy = ["precision", "repeated", "oneshot"];
    private (string Module, string Name)[] BasicTabs =>
        [.. new[] { ("flick", L.T("甩槍")), ("micro", L.T("微調")), ("tracking", L.T("追蹤")), ("limits", L.T("上下限")), ("scoped", L.T("開鏡")), ("precision", L.T("小目標（舊）")), ("repeated", L.T("A–B 來回（舊）")) }
            .Where(t => !Legacy.Contains(t.Item1) || _hasData.Contains(t.Item1))];
    private (string Module, string Name)[] ScenarioTabs =>
        [.. new[] { ("preaim", L.T("預瞄")), ("twostep", L.T("一次 / 二次定位")), ("speed", L.T("快速定位")), ("multi", L.T("多目標")), ("oneshot", L.T("一次定位（舊）")) }
            .Where(t => !Legacy.Contains(t.Item1) || _hasData.Contains(t.Item1))];
    private readonly HashSet<string> _hasData;
    private bool IsScenario => ScenarioTabs.Any(t => t.Module == _module);
    private ScenarioSummary? _scenario;

    private readonly AppHost _app;
    private string _module;
    private List<SessionInfo> _sessions = [];
    private int _selected;

    // 依模組載入的結果
    private SessionInfo? _info;
    private int _warmup, _invalid, _timedOut;
    private FlickSummary? _target;
    private List<TrialMetrics> _targetTrials = [];
    private TrackingSummary? _tracking;
    private List<TrackingMetrics> _trackingTrials = [];
    private List<RepeatedSummary> _repeated = [];

    public ResultsScreen(AppHost app, long? sessionId, string module)
    {
        _app = app;
        _module = module;
        _hasData = app.Profile == null ? [] : Legacy.Where(m => app.Db(db => db.GetSessions(app.Profile.Id, "baseline", m)).Count > 0).ToHashSet();
        LoadSessions(sessionId);
    }

    private void LoadSessions(long? sessionId)
    {
        _sessions = _app.Profile == null ? [] : _app.Db(db => db.GetSessions(_app.Profile.Id, "baseline", _module));
        _sessions.RemoveAll(x => x.MeasuredTrials == 0);
        _selected = sessionId is { } id ? Math.Max(0, _sessions.FindIndex(x => x.Id == id)) : 0;
        Load();
    }

    private void Load()
    {
        _info = null;
        _target = null;
        _tracking = null;
        _repeated = [];
        _scenario = null;
        if (_selected >= _sessions.Count) return;
        _info = _sessions[_selected];
        var stored = _app.Db(db => db.GetSessionTrials(_info.Id));
        _warmup = stored.Count(t => t.IsWarmup);
        _invalid = stored.Count(t => !t.Valid);
        _timedOut = stored.Count(t => t.Valid && t.TimedOut);
        var measured = stored.Where(t => t.Valid && !t.IsWarmup && !t.TimedOut).ToList();

        switch (_module)
        {
            case "tracking":
                _trackingTrials = measured.Select(AnalyzeTracking).ToList();
                _tracking = TrackingSummary.Create(_trackingTrials);
                break;
            case "repeated":
                // 同一 (距離, 側, 次數) 若因中斷重測而重複，取最後一次
                var moves = measured
                    .Select(t => (t, j: Json(t.ExtraJson)))
                    .Select(x => new RepeatedMove(Num(x.j, "distance"), (int)Num(x.j, "side"), (int)Num(x.j, "rep"), TrialAnalyzer.Analyze(x.t.Input)))
                    .GroupBy(m => (m.DistanceDeg, m.Side, m.Rep)).Select(g => g.Last()).ToList();
                _repeated = new[] { 8.0, 30 }.Select(d => RepeatedSummary.Create(d, moves)).ToList();
                break;
            case "oneshot":
                _scenario = ScenarioSummary.OneShot(measured.Select(t => TrialAnalyzer.Analyze(t.Input)).ToList());
                break;
            case "twostep":
                _scenario = ScenarioSummary.TwoStep(measured.Select(t => TrialAnalyzer.Analyze(t.Input)).ToList());
                break;
            case "speed":
                // 快速定位：逾時是「目標消失前沒點到」，算失誤
                _scenario = ScenarioSummary.Speed(stored.Where(t => t.Valid && !t.IsWarmup)
                    .Select(t => (t, m: TrialAnalyzer.Analyze(t.Input)))
                    .Select(x => new SpeedTrial(Num(Json(x.t.ExtraJson), "window_ms"), !x.t.TimedOut && x.m.Hit, x.m.TargetDistance)).ToList());
                break;
            case "multi":
                _scenario = ScenarioSummary.Multi(stored.Where(t => t.Valid && !t.IsWarmup)
                    .Select(t => (t, j: Json(t.ExtraJson)))
                    .Select(x => new MultiKill((int)Num(x.j, "wave"), (int)Num(x.j, "count"), (int)Num(x.j, "order"), TrialAnalyzer.Analyze(x.t.Input),
                        (int)Num(x.j, "misses"), Num(x.j, "since_spawn_ms"), x.t.TimedOut)).ToList());
                break;
            case "limits":
                _scenario = Drills.Reanalysis.Limits(_app, _info.Id)?.Summary();
                break;
            case "scoped":
                // 倍率換算到目前的基準設定（DPI × 腰射靈敏度）
                var b = _app.Baseline!;
                _scenario = Drills.Reanalysis.Scoped(_app, _info.Id)?.Summary(b.Dpi, b.Sens);
                break;
            case "preaim":
                _scenario = ScenarioSummary.PreAim(stored.Where(t => t.Valid && !t.IsWarmup).Select(t => Json(t.ExtraJson))
                    .Select(j => new PreAimTrial(Num(j, "place_h"), Num(j, "place_v"), Num(j, "react_ms") is var r && r >= 0 ? r : double.NaN, Num(j, "click_ms"), Num(j, "hit") == 1)).ToList());
                break;
            default:
                _targetTrials = measured.Select(t => TrialAnalyzer.Analyze(t.Input)).ToList();
                _target = FlickSummary.Create(_targetTrials, _module switch { "micro" => L.T("修正"), "precision" => L.T("移動"), _ => L.T("甩槍") });
                break;
        }
    }

    private TrackingMetrics AnalyzeTracking(StoredTrial t)
    {
        var j = Json(t.ExtraJson);
        var samples = _app.Db(db => db.GetTargetSamples(t.TrialId));
        var start = t.Input.StartUs;
        var path = TrackingPath.FromSamples(samples.Select(x => ((x.TimeUs - start) / 1000.0, x.Yaw, x.Pitch)).ToList(), Num(j, "lead_in_ms"));
        return TrackingAnalyzer.Analyze(t.Input.Events, t.Sens, start, t.Input.EndUs, path, Num(j, "radius_deg"));
    }

    private static JsonElement Json(string? s)
    {
        using var doc = JsonDocument.Parse(string.IsNullOrEmpty(s) ? "{}" : s);
        return doc.RootElement.Clone();
    }

    private static double Num(JsonElement j, string name) => j.TryGetProperty(name, out var v) && v.TryGetDouble(out var d) ? d : double.NaN;

    public void Update()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.Escape)) _app.Go(new HomeScreen(_app));
    }

    // ------------------------------------------------------------ 繪製

    public void Draw()
    {
        var s = Gui.S;
        var x = 60 * s;
        Gui.Text(L.T("結果與歷史"), x, 40 * s, Gui.Large, Theme.Text);
        if (Gui.Button(new Rectangle(AppHost.W - 260 * s, 36 * s, 200 * s, 56 * s), L.T("返回（Esc）")))
        {
            _app.Go(new HomeScreen(_app));
            return;
        }
        // 分頁
        var tx = x + 300 * s;
        foreach (var (module, name) in IsScenario ? ScenarioTabs : BasicTabs)
        {
            var tw = Math.Max(170 * s, Gui.Measure(name, Gui.Body).X + 40 * s);
            var r = new Rectangle(tx, 40 * s, tw, 52 * s);
            if (Gui.Button(r, name, true, module == _module, Gui.Body) && module != _module)
            {
                _module = module;
                LoadSessions(null);
                return;
            }
            tx += tw + 15 * s;
        }
        // 切換基礎 / 情境測試
        var other = IsScenario ? L.T("基礎測試 ›") : L.T("VALORANT 情境 ›");
        var ow = Gui.Measure(other, Gui.Body).X + 40 * s;
        if (Gui.Button(new Rectangle(tx + 20 * s, 40 * s, ow, 52 * s), other, true, false, Gui.Body))
        {
            _module = IsScenario ? BasicTabs[0].Module : ScenarioTabs[0].Module;
            LoadSessions(null);
            return;
        }

        // 左：紀錄列表
        var listW = 330 * s;
        var y = 120 * s;
        Gui.Text(L.T("測試紀錄"), x, y, Gui.Small, Theme.Muted);
        y += 34 * s;
        if (_sessions.Count == 0) Gui.Text(L.T("尚無資料"), x, y, Gui.Body, Theme.Muted);
        for (var i = 0; i < _sessions.Count && i < 14; i++)
        {
            var se = _sessions[i];
            var label = $"{se.StartedAt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)} · {se.Sens:0.###}{(se.Completed ? "" : L.T(" · 未完成"))}";
            var r = new Rectangle(x, y, listW, 52 * s);
            if (i == _selected) Raylib.DrawRectangleRounded(r, 0.2f, 8, Theme.Line);
            if (Gui.Button(r, label, true, false, Gui.Small) && i != _selected)
            {
                _selected = i;
                Load();
                return;
            }
            y += 60 * s;
        }
        if (_info == null) return;

        var cx = x + listW + 40 * s;
        var cw = AppHost.W - cx - 60 * s;
        Gui.Text(L.F("DPI {0:0} × Sens {1:0.###}  ·  暖身 {2}、無效 {3}、逾時 {4}  ·  輸入品質：{5}", _info.Dpi, _info.Sens, _warmup, _invalid, _timedOut, QualityName(_info.InputQuality)),
            cx, 120 * s, Gui.Small, Theme.Muted);
        if (_target != null) DrawTarget(cx, cw, _target);
        else if (_tracking != null) DrawTracking(cx, cw, _tracking);
        else if (_repeated.Count > 0) DrawRepeated(cx, cw);
        else if (_scenario != null) DrawScenario(cx, cw, _scenario);
    }

    private static void Cards(float cx, float cw, float y, params (string Title, string Value, string Sub)[] cards)
    {
        var s = Gui.S;
        var cardW = (cw - (cards.Length - 1) * 16 * s) / cards.Length;
        for (var i = 0; i < cards.Length; i++)
        {
            var r = new Rectangle(cx + i * (cardW + 16 * s), y, cardW, 130 * s);
            Gui.Panel(r);
            Gui.TextFit(cards[i].Title, r.X + 16 * s, r.Y + 12 * s, cardW - 32 * s, Gui.Small, Theme.Muted);
            Gui.TextFit(cards[i].Value, r.X + 16 * s, r.Y + 44 * s, cardW - 32 * s, Gui.Large, Theme.Text);
            Gui.TextFit(cards[i].Sub, r.X + 16 * s, r.Y + 94 * s, cardW - 32 * s, Gui.Small, Theme.Muted);
        }
    }

    /// <summary>畫一個面板並回傳內容區的 (x, y, 寬)。</summary>
    private static (float X, float Y, float W) Box(Rectangle r, string title)
    {
        Gui.Panel(r);
        Gui.TextFit(title, r.X + 20 * Gui.S, r.Y + 16 * Gui.S, r.Width - 40 * Gui.S, Gui.Body, Theme.Cyan);
        return (r.X + 20 * Gui.S, r.Y + 60 * Gui.S, r.Width - 40 * Gui.S);
    }

    private static float KeyValue(float x, float y, float w, string k, string v)
    {
        Gui.Text(k, x, y, Gui.Small, Theme.Muted);
        Gui.TextRight(v, x + w, y, Gui.Small, Theme.Text);
        return y + 32 * Gui.S;
    }

    private static float Bullets(float x, float y, float w, IEnumerable<string> lines)
    {
        foreach (var l in lines) y += Gui.Wrapped("• " + l, x, y, w, Gui.Small, Theme.Text, 1.3f) + 6 * Gui.S;
        return y;
    }

    private void DrawTarget(float cx, float cw, FlickSummary sum)
    {
        var s = Gui.S;
        var ty = 160 * s;
        var tp = sum.Throughput;
        Cards(cx, cw, ty,
            (L.T("命中率"), $"{sum.HitRate * 100:0}%", L.F("首發命中 {0:0}%", sum.FirstTryRate * 100)),
            (L.T("平均誤差"), $"{sum.Radial.Mean:0.00}°", $"95% CI {sum.RadialMeanCi.Low:0.00}–{sum.RadialMeanCi.High:0.00}"),
            (L.T("誤差中位 / P90"), $"{sum.Radial.Median:0.00}°", L.F("P90 {0:0.00}°，最大 {1:0.00}°", sum.Radial.P90Abs, sum.Radial.MaxAbs)),
            (L.T("過頭 / 不足"), $"{sum.OverRate * 100:0}% / {sum.UnderRate * 100:0}%", L.T("第一段移動結束時")),
            (L.T("平均修正次數"), $"{sum.MeanCorrections:0.0}", L.F("反應 {0:0} ms", sum.MedianReactionMs)),
            (L.T("吞吐量（速度×準度）"), double.IsFinite(tp.Throughput) ? $"{tp.Throughput:0.00} bits/s" : "—", L.F("完成時間中位 {0:0} ms", sum.MedianTotalMs)));
        ty += 150 * s;

        var colW = (cw - 32 * s) / 3;
        var panelH = AppHost.H - ty - 40 * s;
        var (px, py, pw) = Box(new Rectangle(cx, ty, colW, panelH), L.T("系統偏差 vs 隨機誤差"));
        var g = sum.Gain;
        if (g.Sufficient)
        {
            py = KeyValue(px, py, pw, L.F("增益偏差（@{0:0.#}°）", g.ReferenceDistance), $"{Gui.Signed(g.BiasAtReference * 100, "0.0")}% ± {g.BiasSe * 100:0.0}%{(g.BiasSignificant ? L.T("（顯著）") : "")}");
            py = KeyValue(px, py, pw, L.T("距離效應（每 ln 距離）"), $"{Gui.Signed(g.RangeEffectSlope * 100, "0.0")}%{(g.RangeEffectSignificant ? L.T("（顯著）") : "")}");
            py = KeyValue(px, py, pw, L.T("增益離散（隨機）"), $"{g.GainSpread * 100:0.0}%");
        }
        py = KeyValue(px, py, pw, L.T("水平誤差 平均 / SD"), $"{Gui.Signed(sum.Horizontal.Mean, "0.00")}° / {sum.Horizontal.StdDev:0.00}°");
        py = KeyValue(px, py, pw, L.T("垂直誤差 平均 / SD"), $"{Gui.Signed(sum.Vertical.Mean, "0.00")}° / {sum.Vertical.StdDev:0.00}°");
        py = KeyValue(px, py, pw, L.T("徑向誤差 RMSE"), $"{sum.Radial.Rmse:0.00}°");
        Bullets(px, py + 10 * s, pw, sum.Insights.Prepend(
            L.T("吞吐量把速度和準度合在一起：刻意放慢換來的準度不會讓它變高。比較不同靈敏度時以它為主要依據之一。")));

        var (qx, qy, qw) = Box(new Rectangle(cx + colW + 16 * s, ty, colW, panelH), L.T("各角度"));
        string[] head = [L.T("角度"), "n", L.T("命中"), L.T("誤差"), L.T("增益"), L.T("過/不足"), L.T("修正")];
        float[] col = [0, 0.13f, 0.22f, 0.38f, 0.55f, 0.71f, 0.89f];
        Gui.Header(head, [.. col.Select(c => qx + c * qw)], qx + qw, qy, Gui.Small, Theme.Muted);
        qy += 34 * s;
        foreach (var row in sum.ByAngle)
        {
            string[] cells =
            [
                $"{row.AngleDeg:0.#}°", $"{row.N}", $"{row.HitRate * 100:0}%", $"{row.MeanRadialError:0.00}°",
                $"{row.MedianGain:0.00}", $"{row.OverRate * 100:0}/{row.UnderRate * 100:0}", $"{row.MeanCorrections:0.0}",
            ];
            var c = row.MedianGain > 1.08 ? Theme.Orange : row.MedianGain < 0.92 ? Theme.Warn : Theme.Text;
            for (var i = 0; i < cells.Length; i++) Gui.Text(cells[i], qx + col[i] * qw, qy, Gui.Small, i == 4 ? c : Theme.Text);
            qy += 32 * s;
        }
        qy += 12 * s;
        Gui.Wrapped(L.T("增益 = 第一段移動距離 ÷ 目標距離（1.00 = 剛好；>1 過頭，<1 不足）。"), qx, qy, qw, Gui.Small, Theme.Muted);

        var r3 = new Rectangle(cx + 2 * (colW + 16 * s), ty, colW, panelH);
        Box(r3, L.T("最終落點（相對目標中心）"));
        DrawScatter(new Rectangle(r3.X + 20 * s, r3.Y + 64 * s, r3.Width - 40 * s, panelH - 130 * s), _targetTrials);
        Gui.TextFit(L.T("以目標半徑為單位。綠：中心  黃：目標內  橘：2 倍內  紅：外"), r3.X + 20 * s, r3.Y + panelH - 50 * s, r3.Width - 40 * s, Gui.Small, Theme.Muted);
    }

    private void DrawScenario(float cx, float cw, ScenarioSummary sum)
    {
        var s = Gui.S;
        var ty = 160 * s;
        Cards(cx, cw, ty, sum.Cards.Select(c => (c.Title, c.Value, c.Sub)).ToArray());
        ty += 150 * s;
        var colW = (cw - 16 * s) / 2;
        var panelH = AppHost.H - ty - 40 * s;
        var (px, py, pw) = Box(new Rectangle(cx, ty, colW, panelH), L.T("細項"));
        foreach (var (k, v) in sum.Details) py = KeyValue(px, py, pw, k, v);
        var (qx, qy, qw) = Box(new Rectangle(cx + colW + 16 * s, ty, colW, panelH), L.T("解讀"));
        qy = Bullets(qx, qy, qw, sum.Notes);
        var guide = _module switch
        {
            "preaim" => ModuleGuide.PreAim,
            "multi" => ModuleGuide.Multi,
            "limits" => ModuleGuide.Limits,
            "scoped" => ModuleGuide.Scoped,
            "twostep" or "oneshot" => ModuleGuide.TwoStep,
            _ => ModuleGuide.Speed,
        };
        Gui.Wrapped(guide.Text, qx, qy + 20 * s, qw, Gui.Small, Theme.Muted);
    }

    private void DrawTracking(float cx, float cw, TrackingSummary t)
    {
        var s = Gui.S;
        var ty = 160 * s;
        Cards(cx, cw, ty,
            (L.T("貼住目標"), $"{t.OnTargetFraction * 100:0}%", L.F("目標半徑 {0}°", TrackingScreen.RadiusDeg)),
            (L.T("平均誤差"), $"{t.MeanError:0.00}°", $"RMS {t.RmsError:0.00}°"),
            ("RMS 95% CI", $"{t.RmsCi.Low:0.00}–{t.RmsCi.High:0.00}°", L.F("{0} 段", t.N)),
            (L.T("延遲"), $"{t.LagMs:0} ms", L.T("準心落後目標的時間")),
            (L.T("速度比"), $"{t.VelocityGain:0.00}", L.T("準心 ÷ 目標速度")),
            (L.T("換向衝過頭"), $"{Gui.F(t.ReversalOvershoot)}°", L.F("抖動 SD {0:0.00}°", t.YawErrorSd)));
        ty += 150 * s;
        var colW = (cw - 16 * s) / 2;
        var panelH = AppHost.H - ty - 40 * s;
        var (px, py, pw) = Box(new Rectangle(cx, ty, colW, panelH), L.T("觀察"));
        py = KeyValue(px, py, pw, L.T("沿移動方向平均偏差"), L.F("{0}°（正 = 超前、負 = 落後）", Gui.Signed(t.LeadBias, "0.00")));
        Bullets(px, py + 10 * s, pw, t.Insights);

        var (qx, qy, qw) = Box(new Rectangle(cx + colW + 16 * s, ty, colW, panelH), L.T("各段"));
        string[] head = [L.T("段"), L.T("貼住"), L.T("平均誤差"), "RMS", L.T("延遲"), L.T("速度比"), L.T("換向過頭")];
        float[] col = [0, 0.1f, 0.24f, 0.42f, 0.56f, 0.70f, 0.85f];
        Gui.Header(head, [.. col.Select(c => qx + c * qw)], qx + qw, qy, Gui.Small, Theme.Muted);
        qy += 34 * s;
        for (var k = 0; k < _trackingTrials.Count; k++)
        {
            var m = _trackingTrials[k];
            string[] cells = [$"{k + 1}", $"{m.OnTargetFraction * 100:0}%", $"{m.MeanError:0.00}°", $"{m.RmsError:0.00}°", $"{m.LagMs:0} ms", $"{m.VelocityGain:0.00}", $"{Gui.F(m.ReversalOvershoot)}°"];
            for (var i = 0; i < cells.Length; i++) Gui.Text(cells[i], qx + col[i] * qw, qy, Gui.Small, Theme.Text);
            qy += 32 * s;
        }
    }

    private void DrawRepeated(float cx, float cw)
    {
        var s = Gui.S;
        var y = 160 * s;
        var blockH = (AppHost.H - y - 40 * s) / _repeated.Count;
        foreach (var r in _repeated)
        {
            var (px, py, pw) = Box(new Rectangle(cx, y, cw, blockH - 16 * s), L.F("{0:0}° 來回（{1} 次）", r.DistanceDeg, r.N));
            var half = (pw - 40 * s) / 2;
            var ly = py;
            ly = KeyValue(px, ly, half, L.T("命中率"), $"{r.HitRate * 100:0}%");
            ly = KeyValue(px, ly, half, L.T("平均誤差"), $"{r.MeanRadialError:0.00}°");
            ly = KeyValue(px, ly, half, L.T("落點標準差（一致性）"), $"{r.EndpointSd:0.00}°");
            ly = KeyValue(px, ly, half, L.T("第一段增益 中位 / SD"), $"{r.MedianGain:0.00} / {r.GainSd:0.00}");
            ly = KeyValue(px, ly, half, L.T("平均修正 / 時間中位"), $"{r.MeanCorrections:0.0} / {r.MedianTimeMs:0} ms");
            KeyValue(px, ly, half, L.T("吞吐量（速度×準度）"), double.IsFinite(r.Throughput) ? $"{r.Throughput:0.00} bits/s" : "—");

            var rx = px + half + 40 * s;
            var ry = py;
            foreach (var side in r.Sides)
            {
                var name = side.Side == 0 ? L.T("往左（A）") : L.T("往右（B）");
                ry = KeyValue(rx, ry, half, L.F("{0} 停點（沿方向）", name), $"{Gui.Signed(side.MeanAlongError, "0.00")}° · SD {side.SdHorizontal:0.00}°");
                ry = KeyValue(rx, ry, half, L.F("{0} 漂移", name), double.IsFinite(side.DriftPerRep) ? L.F("{0}°/次 ± {1:0.000}", Gui.Signed(side.DriftPerRep, "0.000"), side.DriftSe) : "—");
            }
            Gui.Wrapped(r.DriftSignificant
                    ? L.T("落點隨次數有顯著漂移：重複同一動作時，力道會逐漸改變（可能是疲勞或手感在調整）。")
                    : L.T("落點沒有顯著漂移。停點為正 = 停在目標後方（過頭），負 = 停在前方。"),
                rx, ry + 8 * s, half, Gui.Small, r.DriftSignificant ? Theme.Warn : Theme.Muted);
            y += blockH;
        }
    }

    private static void DrawScatter(Rectangle area, List<TrialMetrics> trials)
    {
        var size = Math.Min(area.Width, area.Height);
        var c = new Vector2(area.X + area.Width / 2, area.Y + area.Height / 2);
        const float rangeRadii = 4f; // 顯示 ±4 個目標半徑
        var unit = size / 2 / rangeRadii;
        Raylib.DrawLineEx(c with { X = c.X - size / 2 }, c with { X = c.X + size / 2 }, 1, Theme.Line);
        Raylib.DrawLineEx(c with { Y = c.Y - size / 2 }, c with { Y = c.Y + size / 2 }, 1, Theme.Line);
        Raylib.DrawCircleLinesV(c, unit, Theme.Muted);
        Raylib.DrawCircleLinesV(c, unit * 2, Theme.Line);
        Raylib.DrawCircleLinesV(c, unit * 0.5f, Theme.Line);
        foreach (var t in trials)
        {
            var r = t.TargetRadius;
            var dx = Math.Clamp((float)(t.HorizontalError / r), -rangeRadii, rangeRadii);
            var dy = Math.Clamp((float)(t.VerticalError / r), -rangeRadii, rangeRadii);
            var ratio = t.RadialError / r;
            var color = ratio <= 0.5 ? Theme.Good : ratio <= 1 ? Theme.Warn : ratio <= 2 ? Theme.Orange : Theme.Bad;
            Raylib.DrawCircleV(new Vector2(c.X + dx * unit, c.Y - dy * unit), Math.Max(3, 4 * Gui.S), color);
        }
    }

    private static string QualityName(InputQuality q) => q switch
    {
        InputQuality.VerifiedRaw => L.T("Raw Input · 已校準"),
        InputQuality.RawUncalibrated => L.T("Raw Input · 未校準"),
        _ => L.T("參考等級"),
    };
}
