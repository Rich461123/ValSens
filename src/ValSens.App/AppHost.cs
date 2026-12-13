using System.Collections.Concurrent;
using Raylib_cs;
using ValSens.App.Platform;
using ValSens.App.Ui;
using ValSens.App.World;
using ValSens.Core.Domain;
using ValSens.Core.Input;
using ValSens.Data;
using ValSens.Input.Windows;

namespace ValSens.App;

internal interface IScreen
{
    void Update();
    void Draw();
    /// <summary>此畫面是否需要鎖定游標（3D 測試畫面）。</summary>
    bool LockCursor => false;
}

/// <summary>全域狀態：資料庫、輸入擷取、目前設定檔、畫面切換。</summary>
internal sealed class AppHost : IDisposable
{
    public const string AppVersion = "0.9.1";

    private readonly ValSensDatabase _db;
    private readonly object _dbLock = new();
    private readonly BlockingCollection<Action<ValSensDatabase>> _writes = new();
    private readonly Thread _writer;
    private double _lastRegistrationCheck;

    public RawInputCapture Input { get; }
    public Look Look { get; } = new();
    public string DataDir { get; }
    public nint Hwnd { get; }
    public IScreen Screen { get; private set; } = null!;
    public bool QuitRequested { get; set; }

    /// <summary>本幀取出的原始事件（依時間順序）。各畫面自行決定如何套用。</summary>
    public List<RawMouseEvent> Events { get; } = new(8192);

    /// <summary>本程式是否在前景（只有前景才能收到完整回報率）。</summary>
    public bool Focused { get; private set; }

    public UserProfile? Profile { get; private set; }
    public BaselineSettings? Baseline { get; private set; }

    /// <summary>測試模組使用的指定靈敏度（null = 基準靈敏度）。只在本次執行有效，不寫入設定。</summary>
    public double? TestSensOverride { get; set; }
    /// <summary>測試模組實際使用的靈敏度。</summary>
    public double TestSens => TestSensOverride ?? Baseline!.Sens;
    /// <summary>「依序測試全部」剩下的項目；回到測試模組頁時清空。</summary>
    public Queue<Func<AppHost, IScreen>> TestQueue { get; } = new();
    /// <summary>這次依序測試的總項目數（顯示進度用）。</summary>
    public int TestQueueTotal { get; set; }
    public DpiCalibrationResult? DpiCalibration { get; private set; }
    public List<CalibrationEntry> Calibrations { get; private set; } = [];

    /// <summary>最近一段時間內的前景回報率估計。</summary>
    public double RecentHz { get; private set; } = double.NaN;
    private readonly Queue<RawMouseEvent> _rateWindow = new();

    public static int W => Raylib.GetScreenWidth();
    public static int H => Raylib.GetScreenHeight();

    public AppHost(string dataDir, nint hwnd)
    {
        DataDir = dataDir;
        Hwnd = hwnd;
        Directory.CreateDirectory(dataDir);
        _db = ValSensDatabase.Open(Path.Combine(dataDir, "valsens.db"));
        _writer = new Thread(WriterLoop) { IsBackground = true, Name = "DbWriter" };
        _writer.Start();
        Input = new RawInputCapture(CaptureWindowMode.MessageOnly);
        Input.Start();
        Settings = AppSettings.Current;
        Reload();
    }

    /// <summary>使用者偏好（例如追蹤速度），存在資料夾的 settings.json。</summary>
    public AppSettings Settings { get; }

    // ------------------------------------------------------------ 資料庫

    /// <summary>同步讀寫（主執行緒）。</summary>
    public T Db<T>(Func<ValSensDatabase, T> f)
    {
        lock (_dbLock) return f(_db);
    }

    public void Db(Action<ValSensDatabase> f)
    {
        lock (_dbLock) f(_db);
    }

    /// <summary>背景寫入（大量原始資料），不阻塞畫面。</summary>
    public void DbAsync(Action<ValSensDatabase> f) => _writes.Add(f);

