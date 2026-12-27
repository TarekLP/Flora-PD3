using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;

namespace FModel.Framework;

/// <summary>
/// The work area of every connected monitor, converted to the device-independent pixels WPF uses for
/// Window.Left/Top/Width/Height. Flora is system-DPI aware, so WPF coordinates are physical pixels divided by the
/// system DPI scale on every monitor.
/// </summary>
public static class ScreenLayout
{
    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref NativeRect monitorRect, IntPtr data);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public int Flags;
    }

    private const int MonitorInfoPrimary = 0x1;

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clipRect, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForSystem();

    /// <summary>All monitor work areas and the primary one (the monitor Windows marks as main display).</summary>
    public static IReadOnlyList<WindowBounds> GetWorkAreas(out WindowBounds primary)
    {
        var dpi = GetDpiForSystem();
        var scale = dpi == 0 ? 1d : dpi / 96d;

        var workAreas = new List<WindowBounds>();
        WindowBounds? primaryArea = null;
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr hMonitor, IntPtr hdc, ref NativeRect monitorRect, IntPtr data)
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(hMonitor, ref info))
                return true;

            var area = new WindowBounds(
                info.Work.Left / scale,
                info.Work.Top / scale,
                (info.Work.Right - info.Work.Left) / scale,
                (info.Work.Bottom - info.Work.Top) / scale);
            workAreas.Add(area);
            if ((info.Flags & MonitorInfoPrimary) != 0)
                primaryArea = area;
            return true;
        }, IntPtr.Zero);

        if (workAreas.Count == 0)
        {
            var workArea = SystemParameters.WorkArea;
            var fallback = new WindowBounds(workArea.Left, workArea.Top, workArea.Width, workArea.Height);
            workAreas.Add(fallback);
            primaryArea = fallback;
        }

        primary = primaryArea ?? workAreas[0];
        return workAreas;
    }
}
