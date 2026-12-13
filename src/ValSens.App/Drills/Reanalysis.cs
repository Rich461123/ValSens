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

    /// <summary>開鏡甩槍 session 的量測值（存在 session.notes）。</summary>
    public static ScopedCalibration? ScopedCalibrationOf(AppHost app, long sessionId)
    {
        var notes = app.Db(db => db.GetSessionHeader(sessionId))?.Notes;
        var hip = Num(notes, "hip_cm");
        var sc = Num(notes, "scoped_cm");
        var m = Num(notes, "multiplier");
        return double.IsFinite(hip) && double.IsFinite(sc) && double.IsFinite(m) ? new ScopedCalibration(hip, sc, m) : null;
    }

    /// <summary>開鏡甩槍的一個 session → 各候選倍率的結果與推薦。</summary>
    public static ScopedResult? Scoped(AppHost app, long sessionId)
    {
        if (ScopedCalibrationOf(app, sessionId) is not { } cal) return null;
        var stored = app.Db(db => db.GetSessionTrials(sessionId)).Where(t => t.Valid && !t.IsWarmup).ToList();
        if (stored.Count == 0) return null;
        // trial.sens 是等效靈敏度；原始腰射靈敏度存在 notes（舊資料以 等效 ÷ (K × 倍率) 推回）
        var first = stored[0];
        var sens0 = Num(app.Db(db => db.GetSessionHeader(sessionId))?.Notes, "baseline_sens", first.Sens / (cal.K * Num(first.ExtraJson, "mult")));
        var trials = stored.Select(t => new ScopedTrial((int)Num(t.ExtraJson, "cand"), TrialAnalyzer.Analyze(t.Input), t.TimedOut)).ToList();
        return ScopedResult.Compute(first.Dpi, sens0, cal.Multiplier, cal, trials);
    }

    /// <summary>最近一次完成的開鏡甩槍（結果以「開鏡轉一圈的距離」保存，換 DPI 或靈敏度後仍可換算）。</summary>
    public static ScopedResult? LatestScoped(AppHost app)
    {
        if (app.Profile == null) return null;
        var s = app.Db(db => db.GetSessions(app.Profile.Id, "baseline", "scoped")).FirstOrDefault(x => x.Completed);
        return s == null ? null : Scoped(app, s.Id);
    }

    /// <summary>最近一次輸入的開鏡量測值（不論是否完成測試），用來預先填入。</summary>
    public static ScopedCalibration? LatestScopedCalibration(AppHost app)
    {
        if (app.Profile == null) return null;
        var s = app.Db(db => db.GetSessions(app.Profile.Id, "baseline", "scoped")).FirstOrDefault();
        return s == null ? null : ScopedCalibrationOf(app, s.Id);
    }

    public static double Num(string? json, string key, double fallback = double.NaN)
    {
        if (string.IsNullOrEmpty(json)) return fallback;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;
    }
}
