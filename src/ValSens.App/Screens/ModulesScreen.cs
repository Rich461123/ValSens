using ValSens.App.Drills;
using System.Globalization;
using Raylib_cs;
using ValSens.App.Ui;
using ValSens.Data;

namespace ValSens.App.Screens;

/// <summary>測試模組選單：每個模組顯示說明、時間與最近一次完成的紀錄。</summary>
internal sealed class ModulesScreen : IScreen
{
    private sealed record Entry(string Module, string Name, string Desc, string Time, Func<AppHost, IScreen> Create);

    private static Entry[] Basic =>
    [
        new("flick", L.T("甩槍"), L.T("3°–90° 的目標，測第一段甩槍的距離感與修正。"), L.T("約 2 分鐘"), a => new TargetTestScreen(a, TargetModule.Flick)),
        new("micro", L.T("微調"), L.T("0.2°–3° 的小目標、任意方向，測細微控制。"), L.T("約 1.5 分鐘"), a => new TargetTestScreen(a, TargetModule.Micro)),
        new("tracking", L.T("追蹤"), L.T("左右急停變速的移動目標，測跟槍。跟不上可調慢。"), L.T("約 1 分鐘"), a => new TrackingScreen(a)),
        new("limits", L.T("上下限檢查"), L.T("持槍抖動與 180° 轉身：找出適合你的靈敏度範圍，最佳化前先做。"), L.T("約 1.5 分鐘"), a => new LimitsScreen(a)),
        new("scoped", L.T("開鏡甩槍"), L.T("Operator / Marshal 開鏡後的甩槍：比較五個開鏡倍率，找出最適合你的。需要先在遊戲中量一次。"), L.T("約 4 分鐘"), a => new ScopedSetupScreen(a)),
    ];

    private static Entry[] Scenario =>
    [
        new("preaim", L.T("預瞄"), L.T("牆角預瞄：敵人探出時準心離頭多遠、反應多快。"), L.T("約 2 分鐘"), a => new PreAimScreen(a)),
        new("twostep", L.T("一次 / 二次定位"), L.T("人形目標只算爆頭：第一下能否直接到頭、修到頭上要多久。"), L.T("約 1.5 分鐘"), a => new TargetTestScreen(a, TargetModule.TwoStep)),
        new("speed", L.T("快速定位"), L.T("目標只出現一下就消失，找出你能穩定爆頭的最短時間。"), L.T("約 1.5 分鐘"), a => new TargetTestScreen(a, TargetModule.Speed)),
        new("multi", L.T("多目標"), L.T("2–3 個靠近的敵人同時出現：雙殺 / 三連殺的目標轉移。"), L.T("約 2 分鐘"), a => new MultiScreen(a)),
    ];

    private static readonly Entry[] Entries = [.. Basic, .. Scenario];
    private static int s_group;
    internal static void SelectGroup(int g) => s_group = g;

    private readonly AppHost _app;
    private readonly Dictionary<string, SessionInfo?> _last;
    private static string[] LevelNames => [L.T("追蹤速度：慢"), L.T("追蹤速度：中"), L.T("追蹤速度：快")];

    public ModulesScreen(AppHost app)
    {
        _app = app;
        var sessions = app.Profile == null ? [] : app.Db(db => db.GetSessions(app.Profile.Id, "baseline"));
        _last = Entries.ToDictionary(e => e.Module, e => sessions.FirstOrDefault(s => s.Module == e.Module && s.Completed));
        // 回到這一頁代表依序測試已結束（完成或中止）
        app.TestQueue.Clear();
        app.TestQueueTotal = 0;
        _sens = (app.TestSensOverride ?? app.Baseline?.Sens ?? 0).ToString("0.###", CultureInfo.InvariantCulture);
    }

    private string _sens;

    /// <summary>讀取「測試靈敏度」欄位：合理的數值才套用；等於基準時視為不指定。</summary>
    private void ApplySens()
    {
        if (_app.Baseline is not { } b) return;
        if (Gui.ParsePositive(_sens) is { } v && v >= Core.Math.SensitivityModel.SensSoftMin && v <= Core.Math.SensitivityModel.SensSoftMax)
            _app.TestSensOverride = Math.Abs(v - b.Sens) < 1e-9 ? null : v;
    }

    /// <summary>依序測試全部（基礎 + 情境）：使用目前的測試靈敏度。</summary>
    private void StartAll()
    {
        foreach (var e in Entries) _app.TestQueue.Enqueue(e.Create);
        _app.TestQueueTotal = _app.TestQueue.Count;
        _app.Go(_app.TestQueue.Dequeue()(_app));
    }

