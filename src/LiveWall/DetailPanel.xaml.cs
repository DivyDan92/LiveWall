using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WpfAnimatedGif;

namespace LiveWall;

/// <summary>Slide-out panel with a big preview of a library file or a search result.</summary>
public partial class DetailPanel : UserControl
{
    private string? _path;
    private GalleryItem? _item;
    private bool _loading;
    private List<DisplayInfo> _displays = new();
    private readonly HashSet<string> _selected = new();
    private bool _span;
    private ImageSource? _thumb;
    private string _actionWord = "Set";
    private readonly Dictionary<string, ImageSource?> _currentThumbs = new();

    private MainWindow Main => (MainWindow)Window.GetWindow(this);

    public DetailPanel() => InitializeComponent();

    public void ShowLibrary(string path)
    {
        Clear();
        _path = path;
        var info = Library.Info(path);
        var kind = MediaTypes.Of(path);
        TitleText.Text = Library.DisplayName(path);
        var fit = info.Fit ?? App.Current.Settings.DefaultFit;
        Preview(path, kind, fit);

        AddMeta(MediaTypes.Word(kind));
        try { AddMeta($"{new FileInfo(path).Length / 1048576.0:0.0} MB"); } catch { }
        AddMeta(info.Added.Date == DateTime.Today ? "Added today" : $"Added {info.Added:d MMM yyyy}");
        if (info.Source != null) AddMeta("From " + info.Source);
        SetCredit(info.Credit, info.PageUrl);

        LibraryOptions.Visibility = Visibility.Visible;
        _loading = true;
        FitFill.IsChecked = fit == FitMode.Fill;
        FitFit.IsChecked = fit == FitMode.Fit;
        FitStretch.IsChecked = fit == FitMode.Stretch;
        FitCenter.IsChecked = fit == FitMode.Center;
        SoundSwitch.IsChecked = App.Current.Settings.PlaySound;
        _loading = false;
        SoundRow.Visibility = kind == MediaKind.Video ? Visibility.Visible : Visibility.Collapsed;

        bool isCurrent = string.Equals(App.Current.Settings.CurrentWallpaper, path, StringComparison.OrdinalIgnoreCase);
        PrimaryText.Text = isCurrent ? "Apply again" : "Set as wallpaper";
        PrimaryIcon.Text = "";
        SecondaryBtn.Content = TrayFlyout.Labeled("", "Show in Explorer");
        TertiaryBtn.Content = TrayFlyout.Labeled("", "Remove");
        PrimaryBtn.IsEnabled = SecondaryBtn.IsEnabled = TertiaryBtn.IsEnabled = true;
        _actionWord = "Set";
        InitDisplays(() => kind == MediaKind.Video ? Thumbnails.ForFile(path, 480) : Thumbnails.LoadBitmap(path, 480));
    }

    public void ShowOnline(GalleryItem item)
    {
        Clear();
        _item = item;
        TitleText.Text = string.IsNullOrWhiteSpace(item.Title) ? item.Source : item.Title;
        Preview(item.PreviewUrl, item.IsVideo ? MediaKind.Video : MediaKind.Image, FitMode.Fill);
        AddMeta(item.IsVideo ? "Video" : "Image");
        if (item.Width > 0) AddMeta($"{item.Width}×{item.Height}");
        if (item.Duration.Length > 0) AddMeta(item.Duration + " loop");
        AddMeta(item.Source);
        SetCredit(item.Credit, item.PageUrl);
        LibraryOptions.Visibility = Visibility.Collapsed;

        bool inLib = Library.FindByOrigin(item.OriginId) != null;
        PrimaryText.Text = inLib ? "Set as wallpaper" : "Add & set as wallpaper";
        PrimaryIcon.Text = "";
        SecondaryBtn.Content = TrayFlyout.Labeled(inLib ? "" : "", inLib ? "In library" : "Add to library");
        SecondaryBtn.IsEnabled = !inLib;
        TertiaryBtn.Content = TrayFlyout.Labeled("", "Open web page");
        PrimaryBtn.IsEnabled = TertiaryBtn.IsEnabled = true;
        _actionWord = inLib ? "Set" : "Add & set";
        InitDisplays(() => Thumbnails.LoadBitmap(item.ThumbUrl));
    }

    // ------------------------------------------------------------------ display picker

