using System.Globalization;
using Raylib_cs;
using ValSens.App.Drills;
using ValSens.App.Ui;
using ValSens.Core.Analysis;
using ValSens.Core.Math;
using ValSens.Core.Testing;

namespace ValSens.App.Screens;

/// <summary>
/// 開鏡甩槍第一步：輸入在 VALORANT 練習場實測的轉一圈距離（腰射與開鏡各一次）。
/// 只用比值換算開鏡時每 count 的角度，不套用網路上的公式。上次的量測值會預先填入。
/// </summary>
internal sealed class ScopedSetupScreen : IScreen
{
    private readonly AppHost _app;
    private string _hip = "", _scoped = "";
    private string? _error;

    public ScopedSetupScreen(AppHost app)
    {
        _app = app;
        if (Reanalysis.LatestScopedCalibration(app) is { } c)
        {
            _hip = c.HipCm.ToString("0.#", CultureInfo.InvariantCulture);
            _scoped = c.ScopedCm.ToString("0.#", CultureInfo.InvariantCulture);
        }
    }

    public void Update()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.Escape) && !Gui.AnyFieldFocused) _app.Go(new ModulesScreen(_app));
    }

    private ScopedCalibration? Parse()
    {
        var b = _app.Baseline!;
        if (Gui.ParsePositive(_hip) is not { } hip || Gui.ParsePositive(_scoped) is not { } sc) return null;
        return new ScopedCalibration(hip, sc, b.ScopedMultiplier);
    }

    public void Draw()
    {
        var s = Gui.S;
        var b = _app.Baseline!;
        var w = 1240 * s;
        var x = (AppHost.W - w) / 2;
        var y = 70 * s;
        Gui.Panel(new Rectangle(x, y, w, 930 * s));
        var tx = x + 40 * s;
        var ty = y + 30 * s;
        Gui.Text(L.T("開鏡甩槍：先在遊戲中量測"), tx, ty, Gui.Large, Theme.Text);
        ty += 66 * s;
        var theory = SensitivityModel.CmPer360(b.Dpi, b.Sens);
        ty += Gui.WrappedFit(
            L.T("官方沒有公布開鏡時的靈敏度換算，所以請在 VALORANT 量一次，本工具只用你量到的比例。\n") +
            L.F("請確認遊戲內是 DPI {0:0}、靈敏度 {1:0.###}、開鏡倍率 {2:0.###}（與本工具的基準相同）。\n\n", b.Dpi, b.Sens, b.ScopedMultiplier) +
            L.T("1. 進入練習場，拿 Operator，把準心對準一個明顯的地標。\n") +
            L.T("2. 滑鼠靠在尺的 0 刻度，慢慢往右移，直到轉完一圈、準心回到同一個地標，記下移動的公分數（腰射）。\n") +
            L.T("3. 按右鍵開鏡（第一段），重複一次，記下公分數（開鏡）。距離太長時可以量半圈再乘 2。\n") +
            L.F("參考：依你的設定，腰射理論上約 {0:0.0} cm。兩次用同一把尺，誤差大部分會互相抵消。", theory),
            tx, ty, w - 80 * s, 420 * s, Gui.Body, Theme.Text);
        ty += 30 * s;
        var lw = Math.Max(420 * s, Math.Max(Gui.Measure(L.T("腰射轉一圈 (cm)"), Gui.Body).X, Gui.Measure(L.T("開鏡轉一圈 (cm)"), Gui.Body).X) + 40 * s);
        var fh = 56 * s;
        Gui.Text(L.T("腰射轉一圈 (cm)"), tx, ty + 12 * s, Gui.Body, Theme.Text);
        Gui.NumberField("scope_hip", new Rectangle(tx + lw, ty, 220 * s, fh), ref _hip);
        ty += fh + 18 * s;
        Gui.Text(L.T("開鏡轉一圈 (cm)"), tx, ty + 12 * s, Gui.Body, Theme.Text);
        Gui.NumberField("scope_cm", new Rectangle(tx + lw, ty, 220 * s, fh), ref _scoped);
        ty += fh + 24 * s;

        var cal = Parse();
        if (cal is { IsPlausible: true })
        {
            var err = cal.HipError(b.Dpi, b.Sens);
            Gui.TextFit(L.F("開鏡時每 count 轉的角度是腰射的 {0:0.000} 倍；腰射實測與理論差 {1}%。", cal.HipCm / cal.ScopedCm, Gui.Signed(err * 100, "0.0")),
                tx, ty, w - 80 * s, Gui.Body, Math.Abs(err) > 0.1 ? Theme.Warn : Theme.Good);
            ty += 40 * s;
            if (Math.Abs(err) > 0.1)
                Gui.TextFit(L.T("腰射的實測與理論差超過 10%，可能量錯或遊戲內設定不同；建議重新量測。"), tx, ty, w - 80 * s, Gui.Small, Theme.Warn);
        }
        else if (cal != null) Gui.TextFit(L.T("數值不合理：開鏡的距離應該比腰射長（或相近）。請重新量測。"), tx, ty, w - 80 * s, Gui.Body, Theme.Warn);
        if (_error != null) Gui.TextFit(_error, tx, ty + 40 * s, w - 80 * s, Gui.Small, Theme.Warn);

        var by = y + 930 * s - 90 * s;
        if (Gui.Button(new Rectangle(tx, by, 360 * s, 64 * s), L.T("開始開鏡測試（約 4 分鐘）"), cal is { IsPlausible: true }, true))
        {
            if (cal is { IsPlausible: true }) _app.Go(new ScopedScreen(_app, cal));
            else _error = L.T("請先輸入兩個量測值。");
        }
        if (Gui.Button(new Rectangle(x + w - 260 * s, by, 220 * s, 64 * s), L.T("返回（Esc）")))
            _app.Go(new ModulesScreen(_app));
    }
}

