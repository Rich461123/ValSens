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

    public static string? Str(string? json, string key)
    {
        if (string.IsNullOrEmpty(json)) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    /// <summary>上下限檢查的一個 session → 上下限（持槍穩定 + 轉身）。</summary>
    public static SensLimits? Limits(AppHost app, long sessionId)
    {
        var stored = app.Db(db => db.GetSessionTrials(sessionId)).Where(t => t.Valid && !t.IsWarmup).ToList();
        if (stored.Count == 0) return null;
        var holds = stored.Where(t => Str(t.ExtraJson, "module") == "hold")
            .Select(t => HoldAnalyzer.Analyze(t.Input.Events, t.Input.StartUs, (long)Num(t.ExtraJson, "green_us"), (long)Num(t.ExtraJson, "click_us"), t.Input.EndUs))
            .ToList();
        var turns = stored.Where(t => Str(t.ExtraJson, "module") == "turn")
            .Select(t => TurnAnalyzer.Analyze(t.Input.Events, t.Sens, t.Input.StartUs, t.Input.EndUs, t.Input.TargetYaw, !t.TimedOut && TrialAnalyzer.Analyze(t.Input).Hit))
            .ToList();
        return SensLimits.Compute(stored[0].Dpi, stored[0].Sens, holds, turns);
    }

    /// <summary>最近一次完成、而且 DPI 與目前基準相同的上下限檢查（counts 換算依賴 DPI）。</summary>
    public static SensLimits? LatestLimits(AppHost app)
    {
        if (app.Profile == null || app.Baseline == null) return null;
        var s = app.Db(db => db.GetSessions(app.Profile.Id, "baseline", "limits"))
            .FirstOrDefault(x => x.Completed && x.Dpi is { } d && System.Math.Abs(d - app.Baseline.Dpi) < 0.5);
        return s == null ? null : Limits(app, s.Id);
    }

    public static double Num(string? json, string key, double fallback = double.NaN)
    {
        if (string.IsNullOrEmpty(json)) return fallback;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;
    }
}
