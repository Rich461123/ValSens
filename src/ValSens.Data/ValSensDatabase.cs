using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;
using ValSens.Core.Analysis;
using ValSens.Core.Domain;
using ValSens.Core.Input;
using ValSens.Core.Math;

namespace ValSens.Data;

/// <summary>
/// SQLite 資料庫存取。Schema 以內嵌的 Schema/NNN_*.sql 依序遷移（PRAGMA user_version 記錄版本）。
/// </summary>
public sealed class ValSensDatabase : IDisposable
{
    private readonly SqliteConnection _conn;

    public SqliteConnection Connection => _conn;

    private ValSensDatabase(SqliteConnection conn) => _conn = conn;

    /// <summary>開啟（或建立）資料庫並套用遷移。path 為 ":memory:" 時使用記憶體資料庫（測試用）。</summary>
    public static ValSensDatabase Open(string path)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, Pooling = false }.ToString();
        var conn = new SqliteConnection(cs);
        conn.Open();
        var db = new ValSensDatabase(conn);
        if (path != ":memory:") db.Exec("PRAGMA journal_mode = WAL;");
        db.Exec("PRAGMA synchronous = NORMAL;");
        db.Migrate();
        return db;
    }

    public int SchemaVersion => Convert.ToInt32(Scalar("PRAGMA user_version;"), CultureInfo.InvariantCulture);

    private void Migrate()
    {
        var asm = typeof(ValSensDatabase).Assembly;
        var scripts = asm.GetManifestResourceNames()
            .Where(n => n.Contains(".Schema.", StringComparison.Ordinal) && n.EndsWith(".sql", StringComparison.Ordinal))
            .Select(n => (Name: n, Version: ParseVersion(n)))
            .OrderBy(s => s.Version)
            .ToList();
        var current = SchemaVersion;
        var pending = scripts.Where(s => s.Version > current).ToList();
        if (pending.Count == 0) return;
        // 重建資料表的遷移需要暫時關閉外鍵（這個 PRAGMA 只能在交易外設定）；完成後檢查外鍵一致性
        Exec("PRAGMA foreign_keys = OFF;");
        try
        {
            foreach (var (name, version) in pending)
            {
                using var tx = _conn.BeginTransaction();
                Exec(ReadResource(asm, name), tx);
                Exec($"PRAGMA user_version = {version};", tx);
                tx.Commit();
            }
            if (Scalar("PRAGMA foreign_key_check;") != null)
                throw new InvalidOperationException("資料庫遷移後外鍵不一致");
        }
        finally
        {
            Exec("PRAGMA foreign_keys = ON;");
        }
    }

    private static int ParseVersion(string resourceName)
    {
        // ValSens.Data.Schema.001_initial.sql → 1
        var file = resourceName[(resourceName.IndexOf(".Schema.", StringComparison.Ordinal) + 8)..].TrimStart('_');
        return int.Parse(file[..file.IndexOf('_', StringComparison.Ordinal)], CultureInfo.InvariantCulture);
    }

    private static string ReadResource(Assembly asm, string name)
    {
        using var s = asm.GetManifestResourceStream(name)!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    // ------------------------------------------------------------------ Profile / Baseline

    public long InsertProfile(UserProfile p) => Insert("""
        INSERT INTO user_profile (name, mouse_model, mousepad_size, usable_distance_cm, screen_width, screen_height,
                                  aspect_ratio, grip, aim_style, aim_habits, created_at)
        VALUES ($name, $mouse, $pad, $dist, $sw, $sh, $aspect, $grip, $aim, $habits, $created)
        """,
        ("$name", p.Name), ("$mouse", p.MouseModel), ("$pad", p.MousepadSize), ("$dist", p.UsableDistanceCm),
        ("$sw", p.ScreenWidth), ("$sh", p.ScreenHeight), ("$aspect", p.AspectRatio),
        ("$grip", p.Grip?.ToString()), ("$aim", p.AimStyle?.ToString()), ("$habits", p.AimHabits),
        ("$created", Iso(p.CreatedAt)));

    public long InsertBaseline(long profileId, BaselineSettings b)
    {
        using var tx = _conn.BeginTransaction();
        var id = Insert("""
            INSERT INTO baseline_settings (profile_id, dpi, sens, scoped_multiplier, polling_rate_hz, edpi, cm_per_360,
                                           yaw_deg_per_count, created_at)
            VALUES ($p, $dpi, $sens, $scoped, $poll, $edpi, $cm, $yaw, $created)
            """, tx,
            ("$p", profileId), ("$dpi", b.Dpi), ("$sens", b.Sens), ("$scoped", b.ScopedMultiplier),
            ("$poll", b.PollingRateHz), ("$edpi", b.Edpi), ("$cm", b.CmPer360),
            ("$yaw", SensitivityModel.YawDegPerCount), ("$created", Iso(b.CreatedAt)));
        GetOrCreateSensitivityProfile(profileId, b.Dpi, b.Sens, isBaseline: true, tx);
        tx.Commit();
        return id;
    }

    /// <summary>取得最早建立的原始設定（永遠以第一筆為準）。</summary>
    public BaselineSettings? GetBaseline(long profileId)
    {
        using var cmd = Cmd("""
            SELECT id, dpi, sens, scoped_multiplier, polling_rate_hz, created_at
            FROM baseline_settings WHERE profile_id = $p ORDER BY id LIMIT 1
            """, null, ("$p", profileId));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new BaselineSettings(r.GetDouble(1), r.GetDouble(2), r.GetDouble(3), r.GetInt32(4))
        {
            Id = r.GetInt64(0),
            ProfileId = profileId,
            CreatedAt = DateTimeOffset.Parse(r.GetString(5), CultureInfo.InvariantCulture),
        };
    }

    public long GetOrCreateSensitivityProfile(long profileId, double dpi, double sens, bool isBaseline = false, SqliteTransaction? tx = null)
    {
        var existing = Scalar("SELECT id FROM sensitivity_profile WHERE profile_id = $p AND dpi = $d AND sens = $s", tx,
            ("$p", profileId), ("$d", dpi), ("$s", sens));
        if (existing is long id) return id;
        return Insert("""
            INSERT INTO sensitivity_profile (profile_id, dpi, sens, edpi, cm_per_360, is_baseline, created_at)
            VALUES ($p, $d, $s, $edpi, $cm, $b, $created)
            """, tx,
            ("$p", profileId), ("$d", dpi), ("$s", sens), ("$edpi", SensitivityModel.Edpi(dpi, sens)),
            ("$cm", SensitivityModel.CmPer360(dpi, sens)), ("$b", isBaseline ? 1 : 0), ("$created", Iso(DateTimeOffset.UtcNow)));
    }

    // ------------------------------------------------------------------ Session / Block / Trial

    public long InsertSession(SessionRecord s) => Insert("""
        INSERT INTO session (profile_id, kind, search_mode, input_backend, input_quality, measured_polling_hz,
                             app_version, rng_seed, screen_width, screen_height, refresh_rate_hz, started_at, notes)
        VALUES ($p, $kind, $mode, $backend, $quality, $hz, $ver, $seed, $sw, $sh, $rr, $started, $notes)
        """,
        ("$p", s.ProfileId), ("$kind", s.Kind), ("$mode", s.SearchMode), ("$backend", s.InputBackend),
        ("$quality", s.InputQuality.ToString()), ("$hz", s.MeasuredPollingHz), ("$ver", s.AppVersion),
        ("$seed", s.RngSeed), ("$sw", s.ScreenWidth), ("$sh", s.ScreenHeight), ("$rr", s.RefreshRateHz),
        ("$started", Iso(s.StartedAt)), ("$notes", s.Notes));

    public long InsertBlock(long sessionId, long sensitivityId, string module, int orderIndex, string? blindCode, bool warmup) => Insert("""
        INSERT INTO block (session_id, sensitivity_id, module, order_index, blind_code, is_warmup, started_at)
        VALUES ($s, $sens, $m, $o, $b, $w, $t)
        """,
        ("$s", sessionId), ("$sens", sensitivityId), ("$m", module), ("$o", orderIndex), ("$b", blindCode),
        ("$w", warmup ? 1 : 0), ("$t", Iso(DateTimeOffset.UtcNow)));

    /// <summary>以單一交易寫入 trial 與其所有原始輸入事件。</summary>
    public long InsertTrial(TrialRecord t, TrialMetrics m, IReadOnlyList<RawMouseEvent> events,
        IReadOnlyList<(long TimeUs, double Yaw, double Pitch)>? targetSamples = null)
    {
        using var tx = _conn.BeginTransaction();
        long sumX = 0, sumY = 0;
        foreach (var e in events)
        {
            if (e.TimeUs <= t.StartUs || e.TimeUs > t.EndUs) continue;
            sumX += e.Dx; sumY += e.Dy;
        }
        var id = Insert("""
            INSERT INTO trial (session_id, block_id, seq, timestamp, dpi, sens, edpi, polling_rate_hz,
                target_angle_x, target_angle_y, target_radius_deg, target_center_x, target_center_y, start_us, end_us,
                mouse_end_x, mouse_end_y, analysis_version, actual_angle_x, actual_angle_y,
                horizontal_error, vertical_error, radial_error, primary_gain, primary_along_error, primary_lateral_error,
                overshoot, undershoot, overshoot_amount, undershoot_amount, correction_count, reversal_count,
                reaction_time_ms, primary_duration_ms, movement_duration, total_duration_ms, peak_speed,
                path_length, path_efficiency, hit_status, classification, accuracy_score, extra_json,
                is_warmup, timed_out, valid, invalid_reason)
            VALUES ($s, $b, $seq, $ts, $dpi, $sens, $edpi, $poll,
                $tx, $ty, $tr, $tcx, $tcy, $su, $eu,
                $mx, $my, $av, $ax, $ay,
                $h, $v, $r, $g, $ae, $le,
                $os, $us, $oa, $ua, $cc, $rc,
                $rt, $pd, $md, $td, $ps,
                $pl, $pe, $hs, $cls, $acc, $extra,
                $warm, $to, $valid, $inv)
            """, tx,
            ("$s", t.SessionId), ("$b", t.BlockId), ("$seq", t.Seq), ("$ts", Iso(t.Timestamp)),
            ("$dpi", t.Dpi), ("$sens", t.Sens), ("$edpi", SensitivityModel.Edpi(t.Dpi, t.Sens)), ("$poll", t.PollingRateHz),
            ("$tx", m.TargetYaw), ("$ty", m.TargetPitch), ("$tr", m.TargetRadius), ("$tcx", t.TargetCenterX), ("$tcy", t.TargetCenterY),
            ("$su", t.StartUs), ("$eu", t.EndUs),
            ("$mx", sumX), ("$my", sumY), ("$av", AnalysisVersion.Current), ("$ax", m.FinalYaw), ("$ay", m.FinalPitch),
            ("$h", m.HorizontalError), ("$v", m.VerticalError), ("$r", m.RadialError),
            ("$g", Finite(m.PrimaryGain)), ("$ae", m.PrimaryAlongError), ("$le", m.PrimaryLateralError),
            ("$os", m.Overshoot ? 1 : 0), ("$us", m.Undershoot ? 1 : 0), ("$oa", m.OvershootAmount), ("$ua", m.UndershootAmount),
            ("$cc", m.CorrectionCount), ("$rc", m.AlongAxisReversals),
            ("$rt", m.ReactionTimeMs), ("$pd", m.PrimaryDurationMs), ("$md", m.MovementDurationMs), ("$td", m.TotalDurationMs),
            ("$ps", m.PeakSpeedDegPerSec), ("$pl", m.PathLength), ("$pe", m.PathEfficiency),
            ("$hs", m.HitStatus.ToString()), ("$cls", (int)m.Flags), ("$acc", m.AccuracyScore), ("$extra", t.ExtraJson),
            ("$warm", t.IsWarmup ? 1 : 0), ("$to", t.TimedOut ? 1 : 0), ("$valid", t.Valid ? 1 : 0), ("$inv", t.InvalidReason));

        using var ins = Cmd("INSERT INTO raw_input_event (trial_id, seq, t_us, dx, dy, buttons, background) VALUES ($t, $q, $time, $dx, $dy, $btn, $bg)", tx);
        var pT = ins.Parameters.Add("$t", SqliteType.Integer);
        var pQ = ins.Parameters.Add("$q", SqliteType.Integer);
        var pTime = ins.Parameters.Add("$time", SqliteType.Integer);
        var pDx = ins.Parameters.Add("$dx", SqliteType.Integer);
        var pDy = ins.Parameters.Add("$dy", SqliteType.Integer);
        var pBtn = ins.Parameters.Add("$btn", SqliteType.Integer);
        var pBg = ins.Parameters.Add("$bg", SqliteType.Integer);
        ins.Prepare();
        pT.Value = id;
        var seq = 0;
        foreach (var e in events)
        {
            pQ.Value = seq++;
            pTime.Value = e.TimeUs;
            pDx.Value = e.Dx;
            pDy.Value = e.Dy;
            pBtn.Value = (int)e.Buttons;
            pBg.Value = e.Background ? 1 : 0;
            ins.ExecuteNonQuery();
        }
        if (targetSamples is { Count: > 0 })
        {
            using var ts = Cmd("INSERT INTO target_sample (trial_id, seq, t_us, yaw, pitch) VALUES ($t, $q, $time, $y, $p)", tx);
            var sT = ts.Parameters.Add("$t", SqliteType.Integer);
            var sQ = ts.Parameters.Add("$q", SqliteType.Integer);
            var sTime = ts.Parameters.Add("$time", SqliteType.Integer);
            var sY = ts.Parameters.Add("$y", SqliteType.Real);
            var sP = ts.Parameters.Add("$p", SqliteType.Real);
            ts.Prepare();
            sT.Value = id;
            for (var i = 0; i < targetSamples.Count; i++)
            {
                sQ.Value = i;
                sTime.Value = targetSamples[i].TimeUs;
                sY.Value = targetSamples[i].Yaw;
                sP.Value = targetSamples[i].Pitch;
                ts.ExecuteNonQuery();
            }
        }
        tx.Commit();
        return id;
    }

    public List<RawMouseEvent> GetRawEvents(long trialId)
    {
        using var cmd = Cmd("SELECT t_us, dx, dy, buttons, background FROM raw_input_event WHERE trial_id = $t ORDER BY seq", null, ("$t", trialId));
        using var r = cmd.ExecuteReader();
        var list = new List<RawMouseEvent>();
        while (r.Read())
            list.Add(new RawMouseEvent(r.GetInt64(0), r.GetInt32(1), r.GetInt32(2), (MouseButtonChange)r.GetInt32(3), 0, r.GetInt32(4) != 0));
        return list;
    }

    // ------------------------------------------------------------------ 查詢 / 其他寫入

    public List<(long TimeUs, double Yaw, double Pitch)> GetTargetSamples(long trialId)
    {
        using var cmd = Cmd("SELECT t_us, yaw, pitch FROM target_sample WHERE trial_id = $t ORDER BY seq", null, ("$t", trialId));
        using var r = cmd.ExecuteReader();
        var list = new List<(long, double, double)>();
        while (r.Read()) list.Add((r.GetInt64(0), r.GetDouble(1), r.GetDouble(2)));
        return list;
    }

    /// <summary>作廢某設定檔的所有 DPI 尺量紀錄（保留資料，只是不再納入估計）。回傳筆數。</summary>
    public int ExcludeRulerCalibrations(long profileId)
    {
        using var cmd = Cmd("UPDATE calibration_record SET excluded = 1 WHERE profile_id = $p AND kind = 'dpi_ruler' AND excluded = 0",
            null, ("$p", profileId));
        return cmd.ExecuteNonQuery();
    }

    /// <summary>最近建立的設定檔。</summary>
    public UserProfile? GetLatestProfile()
    {
        using var cmd = Cmd("""
            SELECT id, name, mouse_model, mousepad_size, usable_distance_cm, screen_width, screen_height,
                   aspect_ratio, grip, aim_style, aim_habits, created_at
            FROM user_profile ORDER BY id DESC LIMIT 1
            """, null);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new UserProfile
        {
            Id = r.GetInt64(0),
            Name = r.GetString(1),
            MouseModel = r.IsDBNull(2) ? null : r.GetString(2),
            MousepadSize = r.IsDBNull(3) ? null : r.GetString(3),
            UsableDistanceCm = r.IsDBNull(4) ? null : r.GetDouble(4),
            ScreenWidth = r.IsDBNull(5) ? null : r.GetInt32(5),
            ScreenHeight = r.IsDBNull(6) ? null : r.GetInt32(6),
            AspectRatio = r.IsDBNull(7) ? null : r.GetString(7),
            Grip = r.IsDBNull(8) ? null : Enum.Parse<GripStyle>(r.GetString(8)),
            AimStyle = r.IsDBNull(9) ? null : Enum.Parse<AimStyle>(r.GetString(9)),
            AimHabits = r.IsDBNull(10) ? null : r.GetString(10),
            CreatedAt = DateTimeOffset.Parse(r.GetString(11), CultureInfo.InvariantCulture),
        };
    }

    public long InsertCalibration(CalibrationEntry c) => Insert("""
        INSERT INTO calibration_record (profile_id, session_id, kind, declared_dpi, sens, distance_cm, counts_x, counts_y,
            theoretical_deg, actual_deg, deviation_deg, relative_error, confidence, created_at)
        VALUES ($p, $s, $k, $dpi, $sens, $cm, $x, $y, $th, $ac, $dev, $rel, $conf, $t)
        """,
        ("$p", c.ProfileId), ("$s", c.SessionId), ("$k", c.Kind), ("$dpi", c.DeclaredDpi), ("$sens", c.Sens),
        ("$cm", c.DistanceCm), ("$x", c.CountsX), ("$y", c.CountsY), ("$th", c.TheoreticalDeg), ("$ac", c.ActualDeg),
        ("$dev", c.DeviationDeg), ("$rel", c.RelativeError), ("$conf", c.Confidence), ("$t", Iso(c.CreatedAt)));

    public List<CalibrationEntry> GetCalibrations(long profileId)
    {
        using var cmd = Cmd("""
            SELECT id, session_id, kind, declared_dpi, sens, distance_cm, counts_x, counts_y, theoretical_deg, actual_deg,
                   deviation_deg, relative_error, confidence, created_at, excluded
            FROM calibration_record WHERE profile_id = $p ORDER BY id
            """, null, ("$p", profileId));
        using var r = cmd.ExecuteReader();
        var list = new List<CalibrationEntry>();
        while (r.Read())
        {
            list.Add(new CalibrationEntry(profileId, r.GetString(2), r.GetDouble(3), r.GetInt64(6), r.GetInt64(7),
                DateTimeOffset.Parse(r.GetString(13), CultureInfo.InvariantCulture))
            {
                Id = r.GetInt64(0),
                SessionId = r.IsDBNull(1) ? null : r.GetInt64(1),
                Sens = r.IsDBNull(4) ? null : r.GetDouble(4),
                DistanceCm = r.IsDBNull(5) ? null : r.GetDouble(5),
                TheoreticalDeg = r.IsDBNull(8) ? null : r.GetDouble(8),
                ActualDeg = r.IsDBNull(9) ? null : r.GetDouble(9),
                DeviationDeg = r.IsDBNull(10) ? null : r.GetDouble(10),
                RelativeError = r.IsDBNull(11) ? null : r.GetDouble(11),
                Confidence = r.IsDBNull(12) ? null : r.GetString(12),
                Excluded = r.GetInt32(14) != 0,
            });
        }
        return list;
    }

    /// <summary>最佳化 block：額外記錄階段、battery 編號與是否為錨點（原始靈敏度）。</summary>
    public long InsertOptimizationBlock(long sessionId, long sensitivityId, string module, int orderIndex, string blindCode,
        string? optStage, int batteryIndex, bool isAnchor, string? optKind = null) => Insert("""
        INSERT INTO block (session_id, sensitivity_id, module, order_index, blind_code, is_warmup, started_at, opt_stage, battery_index, is_anchor, opt_kind)
        VALUES ($s, $sens, $m, $o, $b, 0, $t, $stage, $bi, $a, $k)
        """,
        ("$s", sessionId), ("$sens", sensitivityId), ("$m", module), ("$o", orderIndex), ("$b", blindCode),
        ("$t", Iso(DateTimeOffset.UtcNow)), ("$stage", optStage), ("$bi", batteryIndex), ("$a", isAnchor ? 1 : 0), ("$k", optKind));

    /// <summary>作廢一整組（同一 battery_index 的所有 block）。紀錄保留，只是不再採用。回傳影響的 block 數。</summary>
    public int ExcludeBattery(long sessionId, int batteryIndex)
    {
        using var cmd = Cmd("UPDATE block SET excluded = 1 WHERE session_id = $s AND battery_index = $b AND excluded = 0", null,
            ("$s", sessionId), ("$b", batteryIndex));
        return cmd.ExecuteNonQuery();
    }

    /// <summary>使用者標記某一題無效（例如誤點）。以 block + seq 定位（寫入是非同步的，呼叫端不知道 trial id）。</summary>
    public int InvalidateTrial(long blockId, int seq, string reason)
    {
        using var cmd = Cmd("UPDATE trial SET valid = 0, invalid_reason = $r WHERE block_id = $b AND seq = $q", null,
            ("$r", reason), ("$b", blockId), ("$q", seq));
        return cmd.ExecuteNonQuery();
    }

    public List<BlockInfo> GetBlocks(long sessionId)
    {
        using var cmd = Cmd("""
            SELECT b.id, b.module, b.order_index, b.blind_code, sp.dpi, sp.sens, b.started_at, b.ended_at, b.opt_stage, b.battery_index, b.is_anchor,
                   b.excluded, b.opt_kind
            FROM block b JOIN sensitivity_profile sp ON sp.id = b.sensitivity_id
            WHERE b.session_id = $s ORDER BY b.order_index
            """, null, ("$s", sessionId));
        using var r = cmd.ExecuteReader();
        var list = new List<BlockInfo>();
        while (r.Read())
            list.Add(new BlockInfo(r.GetInt64(0), r.GetString(1), r.GetInt32(2), r.IsDBNull(3) ? null : r.GetString(3),
                r.GetDouble(4), r.GetDouble(5), DateTimeOffset.Parse(r.GetString(6), CultureInfo.InvariantCulture),
                r.IsDBNull(7) ? null : DateTimeOffset.Parse(r.GetString(7), CultureInfo.InvariantCulture),
                r.IsDBNull(8) ? null : r.GetString(8), r.IsDBNull(9) ? null : r.GetInt32(9), r.GetInt32(10) != 0)
            {
                Excluded = r.GetInt32(11) != 0,
                OptKind = r.IsDBNull(12) ? null : r.GetString(12),
            });
        return list;
    }

    /// <summary>寫入或覆寫（同一 session、同一 round_index）一輪最佳化結果。</summary>
    public long UpsertOptimizationRound(OptimizationRoundRecord o)
    {
        return Insert("""
            INSERT OR REPLACE INTO optimization_round (session_id, round_index, phase, algorithm_version, candidates_json, results_json,
                best_sens, worst_sens, direction, next_candidates_json, reason, created_at)
            VALUES ($s, $i, $p, $v, $c, $r, $best, $worst, $dir, $next, $reason, $t)
            """,
            ("$s", o.SessionId), ("$i", o.RoundIndex), ("$p", o.Phase), ("$v", o.AlgorithmVersion), ("$c", o.CandidatesJson),
            ("$r", o.ResultsJson), ("$best", o.BestSens), ("$worst", o.WorstSens), ("$dir", o.Direction),
            ("$next", o.NextCandidatesJson), ("$reason", o.Reason), ("$t", Iso(DateTimeOffset.UtcNow)));
    }

    /// <summary>session 的亂數種子與備註（最佳化把搜尋設定以 JSON 存在 notes）。</summary>
    public (long Seed, string? Notes, bool Completed, DateTimeOffset StartedAt)? GetSessionHeader(long sessionId)
    {
        using var cmd = Cmd("SELECT rng_seed, notes, completed, started_at FROM session WHERE id = $s", null, ("$s", sessionId));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return (r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetInt32(2) != 0, DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture));
    }

    public List<OptimizationRoundRecord> GetOptimizationRounds(long sessionId)
    {
        using var cmd = Cmd("""
            SELECT session_id, round_index, phase, algorithm_version, candidates_json, results_json, best_sens, worst_sens, direction, next_candidates_json, reason
            FROM optimization_round WHERE session_id = $s ORDER BY round_index
            """, null, ("$s", sessionId));
        using var r = cmd.ExecuteReader();
        var list = new List<OptimizationRoundRecord>();
        while (r.Read())
            list.Add(new OptimizationRoundRecord(r.GetInt64(0), r.GetInt32(1), r.GetString(2), r.GetInt32(3), r.GetString(4))
            {
                ResultsJson = r.IsDBNull(5) ? null : r.GetString(5),
                BestSens = r.IsDBNull(6) ? null : r.GetDouble(6),
                WorstSens = r.IsDBNull(7) ? null : r.GetDouble(7),
                Direction = r.IsDBNull(8) ? null : r.GetString(8),
                NextCandidatesJson = r.IsDBNull(9) ? null : r.GetString(9),
                Reason = r.IsDBNull(10) ? null : r.GetString(10),
            });
        return list;
    }

    /// <summary>寫入建議。同一 session、同一種類的舊建議先刪除（重新計算時覆寫）。</summary>
    public long InsertRecommendation(RecommendationRecord x)
    {
        Exec2("DELETE FROM recommendation WHERE session_id IS $s AND kind = $k", ("$s", x.SessionId), ("$k", x.Kind));
        return Insert("""
            INSERT INTO recommendation (profile_id, session_id, kind, dpi, sens, edpi, cm_per_360, mean_error_deg, overflick_rate, underflick_rate,
                micro_accuracy, tracking_accuracy, consistency, trial_count, ci_low, ci_high, range_low_sens, range_high_sens, confidence, details_json, created_at)
            VALUES ($p, $s, $k, $dpi, $sens, $edpi, $cm, $err, $over, $under, $micro, $track, $cons, $n, $lo, $hi, $rlo, $rhi, $conf, $details, $t)
            """,
            ("$p", x.ProfileId), ("$s", x.SessionId), ("$k", x.Kind), ("$dpi", x.Dpi), ("$sens", x.Sens),
            ("$edpi", SensitivityModel.Edpi(x.Dpi, x.Sens)), ("$cm", SensitivityModel.CmPer360(x.Dpi, x.Sens)),
            ("$err", x.MeanErrorDeg), ("$over", x.OverflickRate), ("$under", x.UnderflickRate), ("$micro", x.MicroAccuracy),
            ("$track", x.TrackingAccuracy), ("$cons", x.Consistency), ("$n", x.TrialCount), ("$lo", x.CiLow), ("$hi", x.CiHigh),
            ("$rlo", x.RangeLowSens), ("$rhi", x.RangeHighSens), ("$conf", x.Confidence), ("$details", x.DetailsJson), ("$t", Iso(x.CreatedAt)));
    }

    public List<(string Kind, double Dpi, double Sens, double? RangeLow, double? RangeHigh, string? Confidence, string? DetailsJson, long? SessionId)> GetRecommendations(long profileId, long? sessionId = null)
    {
        using var cmd = Cmd("""
            SELECT kind, dpi, sens, range_low_sens, range_high_sens, confidence, details_json, session_id FROM recommendation
            WHERE profile_id = $p AND ($s IS NULL OR session_id = $s) ORDER BY id DESC
            """, null, ("$p", profileId), ("$s", sessionId));
        using var r = cmd.ExecuteReader();
        var list = new List<(string, double, double, double?, double?, string?, string?, long?)>();
        while (r.Read())
            list.Add((r.GetString(0), r.GetDouble(1), r.GetDouble(2), r.IsDBNull(3) ? null : r.GetDouble(3), r.IsDBNull(4) ? null : r.GetDouble(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetInt64(7)));
        return list;
    }

    public void EndSession(long sessionId, bool completed) => Exec2(
        "UPDATE session SET ended_at = $t, completed = $c WHERE id = $id",
        ("$t", Iso(DateTimeOffset.UtcNow)), ("$c", completed ? 1 : 0), ("$id", sessionId));

    public void EndBlock(long blockId) => Exec2(
        "UPDATE block SET ended_at = $t WHERE id = $id", ("$t", Iso(DateTimeOffset.UtcNow)), ("$id", blockId));

    public List<SessionInfo> GetSessions(long profileId, string? kind = null, string? module = null)
    {
        using var cmd = Cmd("""
            SELECT s.id, s.kind, s.started_at, s.ended_at, s.completed, s.input_quality,
                   (SELECT count(*) FROM trial t WHERE t.session_id = s.id AND t.valid = 1 AND t.is_warmup = 0),
                   (SELECT t.dpi FROM trial t WHERE t.session_id = s.id LIMIT 1),
                   -- 開鏡測試的 trial.sens 是等效靈敏度；顯示用 notes 裡的原始腰射靈敏度
                   COALESCE(CASE WHEN json_valid(s.notes) THEN json_extract(s.notes, '$.baseline_sens') END,
                            (SELECT t.sens FROM trial t WHERE t.session_id = s.id LIMIT 1)),
                   (SELECT b.module FROM block b WHERE b.session_id = s.id ORDER BY b.order_index LIMIT 1) AS module
            FROM session s
            WHERE s.profile_id = $p AND ($k IS NULL OR s.kind = $k)
              AND ($m IS NULL OR $m = (SELECT b.module FROM block b WHERE b.session_id = s.id ORDER BY b.order_index LIMIT 1))
            ORDER BY s.id DESC
            """, null, ("$p", profileId), ("$k", kind), ("$m", module));
        using var r = cmd.ExecuteReader();
        var list = new List<SessionInfo>();
        while (r.Read())
            list.Add(new SessionInfo(r.GetInt64(0), r.GetString(1), DateTimeOffset.Parse(r.GetString(2), CultureInfo.InvariantCulture),
                r.IsDBNull(3) ? null : DateTimeOffset.Parse(r.GetString(3), CultureInfo.InvariantCulture),
                r.GetInt32(4) != 0, Enum.Parse<InputQuality>(r.GetString(5)), r.GetInt32(6),
                r.IsDBNull(7) ? null : r.GetDouble(7), r.IsDBNull(8) ? null : r.GetDouble(8),
                r.IsDBNull(9) ? null : r.GetString(9)));
        return list;
    }

    /// <summary>讀出一個 session 的所有 trial 與原始事件，供重新分析（結果不依賴當初保存的計算值）。</summary>
    public List<StoredTrial> GetSessionTrials(long sessionId)
    {
        var rows = new List<(long Id, int Seq, double Dpi, double Sens, double Tx, double Ty, double R, long Su, long Eu, bool Warm, bool Valid, bool TimedOut, string? Inv, string? Extra, long Block)>();
        using (var cmd = Cmd("""
            SELECT id, seq, dpi, sens, target_angle_x, target_angle_y, target_radius_deg, start_us, end_us,
                   is_warmup, valid, timed_out, invalid_reason, extra_json, block_id
            FROM trial WHERE session_id = $s ORDER BY block_id, seq
            """, null, ("$s", sessionId)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                rows.Add((r.GetInt64(0), r.GetInt32(1), r.GetDouble(2), r.GetDouble(3), r.GetDouble(4), r.GetDouble(5),
                    r.GetDouble(6), r.GetInt64(7), r.GetInt64(8), r.GetInt32(9) != 0, r.GetInt32(10) != 0, r.GetInt32(11) != 0,
                    r.IsDBNull(12) ? null : r.GetString(12), r.IsDBNull(13) ? null : r.GetString(13), r.GetInt64(14)));
        }
        return rows.Select(x => new StoredTrial(x.Id, x.Seq, x.Dpi, x.Sens, x.Warm, x.Valid, x.TimedOut, x.Inv,
            new TrialInput(x.Tx, x.Ty, x.R, x.Sens, x.Su, x.Eu, GetRawEvents(x.Id))) { ExtraJson = x.Extra, BlockId = x.Block }).ToList();
    }

    private void Exec2(string sql, params (string Name, object? Value)[] ps)
    {
        using var cmd = Cmd(sql, null, ps);
        cmd.ExecuteNonQuery();
    }

    // ------------------------------------------------------------------ helpers

    public void Exec(string sql, SqliteTransaction? tx = null)
    {
        using var cmd = Cmd(sql, tx);
        cmd.ExecuteNonQuery();
    }

    public object? Scalar(string sql, SqliteTransaction? tx = null, params (string Name, object? Value)[] ps)
    {
        using var cmd = Cmd(sql, tx, ps);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    private long Insert(string sql, params (string Name, object? Value)[] ps) => Insert(sql, null, ps);

    private long Insert(string sql, SqliteTransaction? tx, params (string Name, object? Value)[] ps)
    {
        using var cmd = Cmd(sql + " RETURNING id;", tx, ps);
        return (long)cmd.ExecuteScalar()!;
    }

    private SqliteCommand Cmd(string sql, SqliteTransaction? tx, params (string Name, object? Value)[] ps)
    {
        var cmd = _conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.Transaction = tx;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    private static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
    private static double? Finite(double v) => double.IsFinite(v) ? v : null;

    public void Dispose() => _conn.Dispose();
}

/// <summary>分析演算法版本。演算法變更時遞增，歷史資料可據此重新分析。</summary>
public static class AnalysisVersion
{
    public const int Current = 1;
}

public sealed record SessionRecord(
    long ProfileId,
    string Kind,
    string InputBackend,
    InputQuality InputQuality,
    string AppVersion,
    long RngSeed,
    DateTimeOffset StartedAt)
{
    public string? SearchMode { get; init; }
    public double? MeasuredPollingHz { get; init; }
    public int? ScreenWidth { get; init; }
    public int? ScreenHeight { get; init; }
    public double? RefreshRateHz { get; init; }
    public string? Notes { get; init; }
}

public sealed record CalibrationEntry(long ProfileId, string Kind, double DeclaredDpi, long CountsX, long CountsY, DateTimeOffset CreatedAt)
{
    public long Id { get; init; }
    public long? SessionId { get; init; }
    public double? Sens { get; init; }
    public double? DistanceCm { get; init; }
    public double? TheoreticalDeg { get; init; }
    public double? ActualDeg { get; init; }
    public double? DeviationDeg { get; init; }
    public double? RelativeError { get; init; }
    public string? Confidence { get; init; }
    public bool Excluded { get; init; }
}

public sealed record SessionInfo(
    long Id, string Kind, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, bool Completed, InputQuality InputQuality,
    int MeasuredTrials, double? Dpi, double? Sens, string? Module = null);

public sealed record StoredTrial(
    long TrialId, int Seq, double Dpi, double Sens, bool IsWarmup, bool Valid, bool TimedOut, string? InvalidReason, TrialInput Input)
{
    public string? ExtraJson { get; init; }
    public long BlockId { get; init; }
}

/// <summary>block 的中繼資料（最佳化用）。</summary>
public sealed record BlockInfo(long Id, string Module, int OrderIndex, string? BlindCode, double Dpi, double Sens,
    DateTimeOffset StartedAt, DateTimeOffset? EndedAt, string? OptStage, int? BatteryIndex, bool IsAnchor)
{
    public bool Excluded { get; init; }
    public string? OptKind { get; init; }
}

public sealed record OptimizationRoundRecord(long SessionId, int RoundIndex, string Phase, int AlgorithmVersion, string CandidatesJson)
{
    public string? ResultsJson { get; init; }
    public double? BestSens { get; init; }
    public double? WorstSens { get; init; }
    public string? Direction { get; init; }
    public string? NextCandidatesJson { get; init; }
    public string? Reason { get; init; }
}

public sealed record RecommendationRecord(long ProfileId, long? SessionId, string Kind, double Dpi, double Sens, int TrialCount)
{
    public double? MeanErrorDeg { get; init; }
    public double? OverflickRate { get; init; }
    public double? UnderflickRate { get; init; }
    public double? MicroAccuracy { get; init; }
    public double? TrackingAccuracy { get; init; }
    public double? Consistency { get; init; }
    public double? CiLow { get; init; }
    public double? CiHigh { get; init; }
    public double? RangeLowSens { get; init; }
    public double? RangeHighSens { get; init; }
    public string? Confidence { get; init; }
    public string? DetailsJson { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record TrialRecord(
    long SessionId,
    long BlockId,
    int Seq,
    DateTimeOffset Timestamp,
    double Dpi,
    double Sens,
    int PollingRateHz,
    long StartUs,
    long EndUs)
{
    public double? TargetCenterX { get; init; }
    public double? TargetCenterY { get; init; }
    public string? ExtraJson { get; init; }
    public bool IsWarmup { get; init; }
    public bool TimedOut { get; init; }
    public bool Valid { get; init; } = true;
    public string? InvalidReason { get; init; }
}
