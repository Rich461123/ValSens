using ValSens.App.Drills;
using System.Text.Json;
using Raylib_cs;
using ValSens.App.Platform;
using ValSens.App.Screens;
using ValSens.Core.Analysis;
using ValSens.Core.Domain;
using ValSens.Core.Math;
using ValSens.Core.Testing;

namespace ValSens.App.Diagnostics;

/// <summary>
/// --smoke：自動走完 設定 → 校準 → 五個測試模組（以 SendInput 注入移動與點擊）→ 結果，各畫面截圖並驗證資料庫內容。
/// 只用來驗證程式流程與資料寫入；注入的資料不是真人資料，請使用獨立的資料夾。
/// </summary>
internal interface ISmokeDriver
{
    void AfterUpdate();
    bool Finished { get; }
    string Report { get; }
}

internal sealed class Smoke : ISmokeDriver
{
    private readonly AppHost app;
    private readonly string? only;
    /// <summary>「--smoke flick@0.5」：以指定靈敏度測試（驗證測試模組的指定靈敏度選項）。</summary>
    private readonly double? _sens;

    public Smoke(AppHost app, string? only = null)
    {
        this.app = app;
        if (only?.Split('@') is [var m, var v] && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sens))
        {
            only = m;
            _sens = sens;
        }
        this.only = only;
    }

    private static readonly (string Module, int Expected, Func<AppHost, TestScreenBase> Create)[] Modules =
    [
        ("flick", 27, a => new TargetTestScreen(a, TargetModule.Flick)),
        ("micro", 24, a => new TargetTestScreen(a, TargetModule.Micro)),
        ("tracking", 4, a => new TrackingScreen(a)),
        ("limits", HoldPlan.Measured + 10, a => new LimitsScreen(a)),
        ("scoped", ScopedPlan.Sets * ScopedPlan.MeasuredPerSet, a => new ScopedScreen(a, SmokeScopedCalibration(a))),
        ("preaim", 16, a => new PreAimScreen(a)),
        ("twostep", 20, a => new TargetTestScreen(a, TargetModule.TwoStep)),
        ("speed", 24, a => new TargetTestScreen(a, TargetModule.Speed)),
        ("multi", 30, a => new MultiScreen(a)),
    ];

    /// <summary>自動測試用的開鏡量測值：腰射 = 理論值，開鏡 = 2.5 倍距離（K = 0.4 ÷ 倍率）。</summary>
    internal static ScopedCalibration SmokeScopedCalibration(AppHost a)
    {
        var b = a.Baseline!;
        var hip = SensitivityModel.CmPer360(b.Dpi, b.Sens);
        return new ScopedCalibration(hip, hip * 2.5, b.ScopedMultiplier);
    }

    private int _frame, _stage, _moduleIndex, _shots, _activeShots, _clickedToken = -1;
    private long _settleUntilUs;
    private readonly List<string> _report = [];
    private bool _allPass = true;

    public bool Finished { get; private set; }
    public string Report => string.Join(Environment.NewLine, _report.Append(_allPass ? "RESULT PASS" : "RESULT FAIL"));

    public void AfterUpdate()
    {
        _frame++;
        var now = app.Input.NowUs;
        switch (_stage)
        {
            case 0 when _frame == 30:
                Shot("home");
                if (app.Baseline == null)
                {
                    app.Db(db => db.InsertBaseline(db.InsertProfile(new UserProfile { Name = "smoke" }), new BaselineSettings(800, 0.35, 1, 1000)));
                    app.Reload();
                }
                app.Go(new SetupScreen(app));
                _stage = 1;
                break;
            case 1 when _frame == 60:
                Shot("setup");
                app.Go(new CalibrationScreen(app));
                _stage = 2;
                break;
            case 2 when _frame == 90:
                Shot("calibration");
                app.Go(new ModulesScreen(app));
                _stage = 3;
                break;
            case 3 when _frame == 120:
                Shot("modules");
                if (only != null) _moduleIndex = Array.FindIndex(Modules, m => m.Module == only);
                app.TestSensOverride = _sens;
                app.Go(Modules[_moduleIndex].Create(app));
                _stage = 4;
                _frame = 0;
                break;
            case 4 when app.Screen is TestScreenBase t:
                if (t.IsIntro && _frame == 20)
                {
                    Shot($"{t.Module}_intro");
                    t.StartForTest();
                }
                else if (t.IsPaused && app.Focused) t.ResumeForTest();
                else if (t.IsPaused) Win32.SetForegroundWindow(app.Hwnd);
                else if (t.IsDone)
                {
                    Shot($"{t.Module}_done");
                    Verify(t.Module, t.CurrentSessionId, Modules[_moduleIndex].Expected);
                    app.Go(new ResultsScreen(app, t.CurrentSessionId, t.Module));
                    _stage = 5;
                    _frame = 0;
                }
                else Drive(t, now);
                break;
            case 5 when _frame == 30:
                Shot($"{Modules[_moduleIndex].Module}_results");
                _moduleIndex++;
                _activeShots = 0;
                if (_moduleIndex >= Modules.Length || only != null) Finished = true;
                else
                {
                    app.Go(Modules[_moduleIndex].Create(app));
                    _stage = 4;
                    _frame = 0;
                }
                break;
        }
    }

    private void Drive(TestScreenBase t, long now)
    {
        if (t.AimPoint is not { } aim) return;
        if (t.WantsClick && _clickedToken == t.Token) return;
        var k = SensitivityModel.DegPerCount(app.Look.Sens, Axis.Yaw);
        var dx = (int)Math.Round((aim.Yaw - app.Look.Yaw) / k);
        var dy = (int)Math.Round(-(aim.Pitch - app.Look.Pitch) / k);
        if (Math.Abs(dx) > 1 || Math.Abs(dy) > 1)
        {
            // 存 PNG 會卡住該幀約 100 ms，追蹤時會讓自動駕駛落後，所以每個模組最多 2 張
            if (_frame % 300 == 0 && _activeShots < 2)
            {
                _activeShots++;
                Shot($"{t.Module}_active");
            }
            if (!Win32.InjectMouse(Math.Clamp(dx, -40, 40), Math.Clamp(dy, -40, 40))) { Blocked(); return; }
            _settleUntilUs = now + 60_000;
            return;
        }
        if (!t.WantsClick || now < _settleUntilUs) return;
        if (!Win32.InjectMouse(0, 0, Win32.MouseLeftDown) || !Win32.InjectMouse(0, 0, Win32.MouseLeftUp)) { Blocked(); return; }
        _clickedToken = t.Token;
    }

    /// <summary>系統拒絕模擬輸入（VALORANT / Vanguard 執行中就會這樣）：直接結束並說明，不要空等逾時。</summary>
    private void Blocked()
    {
        _report.Add("SendInput blocked: Windows rejected simulated mouse input. Close VALORANT (Vanguard blocks injected input while the game runs) and run the smoke test again.");
        _allPass = false;
        Finished = true;
    }

    private void Verify(string module, long sessionId, int expected)
    {
        var trials = app.Db(db => db.GetSessionTrials(sessionId));
        var measured = trials.Where(t => t.Valid && !t.IsWarmup && !t.TimedOut).ToList();
        var events = trials.Sum(t => t.Input.Events.Count);
        bool pass;
        var scopedOk = true;
        string detail;
        if (module == "tracking")
        {
            var ok = measured.Select(t =>
            {
                using var j = JsonDocument.Parse(t.ExtraJson!);
                var samples = app.Db(db => db.GetTargetSamples(t.TrialId));
                var path = TrackingPath.FromSamples(samples.Select(x => ((x.TimeUs - t.Input.StartUs) / 1000.0, x.Yaw, x.Pitch)).ToList(),
                    j.RootElement.GetProperty("lead_in_ms").GetDouble());
                return TrackingAnalyzer.Analyze(t.Input.Events, t.Sens, t.Input.StartUs, t.Input.EndUs, path, TrackingScreen.RadiusDeg);
            }).ToList();
            detail = string.Join(", ", ok.Select(m => $"on {m.OnTargetFraction:P0} lag {m.LagMs:0}ms gain {m.VelocityGain:0.00}"));
            pass = measured.Count == expected && ok.All(m => m.OnTargetFraction > 0.9);
        }
        else
        {
            var hits = measured.Select(t => TrialAnalyzer.Analyze(t.Input)).Count(m => m.Hit);
            detail = $"hits {hits}/{measured.Count}";
            if (module == "limits" && Reanalysis.Limits(app, sessionId) is { } lim)
                detail += $", jitter {lim.JitterCounts:0.0} counts, lift rate {lim.LiftRate:P0}, max {lim.MaxSens?.ToString("0.###") ?? "-"}, min {lim.MinSens?.ToString("0.###") ?? "-"}";
            if (module == "scoped")
            {
                var sr = Reanalysis.Scoped(app, sessionId);
                detail += sr == null ? ", scoped result null" : $", K {sr.K:0.###}, candidates {string.Join("/", sr.Candidates.Select(c => c.N))}, best {sr.Candidates[sr.BestIndex].Multiplier:0.###}, recommended {sr.MultiplierAt(sr.Dpi, sr.Sens0):0.###}, changed {sr.Changed}";
                scopedOk = sr != null && sr.Candidates.All(c => c.N == ScopedPlan.MeasuredPerSet * 2);
            }
            pass = measured.Count == expected && hits == measured.Count && scopedOk;
        }
        pass &= events > 0;
        // 指定靈敏度：一般模組的 trial.sens 應等於指定值（開鏡測試記錄的是等效靈敏度，另外檢查 notes）
        var expectSens = app.TestSensOverride ?? app.Baseline!.Sens;
        var trialSens = module == "scoped"
            ? Reanalysis.Num(app.Db(db => db.GetSessionHeader(sessionId))?.Notes, "baseline_sens")
            : trials.FirstOrDefault()?.Sens ?? double.NaN;
        pass &= Math.Abs(trialSens - expectSens) < 1e-6;
        detail += $", sens {trialSens:0.###} (expected {expectSens:0.###})";
        _allPass &= pass;
        _report.Add($"{module}: session {sessionId}, trials {trials.Count}, valid measured {measured.Count}/{expected}, raw events {events}, " +
                    $"invalid [{string.Join(",", trials.Where(t => !t.Valid).Select(t => t.InvalidReason))}], {detail} => {(pass ? "PASS" : "FAIL")}");
    }

    private void Shot(string name)
    {
        _shots++;
        // raylib 只接受檔名，存到工作目錄
        Raylib.TakeScreenshot($"{_shots:00}_{name}.png");
    }
}
