using ValSens.Core.Math;

namespace ValSens.Core.Optimization;

/// <summary>最佳化設定。MinSens / MaxSens 為搜尋範圍（已含個人化限制）。</summary>
public sealed record OptimizationContext(double Sens0, double MinSens, double MaxSens, ScoreWeights Weights, int Seed)
{
    /// <summary>範圍是否被「上下限檢查」限制（說明用）。</summary>
    public bool FloorFromLimits { get; init; }
    public bool CeilingFromLimits { get; init; }

    /// <summary>
    /// 預設範圍 sens0 × [0.6, 1.6]。個人化限制（原始靈敏度永遠在範圍內，因為它是錨點）：
    /// 1. 「上下限檢查」的穩定度上限與滑鼠墊下限（實測，優先）；
    /// 2. 沒有實測下限時，用設定中填的可用移動距離：轉 180° 所需距離不超過它。
    /// </summary>
    public static OptimizationContext Create(double sens0, int seed, ScoreWeights? weights = null, double? usableCm = null, double? dpi = null,
        Analysis.SensLimits? limits = null)
    {
        var min = sens0 * 0.6;
        var max = sens0 * 1.6;
        var floorFromLimits = false;
        var ceilingFromLimits = false;
        if (limits?.MinSens is { } lf)
        {
            floorFromLimits = lf > min;
            min = System.Math.Max(min, System.Math.Min(lf, sens0));
        }
        else if (usableCm is > 0 && dpi is > 0)
        {
            // cm/180 = cm/360 / 2 ≤ usable → sens ≥ SensForCmPer360(dpi, 2 × usable)
            var floor = SensitivityModel.SensForCmPer360(dpi.Value, 2 * usableCm.Value);
            min = System.Math.Max(min, System.Math.Min(floor, sens0));
        }
        if (limits?.MaxSens is { } lc)
        {
            ceilingFromLimits = lc < max;
            max = System.Math.Min(max, System.Math.Max(lc, sens0));
        }
        return new OptimizationContext(sens0, System.Math.Round(SensitivityModel.RoundToGameStep(min), 4), System.Math.Round(SensitivityModel.RoundToGameStep(max), 4), weights ?? new ScoreWeights(), seed)
        {
            FloorFromLimits = floorFromLimits,
            CeilingFromLimits = ceilingFromLimits,
        };
    }

    public double ToX(double sens) => System.Math.Log(sens / Sens0);
    public double FromX(double x) => System.Math.Round(SensitivityModel.RoundToGameStep(System.Math.Clamp(Sens0 * System.Math.Exp(x), MinSens, MaxSens)), 4);
}

/// <summary>一個要測的 block。BlindCode 是盲測時顯示的代號。</summary>
public sealed record PlannedBlock(double Sens, string BlindCode, bool IsAnchor);

public sealed record StagePlan(OptStage Stage, IReadOnlyList<PlannedBlock> Blocks, string Reason);

/// <summary>每一輪（階段）結束後的輸出（寫入 optimization_round）。</summary>
public sealed record RoundSummary(
    OptStage Stage,
    IReadOnlyList<CandidateResult> Candidates,
    double BestSens,
    double WorstSens,
    /// <summary>+1 = 建議提高、-1 = 降低、0 = 維持。</summary>
    int Direction,
    IReadOnlyList<string> Signals,
    DriftAnalysis Drift,
    string Reason);

public sealed record Recommendation(
    string Kind,
    double Sens,
    double Score,
    ConfidenceInterval ScoreCi,
    /// <summary>與它表現相近（CI 重疊）的靈敏度範圍。</summary>
    double RangeLow,
    double RangeHigh,
    string Confidence,
    string Explanation);

/// <summary>
/// 五個階段的規劃器：Baseline → 粗搜 → 縮小 → 精搜（GP + EI）→ ABBA 驗證。
/// 只依賴已完成的 block，因此可以中斷、隔天繼續，結果完全由資料決定。
/// </summary>
public static class Planner
{
    public static readonly double[] CoarseFactors = [0.70, 0.84, 1.00, 1.19, 1.41];
    /// <summary>候選間最小差距（3%）：更小的差異需要極多試驗才分得出來。</summary>
    public const double MinStep = 0.03;
    public const double GpLength = 0.18;

    public static StagePlan Next(OptStage stage, OptimizationContext ctx, IReadOnlyList<CompletedBlock> done)
    {
        // 不用 HashCode.Combine：它每個行程的種子不同，同樣的資料會排出不同的計畫
        var rng = new Random(unchecked(ctx.Seed * 1_000_003 + (int)stage * 7919 + done.Count * 104_729));
        var codes = new BlindCodes(rng, done.Select(b => b.BlindCode));
        switch (stage)
        {
            case OptStage.Baseline:
                return new StagePlan(stage, [new(ctx.Sens0, codes.For(ctx.Sens0), true), new(ctx.Sens0, codes.For(ctx.Sens0), true)],
                    L.T("以原始靈敏度測 2 個 block，作為所有比較的基準（速度分數也以此為 50 分）。"));
            case OptStage.Coarse:
            {
                var s = CoarseFactors.Select(f => ctx.FromX(System.Math.Log(f))).Distinct().ToList();
                return new StagePlan(stage, Shuffle(s, rng).Select(x => new PlannedBlock(x, codes.For(x), Evaluation.SameSens(x, ctx.Sens0))).ToList(),
                    L.T("粗搜：原始靈敏度 ×0.70 / 0.84 / 1.00 / 1.19 / 1.41，隨機順序、盲測。"));
            }
            case OptStage.Bracket:
                return Bracket(ctx, done, rng, codes);
            case OptStage.Fine:
                return Fine(ctx, done, rng, codes);
            case OptStage.Validation:
                return Validation(ctx, done, rng, codes);
            default:
                return new StagePlan(OptStage.Done, [], L.T("已完成。"));
        }
    }

