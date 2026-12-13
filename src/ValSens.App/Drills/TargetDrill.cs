using System.Globalization;
using Raylib_cs;
using ValSens.App.Ui;
using ValSens.App.World;
using ValSens.Core.Analysis;
using ValSens.Core.Input;
using ValSens.Core.Testing;
using ValSens.Data;

namespace ValSens.App.Drills;

/// <summary>靜態目標類模組的設定。</summary>
internal sealed record TargetModule(
    string Module, string Title, string Intro, string Movement,
    Func<int, IReadOnlyList<TargetSpec>> Plan, long TimeoutUs, bool SmallTargets)
{
    /// <summary>畫成人形（身體 + 頭），只有頭部算命中。</summary>
    public bool Humanoid { get; init; }
    /// <summary>目標只出現一段時間（自適應階梯）；逾時算失誤，不補測。</summary>
    public bool TimeLimited { get; init; }
    /// <summary>屬於 VALORANT 情境測試。</summary>
    public bool Scenario { get; init; }

    public static TargetModule Flick => new("flick", L.T("甩槍測試"),
        ModuleGuide.Flick.Text + L.T("\n\n保持滑鼠靜止，目標會在隨機時間出現（左右隨機）；目標在畫面外時邊緣有箭頭。4 秒未點擊視為逾時。"),
        L.T("甩槍"), seed => FlickPlan.Create(seed), 4_000_000, false);

    public static TargetModule Micro => new("micro", L.T("微調測試"),
        ModuleGuide.Micro.Text + L.T("\n\n目標出現在準心附近任意方向，越近越小；目標外有一圈提示框。"),
        L.T("修正"), seed => MicroPlan.Create(seed), 5_000_000, true);

    public static TargetModule Precision => new("precision", L.T("小目標"),
        ModuleGuide.Precision.Text + L.T("\n\n6 秒未點擊視為逾時。"),
        L.T("移動"), seed => PrecisionPlan.Create(seed), 6_000_000, true);

    public static TargetModule TwoStep => new("twostep", L.T("一次 / 二次定位"),
        ModuleGuide.TwoStep.Text + L.T("\n\n目標是人形（身體 + 頭），出現在 6°–45° 外，只有打在頭上才算命中。4 秒未點擊視為逾時。"),
        L.T("甩槍"), seed => ScenarioPlans.TwoStep(seed), 4_000_000, false) { Scenario = true, Humanoid = true };

    public static TargetModule Turn => new("turn", L.T("大角度轉身"),
        L.T("目標出現在背後（120°–180°），畫面邊緣有箭頭指示方向。用你平常被繞後時的方式轉過去點擊。"),
        L.T("轉身"), seed => TurnPlan.Create(seed), 6_000_000, false);

    public static TargetModule Scoped => new("scoped", L.T("開鏡甩槍"), ModuleGuide.Scoped.Text,
        L.T("甩槍"), seed => ScopedPlan.SetTargets(seed, 0), 4_000_000, false);

    public static TargetModule Speed => new("speed", L.T("快速定位"),
        ModuleGuide.Speed.Text + L.T("\n\n目標是頭部大小的圓點，只出現一小段時間就消失；時間會依你的表現自動調整。"),
        L.T("甩槍"), seed => ScenarioPlans.Speed(seed), 2_500_000, false) { Scenario = true, TimeLimited = true };
}

/// <summary>
/// 靜態目標測驗。每個 trial：
///   靜止 250 ms → 隨機等待 300–700 ms（期間移動則重來，避免預判）→ 目標出現（相對於當下視角）
///   → 點擊左鍵（以原始 LeftDown 事件的時間與當下累積角度為準，不受幀率影響）或逾時 → 回饋 400 ms。
/// 含背景事件、pitch 撞到上下限、逾時的 trial 標記後在最後補測；中斷的 trial 恢復後重測。
/// </summary>
internal sealed class TargetDrill : Drill
{
    private enum Step { WaitStill, Foreperiod, Active, Feedback }

    private const long StillUs = 250_000;
    private const long FeedbackUs = 400_000;

