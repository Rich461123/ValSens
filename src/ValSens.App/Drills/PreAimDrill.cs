using System.Globalization;
using System.Numerics;
using Raylib_cs;
using ValSens.App.Ui;
using ValSens.App.World;
using ValSens.Core.Analysis;
using ValSens.Core.Input;
using ValSens.Core.Testing;
using ValSens.Data;

namespace ValSens.App.Drills;

/// <summary>
/// 預瞄（準心擺放）。每題：
///   出現一面牆（17 m 外）→ 使用者把準心放到牆邊、頭的高度 → 準心在牆角附近靜止後隨機等 0.5–1.5 秒
///   → 敵人（20 m 外，人形）從牆後探出：出現時已在牆邊外 0.3°–1.2°，以約 15°/s 往外移動 150–300 ms 後停下
///   → 點擊（只算爆頭）或 2 秒逾時 → 回饋。
/// 主要量測：敵人出現瞬間準心與頭部的水平 / 高度差（準心擺放）、反應時間、點擊時間、是否爆頭。
/// </summary>
internal sealed class PreAimDrill : Drill
{
    private enum Step { Setup, Hold, Peek, Feedback }

    private const double WallDistance = 17, WallWidthDeg = 12, WallHeight = 3.2;
    private const double ZoneYawDeg = 6, ZonePitchDeg = 4;
    private const long StillUs = 250_000, TimeoutUs = 2_000_000, FeedbackUs = 700_000;

    private readonly List<PreAimSpec> _queue;
    private readonly Random _rng;
    private readonly List<RawMouseEvent> _events = new(16384);
    private readonly int _measuredTotal;
    private int _index, _seq, _measuredDone, _token;

    private Step _step;
    private long _stepUs, _lastMotionUs, _holdEndUs, _peekUs, _firstMoveUs;
    private double _startYaw, _cornerYaw, _headPitch;
    private double _placeH, _placeV, _peekLookYaw, _peekLookPitch;
    private bool _sawBackground, _lastHit;
    private string? _lastText;
    private PreAimSpec Spec => _queue[Math.Clamp(_index, 0, _queue.Count - 1)];

    public List<PreAimTrial> Results { get; } = [];

    public PreAimDrill(DrillContext ctx, IReadOnlyList<PreAimSpec> plan) : base(ctx)
    {
        _queue = [.. plan];
        _rng = new Random(ctx.Seed ^ 0x9A1);
        _measuredTotal = plan.Count(p => !p.IsWarmup);
    }

    public override string Module => "preaim";
    public override int MeasuredDone => _measuredDone;
    public override int MeasuredTotal => _measuredTotal;
    public override string Summary => L.F("完成 {0} 題。", _measuredDone);
    public override bool WantsClick => true;
    public override int Token => _token;

    /// <summary>敵人頭部目前的 yaw（出現後往外移動一段時間再停下）。</summary>
    private double HeadYaw(long now)
    {
        var t = Math.Clamp((now - _peekUs) / 1000.0, 0, Spec.PeekDurationMs);
        return _cornerYaw + Spec.PeekDir * (Spec.PeekOffsetDeg + Spec.PeekSpeedDegPerSec * t / 1000);
    }

    public override (double Yaw, double Pitch)? AimPoint => _step switch
    {
        Step.Setup or Step.Hold => (_cornerYaw + Spec.PeekDir * 0.4, _headPitch),
        Step.Peek => (HeadYaw(App.Input.NowUs), _headPitch),
        _ => null,
    };

    public override void Start(long now)
    {
        _lastMotionUs = now;
        Begin(now);
    }

    public override void Resume(long now) => Begin(now);

    private void Begin(long now)
    {
        // 不自動跳回：牆角放在起點方向（設定開啟時）或目前方向，使用者自己移到牆角
        _startYaw = AppSettings.Current.ResetViewAfterTrial ? HomeYaw(App.Look.Yaw) : App.Look.Yaw;
        _cornerYaw = _startYaw + Spec.CornerYaw;
        _headPitch = Spec.HeadPitch;
        _token++;
        Enter(Step.Setup, now);
    }

    private void Enter(Step s, long now)
    {
        _step = s;
        _stepUs = now;
    }

    private bool InZone => Math.Abs(NormalizeDeg(App.Look.Yaw - _cornerYaw)) <= ZoneYawDeg && Math.Abs(App.Look.Pitch - _headPitch) <= ZonePitchDeg;

