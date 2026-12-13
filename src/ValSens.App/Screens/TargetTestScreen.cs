using Raylib_cs;
using ValSens.App.Drills;
using ValSens.Core.Testing;

namespace ValSens.App.Screens;

/// <summary>單一靜態目標模組（甩槍 / 微調 / 精準），使用原始靈敏度。邏輯在 <see cref="TargetDrill"/>。</summary>
internal sealed class TargetTestScreen : TestScreenBase
{
    private readonly TargetModule _cfg;
    private readonly IReadOnlyList<TargetSpec> _plan;
    private TargetDrill? _drill;

    public TargetTestScreen(AppHost app, TargetModule cfg) : base(app)
    {
        _cfg = cfg;
        _plan = cfg.Plan(Seed);
    }

    public override string Module => _cfg.Module;
    protected override string Title => _cfg.Title;
    private int Measured => _plan.Count(q => !q.IsWarmup);
    protected override string IntroText => L.F("共 {0} 個目標 + {1} 個暖身。\n\n", Measured, _plan.Count - Measured) + _cfg.Intro;
    protected override int MeasuredDone => _drill?.MeasuredDone ?? 0;
    protected override int MeasuredTotal => Measured;
    protected override string DoneText => (_drill?.Summary ?? "") + L.T("所有原始輸入已保存。");

    internal override (double Yaw, double Pitch)? AimPoint => Stage == Phase.Running ? _drill?.SmokeAim : null;
    internal override bool WantsClick => _drill?.SmokeClick ?? false;
    internal override int Token => _drill?.Token ?? 0;

    protected override void OnStart(long now)
    {
        var b = App.Baseline!;
        _drill = new TargetDrill(new DrillContext(App, b.Dpi, App.TestSens, b.PollingRateHz, SessionId, BlockId, Seed), _cfg, _plan);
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
