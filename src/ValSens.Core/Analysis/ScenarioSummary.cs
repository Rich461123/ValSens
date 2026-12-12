using System.Globalization;
using ValSens.Core.Math;
using ValSens.Core.Testing;

namespace ValSens.Core.Analysis;

/// <summary>摘要卡片：標題、主要數值、補充說明。</summary>
public sealed record ScenarioStat(string Title, string Value, string Sub);

/// <summary>快速定位的一題：出現時間、是否命中。</summary>
public sealed record SpeedTrial(double WindowMs, bool Hit, double AngleDeg);

/// <summary>預瞄的一題：敵人出現瞬間準心與頭部的水平 / 垂直差（度，正 = 準心偏右 / 偏上）、反應與點擊時間、是否爆頭。</summary>
public sealed record PreAimTrial(double PlaceH, double PlaceV, double ReactionMs, double ClickMs, bool Hit);

/// <summary>多目標的一次擊殺（或逾時）：第幾波、該波目標數、第幾個（0 = 第一個）、這一段的分析、之前的空槍數、從出現到這一槍的時間。</summary>
public sealed record MultiKill(int Wave, int Count, int Order, TrialMetrics Metrics, int Misses, double SinceSpawnMs, bool TimedOut);

/// <summary>VALORANT 情境測試的摘要（卡片、細項、解讀）。</summary>
public sealed record ScenarioSummary(IReadOnlyList<ScenarioStat> Cards, IReadOnlyList<(string Key, string Value)> Details, IReadOnlyList<string> Notes)
{
    private static string Pct(double v) => double.IsFinite(v) ? (v * 100).ToString("0", CultureInfo.InvariantCulture) + "%" : "—";
    private static string Ms(double v) => double.IsFinite(v) ? v.ToString("0", CultureInfo.InvariantCulture) + " ms" : "—";
    private static string Deg(double v) => double.IsFinite(v) ? v.ToString("0.00", CultureInfo.InvariantCulture) + "°" : "—";
    private static double Rate<T>(IReadOnlyCollection<T> v, Func<T, bool> f) => v.Count == 0 ? double.NaN : v.Count(f) / (double)v.Count;

    /// <summary>第一段移動的落點是否已在目標內。</summary>
    public static bool PrimaryOnTarget(TrialMetrics t) => System.Math.Sqrt(t.PrimaryAlongError * t.PrimaryAlongError + t.PrimaryLateralError * t.PrimaryLateralError) <= t.TargetRadius;

    /// <summary>舊版「一次定位」（頭部大小的圓點）的結果；新版已併入 <see cref="TwoStep"/>。</summary>
    public static ScenarioSummary OneShot(IReadOnlyList<TrialMetrics> t)
    {
        var first = Rate(t, PrimaryOnTarget);
        var hit = Rate(t, x => x.Hit);
        var err = Statistics.Median(t.Select(x => System.Math.Sqrt(x.PrimaryAlongError * x.PrimaryAlongError + x.PrimaryLateralError * x.PrimaryLateralError)).ToList());
        var time = Statistics.Median(t.Select(x => x.TotalDurationMs).ToList());
        List<ScenarioStat> cards =
        [
            new(L.T("一次定位成功率"), Pct(first), L.T("第一段移動直接停在頭上")),
            new(L.T("最終爆頭率"), Pct(hit), L.T("點擊時在頭上（含修正）")),
            new(L.T("第一段落點誤差"), Deg(err), L.F("頭部半徑 {0:0.00}°（中位數）", Humanoid.HeadRadiusDeg)),
            new(L.T("用時"), Ms(time), L.T("出現到點擊（中位數）")),
        ];
        return new ScenarioSummary(cards, [(L.T("第一段過頭 / 不足"), $"{Pct(Rate(t, x => x.Overshoot))} / {Pct(Rate(t, x => x.Undershoot))}")],
            [L.T("這是舊版的「一次定位」紀錄；新版已與二次定位合併成同一項測試。")]);
    }

