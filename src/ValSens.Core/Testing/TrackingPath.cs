namespace ValSens.Core.Testing;

/// <summary>追蹤目標的速度等級。</summary>
public enum TrackingLevel { Slow = 0, Medium = 1, Fast = 2 }

/// <summary>追蹤目標的運動參數。速度以度/秒計：VALORANT 跑步 5.4 m/s 在 10–20 公尺外約為 15–31°/s。</summary>
public sealed record TrackingOptions
{
    public double DurationMs { get; init; } = 8000;
    /// <summary>開始前目標靜止在準心上的時間。</summary>
    public double LeadInMs { get; init; } = 600;
    public double MinSpeed { get; init; } = 8;
    public double MaxSpeed { get; init; } = 30;
    public double MinSegmentMs { get; init; } = 250;
    public double MaxSegmentMs { get; init; } = 1000;
    /// <summary>每一段停下來（急停）的機率。</summary>
    public double StopProbability { get; init; } = 0.15;
    /// <summary>加減速時間：VALORANT 角色幾乎瞬間急停，這裡用短線性斜坡。</summary>
    public double RampMs { get; init; } = 60;
    /// <summary>目標離起點的最大水平偏移；接近時強制往回走。</summary>
    public double MaxOffsetDeg { get; init; } = 25;
    public double VerticalAmplitudeDeg { get; init; } = 1.5;
    public double VerticalPeriodMs { get; init; } = 2300;

    public static string Name(TrackingLevel l) => l switch { TrackingLevel.Slow => L.T("慢"), TrackingLevel.Medium => L.T("中"), _ => L.T("快") };

    /// <summary>
    /// 三種預設（跑步 5.4 m/s 對應的角速度：30 m ≈ 10°/s、20 m ≈ 15°/s、10 m ≈ 31°/s）：
    ///   慢 = 遠距離走位，換向間隔較長；中 = 中距離（預設）；快 = 近距離 ADAD，換向頻繁。
    /// </summary>
    public static TrackingOptions For(TrackingLevel level) => level switch
    {
        TrackingLevel.Slow => new TrackingOptions
        {
            MinSpeed = 4, MaxSpeed = 12, MinSegmentMs = 500, MaxSegmentMs = 1400, StopProbability = 0.15, RampMs = 120,
            MaxOffsetDeg = 18, VerticalAmplitudeDeg = 0.8,
        },
        TrackingLevel.Medium => new TrackingOptions
        {
            MinSpeed = 6, MaxSpeed = 18, MinSegmentMs = 400, MaxSegmentMs = 1200, StopProbability = 0.15, RampMs = 90,
            MaxOffsetDeg = 22, VerticalAmplitudeDeg = 1.2,
        },
        _ => new TrackingOptions(),
    };
}

/// <summary>
/// 追蹤目標的軌跡：類似 ADAD 左右移動，速度分段、隨機急停與換向，加上小幅垂直起伏。
/// 以 1 ms 格點預先計算，種子相同則軌跡完全相同。角度相對於 trial 開始時的目標位置。
/// </summary>
public sealed class TrackingPath
{
    public const double GridMs = 1;

    private readonly double[] _yaw;
    private readonly double[] _pitch;

    public double DurationMs => (_yaw.Length - 1) * GridMs;
    public double LeadInMs { get; }

    private TrackingPath(double[] yaw, double[] pitch, double leadInMs)
    {
        _yaw = yaw;
        _pitch = pitch;
        LeadInMs = leadInMs;
    }

