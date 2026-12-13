using System.Globalization;
using Raylib_cs;
using ValSens.App.Ui;
using ValSens.App.World;
using ValSens.Core.Analysis;
using ValSens.Core.Input;
using ValSens.Core.Testing;
using ValSens.Data;

namespace ValSens.App.Drills;

/// <summary>
/// 持槍穩定度（上下限檢查的前半）。每題：
///   靜止 250 ms → 一個小點出現在準心上，保持不動 2.5–3.5 秒（隨機）→ 點變綠 → 點擊 → 再記錄 150 ms（點擊後的晃動）→ 回饋。
/// 分析以 counts 為單位（物理量，與靈敏度無關），見 <see cref="HoldAnalyzer"/>。
/// </summary>
internal sealed class HoldDrill(DrillContext ctx, IReadOnlyList<(double HoldMs, bool IsWarmup)> plan) : Drill(ctx)
{
    private enum Step { WaitStill, Hold, Green, Post, Feedback }

    private const long StillUs = 250_000, FeedbackUs = 700_000, ClickTimeoutUs = 3_000_000;
    private const long PostUs = (long)(HoldAnalyzer.PostClickMs * 1000);
    /// <summary>畫出的點的大小（度）：只是讓眼睛有個參考，不判定命中。</summary>
    public const double DotRadiusDeg = 0.12;

    private readonly List<RawMouseEvent> _events = new(8192);
    private int _index, _seq, _measuredDone, _token, _retries;
    private Step _step;
    private long _stepUs, _lastMotionUs, _startUs, _greenUs, _clickUs;
    private double _yaw, _pitch;
    private bool _sawBackground;
    private string? _lastText;

    public List<HoldMetrics> Results { get; } = [];
    public override string Module => "hold";
    public override int MeasuredDone => _measuredDone;
    public override int MeasuredTotal => plan.Count(p => !p.IsWarmup);
    public override string Summary => L.F("完成 {0} 題。", _measuredDone);
    public override (double Yaw, double Pitch)? AimPoint => _step is Step.Hold or Step.Green ? (_yaw, _pitch) : null;
    public override bool WantsClick => _step == Step.Green;
    public override int Token => _token;
    private bool Warmup => plan[_index].IsWarmup;

    public override void Start(long now)
    {
        _lastMotionUs = now;
        Enter(Step.WaitStill, now);
    }

    public override void Resume(long now) => Enter(Step.WaitStill, now);

    private void Enter(Step s, long now)
    {
        _step = s;
        _stepUs = now;
    }

    public override void Update(long now)
    {
        if (Finished) return;
        foreach (var e in App.Events)
        {
            if (e.HasMotion) _lastMotionUs = e.TimeUs;
            if (_step is Step.Hold or Step.Green or Step.Post && e.TimeUs > _startUs)
            {
                _events.Add(e);
                if (e.Background) _sawBackground = true;
            }
            App.Look.Apply(e);
            if (_step == Step.Green && (e.Buttons & MouseButtonChange.LeftDown) != 0 && e.TimeUs > _greenUs)
            {
                _clickUs = e.TimeUs;
                Enter(Step.Post, now);
            }
        }
        switch (_step)
        {
            case Step.WaitStill:
                if (now - _lastMotionUs >= StillUs && now - _stepUs >= StillUs)
                {
                    _yaw = App.Look.Yaw;
                    _pitch = App.Look.Pitch;
                    _events.Clear();
                    _sawBackground = false;
                    _startUs = now;
                    Enter(Step.Hold, now);
                }
                break;
            case Step.Hold:
                if (now - _startUs >= (long)(plan[_index].HoldMs * 1000))
                {
                    _greenUs = now;
                    _token++;
                    Enter(Step.Green, now);
                }
                break;
            case Step.Green:
                if (now - _greenUs > ClickTimeoutUs)
                {
                    Save(now, now, "click_timeout");
                    _lastText = L.T("太久沒有點擊，重來這一題");
                    Retry(now);
                }
                break;
            case Step.Post:
                if (now - _clickUs >= PostUs) Complete(now);
                break;
            case Step.Feedback:
                if (now - _stepUs >= FeedbackUs) Next(now);
                break;
        }
    }

