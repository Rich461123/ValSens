using System.Globalization;
using Raylib_cs;
using ValSens.App.Ui;
using ValSens.Core.Domain;
using ValSens.Core.Math;

namespace ValSens.App.Screens;

/// <summary>
/// 設定畫面。基準設定一旦儲存即永久不可修改（資料庫以 trigger 保護）；
/// 想換設定需建立新的設定檔，舊資料完整保留。
/// </summary>
internal sealed class SetupScreen : IScreen
{
    private static string[] GripNames => [L.T("未填"), L.T("Palm 趴握"), L.T("Claw 抓握"), L.T("Fingertip 指握"), L.T("混合")];
    private static string[] AimNames => [L.T("未填"), L.T("手腕為主"), L.T("手臂為主"), L.T("混合")];

    private readonly AppHost _app;
    private bool _editing;
    private string _name = "player", _dpi = "800", _sens = "0.35", _scoped = "1", _poll = "1000";
    private string _model = "", _pad = "", _usable = "", _habits = "";
    private int _grip, _aim;
    private string? _error;

    public SetupScreen(AppHost app)
    {
        _app = app;
        _editing = app.Baseline == null;
        if (app.Baseline is { } b)
        {
            // 新設定檔預填目前值
            _dpi = b.Dpi.ToString(CultureInfo.InvariantCulture);
            _sens = b.Sens.ToString(CultureInfo.InvariantCulture);
            _scoped = b.ScopedMultiplier.ToString(CultureInfo.InvariantCulture);
            _poll = b.PollingRateHz.ToString(CultureInfo.InvariantCulture);
            _name = app.Profile!.Name;
        }
        else if (double.IsFinite(app.RecentHz)) _poll = NearestStandardRate(app.RecentHz).ToString(CultureInfo.InvariantCulture);
    }

    public void Update()
    {
        if (Raylib.IsKeyPressed(KeyboardKey.Escape) && !Gui.AnyFieldFocused) _app.Go(new HomeScreen(_app));
    }

    public void Draw()
    {
        var s = Gui.S;
        var x = 100 * s;
        Gui.Text(_editing ? L.T("建立設定與基準") : L.T("目前的基準設定（已鎖定）"), x, 60 * s, Gui.Large, Theme.Text);
        if (Gui.Button(new Rectangle(AppHost.W - 300 * s, 55 * s, 200 * s, 56 * s), L.T("返回（Esc）")))
        {
            _app.Go(new HomeScreen(_app));
            return;
        }
        if (_editing) DrawEditor(x, 130 * s); else DrawLocked(x, 130 * s);
    }

