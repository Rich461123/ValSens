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
/// 多目標（雙殺 / 三連殺）。每一波：
///   靜止 250 ms → 隨機等待 300–700 ms（期間移動則重來）→ 2 或 3 個人形目標同時出現（彼此相距 2.5°–6°）
///   → 依任意順序爆頭擊殺，打在頭上的那個倒下；沒打中頭是空槍（記錄次數，不結束）→ 全部倒下或逾時 → 回饋。
/// 每一次擊殺存成一筆 trial：起點是出現（第一槍）或上一次擊殺（目標轉移），終點是這一槍，
/// 目標是被擊殺的那個頭，所以可以用同一套分析看第一段是否到位、過頭或不足。
/// </summary>
internal sealed class MultiDrill : Drill
{
    private enum Step { WaitStill, Foreperiod, Active, Feedback }

    private const long StillUs = 250_000, FeedbackUs = 700_000;
    private static long TimeoutUs(int count) => count == 2 ? 4_000_000 : 5_000_000;

    private readonly List<MultiSpec> _queue;
    private readonly Random _rng;
    private readonly List<RawMouseEvent> _events = new(16384);
    private readonly int _measuredTotal;
    private int _index, _seq, _measuredDone, _token, _misses, _order;

    private Step _step;
    private long _stepUs, _lastMotionUs, _foreEndUs, _spawnUs, _segmentUs;
    private double _baseYaw, _segYaw, _segPitch;
    private bool[] _alive = [];
    private bool _sawBackground, _lastOk;
    private string? _lastText;
    private readonly List<int> _waveSeqs = [];
    private List<int> _lastWaveSeqs = [];
    private MultiSpec Spec => _queue[Math.Clamp(_index, 0, _queue.Count - 1)];

    public List<MultiKill> Results { get; } = [];
    private int _waveNo;

    public MultiDrill(DrillContext ctx, IReadOnlyList<MultiSpec> plan) : base(ctx)
    {
        _queue = [.. plan];
        _rng = new Random(ctx.Seed ^ 0x3A7);
        _measuredTotal = plan.Count(p => !p.IsWarmup);
    }

    public override string Module => "multi";
    public override int MeasuredDone => _measuredDone;
    public override int MeasuredTotal => _measuredTotal;
    public override string Summary => L.F("完成 {0} 波。", _measuredDone);
    public override bool WantsClick => _step == Step.Active;
    public override int Token => _token;

    private (double Yaw, double Pitch) Head(int i) => (_baseYaw + Spec.Heads[i].Yaw, Spec.Heads[i].Pitch);

    /// <summary>自動測試：瞄準離準心最近、還活著的目標。</summary>
    public override (double Yaw, double Pitch)? AimPoint
    {
        get
        {
            if (_step != Step.Active) return null;
            var best = -1;
            var bestD = double.MaxValue;
            for (var i = 0; i < _alive.Length; i++)
            {
                if (!_alive[i]) continue;
                var d = Math.Abs(NormalizeDeg(Head(i).Yaw - App.Look.Yaw));
                if (d < bestD) (best, bestD) = (i, d);
            }
            return best < 0 ? null : Head(best);
        }
    }

    public override void Start(long now)
    {
        _lastMotionUs = now;
        Begin(now);
    }

    public override void Resume(long now) => Begin(now);

    private void Begin(long now)
    {
        RequireHome();
        _alive = [];
        Enter(Step.WaitStill, now);
    }

    private void Enter(Step s, long now)
    {
        _step = s;
        _stepUs = now;
    }