    private static double CorrectionMs(TrialMetrics x) => x.TotalDurationMs - x.ReactionTimeMs - x.PrimaryDurationMs;

    /// <summary>一次 / 二次定位：同一題同時看第一段是否直接在頭上，以及修到頭上花多少時間。</summary>
    public static ScenarioSummary TwoStep(IReadOnlyList<TrialMetrics> t)
    {
        static bool PrimaryOnBodyOrHead(TrialMetrics x)
        {
            var dx = x.PrimaryEndYaw - x.TargetYaw;
            var dy = x.PrimaryEndPitch - x.TargetPitch;
            return Humanoid.OnHead(dx, dy) || Humanoid.OnBody(dx, dy);
        }
        var head = Rate(t, x => x.Hit);
        var oneStep = Rate(t, PrimaryOnTarget);
        var onBody = Rate(t, PrimaryOnBodyOrHead);
        var primary = Statistics.Median(t.Select(x => x.ReactionTimeMs + x.PrimaryDurationMs).ToList());
        // 二次定位用時只看第一段沒直接到位的題目
        var second = t.Where(x => !PrimaryOnTarget(x)).ToList();
        var correction = Statistics.Median(second.Select(CorrectionMs).ToList());
        var corrections = second.Count == 0 ? double.NaN : second.Average(x => x.CorrectionCount);
        var over = Rate(t, x => x.Overshoot);
        var under = Rate(t, x => x.Undershoot);
        List<ScenarioStat> cards =
        [
            new(L.T("一次定位成功率"), Pct(oneStep), L.T("第一段移動直接停在頭上")),
            new(L.T("爆頭率"), Pct(head), L.F("只算頭部；第一段落在人身上 {0}", Pct(onBody))),
            new(L.T("一次定位用時"), Ms(primary), L.T("反應 + 第一段（中位數）")),
            new(L.T("二次定位用時"), Ms(correction), L.F("第一段沒到位時，修到點擊；平均修正 {0:0.0} 次", corrections)),
        ];
        var details = t.GroupBy(x => System.Math.Round(x.TargetDistance)).OrderBy(g => g.Key)
            .Select(g => (L.F("{0:0}° 一次定位 / 爆頭", g.Key), $"{Pct(Rate(g.ToList(), PrimaryOnTarget))} / {Pct(Rate(g.ToList(), x => x.Hit))}")).ToList();
        details.Add((L.T("第一段過頭 / 不足"), $"{Pct(over)} / {Pct(under)}"));
        var notes = new List<string>();
        if (over - under > 0.15) notes.Add(L.T("第一段過頭明顯多於不足：手比畫面快，可能偏快的靈敏度，或甩槍時太用力。"));
        else if (under - over > 0.15) notes.Add(L.T("第一段不足明顯多於過頭：第一下常停在頭前面，可能偏慢的靈敏度，或甩槍時太保守。"));
        if (oneStep < 0.3 && head > 0.7) notes.Add(L.T("一次定位不多但最後都能修上：二次定位是你的主要方式，重點放在讓修正更快、更少次。"));
        if (correction > primary * 0.8) notes.Add(L.T("二次定位花的時間接近甚至超過第一段：修正太慢或來回太多次，偏慢的靈敏度或更穩的手腕可能有幫助。"));
        if (onBody < 0.6) notes.Add(L.T("第一段常常沒落在人身上：大角度的距離感需要加強，可搭配「甩槍」看是過頭還是不足。"));
        if (notes.Count == 0) notes.Add(L.T("第一段穩定落在人身上、修正也快：這是理想的定位模式。"));
        return new ScenarioSummary(cards, details, notes);
    }