    private bool MultiDisplay => _displays.Count > 1;

    private void InitDisplays(Func<ImageSource?> thumb)
    {
        _displays = Displays.Get();
        _currentThumbs.Clear();
        bool multi = MultiDisplay;
        DisplayOptions.Visibility = multi ? Visibility.Visible : Visibility.Collapsed;
        Screen.Height = multi ? 190 : 232;
        SoundNote.Text = multi ? "Plays from one display only" : "Applies to all video wallpapers";
        if (!multi) return;

        try { _thumb = thumb(); } catch { _thumb = null; }
        var last = App.Current.Settings.LastTarget;
        _selected.Clear();
        if (last != null) foreach (var id in last.Ids) if (_displays.Any(x => x.Id == id)) _selected.Add(id);
        if (_selected.Count == 0) foreach (var x in _displays) _selected.Add(x.Id);
        _span = last?.Span == true;
        _loading = true;
        EachRadio.IsChecked = !_span;
        SpanRadio.IsChecked = _span;
        _loading = false;
        RefreshDisplays();
    }

    /// <summary>Where the wallpaper should go, or null with a single display.</summary>
    private DisplayTarget? Target() => MultiDisplay
        ? new DisplayTarget { Ids = _displays.Where(x => _selected.Contains(x.Id)).Select(x => x.Id).ToList(), Span = _span && _selected.Count > 1 }
        : null;

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _span = SpanRadio.IsChecked == true;
        RefreshDisplays();
    }

    private void DisplayCanvas_SizeChanged(object sender, SizeChangedEventArgs e) => DrawDisplays();

    private void Toggle(string id)
    {
        if (!_selected.Remove(id)) _selected.Add(id);
        RefreshDisplays();
    }

    private void RefreshDisplays()
    {
        if (!MultiDisplay) return;
        DrawDisplays();
        BuildDisplayList();

        int n = _selected.Count;
        bool span = _span && n > 1;
        DisplayNote.Text = _span && n < 2
            ? "Tick two or more displays to span one wallpaper across them."
            : span
                ? "One wallpaper stretched across the ticked displays as if they were one big screen, lined up using your Windows display layout. Works best with ultra-wide wallpapers."
                : "Each ticked display gets its own copy. Unticked displays keep whatever they have now, so you can put a different wallpaper on each one.";
        FitNote.Text = span ? "How it fills the combined area" : "How it fills each screen";

        var first = _displays.FirstOrDefault(x => _selected.Contains(x.Id));
        PrimaryText.Text = n == 0 ? "Tick a display first"
            : n == 1 ? $"{_actionWord} on display {first!.Number}"
            : n == _displays.Count ? $"{_actionWord} on all {n} displays"
            : $"{_actionWord} on {n} displays";
        PrimaryBtn.IsEnabled = n > 0;
    }

    private Brush Res(string key) => (Brush)FindResource(key);

    private ImageSource? CurrentThumb(string id)
    {
        if (_currentThumbs.TryGetValue(id, out var t)) return t;
        try { t = Displays.CurrentWallpaper(id) is { } p && File.Exists(p) ? Thumbnails.LoadBitmap(p, 320) : null; } catch { t = null; }
        return _currentThumbs[id] = t;
    }

    private void DrawDisplays()
    {
        DisplayCanvas.Children.Clear();
        double W = DisplayCanvas.ActualWidth, H = DisplayCanvas.ActualHeight;
        if (!MultiDisplay || W < 10 || H < 10) return;
        var box = Displays.Union(_displays);
        const double pad = 14, gap = 3;
        double scale = Math.Min((W - 2 * pad) / box.Width, (H - 2 * pad) / box.Height);
        double ox = (W - box.Width * scale) / 2, oy = (H - box.Height * scale) / 2;
        Rect R(DisplayInfo x) => new(ox + (x.Bounds.X - box.X) * scale + gap, oy + (x.Bounds.Y - box.Y) * scale + gap,
            Math.Max(8, x.Bounds.Width * scale - 2 * gap), Math.Max(8, x.Bounds.Height * scale - 2 * gap));
        bool span = _span && _selected.Count > 1;

        // Frames and their contents
        foreach (var x in _displays)
        {
            var r = R(x);
            bool sel = _selected.Contains(x.Id);
            var inner = new Grid { ClipToBounds = true };
            if (sel && !span && _thumb != null) inner.Children.Add(new Image { Source = _thumb, Stretch = Stretch.UniformToFill });
            if (!sel)
            {
                if (CurrentThumb(x.Id) is { } cur) inner.Children.Add(new Image { Source = cur, Stretch = Stretch.UniformToFill, Opacity = 0.35 });
                if (r.Width > 70 && r.Height > 40)
                    inner.Children.Add(new TextBlock
                    {
                        Text = "Keeps current", FontSize = 10.5, Foreground = Res("SubText"), TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    });
            }
            var frame = new Border
            {
                Width = r.Width, Height = r.Height, CornerRadius = new CornerRadius(6), Padding = new Thickness(3),
                Background = new SolidColorBrush(Color.FromRgb(0x0D, 0x0D, 0x10)), BorderThickness = new Thickness(2),
                BorderBrush = sel ? Res("Accent") : new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
                Child = new Border { CornerRadius = new CornerRadius(3), Background = Brushes.Black, Child = inner, ClipToBounds = true },
            };
            Canvas.SetLeft(frame, r.X); Canvas.SetTop(frame, r.Y);
            DisplayCanvas.Children.Add(frame);
        }

        // Span: one picture across the ticked displays, clipped to their screens
        if (span && _thumb != null)
        {
            var chosen = _displays.Where(x => _selected.Contains(x.Id)).Select(R).ToList();
            double l = chosen.Min(c => c.Left) + 5, t = chosen.Min(c => c.Top) + 5;
            double rr = chosen.Max(c => c.Right) - 5, b = chosen.Max(c => c.Bottom) - 5;
            var clip = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var c in chosen) clip.Children.Add(new RectangleGeometry(new Rect(c.X + 5 - l, c.Y + 5 - t, c.Width - 10, c.Height - 10), 3, 3));
            var img = new Image { Source = _thumb, Stretch = Stretch.UniformToFill, Width = rr - l, Height = b - t, Clip = clip, IsHitTestVisible = false };
            Canvas.SetLeft(img, l); Canvas.SetTop(img, t);
            DisplayCanvas.Children.Add(img);
        }

        // Number badges, ticks and click targets on top
        foreach (var x in _displays)
        {
            var r = R(x);
            bool sel = _selected.Contains(x.Id);
            var overlay = new Grid { Width = r.Width, Height = r.Height, Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = $"Display {x.Number} · {x.Name}" };
            overlay.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0xB4, 0x0A, 0x0A, 0x0E)), CornerRadius = new CornerRadius(4),
                MinWidth = 18, Height = 18, Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(7),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                Child = new TextBlock { Text = x.Number.ToString(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center },
            });
            overlay.Children.Add(TickBox(sel, 7, HorizontalAlignment.Right, VerticalAlignment.Top));
            var id = x.Id;
            overlay.MouseLeftButtonUp += (_, _) => Toggle(id);
            Canvas.SetLeft(overlay, r.X); Canvas.SetTop(overlay, r.Y);
            DisplayCanvas.Children.Add(overlay);
        }
    }

    private Border TickBox(bool on, double margin, HorizontalAlignment h, VerticalAlignment v) => new()
    {
        Width = 18, Height = 18, CornerRadius = new CornerRadius(4), Margin = new Thickness(margin), HorizontalAlignment = h, VerticalAlignment = v,
        Background = on ? Res("Accent") : new SolidColorBrush(Color.FromArgb(0xCC, 0x14, 0x14, 0x1A)),
        BorderBrush = on ? Res("Accent") : new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xA3)), BorderThickness = new Thickness(on ? 0 : 1.5),
        Child = on ? new TextBlock { Text = "", Style = (Style)FindResource("Icon"), FontSize = 11, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null,
    };

    private void BuildDisplayList()
    {
        DisplayList.Children.Clear();
        foreach (var x in _displays)
        {
            bool sel = _selected.Contains(x.Id);
            var row = new DockPanel();
            var res = new TextBlock
            {
                Text = x.Resolution + (x.Primary ? "  ·  main" : ""), FontSize = 11.5, Foreground = Res("SubText"), VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(res, Dock.Right);
            row.Children.Add(res);
            var tick = TickBox(sel, 0, HorizontalAlignment.Left, VerticalAlignment.Center);
            tick.Margin = new Thickness(0, 0, 10, 0);
            row.Children.Add(tick);
            row.Children.Add(new TextBlock { Text = $"Display {x.Number}  ·  {x.Name}", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var item = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(0x0B, 0xFF, 0xFF, 0xFF)), CornerRadius = new CornerRadius(7),
                Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(0, 0, 0, 6), Cursor = Cursors.Hand, Child = row,
            };
            var id = x.Id;
            item.MouseLeftButtonUp += (_, _) => Toggle(id);
            DisplayList.Children.Add(item);
        }
    }

    public void Clear()
    {
        if (PreviewHost.Content is MediaElement m) { m.Stop(); m.Close(); }
        if (PreviewHost.Content is Image i) ImageBehavior.SetAnimatedSource(i, null);
        if (PreviewHost.Content is Microsoft.Web.WebView2.Wpf.WebView2 w) { PreviewHost.Content = null; w.Dispose(); }
        PreviewHost.Content = null;
        PreviewMsg.Visibility = Visibility.Collapsed;
        MetaPanel.Children.Clear();
        _path = null;
        _item = null;
    }

    private void Preview(string source, MediaKind kind, FitMode fit)
    {
        var stretch = MediaTypes.ToStretch(fit);
        try
        {
            switch (kind)
            {
                case MediaKind.Video when source.StartsWith("http", StringComparison.OrdinalIgnoreCase):
                    _ = WebPreviewAsync(source, fit);
                    break;
                case MediaKind.Video:
                    var v = new MediaElement
                    {
                        Source = new Uri(source), LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
                        Stretch = stretch, IsMuted = true,
                    };
                    v.MediaEnded += (_, _) => { v.Position = TimeSpan.FromMilliseconds(1); v.Play(); };
                    v.MediaFailed += (_, e) => ShowMsg("Can't preview this video: " + e.ErrorException.Message);
                    PreviewHost.Content = v;
                    v.Play();
                    break;
                case MediaKind.Gif:
                    var g = new Image { Stretch = stretch };
                    ImageBehavior.SetRepeatBehavior(g, RepeatBehavior.Forever);
                    ImageBehavior.SetAnimatedSource(g, Thumbnails.LoadBitmap(source));
                    PreviewHost.Content = g;
                    break;
                default:
                    PreviewHost.Content = new Image { Stretch = stretch, Source = Thumbnails.LoadBitmap(source, 900) };
                    break;
            }
        }
        catch (Exception ex) { ShowMsg("Can't preview this file: " + ex.Message); }
    }

    /// <summary>Online videos preview in the Edge engine, which streams web video reliably.</summary>
    private async System.Threading.Tasks.Task WebPreviewAsync(string url, FitMode fit)
    {
        var web = new Microsoft.Web.WebView2.Wpf.WebView2 { DefaultBackgroundColor = System.Drawing.Color.Black };
        PreviewHost.Content = web;
        try
        {
            var folder = System.IO.Path.Combine(AppSettings.WebViewDir, "Preview");
            Directory.CreateDirectory(folder);
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, folder,
                new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions("--autoplay-policy=no-user-gesture-required"));
            await web.EnsureCoreWebView2Async(env);
            if (PreviewHost.Content != web) { web.Dispose(); return; }
            web.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            var objectFit = fit switch { FitMode.Fit => "contain", FitMode.Stretch => "fill", FitMode.Center => "none", _ => "cover" };
            web.CoreWebView2.NavigateToString(
                "<!doctype html><html><body style='margin:0;background:#000;overflow:hidden'>" +
                $"<video src=\"{System.Net.WebUtility.HtmlEncode(url)}\" autoplay loop muted playsinline " +
                $"style='position:absolute;inset:0;width:100%;height:100%;object-fit:{objectFit}'></video></body></html>");
        }
        catch (Exception ex)
        {
            if (PreviewHost.Content == web) { PreviewHost.Content = null; web.Dispose(); }
            ShowMsg("Can't preview this video: " + ex.Message);
        }
    }

    private void ShowMsg(string text)
    {
        PreviewMsg.Text = text;
        PreviewMsg.Visibility = Visibility.Visible;
    }

    private void AddMeta(string text) => MetaPanel.Children.Add(new Border
    {
        Background = new SolidColorBrush(Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF)),
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(9, 4, 9, 4),
        Margin = new Thickness(0, 0, 6, 6),
        Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0xCF, 0xCF, 0xD6)) },
    });

    private void SetCredit(string? credit, string? url)
    {
        CreditText.Visibility = string.IsNullOrEmpty(credit) ? Visibility.Collapsed : Visibility.Visible;
        CreditRun.Text = credit ?? "";
        CreditLink.Tag = url;
    }

    private void CreditLink_Click(object sender, RoutedEventArgs e)
    {
        if (CreditLink.Tag is string url && url.Length > 0) MainWindow.OpenUrl(url);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Main.HideDetail();

    // ------------------------------------------------------------------ actions

    private async void Primary_Click(object sender, RoutedEventArgs e)
    {
        if (_path != null)
        {
            if (Main.SetWallpaper(_path, Target())) Main.HideDetail();
            return;
        }
        if (_item == null) return;
        var item = _item;
        PrimaryBtn.IsEnabled = false;
        PrimaryText.Text = "Downloading…";
        try
        {
            var path = await GallerySearch.DownloadAsync(item);
            Main.GalleryPage.MarkInLibrary(item);
            if (Main.SetWallpaper(path, Target())) Main.HideDetail();
        }
        catch (Exception ex)
        {
            Main.ShowToast("Download failed", ex.Message, error: true);
            if (_item == item) { PrimaryText.Text = "Add & set as wallpaper"; PrimaryBtn.IsEnabled = true; RefreshDisplays(); }
        }
    }

    private async void Secondary_Click(object sender, RoutedEventArgs e)
    {
        if (_path != null)
        {
            Process.Start("explorer.exe", $"/select,\"{_path}\"");
            return;
        }
        if (_item == null) return;
        var item = _item;
        SecondaryBtn.IsEnabled = false;
        SecondaryBtn.Content = TrayFlyout.Labeled("", "Downloading…");
        try
        {
            var path = await GallerySearch.DownloadAsync(item);
            Main.GalleryPage.MarkInLibrary(item);
            Main.ShowToast("Added to My Library", Library.DisplayName(path), path);
            if (_item == item) SecondaryBtn.Content = TrayFlyout.Labeled("", "In library");
        }
        catch (Exception ex)
        {
            Main.ShowToast("Download failed", ex.Message, error: true);
            if (_item == item) { SecondaryBtn.Content = TrayFlyout.Labeled("", "Add to library"); SecondaryBtn.IsEnabled = true; }
        }
    }

    private void Tertiary_Click(object sender, RoutedEventArgs e)
    {
        if (_item != null) { MainWindow.OpenUrl(_item.PageUrl); return; }
        if (_path == null) return;
        var path = _path;
        if (MessageBox.Show(Main, $"Remove \"{Library.DisplayName(path)}\" from your library? The file will be deleted.", "Remove wallpaper",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        Clear();
        if (string.Equals(App.Current.Settings.CurrentWallpaper, path, StringComparison.OrdinalIgnoreCase)) App.Current.StopLive();
        try { Library.Remove(path); } catch (Exception ex) { Main.ShowToast("Couldn't delete", ex.Message, error: true); }
        Main.HideDetail();
    }

    private void Fit_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || _path == null) return;
        var fit = FitFit.IsChecked == true ? FitMode.Fit : FitStretch.IsChecked == true ? FitMode.Stretch
            : FitCenter.IsChecked == true ? FitMode.Center : FitMode.Fill;
        Library.SetFit(_path, fit);
        if (PreviewHost.Content is MediaElement m) m.Stretch = MediaTypes.ToStretch(fit);
        else if (PreviewHost.Content is Image i) i.Stretch = MediaTypes.ToStretch(fit);
        // If this is showing right now, redraw it with the new fit.
        try { App.Current.RefreshFit(_path, fit); } catch (Exception ex) { Main.ShowToast("Couldn't update wallpaper", ex.Message, error: true); }
        RefreshDisplays();
    }

    private void Sound_Click(object sender, RoutedEventArgs e)
    {
        var s = App.Current.Settings;
        s.PlaySound = SoundSwitch.IsChecked == true;
        s.Save();
        WallpaperEngine.SetMuted(!s.PlaySound);
    }
}
