using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;

namespace HavenStudio.Utils;

/// <summary>Where the main window was. X and Y are screen pixels, the size is the one it has when not maximized.</summary>
public sealed record WindowPlacement(int X, int Y, double Width, double Height, bool IsMaximized);

/// <param name="Area">The part of the monitor without docks and bars, in screen pixels.</param>
public sealed record MonitorArea(PixelRect Area, double Scaling, bool IsPrimary);

/// <summary>Keeps windows on the monitor that the user works on.</summary>
public static class WindowPlacer
{
    /// <summary>How much of the title bar must be on a monitor so that the window can be reached.</summary>
    private const int ReachableWidth = 160;
    private const int ReachableHeight = 40;

    /// <summary>Room for the title bar and the frame that the system adds to a window.</summary>
    private const double FrameHeight = 48;

    /// <summary>Puts the main window where it was, or on the primary monitor when it cannot go there.</summary>
    public static void Restore(Window window, WindowPlacement? saved)
    {
        var monitors = window.Screens.All
            .Select(screen => new MonitorArea(screen.WorkingArea, screen.Scaling, screen.IsPrimary))
            .ToArray();
        if (Fit(saved, monitors, new Size(window.Width, window.Height)) is not { } placement)
        {
            return;
        }
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Width = Math.Max(window.MinWidth, placement.Width);
        window.Height = Math.Max(window.MinHeight, placement.Height);
        window.Position = new PixelPoint(placement.X, placement.Y);
        if (placement.IsMaximized)
        {
            window.WindowState = WindowState.Maximized;
        }
    }

    public static WindowPlacement? Fit(WindowPlacement? saved, IReadOnlyList<MonitorArea> monitors, Size size)
    {
        if (monitors.Count == 0)
        {
            return null;
        }
        if (saved != null)
        {
            size = new Size(saved.Width, saved.Height);
            var titleBar = new PixelRect(saved.X, saved.Y, (int)Math.Max(saved.Width, ReachableWidth), ReachableHeight);
            var monitor = monitors
                .Select(monitor => (Monitor: monitor, Overlap: monitor.Area.Intersect(titleBar)))
                .Where(pair => pair.Overlap.Width >= ReachableWidth && pair.Overlap.Height >= ReachableHeight / 2)
                .OrderByDescending(pair => pair.Overlap.Width)
                .Select(pair => pair.Monitor)
                .FirstOrDefault();
            if (monitor != null)
            {
                return saved.IsMaximized ? Center(monitor, size, isMaximized: true) : saved;
            }
        }
        return Center(monitors.FirstOrDefault(monitor => monitor.IsPrimary) ?? monitors[0], size, saved?.IsMaximized == true);
    }

    /// <summary>Opens an independent window over another one. The system would put it on any monitor.</summary>
    public static void CenterOn(Window window, Window? owner)
    {
        if (owner is not { IsVisible: true } || owner.WindowState == WindowState.Minimized)
        {
            return;
        }
        var scaling = owner.RenderScaling;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = new PixelPoint(
            owner.Position.X + (int)((owner.ClientSize.Width - window.Width) * scaling / 2),
            owner.Position.Y + Math.Max(0, (int)((owner.ClientSize.Height - window.Height) * scaling / 2)));
    }

    /// <summary>
    /// Keeps a window that is as high as its content on the monitor of its owner. Avalonia only moves a window back onto
    /// the monitor when all of it fits. The title bar of a higher one is above the monitor, where nobody can reach it.
    /// </summary>
    public static void LimitHeight(Window window, Window owner)
    {
        if (owner.Screens.ScreenFromWindow(owner) is { } screen)
        {
            window.MaxHeight = GetLargestHeight(screen.WorkingArea, owner.DesktopScaling);
        }
    }

    /// <summary>The largest height of a window without its frame that fits on a monitor.</summary>
    /// <param name="area">The part of the monitor without docks and bars, in screen pixels.</param>
    public static double GetLargestHeight(PixelRect area, double scaling) => area.Height / scaling - FrameHeight;

    private static WindowPlacement Center(MonitorArea monitor, Size size, bool isMaximized)
    {
        var area = monitor.Area;
        var width = Math.Min(size.Width, area.Width / monitor.Scaling);
        var height = Math.Min(size.Height, area.Height / monitor.Scaling);
        return new WindowPlacement(
            area.X + (int)((area.Width - width * monitor.Scaling) / 2),
            area.Y + (int)((area.Height - height * monitor.Scaling) / 2),
            width,
            height,
            isMaximized);
    }
}