    public static OptStage After(OptStage s) => s == OptStage.Done ? OptStage.Done : s + 1;

    // ------------------------------------------------------------ 階段 2：縮小區間

    private static StagePlan Bracket(OptimizationContext ctx, IReadOnlyList<CompletedBlock> done, Random rng, BlindCodes codes)
    {
        var c = Evaluation.EvaluateAll(done, ctx.Sens0, ctx.Weights);
        var best = Best(c);
        // 可能最佳區：上信賴界 ≥ 最佳候選的下信賴界
        var zone = c.Where(x => !double.IsFinite(x.OverallCi.High) || !double.IsFinite(best.OverallCi.Low) || x.OverallCi.High >= best.OverallCi.Low)
            .Select(x => ctx.ToX(x.Sens)).ToList();
        var lo = zone.Min();
        var hi = zone.Max();
        var tested = c.Select(x => ctx.ToX(x.Sens)).ToList();
        // 最佳在已測範圍邊緣：往外延伸半步
        if (System.Math.Abs(ctx.ToX(best.Sens) - tested.Min()) < 1e-9) lo -= 0.09;
        if (System.Math.Abs(ctx.ToX(best.Sens) - tested.Max()) < 1e-9) hi += 0.09;
        lo = System.Math.Max(lo, ctx.ToX(ctx.MinSens));
        hi = System.Math.Min(hi, ctx.ToX(ctx.MaxSens));
        if (hi - lo < 0.12)
        {
            var mid = (lo + hi) / 2;
            lo = System.Math.Max(mid - 0.09, ctx.ToX(ctx.MinSens));
            hi = System.Math.Min(mid + 0.09, ctx.ToX(ctx.MaxSens));
        }

        var picks = new List<double>();
        // 二次曲線頂點（若在區間內）優先
        var vertex = QuadraticVertex(c.Select(x => ctx.ToX(x.Sens)).ToList(), c.Select(x => x.Overall).ToList());
        if (vertex is { } v && v > lo && v < hi) TryAdd(picks, ctx.FromX(v), c, ctx);
        for (var i = 1; picks.Count < 3 && i <= 8; i++)
            foreach (var f in new[] { 0.25, 0.5, 0.75, 0.125, 0.375, 0.625, 0.875 })
            {
                if (picks.Count >= 3) break;
                TryAdd(picks, ctx.FromX(lo + f * (hi - lo)), c, ctx);
            }

        var blocks = picks.Select(s => new PlannedBlock(s, codes.For(s), false)).ToList();
        blocks.Add(new PlannedBlock(best.Sens, codes.For(best.Sens), Evaluation.SameSens(best.Sens, ctx.Sens0))); // 重測目前最佳
        if (!Evaluation.SameSens(best.Sens, ctx.Sens0)) blocks.Add(new PlannedBlock(ctx.Sens0, codes.For(ctx.Sens0), true)); // 錨點
        return new StagePlan(OptStage.Bracket, Shuffle(blocks, rng),
            L.F("縮小區間：可能最佳區約 {0:0.###}–{1:0.###}，加測 {2} 點，並重測目前最佳與原始靈敏度（錨點，偵測疲勞）。", ctx.FromX(lo), ctx.FromX(hi), picks.Count));
    }

    // ------------------------------------------------------------ 階段 3：精搜（GP + EI）

    private static StagePlan Fine(OptimizationContext ctx, IReadOnlyList<CompletedBlock> done, Random rng, BlindCodes codes)
    {
        var c = Evaluation.EvaluateAll(done, ctx.Sens0, ctx.Weights);
        var gp = FitGp(ctx, done, c);
        var best = c.Max(x => x.RankScore);
        var picks = new List<double>();
        var pseudo = new List<(double X, double Y)>();
        for (var k = 0; k < 2; k++)
        {
            var g = pseudo.Count == 0 ? gp : FitGp(ctx, done, c, pseudo);
            double bestX = double.NaN, bestEi = -1;
            for (var x = ctx.ToX(ctx.MinSens); x <= ctx.ToX(ctx.MaxSens) + 1e-9; x += 0.005)
            {
                var s = ctx.FromX(x);
                if (TooClose(s, picks, c)) continue;
                var ei = g.ExpectedImprovement(x, best);
                if (ei > bestEi)
                {
                    bestEi = ei;
                    bestX = x;
                }
            }
            if (!double.IsFinite(bestX)) break;
            var sens = ctx.FromX(bestX);
            picks.Add(sens);
            pseudo.Add((bestX, g.Predict(bestX).Mean)); // kriging believer：假設觀測到預測平均，再選下一點
        }
        var blocks = picks.Select(s => new PlannedBlock(s, codes.For(s), false)).ToList();
        blocks.Add(new PlannedBlock(ctx.Sens0, codes.For(ctx.Sens0), true));
        var (bm, _) = gp.Predict(ctx.ToX(Best(c).Sens));
        return new StagePlan(OptStage.Fine, Shuffle(blocks, rng),
            L.F("精搜：以 Gaussian Process 擬合分數曲線（目前最佳預測 {0:0.0} 分），用 Expected Improvement 選出最可能更好的 {1} 點，加上錨點。", bm, picks.Count));
    }