    private readonly TargetModule _cfg;
    private readonly Random _rng;
    private readonly List<TargetSpec> _queue;
    private readonly List<RawMouseEvent> _trialEvents = new(65536);
    private readonly int _measuredTotal, _maxRetries;
    private int _queueIndex, _seq, _measuredDone, _token;

    private Step _step;
    private long _stepUs, _lastMotionUs, _foreperiodEndUs, _startUs;
    private double _startYaw, _startPitch, _targetYaw, _targetPitch, _relPitch;
    private TargetSpec? _spec;
    private bool _sawBackground, _lastHit;
    private double _clickYaw, _clickPitch;
    private string? _lastText, _notice;

    /// <summary>快速定位：自適應的出現時間與每題結果。</summary>
    public Staircase Window { get; } = new();
    public List<SpeedTrial> SpeedResults { get; } = [];
    private long _timeoutUs;

    /// <summary>有效、非暖身 trial 的分析結果（依完成順序）。</summary>
    public List<TrialMetrics> Results { get; } = [];
    public int Retries { get; private set; }
    /// <summary>trial 編號的起點：同一個 block 裡接在其他測驗之後時使用（例如上下限檢查的轉身接在持槍穩定之後）。</summary>
    public int SeqBase { init => _seq = value; }
    /// <summary>回饋文字是否顯示 over / under 判定（盲測時仍可顯示，因為不透露 sens）。</summary>
    public bool ShowFeedback { get; init; } = true;
    /// <summary>附加到每題 extra_json 的欄位（不含大括號，例如 "\"cand\":2"）。</summary>
    public string? ExtraJsonFields { get; init; }
    /// <summary>開鏡畫面：不畫一般準心（由開鏡遮罩的十字線代替），且以小圓點標示準心中心。</summary>
    public bool Scoped { get; init; }

    public TargetDrill(DrillContext ctx, TargetModule cfg, IReadOnlyList<TargetSpec>? plan = null, int maxRetries = 12) : base(ctx)
    {
        _cfg = cfg;
        _rng = new Random(ctx.Seed ^ 0x5EED);
        _queue = [.. plan ?? cfg.Plan(ctx.Seed)];
        _measuredTotal = _queue.Count(q => !q.IsWarmup);
        _maxRetries = maxRetries;
    }

    public TargetModule Config => _cfg;
    public int PlannedCount => _queue.Count;
    public override string Module => _cfg.Module;
    public override int MeasuredDone => _measuredDone;
    public override int MeasuredTotal => _measuredTotal;
    public override string Summary => L.F("完成 {0} 個有效目標（補測 {1} 次）。", _measuredDone, Retries);

    public override (double Yaw, double Pitch)? AimPoint => _step == Step.Active ? (_targetYaw, _targetPitch) : null;
    public override bool WantsClick => true;
    public override int Token => _token;

    public override void Start(long now)
    {
        _lastMotionUs = now;
        RequireHome();
        Enter(Step.WaitStill, now);
    }

    public override void Resume(long now) => Enter(Step.WaitStill, now);

    private void Enter(Step s, long now)
    {
        Log.Debug($"{Module} {_step} -> {s} @ {now / 1000} ms, queue {_queueIndex}/{_queue.Count}, pitch {App.Look.Pitch:0.0}");
        _step = s;
        _stepUs = now;
    }

    // 重做上一題（Backspace）：上一題有效且計分時，可以作廢並馬上重測
    private int _lastSeq = -1;
    private TargetSpec? _lastSpec;
    private TrialMetrics? _lastMetrics;
    public int Redos { get; private set; }
    /// <summary>目前是否可以重做上一題。</summary>
    public bool CanRedo => !_cfg.TimeLimited && _lastMetrics != null && _step is Step.Feedback or Step.WaitStill or Step.Foreperiod;

