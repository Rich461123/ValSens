using System.Text;
using Raylib_cs;

namespace ValSens.App.Ui;

/// <summary>字型類別：依字元的文字系統分派到不同的系統字型。</summary>
internal enum Face { Cjk, Hangul, Western }

/// <summary>
/// 多語系字型管理。使用 Windows 內建字型（不附帶字型檔），只把實際用到的字元烘焙進各字型的圖集；
/// 遇到新字元時於下一幀重建。
/// 字元依文字系統分派：韓文 → Malgun Gothic；拉丁擴充 / 西里爾 → Segoe UI；中日文與符號 → 依語言選擇的 CJK 字型；
/// 基本拉丁字母在中日文介面用 CJK 字型（避免同一句話混兩種字型），其他語言用 Segoe UI。
/// Windows 的中日文字型多為 .ttc 集合檔，而 raylib（stb_truetype）只讀檔案開頭的字型，
/// 因此把集合中第一個字型的表格目錄複製到資料開頭（表格位移為檔案絕對位移，不需調整）。
/// </summary>
internal static class Fonts
{
    private const string Dir = @"C:\Windows\Fonts\";

    private static string[] CjkCandidates(string lang) => lang switch
    {
        "ja" => ["YuGothM.ttc#1", "meiryo.ttc", "msgothic.ttc#1", "msjh.ttc"],
        "zh-CN" => ["msyh.ttc", "msjh.ttc", "simsun.ttc"],
        _ => ["msjh.ttc", "msyh.ttc", "mingliu.ttc", "kaiu.ttf"],
    };

    private static readonly Dictionary<Face, string[]> OtherCandidates = new()
    {
        [Face.Hangul] = ["malgun.ttf", "gulim.ttc"],
        [Face.Western] = ["segoeui.ttf", "arial.ttf"],
    };

    private static readonly int[] BaseSizes = [20, 28, 40, 64];

    private sealed class FaceData
    {
        public byte[]? Data;
        public readonly HashSet<int> Codepoints = [];
        public readonly SortedDictionary<int, Font> Loaded = [];
        public bool Dirty = true;
    }

    private static readonly Dictionary<Face, FaceData> Faces = [];
    private static float s_scale = 1;
    private static string s_lang = "zh-TW";

    public static string? SourcePath { get; private set; }

    public static void Init(float scale, string lang)
    {
        s_scale = scale;
        SetLanguage(lang);
    }

    /// <summary>切換語言：重新選擇 CJK 字型與基本拉丁字母的分派方式，所有圖集重建。</summary>
    public static void SetLanguage(string lang)
    {
        s_lang = lang;
        Unload();
        Faces.Clear();
        Faces[Face.Cjk] = new FaceData { Data = LoadFirst(CjkCandidates(lang), out var path) };
        SourcePath = path;
        foreach (var (face, candidates) in OtherCandidates)
            Faces[face] = new FaceData { Data = LoadFirst(candidates, out _) };
        for (var c = 32; c < 127; c++) Add(c);
        foreach (var c in "°±×÷→←↑↓●○■□▲▼–—…「」、，。：；！？（）％〈〉") Add(c); // i18n-ignore：字型需要的符號
        RebuildIfDirty();
    }