    public static GaussianProcess FitGp(OptimizationContext ctx, IReadOnlyList<CompletedBlock> done, IReadOnlyList<CandidateResult> c,
        IReadOnlyList<(double X, double Y)>? extra = null)
    {
        var xs = new List<double>();
        var ys = new List<double>();
        foreach (var cand in c)
            foreach (var s in cand.BlockScores.Where(double.IsFinite))
            {
                xs.Add(ctx.ToX(cand.Sens));
                ys.Add(s - cand.Penalty);
            }
        if (extra != null)
            foreach (var (x, y) in extra)
            {
                xs.Add(x);
                ys.Add(y);
            }
        // 雜訊：同一候選 block 間的變異（合併）；資料不足時用 16（SD 4 分）
        var within = c.Where(x => x.BlockScores.Count(double.IsFinite) >= 2)
            .Select(x => System.Math.Pow(Statistics.StdDev(x.BlockScores.Where(double.IsFinite).ToArray()), 2)).ToList();
        var noise = within.Count > 0 ? System.Math.Max(4, within.Average()) : 16;
        var signal = System.Math.Max(25, ys.Count > 1 ? System.Math.Pow(Statistics.StdDev(ys), 2) : 25);
        return new GaussianProcess(xs, ys, GpLength, signal, noise);
    }

    // ------------------------------------------------------------ 階段 4：ABBA 驗證

    private static StagePlan Validation(OptimizationContext ctx, IReadOnlyList<CompletedBlock> done, Random rng, BlindCodes codes)
    {
        var (a, b) = Finalists(ctx, done);
        // 盲測：兩者用新的代號 X / Y，A/B 的先後隨機
        if (rng.Next(2) == 0) (a, b) = (b, a);
        var ca = codes.Fresh();
        var cb = codes.Fresh();
        return new StagePlan(OptStage.Validation,
            [new(a, ca, Evaluation.SameSens(a, ctx.Sens0)), new(b, cb, Evaluation.SameSens(b, ctx.Sens0)),
             new(b, cb, Evaluation.SameSens(b, ctx.Sens0)), new(a, ca, Evaluation.SameSens(a, ctx.Sens0))],
            L.T("驗證：目前最佳與對照組（原始靈敏度；若原始就是最佳，則與第二名比較）以 ABBA 順序盲測，抵銷順序與疲勞效應。"));
    }

    /// <summary>驗證的兩個候選：最佳 vs 原始（若最佳就是原始，則 vs 第二名）。</summary>
    public static (double Best, double Other) Finalists(OptimizationContext ctx, IReadOnlyList<CompletedBlock> done)
    {
        var c = Evaluation.EvaluateAll(done, ctx.Sens0, ctx.Weights);
        var ranked = Rank(c);
        var best = ranked[0].Sens;
        var other = Evaluation.SameSens(best, ctx.Sens0) ? (ranked.Count > 1 ? ranked[1].Sens : ctx.Sens0) : ctx.Sens0;
        return (best, other);
    }

    // ------------------------------------------------------------ 輸出

    /// <summary>排序：先排除被支配的候選，再依 RankScore；只有 1 個 block 的候選略為降權（較不可靠）。</summary>
    public static List<CandidateResult> Rank(IReadOnlyList<CandidateResult> c)
        => c.OrderBy(x => x.Dominated).ThenByDescending(x => x.RankScore - (x.Blocks < 2 ? 1.0 : 0)).ToList();

    public static CandidateResult Best(IReadOnlyList<CandidateResult> c) => Rank(c)[0];

    /// <summary>信心等級是代碼（存進資料庫、用來比較），顯示時才翻譯。</summary>
    public static string ConfidenceLabel(string? code) => code switch
    {
        "高" => L.T("高"),
        "中" => L.T("中"),
        "低（表現相近）" => L.T("低（表現相近）"),
        null or "" => "—",
        _ => L.T("低"),
    };