    public static ScenarioSummary Speed(IReadOnlyList<SpeedTrial> t)
    {
        var threshold = Staircase.Threshold(t.Select(x => x.WindowMs).ToList());
        var hit = Rate(t, x => x.Hit);
        var last = t.Count == 0 ? double.NaN : t[^1].WindowMs;
        List<ScenarioStat> cards =
        [
            new(L.T("時間門檻"), Ms(threshold), L.F("約 {0:0}% 命中率需要的出現時間", Staircase.TargetHitRate * 100)),
            new(L.T("命中率"), Pct(hit), L.F("共 {0} 題", t.Count)),
            new(L.T("最短出現時間"), Ms(t.Count == 0 ? double.NaN : t.Min(x => x.WindowMs)), L.T("測驗中出現過的")),
            new(L.T("最後一題"), Ms(last), L.T("越短代表越快")),
        ];
        var details = t.GroupBy(x => System.Math.Round(x.AngleDeg)).OrderBy(g => g.Key)
            .Select(g => (L.F("{0:0}° 命中率", g.Key), Pct(Rate(g.ToList(), x => x.Hit)))).ToList();
        var notes = new List<string>
        {
            L.F("目標出現時間會依你的表現自動調整：命中就縮短、失誤就延長。最後穩定在約 {0:0}% 命中率的時間，就是你的時間門檻（越短越好）。", Staircase.TargetHitRate * 100),
        };
        if (t.Count >= 8 && t.TakeLast(t.Count / 2).Select(x => x.WindowMs).DefaultIfEmpty().Max() / t.TakeLast(t.Count / 2).Select(x => x.WindowMs).DefaultIfEmpty(1).Min() > 2)
            notes.Add(L.T("後半段的時間仍然變動很大：門檻還沒完全收斂，可以再測一次。"));
        return new ScenarioSummary(cards, details, notes);
    }

    public static ScenarioSummary PreAim(IReadOnlyList<PreAimTrial> t)
    {
        var placeH = Statistics.Median(t.Select(x => System.Math.Abs(x.PlaceH)).ToList());
        var placeV = Statistics.Median(t.Select(x => System.Math.Abs(x.PlaceV)).ToList());
        var biasV = t.Count == 0 ? double.NaN : t.Average(x => x.PlaceV);
        var onHead = Rate(t, x => Humanoid.OnHead(x.PlaceH, x.PlaceV));
        var react = Statistics.Median(t.Select(x => x.ReactionMs).ToList());
        var click = Statistics.Median(t.Select(x => x.ClickMs).ToList());
        var hit = Rate(t, x => x.Hit);
        List<ScenarioStat> cards =
        [
            new(L.T("預瞄水平誤差"), Deg(placeH), L.T("敵人出現時準心離頭多遠（中位數）")),
            new(L.T("預瞄高度誤差"), Deg(placeV), L.F("平均 {0}（+ 偏高、- 偏低）", Signed(biasV))),
            new(L.T("反應 / 點擊"), $"{Ms(react)} / {Ms(click)}", L.T("出現到開始移動 / 到點擊")),
            new(L.T("爆頭率"), Pct(hit), L.F("出現時就已在頭上：{0}", Pct(onHead))),
        ];
        var details = new List<(string, string)>
        {
            (L.T("準心偏向牆內 / 偏向空處"), $"{Pct(Rate(t, x => x.PlaceH < -0.1))} / {Pct(Rate(t, x => x.PlaceH > 0.1))}"),
        };
        var notes = new List<string>();
        if (System.Math.Abs(biasV) > 0.3) notes.Add(biasV > 0 ? L.T("準心常擺得比頭高：平常把準心再放低一點（頭的高度）。") : L.T("準心常擺得比頭低（在身體上）：平常把準心抬到頭的高度。"));
        if (placeH > 1) notes.Add(L.T("準心離牆角太遠：敵人出現後還要大幅移動。把準心貼近牆邊，只留一點點空間。"));
        if (notes.Count == 0) notes.Add(L.T("準心擺放的高度與位置都很好：敵人出現時只需要很小的修正。"));
        return new ScenarioSummary(cards, details, notes);
    }