    public static TrackingPath Generate(int seed, TrackingOptions? options = null)
    {
        var o = options ?? new TrackingOptions();
        var rng = new Random(seed);
        var n = (int)(o.DurationMs / GridMs) + 1;
        var yaw = new double[n];
        var pitch = new double[n];
        double y = 0, v = 0, targetV = 0;
        var dir = rng.Next(2) == 0 ? 1 : -1;
        var segEnd = o.LeadInMs;
        var accel = o.MaxSpeed / o.RampMs; // 度/秒/毫秒
        for (var i = 0; i < n; i++)
        {
            var t = i * GridMs;
            if (t >= segEnd)
            {
                // 新的一段
                if (rng.NextDouble() < o.StopProbability) targetV = 0;
                else
                {
                    dir = -dir;
                    if (System.Math.Abs(y) > 0.6 * o.MaxOffsetDeg) dir = y > 0 ? -1 : 1; // 太遠：往回走
                    targetV = dir * (o.MinSpeed + rng.NextDouble() * (o.MaxSpeed - o.MinSpeed));
                }
                segEnd = t + o.MinSegmentMs + rng.NextDouble() * (o.MaxSegmentMs - o.MinSegmentMs);
            }
            if (System.Math.Abs(y) > o.MaxOffsetDeg && System.Math.Sign(targetV) == System.Math.Sign(y)) targetV = -targetV;
            var dv = targetV - v;
            var maxDv = accel * GridMs;
            v += System.Math.Clamp(dv, -maxDv, maxDv);
            yaw[i] = y;
            pitch[i] = t < o.LeadInMs ? 0 : o.VerticalAmplitudeDeg * System.Math.Sin(2 * System.Math.PI * (t - o.LeadInMs) / o.VerticalPeriodMs);
            y += v * GridMs / 1000;
        }
        return new TrackingPath(yaw, pitch, o.LeadInMs);
    }

    /// <summary>由保存的取樣還原（線性內插到 1 ms 格點）。</summary>
    /// <summary>左右鏡像（yaw 取負）：難度完全相同，但看起來是不同的路線，避免背下軌跡。</summary>
    public TrackingPath Mirrored() => new([.. _yaw.Select(v => -v)], [.. _pitch], LeadInMs);

    public static TrackingPath FromSamples(IReadOnlyList<(double Ms, double Yaw, double Pitch)> samples, double leadInMs)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(samples.Count, 2);
        var n = (int)(samples[^1].Ms / GridMs) + 1;
        var yaw = new double[n];
        var pitch = new double[n];
        var j = 0;
        for (var i = 0; i < n; i++)
        {
            var t = i * GridMs;
            while (j < samples.Count - 2 && samples[j + 1].Ms < t) j++;
            var (t0, y0, p0) = samples[j];
            var (t1, y1, p1) = samples[j + 1];
            var f = t1 > t0 ? System.Math.Clamp((t - t0) / (t1 - t0), 0, 1) : 0;
            yaw[i] = y0 + (y1 - y0) * f;
            pitch[i] = p0 + (p1 - p0) * f;
        }
        return new TrackingPath(yaw, pitch, leadInMs);
    }

    /// <summary>時間（毫秒，相對 trial 開始）→ 目標位置（線性內插，超出範圍則取端點）。</summary>
    public (double Yaw, double Pitch) At(double ms)
    {
        var x = System.Math.Clamp(ms / GridMs, 0, _yaw.Length - 1);
        var i = (int)x;
        if (i >= _yaw.Length - 1) return (_yaw[^1], _pitch[^1]);
        var f = x - i;
        return (_yaw[i] + (_yaw[i + 1] - _yaw[i]) * f, _pitch[i] + (_pitch[i + 1] - _pitch[i]) * f);
    }

    /// <summary>取樣（保存到資料庫用）。預設 1 ms 與內部格點一致，還原後完全相同。</summary>
    public IEnumerable<(double Ms, double Yaw, double Pitch)> Samples(double stepMs = 1)
    {
        var n = (int)System.Math.Floor(DurationMs / stepMs + 1e-9);
        for (var i = 0; i <= n; i++)
        {
            var t = i * stepMs;
            var (y, p) = At(t);
            yield return (t, y, p);
        }
    }

    /// <summary>目標水平速度（度/秒，中央差分）。</summary>
    public double YawVelocity(double ms, double halfWindowMs = 5)
    {
        var a = System.Math.Max(0, ms - halfWindowMs);
        var b = System.Math.Min(DurationMs, ms + halfWindowMs);
        return b > a ? (At(b).Yaw - At(a).Yaw) / ((b - a) / 1000) : 0;
    }
}
