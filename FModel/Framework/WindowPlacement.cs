#nullable enable
using System;
using System.Collections.Generic;

namespace FModel.Framework;

/// <summary>A window rectangle in the same device-independent pixels WPF uses for Window.Left/Top/Width/Height.</summary>
public readonly record struct WindowBounds(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;

    public bool IsEmpty => !double.IsFinite(Left) || !double.IsFinite(Top) || !double.IsFinite(Width) || !double.IsFinite(Height) ||
                           Width <= 0 || Height <= 0;

    public double IntersectionWidth(WindowBounds other) => Math.Max(0, Math.Min(Right, other.Right) - Math.Max(Left, other.Left));
    public double IntersectionHeight(WindowBounds other) => Math.Max(0, Math.Min(Bottom, other.Bottom) - Math.Max(Top, other.Top));
    public double IntersectionArea(WindowBounds other) => IntersectionWidth(other) * IntersectionHeight(other);
}

/// <summary>Last position and size of the main window, saved in the user settings.</summary>
public sealed class WindowPlacement
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>
/// Decides where the main window opens: a saved placement clamped to a connected monitor when it is still
/// usable, otherwise centered on the primary monitor at a size that fits its work area.
/// </summary>
public static class WindowPlacementHelper
{
    public const double DefaultWidthRatio = 0.90;
    public const double DefaultHeightRatio = 0.95;

    public static WindowBounds GetDefaultBounds(WindowBounds workArea)
    {
        if (workArea.IsEmpty)
            return new WindowBounds(0, 0, 1280, 720);

        var width = Math.Round(workArea.Width * DefaultWidthRatio);
        var height = Math.Round(workArea.Height * DefaultHeightRatio);
        return new WindowBounds(
            workArea.Left + Math.Round((workArea.Width - width) / 2),
            workArea.Top + Math.Round((workArea.Height - height) / 2),
            width,
            height);
    }

    /// <summary>
    /// Returns the saved bounds made fully visible on the monitor it overlaps most, or null when it was saved on
    /// a monitor that is no longer connected (the caller then falls back to <see cref="GetDefaultBounds"/>).
    /// </summary>
    public static WindowBounds? Restore(WindowPlacement? saved, IReadOnlyList<WindowBounds>? workAreas)
    {
        if (saved is null || workAreas is null || workAreas.Count == 0)
            return null;

        var bounds = new WindowBounds(saved.Left, saved.Top, saved.Width, saved.Height);
        if (bounds.IsEmpty)
            return null;

        WindowBounds? target = null;
        var bestOverlap = 0d;
        foreach (var workArea in workAreas)
        {
            if (workArea.IsEmpty)
                continue;

            var overlap = bounds.IntersectionArea(workArea);
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                target = workArea;
            }
        }

        if (target is not { } work)
            return null;

        var width = Math.Min(bounds.Width, work.Width);
        var height = Math.Min(bounds.Height, work.Height);
        var left = Math.Clamp(bounds.Left, work.Left, work.Right - width);
        var top = Math.Clamp(bounds.Top, work.Top, work.Bottom - height);
        return new WindowBounds(left, top, width, height);
    }
}