    /// <summary>多目標：第一槍（中距離定位）與之後的目標轉移（短距離）分開看。</summary>
    public static ScenarioSummary Multi(IReadOnlyList<MultiKill> k)
    {
        var waves = k.GroupBy(x => x.Wave).Select(g => (Count: g.First().Count, Done: !g.Any(x => x.TimedOut) && g.Count() == g.First().Count,
            Ms: g.Max(x => x.SinceSpawnMs))).ToList();
        double Done(int n) => Rate(waves.Where(w => n == 0 || w.Count == n).ToList(), w => w.Done);
        double WaveMs(int n) => Statistics.Median(waves.Where(w => w.Done && w.Count == n).Select(w => w.Ms).ToList());
        var kills = k.Where(x => !x.TimedOut).ToList();
        var first = kills.Where(x => x.Order == 0).Select(x => x.Metrics).ToList();
        var transfer = kills.Where(x => x.Order > 0).Select(x => x.Metrics).ToList();
        var transferMs = Statistics.Median(transfer.Select(x => x.TotalDurationMs).ToList());
        var firstMs = Statistics.Median(first.Select(x => x.TotalDurationMs).ToList());
        var misses = kills.Count == 0 ? double.NaN : k.Sum(x => x.Misses) / (double)kills.Count;
        var over = Rate(transfer, x => x.Overshoot);
        var under = Rate(transfer, x => x.Undershoot);
        List<ScenarioStat> cards =
        [
            new(L.T("全部擊殺率"), Pct(Done(0)), L.F("雙殺 {0} / 三連殺 {1}（時限內）", Pct(Done(2)), Pct(Done(3)))),
            new(L.T("雙殺 / 三連殺用時"), $"{Ms(WaveMs(2))} / {Ms(WaveMs(3))}", L.T("出現到最後一個倒下（中位數）")),
            new(L.T("目標轉移用時"), Ms(transferMs), L.F("擊殺後到下一槍；第一槍 {0}", Ms(firstMs))),
            new(L.T("轉移一次到位"), Pct(Rate(transfer, PrimaryOnTarget)), L.F("每次擊殺平均空槍 {0:0.00}", misses)),
        ];
        var details = new List<(string, string)>
        {
            (L.T("轉移過頭 / 不足"), $"{Pct(over)} / {Pct(under)}"),
            (L.T("第一槍一次到位"), Pct(Rate(first, PrimaryOnTarget))),
            (L.T("轉移距離（中位數）"), Deg(Statistics.Median(transfer.Select(x => x.TargetDistance).ToList()))),
            (L.T("轉移平均修正次數"), transfer.Count == 0 ? "—" : transfer.Average(x => x.CorrectionCount).ToString("0.0", CultureInfo.InvariantCulture)),
        };
        var notes = new List<string>();
        if (over - under > 0.15) notes.Add(L.T("轉移時常常過頭：打完第一個後手還帶著力道，短距離移動停不住。偏快的靈敏度或擊殺後太急都會這樣。"));
        else if (under - over > 0.15) notes.Add(L.T("轉移時常常不足：短距離移動太保守，常要補一下才到。偏慢的靈敏度或手腕太僵都會這樣。"));
        if (double.IsFinite(misses) && misses > 0.5) notes.Add(L.T("空槍偏多：準心還沒停穩就開槍。先停、再點，整體反而更快。"));
        if (double.IsFinite(transferMs) && double.IsFinite(firstMs) && transferMs > firstMs * 0.9)
            notes.Add(L.T("轉移幾乎和第一槍一樣慢：明明目標很近卻花了不少時間，練習擊殺後直接把準心帶到下一個頭的高度。"));
        if (notes.Count == 0) notes.Add(L.T("轉移快、到位穩、空槍少：多目標處理得很好。"));
        return new ScenarioSummary(cards, details, notes);
    }

    private static string Signed(double v) => double.IsFinite(v) ? v.ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + "°" : "—";
}
