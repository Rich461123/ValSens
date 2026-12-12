using Raylib_cs;
using ValSens.App.Ui;
using ValSens.App.World;
using ValSens.Core.Input;
using ValSens.Core.Math;
using ValSens.Data;

namespace ValSens.App.Screens;

/// <summary>
/// 校準：
/// 1. DPI 尺量：用尺移動滑鼠固定距離，估計實際 DPI（只影響 cm/360° 換算，不影響找最佳 sens）。
/// 2. 90/180/360° 轉身：照「標示 DPI 下的理論距離」移動滑鼠，看視角實際轉了多少度——與在遊戲中驗證 cm/360° 的方法相同。
/// 量測期間游標鎖在中央，空白鍵開始 / 結束。
/// </summary>
internal sealed class CalibrationScreen(AppHost app) : IScreen
{
    private enum Mode { Menu, Ruler, Turn }
    private enum Phase { Ready, Measuring, Result }

    private Mode _mode = Mode.Menu;
    private Phase _phase = Phase.Ready;
    private string _distance = "15";
    private double _turnTarget = 180;
    private long _x, _y;
    private string? _lastResult;
    private Color _lastColor = Theme.Text;

    public bool LockCursor => _mode != Mode.Menu;

    public void Update()
    {
        var esc = Raylib.IsKeyPressed(KeyboardKey.Escape);
        if (_mode == Mode.Menu)
        {
            if (esc && !Gui.AnyFieldFocused) app.Go(new HomeScreen(app));
            return;
        }
        if (esc || !app.Focused && _phase == Phase.Measuring)
        {
            _mode = Mode.Menu;
            _phase = Phase.Ready;
            return;
        }

        foreach (var e in app.Events)
        {
            if (_mode == Mode.Turn) app.Look.Apply(e);
            if (_phase == Phase.Measuring && !e.Background) { _x += e.Dx; _y += e.Dy; }
        }

        if (!Raylib.IsKeyPressed(KeyboardKey.Space)) return;
        switch (_phase)
        {
            case Phase.Ready or Phase.Result:
                _x = _y = 0;
                _phase = Phase.Measuring;
                if (_mode == Mode.Turn) app.Look.Reset();
                break;
            case Phase.Measuring:
                Finish();
                _phase = Phase.Result;
                break;
        }
    }

    private void Finish()
    {
        var b = app.Baseline!;
        if (_mode == Mode.Ruler)
        {
            var cm = Gui.ParsePositive(_distance) ?? 15;
            var trial = new DpiCalibrationTrial(cm, _x, _y);
            if (trial.DisplacementCounts < 50)
            {
                _lastResult = L.T("移動量太小，這次不記錄。");
                _lastColor = Theme.Warn;
                return;
            }
            var dpi = trial.DisplacementCounts / (cm / SensitivityModel.CmPerInch);
            app.Db(db => db.InsertCalibration(new CalibrationEntry(app.Profile!.Id, "dpi_ruler", b.Dpi, _x, _y, DateTimeOffset.UtcNow)
            {
                DistanceCm = cm,
                RelativeError = dpi / b.Dpi - 1,
            }));
            app.Reload();
            _lastResult = L.F("這次：{0:0} DPI（{1:0} counts，方向 {2}°）", dpi, trial.DisplacementCounts, Gui.Signed(trial.AngleDeg, "0"));
            _lastColor = Theme.Text;
        }
        else
        {
            var actual = Math.Abs(SensitivityModel.CountsToDegrees(_x, b.Sens, Axis.Yaw));
            var theoryCm = SensitivityModel.DegreesToCm(_turnTarget, b.Dpi, b.Sens);
            var dev = actual - _turnTarget;
            app.Db(db => db.InsertCalibration(new CalibrationEntry(app.Profile!.Id, $"turn_{_turnTarget:0}", b.Dpi, _x, _y, DateTimeOffset.UtcNow)
            {
                Sens = b.Sens,
                DistanceCm = theoryCm,
                TheoreticalDeg = _turnTarget,
                ActualDeg = actual,
                DeviationDeg = dev,
                RelativeError = actual / _turnTarget - 1,
            }));
            app.Reload();
            _lastResult = L.F("移動 {0:0.0} cm → 實際轉了 {1:0.0}°（目標 {2:0}°，差 {3}°，{4}%）", theoryCm, actual, _turnTarget, Gui.Signed(dev, "0.0"), Gui.Signed((actual / _turnTarget - 1) * 100, "0.0"));
            _lastColor = Math.Abs(dev / _turnTarget) <= 0.03 ? Theme.Good : Theme.Warn;
        }
    }

