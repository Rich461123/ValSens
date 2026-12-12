using Raylib_cs;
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