    public override void Update(long now)
    {
        if (Finished) return;
        if (Raylib.IsKeyPressed(KeyboardKey.Backspace)) RedoLast(now);
        foreach (var e in App.Events)
        {
            if (e.HasMotion) _lastMotionUs = e.TimeUs;
            if (_step == Step.Foreperiod && e.HasMotion) Enter(Step.WaitStill, e.TimeUs);
            if (_step == Step.Active && e.TimeUs > _segmentUs)
            {
                _events.Add(e);
                if (e.Background) _sawBackground = true;
            }
            App.Look.Apply(e);
            if (_step == Step.Active && (e.Buttons & MouseButtonChange.LeftDown) != 0 && e.TimeUs > _spawnUs)
                Shoot(e.TimeUs);
        }

        switch (_step)
        {
            case Step.WaitStill:
                if (HomeReady && now - _lastMotionUs >= StillUs)
                {
                    _foreEndUs = now + _rng.Next(300_000, 700_001);
                    Enter(Step.Foreperiod, now);
                }
                break;
            case Step.Foreperiod:
                if (now >= _foreEndUs) Spawn(now);
                break;
            case Step.Active:
                if (now - _spawnUs > TimeoutUs(Spec.Count)) TimeOut(_spawnUs + TimeoutUs(Spec.Count));
                break;
            case Step.Feedback:
                if (now - _stepUs >= FeedbackUs) Next(now);
                break;
        }
    }

    private void Spawn(long now)
    {
        ClearHome();
        _baseYaw = App.Look.Yaw;
        _alive = Enumerable.Repeat(true, Spec.Count).ToArray();
        _spawnUs = now;
        _misses = 0;
        _order = 0;
        _waveSeqs.Clear();
        _sawBackground = false;
        App.Look.ResetClampFlag();
        StartSegment(now);
        Enter(Step.Active, now);
    }

    private void StartSegment(long now)
    {
        _segmentUs = now;
        _segYaw = App.Look.Yaw;
        _segPitch = App.Look.Pitch;
        _events.Clear();
        _token++;
    }

    private void Shoot(long t)
    {
        var hitIndex = -1;
        for (var i = 0; i < _alive.Length; i++)
        {
            if (!_alive[i]) continue;
            var (y, p) = Head(i);
            if (Humanoid.OnHead(NormalizeDeg(App.Look.Yaw - y), App.Look.Pitch - p))
            {
                hitIndex = i;
                break;
            }
        }
        if (hitIndex < 0)
        {
            _misses++;
            return;
        }
        _alive[hitIndex] = false;
        Save(t, hitIndex, timedOut: false);
        _order++;
        _misses = 0;
        if (_alive.Any(a => a)) StartSegment(t);
        else EndWave(ok: true);
    }

    private void TimeOut(long end)
    {
        // 剩下的目標中，以離準心最近的那個作為這一段的目標存檔（逾時）
        var i = Enumerable.Range(0, _alive.Length).Where(k => _alive[k]).MinBy(k => Math.Abs(NormalizeDeg(Head(k).Yaw - App.Look.Yaw)));
        Save(end, i, timedOut: true);
        EndWave(ok: false);
    }

    private void Save(long endUs, int target, bool timedOut)
    {
        var spec = Spec;
        var events = _events.Where(e => e.TimeUs <= endUs).ToList();
        var (hy, hp) = Head(target);
        var input = new TrialInput(NormalizeDeg(hy - _segYaw), hp - _segPitch, Humanoid.HeadRadiusDeg, Ctx.Sens, _segmentUs, endUs, events);
        var m = TrialAnalyzer.Analyze(input);
        string? invalid = _sawBackground ? "background_input" : App.Look.PitchClamped ? "pitch_clamped" : null;
        var since = (endUs - _spawnUs) / 1000.0;
        var record = new TrialRecord(Ctx.SessionId, Ctx.BlockId, _seq++, DateTimeOffset.UtcNow, Ctx.Dpi, Ctx.Sens, Ctx.PollingHz, _segmentUs, endUs)
        {
            IsWarmup = spec.IsWarmup,
            TimedOut = timedOut,
            Valid = invalid == null,
            InvalidReason = invalid,
            ExtraJson = string.Create(CultureInfo.InvariantCulture,
                $"{{\"module\":\"multi\",\"plan_index\":{spec.Index},\"wave\":{_waveNo},\"count\":{spec.Count},\"order\":{_order},\"target\":{target}," +
                $"\"misses\":{_misses},\"since_spawn_ms\":{since:0.#},\"seed\":{Ctx.Seed}}}"),
        };
        App.DbAsync(db => db.InsertTrial(record, m, events));
        _waveSeqs.Add(record.Seq);
        if (!spec.IsWarmup) Results.Add(new MultiKill(_waveNo, spec.Count, _order, m, _misses, since, timedOut));
    }