    public static RoundSummary Summarize(OptStage stage, OptimizationContext ctx, IReadOnlyList<CompletedBlock> done)
    {
        var c = Evaluation.EvaluateAll(done, ctx.Sens0, ctx.Weights);
        var reference = Evaluation.ReferenceOf(done, ctx.Sens0);
        var drift = DriftAnalysis.Of(done, ctx.Sens0, reference, ctx.Weights);
        // 還沒有任何完成的組：沒有可比較的候選
        if (c.Count == 0) return new RoundSummary(stage, c, ctx.Sens0, ctx.Sens0, 0, [], drift, L.T("候選不足，無法比較。"));
        var ranked = Rank(c);
        var best = ranked[0];
        var worst = c.OrderBy(x => x.RankScore).First();
        var (dir, signals) = Direction(ctx, c, best);
        if (LimitsNote(ctx) is { Length: > 0 } limitsNote) signals.Insert(0, limitsNote);
        var trend = Evaluation.TrendOf(done, ctx.Sens0, reference, ctx.Weights);
        if (trend.Active)
            signals.Insert(0, L.F("原始靈敏度的分數隨時間{0}（每 10 分鐘 {1:+0.0;-0.0} 分），各候選分數已依測試時間校正（最多 ±{2:0} 分）。",
                trend.SlopePerMinute > 0 ? L.T("上升（熱身）") : L.T("下降（疲勞）"), trend.SlopePerMinute * 10, TimeTrend.MaxAdjust));
        var reason = stage == OptStage.Baseline
            ? L.F("基準完成：總分 {0:0.0}（{1} 個 block），平均誤差 {2:0.00}°。", best.Overall, best.Blocks, best.MeanError)
            : c.Count < 2
                ? L.T("候選不足，無法比較。")
                : L.F("目前最佳 {0}：{1:0.0} 分（95% CI {2:0.0}–{3:0.0}）；", Code(done, best.Sens), best.Overall, best.OverallCi.Low, best.OverallCi.High) +
                  L.F("最差 {0}：{1:0.0} 分。", Code(done, worst.Sens), worst.Overall) +
                  (dir > 0 ? L.T("多數訊號指向「提高」。") : dir < 0 ? L.T("多數訊號指向「降低」。") : L.T("訊號不一致或差異不顯著，維持並擴大取樣。"));
        return new RoundSummary(stage, c, best.Sens, worst.Sens, dir, signals, drift, reason);
    }

    private static string Code(IReadOnlyList<CompletedBlock> done, double sens)
        => done.LastOrDefault(b => Evaluation.SameSens(b.Sens, sens))?.BlindCode is { Length: > 0 } code ? L.F("候選 {0}", code) : $"sens {sens:0.###}";

    /// <summary>
    /// 方向判斷：綜合 5 個訊號，多數一致才給方向。
    /// 1. 分數曲線在最佳點附近的斜率 2. 主移動增益的系統性偏差 3. 微調來回次數隨 sens 的變化 4. 大角度修正成本隨 sens 的變化
    /// 5. 點擊瞬間的準心偏移隨 sens 的變化。
    /// </summary>
    public static (int Direction, List<string> Signals) Direction(OptimizationContext ctx, IReadOnlyList<CandidateResult> c, CandidateResult best)
    {
        var votes = 0;
        var signals = new List<string>();
        if (c.Count >= 3)
        {
            var xs = c.Select(x => ctx.ToX(x.Sens)).ToList();
            var ys = c.Select(x => x.Overall).ToList();
            var v = QuadraticVertex(xs, ys);
            var bx = ctx.ToX(best.Sens);
            var ordered = c.OrderBy(x => x.Sens).ToList();
            var edge = ReferenceEquals(ordered[^1], best) ? 1 : ReferenceEquals(ordered[0], best) ? -1 : 0;
            if (edge != 0)
            {
                // 最佳在已測範圍的邊緣，而且鄰近候選的分數較低：分數仍朝外上升
                var neighbor = edge > 0 ? ordered[^2] : ordered[1];
                if (best.Overall > neighbor.Overall)
                {
                    votes += edge;
                    signals.Add(L.F("最佳候選在已測範圍的{0}，分數仍朝{1}靈敏度上升。", (edge > 0 ? L.T("上緣") : L.T("下緣")), (edge > 0 ? L.T("較高") : L.T("較低"))));
                }
            }
            else if (v is { } vx && System.Math.Abs(vx - bx) > 0.05)
            {
                var d = System.Math.Sign(vx - bx);
                votes += d;
                signals.Add(L.F("分數曲線的高點在 sens {0:0.###} 附近（{1}）。", ctx.FromX(vx), (d > 0 ? L.T("較高") : L.T("較低"))));
            }
            else signals.Add(L.T("分數曲線的高點就在目前最佳附近。"));

            // 3. 微調來回次數：隨 sens 顯著上升，且最佳候選本身明顯比低 sens 候選多 → sens 偏高
            var micro = c.Where(x => double.IsFinite(x.MicroReversals)).ToList();
            if (micro.Count >= 3 && double.IsFinite(best.MicroReversals))
            {
                var fit = Statistics.LinearRegression(micro.Select(x => ctx.ToX(x.Sens)).ToArray(), micro.Select(x => x.MicroReversals).ToArray());
                var lower = micro.Where(x => x.Sens < best.Sens).Select(x => x.MicroReversals).DefaultIfEmpty(double.NaN).Min();
                if (fit.Slope > 0 && fit.Slope > 2 * fit.SlopeSe && best.MicroReversals > lower + 0.5)
                {
                    votes -= 1;
                    signals.Add(L.F("微調時的來回次數隨靈敏度升高而增加，最佳候選平均 {0:0.0} 次，比低靈敏度多（sens 偏高的典型徵狀）。", best.MicroReversals));
                }
            }
            // 4. 大角度修正：隨 sens 降低顯著增加，且最佳候選本身明顯比高 sens 候選多 → sens 偏低
            var large = c.Where(x => double.IsFinite(x.LargeAngleCorrections)).ToList();
            if (large.Count >= 3 && double.IsFinite(best.LargeAngleCorrections))
            {
                var fit = Statistics.LinearRegression(large.Select(x => ctx.ToX(x.Sens)).ToArray(), large.Select(x => x.LargeAngleCorrections).ToArray());
                var higher = large.Where(x => x.Sens > best.Sens).Select(x => x.LargeAngleCorrections).DefaultIfEmpty(double.NaN).Min();
                if (fit.Slope < 0 && -fit.Slope > 2 * fit.SlopeSe && best.LargeAngleCorrections > higher + 0.3)
                {
                    votes += 1;
                    signals.Add(L.F("大角度甩槍的修正次數隨靈敏度降低而增加，最佳候選平均 {0:0.0} 次，比高靈敏度多（sens 偏低的典型徵狀）。", best.LargeAngleCorrections));
                }
            }
            // 5. 點擊偏移：同樣的按鍵力道，sens 越高轉出的角度越大。隨 sens 顯著上升且最佳候選已明顯偏移 → sens 偏高
            var click = c.Where(x => x.ClickDrift.Settled >= 5).ToList();
            if (click.Count >= 3 && best.ClickDrift.Noticeable)
            {
                var fit = Statistics.LinearRegression(click.Select(x => ctx.ToX(x.Sens)).ToArray(), click.Select(x => x.ClickDrift.MedianRatio).ToArray());
                if (fit.Slope > 0 && fit.Slope > 2 * fit.SlopeSe)
                {
                    votes -= 1;
                    signals.Add(L.F("點擊瞬間準心會偏移，而且靈敏度越高偏越多；最佳候選中位偏移是目標半徑的 {0:0}%（sens 偏高的徵狀）。", best.ClickDrift.MedianRatio * 100));
                }
            }
        }
        var g = best.Gain;
        if (g.Sufficient && g.BiasSignificant)
        {
            var d = g.BiasAtReference > 0 ? -1 : 1;
            votes += d;
            signals.Add(L.F("在最佳候選下，第一段甩槍整體{0} {1:0}%（扣除距離效應後仍顯著）。", (d < 0 ? L.T("偏長") : L.T("偏短")), System.Math.Abs(g.BiasAtReference) * 100));
        }
        var dir = System.Math.Abs(votes) >= 2 ? System.Math.Sign(votes) : 0;
        return (dir, signals);
    }

