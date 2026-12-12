using System.Text.Json;
using ValSens.Core.Analysis;
using ValSens.Core.Testing;
using ValSens.Data;

namespace ValSens.App.Drills;

/// <summary>從資料庫的原始輸入重新分析（結果不依賴當初保存的計算值）。</summary>
internal static class Reanalysis
{
    public static TrackingMetrics Tracking(ValSensDatabase db, StoredTrial t)
    {
        var start = t.Input.StartUs;
        var samples = db.GetTargetSamples(t.TrialId);
        var path = TrackingPath.FromSamples(samples.Select(x => ((x.TimeUs - start) / 1000.0, x.Yaw, x.Pitch)).ToList(), Num(t.ExtraJson, "lead_in_ms", 600));
        return TrackingAnalyzer.Analyze(t.Input.Events, t.Sens, start, t.Input.EndUs, path, Num(t.ExtraJson, "radius_deg", TrackingDrill.RadiusDeg));
    }

    public static double Num(string? json, string key, double fallback = double.NaN)
    {
        if (string.IsNullOrEmpty(json)) return fallback;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;
    }
}
