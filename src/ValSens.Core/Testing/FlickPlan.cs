namespace ValSens.Core.Testing;

/// <summary>單一靜態目標。TargetYaw / TargetPitch 為相對於 trial 開始時視角的角度（度），兩者的合成距離 = AngleDeg。</summary>
public sealed record TargetSpec(int Index, double AngleDeg, double TargetYaw, double TargetPitch, double RadiusDeg, bool IsWarmup);

/// <summary>目標方向的分布。</summary>
public enum DirectionMode
{
    /// <summary>以水平為主（左右平衡），垂直分量不超過角度的一定比例。甩槍、精準用。</summary>
    Horizontal,
    /// <summary>360° 任意方向（分層平均）。微調用：實戰中的小修正可能朝任何方向。</summary>
    Any,
}

public sealed record TargetPlanOptions(
    IReadOnlyList<double> Angles,
    int Repetitions,
    IReadOnlyList<double> WarmupAngles,
    Func<double, double> Radius,
    DirectionMode Direction = DirectionMode.Horizontal,
    double MaxElevationDeg = 8,
    double ElevationFraction = 0.25);

/// <summary>
/// 靜態目標序列產生器。以種子產生，同一種子永遠得到相同序列，
/// 讓不同 sensitivity 的測試條件完全一致（Phase 5 比較用）。
/// </summary>
public static class TargetPlan
{
    public static IReadOnlyList<TargetSpec> Create(int seed, TargetPlanOptions o)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(o.Repetitions);
        var rng = new Random(seed);

        var measured = new List<(double Angle, double Dir)>();
        foreach (var a in o.Angles)
        {
            if (o.Direction == DirectionMode.Horizontal)
            {
                // 方向平衡：每個角度左右各半，奇數次時多出的方向隨機
                var dirs = new List<double>();
                for (var r = 0; r < o.Repetitions; r++) dirs.Add(r % 2 == 0 ? 1 : -1);
                if (o.Repetitions % 2 == 1 && rng.Next(2) == 0) dirs[^1] = -dirs[^1];
                measured.AddRange(dirs.Select(d => (a, d)));
            }
            else
            {
                // 方向角分層：把 360° 等分成 Repetitions 份，每份內隨機
                var offset = rng.NextDouble();
                for (var r = 0; r < o.Repetitions; r++)
                    measured.Add((a, 2 * System.Math.PI * (r + (offset + rng.NextDouble()) / 2) / o.Repetitions));
            }
        }
        Shuffle(measured, rng);

        var list = new List<TargetSpec>();
        foreach (var w in o.WarmupAngles)
        {
            var dir = o.Direction == DirectionMode.Horizontal ? (rng.Next(2) == 0 ? 1 : -1) : rng.NextDouble() * 2 * System.Math.PI;
            list.Add(Make(list.Count, w, dir, true, o, rng));
        }
        foreach (var (a, d) in measured) list.Add(Make(list.Count, a, d, false, o, rng));
        return list;
    }

    private static TargetSpec Make(int index, double angle, double dir, bool warmup, TargetPlanOptions o, Random rng)
    {
        double yaw, pitch;
        if (o.Direction == DirectionMode.Horizontal)
        {
            var maxPitch = System.Math.Min(o.MaxElevationDeg, o.ElevationFraction * angle);
            pitch = (rng.NextDouble() * 2 - 1) * maxPitch;
            yaw = dir * System.Math.Sqrt(angle * angle - pitch * pitch);
        }
        else
        {
            yaw = angle * System.Math.Cos(dir);
            pitch = angle * System.Math.Sin(dir);
        }
        return new TargetSpec(index, angle, yaw, pitch, o.Radius(angle), warmup);
    }

    private static void Shuffle<T>(List<T> list, Random rng)
    {
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}

/// <summary>甩槍：prompt 規格的九種角度。</summary>
public static class FlickPlan
{
    public static readonly IReadOnlyList<double> StandardAngles = [3, 5, 10, 15, 20, 30, 45, 60, 90];
    public static readonly IReadOnlyList<double> WarmupAngles = [10, 20, 30];

    /// <summary>
    /// 目標半徑（度）。0.75° 半徑 ≈ 1.5° 直徑，約為 VALORANT 中 15–20 公尺外頭部到上半身之間的視角大小。
    /// 誤差以角度計算，與目標大小無關；目標大小只影響命中判定與 over/under 容許範圍。
    /// </summary>
    public const double DefaultRadiusDeg = 0.75;

    public const double MaxElevationDeg = 8;

    public static IReadOnlyList<TargetSpec> Create(int seed, int repetitions = 3, int warmup = 3, double radiusDeg = DefaultRadiusDeg)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(warmup);
        return TargetPlan.Create(seed, new TargetPlanOptions(StandardAngles, repetitions,
            Enumerable.Range(0, warmup).Select(i => WarmupAngles[i % WarmupAngles.Count]).ToList(), _ => radiusDeg));
    }
}

/// <summary>微調：prompt 規格的六種小角度，方向不限。</summary>
public static class MicroPlan
{
    public static readonly IReadOnlyList<double> StandardAngles = [0.2, 0.5, 1, 1.5, 2, 3];

    /// <summary>目標半徑隨角度縮放（0.3 × 角度，介於 0.06°–0.3°），讓每種角度的修正難度相近。</summary>
    public static double RadiusFor(double angle) => System.Math.Clamp(0.3 * angle, 0.06, 0.3);

    public static IReadOnlyList<TargetSpec> Create(int seed, int repetitions = 4) =>
        TargetPlan.Create(seed, new TargetPlanOptions(StandardAngles, repetitions, [1, 2, 3], RadiusFor, DirectionMode.Any));
}

/// <summary>精準：中距離、小目標，準確優先。</summary>
public static class PrecisionPlan
{
    public static readonly IReadOnlyList<double> StandardAngles = [4, 6, 8, 10, 12];
    public const double RadiusDeg = 0.25;

    public static IReadOnlyList<TargetSpec> Create(int seed, int repetitions = 4) =>
        TargetPlan.Create(seed, new TargetPlanOptions(StandardAngles, repetitions, [6, 10], _ => RadiusDeg));
}

/// <summary>上下限檢查的轉身：120°–180°，左右各半，幾乎沒有高低差。目標放大（1°），重點是轉身距離不是準度。</summary>
public static class TurnPlan
{
    public static readonly IReadOnlyList<double> StandardAngles = [120, 135, 150, 165, 180];
    public const double RadiusDeg = 1.0;

    public static IReadOnlyList<TargetSpec> Create(int seed, int repetitions = 2) =>
        TargetPlan.Create(seed, new TargetPlanOptions(StandardAngles, repetitions, [100], _ => RadiusDeg, MaxElevationDeg: 1, ElevationFraction: 0.01));
}

/// <summary>上下限檢查的持槍穩定度：每題保持 2.5–3.5 秒（隨機，避免預判變綠的時間）。</summary>
public static class HoldPlan
{
    public const int Measured = 6;
    public const int Warmup = 1;

    public static IReadOnlyList<(double HoldMs, bool IsWarmup)> Create(int seed)
    {
        var rng = new Random(seed);
        return Enumerable.Range(0, Warmup + Measured).Select(i => (2500 + rng.NextDouble() * 1000, i < Warmup)).ToList();
    }
}
