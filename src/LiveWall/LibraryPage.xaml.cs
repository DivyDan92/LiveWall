using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace LiveWall;

public sealed class LibraryTile
{
    public required string Path { get; init; }
    public string Name { get; init; } = "";
    public string Badge { get; init; } = "";
    public ImageSource? Thumb { get; init; }
    public bool IsCurrent { get; init; }
    public Visibility CurrentVisibility => IsCurrent ? Visibility.Visible : Visibility.Collapsed;
}

public sealed class DropTile { }

public partial class LibraryPage : UserControl, INotifyPropertyChanged
{
    private readonly ObservableCollection<object> _tiles = new();
    private double _tileWidth = 240;

    public double TileWidth { get => _tileWidth; private set { _tileWidth = value; OnChanged(); OnChanged(nameof(TileHeight)); } }
    public double TileHeight => Math.Round(TileWidth * 10 / 16);

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    private MainWindow Main => (MainWindow)Window.GetWindow(this);

    public LibraryPage()
    {
        InitializeComponent();
        TileGrid.ItemsSource = _tiles;
        Loaded += (_, _) => { Refresh(); RefreshHero(); };
    }

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // 4 columns on a normal window, 3 when narrow, 5 when very wide.
        double avail = Math.Max(300, Scroller.ActualWidth - 30 - 14 - 16 - 2);
        int cols = avail > 1500 ? 5 : avail > 820 ? 4 : 3;
        TileWidth = Math.Floor((avail - 16 * (cols - 1)) / cols) - 0.5;
    }

    public void Refresh()
    {
        if (!IsLoaded) return;
        var current = App.Current.Settings.CurrentWallpaper;
        var files = Library.Files().ToList();
        string q = SearchBox.Text.Trim();

        var shown = files.Where(f =>
        {
            var k = MediaTypes.Of(f);
            if (FilterImages.IsChecked == true && k != MediaKind.Image) return false;
            if (FilterGifs.IsChecked == true && k != MediaKind.Gif) return false;
            if (FilterVideos.IsChecked == true && k != MediaKind.Video) return false;
            return q.Length == 0 || Library.DisplayName(f).Contains(q, StringComparison.OrdinalIgnoreCase);
        });
        if (SortBox.SelectedIndex == 1) shown = shown.OrderBy(Library.DisplayName, StringComparer.CurrentCultureIgnoreCase);

        _tiles.Clear();
        foreach (var f in shown)
        {
            bool isCurrent = string.Equals(f, current, StringComparison.OrdinalIgnoreCase);
            _tiles.Add(new LibraryTile
            {
                Path = f,
                Name = Library.DisplayName(f),
                Badge = isCurrent ? "ON DESKTOP" : MediaTypes.Label(MediaTypes.Of(f)),
                Thumb = Thumbnails.ForFile(f, 400),
                IsCurrent = isCurrent,
            });
        }
        _tiles.Add(new DropTile());
        FilterAll.Content = $"All · {files.Count}";
    }

    public void RefreshHero()
    {
        if (!IsLoaded) return;
        var s = App.Current.Settings;
        var path = WallpaperEngine.LivePath ?? s.CurrentWallpaper;
        if (path == null || !File.Exists(path)) { Hero.Visibility = Visibility.Collapsed; return; }

        bool live = WallpaperEngine.LivePath != null;
        bool paused = WallpaperEngine.IsPaused;
        var kind = MediaTypes.Of(path);
        Hero.Visibility = Visibility.Visible;
        HeroThumb.Source = Thumbnails.ForFile(path, 600);
        HeroTitle.Text = Library.DisplayName(path);
        var fit = Library.Info(path).Fit ?? s.DefaultFit;
        HeroMeta.Text = $"{MediaTypes.Word(kind)}  ·  {fit}" + (Library.Info(path).Source is { } src ? $"  ·  from {src}" : "");
        HeroBadge.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        HeroBadgeText.Text = paused ? "PAUSED" : "LIVE";
        HeroDot.Fill = paused ? Brushes.Orange : (Brush)FindResource("Live");
        HeroControls.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        HeroNote.Visibility = live ? Visibility.Visible : Visibility.Collapsed;
        HeroPause.Content = TrayFlyout.Labeled(paused ? "" : "", paused ? "Play" : "Pause");
        HeroMute.Content = TrayFlyout.Labeled(s.PlaySound ? "" : "", s.PlaySound ? "Sound on" : "Muted");
        HeroMute.Visibility = kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;
        HeroNoteText.Text = s.PauseMode switch
        {
            PauseMode.WhenCovered => "Pauses automatically when a maximized or fullscreen app covers the desktop",
            PauseMode.WhenAppFocused => "Pauses automatically whenever an app window is in focus",
            _ => "Keeps playing all the time (change this in Settings)",
        };
    }

    // ------------------------------------------------------------------ tiles

    private void Tile_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null) return;
        if ((sender as FrameworkElement)?.DataContext is LibraryTile t) Main.ShowDetail(t.Path);
    }

    private void TileSet_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LibraryTile t) Main.SetWallpaper(t.Path);
    }

    private void TileMore_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LibraryTile t) Main.ShowDetail(t.Path);
    }

    private static T? FindParent<T>(DependencyObject d) where T : DependencyObject
    {
        while (d != null && d is not T) d = VisualTreeHelper.GetParent(d);
        return d as T;
    }

    // ------------------------------------------------------------------ hero

    private void HeroPause_Click(object sender, RoutedEventArgs e) => Main.TogglePause();

    private void HeroMute_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Current.Settings;
        s.PlaySound = !s.PlaySound;
        s.Save();
        WallpaperEngine.SetMuted(!s.PlaySound);
    }

    private void HeroStop_Click(object sender, RoutedEventArgs e)
    {
        App.Current.StopLive();
        Refresh();
        RefreshHero();
    }

    // ------------------------------------------------------------------ adding files

    private void Add_Click(object sender, RoutedEventArgs e) => PickFiles();
    private void DropTile_Click(object sender, System.Windows.Input.MouseButtonEventArgs e) => PickFiles();

    private void PickFiles()
    {
        var dlg = new OpenFileDialog { Filter = MediaTypes.OpenFileFilter, Multiselect = true, Title = "Add wallpapers" };
        if (dlg.ShowDialog(Main) == true) Import(dlg.FileNames);
    }

    private void Page_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Page_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) Import(files);
    }

    private void Import(string[] files)
    {
        string? last = null;
        int skipped = 0;
        foreach (var f in files)
        {
            try
            {
                var added = Library.Import(f);
                if (added == null) skipped++; else last = added;
            }
            catch { skipped++; }
        }
        Refresh();
        if (last != null)
            Main.ShowToast("Added to My Library", Library.DisplayName(last) + (skipped > 0 ? $" ({skipped} file(s) skipped)" : ""), last);
        else if (skipped > 0)
            Main.ShowToast("Nothing added", "Those files aren't images, GIFs, videos or zips containing one.", error: true);
    }

    private void Filter_Changed(object sender, RoutedEventArgs e) => Refresh();
    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => Refresh();
}
