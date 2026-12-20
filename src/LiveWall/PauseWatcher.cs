using System;
using System.Windows.Threading;

namespace LiveWall;

/// <summary>Once a second, decides whether the animated wallpaper should be paused.</summary>
public sealed class PauseWatcher
{
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _timer;
    private readonly uint _ownPid = (uint)Environment.ProcessId;

    /// <summary>Paused by hand from the tray menu; overrides the automatic rule.</summary>
    public bool ManualPause { get; set; }

    public PauseWatcher(AppSettings settings)
    {
        _settings = settings;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Check();
        _timer.Start();
    }

    public void Check()
    {
        if (!WallpaperEngine.IsLiveActive) return;

        bool pause = ManualPause || (_settings.PauseOnBatterySaver && Native.BatterySaverOn()) || _settings.PauseMode switch
        {
            PauseMode.WhenCovered => DesktopIsCovered(),
            PauseMode.WhenAppFocused => IsRealAppWindow(Native.GetForegroundWindow()),
            _ => false,
        };
        WallpaperEngine.SetPaused(pause);
    }

    private bool DesktopIsCovered()
    {
        int screenW = Native.GetSystemMetrics(Native.SM_CXSCREEN);
        int screenH = Native.GetSystemMetrics(Native.SM_CYSCREEN);
        long screenArea = (long)screenW * screenH;
        bool covered = false;

        Native.EnumWindows((hwnd, _) =>
        {
            if (!IsRealAppWindow(hwnd)) return true;
            if (Native.IsZoomed(hwnd)) { covered = true; return false; }

            Native.GetWindowRect(hwnd, out var r);
            // Overlap with the primary monitor (which starts at 0,0).
            long w = Math.Max(0, Math.Min(r.Right, screenW) - Math.Max(r.Left, 0));
            long h = Math.Max(0, Math.Min(r.Bottom, screenH) - Math.Max(r.Top, 0));
            if (w * h >= screenArea * 0.95) { covered = true; return false; }
            return true;
        }, IntPtr.Zero);

        return covered;
    }

    /// <summary>True for normal, visible app windows (not the desktop, taskbar, overlays or this app).</summary>
    private bool IsRealAppWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return false;

        Native.GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == _ownPid) return false;

        // Hidden UWP/Store windows report as visible but are "cloaked".
        if (Native.DwmGetWindowAttribute(hwnd, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
            return false;

        var ex = Native.ExStyle(hwnd);
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0 || (ex & Native.WS_EX_TRANSPARENT) != 0) return false;

        switch (Native.ClassOf(hwnd))
        {
            case "Progman":
            case "WorkerW":
            case "Shell_TrayWnd":
            case "Shell_SecondaryTrayWnd":
                return false;
        }
        return true;
    }
}
