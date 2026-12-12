using Raylib_cs;
using ValSens.App.Drills;
using ValSens.App.Platform;
using ValSens.App.Screens;
using ValSens.Core.Domain;
using ValSens.Core.Math;
using ValSens.Core.Optimization;

namespace ValSens.App.Diagnostics;

/// <summary>
/// --smoke optimize：以縮短版 battery 自動走完整個最佳化（基準 → 粗搜 → 縮小 → 精搜 → 驗證 → 建議），
/// 第 3 組進行到一半時模擬 Esc 離開、再從資料庫接續，驗證中斷與接續。
/// 注入的移動是完美瞄準，不代表真人資料；請使用獨立的資料夾。
/// </summary>
internal sealed class OptimizeSmoke(AppHost app) : ISmokeDriver
{
    private int _frame, _shots, _waitFrames, _clickedToken = -1, _recFrames;
    private long _settleUntilUs;
    private bool _interrupted, _verified;
    private int _doneBeforeLeave = -1;
    private readonly HashSet<string> _shotStates = [];
    private readonly List<string> _report = [];
    private bool _allPass = true;
    private long _sessionId;

    public bool Finished { get; private set; }
    public string Report => string.Join(Environment.NewLine, _report.Append(_allPass ? "RESULT PASS" : "RESULT FAIL"));

    public void AfterUpdate()
    {
        _frame++;
        var now = app.Input.NowUs;
        if (_frame == 30)
        {
            if (app.Baseline == null)
            {
                app.Db(db => db.InsertBaseline(db.InsertProfile(new UserProfile { Name = "smoke" }), new BaselineSettings(800, 0.35, 1, 1000)));
                app.Reload();
            }
            var run = OptimizationRun.Create(app, quick: true);
            _sessionId = run.SessionId;
            app.Go(new OptimizationScreen(app, run, resumed: false));
            return;
        }
        if (_frame < 30) return;

        switch (app.Screen)
        {
            case OptimizationScreen o:
                Step(o, now);
                break;
            case RecommendationScreen when !_verified:
                if (++_recFrames == 30)
                {
                    Shot("recommendation");
                    Verify();
                    _verified = true;
                    Finished = true;
                }
                break;
            case HomeScreen when _interrupted && _doneBeforeLeave >= 0:
                // Esc 回到首頁 → 從資料庫接續
                var loaded = OptimizationRun.Load(app, _sessionId);
                Check($"接續後 battery 數 = 中斷前完成數（{_doneBeforeLeave}）", loaded.BatteriesDone == _doneBeforeLeave, $"{loaded.BatteriesDone}");
                Shot("home_unfinished");
                app.Go(new OptimizationScreen(app, loaded, resumed: true));
                _doneBeforeLeave = -2;
                break;
        }
    }

    private void Step(OptimizationScreen o, long now)
    {
        if (o.IsPaused)
        {
            if (app.Focused) o.SmokeContinue();
            else Win32.SetForegroundWindow(app.Hwnd);
            return;
        }
        if (o.IsRunning)
        {
            if (!_interrupted && o.Run.BatteriesDone == 2 && o.DrillModule == "micro")
            {
                _interrupted = true;
                _doneBeforeLeave = o.Run.BatteriesDone;
                Shot("before_leave");
                o.SmokeLeave();
                return;
            }
            Drive(o, now);
            return;
        }
        // 等待「按空白鍵」的畫面：每種畫面截一張圖後繼續
        if (++_waitFrames < 12) return;
        _waitFrames = 0;
        var key = o.StateName + (o.StateName == "Round" ? o.Run.Stage.ToString() : "");
        if (_shotStates.Add(key) && _shots < 30) Shot($"opt_{key}");
        o.SmokeContinue();
    }

