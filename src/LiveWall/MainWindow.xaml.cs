using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace LiveWall;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private string? _toastPath;

    public MainWindow()
    {
        InitializeComponent();
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); Toast.Visibility = Visibility.Collapsed; };
        WallpaperEngine.StateChanged += OnEngineChanged;
        Library.Changed += OnLibraryChanged;
        StateChanged += (_, _) =>
        {
            // A maximized WindowChrome window overhangs the screen edge; pad it back in.
            RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            MaxBtn.Content = WindowState == WindowState.Maximized ? "" : "";
        };
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1, round = 2;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        };
        RefreshNowPlaying();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        Detail.Clear();
        GalleryPage.Shutdown();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        WallpaperEngine.StateChanged -= OnEngineChanged;
        Library.Changed -= OnLibraryChanged;
        base.OnClosed(e);
        App.Current.OnMainWindowClosed();
    }

    private void OnEngineChanged() => Dispatcher.BeginInvoke(() =>
    {
        RefreshNowPlaying();
        LibraryPage.RefreshHero();
    });

    private void OnLibraryChanged() => Dispatcher.BeginInvoke(() => LibraryPage.Refresh());

    // ------------------------------------------------------------------ title bar + nav

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (LibraryPage == null) return;
        HideDetail();
        LibraryPage.Visibility = NavLibrary.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        GalleryPage.Visibility = NavGallery.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (NavSettings.IsChecked == true) SettingsPage.Load();
        if (NavGallery.IsChecked != true) GalleryPage.CloseBrowser();
    }

    public void GoToLibrary() => NavLibrary.IsChecked = true;

    // ------------------------------------------------------------------ now playing

    private void RefreshNowPlaying()
    {
        var path = WallpaperEngine.LivePath;
        NowCard.Visibility = path != null ? Visibility.Visible : Visibility.Collapsed;
        if (path == null) return;
        NowThumb.Source = Thumbnails.ForFile(path, 320);
        bool paused = WallpaperEngine.IsPaused;
        NowText.Text = $"{(paused ? "Paused" : "Live")} · {Library.DisplayName(path)}";
        NowDot.Fill = paused ? Brushes.Orange : (Brush)FindResource("Live");
        NowPauseIcon.Text = paused ? "" : "";
    }

    private void NowCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (WallpaperEngine.LivePath is { } p) { GoToLibrary(); ShowDetail(p); }
    }

    private void NowPause_Click(object sender, RoutedEventArgs e)
    {
        TogglePause();
        e.Handled = true;
    }

    public void TogglePause()
    {
        var p = App.Current.Pauser;
        p.ManualPause = !WallpaperEngine.IsPaused;
        WallpaperEngine.SetPaused(p.ManualPause);
    }

    // ------------------------------------------------------------------ detail panel

    public void ShowDetail(string libraryPath)
    {
        Detail.ShowLibrary(libraryPath);
        DetailLayer.Visibility = Visibility.Visible;
    }

    public void ShowDetail(GalleryItem item)
    {
        Detail.ShowOnline(item);
        DetailLayer.Visibility = Visibility.Visible;
    }

    public void HideDetail()
    {
        Detail.Clear();
        DetailLayer.Visibility = Visibility.Collapsed;
    }

    private void DetailDim_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => HideDetail();

    // ------------------------------------------------------------------ toast

    /// <summary>Shows a message in the bottom-right corner. With a library path it offers Set as wallpaper.</summary>
    public void ShowToast(string title, string text, string? libraryPath = null, bool error = false, double? progress = null)
    {
        ToastTitle.Text = title;
        ToastText.Text = text;
        _toastPath = libraryPath;
        ToastDot.Fill = error ? Brushes.IndianRed : progress != null ? (Brush)FindResource("Accent") : (Brush)FindResource("Live");
        ToastThumb.Source = libraryPath != null ? Thumbnails.ForFile(libraryPath, 240) : null;
        ToastThumbBox.Visibility = libraryPath != null ? Visibility.Visible : Visibility.Collapsed;
        ToastActions.Visibility = libraryPath != null ? Visibility.Visible : Visibility.Collapsed;
        ToastProgressTrack.Visibility = progress != null ? Visibility.Visible : Visibility.Collapsed;
        if (progress != null) ToastProgress.Width = Math.Clamp(progress.Value, 0, 1) * 228;
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        if (progress == null) _toastTimer.Start();
    }

    private void ToastClose_Click(object sender, RoutedEventArgs e) => Toast.Visibility = Visibility.Collapsed;

    private void ToastSet_Click(object sender, RoutedEventArgs e)
    {
        if (_toastPath == null) return;
        SetWallpaper(_toastPath);
        Toast.Visibility = Visibility.Collapsed;
    }

    private void ToastShow_Click(object sender, RoutedEventArgs e)
    {
        if (_toastPath == null) return;
        Toast.Visibility = Visibility.Collapsed;
        GoToLibrary();
        ShowDetail(_toastPath);
    }

    /// <summary>Sets a library file as wallpaper and reports problems in a toast.</summary>
    public bool SetWallpaper(string path, DisplayTarget? target = null)
    {
        try
        {
            App.Current.ApplyWallpaper(path, target);
            LibraryPage.Refresh();
            return true;
        }
        catch (Exception ex)
        {
            ShowToast("Couldn't set wallpaper", ex.Message + " Details are in wallpaper-log.txt.", error: true);
            return false;
        }
    }

    public static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }
}
