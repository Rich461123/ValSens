namespace ValSens.Core.Testing;

/// <summary>
/// 人形目標的幾何（角度，相對頭部中心，20 m 外）。數值是近似一般角色站立時的比例，不是遊戲的實際 hitbox。
/// 頭部高度與眼睛同高（20 m 外的同層敵人，頭就在水平線上）。
/// </summary>
public static class Humanoid
{
    public const double HeadRadiusDeg = 0.35;
    public const double BodyHalfWidthDeg = 0.75;
    public const double BodyTopDeg = -0.6;
    public const double BodyBottomDeg = -4.2;

    public static bool OnHead(double dx, double dy) => dx * dx + dy * dy <= HeadRadiusDeg * HeadRadiusDeg;
    public static bool OnBody(double dx, double dy) => System.Math.Abs(dx) <= BodyHalfWidthDeg && dy is <= BodyTopDeg and >= BodyBottomDeg;
}

/// <summary>VALORANT 情境測試的目標序列。</summary>
public static class ScenarioPlans
{
    /// <summary>
    /// 一次 / 二次定位：人形目標（只算爆頭），6°–45°。同一題同時看「第一段是否直接停在頭上」（一次定位）
    /// 與「第一段落在身上後修到頭上花多少時間」（二次定位）。
    /// </summary>
    public static IReadOnlyList<TargetSpec> TwoStep(int seed) => TargetPlan.Create(seed, new TargetPlanOptions(
        [6, 12, 20, 30, 45], 4, [10, 25, 15], _ => Humanoid.HeadRadiusDeg, MaxElevationDeg: 1, ElevationFraction: 0.03));

    /// <summary>快速定位：頭部大小的目標，只出現一段時間（自適應），8°–35°。</summary>
    public static IReadOnlyList<TargetSpec> Speed(int seed) => TargetPlan.Create(seed, new TargetPlanOptions(
        [8, 15, 25, 35], 6, [12, 20, 30], _ => Humanoid.HeadRadiusDeg, MaxElevationDeg: 1, ElevationFraction: 0.03));
}

/// <summary>
/// 加權上下階梯（Kaernbach 1991）：命中 → 時間 ×0.94，失誤 → ×1.14，收斂在約 70% 命中率的時間門檻。
/// </summary>
public sealed class Staircase(double startMs = 900, double minMs = 250, double maxMs = 2500)
{
    public const double Down = 0.94, Up = 1.14;
    private readonly List<double> _history = [];

    public double CurrentMs { get; private set; } = startMs;
    public IReadOnlyList<double> History => _history;

    public void Update(bool hit)
    {
        _history.Add(CurrentMs);
        CurrentMs = System.Math.Clamp(CurrentMs * (hit ? Down : Up), minMs, maxMs);
    }

    /// <summary>門檻估計：後半段時間的幾何平均（前半段是從起點收斂的過程）。</summary>
    public static double Threshold(IReadOnlyList<double> windows)
    {
        if (windows.Count < 4) return double.NaN;
        var tail = windows.Skip(windows.Count / 2).ToList();
        return System.Math.Exp(tail.Average(System.Math.Log));
    }

    /// <summary>收斂的目標命中率：p·ln(Down) + (1-p)·ln(Up) = 0。</summary>
    public static double TargetHitRate => System.Math.Log(Up) / (System.Math.Log(Up) - System.Math.Log(Down));
}

/// <summary>預瞄的一題：牆角位置、敵人從哪一側探出、探出的偏移與速度。</summary>
public sealed record PreAimSpec(int Index, double CornerYaw, double HeadPitch, int PeekDir, double PeekOffsetDeg, double PeekSpeedDegPerSec, double PeekDurationMs, bool IsWarmup);

public static class PreAimPlan
{
    /// <summary>
    /// 牆角在 ±8°–35°；敵人從牆後往外探出（遠離牆的方向），出現時距牆邊 0.3°–1.2°，
    /// 以約 15°/s（20 m 外跑步橫移）移動 150–300 ms 後停下。頭高在水平線 ±0.4°（站立 / 稍有高低差）。
    /// </summary>
    public static IReadOnlyList<PreAimSpec> Create(int seed, int measured = 16, int warmup = 3)
    {
        var rng = new Random(seed);
        var list = new List<PreAimSpec>();
        for (var i = 0; i < warmup + measured; i++)
        {
            var side = i % 2 == 0 ? 1 : -1;
            if (rng.Next(4) == 0) side = -side;
            var corner = side * (8 + rng.NextDouble() * 27);
            // 牆在準心的反方向那一側時才合理：敵人從牆後往遠離牆的方向探出
            var peekDir = rng.Next(2) == 0 ? 1 : -1;
            list.Add(new PreAimSpec(i, corner, (rng.NextDouble() - 0.5) * 0.8, peekDir, 0.3 + rng.NextDouble() * 0.9,
                15, 150 + rng.NextDouble() * 150, i < warmup));
        }
        return list;
    }
}

/// <summary>多目標的一波：2 或 3 個人形目標的頭部位置（相對於出現時的視角，度）。</summary>
public sealed record MultiSpec(int Index, IReadOnlyList<(double Yaw, double Pitch)> Heads, bool IsWarmup)
{
    public int Count => Heads.Count;
}

public static class MultiPlan
{
    /// <summary>相鄰目標的水平間距（度）。20 m 外約 0.9–2.1 m：同一個點位、互相掩護的距離。</summary>
    public const double MinGapDeg = 2.5, MaxGapDeg = 6;
    /// <summary>最近的目標離準心的角度。</summary>
    public const double MinNearDeg = 5, MaxNearDeg = 15;

    /// <summary>
    /// 雙殺與三連殺各半、左右平衡。最近的目標在 5°–15°，其餘依序往外排，間距 2.5°–6°，
    /// 頭高在水平線 ±0.4°。這樣第一槍是中距離定位，之後是短距離的目標轉移。
    /// </summary>
    public static IReadOnlyList<MultiSpec> Create(int seed, int measured = 12, int warmup = 2)
    {
        var rng = new Random(seed);
        var counts = Enumerable.Range(0, measured).Select(i => i % 2 == 0 ? 2 : 3).OrderBy(_ => rng.Next()).ToList();
        var sides = Enumerable.Range(0, warmup + measured).Select(i => i % 2 == 0 ? 1 : -1).OrderBy(_ => rng.Next()).ToList();
        var list = new List<MultiSpec>();
        for (var i = 0; i < warmup + measured; i++)
        {
            var n = i < warmup ? 2 : counts[i - warmup];
            var yaw = MinNearDeg + rng.NextDouble() * (MaxNearDeg - MinNearDeg);
            var heads = new List<(double, double)>();
            for (var k = 0; k < n; k++)
            {
                if (k > 0) yaw += MinGapDeg + rng.NextDouble() * (MaxGapDeg - MinGapDeg);
                heads.Add((sides[i] * yaw, (rng.NextDouble() - 0.5) * 0.8));
            }
            list.Add(new MultiSpec(i, heads, i < warmup));
        }
        return list;
    }
}
