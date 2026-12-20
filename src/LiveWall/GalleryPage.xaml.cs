using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LiveWall;

public sealed class GalleryTile : INotifyPropertyChanged
{
    private bool _inLibrary, _busy;
    public required GalleryItem Item { get; init; }
    public ImageSource? Thumb { get; init; }
    public string Badge => Item.IsVideo ? (Item.Duration.Length > 0 ? $"VIDEO · {Item.Duration}" : "VIDEO") : "IMAGE";
    public string Res => Item.Width > 0 ? $"{Item.Width}×{Item.Height}" : "";
    public Visibility ResVisibility => Item.Width > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Brush SourceBrush => GalleryPage.SourceBrush(Item.Source);
    public bool InLibrary { get => _inLibrary; set { _inLibrary = value; OnChanged(); } }
    public bool Busy { get => _busy; set { _busy = value; OnChanged(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
}

public partial class GalleryPage : UserControl, INotifyPropertyChanged
{
    private static readonly string[] Suggestions = { "aurora", "neon city", "ocean waves", "minimal dark", "forest fog", "space" };

    private readonly ObservableCollection<GalleryTile> _results = new();
    private readonly List<GalleryTile> _all = new();
    private readonly HashSet<string> _hiddenSources = new();
    private GallerySearch? _search;
    private bool _loading;
    private BrowserSite? _site;          // null = the free API sites
    private WebView2? _web;
    private string? _lastDownload;
    private double _tileWidth = 240;

    public double TileWidth { get => _tileWidth; private set { _tileWidth = value; OnChanged(); OnChanged(nameof(TileHeight)); } }
    public double TileHeight => Math.Round(TileWidth * 10 / 16);
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

    private MainWindow Main => (MainWindow)Window.GetWindow(this);
    private AppSettings Settings => App.Current.Settings;

    public static Brush SourceBrush(string source) => source switch
    {
        "Wallhaven" => new SolidColorBrush(Color.FromRgb(0x3B, 0x82, 0xF6)),
        "Pixabay" => new SolidColorBrush(Color.FromRgb(0x22, 0xC5, 0x5E)),
        "Openverse" => new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)),
        _ => Brushes.Gray,
    };

    public GalleryPage()
    {
        InitializeComponent();
        ResultsGrid.ItemsSource = _results;
        foreach (var s in Suggestions) TryPanel.Children.Add(MakeChip(s, () => RunSearch(s)));
        Loaded += (_, _) => { BuildSiteChips(); BuildRecent(); };
    }

    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double avail = Math.Max(300, ActualWidth - 48 - 10);
        int cols = avail > 1500 ? 5 : avail > 820 ? 4 : 3;
        TileWidth = Math.Floor((avail - 16 * (cols - 1)) / cols) - 0.5;
    }

    // ------------------------------------------------------------------ chips

    private ToggleButton MakeChip(string text, Action onClick, bool checkable = false, bool isChecked = false)
    {
        var chip = new ToggleButton { Content = text, Style = (Style)FindResource("Chip"), IsChecked = isChecked, Margin = new Thickness(0, 0, 8, 8) };
        chip.Click += (_, _) => { if (!checkable) chip.IsChecked = false; onClick(); };
        return chip;
    }

    private void BuildRecent()
    {
        RecentPanel.Children.Clear();
        if (Settings.RecentSearches.Count == 0) return;
        RecentPanel.Children.Add(new TextBlock { Text = "Recent", Foreground = (Brush)FindResource("SubText"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 8) });
        foreach (var r in Settings.RecentSearches) RecentPanel.Children.Add(MakeChip(r, () => RunSearch(r)));
    }

