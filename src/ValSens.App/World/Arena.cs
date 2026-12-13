using ValSens.Core.Testing;
using System.Numerics;
using Raylib_cs;
using ValSens.App.Ui;
using ValSens.Core.Math;

namespace ValSens.App.World;

/// <summary>
/// 3D 測試場景：地板網格與一圈柱子（每 15° 一根）提供轉向的空間參考。
/// 相機使用 VALORANT 的 FOV：16:9 下水平 103°（垂直 70.53°，其他比例維持垂直 FOV）。
/// </summary>
internal static class Arena
{
    public static readonly Vector3 Eye = new(0, 1.6f, 0);
    public const float TargetDistance = 20f;
    /// <summary>目標中心的最低高度（度）。地面在 -atan(1.6 / 20) ≈ -4.57°，留目標半徑與餘裕。</summary>
    public const double MinTargetPitchDeg = -3.0;
    private const float PillarRing = 34f;

    /// <summary>畫面放大倍數（開鏡測試時 &gt; 1）。由 TestScreenBase 在每一幀設定，畫完後恢復為 1。</summary>
    public static double Zoom { get; set; } = 1;

    /// <summary>目前的垂直 FOV（考慮開鏡放大）。</summary>
    public static double Vfov => Zoom == 1 ? Projection.ValorantVfov : Core.Analysis.ScopedModel.ZoomedVfov(Projection.ValorantVfov, Zoom);

    public static Camera3D Camera(Look look) => new()
    {
        Position = Eye,
        Target = Eye + look.Forward,
        Up = Vector3.UnitY,
        FovY = (float)Vfov,
        Projection = CameraProjection.Perspective,
    };

    /// <summary>目前螢幕的水平 FOV（垂直 FOV 固定時，隨長寬比變化）。</summary>
    public static double HorizontalFov(int w, int h) => Projection.HorizontalFov(Projection.ValorantVfov, (double)w / h);

    public static void DrawWorld()
    {
        Raylib.DrawPlane(new Vector3(0, 0, 0), new Vector2(120, 120), new Color(20, 30, 40, 255));
        Raylib.DrawGrid(60, 2f);
        for (var i = 0; i < 24; i++)
        {
            var a = i * 15.0;
            var d = Look.Direction(a, 0) * PillarRing;
            // 柱子一律冷色系，避免和目標（預設紅色）混在一起；每 90° 一根較亮，0° 起點在頂端加一圈金色
            var major = i % 6 == 0;
            var c = i == 0 ? new Color(78, 104, 130, 255) : major ? new Color(60, 80, 100, 255) : (i % 2 == 0 ? new Color(46, 62, 78, 255) : new Color(38, 52, 66, 255));
            Raylib.DrawCube(new Vector3(d.X, 3f, d.Z), 1.6f, 6f, 1.6f, c);
            if (i == 0) Raylib.DrawCube(new Vector3(d.X, 6.25f, d.Z), 1.7f, 0.5f, 1.7f, new Color(200, 160, 60, 255));
        }
    }

    /// <summary>在絕對 yaw / pitch 方向、指定角半徑處畫目標球。</summary>
    public static void DrawTarget(double yaw, double pitch, double radiusDeg, Color color)
    {
        var center = Eye + Look.Direction(yaw, pitch) * TargetDistance;
        var r = (float)(TargetDistance * Math.Tan(radiusDeg * Math.PI / 180));
        Raylib.DrawSphereEx(center, r, 16, 24, color);
    }

    /// <summary>在世界方向畫小標記（點擊落點等）。</summary>
/// <summary>人形目標：頭部球 + 身體（膠囊），位置以頭部中心的 yaw / pitch 表示。幾何見 <see cref="Humanoid"/>。</summary>
    public static void DrawHumanoid(double yaw, double pitch, Color color)
    {
        static float M(double deg) => (float)(TargetDistance * Math.Tan(deg * Math.PI / 180));
        var head = Eye + Look.Direction(yaw, pitch) * TargetDistance;
        // 身體用偏灰的暗色，讓頭部（真正的目標）更醒目
        var body = new Color((byte)(color.R * 0.35f + 60), (byte)(color.G * 0.35f + 62), (byte)(color.B * 0.35f + 70), color.A);
        var top = head + new Vector3(0, M(Humanoid.BodyTopDeg) + M(Humanoid.BodyHalfWidthDeg) * 0.6f, 0);
        var bottom = head + new Vector3(0, M(Humanoid.BodyBottomDeg) + M(Humanoid.BodyHalfWidthDeg) * 0.6f, 0);
        Raylib.DrawCapsule(top, bottom, M(Humanoid.BodyHalfWidthDeg) * 0.6f, 8, 8, body);
        Raylib.DrawSphereEx(head, M(Humanoid.HeadRadiusDeg), 12, 16, color);
    }

        public static void DrawMarker(double yaw, double pitch, Color color, float radiusDeg = 0.12f)
    {
        var p = Eye + Look.Direction(yaw, pitch) * (TargetDistance - 0.5f);
        Raylib.DrawSphereEx(p, (float)((TargetDistance - 0.5f) * Math.Tan(radiusDeg * Math.PI / 180)), 8, 12, color);
    }

    /// <summary>世界方向 → 螢幕座標；在相機後方時回傳 null。</summary>
    public static Vector2? ToScreen(Camera3D cam, Look look, double yaw, double pitch)
    {
        var dir = Look.Direction(yaw, pitch);
        if (Vector3.Dot(dir, look.Forward) <= 0.05f) return null;
        return Raylib.GetWorldToScreen(Eye + dir * TargetDistance, cam);
    }

