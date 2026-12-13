using ValSens.App.Ui;
using Raylib_cs;
using ValSens.App.Drills;

namespace ValSens.App.Screens;

/// <summary>單一追蹤模組：1 段暖身 + 4 段，每段 8 秒，使用原始靈敏度。邏輯在 <see cref="TrackingDrill"/>。</summary>
internal sealed class TrackingScreen : TestScreenBase
{
    public const double RadiusDeg = TrackingDrill.RadiusDeg;
    private const int Warmup = 1;
    private const int Measured = 4;
    private TrackingDrill? _drill;

    public TrackingScreen(AppHost app) : base(app) { }

    public override string Module => "tracking";
    protected override string Title => L.T("追蹤測試");
    protected override string IntroText =>
        L.F("共 {0} 段 + {1} 段暖身，每段 8 秒。目標速度：{2}（可在設定調整）。\n\n", Measured, Warmup, Core.Testing.TrackingOptions.Name(App.Settings.TrackingLevel)) +
        ModuleGuide.Tracking.Text + L.T("\n\n目標會先出現在準心上，0.6 秒後開始移動。每段結束後可按 Backspace 作廢重測。");
    protected override int MeasuredDone => _drill?.MeasuredDone ?? 0;
    protected override int MeasuredTotal => Measured;

    internal override (double Yaw, double Pitch)? AimPoint => Stage == Phase.Running ? _drill?.SmokeAim : null;
    internal override bool WantsClick => false;
    internal override int Token => _drill?.Token ?? 0;

    protected override void OnStart(long now)
    {
        var b = App.Baseline!;
        var seeds = Enumerable.Range(0, Warmup + Measured).Select(i => unchecked(Seed * 31 + i)).ToList();
        _drill = new TrackingDrill(new DrillContext(App, b.Dpi, App.TestSens, b.PollingRateHz, SessionId, BlockId, Seed), seeds, Warmup,
            Core.Testing.TrackingOptions.For(App.Settings.TrackingLevel), App.Settings.TrackingLevel.ToString().ToLowerInvariant());
        _drill.Start(now);
    }

    protected override void RunUpdate(long now)
    {
        _drill!.Update(now);
        if (_drill.Finished) Finish();
    }

    protected override void RunDraw(Camera3D cam) => _drill!.Draw(cam);
    protected override void OnInterrupt(string reason) => _drill?.Interrupt(reason);
    protected override void OnResume(long now) => _drill!.Resume(now);
}