    public override void Update(long now)
    {
        if (Finished) return;
        if (Raylib.IsKeyPressed(KeyboardKey.Backspace)) RedoLast(now);
        foreach (var e in App.Events)
        {
            if (e.HasMotion) _lastMotionUs = e.TimeUs;
            if (_step == Step.Peek && e.TimeUs > _peekUs)
            {
                _events.Add(e);
                if (e.Background) _sawBackground = true;
                if (e.HasMotion && _firstMoveUs == 0) _firstMoveUs = e.TimeUs;
            }
            App.Look.Apply(e);
            if (_step == Step.Peek && (e.Buttons & MouseButtonChange.LeftDown) != 0 && e.TimeUs > _peekUs)
                Complete(e.TimeUs, timedOut: false);
        }

        switch (_step)
        {
            case Step.Setup:
                if (InZone && now - _lastMotionUs >= StillUs)
                {
                    _holdEndUs = now + _rng.Next(500_000, 1_500_001);
                    Enter(Step.Hold, now);
                }
                break;
            case Step.Hold:
                // 等待中可以微調，但離開牆角附近就重新等
                if (!InZone) Enter(Step.Setup, now);
                else if (now >= _holdEndUs) Peek(now);
                break;
            case Step.Peek:
                if (now - _peekUs > TimeoutUs) Complete(_peekUs + TimeoutUs, timedOut: true);
                break;
            case Step.Feedback:
                if (now - _stepUs >= FeedbackUs) Next(now);
                break;
        }
    }

    private void Peek(long now)
    {
        _peekUs = now;
        _firstMoveUs = 0;
        _events.Clear();
        _sawBackground = false;
        App.Look.ResetClampFlag();
        _peekLookYaw = App.Look.Yaw;
        _peekLookPitch = App.Look.Pitch;
        // 準心擺放誤差：水平以「往外探出」為正（負 = 準心在牆內側，敵人出現時已經越過準心）
        _placeH = NormalizeDeg(_peekLookYaw - HeadYaw(now)) * Spec.PeekDir;
        _placeV = _peekLookPitch - _headPitch;
        _token++;
        Enter(Step.Peek, now);
    }

    private void Complete(long endUs, bool timedOut)
    {
        var spec = Spec;
        var events = _events.Where(e => e.TimeUs <= endUs).ToList();
        var headYaw = HeadYaw(endUs);
        var dYaw = NormalizeDeg(App.Look.Yaw - headYaw);
        var dPitch = App.Look.Pitch - _headPitch;
        var hit = !timedOut && Humanoid.OnHead(dYaw, dPitch);
        // 以點擊瞬間的頭部位置作為目標存檔（相對於敵人出現時的視角），原始輸入可重新分析
        var input = new TrialInput(NormalizeDeg(headYaw - _peekLookYaw), _headPitch - _peekLookPitch, Humanoid.HeadRadiusDeg, Ctx.Sens, _peekUs, endUs, events);
        var m = TrialAnalyzer.Analyze(input);
        var react = _firstMoveUs > 0 ? (_firstMoveUs - _peekUs) / 1000.0 : double.NaN;
        var click = (endUs - _peekUs) / 1000.0;
        string? invalid = _sawBackground ? "background_input" : App.Look.PitchClamped ? "pitch_clamped" : null;
        var record = new TrialRecord(Ctx.SessionId, Ctx.BlockId, _seq++, DateTimeOffset.UtcNow, Ctx.Dpi, Ctx.Sens, Ctx.PollingHz, _peekUs, endUs)
        {
            IsWarmup = spec.IsWarmup,
            TimedOut = timedOut,
            Valid = invalid == null,
            InvalidReason = invalid,
            ExtraJson = string.Create(CultureInfo.InvariantCulture,
                $"{{\"module\":\"preaim\",\"plan_index\":{spec.Index},\"corner_yaw\":{spec.CornerYaw:0.####},\"peek_dir\":{spec.PeekDir},\"peek_offset\":{spec.PeekOffsetDeg:0.####}," +
                $"\"place_h\":{_placeH:0.####},\"place_v\":{_placeV:0.####},\"react_ms\":{(double.IsFinite(react) ? react : -1):0.#},\"click_ms\":{click:0.#},\"hit\":{(hit ? 1 : 0)},\"seed\":{Ctx.Seed}}}"),
        };
        App.DbAsync(db => db.InsertTrial(record, m, events));
        _lastHit = hit;
        if (invalid != null)
        {
            _lastText = L.T("這次輸入無效，重測同一題");
            _index--; // Next 會再前進回同一題
        }
        else
        {
            if (!spec.IsWarmup)
            {
                Results.Add(new PreAimTrial(_placeH, _placeV, react, click, hit));
                _measuredDone++;
                _lastSeq = record.Seq;
            }
            _lastText = (spec.IsWarmup ? L.T("暖身 · ") : "") + (hit ? L.T("爆頭") : timedOut ? L.T("逾時") : L.T("沒打中頭")) +
                        L.F("  ·  出現時準心差 水平 {0:0.00}° / 高度 {1:+0.00;-0.00;0.00}°  ·  反應 {2}", Math.Abs(_placeH), _placeV, (double.IsFinite(react) ? $"{react:0} ms" : "—"));
        }
        Enter(Step.Feedback, App.Input.NowUs);
    }