    private HoldMetrics Save(long clickUs, long endUs, string? invalid)
    {
        var events = _events.Where(e => e.TimeUs <= endUs).ToList();
        var metrics = HoldAnalyzer.Analyze(events, _startUs, _greenUs, clickUs, endUs);
        var upToClick = events.Where(e => e.TimeUs <= clickUs).ToList();
        var m = TrialAnalyzer.Analyze(new TrialInput(0, 0, DotRadiusDeg, Ctx.Sens, _startUs, clickUs, upToClick));
        var record = new TrialRecord(Ctx.SessionId, Ctx.BlockId, _seq++, DateTimeOffset.UtcNow, Ctx.Dpi, Ctx.Sens, Ctx.PollingHz, _startUs, endUs)
        {
            IsWarmup = Warmup,
            Valid = invalid == null,
            InvalidReason = invalid,
            ExtraJson = string.Create(CultureInfo.InvariantCulture,
                $"{{\"module\":\"hold\",\"plan_index\":{_index},\"green_us\":{_greenUs},\"click_us\":{clickUs},\"hold_ms\":{plan[_index].HoldMs:0},\"seed\":{Ctx.Seed}}}"),
        };
        App.DbAsync(db => db.InsertTrial(record, m, events));
        return metrics;
    }

    private void Complete(long now)
    {
        var invalid = _sawBackground ? "background_input" : null;
        var metrics = Save(_clickUs, _clickUs + PostUs, invalid);
        if (invalid != null)
        {
            _lastText = L.T("這次輸入無效，重來這一題");
            Retry(now);
            return;
        }
        if (!Warmup)
        {
            Results.Add(metrics);
            _measuredDone++;
        }
        _lastText = (Warmup ? L.T("暖身 · ") : "") +
                    L.F("抖動 {0:0.0} counts · 點擊帶動 {1:0.0} counts", metrics.TremorP95Counts, metrics.ClickPreCounts);
        Enter(Step.Feedback, now);
    }

    private void Retry(long now)
    {
        // 同一題重來（不前進）；重來次數有上限，避免卡住
        if (++_retries > 6) { Next(now); return; }
        Enter(Step.WaitStill, now);
    }

    private void Next(long now)
    {
        _index++;
        if (_index >= plan.Count)
        {
            Finished = true;
            return;
        }
        Enter(Step.WaitStill, now);
    }

    public override void Interrupt(string reason)
    {
        if (_step is not (Step.Hold or Step.Green or Step.Post)) return;
        var now = App.Input.NowUs;
        Save(_step == Step.Post ? _clickUs : now, now, reason);
        _step = Step.WaitStill;
    }

    public override void Draw(Camera3D cam)
    {
        var cx = AppHost.W / 2f;
        Raylib.BeginMode3D(cam);
        Arena.DrawWorld();
        Raylib.EndMode3D();
        Arena.DrawDirectionLabels(cam, App.Look);
        Arena.DrawCrosshair(AppHost.W, AppHost.H, hollowCenter: true);
        if (_step is Step.Hold or Step.Green or Step.Post && Arena.ToScreen(cam, App.Look, _yaw, _pitch) is { } p)
        {
            var r = Math.Max(3f * Gui.S, (float)Arena.AngleToPixels(DotRadiusDeg, AppHost.H));
            Raylib.DrawCircleV(p, r, _step == Step.Hold ? Theme.Target : Theme.Good);
        }
        var text = _step switch
        {
            Step.WaitStill => L.T("保持滑鼠靜止…"),
            Step.Hold => L.T("準心對準點，像在守點一樣自然握著滑鼠，不要動"),
            Step.Green or Step.Post => L.T("變綠了：點擊！"),
            _ => _lastText,
        };
        if (text != null) Gui.TextCentered(text, cx, AppHost.H * 0.66f, Gui.Body, _step is Step.Green or Step.Post ? Theme.Good : Theme.Muted);
        if (Warmup && _step != Step.Feedback) Gui.TextCentered(L.T("暖身"), cx, 80 * Gui.S, Gui.Body, Theme.Muted);
    }
}
