using System.Globalization;
using System.Text.Json;
using Raylib_cs;
using ValSens.Core.Analysis;
using ValSens.Core.Optimization;
using ValSens.Core.Testing;
using ValSens.Data;
using ValSens.Input.Windows;

namespace ValSens.App.Drills;

/// <summary>正在進行的一個 battery（同一 sens 的甩槍 → 微調 → 小目標 → 追蹤）。</summary>
internal sealed class ActiveBattery(PlannedBlock block, int batteryIndex, BlockBattery battery, int blockSeed)
{
    public static readonly string[] Modules = ["flick", "micro", "precision", "tracking"];
    public static string[] ModuleNames => [L.T("甩槍"), L.T("微調"), L.T("小目標"), L.T("追蹤")];

    public PlannedBlock Block { get; } = block;
    public int BatteryIndex { get; } = batteryIndex;
    public BlockBattery Battery { get; } = battery;
    public int BlockSeed { get; } = blockSeed;
    /// <summary>目前進行到第幾個模組（0–3；4 = 完成）。</summary>
    public int ModuleIndex { get; set; }
    public List<TrialMetrics> Flick { get; } = [];
    public List<TrialMetrics> Micro { get; } = [];
    public List<TrialMetrics> Precision { get; } = [];
    public List<TrackingMetrics> Tracking { get; } = [];
    public BlockData Data => new(Flick, Micro, Precision, Tracking);
}

/// <summary>
/// 一次靈敏度最佳化（模式 A：固定 DPI，搜尋 sens）的狀態。
/// 所有決策都只依賴資料庫中已完成的 battery，因此可以隨時中斷、之後接續，結果完全由資料決定。
/// 遊戲設定不會被修改：候選靈敏度只套用在本工具的測試場景中（counts × sens × 0.07°）。
/// </summary>
internal sealed class OptimizationRun
{
    /// <summary>2：加入時間校正（熱身 / 疲勞）與點擊偏移訊號。3：搜尋範圍依上下限檢查限制。</summary>
    public const int AlgorithmVersion = 3;
    public const double RestEveryMinutes = 8;
    /// <summary>兩個 battery 間隔超過此分鐘數，視為「中途休息過」，疲勞時間軸不累加整段空白。</summary>
    private const double GapCapMinutes = 3;

    private readonly AppHost _app;
    private readonly List<CompletedBlock> _done = [];
    private DateTimeOffset? _lastBatteryEnd;
    private double _minutes;

    public long SessionId { get; }
    public OptimizationContext Context { get; }
    public double Dpi { get; }
    public OptStage Stage { get; private set; }
    public StagePlan Plan { get; private set; } = null!;
    /// <summary>本階段已完成的 battery 數（= Plan.Blocks 的索引）。</summary>
    public int StageProgress { get; private set; }
    public IReadOnlyList<CompletedBlock> Done => _done;
    public RoundSummary? LastRound { get; private set; }
    public bool Quick { get; }

    /// <summary>整個最佳化固定使用同一個追蹤速度（建立時決定，存在 session）。</summary>
    public TrackingLevel TrackingLevel { get; private init; } = TrackingLevel.Medium;

    private OptimizationRun(AppHost app, long sessionId, OptimizationContext ctx, double dpi, bool quick)
    {
        _app = app;
        SessionId = sessionId;
        Context = ctx;
        Dpi = dpi;
        Quick = quick;
    }

    public int BatteriesDone => _done.Count;
    /// <summary>估計總共的 battery 數（baseline 2 + 粗搜 5 + 縮小約 5 + 精搜 3 + 驗證 4）。</summary>
    public int BatteriesEstimate => System.Math.Max(_done.Count + (Plan?.Blocks.Count ?? 0) - StageProgress, 19);
    public PlannedBlock? NextBlock => Stage == OptStage.Done || StageProgress >= Plan.Blocks.Count ? null : Plan.Blocks[StageProgress];