/// <summary>
/// 開鏡甩槍（約 4 分鐘）：畫面放大 2.5 倍（Operator 第一段），五個候選倍率 × 兩組，每組 2 暖身 + 6 題。
/// 測試中每 count 的角度 = 0.07° × 腰射 sens × K × 候選倍率（以等效靈敏度寫入 trial.sens，分析與一般甩槍相同）。
/// 候選倍率以代號顯示，不透露數值。全部寫在同一個 block（module = scoped），trial 以 extra_json 的 cand 區分。
/// </summary>
internal sealed class ScopedScreen : TestScreenBase
{
    private readonly ScopedCalibration _cal;
    private readonly IReadOnlyList<int> _order;
    private int _set = -1, _seqBase, _doneBefore;
    private TargetDrill? _drill;
    private long _restUntil;
    private bool _resting;

    public ScopedScreen(AppHost app, ScopedCalibration cal) : base(app)
    {
        _cal = cal;
        _order = ScopedPlan.SetOrder(Seed);
    }

    public override string Module => "scoped";
    protected override string Title => L.T("開鏡甩槍");
    protected override double Zoom => ScopedModel.OperatorZoom;
    protected override string? SessionNotes => string.Create(CultureInfo.InvariantCulture,
        $"{{\"hip_cm\":{_cal.HipCm:0.###},\"scoped_cm\":{_cal.ScopedCm:0.###},\"multiplier\":{_cal.Multiplier:0.###},\"baseline_sens\":{App.Baseline!.Sens:0.######},\"dpi\":{App.Baseline!.Dpi:0.##}}}");
    protected override string IntroText =>
        L.F("五個候選倍率（以代號 A–E 顯示）各測兩組，共 {0} 組，每組 2 題暖身 + {1} 題。畫面放大 {2}×，模擬 Operator / Marshal 開鏡。\n", ScopedPlan.Sets, ScopedPlan.MeasuredPerSet, ScopedModel.OperatorZoom) +
        L.T("每組開始前可以休息；換組後倍率會改變，前兩題是讓你適應的暖身。\n\n") + ModuleGuide.Scoped.Text;
    protected override int MeasuredDone => _doneBefore + (_drill?.MeasuredDone ?? 0);
    protected override int MeasuredTotal => ScopedPlan.Sets * ScopedPlan.MeasuredPerSet;

    internal override (double Yaw, double Pitch)? AimPoint => Stage == Phase.Running && !_resting ? _drill?.AimPoint : null;
    internal override bool WantsClick => true;
    internal override int Token => _set * 1000 + (_drill?.Token ?? 0);

    private static string Code(int candidate) => ((char)('A' + candidate)).ToString();

    protected override void OnStart(long now) => NextSet(now);

    private void NextSet(long now)
    {
        if (_drill != null)
        {
            _doneBefore += _drill.MeasuredDone;
            _seqBase += 100;
        }
        _set++;
        if (_set >= _order.Count)
        {
            App.Look.Sens = App.Baseline!.Sens;
            Finish();
            return;
        }
        var b = App.Baseline!;
        var cand = _order[_set];
        var mult = ScopedPlan.Multiplier(b.ScopedMultiplier, cand);
        var eff = ScopedModel.EffectiveSens(b.Sens, _cal.K, mult);
        App.Look.Sens = eff;
        App.Look.Reset();
        var ctx = new DrillContext(App, b.Dpi, eff, b.PollingRateHz, SessionId, BlockId, Seed);
        _drill = new TargetDrill(ctx, TargetModule.Scoped, ScopedPlan.SetTargets(Seed, _set), maxRetries: 4)
        {
            SeqBase = _seqBase,
            Scoped = true,
            ExtraJsonFields = string.Create(CultureInfo.InvariantCulture, $"\"cand\":{cand},\"set\":{_set},\"mult\":{mult:0.###}"),
        };
        // 第一組直接開始；之後每組先休息（最多 3 秒，空白鍵可略過）
        _resting = _set > 0;
        _restUntil = now + 3_000_000;
        if (!_resting) _drill.Start(now);
    }

    protected override void RunUpdate(long now)
    {
        if (_resting)
        {
            foreach (var e in App.Events) App.Look.Apply(e);
            if (now >= _restUntil || Raylib.IsKeyPressed(KeyboardKey.Space))
            {
                _resting = false;
                App.Look.Reset();
                _drill!.Start(now);
            }
            return;
        }
        _drill!.Update(now);
        if (_drill.Finished) NextSet(now);
    }

    protected override void RunDraw(Camera3D cam)
    {
        _drill!.Draw(cam);
        var s = Gui.S;
        Gui.Text(L.F("第 {0} / {1} 組 · 倍率 {2}", _set + 1, _order.Count, Code(_order[_set])), 30 * s, 70 * s, Gui.Body, Theme.Cyan);
        if (_resting)
        {
            Raylib.DrawRectangle(0, 0, AppHost.W, AppHost.H, Theme.Overlay);
            Gui.TextCentered(L.F("下一組：倍率 {0}", Code(_order[_set])), AppHost.W / 2f, AppHost.H * 0.42f, Gui.Large, Theme.Text);
            Gui.TextCentered(L.T("稍微休息；3 秒後自動開始，或按空白鍵"), AppHost.W / 2f, AppHost.H * 0.50f, Gui.Body, Theme.Muted);
        }
    }

    protected override void OnInterrupt(string reason) => _drill?.Interrupt(reason);
    protected override void OnResume(long now)
    {
        if (!_resting) _drill!.Resume(now);
    }
}
