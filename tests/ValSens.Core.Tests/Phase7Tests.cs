using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using ValSens.Core.Localization;
using ValSens.Core.Optimization;
using ValSens.Core.Testing;

namespace ValSens.Core.Tests;

/// <summary>會切換全域語言的測試放在這個集合，不與其他測試平行執行（其他測試預期原文）。</summary>
[CollectionDefinition("Localization", DisableParallelization = true)]
public sealed class LocalizationGroup;

[Collection("Localization")]
public partial class LocalizationTests
{
    [GeneratedRegex(@"\{(\d+)[^}]*\}")]
    private static partial Regex Placeholder();

    private static Dictionary<string, Dictionary<string, string>> Embedded()
    {
        using var s = typeof(L).Assembly.GetManifestResourceStream("ValSens.Core.Localization.strings.tsv")!;
        using var r = new StreamReader(s);
        return L.Parse(r);
    }

    [Fact]
    public void Parse_SkipsComments_AndUnescapes()
    {
        var t = L.Parse(new StringReader("# comment\n\nzh-TW\ten\tja\n# row comment\n原文\\n第二行\tline\\none\t\n甲\tA\tエー\n"));
        Assert.Equal(["en", "ja"], t.Keys.Order());
        Assert.Equal("line\none", t["en"]["原文\n第二行"]);
        Assert.False(t["ja"].ContainsKey("原文\n第二行")); // 空格 = 沒有翻譯
        Assert.Equal("エー", t["ja"]["甲"]);
        Assert.Equal("a\\b\tc\nd", L.Unescape(L.Escape("a\\b\tc\nd")));
    }

    [Fact]
    public void EmbeddedTable_HasAllLanguages_AndEnglishForEveryKey()
    {
        var t = Embedded();
        foreach (var lang in L.Languages.Where(l => l.Code != L.Source)) Assert.True(t.ContainsKey(lang.Code), lang.Code);
        var keys = t.Values.SelectMany(d => d.Keys).Distinct().ToList();
        Assert.True(keys.Count > 500);
        // 任何有其他語言翻譯的鍵都要有英文（英文是所有語言的後備）
        Assert.DoesNotContain(keys, k => !t["en"].ContainsKey(k) && t.Where(p => p.Key != "zh-CN").Any(p => p.Value.ContainsKey(k)));
    }

    [Fact]
    public void EmbeddedTranslations_KeepPlaceholders_AndFormat()
    {
        foreach (var (lang, table) in Embedded())
            foreach (var (key, value) in table)
            {
                var want = Placeholder().Matches(key).Select(m => m.Groups[1].Value).Distinct().Order().ToList();
                var got = Placeholder().Matches(value).Select(m => m.Groups[1].Value).Distinct().Order().ToList();
                Assert.True(want.SequenceEqual(got), $"{lang}: {key} → {value}");
                var args = Enumerable.Repeat((object)1.5, want.Count == 0 ? 0 : want.Max(int.Parse) + 1).ToArray();
                _ = string.Format(CultureInfo.InvariantCulture, value, args); // 不可拋出 FormatException
            }
    }

    [Fact]
    public void T_FallsBack_ToEnglish_ThenSource()
    {
        var t = Embedded();
        var onlyEnglish = t["en"].Keys.First(k => !t["ja"].ContainsKey(k));
        var both = t["ja"].Keys.First();
        try
        {
            L.SetLanguage("ja");
            Assert.Equal(t["ja"][both], L.T(both));
            Assert.Equal(t["en"][onlyEnglish], L.T(onlyEnglish));
            Assert.Equal("不存在的原文", L.T("不存在的原文"));
            Assert.Equal("1.50", L.F("{0:0.00}", 1.5)); // 不變文化：小數點固定為「.」
        }
        finally
        {
            L.SetLanguage(L.Source);
        }
        Assert.Equal(both, L.T(both));
    }

    [Fact]
    public void Resolve_KeepsSupportedSetting_AndMapsUnknownToSupported()
    {
        Assert.Equal("ko", L.Resolve("ko"));
        Assert.Contains(L.Resolve("xx-YY"), L.Languages.Select(l => l.Code));
    }
}