    public static string StageName(OptStage s) => s switch
    {
        OptStage.Baseline => L.T("基準"),
        OptStage.Coarse => L.T("粗搜"),
        OptStage.Bracket => L.T("縮小範圍"),
        OptStage.Fine => L.T("精搜"),
        OptStage.Validation => L.T("盲測驗證"),
        _ => L.T("完成"),
    };

    private static string StageKey(OptStage s) => s.ToString().ToLowerInvariant();

    // ------------------------------------------------------------ 建立 / 載入

    public static OptimizationRun Create(AppHost app, bool quick = false)
    {
        var b = app.Baseline!;
        var seed = Environment.TickCount & 0x3FFFFFFF;
        var limits = Reanalysis.LatestLimits(app);
        var ctx = OptimizationContext.Create(b.Sens, seed, usableCm: app.Profile?.UsableDistanceCm, dpi: app.MeasuredDpi ?? b.Dpi, limits: limits);
        var level = app.Settings.TrackingLevel;
        var notes = JsonSerializer.Serialize(new { sens0 = ctx.Sens0, min = ctx.MinSens, max = ctx.MaxSens, dpi = b.Dpi, quick, algorithm = AlgorithmVersion, tracking_level = (int)level,
            limits_floor = ctx.FloorFromLimits, limits_ceiling = ctx.CeilingFromLimits });
        var quality = app.CurrentQuality();
        var id = app.Db(db => db.InsertSession(new SessionRecord(app.Profile!.Id, "optimization", RawInputCapture.BackendName, quality,
            AppHost.AppVersion, seed, DateTimeOffset.UtcNow)
        {
            SearchMode = "fixed_dpi",
            Notes = notes,
            MeasuredPollingHz = double.IsFinite(app.RecentHz) ? app.RecentHz : null,
            ScreenWidth = AppHost.W,
            ScreenHeight = AppHost.H,
            RefreshRateHz = Raylib.GetMonitorRefreshRate(Raylib.GetCurrentMonitor()),
        }));
        Log.Info($"建立最佳化 session {id} seed {seed} 範圍 {ctx.MinSens}–{ctx.MaxSens} quick {quick}");
        var run = new OptimizationRun(app, id, ctx, b.Dpi, quick) { TrackingLevel = level };
        run.Stage = OptStage.Baseline;
        run.Plan = Planner.Next(OptStage.Baseline, ctx, []);
        return run;
    }

    /// <summary>找出最近一次尚未完成的最佳化 session。</summary>
    public static SessionInfo? FindUnfinished(AppHost app)
        => app.Profile == null ? null : app.Db(db => db.GetSessions(app.Profile.Id, "optimization")).FirstOrDefault() is { Completed: false } s ? s : null;

    public static SessionInfo? FindLatestCompleted(AppHost app)
        => app.Profile == null ? null : app.Db(db => db.GetSessions(app.Profile.Id, "optimization")).FirstOrDefault(s => s.Completed);

