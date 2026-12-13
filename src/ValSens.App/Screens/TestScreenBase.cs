using Raylib_cs;
using ValSens.App.Ui;
using ValSens.App.World;
using ValSens.Core.Input;
using ValSens.Data;
using ValSens.Input.Windows;

namespace ValSens.App.Screens;

/// <summary>
/// 所有測試模組共用的外殼：說明 → 執行 → 完成，失焦自動暫停，Esc 中止，session / block 的建立與結束。
/// 子類別只需處理「執行中」的邏輯與繪製。
/// </summary>
internal abstract class TestScreenBase : IScreen
{
    protected enum Phase { Intro, Running, Paused, Done }

    protected AppHost App { get; }
    protected int Seed { get; }
    protected long SessionId { get; private set; }
    protected long BlockId { get; private set; }
    protected Phase Stage { get; private set; } = Phase.Intro;
    protected string? PauseReason { get; set; }

    /// <summary>資料庫中的模組名稱（flick / micro / precision / tracking / repeated）。</summary>
    public abstract string Module { get; }
    protected abstract string Title { get; }
    protected abstract string IntroText { get; }
    protected abstract int MeasuredDone { get; }
    protected abstract int MeasuredTotal { get; }

    public bool LockCursor => Stage == Phase.Running;

    protected TestScreenBase(AppHost app)
    {
        App = app;
        Seed = Environment.TickCount & 0x7FFFFFFF;
        app.Look.Sens = app.TestSens;
    }

    // ------------------------------------------------------------ 子類別實作

    protected abstract void OnStart(long now);
    protected abstract void RunUpdate(long now);
    protected abstract void RunDraw(Camera3D cam);
    /// <summary>暫停或中止時呼叫：進行中的 trial 應標記無效。</summary>
    protected abstract void OnInterrupt(string reason);
    protected abstract void OnResume(long now);
    /// <summary>畫面放大倍數（開鏡測試覆寫）。</summary>
    protected virtual double Zoom => 1;
    /// <summary>寫入 session.notes 的 JSON（開鏡測試保存量測值）。</summary>
    protected virtual string? SessionNotes => null;
    protected virtual string DoneText => L.F("完成 {0} 個有效項目。所有原始輸入已保存。", MeasuredDone);

    // ------------------------------------------------------------ 自動測試（--smoke）用

    internal bool IsIntro => Stage == Phase.Intro;
    internal bool IsPaused => Stage == Phase.Paused;
    internal bool IsDone => Stage == Phase.Done;
    internal long CurrentSessionId => SessionId;
    internal void StartForTest() => Start(App.Input.NowUs);
    internal void ResumeForTest() => Resume(App.Input.NowUs);
    /// <summary>自動駕駛應瞄準的絕對方向（null = 不動）。</summary>
    internal abstract (double Yaw, double Pitch)? AimPoint { get; }
    /// <summary>瞄準後是否需要點擊；Token 每換一個目標就改變。</summary>
    internal abstract bool WantsClick { get; }
    internal abstract int Token { get; }

    // ------------------------------------------------------------ 外殼

