using System.Globalization;

namespace ValSens.App;

/// <summary>寫入 data\valsens.log 的簡易記錄。</summary>
internal static class Log
{
    private static string? s_path;
    private static readonly object Sync = new();

    public static void Init(string dataDir) => s_path = Path.Combine(dataDir, "valsens.log");

    public static bool Verbose { get; set; }

    public static void Info(string msg) => Write("INFO", msg);

    public static void Debug(string msg)
    {
        if (Verbose) Write("DEBUG", msg);
    }

    public static void Error(string msg, Exception? ex = null) => Write("ERROR", ex == null ? msg : $"{msg}: {ex}");

    private static void Write(string level, string msg)
    {
        if (s_path == null) return;
        lock (Sync)
        {
            try
            {
                File.AppendAllText(s_path, $"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)} {level} {msg}{Environment.NewLine}");
            }
            catch (IOException) { }
        }
    }
}