    /// <summary>從資料庫重建：只採用 4 個模組都完成的 battery，重新分析原始輸入。</summary>
    public static OptimizationRun Load(AppHost app, long sessionId)
    {
        var (seed, notes, _, _) = app.Db(db => db.GetSessionHeader(sessionId))!.Value;
        using var doc = JsonDocument.Parse(notes ?? "{}");
        var root = doc.RootElement;
        double Get(string k, double fb) => root.TryGetProperty(k, out var v) ? v.GetDouble() : fb;
        var sens0 = Get("sens0", app.Baseline!.Sens);
        bool Flag(string k) => root.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.True;
        var ctx = new OptimizationContext(sens0, Get("min", sens0 * 0.6), Get("max", sens0 * 1.6), new ScoreWeights(), (int)seed)
        {
            FloorFromLimits = Flag("limits_floor"),
            CeilingFromLimits = Flag("limits_ceiling"),
        };
        var quick = root.TryGetProperty("quick", out var q) && q.GetBoolean();
        // 舊版（沒有記錄追蹤速度）使用的是「快」
        var run = new OptimizationRun(app, sessionId, ctx, Get("dpi", app.Baseline.Dpi), quick) { TrackingLevel = (TrackingLevel)(int)Get("tracking_level", (int)TrackingLevel.Fast) };

        var (blocks, trials) = app.Db(db => (db.GetBlocks(sessionId), db.GetSessionTrials(sessionId)));
        var byBlock = trials.Where(t => t.Valid && !t.IsWarmup && !t.TimedOut).GroupBy(t => t.BlockId).ToDictionary(g => g.Key, g => g.ToList());
        // 作廢的 block 不採用；加測（opt_kind = retest）的 battery 也納入
        var batteries = blocks.Where(b => b.BatteryIndex != null && !b.Excluded && (b.OptStage != null || b.OptKind == "retest"))
            .GroupBy(b => b.BatteryIndex!.Value).OrderBy(g => g.Key)
            .Where(g => ActiveBattery.Modules.All(m => g.Any(b => b.Module == m && b.EndedAt != null)))
            .ToList();
        foreach (var g in batteries)
        {
            List<StoredTrial> Of(string module)
            {
                var blk = g.Last(b => b.Module == module && b.EndedAt != null);
                return byBlock.TryGetValue(blk.Id, out var l) ? l : [];
            }
            var data = new BlockData(
                Of("flick").Select(t => TrialAnalyzer.Analyze(t.Input)).ToList(),
                Of("micro").Select(t => TrialAnalyzer.Analyze(t.Input)).ToList(),
                Of("precision").Select(t => TrialAnalyzer.Analyze(t.Input)).ToList(),
                app.Db(db => Of("tracking").Select(t => Reanalysis.Tracking(db, t)).ToList()));
            var first = g.First();
            var stage = first.OptStage != null ? Enum.Parse<OptStage>(first.OptStage, ignoreCase: true) : OptStage.Retest;
            run.AddCompleted(stage, first.Sens, data, first.BlindCode ?? "", g.Min(b => b.StartedAt), g.Max(b => b.EndedAt!.Value), g.Key);
        }

        // 目前階段：從 baseline 開始，依序重算計畫；完成的階段就往下走
        // 優先採用上一輪寫入資料庫的「下一輪候選」，避免重新分析的浮點差異改變計畫
        var rounds = app.Db(db => db.GetOptimizationRounds(sessionId)).ToDictionary(r => r.RoundIndex);
        run.Stage = OptStage.Baseline;
        while (true)
        {
            var before = run._done.Where(b => b.Stage < run.Stage).ToList();
            run.Plan = Planner.Next(run.Stage, ctx, before);
            if (run.Stage > OptStage.Baseline && rounds.TryGetValue((int)run.Stage - 1, out var prev) && prev.NextCandidatesJson is { } nj)
            {
                using var nd = JsonDocument.Parse(nj);
                var stored = nd.RootElement.EnumerateArray()
                    .Select(e => new PlannedBlock(e.GetProperty("sens").GetDouble(), e.GetProperty("code").GetString() ?? "", false))
                    .Select(b => b with { IsAnchor = Evaluation.SameSens(b.Sens, ctx.Sens0) }).ToList();
                if (stored.Count > 0 || run.Stage == OptStage.Done) run.Plan = run.Plan with { Blocks = stored };
            }
            run.StageProgress = run._done.Count(b => b.Stage == run.Stage);
            if (run.StageProgress < run.Plan.Blocks.Count || run.Stage == OptStage.Done) break;
            run.LastRound = Planner.Summarize(run.Stage, ctx, run._done);
            run.Stage = Planner.After(run.Stage);
        }
        Log.Info($"載入最佳化 session {sessionId}：{run._done.Count} 個 battery，階段 {run.Stage} {run.StageProgress}/{run.Plan.Blocks.Count}");
        return run;
    }

    private readonly List<int> _doneIndex = [];