    private void BuildSiteChips()
    {
        foreach (var panel in new[] { HomeSitesPanel, SitesPanel })
        {
            while (panel.Children.Count > 1) panel.Children.RemoveAt(1);
            panel.Children.Add(MakeChip("Free sites · Wallhaven, Pixabay, Openverse", () => SelectSite(null), true, _site == null));
            foreach (var site in Settings.Sites)
            {
                var s = site;
                var chip = MakeChip(s.Name, () => SelectSite(s), true, _site == s);
                var menu = new ContextMenu();
                var remove = new MenuItem { Header = $"Remove {s.Name}" };
                remove.Click += (_, _) => { Settings.Sites.Remove(s); Settings.Save(); if (_site == s) SelectSite(null); else BuildSiteChips(); };
                menu.Items.Add(remove);
                chip.ContextMenu = menu;
                chip.ToolTip = "Opens the site in the built-in browser. Right-click to remove.";
                panel.Children.Add(chip);
            }
            var add = MakeChip("+ Add a site", () => { });
            add.Click += (_, _) => { AddSitePopup.PlacementTarget = add; AddSitePopup.IsOpen = true; SiteName.Focus(); };
            panel.Children.Add(add);
        }
        HomeHint.Text = _site == null
            ? (string.IsNullOrWhiteSpace(Settings.EffectivePixabayKey) ? "Tip: add a free Pixabay key in Settings to include live video wallpapers." : "")
            : $"Opens {_site.Name} in the built-in browser. Anything you download there goes straight to My Library.";
    }

    private void SelectSite(BrowserSite? site)
    {
        _site = site;
        BuildSiteChips();
        if (ResultsView.Visibility == Visibility.Visible && TopSearch.Text.Trim().Length > 0) RunSearch(TopSearch.Text);
    }

