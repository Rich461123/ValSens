using Raylib_cs;
using ValSens.App.Screens;

namespace ValSens.App.Diagnostics;

/// <summary>--smoke view：不注入任何輸入，只開啟首頁與最近一次最佳化的（暫定）結果並截圖。用來檢查畫面版面。</summary>
internal sealed class ViewSmoke : ISmokeDriver
{
    private readonly AppHost app;
    private readonly List<(string Name, Action Go)> _steps = [];
    private readonly List<string> _issues = [];
    private int _frame, _step = -1;
    private string _report = "";

    public bool Finished { get; private set; }
    public string Report => _report;

    public ViewSmoke(AppHost app)
    {
        this.app = app;
        Ui.Gui.AuditLayout = true;
        // 空的資料夾：先建立一組基準（與 --smoke 相同），否則設定以外的畫面都無法開啟
        if (app.Baseline == null)
        {
            app.Db(db => db.InsertBaseline(db.InsertProfile(new Core.Domain.UserProfile { Name = "smoke" }), new Core.Domain.BaselineSettings(800, 0.35, 1, 1000)));
            app.Reload();
        }
        var s = app.Profile == null ? null : app.Db(db => db.GetSessions(app.Profile.Id, "optimization")).FirstOrDefault();
        _report = s == null ? "沒有最佳化紀錄" : $"session {s.Id} completed {s.Completed}";
        Step("home", () => app.Go(new HomeScreen(app)));
        if (s != null)
        {
            Audit(s.Id);
            string[] rec = ["recommendation", "reasons", "motor", "retest", "howto"];
            for (var i = 0; i < rec.Length; i++)
            {
                var tab = i;
                Step(rec[i], () => { var r = new RecommendationScreen(app, s.Id); r.SelectTab(tab); app.Go(r); });
            }
        }
        string[] settings = ["settings", "settings_crosshair", "settings_targets", "settings_tests"];
        for (var i = 0; i < settings.Length; i++)
        {
            var tab = i;
            Step(settings[i], () => { var r = new SettingsScreen(app); r.SelectTab(tab); app.Go(r); });
        }
        Step("modules_basic", () => { ModulesScreen.SelectGroup(0); app.Go(new ModulesScreen(app)); });
        Step("modules_scenario", () => { ModulesScreen.SelectGroup(1); app.Go(new ModulesScreen(app)); });
        // 指定靈敏度：測試模組頁與測試說明頁的顯示
        Step("modules_override", () => { ModulesScreen.SelectGroup(0); app.TestSensOverride = Math.Round(app.Baseline!.Sens * 1.2, 3); app.Go(new ModulesScreen(app)); });
        Step("intro_override", () => { app.TestQueueTotal = 17; app.Go(new TargetTestScreen(app, Drills.TargetModule.Flick)); });
        foreach (var m in new[] { "flick", "micro", "tracking", "limits", "scoped", "preaim", "twostep", "speed", "multi" })
            Step("results_" + m, () => { app.TestSensOverride = null; app.TestQueueTotal = 0; app.Go(new ResultsScreen(app, null, m)); });
        Step("setup", () => app.Go(new SetupScreen(app)));
        Step("calibration", () => app.Go(new CalibrationScreen(app)));
        Step("intro_flick", () => app.Go(new TargetTestScreen(app, Drills.TargetModule.Flick)));
        Step("intro_micro", () => app.Go(new TargetTestScreen(app, Drills.TargetModule.Micro)));
        Step("intro_tracking", () => app.Go(new TrackingScreen(app)));
        Step("intro_limits", () => app.Go(new LimitsScreen(app)));
        Step("scoped_setup", () => app.Go(new ScopedSetupScreen(app)));
        Step("intro_scoped", () => app.Go(new ScopedScreen(app, Smoke.SmokeScopedCalibration(app))));
        Step("intro_preaim", () => app.Go(new PreAimScreen(app)));
        Step("intro_twostep", () => app.Go(new TargetTestScreen(app, Drills.TargetModule.TwoStep)));
        Step("intro_speed", () => app.Go(new TargetTestScreen(app, Drills.TargetModule.Speed)));
        Step("intro_multi", () => app.Go(new MultiScreen(app)));
        // 每題後的「移回起點」提示：起點在畫面內（圓圈）與在畫面外（邊緣箭頭）
        Step("home_guide_near", () => { var t = new TargetTestScreen(app, Drills.TargetModule.Flick); app.Go(t); t.StartForTest(); app.Look.Reset(12, 0); });
        Step("home_guide_far", () => app.Look.Reset(150, 0));
        if (s != null)
        {
            // 最佳化流程的說明頁（用加測模式開啟，不會開始測試）；再前進一步看第一個模組的說明
            Step("optimization_intro", () => { var run = Drills.OptimizationRun.Load(app, s.Id); app.Go(new OptimizationScreen(app, run, false, run.Context.Sens0)); });
            Step("optimization_module", () => (app.Screen as OptimizationScreen)?.SmokeContinue());
        }
    }

    private void Step(string name, Action go) => _steps.Add((name, go));

    /// <summary>每個畫面停 8 幀（字型載入、版面穩定）後截圖並記錄版面問題，再切到下一個。</summary>
    public void AfterUpdate()
    {
        _frame++;
        if (_frame < 20 || _frame % 8 != 0) return;
        if (_step >= 0)
        {
            var name = _steps[_step].Name;
            Raylib.TakeScreenshot($"view_{name}.png");
            foreach (var issue in Ui.Gui.LastIssues.Distinct()) _issues.Add($"[{name}] {issue}");
        }
        _step++;
        if (_step >= _steps.Count)
        {
            File.WriteAllLines("layout-issues.txt", _issues);
            _report += $"\nlayout issues {_issues.Count}";
            Finished = true;
            return;
        }
        _steps[_step].Go();
    }

    /// <summary>每組（battery）的各模組分數，寫成 CSV，用來檢查模組之間是否高度重複。</summary>
    private void Audit(long sessionId)
    {
        var run = Drills.OptimizationRun.Load(app, sessionId);
        var reference = Core.Optimization.Evaluation.ReferenceOf(run.Done, run.Context.Sens0);
        var lines = new List<string> { "stage,sens,positioning,micro,tracking,consistency,correction,flick_acc,micro_acc,prec_acc,flick_first,prec_first,flick_corr,prec_corr" };
        foreach (var b in run.Done)
        {
            var sc = Core.Optimization.Scoring.Score(b.Data, reference);
            static double Avg(IEnumerable<double> x) => x.DefaultIfEmpty(double.NaN).Average();
            var d = b.Data;
            lines.Add(string.Join(",", new object[] { b.Stage, b.Sens }.Concat(sc.ToArray().Append(sc.Consistency).Append(sc.Correction).Cast<object>()).Concat(new object[]
            {
                Avg(d.Flick.Select(t => t.AccuracyScore)), Avg(d.Micro.Select(t => t.AccuracyScore)), Avg(d.Precision.Select(t => t.AccuracyScore)),
                Avg(d.Flick.Select(t => t.CorrectionCount == 0 && t.Hit ? 1.0 : 0)), Avg(d.Precision.Select(t => t.CorrectionCount == 0 && t.Hit ? 1.0 : 0)),
                Avg(d.Flick.Select(t => (double)t.CorrectionCount)), Avg(d.Precision.Select(t => (double)t.CorrectionCount)),
            }).Select(o => Convert.ToString(o, System.Globalization.CultureInfo.InvariantCulture))));
        }
        File.WriteAllLines("audit.csv", lines);
    }
}
