namespace ValSens.Core.Math;

/// <summary>描述統計與 bootstrap 信賴區間。所有隨機程序都使用固定種子，結果可重現。</summary>
public static class Statistics
{
    public static double Mean(IReadOnlyList<double> v) => v.Count == 0 ? double.NaN : v.Sum() / v.Count;

    /// <summary>樣本標準差（n - 1）。</summary>
    public static double StdDev(IReadOnlyList<double> v)
    {
        if (v.Count < 2) return v.Count == 1 ? 0 : double.NaN;
        var m = Mean(v);
        var ss = 0.0;
        foreach (var x in v) ss += (x - m) * (x - m);
        return System.Math.Sqrt(ss / (v.Count - 1));
    }

    /// <summary>百分位數（線性內插，p ∈ [0,1]）。</summary>
    public static double Percentile(IReadOnlyList<double> v, double p)
    {
        if (v.Count == 0) return double.NaN;
        var s = v.Order().ToArray();
        var idx = (s.Length - 1) * System.Math.Clamp(p, 0, 1);
        var lo = (int)System.Math.Floor(idx);
        var hi = (int)System.Math.Ceiling(idx);
        return s[lo] + (s[hi] - s[lo]) * (idx - lo);
    }

    public static double Median(IReadOnlyList<double> v) => Percentile(v, 0.5);

    /// <summary>截尾平均：去掉兩端各 trim 比例，降低單次異常值影響。</summary>
    public static double TrimmedMean(IReadOnlyList<double> v, double trim = 0.1)
    {
        if (v.Count == 0) return double.NaN;
        var s = v.Order().ToArray();
        var k = (int)System.Math.Floor(s.Length * trim);
        if (s.Length - 2 * k <= 0) return Median(v);
        return s.Skip(k).Take(s.Length - 2 * k).Average();
    }

    /// <summary>誤差描述統計。Mean 為系統性偏差（signed），StdDev 為隨機誤差，Rmse² = Mean² + 母體變異。</summary>
    public static ErrorSummary Summarize(IReadOnlyList<double> signedErrors)
    {
        var n = signedErrors.Count;
        if (n == 0) return ErrorSummary.Empty;
        var abs = signedErrors.Select(System.Math.Abs).ToArray();
        return new ErrorSummary(
            Count: n,
            Mean: Mean(signedErrors),
            MeanAbs: Mean(abs),
            StdDev: StdDev(signedErrors),
            Median: Median(signedErrors),
            MedianAbs: Median(abs),
            P90Abs: Percentile(abs, 0.9),
            MaxAbs: abs.Max(),
            Rmse: System.Math.Sqrt(signedErrors.Sum(e => e * e) / n));
    }

    /// <summary>百分位 bootstrap 信賴區間。</summary>
    public static ConfidenceInterval BootstrapCi(
        IReadOnlyList<double> sample, Func<IReadOnlyList<double>, double> statistic,
        double level = 0.95, int resamples = 2000, int seed = 12345)
    {
        if (sample.Count == 0) return new ConfidenceInterval(double.NaN, double.NaN, double.NaN, level);
        var rng = new Random(seed);
        var est = statistic(sample);
        var stats = new double[resamples];
        var buf = new double[sample.Count];
        for (var r = 0; r < resamples; r++)
        {
            for (var i = 0; i < buf.Length; i++) buf[i] = sample[rng.Next(sample.Count)];
            stats[r] = statistic(buf);
        }
        var alpha = (1 - level) / 2;
        return new ConfidenceInterval(est, Percentile(stats, alpha), Percentile(stats, 1 - alpha), level);
    }

    /// <summary>
    /// 兩組獨立樣本的差異（b - a）bootstrap 信賴區間。若區間包含 0，兩者差異不具統計意義，應顯示為「表現相近」。
    /// </summary>
    public static ConfidenceInterval BootstrapDifferenceCi(
        IReadOnlyList<double> a, IReadOnlyList<double> b, Func<IReadOnlyList<double>, double> statistic,
        double level = 0.95, int resamples = 2000, int seed = 12345)
    {
        if (a.Count == 0 || b.Count == 0) return new ConfidenceInterval(double.NaN, double.NaN, double.NaN, level);
        var rng = new Random(seed);
        var est = statistic(b) - statistic(a);
        var diffs = new double[resamples];
        var ba = new double[a.Count];
        var bb = new double[b.Count];
        for (var r = 0; r < resamples; r++)
        {
            for (var i = 0; i < ba.Length; i++) ba[i] = a[rng.Next(a.Count)];
            for (var i = 0; i < bb.Length; i++) bb[i] = b[rng.Next(b.Count)];
            diffs[r] = statistic(bb) - statistic(ba);
        }
        var alpha = (1 - level) / 2;
        return new ConfidenceInterval(est, Percentile(diffs, alpha), Percentile(diffs, 1 - alpha), level);
    }

    /// <summary>簡單線性迴歸 y = a + b·x，附標準誤。</summary>
    public static LinearFit LinearRegression(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        if (x.Count != y.Count) throw new ArgumentException("x 與 y 長度不同");
        var n = x.Count;
        if (n < 3) return new LinearFit(double.NaN, double.NaN, double.NaN, double.NaN, n);
        double mx = Mean(x), my = Mean(y), sxx = 0, sxy = 0;
        for (var i = 0; i < n; i++)
        {
            sxx += (x[i] - mx) * (x[i] - mx);
            sxy += (x[i] - mx) * (y[i] - my);
        }
        if (sxx == 0) return new LinearFit(my, double.NaN, double.NaN, double.NaN, n);
        var b = sxy / sxx;
        var a = my - b * mx;
        double sse = 0;
        for (var i = 0; i < n; i++) { var r = y[i] - (a + b * x[i]); sse += r * r; }
        var s2 = sse / (n - 2);
        var seB = System.Math.Sqrt(s2 / sxx);
        var seA = System.Math.Sqrt(s2 * (1.0 / n + mx * mx / sxx));
        return new LinearFit(a, b, seA, seB, n);
    }
}

public readonly record struct ErrorSummary(
    int Count, double Mean, double MeanAbs, double StdDev, double Median,
    double MedianAbs, double P90Abs, double MaxAbs, double Rmse)
{
    public static readonly ErrorSummary Empty = new(0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN);
}

public readonly record struct ConfidenceInterval(double Estimate, double Low, double High, double Level)
{
    public bool Contains(double v) => v >= Low && v <= High;
    public double Width => High - Low;
}

public readonly record struct LinearFit(double Intercept, double Slope, double InterceptSe, double SlopeSe, int N);