    public void Update()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.Escape)) _app.Go(new HomeScreen(_app));
    }

    public void Draw()
    {
        var s = Gui.S;
        var x = 100 * s;
        Gui.Text(L.T("測試模組"), x, 60 * s, Gui.Large, Theme.Text);
        if (Gui.Button(new Rectangle(AppHost.W - 300 * s, 55 * s, 200 * s, 56 * s), L.T("返回（Esc）")))
        {
            _app.Go(new HomeScreen(_app));
            return;
        }
        // 測試靈敏度：所有項目都使用這個值（預設 = 基準）
        ApplySens();
        var b = _app.Baseline!;
        var sx = x + Math.Max(Gui.Measure(L.T("測試模組"), Gui.Large).X + 60 * s, 330 * s);
        var lab = L.T("測試靈敏度");
        Gui.Text(lab, sx, 70 * s, Gui.Body, Theme.Text);
        sx += Gui.Measure(lab, Gui.Body).X + 16 * s;
        Gui.NumberField("test_sens", new Rectangle(sx, 55 * s, 150 * s, 56 * s), ref _sens);
        sx += 166 * s;
        var resetLabel = L.F("用基準 {0:0.###}", b.Sens);
        var rw = Gui.Measure(resetLabel, Gui.Body).X + 40 * s;
        if (Gui.Button(new Rectangle(sx, 55 * s, rw, 56 * s), resetLabel, _app.TestSensOverride != null))
        {
            _app.TestSensOverride = null;
            _sens = b.Sens.ToString("0.###", CultureInfo.InvariantCulture);
        }
        sx += rw + 16 * s;
        var allLabel = L.T("依序測試全部（約 20 分鐘）");
        var aw = Gui.Measure(allLabel, Gui.Body).X + 40 * s;
        if (Gui.Button(new Rectangle(sx, 55 * s, aw, 56 * s), allLabel, true))
        {
            StartAll();
            return;
        }

        string[] groups = [L.T("基礎測試"), L.T("VALORANT 情境測試")];
        var gx = x;
        for (var i = 0; i < groups.Length; i++)
        {
            var gw = Math.Max(260 * s, Gui.Measure(groups[i], Gui.Body).X + 60 * s);
            if (Gui.Button(new Rectangle(gx, 130 * s, gw, 58 * s), groups[i], true, s_group == i)) s_group = i;
            gx += gw + 16 * s;
        }
        if (_app.TestSensOverride is { } ov)
            Gui.TextFit(L.F("所有項目使用指定靈敏度 {0:0.###}（基準 {1:0.###}，{2:0.0} cm/360°）。結果頁的歷史會標示每次測試的靈敏度，可以互相比較。", ov, b.Sens,
                Core.Math.SensitivityModel.CmPer360(b.Dpi, ov)), x, 206 * s, AppHost.W - 2 * x, Gui.Body, Theme.Cyan);
        else
            Gui.TextFit(s_group == 0
                    ? L.T("基本能力：甩槍、微調、追蹤，以及上下限檢查與開鏡甩槍（約 10 分鐘）。靈敏度最佳化的總分由甩槍、微調、追蹤（加上小目標）組成。")
                    : L.T("貼近實戰的情境：預瞄、一次 / 二次定位、快速定位、多目標（約 7 分鐘）。結果用來了解自己的瞄準方式。"),
                x, 206 * s, AppHost.W - 2 * x, Gui.Body, Theme.Muted);
        var y = 260 * s;
        var w = AppHost.W - 200 * s;
        var h = 120 * s;
        var entries = s_group == 0 ? Basic : Scenario;
        // 名稱欄寬依最長的名稱（各語言長度差很多）；說明放不下一行時改小字換行
        var descX = x + Math.Max(260 * s, entries.Max(e => Gui.Measure(e.Name, Gui.Large).X) + 70 * s);
        foreach (var e in entries)
        {
            var r = new Rectangle(x, y, w, h);
            Gui.Panel(r);
            Gui.Text(e.Name, x + 30 * s, y + 20 * s, Gui.Large, Theme.Text);
            var descW = x + w - (e.Module == "tracking" ? 740 : 440) * s - descX;
            var fits = Gui.Measure(e.Desc, Gui.Body).X <= descW;
            if (fits) Gui.Text(e.Desc, descX, y + 24 * s, Gui.Body, Theme.Text);
            else Gui.Wrapped(e.Desc, descX, y + 12 * s, descW, Gui.Small, Theme.Text, 1.2f);
            var last = _last[e.Module];
            Gui.Text(last == null ? L.F("{0} · 尚未完成", e.Time) : L.F("{0} · 最近完成：{1}（Sens {2:0.###}）", e.Time, last.StartedAt.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture), last.Sens),
                descX, y + (fits ? 70 : 80) * s, Gui.Small, last == null ? Theme.Warn : Theme.Muted);
            if (e.Module == "tracking")
            {
                var level = (int)_app.Settings.TrackingLevel;
                if (Gui.Cycle(new Rectangle(x + w - 720 * s, y + 30 * s, 280 * s, 60 * s), LevelNames, ref level))
                {
                    _app.Settings.TrackingLevel = (Core.Testing.TrackingLevel)level;
                    _app.Settings.Save();
                }
            }
            if (Gui.Button(new Rectangle(x + w - 420 * s, y + 30 * s, 180 * s, 60 * s), L.T("開始"), true, last == null))
                _app.Go(e.Create(_app));
            if (Gui.Button(new Rectangle(x + w - 220 * s, y + 30 * s, 180 * s, 60 * s), L.T("結果"), last != null))
                _app.Go(new ResultsScreen(_app, last?.Id, e.Module));
            y += h + 20 * s;
        }
    }
}
