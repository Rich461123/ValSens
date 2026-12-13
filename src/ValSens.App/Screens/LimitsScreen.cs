using Raylib_cs;
using ValSens.App.Drills;
using ValSens.App.Ui;
using ValSens.Core.Testing;

namespace ValSens.App.Screens;

/// <summary>
/// 靈敏度上下限檢查（約 1.5 分鐘，使用原始靈敏度）：前半持槍穩定（決定上限），後半大角度轉身（決定下限）。
/// 兩部分寫在同一個 block（module = limits），trial 以 extra_json 的 module 區分（hold / turn）。
/// </summary>
internal sealed class LimitsScreen : TestScreenBase
{
    private readonly IReadOnlyList<(double HoldMs, bool IsWarmup)> _hold;
    private readonly IReadOnlyList<TargetSpec> _turn;
    private HoldDrill? _holdDrill;
    private TargetDrill? _turnDrill;
    private Drill? Current => _turnDrill ?? (Drill?)_holdDrill;

    public LimitsScreen(AppHost app) : base(app)
    {
        _hold = HoldPlan.Create(Seed);
        _turn = TurnPlan.Create(Seed + 1);
    }

    public override string Module => "limits";
    protected override string Title => L.T("靈敏度上下限檢查");
    private int HoldMeasured => _hold.Count(h => !h.IsWarmup);
    private int TurnMeasured => _turn.Count(t => !t.IsWarmup);
    protected override string IntroText =>
        L.F("兩部分，共約 1.5 分鐘：\n① 持槍穩定 {0} 題：準心對準一個點保持不動，點變綠時點擊。量手的微小抖動與按鍵帶動，決定靈敏度的上限。\n", HoldMeasured) +
        L.F("② 大角度轉身 {0} 題：目標出現在背後 120°–180°，用平常被繞後的方式轉過去點擊。量是否需要中途提起滑鼠，決定靈敏度的下限。\n\n", TurnMeasured) +
        L.T("用你平常的握法與滑鼠墊位置。結果會用來限制最佳化的搜尋範圍；換滑鼠、滑鼠墊或 DPI 後請重新檢查。\n\n") + ModuleGuide.Limits.Text;
    protected override int MeasuredDone => (_holdDrill?.MeasuredDone ?? 0) + (_turnDrill?.MeasuredDone ?? 0);
    protected override int MeasuredTotal => HoldMeasured + TurnMeasured;

    internal override (double Yaw, double Pitch)? AimPoint => Stage == Phase.Running ? Current?.AimPoint : null;
    internal override bool WantsClick => Current?.WantsClick ?? false;
    internal override int Token => (_turnDrill != null ? 10_000 : 0) + (Current?.Token ?? 0);

    private DrillContext Context()
    {
        var b = App.Baseline!;
        return new DrillContext(App, b.Dpi, App.TestSens, b.PollingRateHz, SessionId, BlockId, Seed);
    }

    protected override void OnStart(long now)
    {
        _holdDrill = new HoldDrill(Context(), _hold);
        _holdDrill.Start(now);
    }

    protected override void RunUpdate(long now)
    {
        if (_turnDrill == null)
        {
            _holdDrill!.Update(now);
            if (!_holdDrill.Finished) return;
            if (AppSettings.Current.ResetViewAfterTrial) App.Look.Reset();
            _turnDrill = new TargetDrill(Context(), TargetModule.Turn, _turn, maxRetries: 4) { SeqBase = 100 };
            _turnDrill.Start(now);
            return;
        }
        _turnDrill.Update(now);
        if (_turnDrill.Finished) Finish();
    }

    protected override void RunDraw(Camera3D cam) => Current!.Draw(cam);
    protected override void OnInterrupt(string reason) => Current?.Interrupt(reason);
    protected override void OnResume(long now) => Current!.Resume(now);
}