    /// <summary>三種建議：整體、微調、甩槍。整體建議若與對照組的差異 CI 包含 0，信心標為「表現相近」。</summary>
    public static List<Recommendation> Recommend(OptimizationContext ctx, IReadOnlyList<CompletedBlock> done)
    {
        var c = Evaluation.EvaluateAll(done, ctx.Sens0, ctx.Weights);
        var reference = Evaluation.ReferenceOf(done, ctx.Sens0);
        var ranked = Rank(c);
        var best = ranked[0];
        var (vBest, vOther) = Finalists(ctx, done);
        // 有驗證資料時，以驗證階段實際盲測的兩個候選為準：建議必須是通過驗證的那一個
        var validated = done.Where(b => b.Stage == OptStage.Validation).Select(b => System.Math.Round(b.Sens, 4)).Distinct().ToList();
        if (validated.Count == 2)
        {
            var pair = validated.Select(v => c.First(x => Evaluation.SameSens(x.Sens, v))).OrderByDescending(x => x.RankScore).ToList();
            best = pair[0];
            (vBest, vOther) = (pair[0].Sens, pair[1].Sens);
        }
        var dataBest = BlockData.Merge(done.Where(b => Evaluation.SameSens(b.Sens, vBest)).Select(b => b.Data));
        var dataOther = BlockData.Merge(done.Where(b => Evaluation.SameSens(b.Sens, vOther)).Select(b => b.Data));
        // 兩者若在不同時間測（熱身 / 疲勞），差值要加上時間校正的差
        var shift = (c.FirstOrDefault(x => Evaluation.SameSens(x.Sens, vBest))?.TimeAdjust ?? 0) - (c.FirstOrDefault(x => Evaluation.SameSens(x.Sens, vOther))?.TimeAdjust ?? 0);
        var diff = Evaluation.DifferenceCi(dataBest, dataOther, reference, ctx.Weights, shift: shift);
        var similar = c.Where(x => double.IsFinite(x.OverallCi.High) && x.OverallCi.High >= best.OverallCi.Low).Select(x => x.Sens).ToList();
        if (similar.Count == 0) similar.Add(best.Sens);

        string confidence;
        string why;
        var otherName = Evaluation.SameSens(vOther, ctx.Sens0) ? L.T("原始靈敏度") : L.F("第二名（{0:0.###}）", vOther);
        if (Evaluation.SameSens(best.Sens, ctx.Sens0))
        {
            confidence = diff.Low > 0 ? "高" : "中";
            why = L.F("原始靈敏度 {0:0.###} 就是最佳。與{1}相比差 {2:+0.0;-0.0} 分（95% CI {3:+0.0;-0.0} 到 {4:+0.0;-0.0}）。建議維持。", ctx.Sens0, otherName, diff.Estimate, diff.Low, diff.High);
        }
        else if (double.IsFinite(diff.Low) && diff.Low > 0)
        {
            confidence = best.Blocks >= 3 ? "高" : "中";
            why = L.F("比{0}高 {1:0.0} 分（95% CI {2:+0.0} 到 {3:+0.0}，不含 0：差異顯著）。", otherName, diff.Estimate, diff.Low, diff.High);
        }
        else
        {
            confidence = "低（表現相近）";
            why = L.F("比{0}高 {1:0.0} 分，但 95% CI {2:+0.0;-0.0} 到 {3:+0.0;-0.0} 包含 0：差異不顯著。", otherName, diff.Estimate, diff.Low, diff.High) +
                  L.F("{0:0.###}–{1:0.###} 之間的表現相近，選你覺得順手的即可。", similar.Min(), similar.Max());
        }

        why += ClickNote(c, best, similar);
        var list = new List<Recommendation>
        {
            new("overall", best.Sens, best.Overall, best.OverallCi, similar.Min(), similar.Max(), confidence, why),
        };
        var model = ModelRecommendation(ctx, done, c, best);
        list.Add(model);
        list.Add(PracticalRecommendation(ctx, done, c, best, model));
        list.Add(ModuleRecommendation("micro", L.T("微調"), c, x => x.Scores.Micro));
        list.Add(ModuleRecommendation("flick", L.T("定位"), c, x => x.Scores.Flick));
        return list;
    }

