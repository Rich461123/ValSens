using System.Globalization;
using System.Numerics;
using Raylib_cs;

namespace ValSens.App.Ui;

/// <summary>極簡的立即模式 UI 元件（文字、按鈕、輸入欄、循環選擇）。</summary>
internal static class Gui
{
    /// <summary>介面縮放（以 1080p 為 1）。</summary>
    public static float S { get; set; } = 1;

    public const float Small = 20, Body = 26, Large = 38, Huge = 60;

    private static string? s_focused;
    private static readonly List<string> s_order = [];
    private static bool s_clickConsumed;

    public static void BeginFrame()
    {
        s_order.Clear();
        s_clickConsumed = false;
        s_texts.Clear();
        s_boxes.Clear();
        s_controls.Clear();
    }

    // ------------------------------------------------------------ 版面檢查（只在 --smoke view 開啟）

    /// <summary>開啟後記錄每幀畫的文字與框，EndFrame 時找出超出框、超出畫面、互相重疊的文字。</summary>
    public static bool AuditLayout { get; set; }
    public static List<string> LastIssues { get; } = [];
    private static readonly List<(Rectangle R, string Text)> s_texts = [];
    private static readonly List<Rectangle> s_boxes = [];
    private static readonly List<Rectangle> s_controls = [];

    /// <summary>3D 場景裡的文字（柱子角度標示）不算版面，畫的時候暫停記錄。</summary>
    public static bool AuditPaused { get; set; }

    private static void AuditFrame()
    {
        LastIssues.Clear();
        static string Short(string t) => (t.Length > 40 ? t[..40] + "…" : t).Replace("\n", " ");
        float W = Raylib.GetScreenWidth(), H = Raylib.GetScreenHeight();
        for (var i = 0; i < s_texts.Count; i++)
        {
            var (r, t) = s_texts[i];
            if (r.X < -1 || r.X + r.Width > W + 1 || r.Y + r.Height > H + 1)
                LastIssues.Add($"off-screen: \"{Short(t)}\" ({r.X:0},{r.Y:0},{r.Width:0}x{r.Height:0})");
            // 包住文字起點的最小框（面板 / 按鈕）
            Rectangle? box = null;
            foreach (var b in s_boxes)
                if (r.X >= b.X - 1 && r.X < b.X + b.Width && r.Y >= b.Y - 1 && r.Y < b.Y + b.Height
                    && (box == null || b.Width * b.Height < box.Value.Width * box.Value.Height))
                    box = b;
            if (box is { } c)
            {
                var over = r.X + r.Width - (c.X + c.Width);
                var under = r.Y + r.Height - (c.Y + c.Height);
                if (over > 2) LastIssues.Add($"overflow right {over:0}px: \"{Short(t)}\"");
                if (under > 2) LastIssues.Add($"overflow bottom {under:0}px: \"{Short(t)}\"");
            }
            // 文字壓到不是包住它的按鈕 / 輸入欄
            foreach (var b in s_controls)
            {
                if (r.X >= b.X - 1 && r.X < b.X + b.Width && r.Y >= b.Y - 1 && r.Y < b.Y + b.Height) continue;
                var bx = Math.Min(r.X + r.Width, b.X + b.Width) - Math.Max(r.X, b.X);
                var by = Math.Min(r.Y + r.Height, b.Y + b.Height) - Math.Max(r.Y, b.Y);
                if (bx > 4 && by > 4) LastIssues.Add($"under control {bx:0}px: \"{Short(t)}\"");
            }
            for (var j = i + 1; j < s_texts.Count; j++)
            {
                var (q, u) = s_texts[j];
                var ix = Math.Min(r.X + r.Width, q.X + q.Width) - Math.Max(r.X, q.X);
                var iy = Math.Min(r.Y + r.Height, q.Y + q.Height) - Math.Max(r.Y, q.Y);
                if (ix > 4 && iy > 0.3f * Math.Min(r.Height, q.Height) && !(r.X == q.X && r.Y == q.Y && t == u))
                    LastIssues.Add($"overlap: \"{Short(t)}\" × \"{Short(u)}\"");
            }
        }
    }

