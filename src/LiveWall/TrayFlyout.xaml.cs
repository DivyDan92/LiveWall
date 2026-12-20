using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace LiveWall;

public partial class TrayFlyout : Window
{
    public TrayFlyout()
    {
        InitializeComponent();
        WallpaperEngine.StateChanged += () => Dispatcher.BeginInvoke(Refresh);
    }

    public void ShowNearTray()
    {
        Refresh();
        Show();
        var area = SystemParameters.WorkArea;
        Left = area.Right - ActualWidth - 4;
        Top = area.Bottom - ActualHeight - 4;
        Activate();
    }

    private void Refresh()
    {
        var path = WallpaperEngine.LivePath;
        bool live = path != null;
        EmptyText.Visibility = live ? Visibility.Collapsed : Visibility.Visible;
        LiveBadge.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        PauseBtn.IsEnabled = MuteBtn.IsEnabled = StopBtn.IsEnabled = live;
        Thumb.Source = live ? Thumbnails.ForFile(path!, 400) : null;
        FlyTitle.Text = live ? Library.DisplayName(path!) : "LiveWall";
        bool paused = WallpaperEngine.IsPaused;
        BadgeText.Text = paused ? "PAUSED" : "LIVE";
        Status.Text = !live ? "Pick a GIF or video in your library" :
            $"{MediaTypes.Word(MediaTypes.Of(path!))} · {(paused ? "Paused" : "Playing")}";
        PauseBtn.Content = Labeled(paused ? "" : "", paused ? "Play" : "Pause");
        bool muted = !App.Current.Settings.PlaySound;
        MuteBtn.Content = Labeled(muted ? "" : "", muted ? "Muted" : "Sound");
    }

    internal static StackPanel Labeled(string glyph, string text) => new()
    {
        Orientation = Orientation.Horizontal,
        Children =
        {
            new TextBlock { Text = glyph, Style = (Style)Application.Current.Resources["Icon"], Margin = new Thickness(0, 0, 8, 0) },
            new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center },
        },
    };

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        var p = App.Current.Pauser;
        p.ManualPause = !WallpaperEngine.IsPaused;
        WallpaperEngine.SetPaused(p.ManualPause);
        Refresh();
    }

    private void Mute_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Current.Settings;
        s.PlaySound = !s.PlaySound;
        s.Save();
        WallpaperEngine.SetMuted(!s.PlaySound);
        Refresh();
    }

    private void Stop_Click(object sender, RoutedEventArgs e) { App.Current.StopLive(); Refresh(); }
    private void Open_Click(object sender, RoutedEventArgs e) => App.Current.ShowMainWindow();
    private void Exit_Click(object sender, RoutedEventArgs e) => App.Current.ExitApp();
    private void Window_Deactivated(object? sender, EventArgs e) => Hide();
}