    /// <summary>搜尋範圍被「上下限檢查」限制時的說明。</summary>
    public static string LimitsNote(OptimizationContext ctx)
    {
        if (!ctx.FloorFromLimits && !ctx.CeilingFromLimits) return "";
        var parts = new List<string>();
        if (ctx.FloorFromLimits) parts.Add(L.F("下限 {0:0.###}（滑鼠墊空間：轉 180° 不必提起滑鼠）", ctx.MinSens));
        if (ctx.CeilingFromLimits) parts.Add(L.F("上限 {0:0.###}（手部穩定度：抖動與點擊帶動不超過 0.1°）", ctx.MaxSens));
        return L.F("搜尋範圍依上下限檢查限制為{0}。", string.Join(L.T("、"), parts));
    }

    /// <summary>點擊偏移明顯時的提醒：若表現相近的範圍內有較低、偏移較小的靈敏度，指出來。</summary>
    public static string ClickNote(IReadOnlyList<CandidateResult> c, CandidateResult best, IReadOnlyList<double> similar)
    {
        if (!best.ClickDrift.Noticeable) return "";
        var calmer = c.Where(x => x.Sens < best.Sens && similar.Any(s => Evaluation.SameSens(s, x.Sens)) && x.ClickDrift.Settled >= 5
                                  && x.ClickDrift.MedianRatio < best.ClickDrift.MedianRatio - 0.05).OrderByDescending(x => x.Sens).FirstOrDefault();
        return L.F("注意：點擊瞬間準心中位偏移 {0:0.00}°（目標半徑的 {1:0}%），有 {2} 次因此偏出目標。", best.ClickDrift.MedianDeg, best.ClickDrift.MedianRatio * 100, best.ClickDrift.PushedOut) +
               (calmer != null ? L.F("表現相近的 {0:0.###} 偏移較小（{1:0}%），可以考慮。", calmer.Sens, calmer.ClickDrift.MedianRatio * 100) : L.T("可以試著放輕按鍵力道。"));
    }

    /// <summary>
    /// 第 2 層「計算推薦」：不只看單一最佳，而是用全部資料擬合分數曲線（Gaussian Process），取曲線高點。
    /// 只在已測範圍內找（不外插）。相近範圍 = 預測分數在高點 - 1 個預測標準差以內。
    /// </summary>
    public static Recommendation ModelRecommendation(OptimizationContext ctx, IReadOnlyList<CompletedBlock> done, IReadOnlyList<CandidateResult> c, CandidateResult best)
    {
        if (c.Count < 3)
            return new Recommendation("model", best.Sens, best.Overall, best.OverallCi, best.Sens, best.Sens, "低",
                L.T("候選少於 3 個，無法擬合分數曲線；暫時與表現最佳相同。"));
        var gp = FitGp(ctx, done, c);
        var lo = ctx.ToX(c.Min(x => x.Sens));
        var hi = ctx.ToX(c.Max(x => x.Sens));
        var grid = new List<(double X, double Mean, double Sd)>();
        for (var x = lo; x <= hi + 1e-9; x += 0.002)
        {
            var (m, sd) = gp.Predict(x);
            grid.Add((x, m, sd));
        }
        var peak = grid.MaxBy(g => g.Mean);
        var band = grid.Where(g => g.Mean >= peak.Mean - peak.Sd).ToList();
        var sens = ctx.FromX(peak.X);
        var rlo = ctx.FromX(band.Min(g => g.X));
        var rhi = ctx.FromX(band.Max(g => g.X));
        var vsBest = (sens / best.Sens - 1) * 100;
        var vs0 = (sens / ctx.Sens0 - 1) * 100;
        // 曲線越尖（邊緣分數比高點低很多）、預測越確定 → 信心越高
        var edge = System.Math.Min(grid[0].Mean, grid[^1].Mean);
        var drop = peak.Mean - edge;
        var conf = drop > 3 * peak.Sd && (rhi / rlo) < 1.25 ? "中" : "低";
        var gain = c.MinBy(x => System.Math.Abs(System.Math.Log(x.Sens / sens)))!.Gain;
        var gainNote = gain.Sufficient && gain.BiasSignificant
            ? L.F("另外，在這附近適應後的第一段{0} {1:0}%，", (gain.BiasAtReference > 0 ? L.T("偏長") : L.T("偏短")), System.Math.Abs(gain.BiasAtReference) * 100) +
              L.F("單看手感會指向 {0:0.###}（僅供參考）。", sens * gain.GainMatchedSensFactor)
            : L.T("適應後的第一段沒有顯著偏長或偏短。");
        var why = L.F("用全部 {0} 組、{1} 個靈敏度的分數擬合曲線，高點在 {2:0.###}（預測 {3:0.0} ± {4:0.0} 分）。", done.Count, c.Count, sens, peak.Mean, peak.Sd) +
                  L.F("相對表現最佳 {0:0.###} 是 {1:+0;-0}%，相對原始 {2:0.###} 是 {3:+0;-0}%。", best.Sens, vsBest, ctx.Sens0, vs0) +
                  L.F("{0:0.###}–{1:0.###} 都在高點的誤差範圍內。", rlo, rhi) + gainNote;
        return new Recommendation("model", sens, peak.Mean, new ConfidenceInterval(peak.Mean, peak.Mean - 1.96 * peak.Sd, peak.Mean + 1.96 * peak.Sd, 0.95),
            rlo, rhi, conf, why);
    }