    public static void EndFrame()
    {
        if (AuditLayout) AuditFrame();
        // 點擊空白處取消焦點；Tab 切換到下一個輸入欄
        if (!s_clickConsumed && Raylib.IsMouseButtonPressed(MouseButton.Left)) s_focused = null;
        if (Raylib.IsKeyPressed(KeyboardKey.Tab) && s_order.Count > 0)
        {
            var i = s_focused == null ? -1 : s_order.IndexOf(s_focused);
            s_focused = s_order[(i + 1) % s_order.Count];
        }
    }

    public static void ClearFocus() => s_focused = null;

    public static bool AnyFieldFocused => s_focused != null;

    // ------------------------------------------------------------ 文字

    public static Vector2 Measure(string text, float size)
    {
        Fonts.Require(text);
        var px = size * S;
        var w = 0f;
        var h = px;
        foreach (var (seg, face) in Fonts.Runs(text))
        {
            var m = Raylib.MeasureTextEx(Fonts.Get(face, px), seg, px, 0);
            w += m.X;
            h = Math.Max(h, m.Y);
        }
        return new Vector2(w, h);
    }

    public static void Text(string text, float x, float y, float size, Color color)
    {
        Fonts.Require(text);
        var px = size * S;
        if (AuditLayout && !AuditPaused && text.Length > 0)
        {
            var m = Measure(text, size);
            s_texts.Add((new Rectangle(x, y, m.X, Math.Min(m.Y, px * 1.2f)), text));
        }
        var cx = MathF.Round(x);
        foreach (var (seg, face) in Fonts.Runs(text))
        {
            var font = Fonts.Get(face, px);
            Raylib.DrawTextEx(font, seg, new Vector2(cx, MathF.Round(y)), px, 0, color);
            cx += Raylib.MeasureTextEx(font, seg, px, 0).X;
        }
    }

    public static void TextCentered(string text, float cx, float y, float size, Color color)
        => Text(text, cx - Measure(text, size).X / 2, y, size, color);

    public static void TextRight(string text, float right, float y, float size, Color color)
        => Text(text, right - Measure(text, size).X, y, size, color);

    /// <summary>
    /// 把一段文字切成換行單位：中日韓文字每個字一個單位；拉丁 / 西里爾等以空白分隔的單字（含後面的空白）為一個單位。
    /// </summary>
    private static List<string> Tokens(string para)
    {
        var list = new List<string>();
        var word = new System.Text.StringBuilder();
        foreach (var r in para.EnumerateRunes())
        {
            var cp = r.Value;
            var cjk = cp is >= 0x2E80 and <= 0x9FFF or >= 0xAC00 and <= 0xD7AF or >= 0xF900 and <= 0xFAFF or >= 0xFF00 and <= 0xFFEF;
            if (cjk)
            {
                if (word.Length > 0) { list.Add(word.ToString()); word.Clear(); }
                list.Add(r.ToString());
            }
            else
            {
                word.Append(r.ToString());
                if (cp == ' ') { list.Add(word.ToString()); word.Clear(); }
            }
        }
        if (word.Length > 0) list.Add(word.ToString());
        return list;
    }

    /// <summary>自動換行（中日韓以字、其他語言以單字為單位）；回傳使用的高度。</summary>
    public static float Wrapped(string text, float x, float y, float width, float size, Color color, float lineGap = 1.35f, bool draw = true)
    {
        var lineH = size * S * lineGap;
        var cy = y;
        foreach (var para in text.Split('\n'))
        {
            var cur = new List<string>();
            foreach (var tok in Tokens(para))
            {
                var line = string.Concat(cur);
                if (Measure((line + tok).TrimEnd(), size).X <= width || cur.Count == 0)
                {
                    cur.Add(tok);
                    continue;
                }
                // 行首避頭：標點不放在下一行開頭。把上一行最後一個字一起帶到下一行（只剩一個字時才允許超出）
                var carry = new List<string>();
                if (NoLineStart.Contains(tok[0]))
                {
                    if (cur.Count < 2) { cur.Add(tok); continue; }
                    carry.Add(cur[^1]);
                    cur.RemoveAt(cur.Count - 1);
                }
                if (draw) Text(string.Concat(cur).TrimEnd(), x, cy, size, color);
                cy += lineH;
                cur = [.. carry, tok];
                if (cur.Count > 0) cur[0] = cur[0].TrimStart();
            }
            if (draw) Text(string.Concat(cur).TrimEnd(), x, cy, size, color);
            cy += lineH;
        }
        return cy - y;
    }

