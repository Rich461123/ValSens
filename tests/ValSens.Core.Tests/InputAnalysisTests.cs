using ValSens.Core.Input;
using ValSens.Core.Math;

namespace ValSens.Core.Tests;

public class InputAnalysisTests
{
    private static List<RawMouseEvent> Uniform(int count, long periodUs)
        => Enumerable.Range(0, count).Select(i => new RawMouseEvent(i * periodUs, 1, 0)).ToList();

    [Fact] public void EventRate_1000Hz() => Assert.Equal(1000, InputAnalysis.EventRate(Uniform(200, 1000)).EstimatedHz, 1e-9);
    [Fact] public void EventRate_8000Hz() => Assert.Equal(8000, InputAnalysis.EventRate(Uniform(800, 125)).EstimatedHz, 1e-6);

    [Fact]
    public void EventRate_ExcludesPauses()
    {
        var ev = Uniform(200, 1000);
        ev.Add(new RawMouseEvent(5_000_000, 1, 0));
        Assert.Equal(1000, InputAnalysis.EventRate(ev).EstimatedHz, 1e-9);
    }

    [Fact]
    public void EventRate_IgnoresButtonOnlyEvents()
    {
        List<RawMouseEvent> ev = [new(0, 1, 0), new(1000, 0, 0, MouseButtonChange.LeftDown), new(2000, 1, 0)];
        Assert.Equal(2, InputAnalysis.EventRate(ev).MovingEvents);
    }

    [Fact]
    public void Dpi_10cm3150Counts_Is800()
    {
        var r = InputAnalysis.EstimateDpi([new(10, 3150, 0)], 800)!;
        Assert.Equal(800.1, r.MeanDpi, 1e-9);
        Assert.Equal(0.1 / 800, r.DeviationFromDeclared!.Value, 1e-12);
        // 另一軸漂移計入直線位移：sqrt(3150² + 3²)
        Assert.Equal(System.Math.Sqrt(3150.0 * 3150 + 9) / 10 * 2.54, InputAnalysis.EstimateDpi([new(10, 3150, 3)], 800)!.MeanDpi, 1e-9);
    }

    [Fact]
    public void Dpi_VerticalMovementWorks()
        => Assert.Equal(800.1, InputAnalysis.EstimateDpi([new(10, 0, -3150)], 800)!.MeanDpi, 1e-9);

    [Fact]
    public void Dpi_RotatedGrip_UsesStraightLineDisplacement()
    {
        // 握滑鼠時感測器與尺夾 15°：X 只量到 cos15° 的距離
        var c = 3150.0;
        var a = 15 * System.Math.PI / 180;
        var t = new DpiCalibrationTrial(10, (long)System.Math.Round(c * System.Math.Cos(a)), (long)System.Math.Round(-c * System.Math.Sin(a)));
        Assert.Equal(800.1, InputAnalysis.EstimateDpi([t], 800)!.MeanDpi, 0.1);
        Assert.Equal(15, t.AngleDeg, 0.05);
    }

    [Fact]
    public void Dpi_ConsistentTrials_HighConfidenceAndPassed()
    {
        var r = InputAnalysis.EstimateDpi([new(10, 3150, 0), new(10, -3140, 0), new(10, 3160, 0)], 800)!;
        Assert.Equal(CalibrationConfidence.High, r.Confidence);
        Assert.True(r.Passed);
    }

    [Fact]
    public void Dpi_LargeDeviation_NotPassed()
    {
        var r = InputAnalysis.EstimateDpi([new(10, 3500, 0), new(10, 3500, 0), new(10, 3510, 0)], 800)!;
        Assert.Equal(CalibrationConfidence.High, r.Confidence);
        Assert.False(r.Passed); // 實測 ≈ 890 DPI，偏差 11%
    }

    [Fact]
    public void Dpi_Inconsistent_LowConfidence()
        => Assert.Equal(CalibrationConfidence.Low, InputAnalysis.EstimateDpi([new(10, 3000, 0), new(10, 4000, 0)], 800)!.Confidence);

    [Fact] public void Dpi_NoData_Null() => Assert.Null(InputAnalysis.EstimateDpi([], 800));

    [Fact]
    public void DirectionChanges_Counted()
    {
        var ev = new[] { 5, 3, -2, -4, 1, 2, -1 }.Select(dx => new RawMouseEvent(0, dx, 0));
        Assert.Equal(3, InputAnalysis.DirectionChanges(ev, Axis.Yaw));
    }

    [Fact]
    public void DirectionChanges_IgnoresNoise()
    {
        var ev = new[] { 5, -1, 5 }.Select(dx => new RawMouseEvent(0, dx, 0));
        Assert.Equal(0, InputAnalysis.DirectionChanges(ev, Axis.Yaw, minCounts: 2));
    }
}
