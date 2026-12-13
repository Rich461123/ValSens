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
/// 追蹤測驗：目標先在準心上靜止 0.6 秒，接著做類似 ADAD 的左右移動（變速、急停、換向），
/// 玩家持續把準心保持在目標上。每段的目標軌跡（1 ms 取樣）與原始輸入一起保存，可完整重新分析。
/// </summary>
internal sealed class TrackingDrill : Drill
{
    private enum Step { WaitStill, Active, Rest }

    public const double RadiusDeg = 0.9;
    private const long StillUs = 250_000;
    private const long RestUs = 900_000;
    private const int MaxRetries = 5;

    private readonly IReadOnlyList<int> _seeds;
    private readonly int _warmup;
    private readonly TrackingOptions _options;
    private readonly List<RawMouseEvent> _events = new(131072);
    private int _index, _seq, _measuredDone, _retries, _token;
    private Step _step;
    private long _stepUs, _lastMotionUs, _startUs;
    private double _startYaw, _startPitch;
    private TrackingPath? _path;
    private bool _sawBackground;
    private string? _lastText;

    public List<TrackingMetrics> Results { get; } = [];

    /// <param name="seeds">每段的軌跡種子（前 warmup 段為暖身）。</param>
    public TrackingDrill(DrillContext ctx, IReadOnlyList<int> seeds, int warmup, TrackingOptions options, string levelName = "",
        IReadOnlyList<bool>? mirror = null) : base(ctx)
    {
        _mirror = mirror ?? [];
        _seeds = seeds;
        _warmup = warmup;
        _options = options;
        _level = levelName;
    }

    private readonly string _level;
    private readonly IReadOnlyList<bool> _mirror;
    private bool Mirror => _index < _mirror.Count && _mirror[_index];

    // 重做上一段（Backspace）
    private int _lastSeq = -1;
    private TrackingMetrics? _lastMetrics;
    private bool _lastWasMeasured;
    public bool CanRedo => _lastMetrics != null && _step is Step.Rest or Step.WaitStill;

    public void RedoLast()
    {
        if (!CanRedo) return;
        var seq = _lastSeq;
        var block = Ctx.BlockId;
        App.DbAsync(db => db.InvalidateTrial(block, seq, "user_redo"));
        if (_lastWasMeasured)
        {
            Results.Remove(_lastMetrics!);
            _measuredDone--;
        }
        _index--;
        _lastMetrics = null;
        _lastText = L.T("已作廢上一段，馬上重測");
        Log.Info($"tracking 使用者作廢 seq {seq}");
    }

    public double SegmentSeconds => _options.DurationMs / 1000;
    public override string Module => "tracking";
    public override int MeasuredDone => _measuredDone;
    public override int MeasuredTotal => _seeds.Count - _warmup;
    public override string Summary => L.F("完成 {0} 段追蹤。", _measuredDone);

    public override (double Yaw, double Pitch)? AimPoint => _step == Step.Active ? TargetNow(App.Input.NowUs) : null;
    public override bool WantsClick => false;
    public override int Token => _token;

    private bool IsWarmup => _index < _warmup;
    private int PathSeed => _seeds[_index];

    private (double Yaw, double Pitch) TargetNow(long now)
    {
        var (y, p) = _path!.At((now - _startUs) / 1000.0);
        return (_startYaw + y, _startPitch + p);
    }

    public override void Start(long now)
    {
        _lastMotionUs = now;
        RequireHome();
        Enter(Step.WaitStill, now);
    }

    public override void Resume(long now) => Enter(Step.WaitStill, now);