    public void Draw()
    {
        switch (_mode)
        {
            case Mode.Menu: DrawMenu(); break;
            case Mode.Ruler: DrawRuler(); break;
            case Mode.Turn: DrawTurn(); break;
        }
    }

    private void DrawMenu()
    {
        var s = Gui.S;
        var x = 100 * s;
        var b = app.Baseline!;
        Gui.Text(L.T("校準"), x, 60 * s, Gui.Large, Theme.Text);
        if (Gui.Button(new Rectangle(AppHost.W - 300 * s, 55 * s, 200 * s, 56 * s), L.T("返回（Esc）")))
        {
            app.Go(new HomeScreen(app));
            return;
        }

        // DPI 尺量
        var y = 140 * s;
        var pw = 820 * s;
        Gui.Panel(new Rectangle(x, y, pw, 500 * s));
        var tx = x + 28 * s;
        var ty = y + 22 * s;
        Gui.Text(L.T("A. DPI 尺量（建議 3 次以上）"), tx, ty, Gui.Body, Theme.Cyan);
        ty += 46 * s;
        ty += Gui.Wrapped(L.T("把尺放在滑鼠墊上，移動的是「滑鼠本體」。對齊起點 → 按空白鍵 → 沿尺移動指定距離 → 按空白鍵。距離越長越準（建議 15–20 cm）。"),
            tx, ty, pw - 56 * s, Gui.Small, Theme.Muted) + 14 * s;
        Gui.Text(L.T("每次移動距離 (cm)"), tx, ty + 10 * s, Gui.Body, Theme.Text);
        Gui.NumberField("dist", new Rectangle(tx + 260 * s, ty, 160 * s, 50 * s), ref _distance, 5);
        if (Gui.Button(new Rectangle(tx + 450 * s, ty, 300 * s, 50 * s), L.T("開始尺量"), Gui.ParsePositive(_distance) is >= 3 and <= 60, true))
        {
            _mode = Mode.Ruler;
            _phase = Phase.Ready;
            _lastResult = null;
        }
        ty += 76 * s;
        var cal = app.DpiCalibration;
        var rulers = app.Calibrations.Count(c => c.Kind == "dpi_ruler");
        if (cal is { Estimates.Count: > 0 })
        {
            Gui.Text(L.F("最近 {0} 次：{1}", cal.Estimates.Count, string.Join(L.T("、"), cal.Estimates.Select(e => e.ToString("0", System.Globalization.CultureInfo.InvariantCulture)))), tx, ty, Gui.Body, Theme.Text);
            ty += 42 * s;
            var conf = cal.Confidence switch { CalibrationConfidence.High => L.T("高"), CalibrationConfidence.Medium => L.T("中"), _ => L.T("低") };
            Gui.Text(L.F("估計 {0:0} ± {1:0} DPI（與標示 {2:0} 差 {3}%），可信度 {4}", cal.MeanDpi, cal.StdDevDpi, b.Dpi, Gui.Signed((cal.DeviationFromDeclared ?? double.NaN) * 100, "0.0"), conf),
                tx, ty, Gui.Body, cal.Confidence == CalibrationConfidence.High ? Theme.Good : Theme.Warn);
            ty += 42 * s;
            var bigDeviation = cal.DeviationFromDeclared is { } dev && Math.Abs(dev) > 0.2;
            ty += Gui.Wrapped(bigDeviation
                    ? L.T("與標示值差超過 20%，很少見。請確認實際移動的距離和上面填的數字一致（例如欄位是 15 但實際移動了 20 cm）。若填錯了，請按下方按鈕作廢後重量。")
                    : cal.Confidence == CalibrationConfidence.High
                        ? L.T("DPI 與標示值有差異很常見，不影響找最佳靈敏度（遊戲與本工具讀取相同 counts），只影響 cm/360° 的換算。")
                        : L.T("各次結果差異偏大，請多量幾次（對齊尺的起點與終點，盡量走直線）。"),
                tx, ty, pw - 56 * s, Gui.Small, bigDeviation ? Theme.Warn : Theme.Muted) + 8 * s;
            if (Gui.Button(new Rectangle(tx, ty, 420 * s, 46 * s), L.T("作廢以上尺量紀錄，重新量"), true, false, Gui.Small))
            {
                var n = app.Db(db => db.ExcludeRulerCalibrations(app.Profile!.Id));
                Log.Info($"作廢 {n} 筆 DPI 尺量紀錄");
                app.Reload();
            }
        }
        else Gui.Text(rulers == 0 ? L.T("尚未量測") : "", tx, ty, Gui.Body, Theme.Muted);

        // 轉身
        var x2 = x + pw + 40 * s;
        var pw2 = AppHost.W - x2 - 100 * s;
        Gui.Panel(new Rectangle(x2, y, pw2, 500 * s));
        tx = x2 + 28 * s;
        ty = y + 22 * s;
        Gui.Text(L.T("B. 90° / 180° / 360° 轉身"), tx, ty, Gui.Body, Theme.Cyan);
        ty += 46 * s;
        ty += Gui.Wrapped(L.T("依標示 DPI 計算的理論距離移動滑鼠，看視角實際轉幾度——和在遊戲中驗證 cm/360° 的方法一樣。偏差主要來自 DPI 實際值與標示值不同。"),
            tx, ty, pw2 - 56 * s, Gui.Small, Theme.Muted) + 14 * s;
        foreach (var deg in new[] { 90.0, 180.0, 360.0 })
        {
            var cm = SensitivityModel.DegreesToCm(deg, b.Dpi, b.Sens);
            if (Gui.Button(new Rectangle(tx, ty, pw2 - 56 * s, 54 * s), L.F("{0:0}°：移動 {1:0.0} cm", deg, cm)))
            {
                _mode = Mode.Turn;
                _turnTarget = deg;
                _phase = Phase.Ready;
                _lastResult = null;
                app.Look.Reset();
            }
            ty += 66 * s;
        }
        foreach (var c in app.Calibrations.Where(c => c.Kind.StartsWith("turn_", StringComparison.Ordinal)).TakeLast(3).Reverse())
        {
            Gui.Text(L.F("{0:0}° → {1:0.0}°（{2}%）", c.TheoreticalDeg, c.ActualDeg, Gui.Signed((c.RelativeError ?? double.NaN) * 100, "0.0")), tx, ty, Gui.Small, Theme.Muted);
            ty += 30 * s;
        }

        Gui.Wrapped(L.T("校準資料全部保存。DPI 尺量的結果用於判定輸入品質與換算實際 cm/360°；轉身測試是給你直觀確認換算是否吻合。"),
            x, y + 530 * s, AppHost.W - 200 * s, Gui.Small, Theme.Muted);
    }