    /// <summary>換行後的高度（不畫）。</summary>
    public static float WrappedHeight(string text, float width, float size, float lineGap = 1.35f)
        => Wrapped(text, 0, 0, width, size, default, lineGap, draw: false);

    /// <summary>換行文字，放不下 maxHeight 時逐步縮小字級（最小 14）。回傳使用的高度。</summary>
    public static float WrappedFit(string text, float x, float y, float width, float maxHeight, float size, Color color, float lineGap = 1.35f)
    {
        while (size > 14 && WrappedHeight(text, width, size, lineGap) > maxHeight) size -= 1;
        return Wrapped(text, x, y, width, size, color, lineGap);
    }

    /// <summary>單行文字限制寬度：先縮小字級（最小 size×0.75），仍放不下就截斷加「…」。</summary>
    public static void TextFit(string text, float x, float y, float maxWidth, float size, Color color)
    {
        var min = Math.Max(14, size * 0.75f);
        var sz = size;
        while (sz > min && Measure(text, sz).X > maxWidth) sz -= 1;
        if (Measure(text, sz).X > maxWidth)
        {
            var t = text;
            while (t.Length > 1 && Measure(t + "…", sz).X > maxWidth) t = t[..^1];
            text = t.TrimEnd() + "…";
        }
        Text(text, x, y + (size - sz) * S * 0.5f, sz, color);
    }

    /// <summary>欄位標籤：放得下就單行；否則縮成小字，仍放不下就換成兩行（垂直置中於原本那一行）。</summary>
    public static void Label(string text, float x, float y, float width, float size, Color color)
    {
        if (Measure(text, size).X <= width) { Text(text, x, y, size, color); return; }
        if (Measure(text, Small).X <= width) { Text(text, x, y + (size - Small) * S * 0.5f, Small, color); return; }
        var h = WrappedHeight(text, width, Small, 1.15f);
        WrappedFit(text, x, y + size * S * 0.5f - h / 2, width, Small * S * 1.15f * 2.05f, Small, color, 1.15f);
    }

    /// <summary>表格標題列：每欄限制在下一欄開始之前。</summary>
    public static void Header(string[] head, float[] xs, float right, float y, float size, Color color)
    {
        for (var i = 0; i < head.Length; i++)
            TextFit(head[i], xs[i], y, (i + 1 < xs.Length ? xs[i + 1] : right) - xs[i] - 6 * S, size, color);
    }

    private const string NoLineStart = "。，、；：！？）」』%°,.;:!?)"; // i18n-ignore：斷行規則用的字元表

    // ------------------------------------------------------------ 容器

    public static void Panel(Rectangle r, Color? color = null)
    {
        if (AuditLayout) s_boxes.Add(r);
        Raylib.DrawRectangleRounded(r, 0.04f, 8, color ?? Theme.Panel);
        Raylib.DrawRectangleRoundedLinesEx(r, 0.04f, 8, 1, Theme.Line);
    }

    // ------------------------------------------------------------ 互動元件