    /// <summary>作廢上一題（資料庫標記 user_redo），並把同一個目標排在下一題。</summary>
    public void RedoLast()
    {
        if (!CanRedo) return;
        var seq = _lastSeq;
        var block = Ctx.BlockId;
        App.DbAsync(db => db.InvalidateTrial(block, seq, "user_redo"));
        Results.Remove(_lastMetrics!);
        _measuredDone--;
        Redos++;
        // Feedback 中 _queueIndex 還指向上一題；之後才前進
        var at = _step == Step.Feedback ? _queueIndex + 1 : _queueIndex;
        _queue.Insert(Math.Min(at, _queue.Count), _lastSpec!);
        _lastMetrics = null;
        _lastText = L.T("已作廢上一題，馬上重測同一個目標");
        Log.Info($"{Module} 使用者作廢 seq {seq}");
    }

    public override void Update(long now)
    {
        if (Finished) return;
        if (Raylib.IsKeyPressed(KeyboardKey.Backspace)) RedoLast();
        foreach (var e in App.Events)
        {
            if (e.HasMotion) _lastMotionUs = e.TimeUs;
            if (_step == Step.Active && e.TimeUs > _startUs)
            {
                _trialEvents.Add(e);
                if (e.Background) _sawBackground = true;
            }
            App.Look.Apply(e);
            if (_step == Step.Active && (e.Buttons & MouseButtonChange.LeftDown) != 0 && e.TimeUs > _startUs)
                Complete(e.TimeUs, timedOut: false);
        }

        switch (_step)
        {
            case Step.WaitStill:
                if (!HomeReady) break;
                if (!TargetPlacement.StartPitchOk(App.Look.Pitch, Arena.MinTargetPitchDeg))
                {
                    _notice = L.T("請把準心移回地平線附近");
                    break;
                }
                _notice = null;
                if (now - _lastMotionUs >= StillUs && now - _stepUs >= StillUs)
                {
                    _foreperiodEndUs = now + _rng.Next(300_000, 700_001);
                    Enter(Step.Foreperiod, now);
                }
                break;
            case Step.Foreperiod:
                if (_lastMotionUs > _stepUs) Enter(Step.WaitStill, now); // 提前移動：重來
                else if (now >= _foreperiodEndUs) Spawn(now);
                break;
            case Step.Active:
                if (now - _startUs > _timeoutUs) Complete(_startUs + _timeoutUs, timedOut: true);
                break;
            case Step.Feedback:
                // 最後一題多留一點時間，讓使用者有機會按 Backspace 重做
                if (now - _stepUs >= (_queueIndex == _queue.Count - 1 ? 1_500_000 : FeedbackUs)) Next(now);
                break;
        }
    }

    private void Spawn(long now)
    {
        _spec = _queue[_queueIndex];
        ClearHome();
        _startYaw = App.Look.Yaw;
        _startPitch = App.Look.Pitch;
        _relPitch = TargetPlacement.SafeRelativePitch(_startPitch, _spec.TargetPitch, Arena.MinTargetPitchDeg);
        _targetYaw = _startYaw + _spec.TargetYaw;
        _targetPitch = _startPitch + _relPitch;
        _trialEvents.Clear();
        _sawBackground = false;
        App.Look.ResetClampFlag();
        _startUs = now;
        _timeoutUs = _cfg.TimeLimited ? (long)((_spec.IsWarmup ? 1200 : Window.CurrentMs) * 1000) : _cfg.TimeoutUs;
        _token++;
        Enter(Step.Active, now);
    }

    private TrialRecord Record(long endUs, bool timedOut, string? invalid)
    {
        var spec = _spec!;
        return new TrialRecord(Ctx.SessionId, Ctx.BlockId, _seq++, DateTimeOffset.UtcNow, Ctx.Dpi, Ctx.Sens, Ctx.PollingHz, _startUs, endUs)
        {
            IsWarmup = spec.IsWarmup,
            TimedOut = timedOut,
            Valid = invalid == null,
            InvalidReason = invalid,
            ExtraJson = string.Create(CultureInfo.InvariantCulture,
                $"{{\"module\":\"{Module}\",\"plan_index\":{spec.Index},\"start_yaw\":{_startYaw:0.####},\"start_pitch\":{_startPitch:0.####},\"seed\":{Ctx.Seed},\"window_ms\":{_timeoutUs / 1000.0:0.#}{(ExtraJsonFields == null ? "" : "," + ExtraJsonFields)}}}"),
        };
    }

