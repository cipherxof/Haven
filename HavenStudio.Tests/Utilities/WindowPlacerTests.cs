using Avalonia;
using HavenStudio.Utils;

namespace HavenStudio.Tests.Utilities;

public sealed class WindowPlacerTests
{
    /// <summary>The primary monitor is the right one, as with two screens on one desk.</summary>
    private static readonly MonitorArea[] Monitors =
    [
        new(new PixelRect(0, 0, 2560, 1440), 1, false),
        new(new PixelRect(2560, 32, 2560, 1408), 1, true)
    ];
    private static readonly Size Size = new(1600, 960);

    [Fact]
    public void The_first_start_uses_the_primary_monitor() => Assert.Equal(
        new WindowPlacement(3040, 256, 1600, 960, false),
        WindowPlacer.Fit(null, Monitors, Size));

    [Fact]
    public void A_window_returns_to_its_place()
    {
        var saved = new WindowPlacement(40, 60, 1300, 800, false);
        Assert.Equal(saved, WindowPlacer.Fit(saved, Monitors, Size));
    }

    [Fact]
    public void A_maximized_window_returns_to_its_monitor() => Assert.Equal(
        new WindowPlacement(480, 240, 1600, 960, true),
        WindowPlacer.Fit(new WindowPlacement(0, 0, 1600, 960, true), Monitors, Size));

    [Theory]
    // Laptops with Windows and a task bar.
    [InlineData(1920, 1008, 1.5, 624)]
    [InlineData(1366, 728, 1, 680)]
    [InlineData(3840, 2064, 2, 984)]
    public void A_window_with_its_frame_is_never_higher_than_the_monitor(int width, int height, double scaling, double largest)
    {
        // Monitors can start anywhere.
        var area = new PixelRect(-width, 32, width, height);
        Assert.Equal(largest, WindowPlacer.GetLargestHeight(area, scaling));
    }

    [Fact]
    public void A_window_on_a_missing_monitor_goes_to_the_primary_one()
    {
        var saved = new WindowPlacement(6000, 100, 1300, 800, false);
        Assert.Equal(new WindowPlacement(3190, 336, 1300, 800, false), WindowPlacer.Fit(saved, Monitors, Size));
        Assert.Null(WindowPlacer.Fit(saved, [], Size));
    }

    [Fact]
    public void A_window_that_is_too_large_is_reduced() => Assert.Equal(
        new WindowPlacement(0, 0, 1280, 720, false),
        WindowPlacer.Fit(null, [new(new PixelRect(0, 0, 1920, 1080), 1.5, true)], Size));
}
