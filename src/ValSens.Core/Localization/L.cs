using System.Globalization;
using System.Reflection;

namespace ValSens.Core.Localization;

/// <summary>介面語言。</summary>
public sealed record LanguageInfo(string Code, string NativeName);

/// <summary>
/// 介面文字翻譯。程式中的原文（繁體中文）就是鍵：<c>L.T("原文")</c>、<c>L.F("共 {0} 段", n)</c>。
/// 翻譯放在內嵌的 <c>strings.tsv</c>：第一列是語言代碼，第一欄是原文，每一欄一種語言；
/// 執行檔旁的 <c>lang\strings.tsv</c>（若存在）會覆蓋內嵌版本，方便不重新建置就試翻譯。
/// 找不到翻譯時依序退回英文、原文。數字一律以不變文化格式化（小數點為「.」）。
/// </summary>
public static class L
{
    public static readonly IReadOnlyList<LanguageInfo> Languages =
    [
        new("en", "English"),
        new("zh-TW", "繁體中文"),
        new("zh-CN", "简体中文"),
        new("ja", "日本語"),
        new("ko", "한국어"),
        new("es", "Español"),
        new("pt-BR", "Português (Brasil)"),
        new("ru", "Русский"),
    ];

    public const string Source = "zh-TW";

    private static Dictionary<string, Dictionary<string, string>>? s_table;
    private static Dictionary<string, string>? s_current, s_english;

    /// <summary>目前語言代碼。預設為原文語言（測試與未設定時）。</summary>
    public static string Language { get; private set; } = Source;

    /// <summary>依使用者設定（空字串 = 依系統語言）選擇語言；不支援的語言用英文。</summary>
    public static string Resolve(string? setting)
    {
        if (!string.IsNullOrEmpty(setting) && Languages.Any(l => l.Code == setting)) return setting;
        var ui = CultureInfo.CurrentUICulture;
        var name = ui.Name;
        if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return name.Contains("Hans", StringComparison.OrdinalIgnoreCase) || name is "zh-CN" or "zh-SG" ? "zh-CN" : "zh-TW";
        if (ui.TwoLetterISOLanguageName == "pt") return "pt-BR";
        return Languages.FirstOrDefault(l => l.Code == ui.TwoLetterISOLanguageName)?.Code ?? "en";
    }

    public static void SetLanguage(string code, string? overrideDir = null)
    {
        s_table = Load(overrideDir);
        Language = code;
        s_current = code == Source ? null : s_table.GetValueOrDefault(code);
        s_english = s_table.GetValueOrDefault("en");
    }

    /// <summary>翻譯原文。</summary>
    public static string T(string source)
    {
        if (Language == Source) return source;
        if (s_current != null && s_current.TryGetValue(source, out var t) && t.Length > 0) return t;
        if (s_english != null && s_english.TryGetValue(source, out var e) && e.Length > 0) return e;
        return source;
    }

    /// <summary>翻譯含 {0} {1:0.0} 等位置參數的原文並格式化。</summary>
    public static string F(string source, params object?[] args)
    {
        try
        {
            return string.Format(CultureInfo.InvariantCulture, T(source), args);
        }
        catch (FormatException)
        {
            // 翻譯的格式字串有誤時退回原文，不讓介面崩潰
            return string.Format(CultureInfo.InvariantCulture, source, args);
        }
    }

    /// <summary>讀取翻譯表（TSV，\n 與 \t 以跳脫字元表示）。</summary>
    public static Dictionary<string, Dictionary<string, string>> Parse(TextReader reader)
    {
        var result = new Dictionary<string, Dictionary<string, string>>();
        // 開頭的 # 註解列略過，第一個非註解列是語言代碼
        string? first;
        do first = reader.ReadLine();
        while (first != null && (first.Length == 0 || first[0] == '#'));
        var header = first?.Split('\t');
        if (header == null || header.Length < 2) return result;
        for (var i = 1; i < header.Length; i++) result[header[i].Trim()] = [];
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var cols = line.Split('\t');
            var key = Unescape(cols[0]);
            for (var i = 1; i < header.Length && i < cols.Length; i++)
                if (cols[i].Length > 0) result[header[i].Trim()][key] = Unescape(cols[i]);
        }
        return result;
    }

    public static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n");

    public static string Unescape(string s)
    {
        if (!s.Contains('\\')) return s;
        var sb = new System.Text.StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length)
            {
                var n = s[++i];
                sb.Append(n switch { 'n' => '\n', 't' => '\t', _ => n });
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    private static Dictionary<string, Dictionary<string, string>> Load(string? overrideDir)
    {
        if (overrideDir != null)
        {
            var path = Path.Combine(overrideDir, "strings.tsv");
            if (File.Exists(path))
            {
                using var r = new StreamReader(path);
                return Parse(r);
            }
        }
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("ValSens.Core.Localization.strings.tsv");
        if (s == null) return [];
        using var reader = new StreamReader(s);
        return Parse(reader);
    }
}
