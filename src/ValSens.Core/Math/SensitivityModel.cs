namespace ValSens.Core.Math;

/// <summary>
/// VALORANT 滑鼠轉向數學模型。所有計算都經過 <see cref="YawDegPerCount"/> 與 <see cref="PitchDegPerCount"/>，
/// 日後若驗證出係數不同只需修改此處。依據與限制見 docs/phase1-research.md §1。
/// 角度單位：度；距離單位：cm。
/// </summary>
public static class SensitivityModel
{
    /// <summary>sensitivity = 1 時每個 mouse count 的水平轉向角度（度）。社群量測值，非 Riot 官方文件。</summary>
    public const double YawDegPerCount = 0.07;

    /// <summary>垂直係數。假設與 yaw 相同，待驗證。</summary>
    public const double PitchDegPerCount = 0.07;

    public const double CmPerInch = 2.54;

    /// <summary>遊戲設定精度（小數點後三位）。</summary>
    public const double SensStep = 0.001;

    public const double SensSoftMin = 0.01;
    public const double SensSoftMax = 10;

    public static double Edpi(double dpi, double sens)
    {
        RequirePositive(dpi, nameof(dpi));
        RequirePositive(sens, nameof(sens));
        return dpi * sens;
    }

    /// <summary>單一 count 的轉向角度 = 遊戲內最小角度步進。</summary>
    public static double DegPerCount(double sens, Axis axis = Axis.Yaw)
    {
        RequirePositive(sens, nameof(sens));
        return sens * (axis == Axis.Pitch ? PitchDegPerCount : YawDegPerCount);
    }

    /// <summary>Angle = Counts × Sensitivity × 0.07°</summary>
    public static double CountsToDegrees(double counts, double sens, Axis axis = Axis.Yaw)
    {
        RequireFinite(counts, nameof(counts));
        return counts * DegPerCount(sens, axis);
    }

    public static double DegreesToCounts(double degrees, double sens, Axis axis = Axis.Yaw)
    {
        RequireFinite(degrees, nameof(degrees));
        return degrees / DegPerCount(sens, axis);
    }

    public static double CountsToCm(double counts, double dpi)
    {
        RequireFinite(counts, nameof(counts));
        RequirePositive(dpi, nameof(dpi));
        return counts / dpi * CmPerInch;
    }

    public static double CmToCounts(double cm, double dpi)
    {
        RequireFinite(cm, nameof(cm));
        RequirePositive(dpi, nameof(dpi));
        return cm / CmPerInch * dpi;
    }

    public static double CmToDegrees(double cm, double dpi, double sens, Axis axis = Axis.Yaw)
        => CountsToDegrees(CmToCounts(cm, dpi), sens, axis);

    public static double DegreesToCm(double degrees, double dpi, double sens, Axis axis = Axis.Yaw)
        => CountsToCm(DegreesToCounts(degrees, sens, axis), dpi);

    /// <summary>cm/360° = 360 × 2.54 / (DPI × Sensitivity × 0.07)</summary>
    public static double CmPer360(double dpi, double sens)
    {
        RequirePositive(dpi, nameof(dpi));
        RequirePositive(sens, nameof(sens));
        return 360 * CmPerInch / (dpi * sens * YawDegPerCount);
    }

    public static double InchPer360(double dpi, double sens) => CmPer360(dpi, sens) / CmPerInch;

    public static double SensForCmPer360(double dpi, double cmPer360)
    {
        RequirePositive(dpi, nameof(dpi));
        RequirePositive(cmPer360, nameof(cmPer360));
        return 360 * CmPerInch / (dpi * cmPer360 * YawDegPerCount);
    }

    /// <summary>模式 B：等 eDPI 換 DPI 時對應的 Sensitivity。</summary>
    public static double SensForEdpi(double dpi, double targetEdpi)
    {
        RequirePositive(dpi, nameof(dpi));
        RequirePositive(targetEdpi, nameof(targetEdpi));
        return targetEdpi / dpi;
    }

    /// <summary>B 相對 A 的轉向速度比例（以 eDPI 比較，可跨 DPI）。</summary>
    public static double SpeedRatio(MouseSetting a, MouseSetting b) => Edpi(b.Dpi, b.Sens) / Edpi(a.Dpi, a.Sens);

    /// <summary>四捨五入到遊戲可輸入的精度。</summary>
    public static double RoundToGameStep(double sens) => System.Math.Round(sens / SensStep) * SensStep;

    /// <summary>角度量化：目標角度與最接近的可達角度之差（模式 B 分析 DPI 解析度用）。</summary>
    public static Quantization Quantize(double degrees, double sens, Axis axis = Axis.Yaw)
    {
        var step = DegPerCount(sens, axis);
        var exact = degrees / step;
        var counts = (long)System.Math.Round(exact, MidpointRounding.AwayFromZero);
        var reachable = counts * step;
        return new Quantization(step, exact, counts, reachable, reachable - degrees);
    }

    internal static void RequirePositive(double v, string name)
    {
        if (!double.IsFinite(v) || v <= 0)
            throw new ArgumentOutOfRangeException(name, v, $"{name} 必須為正的有限數值");
    }

    internal static void RequireFinite(double v, string name)
    {
        if (!double.IsFinite(v))
            throw new ArgumentOutOfRangeException(name, v, $"{name} 必須為有限數值");
    }
}

public enum Axis { Yaw, Pitch }

public readonly record struct MouseSetting(double Dpi, double Sens)
{
    public double Edpi => SensitivityModel.Edpi(Dpi, Sens);
    public double CmPer360 => SensitivityModel.CmPer360(Dpi, Sens);
}

public readonly record struct Quantization(
    double StepDeg, double ExactCounts, long Counts, double ReachableDeg, double QuantizationErrorDeg);
