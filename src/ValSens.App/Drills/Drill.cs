using Raylib_cs;
using ValSens.App.Ui;
using ValSens.App.World;

namespace ValSens.App.Drills;

/// <summary>
/// 測驗元件的執行環境。測驗本身不建立 session / block，由外層（單一模組畫面或最佳化流程）提供，
/// 因此兩者使用完全相同的判定與分析邏輯。
/// </summary>
internal sealed class DrillContext(AppHost app, double dpi, double sens, int pollingHz, long sessionId, long blockId, int seed)
{
    public AppHost App { get; } = app;
    public double Dpi { get; } = dpi;
    public double Sens { get; } = sens;
    public int PollingHz { get; } = pollingHz;
    public long SessionId { get; } = sessionId;
    public long BlockId { get; } = blockId;
    public int Seed { get; } = seed;
}

/// <summary>一種測驗（靜態目標或追蹤）。外層負責輸入焦點、暫停與 HUD。</summary>
internal abstract class Drill(DrillContext ctx)
{
    protected DrillContext Ctx { get; } = ctx;
    protected AppHost App => Ctx.App;

    public abstract string Module { get; }
    public abstract int MeasuredDone { get; }
    public abstract int MeasuredTotal { get; }
    public bool Finished { get; protected set; }
    public abstract string Summary { get; }

    public abstract void Start(long now);
    public abstract void Update(long now);
    public abstract void Draw(Camera3D cam);
    /// <summary>暫停或中止：進行中的項目標記無效並保存，恢復後重測。</summary>
    public abstract void Interrupt(string reason);
    public abstract void Resume(long now);

    // 自動測試（--smoke）用
    public abstract (double Yaw, double Pitch)? AimPoint { get; }
    public abstract bool WantsClick { get; }
    public abstract int Token { get; }

    // ------------------------------------------------------------ 回到起點
    // 視角不會自動跳回：自動跳回會讓滑鼠在墊子上的位置與視角脫鉤（遊戲中做不到）。
    // 設定開啟時，每題結束後畫出起點（正前方 0°，取最近的整圈），使用者自己把準心移回去，回到起點才出下一題。

    /// <summary>準心離起點多近算回到起點（度）。</summary>
    public const double HomeToleranceDeg = 2;

    /// <summary>目前是否要求回到起點（下一題出現前）。</summary>
    public bool NeedHome { get; private set; }

    /// <summary>要求使用者把準心移回起點（設定「每題後移回起點」關閉時不要求）。</summary>
    public void RequireHome() => NeedHome = AppSettings.Current.ResetViewAfterTrial;

    /// <summary>下一題已開始：不再要求。</summary>
    protected void ClearHome() => NeedHome = false;

    /// <summary>離目前視角最近的起點方向（yaw 為 360° 的整數倍）。</summary>
    public static double HomeYaw(double yaw) => Math.Round(yaw / 360) * 360;

    public bool AtHome => Core.Math.Projection.AngularDistance(App.Look.Yaw, App.Look.Pitch, HomeYaw(App.Look.Yaw), 0) <= HomeToleranceDeg;
    /// <summary>可以開始下一題（不需要回起點，或已經在起點）。</summary>
    protected bool HomeReady => !NeedHome || AtHome;
    public bool ReturningHome => NeedHome && !AtHome;

    /// <summary>自動測試：回起點時瞄準起點、不點擊。</summary>
    public (double Yaw, double Pitch)? SmokeAim => ReturningHome ? (HomeYaw(App.Look.Yaw), 0) : AimPoint;
    public bool SmokeClick => !ReturningHome && WantsClick;

    /// <summary>畫出起點：在畫面內畫一圈（到位變綠），在畫面外畫邊緣箭頭，並提示移回起點。</summary>
    protected void DrawHomeGuide(Camera3D cam)
    {
        if (!NeedHome) return;
        var hy = HomeYaw(App.Look.Yaw);
        var ok = AtHome;
        var color = ok ? Theme.Good : Theme.Cyan;
        var sp = Arena.ToScreen(cam, App.Look, hy, 0);
        if (sp is { } p && p.X >= 0 && p.X <= AppHost.W && p.Y >= 0 && p.Y <= AppHost.H)
        {
            var r = Math.Max(8 * Gui.S, (float)Arena.AngleToPixels(HomeToleranceDeg, AppHost.H));
            Raylib.DrawRing(p, r - 2.5f * Gui.S, r, 0, 360, 64, color);
            Raylib.DrawCircleV(p, 2.5f * Gui.S, color);
            Gui.TextCentered(L.T("起點"), p.X, p.Y - r - 34 * Gui.S, Gui.Small, color);
        }
        else Arena.DrawOffscreenArrow(AppHost.W, AppHost.H, NormalizeDeg(hy - App.Look.Yaw), color);
        if (!ok) Gui.TextCentered(L.T("請把準心移回起點（青色圓圈；在畫面外時跟著箭頭）"), AppHost.W / 2f, AppHost.H * 0.56f, Gui.Body, Theme.Cyan);
    }

    /// <summary>目標不在畫面內時畫邊緣箭頭。</summary>
    protected void ArrowIfOffscreen(Camera3D cam, double yaw, double pitch)
    {
        var sp = Arena.ToScreen(cam, App.Look, yaw, pitch);
        if (sp is not { } p || p.X < 0 || p.X > AppHost.W || p.Y < 0 || p.Y > AppHost.H)
            Arena.DrawOffscreenArrow(AppHost.W, AppHost.H, NormalizeDeg(yaw - App.Look.Yaw));
    }

    public static double NormalizeDeg(double d)
    {
        d %= 360;
        if (d > 180) d -= 360;
        if (d < -180) d += 360;
        return d;
    }
}
