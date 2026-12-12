using Microsoft.Data.Sqlite;
using ValSens.Core.Analysis;
using ValSens.Core.Domain;
using ValSens.Core.Input;

namespace ValSens.Data.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly ValSensDatabase _db = ValSensDatabase.Open(":memory:");

    public void Dispose() => _db.Dispose();

    private long NewProfile() => _db.InsertProfile(new UserProfile { Name = "tester", Grip = GripStyle.Claw });

    [Fact]
    public void Migration_CreatesAllTables()
    {
        Assert.Equal(6, _db.SchemaVersion);
        string[] expected =
        [
            "user_profile", "baseline_settings", "sensitivity_profile", "calibration_record", "session", "block",
            "trial", "raw_input_event", "target_sample", "optimization_round", "recommendation",
        ];
        foreach (var t in expected)
            Assert.Equal(1L, _db.Scalar("SELECT count(*) FROM sqlite_master WHERE type='table' AND name=$n", null, ("$n", t)));
    }

    [Fact]
    public void Baseline_RoundTrip_AndCreatesBaselineSensitivityProfile()
    {
        var p = NewProfile();
        _db.InsertBaseline(p, new BaselineSettings(800, 0.35, 1.0, 1000));
        var b = _db.GetBaseline(p)!;
        Assert.Equal(800, b.Dpi);
        Assert.Equal(0.35, b.Sens);
        Assert.Equal(280, b.Edpi, 1e-9);
        Assert.Equal(1L, _db.Scalar("SELECT is_baseline FROM sensitivity_profile WHERE profile_id=$p", null, ("$p", p)));
        Assert.Equal(0.07, (double)_db.Scalar("SELECT yaw_deg_per_count FROM baseline_settings")!, 1e-12);
    }

    [Fact]
    public void Baseline_CannotBeUpdatedOrDeleted()
    {
        var p = NewProfile();
        _db.InsertBaseline(p, new BaselineSettings(800, 0.35, 1.0, 1000));
        var up = Assert.Throws<SqliteException>(() => _db.Exec("UPDATE baseline_settings SET sens = 0.5"));
        Assert.Contains("immutable", up.Message, StringComparison.Ordinal);
        Assert.Throws<SqliteException>(() => _db.Exec("DELETE FROM baseline_settings"));
        Assert.Equal(0.35, _db.GetBaseline(p)!.Sens);
    }

    [Fact]
    public void Baseline_LaterInsertDoesNotReplaceOriginal()
    {
        var p = NewProfile();
        _db.InsertBaseline(p, new BaselineSettings(800, 0.35, 1.0, 1000));
        _db.InsertBaseline(p, new BaselineSettings(1600, 0.2, 1.0, 1000));
        Assert.Equal(0.35, _db.GetBaseline(p)!.Sens);
    }

    [Fact]
    public void ForeignKeys_AreEnforced()
        => Assert.Throws<SqliteException>(() => _db.InsertBaseline(9999, new BaselineSettings(800, 0.35, 1.0, 1000)));

    [Fact]
    public void SensitivityProfile_IsDeduplicated()
    {
        var p = NewProfile();
        Assert.Equal(_db.GetOrCreateSensitivityProfile(p, 800, 0.4), _db.GetOrCreateSensitivityProfile(p, 800, 0.4));
        Assert.NotEqual(_db.GetOrCreateSensitivityProfile(p, 800, 0.4), _db.GetOrCreateSensitivityProfile(p, 1600, 0.2));
    }

    [Fact]
    public void Trial_WithRawEvents_RoundTripsAndCanBeReanalyzed()
    {
        var p = NewProfile();
        var sid = _db.InsertSession(new SessionRecord(p, "baseline", "win32-rawinput", InputQuality.VerifiedRaw, "0.2.0", 42, DateTimeOffset.UtcNow));
        var sens = _db.GetOrCreateSensitivityProfile(p, 800, 0.35);
        var bid = _db.InsertBlock(sid, sens, "flick", 0, "A", warmup: false);

        // 30° 向右：30 / 0.0245 ≈ 1224.5 counts，分 50 個封包
        var events = Enumerable.Range(1, 50).Select(i => new RawMouseEvent(1_000_000 + i * 4000, i <= 25 ? 25 : 24, 0)).ToList();
        events.Add(new RawMouseEvent(1_400_000, 0, 0, MouseButtonChange.LeftDown));
        var input = new TrialInput(30, 0, 1, 0.35, 1_000_000, 1_400_000, events);
        var metrics = TrialAnalyzer.Analyze(input);
        var trialId = _db.InsertTrial(new TrialRecord(sid, bid, 0, DateTimeOffset.UtcNow, 800, 0.35, 1000, 1_000_000, 1_400_000), metrics, events);

        var loaded = _db.GetRawEvents(trialId);
        Assert.Equal(events, loaded);
        Assert.Equal(1225L, _db.Scalar("SELECT mouse_end_x FROM trial WHERE id=$t", null, ("$t", trialId)));
        Assert.Equal(1L, _db.Scalar("SELECT analysis_version FROM trial WHERE id=$t", null, ("$t", trialId)));

        // 由原始資料重新分析，結果應與保存的一致
        var re = TrialAnalyzer.Analyze(input with { Events = loaded });
        Assert.Equal(metrics, re);
        Assert.Equal(metrics.RadialError, (double)_db.Scalar("SELECT radial_error FROM trial WHERE id=$t", null, ("$t", trialId))!, 1e-12);
    }

    [Fact]
    public void FileDatabase_ReopenKeepsDataAndVersion()
    {
        var path = Path.Combine(Path.GetTempPath(), $"valsens-test-{Guid.NewGuid():N}.db");
        try
        {
            using (var db = ValSensDatabase.Open(path))
            {
                var p = db.InsertProfile(new UserProfile { Name = "a" });
                db.InsertBaseline(p, new BaselineSettings(400, 0.7, 1, 1000));
            }
            using (var db = ValSensDatabase.Open(path))
            {
                Assert.Equal(6, db.SchemaVersion);
                Assert.Equal(0.7, db.GetBaseline(1)!.Sens);
            }
        }
        finally
        {
            foreach (var f in new[] { path, path + "-wal", path + "-shm" }) File.Delete(f);
        }
    }

    [Fact]
    public void LatestProfile_RoundTrip()
    {
        Assert.Null(_db.GetLatestProfile());
        _db.InsertProfile(new UserProfile { Name = "old" });
        _db.InsertProfile(new UserProfile { Name = "new", UsableDistanceCm = 30, Grip = GripStyle.Fingertip, AimStyle = AimStyle.Arm });
        var p = _db.GetLatestProfile()!;
        Assert.Equal("new", p.Name);
        Assert.Equal(30, p.UsableDistanceCm);
        Assert.Equal(GripStyle.Fingertip, p.Grip);
        Assert.Equal(AimStyle.Arm, p.AimStyle);
    }

    [Fact]
    public void Calibration_RoundTrip()
    {
        var p = NewProfile();
        _db.InsertCalibration(new CalibrationEntry(p, "dpi_ruler", 800, 6981, -575, DateTimeOffset.UtcNow) { DistanceCm = 20, Confidence = "High" });
        _db.InsertCalibration(new CalibrationEntry(p, "turn_180", 800, 5300, 10, DateTimeOffset.UtcNow)
            { Sens = 0.21, DistanceCm = 27.2, TheoreticalDeg = 180, ActualDeg = 186.1, DeviationDeg = 6.1, RelativeError = 0.034 });
        var list = _db.GetCalibrations(p);
        Assert.Equal(2, list.Count);
        Assert.Equal("dpi_ruler", list[0].Kind);
        Assert.Equal(-575, list[0].CountsY);
        Assert.Equal(180, list[1].TheoreticalDeg);
        Assert.Equal(0.034, list[1].RelativeError!.Value, 1e-12);
    }

    [Fact]
    public void SessionTrials_ReanalysisAndFlags()
    {
        var p = NewProfile();
        var sid = _db.InsertSession(new SessionRecord(p, "baseline", "win32-rawinput", InputQuality.VerifiedRaw, "0.3.0", 1, DateTimeOffset.UtcNow));
        var bid = _db.InsertBlock(sid, _db.GetOrCreateSensitivityProfile(p, 800, 0.35), "flick", 0, null, false);
        List<RawMouseEvent> ev = [new(1_010_000, 100, 0), new(1_020_000, 100, 0, Background: true)];
        var input = new TrialInput(5, 0, 0.75, 0.35, 1_000_000, 1_300_000, ev);
        var m = TrialAnalyzer.Analyze(input);
        _db.InsertTrial(new TrialRecord(sid, bid, 0, DateTimeOffset.UtcNow, 800, 0.35, 1000, 1_000_000, 1_300_000) { IsWarmup = true }, m, ev);
        _db.InsertTrial(new TrialRecord(sid, bid, 1, DateTimeOffset.UtcNow, 800, 0.35, 1000, 1_000_000, 1_300_000)
            { Valid = false, InvalidReason = "background" }, m, ev);
        _db.InsertTrial(new TrialRecord(sid, bid, 2, DateTimeOffset.UtcNow, 800, 0.35, 1000, 1_000_000, 1_300_000) { TimedOut = true }, m, ev);
        _db.EndSession(sid, completed: true);

        var trials = _db.GetSessionTrials(sid);
        Assert.Equal(3, trials.Count);
        Assert.True(trials[0].IsWarmup);
        Assert.False(trials[1].Valid);
        Assert.Equal("background", trials[1].InvalidReason);
        Assert.True(trials[2].TimedOut);
        Assert.True(trials[0].Input.Events[1].Background);  // 背景旗標保存
        Assert.Equal(m, TrialAnalyzer.Analyze(trials[2].Input)); // 重新分析結果一致

        var sessions = _db.GetSessions(p);
        Assert.Single(sessions);
        Assert.True(sessions[0].Completed);
        Assert.Equal(1, sessions[0].MeasuredTrials); // 只計有效且非暖身
        Assert.Equal(0.35, sessions[0].Sens);
    }

    [Fact]
    public void RulerExclusion_KeepsRowsButFlagsThem()
    {
        var p = NewProfile();
        _db.InsertCalibration(new CalibrationEntry(p, "dpi_ruler", 800, 6900, 0, DateTimeOffset.UtcNow) { DistanceCm = 15 });
        _db.InsertCalibration(new CalibrationEntry(p, "turn_90", 800, 1000, 0, DateTimeOffset.UtcNow));
        Assert.Equal(1, _db.ExcludeRulerCalibrations(p));
        _db.InsertCalibration(new CalibrationEntry(p, "dpi_ruler", 800, 6900, 0, DateTimeOffset.UtcNow) { DistanceCm = 20 });
        var list = _db.GetCalibrations(p);
        Assert.Equal(3, list.Count);
        Assert.True(list[0].Excluded);
        Assert.False(list[1].Excluded); // 轉身紀錄不受影響
        Assert.False(list[2].Excluded);
    }

    [Fact]
    public void TargetSamples_AndModuleFilter_AndExtraJson()
    {
        var p = NewProfile();
        var sens = _db.GetOrCreateSensitivityProfile(p, 800, 0.35);
        var s1 = _db.InsertSession(new SessionRecord(p, "baseline", "x", InputQuality.VerifiedRaw, "0.4.0", 1, DateTimeOffset.UtcNow));
        var b1 = _db.InsertBlock(s1, sens, "tracking", 0, null, false);
        var s2 = _db.InsertSession(new SessionRecord(p, "baseline", "x", InputQuality.VerifiedRaw, "0.4.0", 2, DateTimeOffset.UtcNow));
        _db.InsertBlock(s2, sens, "micro", 0, null, false);
        List<RawMouseEvent> ev = [new(1_010_000, 5, 0)];
        var m = TrialAnalyzer.Analyze(new TrialInput(1, 0, 1, 0.35, 1_000_000, 1_100_000, ev));
        List<(long, double, double)> samples = [(0, 0, 0), (1000, 0.03, -0.01), (2000, 0.06, -0.02)];
        var tid = _db.InsertTrial(new TrialRecord(s1, b1, 0, DateTimeOffset.UtcNow, 800, 0.35, 1000, 1_000_000, 1_100_000)
            { ExtraJson = "{\"seed\":7}" }, m, ev, samples);

        Assert.Equal(samples, _db.GetTargetSamples(tid));
        Assert.Equal("{\"seed\":7}", _db.GetSessionTrials(s1)[0].ExtraJson);
        var tracking = _db.GetSessions(p, "baseline", "tracking");
        Assert.Single(tracking);
        Assert.Equal("tracking", tracking[0].Module);
        Assert.Equal(2, _db.GetSessions(p).Count);
    }

    [Fact]
    public void Optimization_BlocksRoundsRecommendations_RoundTrip()
    {
        var p = NewProfile();
        var s = _db.InsertSession(new SessionRecord(p, "optimization", "x", InputQuality.VerifiedRaw, "0.5.0", 42, DateTimeOffset.UtcNow)
            { SearchMode = "fixed_dpi", Notes = "{\"sens0\":0.3}" });
        var a = _db.GetOrCreateSensitivityProfile(p, 800, 0.3);
        var b = _db.GetOrCreateSensitivityProfile(p, 800, 0.357);
        var b0 = _db.InsertOptimizationBlock(s, a, "flick", 0, "K", "baseline", 0, true);
        _db.InsertOptimizationBlock(s, b, "micro", 1, "Q", "coarse", 1, false);
        Assert.Throws<SqliteException>(() => _db.InsertOptimizationBlock(s, b, "micro", 2, "Q", "bogus", 1, false));
        _db.EndBlock(b0);

        var blocks = _db.GetBlocks(s);
        Assert.Equal(2, blocks.Count);
        Assert.Equal(("flick", "K", 0.3, "baseline", (int?)0, true, true), (blocks[0].Module, blocks[0].BlindCode, blocks[0].Sens, blocks[0].OptStage, blocks[0].BatteryIndex, blocks[0].IsAnchor, blocks[0].EndedAt != null));
        Assert.Equal(("coarse", (int?)1, false, (DateTimeOffset?)null), (blocks[1].OptStage, blocks[1].BatteryIndex, blocks[1].IsAnchor, blocks[1].EndedAt));

        var header = _db.GetSessionHeader(s)!.Value;
        Assert.Equal(42, header.Seed);
        Assert.Equal("{\"sens0\":0.3}", header.Notes);

        _db.UpsertOptimizationRound(new OptimizationRoundRecord(s, 0, "baseline", 1, "[0.3]") { Reason = "first" });
        _db.UpsertOptimizationRound(new OptimizationRoundRecord(s, 0, "baseline", 1, "[0.3]") { Reason = "again", Direction = "hold", BestSens = 0.3 });
        var rounds = _db.GetOptimizationRounds(s);
        Assert.Single(rounds);
        Assert.Equal(("again", "hold", (double?)0.3), (rounds[0].Reason, rounds[0].Direction, rounds[0].BestSens));

        _db.InsertRecommendation(new RecommendationRecord(p, s, "overall", 800, 0.33, 300) { RangeLowSens = 0.3, RangeHighSens = 0.36, Confidence = "中" });
        _db.InsertRecommendation(new RecommendationRecord(p, s, "overall", 800, 0.34, 320) { Confidence = "高" });
        _db.InsertRecommendation(new RecommendationRecord(p, s, "micro", 800, 0.3, 320));
        Assert.Throws<SqliteException>(() => _db.InsertRecommendation(new RecommendationRecord(p, s, "bogus", 800, 0.3, 1)));
        var recs = _db.GetRecommendations(p, s);
        Assert.Equal(2, recs.Count);
        var overall = recs.Single(r => r.Kind == "overall");
        Assert.Equal((0.34, "高"), (overall.Sens, overall.Confidence));
        var edpi = System.Convert.ToDouble(_db.Scalar("SELECT edpi FROM recommendation WHERE kind = 'overall'"), System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(272, edpi, 9);
    }

    [Fact]
    public void V5_TierKinds_BatteryExclusion_TrialInvalidation_Retest()
    {
        var p = NewProfile();
        var s = _db.InsertSession(new SessionRecord(p, "optimization", "x", InputQuality.VerifiedRaw, "0.6.0", 1, DateTimeOffset.UtcNow));
        var sens = _db.GetOrCreateSensitivityProfile(p, 800, 0.3);
        var b0 = _db.InsertOptimizationBlock(s, sens, "flick", 0, "A", "coarse", 3, false);
        _db.InsertOptimizationBlock(s, sens, "micro", 1, "A", "coarse", 3, false);
        _db.InsertOptimizationBlock(s, sens, "flick", 2, "B", null, 4, false, "retest");
        Assert.Throws<SqliteException>(() => _db.InsertOptimizationBlock(s, sens, "flick", 3, "B", null, 5, false, "bogus"));

        Assert.Equal(2, _db.ExcludeBattery(s, 3));
        Assert.Equal(0, _db.ExcludeBattery(s, 3));
        var blocks = _db.GetBlocks(s);
        Assert.True(blocks[0].Excluded && blocks[1].Excluded);
        Assert.False(blocks[2].Excluded);
        Assert.Equal(("retest", (string?)null), (blocks[2].OptKind, blocks[2].OptStage));

        List<RawMouseEvent> ev = [new(1_010_000, 5, 0)];
        var m = TrialAnalyzer.Analyze(new TrialInput(1, 0, 1, 0.3, 1_000_000, 1_100_000, ev));
        _db.InsertTrial(new TrialRecord(s, b0, 7, DateTimeOffset.UtcNow, 800, 0.3, 1000, 1_000_000, 1_100_000), m, ev);
        Assert.Equal(1, _db.InvalidateTrial(b0, 7, "user_redo"));
        var t = _db.GetSessionTrials(s).Single();
        Assert.Equal((false, "user_redo"), (t.Valid, t.InvalidReason));

        foreach (var k in new[] { "overall", "model", "practical", "micro", "flick" })
            _db.InsertRecommendation(new RecommendationRecord(p, s, k, 800, 0.3, 10));
        Assert.Equal(5, _db.GetRecommendations(p, s).Count);
    }

    [Fact]
    public void V6_Migration_KeepsBlocksAndTrials_AndAllowsNewModules()
    {
        var path = Path.Combine(Path.GetTempPath(), $"valsens-test-{Guid.NewGuid():N}.db");
        try
        {
            long sid, bid;
            using (var db = ValSensDatabase.Open(path))
            {
                var p = db.InsertProfile(new UserProfile { Name = "a" });
                sid = db.InsertSession(new SessionRecord(p, "baseline", "win32-rawinput", InputQuality.VerifiedRaw, "0.5.0", 1, DateTimeOffset.UtcNow));
                bid = db.InsertBlock(sid, db.GetOrCreateSensitivityProfile(p, 800, 0.35), "flick", 0, null, false);
                List<RawMouseEvent> ev = [new(1_010_000, 100, 0)];
                var m = TrialAnalyzer.Analyze(new TrialInput(5, 0, 0.75, 0.35, 1_000_000, 1_300_000, ev));
                db.InsertTrial(new TrialRecord(sid, bid, 0, DateTimeOffset.UtcNow, 800, 0.35, 1000, 1_000_000, 1_300_000), m, ev);
                db.Exec("PRAGMA user_version = 5;"); // 模擬舊版資料庫：重新開啟時會再跑一次 006 重建 block
            }
            using (var db = ValSensDatabase.Open(path))
            {
                Assert.Equal(6, db.SchemaVersion);
                Assert.Single(db.GetSessionTrials(sid));
                Assert.Equal("flick", db.GetBlocks(sid).Single().Module);
                var p = db.GetLatestProfile()!.Id;
                db.InsertBlock(sid, db.GetOrCreateSensitivityProfile(p, 800, 0.35), "preaim", 1, null, false);
                Assert.Equal(2, db.GetBlocks(sid).Count);
                // 外鍵在遷移後仍然生效
                Assert.ThrowsAny<Exception>(() => db.Exec("INSERT INTO block (session_id, sensitivity_id, module, order_index, started_at) VALUES (999, 999, 'x', 5, 'now')"));
            }
        }
        finally
        {
            foreach (var f in new[] { path, path + "-wal", path + "-shm" }) File.Delete(f);
        }
    }
}

