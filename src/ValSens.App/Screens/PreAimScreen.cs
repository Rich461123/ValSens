using ValSens.App.Ui;
using Raylib_cs;
using ValSens.App.Drills;
using ValSens.Core.Testing;

namespace ValSens.App.Screens;

/// <summary>預瞄（準心擺放）測試，使用原始靈敏度。邏輯在 <see cref="PreAimDrill"/>。</summary>
internal sealed class PreAimScreen : TestScreenBase
{
    private readonly IReadOnlyList<PreAimSpec> _plan;
    private PreAimDrill? _drill;

    public PreAimScreen(AppHost app) : base(app) => _plan = PreAimPlan.Create(Seed);

    public override string Module => "preaim";
    protected override string Title => L.T("預瞄測試");
    private int Measured => _plan.Count(p => !p.IsWarmup);
    protected override string IntroText => L.F("共 {0} 題 + {1} 題暖身。\n\n", Measured, _plan.Count - Measured) + ModuleGuide.PreAim.Text;
    protected override int MeasuredDone => _drill?.MeasuredDone ?? 0;
    protected override int MeasuredTotal => Measured;

    internal override (double Yaw, double Pitch)? AimPoint => Stage == Phase.Running ? _drill?.SmokeAim : null;
    internal override bool WantsClick => _drill?.SmokeClick ?? false;
    internal override int Token => _drill?.Token ?? 0;

    protected override void OnStart(long now)
    {
        var b = App.Baseline!;
        _drill = new PreAimDrill(new DrillContext(App, b.Dpi, App.TestSens, b.PollingRateHz, SessionId, BlockId, Seed), _plan);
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