    /// <summary>
    /// 第 3 層「建議使用」：在分數差不多的候選中（曲線高點的誤差範圍或表現最佳的 CI 內），
    /// 依實際動作挑最容易直接上手的：適應後第一段最接近剛好到位、一次到位比例高、各組分數穩定；
    /// 條件相近時選離原始較近的（需要重新適應的幅度最小）。
    /// </summary>
    public static Recommendation PracticalRecommendation(OptimizationContext ctx, IReadOnlyList<CompletedBlock> done, IReadOnlyList<CandidateResult> c, CandidateResult best, Recommendation model)
    {
        var bandLo = System.Math.Min(model.RangeLow, best.Sens);
        var bandHi = System.Math.Max(model.RangeHigh, best.Sens);
        var pool = c.Where(x => !x.Dominated && x.Sens >= bandLo - 1e-9 && x.Sens <= bandHi + 1e-9
                                && (!double.IsFinite(best.OverallCi.Low) || !double.IsFinite(x.OverallCi.High) || x.OverallCi.High >= best.OverallCi.Low)).ToList();
        if (pool.Count == 0) pool.Add(best);
        // 只測 1 組的候選資料很少（約 18 次甩槍），一組運氣好就會被高估：
        // 分數向「全部資料擬合的曲線」收縮、一次到位率向整體平均收縮（組數越多越相信自己的資料）
        const double prior = 2;
        GaussianProcess? gp = c.Count >= 3 ? FitGp(ctx, done, c) : null;
        var firsts = c.Select(x => x.Motor.FirstShotRate).Where(double.IsFinite).ToList();
        var firstMean = firsts.Count > 0 ? firsts.Average() : 0;
        double Shrink(double own, double toward, int n) => (n * own + prior * toward) / (n + prior);
        double Practical(CandidateResult x)
        {
            var n = System.Math.Max(1, x.BlockScores.Count(double.IsFinite));
            var bias = double.IsFinite(x.Motor.LateBias) ? System.Math.Abs(x.Motor.LateBias) : 0.1;
            var first = Shrink(double.IsFinite(x.Motor.FirstShotRate) ? x.Motor.FirstShotRate : firstMean, firstMean, n);
            var spread = n >= 2 ? Statistics.StdDev(x.BlockScores.Where(double.IsFinite).ToArray()) : 4;
            // 點擊偏移超過目標半徑 15% 的部分扣分：同樣表現下，點擊比較穩的靈敏度實戰更不容易「瞄到了卻沒打中」
            var click = x.ClickDrift.Settled >= 5 ? 40 * System.Math.Max(0, x.ClickDrift.MedianRatio - 0.15) : 0;
            var score = x.Overall - x.Penalty;
            if (gp != null && double.IsFinite(score)) score = Shrink(score, gp.Predict(ctx.ToX(x.Sens)).Mean, n);
            // 偏差 2% 以內視為「剛好」（量測雜訊）；換靈敏度有重新適應的成本：每 ln 單位 25 分（改 16% ≈ 4 分）
            return -100 * System.Math.Max(0, bias - 0.02) + 20 * first - 0.5 * spread - 25 * System.Math.Abs(System.Math.Log(x.Sens / ctx.Sens0))
                   + 0.3 * score - (n < 2 ? 4 : 0) - click;
        }
        var pick = pool.MaxBy(Practical)!;
        var m = pick.Motor;
        var reasons = new List<string>();
        if (double.IsFinite(m.LateBias)) reasons.Add(L.F("適應後第一段偏差 {0:+0;-0}%（越接近 0 越「一甩就到」）", m.LateBias * 100));
        if (double.IsFinite(m.FirstShotRate)) reasons.Add(L.F("一次到位 {0:0}%", m.FirstShotRate * 100));
        if (pick.ClickDrift.Settled >= 5) reasons.Add(L.F("點擊偏移 {0:0}%（目標半徑）", pick.ClickDrift.MedianRatio * 100));
        if (pick.BlockScores.Count(double.IsFinite) >= 2) reasons.Add(L.F("{0} 組分數 {1}", pick.Blocks, string.Join(" / ", pick.BlockScores.Where(double.IsFinite).Select(v => v.ToString("0", System.Globalization.CultureInfo.InvariantCulture)))));
        var why = L.F("{0} 個候選的分數差不多（{1:0.###}–{2:0.###}）。", pool.Count, pool.Min(x => x.Sens), pool.Max(x => x.Sens)) + LimitsNote(ctx) +
                  L.F("其中 {0:0.###} 的實際動作最穩：{1}。", pick.Sens, string.Join(L.T("、"), reasons)) +
                  (Evaluation.SameSens(pick.Sens, ctx.Sens0) ? L.T("它就是你的原始靈敏度，不需要重新適應。")
                      : L.F("相對原始 {0:+0;-0}%，", (pick.Sens / ctx.Sens0 - 1) * 100) + (m.Adapting ? L.T("測試中你還在適應它，實際用幾天後通常會更好。") : L.T("測試中已經適應。")));
        return new Recommendation("practical", pick.Sens, pick.Overall, pick.OverallCi, pool.Min(x => x.Sens), pool.Max(x => x.Sens),
            pick.Blocks >= 2 ? "中" : "低", why);
    }