    private void AddCompleted(OptStage stage, double sens, BlockData data, string code, DateTimeOffset start, DateTimeOffset end, int batteryIndex)
    {
        _doneIndex.Add(batteryIndex);
        if (_lastBatteryEnd is { } last) _minutes += System.Math.Min(GapCapMinutes, System.Math.Max(0, (start - last).TotalMinutes));
        _minutes += (end - start).TotalMinutes;
        _lastBatteryEnd = end;
        _done.Add(new CompletedBlock(stage, sens, _minutes, data, code));
    }

    // ------------------------------------------------------------ 執行

    public ActiveBattery BeginBattery()
    {
        var pb = (_retest ?? NextBlock) ?? throw new InvalidOperationException("沒有待測的 battery");
        // battery 編號取資料庫中最大值 + 1：中斷或作廢的編號不重複使用
        var index = _app.Db(db => db.GetBlocks(SessionId)).Select(b => b.BatteryIndex ?? -1).DefaultIfEmpty(-1).Max() + 1;
        var blockSeed = unchecked(Context.Seed * 7919 + index * 104729);
        var battery = BlockBattery.Create(Context.Seed, blockSeed);
        if (Quick) battery = Shrink(battery);
        Log.Info($"battery {index}：{Stage} 候選 {pb.BlindCode} sens {pb.Sens}");
        return new ActiveBattery(pb, index, battery, blockSeed);
    }

    /// <summary>自動測試用的縮短版（每模組少量目標），流程與資料寫入完全相同。</summary>
    private static BlockBattery Shrink(BlockBattery b) => b with
    {
        FlickWarmup = b.FlickWarmup.Take(1).ToList(),
        Flick = b.Flick.Take(6).ToList(),
        Micro = b.Micro.Take(4).ToList(),
        Precision = b.Precision.Take(3).ToList(),
        TrackingSeeds = b.TrackingSeeds.Take(1).ToList(),
    };

    /// <summary>為 battery 中目前的模組建立資料庫 block 與測驗元件。</summary>
    public Drill CreateDrill(ActiveBattery a)
    {
        var module = ActiveBattery.Modules[a.ModuleIndex];
        var pb = a.Block;
        var orderIndex = 0;
        var blockId = _app.Db(db =>
        {
            orderIndex = db.GetBlocks(SessionId).Select(b => b.OrderIndex).DefaultIfEmpty(-1).Max() + 1;
            var sensId = db.GetOrCreateSensitivityProfile(_app.Profile!.Id, Dpi, pb.Sens, isBaseline: Evaluation.SameSens(pb.Sens, Context.Sens0));
            return _retest != null
                ? db.InsertOptimizationBlock(SessionId, sensId, module, orderIndex, pb.BlindCode, null, a.BatteryIndex, pb.IsAnchor, "retest")
                : db.InsertOptimizationBlock(SessionId, sensId, module, orderIndex, pb.BlindCode, StageKey(Stage), a.BatteryIndex, pb.IsAnchor);
        });
        var ctx = new DrillContext(_app, Dpi, pb.Sens, _app.Baseline!.PollingRateHz, SessionId, blockId, a.BlockSeed + a.ModuleIndex);
        CurrentBlockId = blockId;
        var b = a.Battery;
        return module switch
        {
            "flick" => new TargetDrill(ctx, TargetModule.Flick, [.. b.FlickWarmup, .. b.Flick], maxRetries: 4),
            "micro" => new TargetDrill(ctx, TargetModule.Micro, b.Micro, maxRetries: 3),
            "precision" => new TargetDrill(ctx, TargetModule.Precision, b.Precision, maxRetries: 2),
            _ => new TrackingDrill(ctx, b.TrackingSeeds, 0, TrackingOptions.For(TrackingLevel) with { DurationMs = Quick ? 3000 : BlockBattery.TrackingDurationMs },
                TrackingLevel.ToString().ToLowerInvariant(), b.TrackingMirror),
        };
    }

    public long CurrentBlockId { get; private set; }