    private void EndWave(bool ok)
    {
        var spec = Spec;
        var since = (Results.Count > 0 && !spec.IsWarmup ? Results[^1].SinceSpawnMs : 0);
        if (_sawBackground || App.Look.PitchClamped)
        {
            // 無效：這一波的紀錄全部作廢，重測同一波
            DropWave("background_input");
            _lastText = L.T("這次輸入無效，重測同一波");
            _lastOk = false;
            _index--;
        }
        else
        {
            if (!spec.IsWarmup)
            {
                _measuredDone++;
                _lastWaveSeqs = [.. _waveSeqs];
            }
            var killed = _alive.Count(a => !a);
            _lastOk = ok;
            _lastText = (spec.IsWarmup ? L.T("暖身 · ") : "") +
                        (ok ? L.F("{0} 殺  ·  {1:0} ms", killed, since) : L.F("逾時：{0} / {1} 殺", killed, spec.Count));
        }
        _waveNo++;
        _token++;
        Enter(Step.Feedback, App.Input.NowUs);
    }

    private void DropWave(string reason)
    {
        var block = Ctx.BlockId;
        foreach (var seq in _waveSeqs.ToList()) App.DbAsync(db => db.InvalidateTrial(block, seq, reason));
        Results.RemoveAll(r => r.Wave == _waveNo);
        _waveSeqs.Clear();
    }

    public bool CanRedo => _lastWaveSeqs.Count > 0 && _step is Step.Feedback or Step.WaitStill or Step.Foreperiod && _measuredDone > 0;

    private void RedoLast(long now)
    {
        if (!CanRedo) return;
        var block = Ctx.BlockId;
        foreach (var seq in _lastWaveSeqs) App.DbAsync(db => db.InvalidateTrial(block, seq, "user_redo"));
        var wave = Results.Count > 0 ? Results[^1].Wave : -1;
        Results.RemoveAll(r => r.Wave == wave);
        _measuredDone--;
        _lastWaveSeqs = [];
        if (_step != Step.Feedback) _index--; // 已經前進到下一波
        _lastText = L.T("已作廢上一波，馬上重測");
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
        if (_step != Step.Active) return;
        DropWave(reason);
        Enter(Step.WaitStill, App.Input.NowUs); // 恢復後重測同一波
    }

    // ------------------------------------------------------------ 繪製

    public override void Draw(Camera3D cam)
    {
        var s = Gui.S;
        var cx = AppHost.W / 2f;
        Raylib.BeginMode3D(cam);
        Arena.DrawWorld();
        if (_step == Step.Active)
            for (var i = 0; i < _alive.Length; i++)
                if (_alive[i])
                {
                    var (y, p) = Head(i);
                    Arena.DrawHumanoid(y, p, Theme.Target);
                }
        Raylib.EndMode3D();
        Arena.DrawDirectionLabels(cam, App.Look);
        Arena.DrawCrosshair(AppHost.W, AppHost.H);
        if (_step == Step.Active && AimPoint is { } a) ArrowIfOffscreen(cam, a.Yaw, a.Pitch);

        if (_lastText != null && _step is Step.Feedback or Step.WaitStill)
            Gui.TextCentered(_lastText, cx, AppHost.H * 0.70f, Gui.Body, _lastOk ? Theme.Good : Theme.Warn);
        DrawHomeGuide(cam);
        if (_step is Step.WaitStill or Step.Foreperiod && !ReturningHome)
            Gui.TextCentered(L.T("保持滑鼠靜止，目標會成群出現"), cx, AppHost.H * 0.62f, Gui.Body, Theme.Muted);
        if (_step == Step.Active)
            Gui.TextCentered(L.F("剩 {0}  ·  空槍 {1}", _alive.Count(x => x), _misses), cx, AppHost.H * 0.70f, Gui.Body, Theme.Muted);
        if (CanRedo && _step == Step.Feedback)
            Gui.TextCentered(L.T("誤點了？按 Backspace 作廢上一波並重測"), cx, AppHost.H * 0.75f, Gui.Small, Theme.Muted);
        if (Spec.IsWarmup && _step is Step.Active or Step.Feedback)
            Gui.TextCentered(L.T("暖身"), cx, 80 * s, Gui.Body, Theme.Muted);
    }
}