    private int _lastSeq = -1;
    public bool CanRedo => _lastSeq >= 0 && _step is Step.Feedback or Step.Setup && Results.Count > 0;

    private void RedoLast(long now)
    {
        if (!CanRedo) return;
        var seq = _lastSeq;
        var block = Ctx.BlockId;
        App.DbAsync(db => db.InvalidateTrial(block, seq, "user_redo"));
        Results.RemoveAt(Results.Count - 1);
        _measuredDone--;
        _lastSeq = -1;
        if (_step == Step.Setup) _index--; // 已經前進到下一題
        _lastText = L.T("已作廢上一題，馬上重測");
        Begin(now);
    }

    private void Next(long now)
    {
        _index++;
        if (_index >= _queue.Count)
        {
            Finished = true;
            return;
        }
        Begin(now);
    }

    public override void Interrupt(string reason)
    {
        if (_step != Step.Peek) return;
        var end = App.Input.NowUs;
        var events = _events.ToList();
        var m = TrialAnalyzer.Analyze(new TrialInput(0, 0, Humanoid.HeadRadiusDeg, Ctx.Sens, _peekUs, end, events));
        var record = new TrialRecord(Ctx.SessionId, Ctx.BlockId, _seq++, DateTimeOffset.UtcNow, Ctx.Dpi, Ctx.Sens, Ctx.PollingHz, _peekUs, end)
            { IsWarmup = Spec.IsWarmup, Valid = false, InvalidReason = reason, ExtraJson = "{\"module\":\"preaim\"}" };
        App.DbAsync(db => db.InsertTrial(record, m, events));
        _step = Step.Setup; // 恢復後重測同一題
    }

    // ------------------------------------------------------------ 繪製

    private static Vector3 Ground(double yaw, double dist, float y)
    {
        var d = Look.Direction(yaw, 0);
        return new Vector3(Arena.Eye.X + d.X * (float)dist, y, Arena.Eye.Z + d.Z * (float)dist);
    }

    private void DrawWall()
    {
        var far = _cornerYaw - Spec.PeekDir * WallWidthDeg;
        var a0 = Ground(_cornerYaw, WallDistance, 0);
        var b0 = Ground(far, WallDistance, 0);
        var a1 = Ground(_cornerYaw, WallDistance, (float)WallHeight);
        var b1 = Ground(far, WallDistance, (float)WallHeight);
        var c = new Color(70, 78, 92, 255);
        Raylib.DrawTriangle3D(a0, b0, b1, c);
        Raylib.DrawTriangle3D(a0, b1, b0, c);
        Raylib.DrawTriangle3D(a0, b1, a1, c);
        Raylib.DrawTriangle3D(a0, a1, b1, c);
        // 牆邊（牆角）畫亮一點，方便對準
        Raylib.DrawLine3D(a0, a1, new Color(200, 210, 225, 255));
    }

    public override void Draw(Camera3D cam)
    {
        var s = Gui.S;
        var cx = AppHost.W / 2f;
        Raylib.BeginMode3D(cam);
        Arena.DrawWorld();
        if (_step != Step.Feedback || _index < _queue.Count) DrawWall();
        if (_step == Step.Peek) Arena.DrawHumanoid(HeadYaw(App.Input.NowUs), _headPitch, Theme.Target);
        if (_step == Step.Feedback)
            Arena.DrawHumanoid(HeadYaw(_stepUs), _headPitch, _lastHit ? new Color(74, 222, 128, 160) : new Color(255, 70, 85, 120));
        Raylib.EndMode3D();
        Arena.DrawDirectionLabels(cam, App.Look);
        Arena.DrawCrosshair(AppHost.W, AppHost.H);
        if (_step is Step.Setup or Step.Hold) ArrowIfOffscreen(cam, _cornerYaw, _headPitch);

        if (_lastText != null && _step is Step.Feedback or Step.Setup)
            Gui.TextCentered(_lastText, cx, AppHost.H * 0.70f, Gui.Body, _lastHit ? Theme.Good : Theme.Warn);
        if (_step == Step.Setup)
            Gui.TextCentered(InZone ? L.T("停住，等敵人探出…") : L.T("把準心移到亮起的牆邊、頭的高度（地平線）"), cx, AppHost.H * 0.62f, Gui.Body, Theme.Muted);
        if (_step == Step.Hold) Gui.TextCentered(L.T("等敵人探出…"), cx, AppHost.H * 0.62f, Gui.Body, Theme.Muted);
        if (CanRedo && _step == Step.Feedback)
            Gui.TextCentered(L.T("誤點了？按 Backspace 作廢上一題並重測"), cx, AppHost.H * 0.75f, Gui.Small, Theme.Muted);
        if (Spec.IsWarmup && _step is Step.Peek or Step.Feedback)
            Gui.TextCentered(L.T("暖身"), cx, 80 * s, Gui.Body, Theme.Muted);
    }
}