    private void DrawRuler()
    {
        var s = Gui.S;
        var cx = AppHost.W / 2f;
        var cm = Gui.ParsePositive(_distance) ?? 15;
        Gui.TextCentered(L.F("DPI 尺量：沿尺移動滑鼠「剛好 {0:0.#} cm」", cm), cx, 160 * s, Gui.Large, Theme.Text);
        Gui.TextCentered(L.T("（要改距離請按 Esc 回上一頁修改欄位；距離必須與實際移動一致）"), cx, 215 * s, Gui.Small, Theme.Muted);
        var (msg, color) = _phase switch
        {
            Phase.Ready => (L.T("對齊尺的起點，按空白鍵開始"), Theme.Cyan),
            Phase.Measuring => (L.T("移動中… 到終點後按空白鍵"), Theme.Warn),
            _ => (L.T("按空白鍵再量一次，Esc 返回"), Theme.Cyan),
        };
        Gui.TextCentered(msg, cx, 270 * s, Gui.Body, color);
        var disp = Math.Sqrt((double)_x * _x + (double)_y * _y);
        Gui.TextCentered($"{disp:0} counts", cx, AppHost.H / 2f - 40 * s, Gui.Huge, Theme.Text);
        if (_phase == Phase.Measuring && disp > 0)
            Gui.TextCentered(L.F("以標示 {0:0} DPI 約 {1:0.0} cm", app.Baseline!.Dpi, disp / app.Baseline.Dpi * SensitivityModel.CmPerInch), cx, AppHost.H / 2f + 50 * s, Gui.Body, Theme.Muted);
        if (_lastResult != null) Gui.TextCentered(_lastResult, cx, AppHost.H / 2f + 120 * s, Gui.Body, _lastColor);
        if (app.DpiCalibration is { Estimates.Count: > 0 } c)
            Gui.TextCentered(L.F("累計估計 {0:0} ± {1:0} DPI（{2} 次）", c.MeanDpi, c.StdDevDpi, c.Estimates.Count), cx, AppHost.H / 2f + 170 * s, Gui.Body, Theme.Muted);
        Gui.TextCentered(L.T("游標已鎖定在視窗內；Esc 返回"), cx, AppHost.H - 80 * s, Gui.Small, Theme.Muted);
    }