    public void Update()
    {
        var now = App.Input.NowUs;
        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            Abort();
            return;
        }
        switch (Stage)
        {
            case Phase.Intro:
                if (Raylib.IsKeyPressed(KeyboardKey.Space) && App.Focused) Start(now);
                return;
            case Phase.Paused:
                if (Raylib.IsKeyPressed(KeyboardKey.Space) && App.Focused) Resume(now);
                return;
            case Phase.Done:
                // 依序測試全部：空白鍵進下一項，R 看這一項的結果（會結束依序測試）
                if (App.TestQueue.Count > 0 && Raylib.IsKeyPressed(KeyboardKey.R))
                {
                    App.TestQueue.Clear();
                    App.Go(new ResultsScreen(App, SessionId, Module));
                }
                else if (Raylib.IsKeyPressed(KeyboardKey.Space) || Raylib.IsKeyPressed(KeyboardKey.Enter))
                    App.Go(App.TestQueue.Count > 0 ? App.TestQueue.Dequeue()(App) : new ResultsScreen(App, SessionId, Module));
                return;
        }
        if (!App.Focused)
        {
            Pause(L.T("視窗失去焦點，已暫停。"));
            return;
        }
        RunUpdate(now);
    }

    private void Start(long now)
    {
        var b = App.Baseline!;
        var quality = App.CurrentQuality();
        App.Db(db =>
        {
            SessionId = db.InsertSession(new SessionRecord(App.Profile!.Id, "baseline", RawInputCapture.BackendName, quality,
                AppHost.AppVersion, Seed, DateTimeOffset.UtcNow)
            {
                MeasuredPollingHz = double.IsFinite(App.RecentHz) ? App.RecentHz : null,
                ScreenWidth = AppHost.W,
                ScreenHeight = AppHost.H,
                RefreshRateHz = Raylib.GetMonitorRefreshRate(Raylib.GetCurrentMonitor()),
                Notes = SessionNotes,
            });
            var sensId = db.GetOrCreateSensitivityProfile(App.Profile!.Id, b.Dpi, App.TestSens, isBaseline: App.TestSensOverride == null);
            BlockId = db.InsertBlock(SessionId, sensId, Module, 0, null, false);
        });
        Log.Info($"開始 {Module} 測試 session {SessionId} seed {Seed} quality {quality}");
        App.Look.Reset();
        Stage = Phase.Running;
        OnStart(now);
    }

    protected void Pause(string reason)
    {
        if (Stage != Phase.Running) return;
        OnInterrupt("focus_lost");
        PauseReason = reason;
        Stage = Phase.Paused;
        Log.Debug($"{Module} 暫停：{reason}");
    }

    private void Resume(long now)
    {
        Stage = Phase.Running;
        PauseReason = null;
        OnResume(now);
    }

    /// <summary>子類別在所有項目完成時呼叫。</summary>
    protected void Finish()
    {
        App.FlushWrites();
        App.Db(db =>
        {
            db.EndBlock(BlockId);
            db.EndSession(SessionId, completed: true);
        });
        Log.Info($"完成 {Module} session {SessionId}");
        Stage = Phase.Done;
    }

    private void Abort()
    {
        if (Stage is Phase.Running or Phase.Paused)
        {
            if (Stage == Phase.Running) OnInterrupt("aborted");
            App.FlushWrites();
            App.Db(db =>
            {
                db.EndBlock(BlockId);
                db.EndSession(SessionId, completed: false);
            });
        }
        App.Go(new ModulesScreen(App));
    }

    // ------------------------------------------------------------ 繪製

    public void Draw()
    {
        if (Stage is Phase.Intro or Phase.Done)
        {
            DrawPanel();
            return;
        }
        Arena.Zoom = Zoom;
        var cam = Arena.Camera(App.Look);
        RunDraw(cam);
        Arena.Zoom = 1;

        var s = Gui.S;
        var b = App.Baseline!;
        Gui.Text($"{Title} · DPI {b.Dpi:0} · Sens {App.TestSens:0.###} · eDPI {Core.Math.SensitivityModel.Edpi(b.Dpi, App.TestSens):0}" + (App.TestSensOverride != null ? L.T("（指定靈敏度）") : ""),
            30 * s, 24 * s, Gui.Body, App.TestSensOverride != null ? Theme.Cyan : Theme.Muted);
        Gui.TextRight($"{MeasuredDone} / {MeasuredTotal}", AppHost.W - 30 * s, 24 * s, Gui.Large, Theme.Text);
        Gui.TextRight($"{Raylib.GetFPS()} FPS · {Gui.F(App.RecentHz, "0")} Hz", AppHost.W - 30 * s, 76 * s, Gui.Small, Theme.Muted);
        if (Stage == Phase.Paused)
        {
            var cx = AppHost.W / 2f;
            Raylib.DrawRectangle(0, 0, AppHost.W, AppHost.H, Theme.Overlay);
            Gui.TextCentered(PauseReason ?? L.T("已暫停"), cx, AppHost.H * 0.40f, Gui.Large, Theme.Warn);
            Gui.TextCentered(L.T("點回本視窗後按空白鍵繼續；Esc 結束（已完成的資料會保留）"), cx, AppHost.H * 0.48f, Gui.Body, Theme.Text);
        }
    }

    private void DrawPanel()
    {
        var s = Gui.S;
        var w = 1100 * s;
        var x = (AppHost.W - w) / 2;
        var y = 140 * s;
        Gui.Panel(new Rectangle(x, y, w, 720 * s));
        var tx = x + 40 * s;
        var ty = y + 34 * s;
        if (Stage == Phase.Intro)
        {
            Gui.Text(Title, tx, ty, Gui.Large, Theme.Text);
            ty += 70 * s;
            var b = App.Baseline!;
            // 說明文字放不下時縮小字級，留空間給底下的「按空白鍵開始」
            ty += Gui.WrappedFit(
                (App.TestSensOverride is { } ov
                    ? L.F("使用指定靈敏度（DPI {0:0} × Sens {1:0.###}，基準為 {2:0.###}）。\n\n", b.Dpi, ov, b.Sens)
                    : L.F("使用你目前的設定（DPI {0:0} × Sens {1:0.###}）。\n\n", b.Dpi, b.Sens)) +
                (App.TestQueueTotal > 0 && App.TestQueue.Count + 1 <= App.TestQueueTotal
                    ? L.F("依序測試全部：第 {0} / {1} 項。\n\n", App.TestQueueTotal - App.TestQueue.Count, App.TestQueueTotal) : "") + IntroText +
                L.T("\n\n測試中滑鼠游標會被鎖在視窗中央並隱藏，Esc 可隨時離開；視窗失去焦點會自動暫停。") +
                (App.CurrentQuality() == InputQuality.VerifiedRaw ? "" : L.T("\n提示：尚未完成 DPI 尺量校準，本次輸入品質會記為「未校準」。")),
                tx, ty, w - 80 * s, y + 720 * s - 110 * s - ty, Gui.Body, Theme.Text);
            ty += 30 * s;
            Gui.Text(App.Focused ? L.T("按空白鍵開始") : L.T("請先點一下本視窗"), tx, ty, Gui.Large, Theme.Accent);
        }
        else
        {
            Gui.Text(L.F("{0}：完成", Title), tx, ty, Gui.Large, Theme.Good);
            ty += 70 * s;
            Gui.Wrapped(DoneText + (App.TestQueue.Count > 0
                ? L.F("\n\n按空白鍵繼續下一項（還有 {0} 項）；按 R 結束依序測試並查看這一項的結果。", App.TestQueue.Count)
                : L.T("\n\n按空白鍵查看結果。")), tx, ty, w - 80 * s, Gui.Body, Theme.Text);
        }
    }

    /// <summary>目標不在畫面內時畫邊緣箭頭。</summary>
    protected void ArrowIfOffscreen(Camera3D cam, double yaw, double pitch)
    {
        var sp = Arena.ToScreen(cam, App.Look, yaw, pitch);
        if (sp is not { } p || p.X < 0 || p.X > AppHost.W || p.Y < 0 || p.Y > AppHost.H)
            Arena.DrawOffscreenArrow(AppHost.W, AppHost.H, NormalizeDeg(yaw - App.Look.Yaw));
    }

    protected static double NormalizeDeg(double d)
    {
        d %= 360;
        if (d > 180) d -= 360;
        if (d < -180) d += 360;
        return d;
    }
}
