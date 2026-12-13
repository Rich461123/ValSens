using Raylib_cs;
using ValSens.App.Drills;
using ValSens.App.Ui;
using ValSens.App.World;
using ValSens.Core.Optimization;

namespace ValSens.App.Screens;

/// <summary>
/// 靈敏度最佳化流程（模式 A：固定 DPI）。
/// 每組（battery）= 同一個候選靈敏度的 甩槍 → 微調 → 小目標 → 追蹤，約 90 秒；候選只以代號顯示（盲測）。
/// 基準 → 粗搜 → 縮小範圍 → 精搜 → ABBA 盲測驗證。每 8 分鐘提示休息；錨點分數下降時提示疲勞。
/// 進度隨時保存，Esc 離開後可以從首頁接續。
/// </summary>
internal sealed class OptimizationScreen : IScreen
{
    private enum State { Intro, Rest, BatteryIntro, ModuleIntro, Running, Paused, BatteryDone, Round, Fatigue, Done }

    private readonly AppHost _app;
    private readonly OptimizationRun _run;
    private State _state = State.Intro;
    private ActiveBattery? _battery;
    private Drill? _drill;
    private DateTimeOffset _lastRest = DateTimeOffset.UtcNow;
    private DateTimeOffset _restStart;
    private bool _fatigueWarned;
    private readonly bool _resumed;

    private readonly double? _retestSens;
    private CompletedBlock? _lastDone;

    public OptimizationScreen(AppHost app, OptimizationRun run, bool resumed, double? retestSens = null)
    {
        _app = app;
        _run = run;
        _resumed = resumed;
        _retestSens = retestSens;
        if (retestSens is { } r) run.BeginRetest(r);
    }

    public bool LockCursor => _state == State.Running;

    // ------------------------------------------------------------ 自動測試（--smoke）用

    internal OptimizationRun Run => _run;
    internal bool IsRunning => _state == State.Running;
    internal bool IsPaused => _state == State.Paused;
    internal bool IsFinished => _state == State.Done;
    internal string StateName => _state.ToString();
    internal (double Yaw, double Pitch)? AimPoint => _state == State.Running ? _drill?.AimPoint : null;
    internal bool WantsClick => _drill?.WantsClick ?? false;
    internal int Token => (_battery?.BatteryIndex ?? 0) * 100000 + (_battery?.ModuleIndex ?? 0) * 10000 + (_drill?.Token ?? 0);
    internal string? DrillModule => _drill?.Module;
    /// <summary>在任何「按空白鍵繼續」的畫面上前進一步。</summary>
    internal void SmokeContinue() => Continue(_app.Input.NowUs);
    /// <summary>模擬按 Esc。</summary>
    internal void SmokeLeave() => Leave();

    // ------------------------------------------------------------ 流程