public class ScenarioPlanTests
{
    [Fact]
    public void Staircase_TargetRate_IsAbout70Percent()
    {
        Assert.InRange(Staircase.TargetHitRate, 0.67, 0.71); // ln(1.14) / (ln(1.14) - ln(0.94)) ≈ 0.679
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Staircase_ConvergesNearObserverThreshold(int seed)
    {
        // 模擬觀察者：時間越長越容易命中（對數邏輯斯），70% 命中率的時間 = 600 ms
        const double t70 = 600, slope = 0.15;
        var mid = System.Math.Log(t70) - slope * System.Math.Log(0.7 / 0.3);
        var rng = new Random(seed);
        var estimates = new List<double>();
        for (var run = 0; run < 40; run++)
        {
            var st = new Staircase();
            for (var i = 0; i < 24; i++)
            {
                var p = 1 / (1 + System.Math.Exp(-(System.Math.Log(st.CurrentMs) - mid) / slope));
                st.Update(rng.NextDouble() < p);
            }
            estimates.Add(Staircase.Threshold(st.History));
        }
        // 24 題（與測驗相同）的估計，平均落在真值 ±25% 內
        var geo = System.Math.Exp(estimates.Average(System.Math.Log));
        Assert.InRange(geo, t70 * 0.75, t70 * 1.25);
    }

    [Fact]
    public void Staircase_StaysWithinBounds()
    {
        var st = new Staircase(900, 250, 2500);
        for (var i = 0; i < 50; i++) st.Update(true);
        Assert.Equal(250, st.CurrentMs, 6);
        for (var i = 0; i < 50; i++) st.Update(false);
        Assert.Equal(2500, st.CurrentMs, 6);
        Assert.True(double.IsNaN(Staircase.Threshold([900, 800])));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(123)]
    public void MultiPlan_HalfDoubles_HalfTriples_CloseTogether(int seed)
    {
        var plan = MultiPlan.Create(seed);
        Assert.Equal(14, plan.Count);
        var measured = plan.Where(p => !p.IsWarmup).ToList();
        Assert.Equal(6, measured.Count(p => p.Count == 2));
        Assert.Equal(6, measured.Count(p => p.Count == 3));
        Assert.All(plan.Where(p => p.IsWarmup), p => Assert.Equal(2, p.Count));
        foreach (var w in plan)
        {
            var yaws = w.Heads.Select(h => System.Math.Abs(h.Yaw)).ToList();
            Assert.InRange(yaws[0], MultiPlan.MinNearDeg, MultiPlan.MaxNearDeg);
            for (var k = 1; k < yaws.Count; k++) Assert.InRange(yaws[k] - yaws[k - 1], MultiPlan.MinGapDeg, MultiPlan.MaxGapDeg);
            Assert.Single(w.Heads.Select(h => System.Math.Sign(h.Yaw)).Distinct()); // 同一群在同一側
            Assert.All(w.Heads, h => Assert.InRange(h.Pitch, -0.4, 0.4));
        }
        var sides = plan.Select(p => System.Math.Sign(p.Heads[0].Yaw)).ToList();
        Assert.Equal(sides.Count / 2, sides.Count(s => s > 0)); // 左右平衡
        Assert.Equal(plan.Select(p => p.Heads[^1].Yaw), MultiPlan.Create(seed).Select(p => p.Heads[^1].Yaw)); // 可重現
    }

    [Fact]
    public void TwoStepPlan_UsesHeadSizedTargets_6To45Degrees()
    {
        var plan = ScenarioPlans.TwoStep(5);
        var measured = plan.Where(p => !p.IsWarmup).ToList();
        Assert.Equal(20, measured.Count);
        Assert.All(plan, p => Assert.Equal(Humanoid.HeadRadiusDeg, p.RadiusDeg, 9));
    }

    [Fact]
    public void Summarize_WithNoCompletedSets_DoesNotThrow()
    {
        var ctx = OptimizationContext.Create(0.3, 1);
        var s = Planner.Summarize(OptStage.Validation, ctx, []);
        Assert.Empty(s.Candidates);
        Assert.Equal(0.3, s.BestSens, 9);
    }
}