    private static byte[]? LoadFirst(string[] names, out string? path)
    {
        foreach (var entry in names)
        {
            // 「檔名#n」= .ttc 裡的第 n 個字型（例如 Yu Gothic UI 是 YuGothM.ttc 的第 1 個；第 0 個是假名較寬的 Yu Gothic）
            var hash = entry.IndexOf('#');
            var name = hash < 0 ? entry : entry[..hash];
            var face = hash < 0 ? 0 : int.Parse(entry[(hash + 1)..], System.Globalization.CultureInfo.InvariantCulture);
            var p = Dir + name;
            if (!File.Exists(p)) continue;
            try
            {
                path = p;
                return TtcFace(File.ReadAllBytes(p), face);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        path = null;
        return null;
    }

    /// <summary>字元要用哪一種字型（找不到該字型檔時退回 CJK 字型）。</summary>
    public static Face Route(int cp)
    {
        Face f;
        if (cp is >= 0xAC00 and <= 0xD7AF or >= 0x1100 and <= 0x11FF or >= 0x3130 and <= 0x318F) f = Face.Hangul;
        else if (cp is >= 0x0100 and <= 0x052F) f = Face.Western;
        else if (cp < 0x100) f = s_lang switch { "ko" => Face.Hangul, "zh-TW" or "zh-CN" or "ja" => Face.Cjk, _ => Face.Western };
        else f = Face.Cjk;
        return Faces.TryGetValue(f, out var d) && d.Data != null ? f : Face.Cjk;
    }

    private static void Add(int cp)
    {
        var d = Faces[Route(cp)];
        if (d.Codepoints.Add(cp)) d.Dirty = true;
    }

    /// <summary>登記要繪製的文字；有新字元時標記重建。</summary>
    public static void Require(string text)
    {
        foreach (var r in text.EnumerateRunes())
            if (r.Value >= 32) Add(r.Value);
    }

    /// <summary>把文字切成連續使用同一字型的片段。</summary>
    public static List<(string Text, Face Face)> Runs(string text)
    {
        var list = new List<(string, Face)>(2);
        var sb = new StringBuilder();
        Face? cur = null;
        foreach (var r in text.EnumerateRunes())
        {
            var f = Route(r.Value);
            if (cur != null && f != cur)
            {
                list.Add((sb.ToString(), cur.Value));
                sb.Clear();
            }
            cur = f;
            sb.Append(r.ToString());
        }
        if (cur != null) list.Add((sb.ToString(), cur.Value));
        return list;
    }

    public static void RebuildIfDirty()
    {
        foreach (var d in Faces.Values)
        {
            if (!d.Dirty) continue;
            d.Dirty = false;
            foreach (var f in d.Loaded.Values) Raylib.UnloadFont(f);
            d.Loaded.Clear();
            var cps = d.Codepoints.ToArray();
            if (cps.Length == 0) continue;
            foreach (var bs in BaseSizes)
            {
                var size = Math.Max(10, (int)Math.Round(bs * s_scale));
                var font = d.Data != null ? Raylib.LoadFontFromMemory(".ttf", d.Data, size, cps, cps.Length) : Raylib.GetFontDefault();
                Raylib.SetTextureFilter(font.Texture, TextureFilter.Bilinear);
                d.Loaded[size] = font;
            }
        }
    }

    /// <summary>取得不小於指定像素大小的字型（找不到則用最大的）。</summary>
    public static Font Get(Face face, float pixelSize)
    {
        var d = Faces.TryGetValue(face, out var x) && x.Loaded.Count > 0 ? x : Faces[Face.Cjk];
        if (d.Loaded.Count == 0) return Raylib.GetFontDefault();
        foreach (var (size, font) in d.Loaded)
            if (size >= pixelSize * 0.95f) return font;
        return d.Loaded.Last().Value;
    }

    public static void Unload()
    {
        foreach (var d in Faces.Values)
        {
            foreach (var f in d.Loaded.Values) Raylib.UnloadFont(f);
            d.Loaded.Clear();
        }
    }

    /// <summary>
    /// raylib 只讀單一字型：從 .ttc 取出第 index 個字型。做法是把該字型的表頭複製到檔案開頭
    /// （表格位移是相對整個檔案，所以表格本身不用搬）。
    /// </summary>
    private static byte[] TtcFace(byte[] d, int index)
    {
        if (d.Length < 16 || Encoding.ASCII.GetString(d, 0, 4) != "ttcf") return d;
        var count = (int)BE32(d, 8);
        var offset = (int)BE32(d, 12 + 4 * Math.Clamp(index, 0, count - 1));
        var numTables = (d[offset + 4] << 8) | d[offset + 5];
        var len = 12 + 16 * numTables;
        var copy = (byte[])d.Clone();
        Array.Copy(d, offset, copy, 0, len);
        return copy;
    }

    private static uint BE32(byte[] d, int i) => (uint)(d[i] << 24 | d[i + 1] << 16 | d[i + 2] << 8 | d[i + 3]);
}