    private TrialMetrics Analyze(long endUs, List<RawMouseEvent> events)
    {
        var spec = _spec!;
        return TrialAnalyzer.Analyze(new TrialInput(spec.TargetYaw, _relPitch, spec.RadiusDeg, Ctx.Sens, _startUs, endUs, events));
    }

    private void Complete(long endUs, bool timedOut)
    {
        var spec = _spec!;
        var events = _trialEvents.Where(e => e.TimeUs <= endUs).ToList();
        var m = Analyze(endUs, events);
        string? invalid = _sawBackground ? "background_input" : App.Look.PitchClamped ? "pitch_clamped" : null;
        var record = Record(endUs, timedOut, invalid);
        App.DbAsync(db => db.InsertTrial(record, m, events));
        _lastMetrics = null;

        _clickYaw = _startYaw + m.FinalYaw;
        _clickPitch = _startPitch + m.FinalPitch;
        _lastHit = !timedOut && m.Hit;
        if (_cfg.TimeLimited && invalid == null)
        {
            // 快速定位：逾時 = 目標消失前沒點到，算失誤，不補測
            if (!spec.IsWarmup)
            {
                SpeedResults.Add(new SpeedTrial(_timeoutUs / 1000.0, _lastHit, spec.AngleDeg));
                Window.Update(_lastHit);
                _measuredDone++;
            }
            _lastText = (spec.IsWarmup ? L.T("暖身 · ") : "") + (_lastHit ? L.F("命中（{0:0} ms）", m.TotalDurationMs) : timedOut ? L.T("目標消失前沒點到") : L.T("沒打中頭")) +
                        (spec.IsWarmup ? "" : L.F("  ·  下一題出現 {0:0} ms", Window.CurrentMs));
        }
        else if (invalid != null || timedOut)
        {
            Requeue(spec);
            _lastText = timedOut ? L.T("逾時（之後補測）") : L.T("這次輸入無效（之後補測）");
        }
        else
        {
            if (!spec.IsWarmup)
            {
                _measuredDone++;
                Results.Add(m);
                _lastSeq = record.Seq;
                _lastSpec = spec;
                _lastMetrics = m;
            }
            var verdict = _cfg.Module == "oneshot"
                ? (ScenarioSummary.PrimaryOnTarget(m) ? L.T("一次定位成功") : m.Hit ? L.T("二次修正後命中") : L.T("沒打中頭"))
                : _cfg.Humanoid ? (m.Hit ? L.T("爆頭") : L.T("沒打中頭"))
                : m.Overshoot ? L.T("第一段過頭") : m.Undershoot ? L.T("第一段不足") : L.T("第一段準確");
            _lastText = ShowFeedback
                ? L.F("{0}誤差 {1:0.00}°  ·  {2}  ·  修正 {3} 次", (spec.IsWarmup ? L.T("暖身 · ") : ""), m.RadialError, verdict, m.CorrectionCount)
                : spec.IsWarmup ? L.T("暖身") : null;
        }
        Enter(Step.Feedback, App.Input.NowUs);
    }

    public override void Interrupt(string reason)
    {
        if (_step != Step.Active) return;
        var end = App.Input.NowUs;
        var events = _trialEvents.ToList();
        var m = Analyze(end, events);
        var record = Record(end, false, reason);
        App.DbAsync(db => db.InsertTrial(record, m, events));
        // 不需補排：_queueIndex 未前進，恢復後會重測同一個目標
        _step = Step.WaitStill;
    }

    private void Requeue(TargetSpec spec)
    {
        if (spec.IsWarmup || Retries >= _maxRetries) return;
        Retries++;
        _queue.Add(spec);
    }