    /// <summary>目前模組完成：結束 block、收集結果；回傳 battery 是否全部完成。</summary>
    public bool CompleteModule(ActiveBattery a, Drill d)
    {
        _app.FlushWrites();
        var id = CurrentBlockId;
        _app.Db(db => db.EndBlock(id));
        switch (d)
        {
            case TargetDrill t when t.Module == "flick": a.Flick.AddRange(t.Results); break;
            case TargetDrill t when t.Module == "micro": a.Micro.AddRange(t.Results); break;
            case TargetDrill t: a.Precision.AddRange(t.Results); break;
            case TrackingDrill k: a.Tracking.AddRange(k.Results); break;
        }
        a.ModuleIndex++;
        if (a.ModuleIndex < ActiveBattery.Modules.Length) return false;

        var blocks = _app.Db(db => db.GetBlocks(SessionId)).Where(b => b.BatteryIndex == a.BatteryIndex).ToList();
        AddCompleted(_retest != null ? OptStage.Retest : Stage, a.Block.Sens, a.Data, a.Block.BlindCode,
            blocks.Min(b => b.StartedAt), blocks.Max(b => b.EndedAt ?? DateTimeOffset.UtcNow), a.BatteryIndex);
        if (_retest != null) _retest = null;
        else StageProgress++;
        return true;
    }

    /// <summary>中止進行中的模組：block 結束但 battery 不完整，不會被採用（之後重測整個 battery）。</summary>
    public void AbortModule()
    {
        _app.FlushWrites();
        var id = CurrentBlockId;
        if (id > 0) _app.Db(db => db.EndBlock(id));
    }

    // ------------------------------------------------------------ 重測

    private PlannedBlock? _retest;

    /// <summary>是否可以作廢上一組：上一組屬於目前階段（階段還沒結束）。</summary>
    public bool CanDiscardLast => _retest == null && _done.Count > 0
        && ((_done[^1].Stage == Stage && StageProgress > 0) || _done[^1].Stage == OptStage.Retest);

    /// <summary>作廢上一組（例如誤點、分心）：資料保留但不採用，這一組會重新排在下一組。</summary>
    public void DiscardLast()
    {
        if (!CanDiscardLast) return;
        var index = _doneIndex[^1];
        _app.Db(db => db.ExcludeBattery(SessionId, index));
        var last = _done[^1];
        _done.RemoveAt(_done.Count - 1);
        _doneIndex.RemoveAt(_doneIndex.Count - 1);
        if (last.Stage == OptStage.Retest) BeginRetest(last.Sens); // 加測的那組作廢 → 同一個靈敏度再加測
        else StageProgress--;
        Log.Info($"使用者作廢 battery {index}");
    }

    /// <summary>最佳化完成後加測某個靈敏度一組（例如某組分數被失誤拉低）。用新的盲測代號。</summary>
    public void BeginRetest(double sens)
    {
        var used = _done.Select(b => b.BlindCode).ToHashSet();
        var code = "ABCDEFGHJKLMNPQRSTUVWXYZ".Select(c => c.ToString()).FirstOrDefault(c => !used.Contains(c)) ?? "Z";
        _retest = new PlannedBlock(sens, code, Evaluation.SameSens(sens, Context.Sens0));
        Log.Info($"加測 sens {sens} 代號 {code}");
    }

    public bool Retesting => _retest != null;

    public bool StageComplete => Stage != OptStage.Done && StageProgress >= Plan.Blocks.Count;