    /// <summary>等待所有背景寫入完成。</summary>
    public void FlushWrites()
    {
        using var done = new ManualResetEventSlim();
        _writes.Add(_ => done.Set());
        done.Wait(TimeSpan.FromSeconds(30));
    }

    private void WriterLoop()
    {
        foreach (var w in _writes.GetConsumingEnumerable())
        {
            try
            {
                lock (_dbLock) w(_db);
            }
            catch (Exception ex)
            {
                Log.Error("背景寫入失敗", ex);
            }
        }
    }

    public void Reload()
    {
        lock (_dbLock)
        {
            Profile = _db.GetLatestProfile();
            Baseline = Profile == null ? null : _db.GetBaseline(Profile.Id);
            Calibrations = Profile == null ? [] : _db.GetCalibrations(Profile.Id);
        }
        Look.Sens = Baseline?.Sens ?? 0.35;
        // DPI 估計使用最近 6 次尺量
        var ruler = Calibrations.Where(c => c.Kind == "dpi_ruler" && !c.Excluded && c.DistanceCm > 0).TakeLast(6)
            .Select(c => new DpiCalibrationTrial(c.DistanceCm!.Value, c.CountsX, c.CountsY)).ToList();
        DpiCalibration = Baseline == null ? null : InputAnalysis.EstimateDpi(ruler, Baseline.Dpi);
    }

    /// <summary>
    /// 本次 session 的輸入品質：前景 Raw Input、無絕對座標、DPI 校準可信度高 → VerifiedRaw。
    /// DPI 與標示值的偏差不影響此等級（遊戲與本工具讀取相同 counts），只影響 cm/360° 換算。
    /// </summary>
    public InputQuality CurrentQuality()
    {
        if (Input.AbsoluteEventCount > 0) return InputQuality.Reference;
        return DpiCalibration?.Confidence == CalibrationConfidence.High ? InputQuality.VerifiedRaw : InputQuality.RawUncalibrated;
    }

    /// <summary>實測 DPI（若已校準且可信），否則 null。</summary>
    public double? MeasuredDpi => DpiCalibration?.Confidence >= CalibrationConfidence.Medium ? DpiCalibration.MeanDpi : null;

    // ------------------------------------------------------------ 每幀

    public void Go(IScreen screen)
    {
        Screen = screen;
        Gui.ClearFocus();
    }

    public void BeginFrame()
    {
        Focused = Win32.GetForegroundWindow() == Hwnd;
        Events.Clear();
        Input.Drain(Events);

        // 回報率估計：最近 1 秒的前景移動封包
        var now = Input.NowUs;
        foreach (var e in Events)
            if (e.HasMotion && !e.Background) _rateWindow.Enqueue(e);
        while (_rateWindow.Count > 0 && _rateWindow.Peek().TimeUs < now - 1_000_000) _rateWindow.Dequeue();
        if (_rateWindow.Count > 200)
            RecentHz = InputAnalysis.EventRate(_rateWindow.ToList()).EstimatedHz;

        // 每 0.5 秒確認 raw input 登記沒有被其他元件搶走
        var t = Raylib.GetTime();
        if (t - _lastRegistrationCheck > 0.5)
        {
            _lastRegistrationCheck = t;
            if (!Input.EnsureRegistered()) Log.Info("Raw input 登記被搶走，已重新登記");
        }

        // 游標：3D 畫面且在前景時鎖在中央並隱藏
        if (Screen.LockCursor && Focused)
        {
            Win32.LockCursorToCenter(Hwnd);
            Raylib.HideCursor();
        }
        else
        {
            Win32.UnlockCursor();
            Raylib.ShowCursor();
        }
    }

    public void Dispose()
    {
        _writes.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(30));
        Input.Dispose();
        Win32.UnlockCursor();
        _db.Dispose();
        _writes.Dispose();
    }
}