    private void DrawLocked(float x, float y)
    {
        var s = Gui.S;
        var b = _app.Baseline!;
        var p = _app.Profile!;
        Gui.Panel(new Rectangle(x, y, 760 * s, 560 * s));
        var tx = x + 30 * s;
        var ty = y + 28 * s;
        void Row(string k, string v)
        {
            Gui.Label(k, tx, ty, 285 * s, Gui.Body, Theme.Muted);
            Gui.Text(v, tx + 300 * s, ty, Gui.Body, Theme.Text);
            ty += 44 * s;
        }
        Row(L.T("設定檔名稱"), p.Name);
        Row("DPI", $"{b.Dpi:0}");
        Row(L.T("遊戲靈敏度"), $"{b.Sens:0.###}");
        Row(L.T("開鏡靈敏度倍率"), $"{b.ScopedMultiplier:0.###}");
        Row(L.T("回報率"), $"{b.PollingRateHz} Hz");
        Row("eDPI", $"{b.Edpi:0.#}");
        Row("cm/360°", L.F("{0:0.00} cm（{1:0.00} in）", b.CmPer360, b.InchPer360));
        Row(L.T("每 count 角度"), $"{b.DegPerCountYaw:0.#####}°");
        Row(L.T("建立時間"), b.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        ty += 10 * s;
        Gui.Wrapped(L.T("基準設定是之後所有比較的對照組，儲存後永久不可修改。若你在遊戲中換了設定，請建立新的設定檔（舊資料會保留）。"),
            tx, ty, 700 * s, Gui.Small, Theme.Muted);

        if (Gui.Button(new Rectangle(x, y + 590 * s, 360 * s, 64 * s), L.T("建立新的設定檔")))
            _editing = true;
        DrawTable(x + 820 * s, y, b.Dpi, b.Sens);
    }

    private void DrawEditor(float x, float y)
    {
        var s = Gui.S;
        var lw = 300 * s;
        var fw = 300 * s;
        var fh = 50 * s;
        var gap = 62 * s;
        var ty = y;

        void Label(string text, bool required)
        {
            Gui.Label(text, x, ty + 10 * s, lw - 20 * s, Gui.Body, required ? Theme.Text : Theme.Muted);
        }

        Gui.Text(L.T("必填（請與遊戲內設定完全相同）"), x, ty, Gui.Body, Theme.Accent);
        ty += 46 * s;
        Label("DPI", true); Gui.NumberField("dpi", new Rectangle(x + lw, ty, fw, fh), ref _dpi); ty += gap;
        Label(L.T("遊戲靈敏度"), true); Gui.NumberField("sens", new Rectangle(x + lw, ty, fw, fh), ref _sens); ty += gap;
        Label(L.T("開鏡靈敏度倍率"), true); Gui.NumberField("scoped", new Rectangle(x + lw, ty, fw, fh), ref _scoped); ty += gap;
        Label(L.T("回報率 (Hz)"), true); Gui.NumberField("poll", new Rectangle(x + lw, ty, fw, fh), ref _poll); ty += gap;
        if (double.IsFinite(_app.RecentHz))
            Gui.Text(L.F("偵測到約 {0:0} Hz（快速移動滑鼠時最準）", _app.RecentHz), x + lw, ty - 10 * s, Gui.Small, Theme.Muted);
        ty += 24 * s;

        Gui.Text(L.T("選填（英數字；幫助之後解讀結果）"), x, ty, Gui.Body, Theme.Muted);
        ty += 46 * s;
        Label(L.T("名稱"), false); Gui.TextField("name", new Rectangle(x + lw, ty, fw, fh), ref _name); ty += gap;
        Label(L.T("滑鼠型號"), false); Gui.TextField("model", new Rectangle(x + lw, ty, fw, fh), ref _model); ty += gap;
        Label(L.T("滑鼠墊尺寸"), false); Gui.TextField("pad", new Rectangle(x + lw, ty, fw, fh), ref _pad); ty += gap;
        Label(L.T("可用左右距離 (cm)"), false); Gui.NumberField("usable", new Rectangle(x + lw, ty, fw, fh), ref _usable); ty += gap;
        Label(L.T("握法"), false); Gui.Cycle(new Rectangle(x + lw, ty, fw, fh), GripNames, ref _grip); ty += gap;
        Label(L.T("瞄準方式"), false); Gui.Cycle(new Rectangle(x + lw, ty, fw, fh), AimNames, ref _aim); ty += gap;
        Label(L.T("習慣備註"), false); Gui.TextField("habits", new Rectangle(x + lw, ty, fw, fh), ref _habits, 64); ty += gap;

        var dpi = Gui.ParsePositive(_dpi);
        var sens = Gui.ParsePositive(_sens);
        var scoped = Gui.ParsePositive(_scoped);
        var poll = Gui.ParsePositive(_poll);
        var ok = dpi is >= 50 and <= 64000 && sens is >= SensitivityModel.SensSoftMin and <= SensitivityModel.SensSoftMax
                 && scoped is > 0 and <= 10 && poll is >= 50 and <= 16000;

        // 右側：即時換算
        var rx = x + lw + fw + 80 * s;
        if (dpi is { } d && sens is { } sv && ok) DrawTable(rx, y, d, sv);
        else Gui.Text(L.T("輸入有效的 DPI 與靈敏度後顯示換算表"), rx, y, Gui.Body, Theme.Muted);

        if (dpi is { } d2 && sens is { } s2 && scoped is { } sc && poll is { } pr && ok)
        {
            var preview = new BaselineSettings(d2, s2, sc, (int)pr);
            var wy = y + 520 * s;
            foreach (var warn in preview.Warnings())
            {
                Gui.Wrapped(L.T("注意：") + warn, rx, wy, 700 * s, Gui.Small, Theme.Warn);
                wy += 34 * s;
            }
        }

        ty += 10 * s;
        if (_error != null) Gui.Text(_error, x, ty + 74 * s, Gui.Body, Theme.Bad);
        if (Gui.Button(new Rectangle(x, ty, 420 * s, 64 * s), L.T("儲存為永久基準"), ok, true))
            Save(dpi!.Value, sens!.Value, scoped!.Value, (int)poll!.Value);
        if (_app.Baseline != null && Gui.Button(new Rectangle(x + 440 * s, ty, 200 * s, 64 * s), L.T("取消")))
            _editing = false;
        if (!ok) Gui.Text(L.T("請確認必填欄位（靈敏度 0.01–10、回報率 50–16000）"), x, ty + 74 * s, Gui.Small, Theme.Muted);
    }

    private static void DrawTable(float x, float y, double dpi, double sens)
    {
        var s = Gui.S;
        Gui.Panel(new Rectangle(x, y, 720 * s, 490 * s));
        var tx = x + 26 * s;
        var ty = y + 22 * s;
        Gui.Text($"eDPI {SensitivityModel.Edpi(dpi, sens):0.#}   ·   {SensitivityModel.CmPer360(dpi, sens):0.00} cm/360°", tx, ty, Gui.Body, Theme.Cyan);
        ty += 50 * s;
        Gui.Text(L.T("靈敏度變化對照（同 DPI）"), tx, ty, Gui.Small, Theme.Muted);
        ty += 36 * s;
        string[] head = [L.T("倍率"), "Sens", "eDPI", "cm/360°", L.T("90° 需移動")];
        float[] col = [0, 110, 240, 380, 530];
        Gui.Header(head, [.. col.Select(c => tx + c * s)], tx + 680 * s, ty, Gui.Small, Theme.Muted);
        ty += 34 * s;
        foreach (var f in new[] { 0.70, 0.84, 1.0, 1.19, 1.41 })
        {
            var sv = SensitivityModel.RoundToGameStep(sens * f);
            var c = f == 1.0 ? Theme.Text : Theme.Muted;
            string[] cells =
            [
                $"×{f:0.00}", $"{sv:0.###}", $"{SensitivityModel.Edpi(dpi, sv):0}",
                $"{SensitivityModel.CmPer360(dpi, sv):0.0}", $"{SensitivityModel.DegreesToCm(90, dpi, sv):0.0} cm",
            ];
            for (var i = 0; i < cells.Length; i++) Gui.Text(cells[i], tx + col[i] * s, ty, Gui.Body, c);
            ty += 44 * s;
        }
        ty += 10 * s;
        Gui.Wrapped(L.F("VALORANT 每 count 轉 sens × 0.07°（社群量測值）。目前每 count = {0:0.#####}°。", SensitivityModel.DegPerCount(sens, Axis.Yaw)),
            tx, ty, 670 * s, Gui.Small, Theme.Muted);
    }

    private void Save(double dpi, double sens, double scoped, int poll)
    {
        try
        {
            var profile = new UserProfile
            {
                Name = string.IsNullOrWhiteSpace(_name) ? "player" : _name.Trim(),
                MouseModel = Blank(_model),
                MousepadSize = Blank(_pad),
                UsableDistanceCm = Gui.ParsePositive(_usable),
                ScreenWidth = AppHost.W,
                ScreenHeight = AppHost.H,
                AspectRatio = $"{AppHost.W}:{AppHost.H}",
                Grip = _grip switch { 1 => GripStyle.Palm, 2 => GripStyle.Claw, 3 => GripStyle.Fingertip, 4 => GripStyle.Hybrid, _ => null },
                AimStyle = _aim switch { 1 => AimStyle.Wrist, 2 => AimStyle.Arm, 3 => AimStyle.Hybrid, _ => null },
                AimHabits = Blank(_habits),
            };
            _app.Db(db =>
            {
                var id = db.InsertProfile(profile);
                db.InsertBaseline(id, new BaselineSettings(dpi, sens, scoped, poll));
            });
            _app.Reload();
            _editing = false;
            _error = null;
            Log.Info($"建立設定檔 {profile.Name}：DPI {dpi} sens {sens}");
        }
        catch (Exception ex) when (ex is ArgumentException or Microsoft.Data.Sqlite.SqliteException)
        {
            _error = L.T("儲存失敗：") + ex.Message;
            Log.Error("儲存設定失敗", ex);
        }
    }

    private static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static int NearestStandardRate(double hz)
    {
        int[] rates = [125, 250, 500, 1000, 2000, 4000, 8000];
        return rates.MinBy(r => Math.Abs(Math.Log(r / hz)));
    }
}
