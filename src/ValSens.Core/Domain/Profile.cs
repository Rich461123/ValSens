using ValSens.Core.Math;

namespace ValSens.Core.Domain;

/// <summary>使用者的選填資料。</summary>
public sealed record UserProfile
{
    public long Id { get; init; }
    public required string Name { get; init; }
    public string? MouseModel { get; init; }
    public string? MousepadSize { get; init; }
    public double? UsableDistanceCm { get; init; }
    public int? ScreenWidth { get; init; }
    public int? ScreenHeight { get; init; }
    public string? AspectRatio { get; init; }
    public GripStyle? Grip { get; init; }
    public AimStyle? AimStyle { get; init; }
    public string? AimHabits { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public enum GripStyle { Palm, Claw, Fingertip, Hybrid }
public enum AimStyle { Wrist, Arm, Hybrid }

/// <summary>
/// 原始 VALORANT 設定與所有推導值。建立後不可修改（資料庫也以 trigger 禁止 UPDATE / DELETE）。
/// </summary>
public sealed record BaselineSettings
{
    public long Id { get; init; }
    public long ProfileId { get; init; }
    public double Dpi { get; }
    public double Sens { get; }
    public double ScopedMultiplier { get; }
    public int PollingRateHz { get; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public double Edpi => SensitivityModel.Edpi(Dpi, Sens);
    public double CmPer360 => SensitivityModel.CmPer360(Dpi, Sens);
    public double InchPer360 => SensitivityModel.InchPer360(Dpi, Sens);
    public double DegPerCountYaw => SensitivityModel.DegPerCount(Sens, Axis.Yaw);
    public double DegPerCountPitch => SensitivityModel.DegPerCount(Sens, Axis.Pitch);
    public double CmPerDegree => SensitivityModel.DegreesToCm(1, Dpi, Sens);
    public double CountsPerCm => SensitivityModel.CmToCounts(1, Dpi);
    public MouseSetting Setting => new(Dpi, Sens);

    public BaselineSettings(double dpi, double sens, double scopedMultiplier, int pollingRateHz)
    {
        SensitivityModel.RequirePositive(dpi, nameof(dpi));
        SensitivityModel.RequirePositive(sens, nameof(sens));
        SensitivityModel.RequirePositive(scopedMultiplier, nameof(scopedMultiplier));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pollingRateHz);
        Dpi = dpi; Sens = sens; ScopedMultiplier = scopedMultiplier; PollingRateHz = pollingRateHz;
    }

    public IReadOnlyList<string> Warnings()
    {
        var w = new List<string>();
        if (Sens < SensitivityModel.SensSoftMin || Sens > SensitivityModel.SensSoftMax)
            w.Add(L.F("Sensitivity {0} 超出 VALORANT 常見範圍 {1}–{2}", Sens, SensitivityModel.SensSoftMin, SensitivityModel.SensSoftMax));
        if (Dpi < 50 || Dpi > 32000) w.Add(L.F("DPI {0} 不太常見，請確認輸入正確", Dpi));
        if (PollingRateHz is not (125 or 250 or 500 or 1000 or 2000 or 4000 or 8000))
            w.Add(L.F("Polling Rate {0} Hz 不是常見值", PollingRateHz));
        return w;
    }

    /// <summary>不同 Sensitivity 下的理論轉向距離與相對比例。</summary>
    public IReadOnlyList<SensitivityRow> CompareTable(IEnumerable<double> sensList) =>
        sensList.Select(s => new SensitivityRow(
            s, SensitivityModel.Edpi(Dpi, s), SensitivityModel.CmPer360(Dpi, s),
            SensitivityModel.DegreesToCm(90, Dpi, s), SensitivityModel.DegreesToCm(180, Dpi, s),
            SensitivityModel.DegPerCount(s), SensitivityModel.Edpi(Dpi, s) / Edpi)).ToList();
}

public readonly record struct SensitivityRow(
    double Sens, double Edpi, double CmPer360, double CmPer90, double CmPer180, double DegPerCount, double RatioToBaseline);
