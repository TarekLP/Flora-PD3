using FModel.Framework;
using Xunit;

namespace FModel.BlueprintGraph.Tests;

public class WindowPlacementTests
{
    private static readonly WindowBounds Primary = new(0, 0, 2560, 1440);
    private static readonly WindowBounds SecondaryLeft = new(-1920, 87, 1920, 1080);

    [Fact]
    public void DefaultIsCenteredOnPrimaryWorkArea()
    {
        var bounds = WindowPlacementHelper.GetDefaultBounds(Primary);

        Assert.Equal(2304, bounds.Width);
        Assert.Equal(1368, bounds.Height);
        Assert.Equal(128, bounds.Left);
        Assert.Equal(36, bounds.Top);
        Assert.True(bounds.Left >= Primary.Left && bounds.Right <= Primary.Right);
        Assert.True(bounds.Top >= Primary.Top && bounds.Bottom <= Primary.Bottom);
    }

    [Fact]
    public void RestoreKeepsPlacementOnConnectedSecondaryMonitor()
    {
        var saved = new WindowPlacement { Left = -1500, Top = 200, Width = 1400, Height = 900 };

        var restored = WindowPlacementHelper.Restore(saved, [Primary, SecondaryLeft]);

        Assert.Equal(new WindowBounds(-1500, 200, 1400, 900), restored);
    }

    [Fact]
    public void RestoreClampsLegacyOversizedWindowOntoTheMonitorItWasMostlyOn()
    {
        // The old CenterScreen behaviour with primary-sized bounds on the 1920x1080 second monitor.
        var saved = new WindowPlacement { Left = -2119, Top = -65, Width = 2318, Height = 1383 };

        var restored = WindowPlacementHelper.Restore(saved, [Primary, SecondaryLeft]);

        Assert.Equal(SecondaryLeft, restored);
    }

    [Fact]
    public void RestorePullsPartiallyOffscreenWindowBackInsideItsMonitor()
    {
        var saved = new WindowPlacement { Left = -200, Top = -100, Width = 1000, Height = 700 };

        var restored = WindowPlacementHelper.Restore(saved, [Primary]);

        Assert.Equal(new WindowBounds(0, 0, 1000, 700), restored);
    }

    [Fact]
    public void RestoreClampsOversizedWindowToWorkArea()
    {
        var saved = new WindowPlacement { Left = 100, Top = 100, Width = 4000, Height = 3000 };

        var restored = WindowPlacementHelper.Restore(saved, [Primary]);

        Assert.Equal(Primary, restored);
    }

    [Fact]
    public void RestoreFallsBackWhenSavedMonitorIsDisconnected()
    {
        var saved = new WindowPlacement { Left = 3000, Top = 100, Width = 1000, Height = 700 };

        var restored = WindowPlacementHelper.Restore(saved, [Primary, SecondaryLeft]);

        Assert.Null(restored);
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(double.NaN, 0, 1000, 700)]
    [InlineData(0, double.PositiveInfinity, 1000, 700)]
    [InlineData(0, 0, -400, 700)]
    public void RestoreRejectsInvalidBounds(double left, double top, double width, double height)
    {
        var saved = new WindowPlacement { Left = left, Top = top, Width = width, Height = height };

        Assert.Null(WindowPlacementHelper.Restore(saved, [Primary]));
    }

    [Fact]
    public void RestoreRejectsMissingPlacementOrWorkAreas()
    {
        Assert.Null(WindowPlacementHelper.Restore(null, [Primary]));
        Assert.Null(WindowPlacementHelper.Restore(new WindowPlacement { Width = 800, Height = 600 }, []));
    }
}