    private void AddSiteConfirm_Click(object sender, RoutedEventArgs e)
    {
        var name = SiteName.Text.Trim();
        var url = SiteUrl.Text.Trim();
        if (url.Length == 0) return;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) url = "https://" + url;
        if (!Uri.TryCreate(url.Replace("{q}", "x"), UriKind.Absolute, out var uri)) { SiteUrl.Focus(); return; }
        if (name.Length == 0) name = uri.Host.Replace("www.", "");
        var site = new BrowserSite { Name = name, Url = url };
        Settings.Sites.Add(site);
        Settings.Save();
        SiteName.Text = SiteUrl.Text = "";
        AddSitePopup.IsOpen = false;
        SelectSite(site);
    }

    // ------------------------------------------------------------------ searching

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) RunSearch(((TextBox)sender).Text);
    }

    private void HomeSearch_Click(object sender, RoutedEventArgs e) => RunSearch(HomeSearch.Text);
    private void TopSearch_Click(object sender, RoutedEventArgs e) => RunSearch(TopSearch.Text);

    private void Home_Click(object sender, RoutedEventArgs e)
    {
        CloseBrowser();
        ResultsView.Visibility = Visibility.Collapsed;
        HomeView.Visibility = Visibility.Visible;
        BuildRecent();
        BuildSiteChips();
        HomeSearch.Text = TopSearch.Text;
        HomeSearch.Focus();
    }

    private void RunSearch(string text)
    {
        text = text.Trim();
        if (text.Length == 0 && _site == null) return;
        if (HomeView.Visibility == Visibility.Visible)
        {
            TypeAll.IsChecked = HomeTypeAll.IsChecked;
            TypeImages.IsChecked = HomeTypeImages.IsChecked;
            TypeVideos.IsChecked = HomeTypeVideos.IsChecked;
        }
        HomeView.Visibility = Visibility.Collapsed;
        ResultsView.Visibility = Visibility.Visible;
        TopSearch.Text = text;
        HomeSearch.Text = text;
        if (text.Length > 0) Settings.AddRecent(text);
        BuildSiteChips();

        if (_site != null) { _ = OpenBrowserAsync(_site, text); return; }
        CloseBrowser();
        ApiView.Visibility = Visibility.Visible;
        BrowserView.Visibility = Visibility.Collapsed;
        _ = StartApiSearchAsync(text);
    }

    private MediaFilter CurrentFilter => TypeImages.IsChecked == true ? MediaFilter.Images : TypeVideos.IsChecked == true ? MediaFilter.Videos : MediaFilter.All;
    private int SelectedMinWidth => int.TryParse((ResBox.SelectedItem as ComboBoxItem)?.Tag as string, out var w) ? w : 0;

    private async Task StartApiSearchAsync(string text)
    {
        _search = new GallerySearch(text, CurrentFilter, SelectedMinWidth, Settings.EffectivePixabayKey);
        _all.Clear();
        _results.Clear();
        _hiddenSources.Clear();
        SourceChips.Children.Clear();
        CountText.Text = $"Searching for \"{text}\"…";
        ResultsScroller.ScrollToTop();
        await LoadMoreAsync();
    }

    private async Task LoadMoreAsync()
    {
        if (_loading || _search == null || !_search.HasMore) return;
        var search = _search;
        _loading = true;
        LoadingText.Text = "Loading…";
        try
        {
            var items = await search.NextPageAsync();
            if (search != _search) return; // a newer search started
            foreach (var item in items)
            {
                var tile = new GalleryTile
                {
                    Item = item,
                    Thumb = string.IsNullOrEmpty(item.ThumbUrl) ? null : Thumbnails.LoadBitmap(item.ThumbUrl, 480),
                    InLibrary = Library.FindByOrigin(item.OriginId) != null,
                };
                _all.Add(tile);
                if (!_hiddenSources.Contains(item.Source)) _results.Add(tile);
            }
            UpdateCounts();
        }
        catch (Exception ex)
        {
            LoadingText.Text = "Search failed: " + ex.Message;
        }
        finally { _loading = false; }

        if (search == _search)
        {
            LoadingText.Text = search.HasMore ? "Loading more as you scroll…" : _all.Count > 0 ? "That's everything." : "";
            // Fill the screen if the first page didn't.
            if (search.HasMore && ResultsScroller.ExtentHeight <= ResultsScroller.ViewportHeight + 50)
                await Dispatcher.InvokeAsync(async () => await LoadMoreAsync(), System.Windows.Threading.DispatcherPriority.Background).Task.Unwrap();
        }
    }

    private void UpdateCounts()
    {
        if (_search == null) return;
        SourceChips.Children.Clear();
        foreach (var (name, total) in _search.Totals)
        {
            var src = name;
            var chip = new ToggleButton
            {
                Style = (Style)FindResource("Chip"),
                IsChecked = !_hiddenSources.Contains(src),
                ToolTip = "Show or hide results from " + src,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Children =
                    {
                        new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = SourceBrush(src), Margin = new Thickness(0, 0, 6, 0) },
                        new TextBlock { Text = $"{src} {total:N0}" },
                    },
                },
            };
            chip.Click += (_, _) =>
            {
                if (chip.IsChecked == true) _hiddenSources.Remove(src); else _hiddenSources.Add(src);
                _results.Clear();
                foreach (var t in _all.Where(t => !_hiddenSources.Contains(t.Item.Source))) _results.Add(t);
            };
            SourceChips.Children.Add(chip);
        }

        int sum = _search.Totals.Values.Sum();
        var notes = new List<string>();
        if (_search.PixabaySkipped(CurrentFilter, Settings.EffectivePixabayKey)) notes.Add("Add a free Pixabay key in Settings to include videos");
        notes.AddRange(_search.Errors.Select(e => e + " (skipped)"));
        CountText.Text = $"{sum:N0} results for \"{_search.Query}\"" + (notes.Count > 0 ? "   ·   " + string.Join("   ·   ", notes) : "");
    }

    private void Results_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (ResultsScroller.VerticalOffset + ResultsScroller.ViewportHeight > ResultsScroller.ExtentHeight - 500)
            _ = LoadMoreAsync();
    }

    private void Type_Checked(object sender, RoutedEventArgs e)
    {
        if (IsLoaded && _search != null && _site == null) _ = StartApiSearchAsync(_search.Query);
    }

    private void ResBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && _search != null && _site == null) _ = StartApiSearchAsync(_search.Query);
    }

    // ------------------------------------------------------------------ tiles

    private void Tile_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && FindParent<Button>(d) != null) return;
        if ((sender as FrameworkElement)?.DataContext is GalleryTile t) Main.ShowDetail(t.Item);
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T) d = VisualTreeHelper.GetParent(d);
        return d as T;
    }

    private async void TileAdd_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is GalleryTile t) await DownloadTileAsync(t, setNow: false);
    }

    private async void TileSet_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is GalleryTile t) await DownloadTileAsync(t, setNow: true);
    }

    private async Task DownloadTileAsync(GalleryTile t, bool setNow)
    {
        if (t.Busy) return;
        t.Busy = true;
        try
        {
            var path = await GallerySearch.DownloadAsync(t.Item);
            t.InLibrary = true;
            if (setNow) Main.SetWallpaper(path);
            else Main.ShowToast("Added to My Library", Library.DisplayName(path), path);
        }
        catch (Exception ex)
        {
            Main.ShowToast("Download failed", ex.Message, error: true);
        }
        finally { t.Busy = false; }
    }

    public void MarkInLibrary(GalleryItem item)
    {
        foreach (var t in _all.Where(t => t.Item.OriginId == item.OriginId)) t.InLibrary = true;
    }

    // ------------------------------------------------------------------ in-app browser

    private async Task OpenBrowserAsync(BrowserSite site, string query)
    {
        ApiView.Visibility = Visibility.Collapsed;
        BrowserView.Visibility = Visibility.Visible;
        _search = null;
        var url = site.Url.Contains("{q}")
            ? (query.Length > 0 ? site.Url.Replace("{q}", Uri.EscapeDataString(query)) : new Uri(site.Url.Replace("{q}", "")).GetLeftPart(UriPartial.Authority))
            : site.Url;

        try
        {
            if (_web == null)
            {
                WebMsg.Text = "Opening the browser…";
                var web = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 24, 24, 29) };
                WebHost.Children.Add(web);
                Directory.CreateDirectory(AppSettings.WebViewDir);
                var env = await CoreWebView2Environment.CreateAsync(null, AppSettings.WebViewDir);
                await web.EnsureCoreWebView2Async(env);
                var core = web.CoreWebView2;
                core.Settings.IsStatusBarEnabled = false;
                core.DownloadStarting += Core_DownloadStarting;
                core.NewWindowRequested += (_, e) =>
                {
                    // Keep links that open a new tab inside this view; ignore pop-ups the page opens by itself.
                    e.Handled = true;
                    if (e.IsUserInitiated) core.Navigate(e.Uri);
                };
                core.SourceChanged += (_, _) => UpdateNav();
                core.HistoryChanged += (_, _) => UpdateNav();
                _web = web;
                WebMsg.Text = "";
            }
            _web.CoreWebView2.Navigate(url);
            UpdateNav();
        }
        catch (Exception ex)
        {
            WebMsg.Text = "The built-in browser couldn't start. It needs the Microsoft Edge WebView2 Runtime, which comes with Windows 11.\n\n" + ex.Message;
            if (_web != null) { WebHost.Children.Remove(_web); _web.Dispose(); _web = null; }
        }
    }

    private void UpdateNav()
    {
        if (_web?.CoreWebView2 == null) return;
        AddressText.Text = _web.CoreWebView2.Source;
        BackBtn.IsEnabled = _web.CoreWebView2.CanGoBack;
        ForwardBtn.IsEnabled = _web.CoreWebView2.CanGoForward;
    }

    /// <summary>Closes the browser to give back its memory (about 150 MB while open).</summary>
    public void CloseBrowser()
    {
        if (_web == null) return;
        WebHost.Children.Remove(_web);
        _web.Dispose();
        _web = null;
    }

    public void Shutdown() => CloseBrowser();

    private void Back_Click(object sender, RoutedEventArgs e) { if (_web?.CoreWebView2?.CanGoBack == true) _web.CoreWebView2.GoBack(); }
    private void Forward_Click(object sender, RoutedEventArgs e) { if (_web?.CoreWebView2?.CanGoForward == true) _web.CoreWebView2.GoForward(); }
    private void Reload_Click(object sender, RoutedEventArgs e) => _web?.CoreWebView2?.Reload();
    private void External_Click(object sender, RoutedEventArgs e) { if (_web?.CoreWebView2 != null) MainWindow.OpenUrl(_web.CoreWebView2.Source); }

    private void Core_DownloadStarting(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        var name = Path.GetFileName(e.ResultFilePath);
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (ext != ".zip" && MediaTypes.Of(name) == MediaKind.Unsupported)
        {
            // Not a wallpaper (e.g. an installer): let the normal download UI handle it.
            return;
        }

        // Each download gets its own temp folder so the file keeps its real name.
        var tempDir = Path.Combine(AppSettings.DownloadTempDir, Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        e.ResultFilePath = Path.Combine(tempDir, name);
        e.Handled = true; // hide the browser's own download pop-up
        var op = e.DownloadOperation;
        var siteName = _site?.Name ?? "Web";
        var pageUrl = _web?.CoreWebView2?.Source;

        ShowDownload(name, "Starting download…", 0, null);
        op.BytesReceivedChanged += (_, _) =>
        {
            ulong? total = op.TotalBytesToReceive;
            double p = total is > 0 ? (double)op.BytesReceived / total.Value : 0;
            var text = total is > 0 ? $"{op.BytesReceived / 1048576.0:0.0} MB of {total.Value / 1048576.0:0.0} MB" : $"{op.BytesReceived / 1048576.0:0.0} MB";
            Dispatcher.BeginInvoke(() => ShowDownload(name, text, p, null));
        };
        op.StateChanged += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (op.State == CoreWebView2DownloadState.Interrupted)
            {
                ShowDownload(name, "Download failed: " + op.InterruptReason, 0, null, error: true);
                return;
            }
            if (op.State != CoreWebView2DownloadState.Completed) return;
            try
            {
                var title = Path.GetFileNameWithoutExtension(name);
                var path = Library.Import(op.ResultFilePath, new LibraryInfo { Title = title, Source = siteName, PageUrl = pageUrl }, move: true);
                try { Directory.Delete(Path.GetDirectoryName(op.ResultFilePath)!, true); } catch { }
                if (path == null) ShowDownload(name, "That download has no image or video in it, so nothing was added.", 0, null, error: true);
                else ShowDownload("Added to My Library", Library.DisplayName(path) + (ext == ".zip" ? " · video taken from the .zip, the rest deleted" : ""), 1, path);
            }
            catch (Exception ex) { ShowDownload(name, "Couldn't add it: " + ex.Message, 0, null, error: true); }
        });
    }

    private void ShowDownload(string title, string text, double progress, string? libraryPath, bool error = false)
    {
        DownloadBar.Visibility = Visibility.Visible;
        DownloadTitle.Text = title;
        DownloadText.Text = text;
        DownloadText.Foreground = error ? Brushes.IndianRed : (Brush)FindResource("SubText");
        DownloadTrack.Visibility = libraryPath == null && !error ? Visibility.Visible : Visibility.Collapsed;
        DownloadProgress.Width = Math.Clamp(progress, 0, 1) * 260;
        DownloadActions.Visibility = libraryPath != null ? Visibility.Visible : Visibility.Collapsed;
        DownloadThumb.Source = libraryPath != null ? Thumbnails.ForFile(libraryPath, 200) : null;
        _lastDownload = libraryPath;
    }

    private void DownloadSet_Click(object sender, RoutedEventArgs e)
    {
        if (_lastDownload != null && Main.SetWallpaper(_lastDownload)) DownloadBar.Visibility = Visibility.Collapsed;
    }

    private void DownloadShow_Click(object sender, RoutedEventArgs e)
    {
        if (_lastDownload == null) return;
        var p = _lastDownload;
        DownloadBar.Visibility = Visibility.Collapsed;
        Main.GoToLibrary();
        Main.ShowDetail(p);
    }

    private void DownloadClose_Click(object sender, RoutedEventArgs e) => DownloadBar.Visibility = Visibility.Collapsed;
}
