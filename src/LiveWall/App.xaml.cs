using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace LiveWall;

public partial class App : Application
{
    public AppSettings Settings { get; private set; } = new();
    public PauseWatcher Pauser { get; private set; } = null!;
    private WinForms.NotifyIcon? _tray;
    private MainWindow? _window;
    private TrayFlyout? _flyout;

    public static new App Current => (App)Application.Current;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        var args = e.Args;

        // A freshly downloaded update: wait for the old copy to close, install over it, reopen.
        if (args.Contains("--wait-for")) { Updater.FinishInstall(this, args); return; }
        if (args.Contains("--uninstall")) { Shutdown(Install.Uninstall(quiet: args.Contains("--quiet"))); return; }
        if (args.Contains("--install"))
        {
            // Quiet install for scripts (e.g. PC Manager): copy in, add shortcuts, then exit.
            Shutdown(Install.IsInstalledCopy ? 0 : Install.CopyToInstallDir() ? 0 : 1);
            return;
        }
#if !DEBUG
        // Opened from Downloads or anywhere else: install into Programs and open the installed copy instead.
        if (!Install.IsInstalledCopy && !args.Contains("--portable") && Install.TryInstallAndRelaunch(args)) { Shutdown(); return; }
#endif
        // Already running: SingleInstance has asked that copy to show its window.
        if (!SingleInstance.Claim()) { Shutdown(); return; }
        SingleInstance.Listen(ShowMainWindow, ExitApp);
        if (Install.IsInstalledCopy) Install.WriteUninstallEntry();

        Settings = AppSettings.Load();
        Library.Load();
        WallpaperEngine.Method = Settings.AttachMethod;
        WallpaperEngine.UseWebEngine = !Settings.ClassicEngine;
        Pauser = new PauseWatcher(Settings);
        CreateTray();

        // Bring back the GIF/video wallpapers (still images are remembered by Windows itself).
        WallpaperEngine.LayoutChanged += SaveLive;
        try
        {
            if (Settings.LiveWallpapers is { Count: > 0 } saved)
                WallpaperEngine.Restore(saved, p => Library.Info(p).Fit ?? Settings.DefaultFit, muted: !Settings.PlaySound);
            else if (Settings.LiveWallpapers == null && Settings.CurrentWallpaper is { } last && File.Exists(last)
                     && MediaTypes.Of(last) is MediaKind.Gif or MediaKind.Video)
                ApplyWallpaper(last); // settings from before multi-display support
            Pauser.Check();
        }
        catch { /* the log explains; don't block startup */ }

        if (!args.Contains("--background")) ShowMainWindow();
        if (Install.IsInstalledCopy) _ = Updater.CheckOnStartupAsync();
    }

    public bool IsMainWindowVisible => _window is { IsVisible: true } w && w.WindowState != WindowState.Minimized;

    /// <summary>
    /// Sets a library file as the wallpaper using its saved fit and the sound setting,
    /// on the given displays (null = the displays picked last time, or all of them).
    /// </summary>
    public void ApplyWallpaper(string path, DisplayTarget? target = null)
    {
        var fit = Library.Info(path).Fit ?? Settings.DefaultFit;
        if (target != null) Settings.LastTarget = target;
        WallpaperEngine.Apply(path, fit, muted: !Settings.PlaySound, target ?? Settings.LastTarget);
        Settings.CurrentWallpaper = path;
        SaveLive();
        Pauser.Check();
    }

    /// <summary>The fit of a file changed: redraw it if it is showing.</summary>
    public void RefreshFit(string path, FitMode fit)
    {
        if (WallpaperEngine.IsLive(path)) { WallpaperEngine.UpdateFit(path, fit); return; }
        if (MediaTypes.Of(path) == MediaKind.Image && string.Equals(Settings.CurrentWallpaper, path, StringComparison.OrdinalIgnoreCase))
            ApplyWallpaper(path);
    }

    public void StopLive()
    {
        WallpaperEngine.Stop();
        Settings.CurrentWallpaper = null;
        SaveLive();
    }

    private void SaveLive()
    {
        Settings.LiveWallpapers = WallpaperEngine.Snapshot();
        Settings.Save();
    }

    public void ShowMainWindow()
    {
        _flyout?.Hide();
        _window ??= new MainWindow();
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>Main window closed: keep running in the tray only if a live wallpaper needs us.</summary>
    public void OnMainWindowClosed()
    {
        _window = null;
        if (!WallpaperEngine.IsLiveActive) ExitApp();
    }

    public void ExitApp()
    {
        WallpaperEngine.Stop();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        SingleInstance.Release();
        Shutdown();
    }

    private void CreateTray()
    {
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Open LiveWall", null, (_, _) => ShowMainWindow());
        menu.Items.Add("Stop live wallpaper", null, (_, _) => StopLive());
        menu.Items.Add("Check for updates", null, async (_, _) =>
        {
            var status = await Updater.CheckNowAsync();
            if (!status.Contains("is available")) MessageBox.Show(status, "LiveWall", MessageBoxButton.OK, MessageBoxImage.Information);
        });
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApp());

        _tray = new WinForms.NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = "LiveWall",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button != WinForms.MouseButtons.Left) return;
            _flyout ??= new TrayFlyout();
            if (_flyout.IsVisible) _flyout.Hide(); else _flyout.ShowNearTray();
        };
    }

    private static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var res = GetResourceStream(new Uri("pack://application:,,,/app.ico"));
            if (res != null) return new System.Drawing.Icon(res.Stream, WinForms.SystemInformation.SmallIconSize);
        }
        catch { }
        return System.Drawing.SystemIcons.Application;
    }

    private void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try { File.AppendAllText(Path.Combine(AppSettings.DataDir, "error-log.txt"), $"--- {DateTime.Now}\n{e.Exception}\n"); } catch { }
        MessageBox.Show(e.Exception.Message, "LiveWall hit a problem", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