    /// <summary>準心正中央附近一個角度對應的像素數（垂直 FOV 固定）。</summary>
    public static double AngleToPixels(double deg, int screenHeight)
        => screenHeight / 2.0 / Math.Tan(Vfov / 2 * Math.PI / 180) * Math.Tan(deg * Math.PI / 180);

    /// <summary>開鏡遮罩：圓形視野以外塗黑，加上細十字線。</summary>
    public static void DrawScopeOverlay(int w, int h)
    {
        var c = new Vector2(w / 2f, h / 2f);
        var r = h * 0.47f;
        Raylib.DrawRing(c, r, Math.Max(w, h), 0, 360, 96, Color.Black);
        Raylib.DrawRingLines(c, r, r, 0, 360, 96, new Color(60, 60, 60, 255));
        var line = new Color(0, 0, 0, 200);
        Raylib.DrawLineEx(new Vector2(c.X - r, c.Y), new Vector2(c.X - 14, c.Y), 1.5f, line);
        Raylib.DrawLineEx(new Vector2(c.X + 14, c.Y), new Vector2(c.X + r, c.Y), 1.5f, line);
        Raylib.DrawLineEx(new Vector2(c.X, c.Y - r), new Vector2(c.X, c.Y - 14), 1.5f, line);
        Raylib.DrawLineEx(new Vector2(c.X, c.Y + 14), new Vector2(c.X, c.Y + r), 1.5f, line);
    }

    /// <summary>
    /// 依使用者設定畫準心。像素以 1080p 為基準等比例縮放。
    /// hollowCenter：微調 / 精準的小目標會被實心圓點蓋住，此時圓點改畫成空心圈。
    /// </summary>
    public static void DrawCrosshair(int w, int h, bool hollowCenter = false) => DrawCrosshair(w, h, AppSettings.Current.Crosshair, hollowCenter);

    public static void DrawCrosshair(int w, int h, CrosshairSettings x, bool hollowCenter = false, Vector2? at = null)
    {
        var c = at ?? new Vector2(w / 2f, h / 2f);
        var k = h / 1080f;
        var (r, g, b) = CrosshairSettings.Colors[x.ColorIndex];
        var color = new Color(r, g, b, (byte)255);
        var outline = new Color(0, 0, 0, 220);
        var th = Math.Max(1f, x.Thickness * k);
        var len = x.Length * k;
        var gap = x.Style == CrosshairStyle.SolidCross ? 0 : x.Gap * k;
        void Seg(Vector2 a, Vector2 e)
        {
            if (x.Outline)
            {
                var dir = Vector2.Normalize(e - a);
                Raylib.DrawLineEx(a - dir, e + dir, th + 2 * Math.Max(1, k), outline);
            }
            Raylib.DrawLineEx(a, e, th, color);
        }
        if (x.Style != CrosshairStyle.Dot)
        {
            Seg(c + new Vector2(gap, 0), c + new Vector2(gap + len, 0));
            Seg(c - new Vector2(gap, 0), c - new Vector2(gap + len, 0));
            Seg(c + new Vector2(0, gap), c + new Vector2(0, gap + len));
            Seg(c - new Vector2(0, gap), c - new Vector2(0, gap + len));
        }
        if (x.Style is CrosshairStyle.Dot or CrosshairStyle.CrossDot)
        {
            var rad = Math.Max(1f, x.DotSize * k);
            if (hollowCenter)
            {
                Raylib.DrawRing(c, rad + 1.5f * k, rad + 1.5f * k + Math.Max(1f, k), 0, 360, 24, color);
            }
            else
            {
                if (x.Outline) Raylib.DrawCircleV(c, rad + Math.Max(1, k), outline);
                Raylib.DrawCircleV(c, rad, color);
            }
        }
    }

    /// <summary>主要方向柱子的角度標籤（0° 起點、90° 右、180° 後、270°（-90°）左）。</summary>
    public static void DrawDirectionLabels(Camera3D cam, Look look)
    {
        (double Yaw, string Text)[] labels = [(0, L.T("0° 起點")), (90, L.T("90° 右")), (180, L.T("180° 後")), (270, L.T("270° 左（-90°）")), (45, "45°"), (135, "135°"), (225, "225°"), (315, "315°")];
        foreach (var (yaw, text) in labels)
        {
            var dir = Look.Direction(yaw, 0);
            if (Vector3.Dot(dir, look.Forward) <= 0.1f) continue;
            var top = new Vector3(dir.X * PillarRing, 6.6f, dir.Z * PillarRing);
            var p = Raylib.GetWorldToScreen(top, cam);
            if (p.X < -200 || p.X > AppHost.W + 200) continue;
            var major = yaw % 90 == 0;
            Gui.AuditPaused = true;
            Gui.TextCentered(text, p.X, p.Y - (major ? 44 : 34) * Gui.S, major ? Gui.Body : Gui.Small, major ? Theme.Warn : Theme.Muted);
            Gui.AuditPaused = false;
        }
    }

    /// <summary>目標不在畫面內時，在左右邊緣畫方向箭頭。</summary>
    public static void DrawOffscreenArrow(int w, int h, double relativeYaw, Color? color = null)
    {
        var c = color ?? Theme.Target;
        var right = relativeYaw > 0;
        var x = right ? w - 60 * Gui.S : 60 * Gui.S;
        var y = h / 2f;
        var s = 26 * Gui.S;
        var tip = new Vector2(x + (right ? s : -s), y);
        var a = new Vector2(x, y - s);
        var b = new Vector2(x, y + s);
        // raylib 只畫逆時針三角形；兩種順序都畫，必有一個可見
        Raylib.DrawTriangle(a, b, tip, c);
        Raylib.DrawTriangle(a, tip, b, c);
    }
}