    public void Update()
    {
        var now = _app.Input.NowUs;
        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            Leave();
            return;
        }
        switch (_state)
        {
            case State.Running:
                if (!_app.Focused)
                {
                    _drill!.Interrupt("focus_lost");
                    _state = State.Paused;
                    return;
                }
                _drill!.Update(now);
                if (_drill.Finished) ModuleFinished();
                return;
            case State.Done:
                return;
            case State.BatteryDone when Raylib.IsKeyPressed(KeyboardKey.R) && _run.CanDiscardLast:
                _run.DiscardLast();
                NextBattery(); // 作廢後，同一組（同一個候選）重新排在下一組
                return;
            default:
                if ((Raylib.IsKeyPressed(KeyboardKey.Space) || Raylib.IsKeyPressed(KeyboardKey.Enter)) && _app.Focused) Continue(now);
                return;
        }
    }

    private void Continue(long now)
    {
        switch (_state)
        {
            case State.Intro:
            case State.Round:
            case State.Fatigue:
                NextBattery();
                break;
            case State.BatteryDone:
                AfterBattery();
                break;
            case State.Rest:
                _lastRest = DateTimeOffset.UtcNow;
                _state = State.BatteryIntro;
                break;
            case State.BatteryIntro:
                StartModule();
                break;
            case State.ModuleIntro:
                _app.Look.Reset();
                _state = State.Running;
                _drill!.Start(now);
                break;
            case State.Paused:
                if (!_app.Focused) return;
                _state = State.Running;
                _drill!.Resume(now);
                break;
        }
    }

    private void NextBattery()
    {
        if (_run.Stage == OptStage.Done && !_run.Retesting)
        {
            Finish();
            return;
        }
        _battery = _run.BeginBattery();
        if ((DateTimeOffset.UtcNow - _lastRest).TotalMinutes >= OptimizationRun.RestEveryMinutes)
        {
            _restStart = DateTimeOffset.UtcNow;
            _state = State.Rest;
        }
        else _state = State.BatteryIntro;
    }

    private void StartModule()
    {
        _app.Look.Sens = _battery!.Block.Sens; // 只改本工具測試場景的靈敏度，不碰遊戲設定
        _drill = _run.CreateDrill(_battery);
        _state = State.ModuleIntro;
    }

    private void ModuleFinished()
    {
        var batteryDone = _run.CompleteModule(_battery!, _drill!);
        _drill = null;
        if (!batteryDone)
        {
            StartModule();
            return;
        }
        _lastDone = _run.Done[^1];
        _app.Look.Sens = _app.Baseline!.Sens;
        _state = State.BatteryDone;
    }

    /// <summary>一組完成並確認（沒有按 R 作廢）之後：結束階段、疲勞檢查或下一組。</summary>
    private void AfterBattery()
    {
        if (_retestSens != null)
        {
            Finish();
            return;
        }
        if (_run.StageComplete)
        {
            _run.FinishStage();
            _state = State.Round;
        }
        else _state = State.BatteryIntro;

        // 錨點（原始靈敏度）分數比第一次低 15% 以上 → 提示疲勞
        if (!_fatigueWarned && _battery!.Block.IsAnchor && _run.Drift().Fatigued)
        {
            _fatigueWarned = true;
            _state = State.Fatigue;
        }
        if (_state == State.BatteryIntro) NextBattery();
    }

    private void Finish()
    {
        _app.Look.Sens = _app.Baseline!.Sens;
        var recs = _run.Complete();
        _state = State.Done;
        _app.Go(new RecommendationScreen(_app, _run.SessionId, recs));
    }

    private void Leave()
    {
        if (_state is State.Running or State.Paused)
        {
            if (_state == State.Running) _drill?.Interrupt("aborted");
            _run.AbortModule();
        }
        else if (_state == State.ModuleIntro) _run.AbortModule();
        _app.Look.Sens = _app.Baseline!.Sens;
        _app.Go(new HomeScreen(_app));
    }

    // ------------------------------------------------------------ 繪製

    public void Draw()
    {
        if (_state is State.Running or State.Paused)
        {
            DrawRunning();
            return;
        }
        var s = Gui.S;
        var w = 1240 * s;
        var x = (AppHost.W - w) / 2;
        var y = 110 * s;
        var h = AppHost.H - 2 * y;
        Gui.Panel(new Rectangle(x, y, w, h));
        var tx = x + 44 * s;
        var ty = y + 36 * s;
        var tw = w - 88 * s;
        switch (_state)
        {
            case State.Intro: DrawIntro(tx, ty, tw); break;
            case State.Rest: DrawRest(tx, ty, tw); break;
            case State.BatteryIntro: DrawBatteryIntro(tx, ty, tw); break;
            case State.ModuleIntro: DrawModuleIntro(tx, ty, tw); break;
            case State.Round: DrawRound(tx, ty, tw); break;
            case State.Fatigue: DrawFatigue(tx, ty, tw); break;
            case State.BatteryDone: DrawBatteryDone(tx, ty, tw); break;
        }
        Gui.Text(L.T("Esc：離開（進度已保存，可從首頁接續）"), tx, y + h - 50 * s, Gui.Small, Theme.Muted);
    }

    private string Progress => L.F("第 {0} 組 / 約 {1} 組", _run.BatteriesDone + 1, _run.BatteriesEstimate);

    private bool? _hasLimits;

    private void DrawIntro(float tx, float ty, float tw)
    {
        var s = Gui.S;
        Gui.Text(_resumed ? L.T("接續靈敏度最佳化") : L.T("靈敏度最佳化"), tx, ty, Gui.Large, Theme.Text);
        ty += 70 * s;
        var c = _run.Context;
        string text;
        if (_resumed)
            text = L.F("已完成 {0} 組，目前階段：{1}（{2} / {3}）。\n", _run.BatteriesDone, OptimizationRun.StageName(_run.Stage), _run.StageProgress, _run.Plan.Blocks.Count) +
                   L.T("中斷時沒做完的那一組會整組重測。");
        else
            text = L.F("從你的原始靈敏度 {0:0.###} 出發，在 {1:0.###}–{2:0.###} 之間找出你表現最好的值（DPI 固定 {3:0}）。", c.Sens0, c.MinSens, c.MaxSens, _run.Dpi) +
                   (Planner.LimitsNote(c) is { Length: > 0 } ln ? ln
                       : (_hasLimits ??= Drills.Reanalysis.LatestLimits(_app) != null) ? ""
                       : L.T("建議先到「測試模組」做「上下限檢查」（約 1.5 分鐘），搜尋範圍會依你的手部穩定度與滑鼠墊空間調整。")) + "\n\n" +
                   L.T("• 每組約 90 秒：甩槍 → 微調 → 小目標 → 追蹤，同一組用同一個靈敏度。全部約 19 組（30–40 分鐘），可以分兩次做。\n") +
                   L.T("• 盲測：每組只顯示代號（例如「候選 K」），不告訴你數值，避免先入為主。全部完成後才揭曉。\n") +
                   L.T("• 流程：基準 → 粗搜（5 個候選）→ 縮小範圍 → 精搜 → 盲測驗證（ABBA 順序）。\n") +
                   L.T("• 原始靈敏度會穿插重測（錨點），用來偵測疲勞和熱身效應。每 8 分鐘提醒休息。\n") +
                   L.T("• 換靈敏度後，每組前 3 個甩槍是適應期，不計分。\n") +
                   L.T("• 用實戰的速度和專注度；速度和準度一起計分。\n") +
                   L.F("• 追蹤速度：{0}（整個最佳化固定不變；要改請先到「測試模組」頁調整，再重新開始）。\n\n", Core.Testing.TrackingOptions.Name(_run.TrackingLevel)) +
                   L.T("只改變本工具測試場景裡的靈敏度，不會讀取或修改遊戲。");
        ty += Gui.Wrapped(text, tx, ty, tw, Gui.Body, Theme.Text) + 30 * s;
        Gui.Text(_app.Focused ? L.T("按空白鍵開始") : L.T("請先點一下本視窗"), tx, ty, Gui.Large, Theme.Accent);
    }

    private void DrawRest(float tx, float ty, float tw)
    {
        var s = Gui.S;
        var mins = (DateTimeOffset.UtcNow - _lastRest).TotalMinutes;
        var left = 60 - (DateTimeOffset.UtcNow - _restStart).TotalSeconds;
        Gui.Text(L.T("休息一下"), tx, ty, Gui.Large, Theme.Cyan);
        ty += 70 * s;
        ty += Gui.Wrapped(L.F("已經連續測試約 {0:0} 分鐘。建議休息 1–2 分鐘：放開滑鼠、活動手腕和肩膀、看看遠處。\n", mins) +
                          L.T("疲勞會讓所有候選的分數一起下降，也會干擾比較。"), tx, ty, tw, Gui.Body, Theme.Text) + 30 * s;
        Gui.Text(left > 0 ? L.F("建議再休息 {0:0} 秒", left) : L.T("可以繼續了"), tx, ty, Gui.Large, left > 0 ? Theme.Muted : Theme.Good);
        ty += 70 * s;
        Gui.Text(L.T("準備好後按空白鍵"), tx, ty, Gui.Body, Theme.Accent);
    }

    private void DrawBatteryIntro(float tx, float ty, float tw)
    {
        var s = Gui.S;
        var b = _battery!;
        Gui.Text($"{Progress} · {OptimizationRun.StageName(_run.Stage)}", tx, ty, Gui.Body, Theme.Muted);
        ty += 50 * s;
        Gui.Text(L.F("候選 {0}", b.Block.BlindCode), tx, ty, Gui.Huge, Theme.Accent);
        ty += 110 * s;
        ty += Gui.Wrapped(L.T("這一組使用同一個靈敏度（以代號表示）。依序進行 甩槍 → 微調 → 小目標 → 追蹤。\n") +
                          L.T("前 3 個甩槍是適應期，不計分，可以藉此熟悉這個靈敏度。"), tx, ty, tw, Gui.Body, Theme.Text) + 30 * s;
        Gui.Text(_app.Focused ? L.T("按空白鍵開始這一組") : L.T("請先點一下本視窗"), tx, ty, Gui.Large, Theme.Accent);
    }


    private void DrawModuleIntro(float tx, float ty, float tw)
    {
        var s = Gui.S;
        var b = _battery!;
        Gui.Text(L.F("{0} · 候選 {1} · {2} / 4", Progress, b.Block.BlindCode, b.ModuleIndex + 1), tx, ty, Gui.Body, Theme.Muted);
        ty += 50 * s;
        Gui.Text(ActiveBattery.ModuleNames[b.ModuleIndex], tx, ty, Gui.Huge, Theme.Text);
        ty += 110 * s;
        var count = _drill switch
        {
            TargetDrill t => L.F("{0} 個目標", t.MeasuredTotal) + (t.PlannedCount > t.MeasuredTotal ? L.F(" + {0} 個適應", t.PlannedCount - t.MeasuredTotal) : ""),
            TrackingDrill k => L.F("{0} 段，每段 {1:0} 秒", k.MeasuredTotal, k.SegmentSeconds),
            _ => "",
        };
        ty += Gui.Wrapped(L.F("{0}。", count), tx, ty, tw, Gui.Body, Theme.Text) + 16 * s;
        var g = ModuleGuide.Battery[b.ModuleIndex];
        foreach (var (label, text, color) in new[] { (L.T("重點"), g.Focus, Theme.Accent), (L.T("計分"), g.Scoring, Theme.Muted), (L.T("要求"), g.Goal, Theme.Good) })
        {
            Gui.Text(label, tx, ty, Gui.Body, color);
            ty += Gui.Wrapped(text, tx + 90 * s, ty, tw - 90 * s, Gui.Body, Theme.Text) + 12 * s;
        }
        ty += Gui.Wrapped((AppSettings.Current.ResetViewAfterTrial ? L.T("視角：每題結束後自動回到 0°（正前方，柱子上標「0° 起點」）。") : L.T("視角：目標方向以你當下的準心為準；轉遠了可以對著「0° 起點」柱子轉回來。")) + L.T("誤點可按 Backspace 作廢上一題重測。"), tx, ty, tw, Gui.Small, Theme.Muted) + 24 * s;
        Gui.Text(_app.Focused ? L.T("按空白鍵開始") : L.T("請先點一下本視窗"), tx, ty, Gui.Large, Theme.Accent);
    }

    private void DrawRound(float tx, float ty, float tw)
    {
        var s = Gui.S;
        var r = _run.LastRound!;
        var finished = _run.Stage == OptStage.Done ? OptStage.Validation : _run.Stage - 1;
        Gui.Text(L.F("{0}完成", OptimizationRun.StageName(finished)), tx, ty, Gui.Large, Theme.Good);
        ty += 66 * s;
        Gui.Text(L.T("目前各候選的總分（95% 信賴區間）。數值在全部完成後揭曉。"), tx, ty, Gui.Body, Theme.Muted);
        ty += 52 * s;
        ty = DrawCandidateBars(r.Candidates, _run.CodeMap(), tx, ty, tw, reveal: false);
        ty += 24 * s;
        var next = _run.Stage == OptStage.Done
            ? L.T("所有階段完成，按空白鍵計算建議。")
            : L.F("下一步：{0}，{1} 組。", OptimizationRun.StageName(_run.Stage), _run.Plan.Blocks.Count) + _run.Stage switch
            {
                OptStage.Coarse => L.T("測 5 個差距較大的候選，看出大致方向。"),
                OptStage.Bracket => L.T("在可能最好的範圍內加測，並重測目前最佳與錨點。"),
                OptStage.Fine => L.T("用模型挑出最可能更好的點。"),
                OptStage.Validation => L.T("最佳候選與對照組以 ABBA 順序盲測，確認差異是否真實。"),
                _ => "",
            };
        ty += Gui.Wrapped(next, tx, ty, tw, Gui.Body, Theme.Text) + 24 * s;
        Gui.Text(L.T("按空白鍵繼續"), tx, ty, Gui.Large, Theme.Accent);
    }

    /// <summary>候選的分數長條與信賴區間。reveal = 是否顯示 sens 數值。</summary>
    internal static float DrawCandidateBars(IReadOnlyList<CandidateResult> cands, IReadOnlyDictionary<double, string> codes, float tx, float ty, float tw, bool reveal, float rowH = 0, double? highlight = null)
    {
        var s = Gui.S;
        var lo = Math.Max(0, cands.Where(c => double.IsFinite(c.OverallCi.Low)).Select(c => c.OverallCi.Low).DefaultIfEmpty(0).Min() - 5);
        var hi = Math.Min(100, cands.Where(c => double.IsFinite(c.OverallCi.High)).Select(c => c.OverallCi.High).DefaultIfEmpty(100).Max() + 5);
        if (hi - lo < 10) hi = lo + 10;
        if (rowH <= 0) rowH = 44 * s;
        var labelW = 260 * s;
        var barX = tx + labelW;
        var barW = tw - labelW - 200 * s;
        var best = highlight is { } h ? cands.FirstOrDefault(c => Evaluation.SameSens(c.Sens, h)) ?? Planner.Best(cands) : Planner.Best(cands);
        var order = reveal ? cands.OrderBy(c => c.Sens).ToList() : cands.OrderBy(c => codes.GetValueOrDefault(Math.Round(c.Sens, 4), "?"), StringComparer.Ordinal).ToList();
        foreach (var c in order)
        {
            var code = codes.GetValueOrDefault(Math.Round(c.Sens, 4), "?");
            var label = reveal ? $"{c.Sens:0.###}" : L.F("候選 {0}", code);
            var color = ReferenceEquals(c, best) ? Theme.Good : c.Dominated ? Theme.Muted : Theme.Text;
            Gui.Text(label, tx, ty, Gui.Body, color);
            float X(double v) => barX + (float)((Math.Clamp(v, lo, hi) - lo) / (hi - lo)) * barW;
            var cy = ty + 18 * s;
            Raylib.DrawRectangleRec(new Rectangle(barX, cy - 1, barW, 2), Theme.Overlay);
            if (double.IsFinite(c.OverallCi.Low) && double.IsFinite(c.OverallCi.High))
                Raylib.DrawRectangleRec(new Rectangle(X(c.OverallCi.Low), cy - 6 * s, Math.Max(2, X(c.OverallCi.High) - X(c.OverallCi.Low)), 12 * s), new Color(color.R, color.G, color.B, (byte)90));
            if (double.IsFinite(c.Overall)) Raylib.DrawCircleV(new System.Numerics.Vector2(X(c.Overall), cy), 7 * s, color);
            Gui.Text(L.F("{0} 分 · {1} 組", Gui.F(c.Overall, "0.0"), c.Blocks), barX + barW + 24 * s, ty, Gui.Small, Theme.Muted);
            ty += rowH;
        }
        return ty;
    }

    private void DrawBatteryDone(float tx, float ty, float tw)
    {
        var s = Gui.S;
        var d = _lastDone!;
        Gui.Text(L.F("候選 {0} 這一組完成", d.BlindCode), tx, ty, Gui.Large, Theme.Good);
        ty += 70 * s;
        var reference = Evaluation.ReferenceOf(_run.Done, _run.Context.Sens0);
        var sc = Scoring.Score(d.Data, reference);
        var parts = ModuleScores.Names.Zip(sc.ToArray()).Where(p => double.IsFinite(p.Second)).Select(p => $"{p.First} {p.Second:0}");
        ty += Gui.Wrapped(L.F("本組分數：總分 {0}（{1}）。\n", Gui.F(sc.Overall(_run.Context.Weights), "0.0"), string.Join(L.T("、"), parts)) +
                          L.F("有效項目：甩槍 {0}、微調 {1}、小目標 {2}、追蹤 {3} 段。", d.Data.Flick.Count, d.Data.Micro.Count, d.Data.Precision.Count, d.Data.Tracking.Count),
            tx, ty, tw, Gui.Body, Theme.Text) + 30 * s;
        if (_run.CanDiscardLast)
            ty += Gui.Wrapped(L.T("這組有明顯失誤（誤點、分心、手滑）？按 R 作廢這一組，同一個候選馬上重測一次。作廢的資料會保留但不計分。"),
                tx, ty, tw, Gui.Body, Theme.Warn) + 30 * s;
        Gui.Text(_retestSens != null ? L.T("按空白鍵完成加測並重新計算建議") : L.T("沒問題就按空白鍵繼續"), tx, ty, Gui.Large, Theme.Accent);
    }

    private void DrawFatigue(float tx, float ty, float tw)
    {
        var s = Gui.S;
        var d = _run.Drift();
        Gui.Text(L.T("可能疲勞了"), tx, ty, Gui.Large, Theme.Warn);
        ty += 70 * s;
        var drop = d.FirstScore > 0 ? (1 - d.LastScore / d.FirstScore) * 100 : double.NaN;
        ty += Gui.Wrapped(L.F("原始靈敏度（錨點）這次的分數比第一次低 {0}%（{1} → {2}）。\n\n", Gui.F(drop, "0"), Gui.F(d.FirstScore, "0.0"), Gui.F(d.LastScore, "0.0")) +
                          L.T("疲勞時所有候選都會變差，比較結果會比較不可靠。建議今天先到這裡：按 Esc 離開，進度已保存，下次從首頁「接續」即可。\n") +
                          L.T("如果只是剛好失手，也可以休息一下後按空白鍵繼續。"), tx, ty, tw, Gui.Body, Theme.Text) + 30 * s;
        Gui.Text(L.T("Esc：先離開　·　空白鍵：繼續"), tx, ty, Gui.Large, Theme.Accent);
    }

    private void DrawRunning()
    {
        var cam = Arena.Camera(_app.Look);
        _drill!.Draw(cam);
        var s = Gui.S;
        var b = _battery!;
        Gui.Text(L.F("靈敏度最佳化 · {0} · 候選 {1} · {2}", OptimizationRun.StageName(_run.Stage), b.Block.BlindCode, Progress), 30 * s, 24 * s, Gui.Body, Theme.Muted);
        Gui.TextRight($"{ActiveBattery.ModuleNames[b.ModuleIndex]} {_drill.MeasuredDone} / {_drill.MeasuredTotal}", AppHost.W - 30 * s, 24 * s, Gui.Large, Theme.Text);
        Gui.TextRight($"{Raylib.GetFPS()} FPS · {Gui.F(_app.RecentHz, "0")} Hz", AppHost.W - 30 * s, 76 * s, Gui.Small, Theme.Muted);
        if (_state == State.Paused)
        {
            var cx = AppHost.W / 2f;
            Raylib.DrawRectangle(0, 0, AppHost.W, AppHost.H, Theme.Overlay);
            Gui.TextCentered(L.T("視窗失去焦點，已暫停。"), cx, AppHost.H * 0.40f, Gui.Large, Theme.Warn);
            Gui.TextCentered(L.T("點回本視窗後按空白鍵繼續；Esc 離開（進度已保存）"), cx, AppHost.H * 0.48f, Gui.Body, Theme.Text);
        }
    }
}