    private void Next(long now)
    {
        _queueIndex++;
        if (_queueIndex >= _queue.Count)
        {
            Finished = true;
            return;
        }
        // 每題結束後請使用者自己把準心移回起點（不自動跳回，滑鼠位置與視角保持一致）
        RequireHome();
        Enter(Step.WaitStill, now);
    }

    // ------------------------------------------------------------ 繪製

    public override void Draw(Camera3D cam)
    {
        var s = Gui.S;
        var cx = AppHost.W / 2f;
        Raylib.BeginMode3D(cam);
        Arena.DrawWorld();
        if (_step == Step.Active && !_cfg.SmallTargets)
        {
            if (_cfg.Humanoid) Arena.DrawHumanoid(_targetYaw, _targetPitch, Theme.Target);
            else Arena.DrawTarget(_targetYaw, _targetPitch, _spec!.RadiusDeg, Theme.Target);
        }
        if (_step == Step.Feedback && _spec != null)
        {
            if (_cfg.Humanoid) Arena.DrawHumanoid(_targetYaw, _targetPitch, _lastHit ? new Color(74, 222, 128, 140) : new Color(255, 70, 85, 110));
            else if (!_cfg.SmallTargets)
                Arena.DrawTarget(_targetYaw, _targetPitch, _spec.RadiusDeg, _lastHit ? new Color(74, 222, 128, 140) : new Color(255, 70, 85, 110));
            Arena.DrawMarker(_clickYaw, _clickPitch, Theme.Warn, _cfg.SmallTargets ? 0.03f : 0.12f);
        }
        Raylib.EndMode3D();
        Arena.DrawDirectionLabels(cam, App.Look);

        if (Scoped)
        {
            Arena.DrawScopeOverlay(AppHost.W, AppHost.H);
            Raylib.DrawCircle(AppHost.W / 2, AppHost.H / 2, Math.Max(1.5f, 2 * s), Theme.Crosshair);
        }
        else Arena.DrawCrosshair(AppHost.W, AppHost.H, hollowCenter: _cfg.SmallTargets);
        if (_cfg.SmallTargets && _step is Step.Active or Step.Feedback && _spec != null)
            DrawSmallTarget(cam, _step == Step.Feedback ? (_lastHit ? Theme.Good : Theme.Bad) : Theme.Target);
        if (_step == Step.Active) ArrowIfOffscreen(cam, _targetYaw, _targetPitch);

        if (_lastText != null && _step is Step.Feedback or Step.WaitStill or Step.Foreperiod)
            Gui.TextCentered(_lastText, cx, AppHost.H * 0.70f, Gui.Body, _lastHit ? Theme.Good : Theme.Warn);
        DrawHomeGuide(cam);
        if (_step == Step.WaitStill && !ReturningHome)
            Gui.TextCentered(_notice ?? L.T("保持滑鼠靜止…"), cx, AppHost.H * 0.62f, Gui.Body, _notice != null ? Theme.Warn : Theme.Muted);
        if (CanRedo)
            Gui.TextCentered(L.T("誤點了？按 Backspace 作廢上一題並重測"), cx, AppHost.H * 0.75f, Gui.Small, Theme.Muted);
        if (_spec?.IsWarmup == true && _step is Step.Active or Step.Feedback)
            Gui.TextCentered(L.T("暖身"), cx, 30 * s + 50 * s, Gui.Body, Theme.Muted);
    }

    /// <summary>小目標：以 2D 繪製（保證至少 2 像素可見），外加提示框。</summary>
    private void DrawSmallTarget(Camera3D cam, Color color)
    {
        if (Arena.ToScreen(cam, App.Look, _targetYaw, _targetPitch) is not { } p) return;
        var r = Math.Max(2f * Gui.S, (float)Arena.AngleToPixels(_spec!.RadiusDeg, AppHost.H));
        Raylib.DrawCircleV(p, r, color);
        var box = Math.Max(14 * Gui.S, r * 3);
        Raylib.DrawRectangleLinesEx(new Rectangle(p.X - box, p.Y - box, 2 * box, 2 * box), 1, new Color(color.R, color.G, color.B, (byte)110));
    }
}