    private void Drive(OptimizationScreen o, long now)
    {
        if (o.AimPoint is not { } aim) return;
        if (o.WantsClick && _clickedToken == o.Token) return;
        var k = SensitivityModel.DegPerCount(app.Look.Sens, Axis.Yaw);
        var dx = (int)Math.Round((aim.Yaw - app.Look.Yaw) / k);
        var dy = (int)Math.Round(-(aim.Pitch - app.Look.Pitch) / k);
        if (Math.Abs(dx) > 1 || Math.Abs(dy) > 1)
        {
            Win32.InjectMouse(Math.Clamp(dx, -40, 40), Math.Clamp(dy, -40, 40));
            _settleUntilUs = now + 60_000;
            return;
        }
        if (!o.WantsClick || now < _settleUntilUs) return;
        Win32.InjectMouse(0, 0, Win32.MouseLeftDown);
        Win32.InjectMouse(0, 0, Win32.MouseLeftUp);
        _clickedToken = o.Token;
    }

    private void Verify()
    {
        var run = OptimizationRun.Load(app, _sessionId);
        var (header, rounds, recs, blocks) = app.Db(db => (db.GetSessionHeader(_sessionId)!.Value, db.GetOptimizationRounds(_sessionId),
            db.GetRecommendations(app.Profile!.Id, _sessionId), db.GetBlocks(_sessionId)));
        Check("session 已完成", header.Completed, "");
        Check("5 個階段都有 optimization_round", rounds.Select(r => r.Phase).SequenceEqual(["baseline", "coarse", "bracket", "fine", "validation"]),
            string.Join(",", rounds.Select(r => r.Phase)));
        Check("三層建議 + 兩個參考", recs.Select(r => r.Kind).Order().SequenceEqual(["flick", "micro", "model", "overall", "practical"]), string.Join(",", recs.Select(r => r.Kind)));
        Check("載入後階段 = Done", run.Stage == OptStage.Done, run.Stage.ToString());
        var flickBlocks = blocks.Count(b => b.Module == "flick");
        Check("中斷的那組被保存但不採用", flickBlocks == run.BatteriesDone + 1, $"甩槍 block {flickBlocks}、採用 battery {run.BatteriesDone}");
        var validated = run.Done.Where(d => d.Stage == OptStage.Validation).Select(d => d.Sens).Distinct().ToList();
        Check("整體建議是驗證過的候選", validated.Any(v => Evaluation.SameSens(v, recs.First(r => r.Kind == "overall").Sens)), string.Join(",", validated));
        var perBattery = run.Done.Select(d => (d.Data.Flick.Count, d.Data.Micro.Count, d.Data.Precision.Count, d.Data.Tracking.Count)).ToList();
        Check("每組 4 個模組都有有效資料", perBattery.All(p => p.Item1 > 0 && p.Item2 > 0 && p.Item3 > 0 && p.Item4 > 0),
            string.Join(" ", perBattery.Select(p => $"{p.Item1}/{p.Item2}/{p.Item3}/{p.Item4}")));
        var validation = run.Done.Where(d => d.Stage == OptStage.Validation).Select(d => d.Sens).ToList();
        Check("驗證為 ABBA", validation.Count == 4 && validation[0] == validation[3] && validation[1] == validation[2] && validation[0] != validation[1],
            string.Join(",", validation));
        var anchors = run.Done.Count(d => Evaluation.SameSens(d.Sens, run.Context.Sens0));
        Check("錨點至少 3 次", anchors >= 3, $"{anchors}");
        var overall = recs.First(r => r.Kind == "overall");
        var recomputed = Planner.Recommend(run.Context, run.Done)[0];
        Check("重新分析得到相同的整體建議", Math.Abs(recomputed.Sens - overall.Sens) < 1e-9, $"{overall.Sens} vs {recomputed.Sens}");
        _report.Add($"batteries {run.BatteriesDone}；overall {overall.Sens}（{overall.Confidence}），range {overall.RangeLow}–{overall.RangeHigh}；" +
                    $"sens 序列 {string.Join(",", run.Done.Select(d => $"{d.Stage.ToString()[..2]}:{d.Sens}"))}");
    }

    private void Check(string name, bool ok, string detail)
    {
        _allPass &= ok;
        _report.Add($"{(ok ? "PASS" : "FAIL")} {name}{(detail.Length > 0 ? $"（{detail}）" : "")}");
    }

    private void Shot(string name)
    {
        _shots++;
        Raylib.TakeScreenshot($"{_shots:00}_{name}.png");
    }
}
