using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace LiveWall;

public partial class SettingsPage : UserControl
{
    private bool _loading;

    public SettingsPage() => InitializeComponent();

    private AppSettings S => App.Current.Settings;

    public void Load()
    {
        _loading = true;
        PauseBox.SelectedIndex = S.PauseMode switch { PauseMode.WhenAppFocused => 1, PauseMode.Never => 2, _ => 0 };
        BatteryBox.IsChecked = S.PauseOnBatterySaver;
        SoundBox.IsChecked = S.PlaySound;
        FitBox.SelectedIndex = (int)S.DefaultFit;
        StartupBox.IsChecked = S.StartWithWindows;
        PixabayBox.Text = S.PixabayKey;
        PixabayHint.Text = AppSettings.BuiltInPixabayKey.Length > 0
            ? "Optional. Videos already work with LiveWall's built-in key; add your own only if you hit limits."
            : "Optional. Adds free live video wallpapers to Gallery searches.";
        MethodBox.SelectedIndex = (int)S.AttachMethod;
        EngineBox.SelectedIndex = S.ClassicEngine ? 1 : 0;
        UpdateBox.IsChecked = S.AutoUpdateCheck;
        VersionText.Text = FooterVersion.Text = $"LiveWall {Updater.CurrentText}";
        _loading = false;
    }

    private void Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsLoaded) return;
        S.PauseMode = PauseBox.SelectedIndex switch { 1 => PauseMode.WhenAppFocused, 2 => PauseMode.Never, _ => PauseMode.WhenCovered };
        S.PauseOnBatterySaver = BatteryBox.IsChecked == true;
        S.PlaySound = SoundBox.IsChecked == true;
        S.DefaultFit = (FitMode)Math.Max(0, FitBox.SelectedIndex);
        S.StartWithWindows = StartupBox.IsChecked == true;
        S.PixabayKey = PixabayBox.Text.Trim();
        var method = (AttachMethod)Math.Max(0, MethodBox.SelectedIndex);
        bool classic = EngineBox.SelectedIndex == 1;
        bool methodChanged = method != S.AttachMethod || classic != S.ClassicEngine;
        S.AttachMethod = method;
        S.ClassicEngine = classic;
        S.AutoUpdateCheck = UpdateBox.IsChecked == true;
        S.Save();

        WallpaperEngine.SetMuted(!S.PlaySound);
        if (methodChanged)
        {
            WallpaperEngine.Method = method;
            WallpaperEngine.UseWebEngine = !classic;
            WallpaperEngine.Rebuild();
        }
        App.Current.Pauser.Check();
    }

    private async void CheckNow_Click(object sender, RoutedEventArgs e)
    {
        CheckBtn.IsEnabled = false;
        UpdateStatus.Text = "Checking…";
        UpdateStatus.Text = await Updater.CheckNowAsync();
        CheckBtn.IsEnabled = true;
    }

    private void PixabayLink_Click(object sender, RoutedEventArgs e) => MainWindow.OpenUrl("https://pixabay.com/api/docs/");

    private void OpenLog_Click(object sender, RoutedEventArgs e)
    {
        if (!File.Exists(WallpaperEngine.LogPath)) File.WriteAllText(WallpaperEngine.LogPath, "No live wallpaper has been set yet.\n");
        MainWindow.OpenUrl(WallpaperEngine.LogPath);
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e) => MainWindow.OpenUrl(AppSettings.LibraryDir);
}