    /// <summary>階段結束：彙總、寫入 optimization_round，規劃下一階段。</summary>
    public RoundSummary FinishStage()
    {
        var summary = Planner.Summarize(Stage, Context, _done);
        var finished = Stage;
        Stage = Planner.After(Stage);
        Plan = Planner.Next(Stage, Context, _done);
        StageProgress = 0;
        LastRound = summary;
        var codes = CodeMap();
        var record = new OptimizationRoundRecord(SessionId, (int)finished, StageKey(finished), AlgorithmVersion,
            JsonSerializer.Serialize(_done.Where(b => b.Stage == finished).Select(b => new { sens = b.Sens, code = b.BlindCode })))
        {
            ResultsJson = JsonSerializer.Serialize(summary.Candidates.Select(c => new
            {
                sens = c.Sens, code = codes.GetValueOrDefault(System.Math.Round(c.Sens, 4)), blocks = c.Blocks, trials = c.Trials,
                overall = Round(c.Overall), ci_low = Round(c.OverallCi.Low), ci_high = Round(c.OverallCi.High), rank_score = Round(c.RankScore),
                penalty = Round(c.Penalty), dominated = c.Dominated, scores = c.Scores.ToArray().Select(Round),
                over_rate = Round(c.OverRate), under_rate = Round(c.UnderRate), mean_error = Round(c.MeanError),
            })),
            BestSens = summary.BestSens,
            WorstSens = summary.WorstSens,
            Direction = summary.Direction > 0 ? "increase" : summary.Direction < 0 ? "decrease" : "hold",
            NextCandidatesJson = JsonSerializer.Serialize(Plan.Blocks.Select(b => new { sens = b.Sens, code = b.BlindCode })),
            Reason = summary.Reason + " " + string.Join(" ", summary.Signals) + (Stage == OptStage.Done ? "" : L.T(" 下一步：") + Plan.Reason),
        };
        _app.Db(db => db.UpsertOptimizationRound(record));
        Log.Info($"階段 {finished} 完成：best {summary.BestSens} dir {summary.Direction}；下一階段 {Stage} {Plan.Blocks.Count} 個 battery");
        return summary;
    }

    private static double? Round(double v) => double.IsFinite(v) ? System.Math.Round(v, 3) : null;

    /// <summary>sens → 最近一次使用的盲測代號（顯示用）。</summary>
    public Dictionary<double, string> CodeMap()
    {
        var map = new Dictionary<double, string>();
        foreach (var b in _done) map[System.Math.Round(b.Sens, 4)] = b.BlindCode;
        return map;
    }

    /// <summary>全部完成：計算三種建議並寫入資料庫，session 標記完成。</summary>
    public List<Recommendation> Complete()
    {
        var recs = Planner.Recommend(Context, _done);
        var cands = Evaluation.EvaluateAll(_done, Context.Sens0, Context.Weights);
        foreach (var r in recs)
        {
            // 「② 綜合推算」可能落在兩個測過的值之間：統計數字取最接近的實測候選
            var c = cands.MinBy(x => System.Math.Abs(System.Math.Log(x.Sens / r.Sens)))!;
            var record = new RecommendationRecord(_app.Profile!.Id, SessionId, r.Kind, Dpi, r.Sens, c.Trials)
            {
                MeanErrorDeg = Finite(c.MeanError),
                OverflickRate = Finite(c.OverRate),
                UnderflickRate = Finite(c.UnderRate),
                MicroAccuracy = Finite(c.Scores.Micro),
                TrackingAccuracy = Finite(c.Scores.Tracking),
                Consistency = Finite(c.Scores.Consistency),
                CiLow = Finite(r.ScoreCi.Low),
                CiHigh = Finite(r.ScoreCi.High),
                RangeLowSens = r.RangeLow,
                RangeHighSens = r.RangeHigh,
                Confidence = r.Confidence,
                DetailsJson = JsonSerializer.Serialize(new { score = Round(r.Score), explanation = r.Explanation, algorithm = AlgorithmVersion, quick = Quick }),
            };
            _app.Db(db => db.InsertRecommendation(record));
        }
        _app.Db(db => db.EndSession(SessionId, completed: true));
        Log.Info("最佳化完成：" + string.Join("；", recs.Select(r => string.Create(CultureInfo.InvariantCulture, $"{r.Kind} {r.Sens} ({r.Confidence})"))));
        return recs;
    }

    private static double? Finite(double v) => double.IsFinite(v) ? v : null;

    public DriftAnalysis Drift()
        => DriftAnalysis.Of(_done, Context.Sens0, Evaluation.ReferenceOf(_done, Context.Sens0), Context.Weights);
}