    public static bool Button(Rectangle r, string label, bool enabled = true, bool primary = false, float size = Body)
    {
        var mouse = Raylib.GetMousePosition();
        var hover = enabled && Raylib.CheckCollisionPointRec(mouse, r);
        var bg = !enabled ? Theme.PanelLight : primary ? (hover ? Theme.Accent : Theme.AccentDark) : (hover ? Theme.Line : Theme.PanelLight);
        Raylib.DrawRectangleRounded(r, 0.2f, 8, bg);
        if (AuditLayout) { s_boxes.Add(r); s_controls.Add(r); }
        // 文字放不下時逐步縮小（翻譯後長度差很多），最小到 Small
        var m = Measure(label, size);
        while (m.X > r.Width - 16 * S && size > Small)
        {
            size = Math.Max(Small, size - 2);
            m = Measure(label, size);
        }
        Text(label, r.X + (r.Width - m.X) / 2, r.Y + (r.Height - m.Y) / 2, size, enabled ? Theme.Text : Theme.Muted);
        if (hover) Raylib.SetMouseCursor(MouseCursor.PointingHand);
        var clicked = hover && Raylib.IsMouseButtonPressed(MouseButton.Left);
        if (clicked) s_clickConsumed = true;
        return clicked;
    }

    /// <summary>數字輸入欄。value 為字串緩衝區。</summary>
    public static void NumberField(string id, Rectangle r, ref string value, int maxLen = 10)
        => Field(id, r, ref value, maxLen, c => char.IsAsciiDigit(c) || c == '.');

    /// <summary>ASCII 文字輸入欄（中文輸入法不支援，名稱請用英數）。</summary>
    public static void TextField(string id, Rectangle r, ref string value, int maxLen = 32)
        => Field(id, r, ref value, maxLen, c => c >= 32 && c < 127);

    private static void Field(string id, Rectangle r, ref string value, int maxLen, Func<char, bool> accept)
    {
        if (AuditLayout) { s_boxes.Add(r); s_controls.Add(r); }
        s_order.Add(id);
        var mouse = Raylib.GetMousePosition();
        var hover = Raylib.CheckCollisionPointRec(mouse, r);
        if (hover && Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            s_focused = id;
            s_clickConsumed = true;
        }
        if (hover) Raylib.SetMouseCursor(MouseCursor.IBeam);
        var focused = s_focused == id;
        if (focused)
        {
            int ch;
            while ((ch = Raylib.GetCharPressed()) > 0)
                if (ch < 0x10000 && accept((char)ch) && value.Length < maxLen) value += (char)ch;
            if ((Raylib.IsKeyPressed(KeyboardKey.Backspace) || Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace)) && value.Length > 0)
                value = value[..^1];
            if (Raylib.IsKeyPressed(KeyboardKey.Enter)) s_focused = null;
        }
        Raylib.DrawRectangleRounded(r, 0.15f, 8, new Color(11, 18, 26, 255));
        Raylib.DrawRectangleRoundedLinesEx(r, 0.15f, 8, focused ? 2 : 1, focused ? Theme.Cyan : Theme.Line);
        var shown = value + (focused && (int)(Raylib.GetTime() * 2) % 2 == 0 ? "|" : "");
        var m = Measure("Ag", Body);
        Text(shown, r.X + 10 * S, r.Y + (r.Height - m.Y) / 2, Body, Theme.Text);
    }

    /// <summary>點擊循環切換的選擇器。</summary>
    public static bool Cycle(Rectangle r, IReadOnlyList<string> options, ref int index)
    {
        var changed = false;
        if (Button(r, L.F("〈  {0}  〉", options[index])))
        {
            index = (index + 1) % options.Count;
            changed = true;
        }
        return changed;
    }

    public static double? ParsePositive(string s)
        => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v > 0 ? v : null;

    /// <summary>帶正負號的數字（四捨五入後為 0 時顯示 +）。</summary>
    public static string Signed(double v, string fmt = "0.00")
    {
        if (!double.IsFinite(v)) return "—";
        var text = Math.Abs(v).ToString(fmt, CultureInfo.InvariantCulture);
        var zero = double.Parse(text, CultureInfo.InvariantCulture) == 0;
        return (v < 0 && !zero ? "-" : "+") + text;
    }

    public static string F(double v, string fmt = "0.00") => double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "—";
}