    private static Recommendation ModuleRecommendation(string kind, string name, IReadOnlyList<CandidateResult> c, Func<CandidateResult, double> score)
    {
        var usable = c.Where(x => double.IsFinite(score(x))).ToList();
        // 只有 1 組資料的候選扣 3 分（較不可靠），但不排除：避免進行中只剩原始靈敏度有 2 組而被選中
        var best = usable.OrderByDescending(x => score(x) - (x.Blocks < 2 ? 3 : 0)).First();
        var s = score(best);
        var near = usable.Where(x => score(x) >= s - 3).Select(x => x.Sens).ToList();
        return new Recommendation(kind, best.Sens, s, new ConfidenceInterval(s, double.NaN, double.NaN, 0.95), near.Min(), near.Max(),
            best.Blocks >= 2 ? "中" : "低",
            L.F("只看{0}分數時最高（{1:0.0} 分，{2} 個 block）。{3:0.###}–{4:0.###} 在 3 分以內。", name, s, best.Blocks, near.Min(), near.Max()));
    }

    // ------------------------------------------------------------ 工具

    /// <summary>加權最小平方二次擬合 y = a + b x + c x²，c &lt; 0 時回傳頂點 x。</summary>
    public static double? QuadraticVertex(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        var pts = x.Zip(y).Where(p => double.IsFinite(p.Second)).ToList();
        if (pts.Count < 3 || pts.Select(p => System.Math.Round(p.First, 6)).Distinct().Count() < 3) return null;
        double s0 = pts.Count, s1 = 0, s2 = 0, s3 = 0, s4 = 0, t0 = 0, t1 = 0, t2 = 0;
        foreach (var (xi, yi) in pts)
        {
            s1 += xi; s2 += xi * xi; s3 += xi * xi * xi; s4 += xi * xi * xi * xi;
            t0 += yi; t1 += xi * yi; t2 += xi * xi * yi;
        }
        // 解 3×3 正規方程（Cramer）
        double Det(double a, double b, double c, double d, double e, double f, double g, double h, double i) => a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        var det = Det(s0, s1, s2, s1, s2, s3, s2, s3, s4);
        if (System.Math.Abs(det) < 1e-12) return null;
        var bb = Det(s0, t0, s2, s1, t1, s3, s2, t2, s4) / det;
        var cc = Det(s0, s1, t0, s1, s2, t1, s2, s3, t2) / det;
        if (cc >= 0) return null;
        return -bb / (2 * cc);
    }

    private static bool TooClose(double s, IReadOnlyList<double> picks, IReadOnlyList<CandidateResult> tested)
        => picks.Concat(tested.Select(t => t.Sens)).Any(p => System.Math.Abs(System.Math.Log(s / p)) < MinStep);

    private static void TryAdd(List<double> picks, double s, IReadOnlyList<CandidateResult> tested, OptimizationContext ctx)
    {
        if (s < ctx.MinSens - 1e-9 || s > ctx.MaxSens + 1e-9) return;
        if (!TooClose(s, picks, tested)) picks.Add(s);
    }

    private static List<T> Shuffle<T>(IEnumerable<T> items, Random rng)
    {
        var list = items.ToList();
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        return list;
    }

    /// <summary>盲測代號：同一階段中同一個 sens 用同一個代號（字母），不透露數值。</summary>
    private sealed class BlindCodes(Random rng, IEnumerable<string> used)
    {
        private readonly Dictionary<double, string> _map = [];
        // 已用過的代號不再使用：不同候選永遠不會出現相同代號（不足時才回收）
        private readonly List<char> _pool = Pool(rng, used.Where(c => c.Length == 1).Select(c => c[0]).ToHashSet());

        private static List<char> Pool(Random rng, HashSet<char> used)
        {
            var all = Shuffle("ABCDEFGHJKLMNPQRSTUVWXYZ".ToCharArray(), rng);
            var fresh = all.Where(c => !used.Contains(c)).ToList();
            return fresh.Count >= 6 ? fresh : [.. fresh, .. all.Where(used.Contains)];
        }

        public string For(double sens)
        {
            var key = System.Math.Round(sens, 4);
            if (!_map.TryGetValue(key, out var code)) _map[key] = code = Fresh();
            return code;
        }

        public string Fresh()
        {
            var c = _pool[0];
            _pool.RemoveAt(0);
            return c.ToString();
        }
    }
}
