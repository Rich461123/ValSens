using Raylib_cs;
using ValSens.App.Drills;
using ValSens.App.Ui;
using ValSens.Core.Testing;

namespace ValSens.App.Screens;

/// <summary>多目標（雙殺 / 三連殺）測試，使用原始靈敏度。邏輯在 <see cref="MultiDrill"/>。</summary>
internal sealed class MultiScreen : TestScreenBase
{
    private readonly IReadOnlyList<MultiSpec> _plan;
    private MultiDrill? _drill;

    public MultiScreen(AppHost app) : base(app) => _plan = MultiPlan.Create(Seed);

    public override string Module => "multi";
    protected override string Title => L.T("多目標測試");
    private int Measured => _plan.Count(p => !p.IsWarmup);
    protected override string IntroText => L.F("共 {0} 波（雙殺、三連殺各半）+ {1} 波暖身。每波 4–5 秒內要全部擊殺。\n\n", Measured, _plan.Count - Measured) + ModuleGuide.Multi.Text;
    protected override int MeasuredDone => _drill?.MeasuredDone ?? 0;
    protected override int MeasuredTotal => Measured;

    internal override (double Yaw, double Pitch)? AimPoint => Stage == Phase.Running ? _drill?.AimPoint : null;
    internal override bool WantsClick => _drill?.WantsClick ?? false;
    internal override int Token => _drill?.Token ?? 0;

    protected override void OnStart(long now)
    {
        var b = App.Baseline!;
        _drill = new MultiDrill(new DrillContext(App, b.Dpi, App.TestSens, b.PollingRateHz, SessionId, BlockId, Seed), _plan);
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