    private void DrawTurn()
    {
        var s = Gui.S;
        var b = app.Baseline!;
        var cam = Arena.Camera(app.Look);
        Raylib.BeginMode3D(cam);
        Arena.DrawWorld();
        // 目標方向（從開始時視角算起）放一個標記
        Arena.DrawTarget(_turnTarget % 360, 0, 1.0, Theme.Cyan);
        Raylib.EndMode3D();
        Arena.DrawDirectionLabels(cam, app.Look);
        Arena.DrawCrosshair(AppHost.W, AppHost.H);

        var cx = AppHost.W / 2f;
        var cm = SensitivityModel.DegreesToCm(_turnTarget, b.Dpi, b.Sens);
        Gui.TextCentered(L.F("{0:0}° 轉身：向右移動滑鼠 {1:0.0} cm", _turnTarget, cm), cx, 60 * s, Gui.Large, Theme.Text);
        var msg = _phase switch
        {
            Phase.Ready => L.T("對齊尺的起點，按空白鍵開始（視角會歸零）"),
            Phase.Measuring => L.T("沿尺向右移動到終點後按空白鍵（不要看畫面瞄準，以尺為準）"),
            _ => L.T("按空白鍵再測一次，Esc 返回"),
        };
        Gui.TextCentered(msg, cx, 120 * s, Gui.Body, _phase == Phase.Measuring ? Theme.Warn : Theme.Cyan);
        if (_phase != Phase.Ready)
        {
            var turned = SensitivityModel.CountsToDegrees(_x, b.Sens, Axis.Yaw);
            Gui.TextCentered(L.F("已轉 {0:0.0}°", turned), cx, AppHost.H - 200 * s, Gui.Huge, Theme.Text);
        }
        if (_lastResult != null) Gui.TextCentered(_lastResult, cx, AppHost.H - 110 * s, Gui.Body, _lastColor);
    }
}