    private void Enter(Step s, long now)
    {
        Log.Debug($"tracking {_step} -> {s} @ {now / 1000} ms, index {_index}");
        _step = s;
        _stepUs = now;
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
                _events.Add(e);
                if (e.Background) _sawBackground = true;
            }
            App.Look.Apply(e);
        }
        switch (_step)
        {
            case Step.WaitStill:
                if (HomeReady && Math.Abs(App.Look.Pitch) < 30 && now - _lastMotionUs >= StillUs && now - _stepUs >= StillUs) Spawn(now);
                break;
            case Step.Active:
                if (now - _startUs >= _path!.DurationMs * 1000) Complete();
                break;
            case Step.Rest:
                if (now - _stepUs < RestUs) break;
                if (_index >= _seeds.Count)
                {
                    Finished = true;
                    break;
                }
                RequireHome();
                Enter(Step.WaitStill, now);
                break;
        }
    }

    private void Spawn(long now)
    {
        _path = TrackingPath.Generate(PathSeed, _options);
        if (Mirror) _path = _path.Mirrored();
        ClearHome();
        _startYaw = App.Look.Yaw;
        _startPitch = App.Look.Pitch;
        _events.Clear();
        _sawBackground = false;
        App.Look.ResetClampFlag();
        _startUs = now;
        _token++;
        Enter(Step.Active, now);
    }

    private void Complete()
    {
        var endUs = _startUs + (long)(_path!.DurationMs * 1000);
        var events = _events.Where(e => e.TimeUs <= endUs).ToList();
        string? invalid = _sawBackground ? "background_input" : App.Look.PitchClamped ? "pitch_clamped" : null;
        _lastSeq = Save(endUs, events, invalid);
        var tm = TrackingAnalyzer.Analyze(events, Ctx.Sens, _startUs, endUs, _path, RadiusDeg);
        _lastMetrics = invalid == null ? tm : null;
        _lastWasMeasured = !IsWarmup;
        if (invalid != null)
        {
            _lastText = L.T("這段輸入無效，會重測");
            if (_retries++ >= MaxRetries) _index++; // 避免無限重測
        }
        else
        {
            _lastText = L.F("{0}貼住目標 {1:0}% · 平均誤差 {2:0.00}° · 延遲約 {3:0} ms", (IsWarmup ? L.T("暖身 · ") : ""), tm.OnTargetFraction * 100, tm.MeanError, tm.LagMs);
            if (!IsWarmup)
            {
                _measuredDone++;
                Results.Add(tm);
            }
            _index++;
        }
        // 最後一段也先進入休息（1 秒內可按 Backspace 重做），之後才結束
        Enter(Step.Rest, App.Input.NowUs);
    }

    private int Save(long endUs, List<RawMouseEvent> events, string? invalid)
    {
        var path = _path!;
        var (ey, ep) = path.At(path.DurationMs);
        var m = TrialAnalyzer.Analyze(new TrialInput(ey, ep, RadiusDeg, Ctx.Sens, _startUs, endUs, events)); // 追蹤以 TrackingAnalyzer 為準；此欄位僅滿足 trial 表格式
        var start = _startUs;
        var samples = path.Samples().Select(x => (start + (long)Math.Round(x.Ms * 1000), x.Yaw, x.Pitch)).ToList();
        var record = new TrialRecord(Ctx.SessionId, Ctx.BlockId, _seq++, DateTimeOffset.UtcNow, Ctx.Dpi, Ctx.Sens, Ctx.PollingHz, _startUs, endUs)
        {
            IsWarmup = IsWarmup,
            Valid = invalid == null,
            InvalidReason = invalid,
            ExtraJson = string.Create(CultureInfo.InvariantCulture,
                $"{{\"module\":\"tracking\",\"path_seed\":{PathSeed},\"lead_in_ms\":{path.LeadInMs},\"duration_ms\":{path.DurationMs},\"max_speed\":{_options.MaxSpeed},\"level\":\"{_level}\",\"mirror\":{(Mirror ? "true" : "false")},\"radius_deg\":{RadiusDeg},\"start_yaw\":{_startYaw:0.####},\"start_pitch\":{_startPitch:0.####}}}"),
        };
        App.DbAsync(db => db.InsertTrial(record, m, events, samples));
        return record.Seq;
    }

    public override void Interrupt(string reason)
    {
        if (_step != Step.Active) return;
        Save(App.Input.NowUs, _events.ToList(), reason);
        _step = Step.WaitStill;
    }

    public override void Draw(Camera3D cam)
    {
        var cx = AppHost.W / 2f;
        var now = App.Input.NowUs;
        Raylib.BeginMode3D(cam);
        Arena.DrawWorld();
        if (_step == Step.Active)
        {
            var (ty, tp) = TargetNow(now);
            var dy = App.Look.Yaw - ty;
            var dp = App.Look.Pitch - tp;
            var on = Math.Sqrt(dy * dy + dp * dp) <= RadiusDeg;
            Arena.DrawTarget(ty, tp, RadiusDeg, on ? Theme.Good : Theme.Target);
        }
        Raylib.EndMode3D();
        Arena.DrawDirectionLabels(cam, App.Look);
        Arena.DrawCrosshair(AppHost.W, AppHost.H);
        if (_step == Step.Active)
        {
            var (ty, tp) = TargetNow(now);
            ArrowIfOffscreen(cam, ty, tp);
            if (IsWarmup) Gui.TextCentered(L.T("暖身"), cx, 80 * Gui.S, Gui.Body, Theme.Muted);
            var left = _path!.DurationMs / 1000 - (now - _startUs) / 1e6;
            Gui.TextCentered($"{Math.Max(0, left):0.0} s", cx, AppHost.H * 0.80f, Gui.Body, Theme.Muted);
        }
        else
        {
            if (_lastText != null) Gui.TextCentered(_lastText, cx, AppHost.H * 0.70f, Gui.Body, Theme.Text);
            DrawHomeGuide(cam);
            if (!ReturningHome) Gui.TextCentered(_step == Step.WaitStill ? L.T("保持滑鼠靜止，目標會出現在準心上…") : L.T("休息一下…"), cx, AppHost.H * 0.62f, Gui.Body, Theme.Muted);
            if (CanRedo) Gui.TextCentered(L.T("這段有失誤？按 Backspace 作廢並重測"), cx, AppHost.H * 0.75f, Gui.Small, Theme.Muted);
        }
    }
}
