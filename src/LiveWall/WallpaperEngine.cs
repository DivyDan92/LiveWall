using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using WpfAnimatedGif;

namespace LiveWall;

public enum MediaKind { Image, Gif, Video, Unsupported }

public enum FitMode { Fill, Fit, Stretch, Center }

/// <summary>How the live wallpaper window is attached behind the desktop icons.</summary>
public enum AttachMethod
{
    Auto,
    WorkerW24H2,   // Windows 11 24H2+: child of the WorkerW inside Progman, at the bottom
    Progman24H2,   // Windows 11 24H2+: child of Progman, just under the icon layer
    Legacy,        // Windows 10 / older Windows 11: the separate WorkerW window behind the icons
}

public static class MediaTypes
{
    public static readonly string[] ImageExt = { ".jpg", ".jpeg", ".png", ".bmp" };
    public static readonly string[] VideoExt = { ".mp4", ".webm", ".wmv", ".mov", ".m4v", ".avi", ".mkv" };

    public static MediaKind Of(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".gif") return MediaKind.Gif;
        if (Array.IndexOf(ImageExt, ext) >= 0) return MediaKind.Image;
        if (Array.IndexOf(VideoExt, ext) >= 0) return MediaKind.Video;
        return MediaKind.Unsupported;
    }

    public static string Label(MediaKind k) => k switch
    {
        MediaKind.Gif => "GIF", MediaKind.Video => "VIDEO", MediaKind.Image => "IMAGE", _ => "FILE",
    };

    public static string Word(MediaKind k) => k switch
    {
        MediaKind.Gif => "GIF", MediaKind.Video => "Video", MediaKind.Image => "Image", _ => "File",
    };

    public static Stretch ToStretch(FitMode f) => f switch
    {
        FitMode.Fit => Stretch.Uniform, FitMode.Stretch => Stretch.Fill, FitMode.Center => Stretch.None, _ => Stretch.UniformToFill,
    };

    public const string OpenFileFilter =
        "Wallpapers|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.mp4;*.webm;*.wmv;*.mov;*.m4v;*.avi;*.mkv;*.zip|All files|*.*";
}

/// <summary>
/// Sets wallpapers. Still images use the normal Windows wallpaper (per display); GIFs and videos
/// play in child windows placed behind the desktop icons, one per display or one spanning several.
/// </summary>
public static class WallpaperEngine
{
    /// <summary>A GIF or video on some displays.</summary>
    private sealed class LiveEntry
    {
        public required string Path;
        public FitMode Fit;
        public bool Span;
        public List<string> Ids = new();
        /// <summary>Each mode: one surface per display id. Span mode: one surface under the key "span".</summary>
        public Dictionary<string, LiveSurface> Surfaces = new();
    }

    private static readonly List<LiveEntry> _entries = new();
    private static bool _muted = true;
    private static bool _paused;
    private static HwndSource? _messageWindow;
    private static uint _taskbarCreatedMsg;
    private static DispatcherTimer? _displayTimer;

    public static bool IsLiveActive => _entries.Count > 0;
    public static bool IsPaused => IsLiveActive && _paused;
    /// <summary>The most recently set GIF or video that is still showing.</summary>
    public static string? LivePath => _entries.Count > 0 ? _entries[^1].Path : null;
    public static AttachMethod Method { get; set; } = AttachMethod.Auto;
    /// <summary>True = Edge WebView2 player (default); false = classic WPF player.</summary>
    public static bool UseWebEngine { get; set; } = true;

    public static void Log(string line)
    {
        var sb = new StringBuilder();
        sb.AppendLine(line);
        WriteLog(sb);
    }
    public static event Action? StateChanged;
    /// <summary>Raised when the live wallpapers change on their own (a display was unplugged).</summary>
    public static event Action? LayoutChanged;

    public static string LogPath => Path.Combine(AppSettings.DataDir, "wallpaper-log.txt");

    /// <summary>Sets a wallpaper on the target displays (null = every display). Other displays keep theirs.</summary>
    public static void Apply(string path, FitMode fit, bool muted, DisplayTarget? target = null)
    {
        var kind = MediaTypes.Of(path);
        if (kind == MediaKind.Unsupported) throw new NotSupportedException("That file type isn't supported.");
        _muted = muted;

        var all = Displays.Get();
        var targets = Resolve(all, target);
        bool span = target?.Span == true && targets.Count > 1;
        var ids = targets.Select(d => d.Id).ToList();

        var freed = RemoveDisplays(ids, all);
        if (kind == MediaKind.Image)
        {
            Displays.SetStill(path, fit, targets, span, all);
        }
        else
        {
            var entry = new LiveEntry { Path = path, Fit = fit, Span = span, Ids = ids };
            _entries.Add(entry);
            EnsureWatchers();
            try { Build(entry, all); }
            catch { _entries.Remove(entry); DisposeEntry(entry); throw; }
        }
        // Displays that lost a live wallpaper and got nothing new: show their still again.
        var bare = freed.Where(id => !_entries.Any(e => e.Ids.Contains(id)) && !(kind == MediaKind.Image && ids.Contains(id))).ToList();
        if (bare.Count > 0) Displays.Repaint(bare);
        AssignSound();
        StateChanged?.Invoke();
    }

    /// <summary>The current live wallpapers, for saving.</summary>
    public static List<LiveAssignment> Snapshot() =>
        _entries.Select(e => new LiveAssignment { Path = e.Path, Span = e.Span, Displays = e.Ids.ToList() }).ToList();

    /// <summary>Brings back saved live wallpapers at startup.</summary>
    public static void Restore(IEnumerable<LiveAssignment> saved, Func<string, FitMode> fitOf, bool muted)
    {
        _muted = muted;
        var all = Displays.Get();
        foreach (var a in saved)
        {
            if (!File.Exists(a.Path) || MediaTypes.Of(a.Path) is not (MediaKind.Gif or MediaKind.Video)) continue;
            var ids = a.Displays.Where(id => all.Any(d => d.Id == id) && !_entries.Any(e => e.Ids.Contains(id))).ToList();
            if (ids.Count == 0) continue;
            var entry = new LiveEntry { Path = a.Path, Fit = fitOf(a.Path), Span = a.Span && ids.Count > 1, Ids = ids };
            _entries.Add(entry);
            EnsureWatchers();
            try { Build(entry, all); } catch { _entries.Remove(entry); DisposeEntry(entry); }
        }
        AssignSound();
        StateChanged?.Invoke();
    }

    /// <summary>A file's fit changed: redraw it wherever it is live.</summary>
    public static void UpdateFit(string path, FitMode fit)
    {
        var all = Displays.Get();
        foreach (var e in _entries.Where(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)))
        {
            e.Fit = fit;
            DisposeEntry(e);
            try { Build(e, all); } catch { }
        }
        AssignSound();
        StateChanged?.Invoke();
    }

    public static bool IsLive(string path) => _entries.Any(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>Recreates every live window (after Explorer restarts, displays change, or the engine setting changes).</summary>
    public static void Rebuild()
    {
        var all = Displays.Get();
        foreach (var e in _entries) DisposeEntry(e);
        foreach (var e in _entries)
        {
            e.Ids.RemoveAll(id => !all.Any(d => d.Id == id));
            if (e.Span && e.Ids.Count < 2) e.Span = false;
        }
        _entries.RemoveAll(e => e.Ids.Count == 0);
        foreach (var e in _entries) { try { Build(e, all); } catch { } }
        AssignSound();
        StateChanged?.Invoke();
    }

    public static void SetPaused(bool paused)
    {
        if (!IsLiveActive || _paused == paused) return;
        _paused = paused;
        foreach (var s in AllSurfaces()) s.SetPaused(paused);
        StateChanged?.Invoke();
    }

    public static void SetMuted(bool muted)
    {
        _muted = muted;
        AssignSound();
        StateChanged?.Invoke();
    }

    /// <summary>Removes every live wallpaper and repaints the normal Windows ones.</summary>
    public static void Stop()
    {
        if (_entries.Count == 0) return;
        var ids = _entries.SelectMany(e => e.Ids).ToList();
        foreach (var e in _entries) DisposeEntry(e);
        _entries.Clear();
        _paused = false;
        Displays.Repaint(ids);
        StateChanged?.Invoke();
    }

    private static List<DisplayInfo> Resolve(List<DisplayInfo> all, DisplayTarget? target)
    {
        if (target == null || target.Ids.Count == 0) return all;
        var chosen = all.Where(d => target.Ids.Contains(d.Id)).ToList();
        return chosen.Count > 0 ? chosen : all;
    }

    /// <summary>Takes these displays away from existing live wallpapers. Returns the ids that had one.</summary>
    private static List<string> RemoveDisplays(List<string> ids, List<DisplayInfo> all)
    {
        var freed = new List<string>();
        foreach (var e in _entries.ToList())
        {
            var lost = e.Ids.Intersect(ids).ToList();
            if (lost.Count == 0) continue;
            freed.AddRange(lost);
            e.Ids.RemoveAll(lost.Contains);
            if (e.Ids.Count == 0) { DisposeEntry(e); _entries.Remove(e); continue; }
            if (e.Span)
            {
                // The spanned picture shrinks to the displays it still has.
                DisposeEntry(e);
                if (e.Ids.Count < 2) e.Span = false;
                try { Build(e, all); } catch { }
            }
            else
            {
                foreach (var id in lost)
                    if (e.Surfaces.Remove(id, out var s)) s.Dispose();
            }
        }
        return freed;
    }

    private static IEnumerable<LiveSurface> AllSurfaces() => _entries.SelectMany(e => e.Surfaces.Values);

    private static void DisposeEntry(LiveEntry e)
    {
        foreach (var s in e.Surfaces.Values) s.Dispose();
        e.Surfaces.Clear();
    }

    /// <summary>Only one window plays sound: the one on the main display, or else the newest.</summary>
    private static void AssignSound()
    {
        var all = Displays.Get();
        var primary = all.FirstOrDefault(d => d.Primary)?.Id;
        LiveSurface? owner = null;
        var withSound = _entries.Where(e => MediaTypes.Of(e.Path) == MediaKind.Video).ToList();
        var entry = withSound.FirstOrDefault(e => primary != null && e.Ids.Contains(primary)) ?? withSound.LastOrDefault();
        if (entry != null)
            owner = entry.Span ? entry.Surfaces.Values.FirstOrDefault()
                : primary != null && entry.Surfaces.TryGetValue(primary, out var p) ? p : entry.Surfaces.Values.FirstOrDefault();
        foreach (var s in AllSurfaces()) s.SetMuted(_muted || s != owner);
    }

    // ------------------------------------------------------------------ attaching behind the icons

    private readonly record struct DesktopLayer(IntPtr Parent, IntPtr InsertAfter, bool Layered, Native.RECT ParentRect);

    private static DesktopLayer FindLayer(StringBuilder log)
    {
        var progman = Native.FindWindow("Progman", null);
        // Ask Explorer to create the WorkerW layer behind the icons (undocumented; used by all live wallpaper apps).
        Native.SendMessageTimeout(progman, 0x052C, IntPtr.Zero, IntPtr.Zero, 0, 1000, out _);
        Native.SendMessageTimeout(progman, 0x052C, new IntPtr(0xD), new IntPtr(1), 0, 1000, out _);

        var innerWorkerW = Native.FindWindowEx(progman, IntPtr.Zero, "WorkerW", null);
        var defView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        var legacyWorkerW = FindLegacyWorkerW();
        log.AppendLine($"progman={Hex(progman)} innerWorkerW={Hex(innerWorkerW)} defViewInProgman={Hex(defView)} legacyWorkerW={Hex(legacyWorkerW)}");
        DumpChildren(progman, log);

        var method = Method;
        if (method == AttachMethod.Auto)
            method = innerWorkerW != IntPtr.Zero ? AttachMethod.WorkerW24H2 : AttachMethod.Legacy;

        IntPtr parent, insertAfter;
        bool layered = false;
        switch (method)
        {
            case AttachMethod.WorkerW24H2:
                parent = innerWorkerW != IntPtr.Zero ? innerWorkerW : progman;
                insertAfter = Native.HWND_BOTTOM;
                break;
            case AttachMethod.Progman24H2:
                parent = progman;
                insertAfter = defView != IntPtr.Zero ? defView : Native.HWND_BOTTOM;
                layered = true;
                break;
            default:
                parent = legacyWorkerW != IntPtr.Zero ? legacyWorkerW : progman;
                insertAfter = Native.HWND_BOTTOM;
                break;
        }
        // Child coordinates are relative to the parent's client area, whose origin is the top-left of the virtual screen.
        Native.GetWindowRect(parent, out var pr);
        log.AppendLine($"method={method} parent={Hex(parent)} ({Native.ClassOf(parent)}) insertAfter={Hex(insertAfter)} layered={layered} " +
                       $"parentRect=({pr.Left},{pr.Top},{pr.Right},{pr.Bottom}) engine={(UseWebEngine ? "WebView2" : "Classic WPF")}");
        return new DesktopLayer(parent, insertAfter, layered, pr);
    }

    private static void Build(LiveEntry e, List<DisplayInfo> all)
    {
        var log = new StringBuilder();
        log.AppendLine($"--- {DateTime.Now:yyyy-MM-dd HH:mm:ss}  {Environment.OSVersion.VersionString}  build {Environment.OSVersion.Version.Build}");
        log.AppendLine($"file: {e.Path}  span={e.Span}");
        try
        {
            var layer = FindLayer(log);
            var displays = all.Where(d => e.Ids.Contains(d.Id)).ToList();
            if (e.Span)
            {
                // One window over the box around the chosen displays, clipped to just those displays.
                var box = Displays.Union(displays);
                var clip = displays.Select(d => new Int32Rect(d.Bounds.X - box.X, d.Bounds.Y - box.Y, d.Bounds.Width, d.Bounds.Height)).ToList();
                e.Surfaces["span"] = MakeSurface(e, layer, box, clip, log);
            }
            else
            {
                foreach (var d in displays)
                    e.Surfaces[d.Id] = MakeSurface(e, layer, d.Bounds, null, log);
            }
        }
        catch (Exception ex)
        {
            log.AppendLine("ERROR " + ex);
            WriteLog(log);
            throw;
        }
        WriteLog(log);
    }

    private static LiveSurface MakeSurface(LiveEntry e, DesktopLayer layer, Int32Rect area, List<Int32Rect>? clip, StringBuilder log)
    {
        int x = area.X - layer.ParentRect.Left, y = area.Y - layer.ParentRect.Top;
        var s = new LiveSurface(e.Path, e.Fit, true, layer.Parent, layer.InsertAfter, layer.Layered, x, y, area.Width, area.Height, UseWebEngine, clip);
        if (_paused) s.SetPaused(true);
        log.AppendLine($"surface ({x},{y},{area.Width}x{area.Height}) hwnd={Hex(s.Handle)} ok");
        return s;
    }

    private static IntPtr FindLegacyWorkerW()
    {
        var workerW = IntPtr.Zero;
        Native.EnumWindows((top, _) =>
        {
            if (Native.FindWindowEx(top, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                workerW = Native.FindWindowEx(IntPtr.Zero, top, "WorkerW", null);
            return true;
        }, IntPtr.Zero);
        return workerW;
    }

    private static void DumpChildren(IntPtr parent, StringBuilder log)
    {
        for (var c = Native.GetWindow(parent, Native.GW_CHILD); c != IntPtr.Zero; c = Native.GetWindow(c, Native.GW_HWNDNEXT))
        {
            Native.GetWindowRect(c, out var r);
            log.AppendLine($"  child {Hex(c)} {Native.ClassOf(c)} visible={Native.IsWindowVisible(c)} rect=({r.Left},{r.Top},{r.Right},{r.Bottom})");
        }
    }

    private static string Hex(IntPtr p) => "0x" + p.ToInt64().ToString("X");

    private static void WriteLog(StringBuilder log)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            if (File.Exists(LogPath) && new FileInfo(LogPath).Length > 200_000) File.Delete(LogPath);
            File.AppendAllText(LogPath, log.ToString());
        }
        catch { /* logging must never break the app */ }
    }

    /// <summary>Re-attach when Explorer restarts, and re-layout when displays are added, removed or resized.</summary>
    private static void EnsureWatchers()
    {
        if (_messageWindow != null) return;
        _taskbarCreatedMsg = Native.RegisterWindowMessage("TaskbarCreated");
        _messageWindow = new HwndSource(new HwndSourceParameters("LiveWallWatcher") { WindowStyle = unchecked((int)Native.WS_POPUP), Width = 0, Height = 0 });
        _displayTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _displayTimer.Tick += (_, _) =>
        {
            _displayTimer.Stop();
            if (!IsLiveActive) return;
            Log("displays changed: rebuilding live wallpapers");
            Rebuild();
            LayoutChanged?.Invoke();
        };
        _messageWindow.AddHook((IntPtr hwnd, int msg, IntPtr w, IntPtr l, ref bool handled) =>
        {
            const int WM_DISPLAYCHANGE = 0x007E;
            if (((uint)msg == _taskbarCreatedMsg || msg == WM_DISPLAYCHANGE) && IsLiveActive)
            {
                _displayTimer.Stop();
                _displayTimer.Start();
            }
            return IntPtr.Zero;
        });
    }
}

/// <summary>A saved live wallpaper: which file, on which displays.</summary>
public sealed class LiveAssignment
{
    public string Path { get; set; } = "";
    public bool Span { get; set; }
    public List<string> Displays { get; set; } = new();
}

/// <summary>
/// A child window behind the desktop icons that shows a GIF or video.
/// Default engine: Edge WebView2 (Chromium renders with its own GPU surface, which Windows 11 24H2+ composes
/// correctly behind the icons). Classic engine: WPF MediaElement, kept as a fallback.
/// </summary>
internal sealed class LiveSurface : IDisposable
{
    private readonly HwndSource _source;
    private readonly MediaElement? _video;
    private readonly Image? _gif;
    private Microsoft.Web.WebView2.Core.CoreWebView2Controller? _web;
    private bool _disposed;
    private bool _muted;

    public bool Paused { get; private set; }
    public IntPtr Handle => _source.Handle;

    public LiveSurface(string path, FitMode fit, bool muted, IntPtr parent, IntPtr insertAfter, bool layered,
        int x, int y, int w, int h, bool useWeb, List<Int32Rect>? clip = null)
    {
        _muted = muted;
        var root = new Grid { Background = Brushes.Black };
        if (!useWeb)
        {
            var stretch = MediaTypes.ToStretch(fit);
            if (MediaTypes.Of(path) == MediaKind.Video)
            {
                _video = new MediaElement
                {
                    Source = new Uri(path), LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close,
                    Stretch = stretch, IsMuted = muted,
                };
                _video.MediaEnded += (_, _) => { _video.Position = TimeSpan.FromMilliseconds(1); _video.Play(); };
                root.Children.Add(_video);
            }
            else
            {
                _gif = new Image { Stretch = stretch };
                RenderOptions.SetBitmapScalingMode(_gif, BitmapScalingMode.HighQuality);
                ImageBehavior.SetRepeatBehavior(_gif, RepeatBehavior.Forever);
                ImageBehavior.SetAnimatedSource(_gif, Thumbnails.LoadBitmap(path));
                root.Children.Add(_gif);
            }
        }

        long ex = Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
        if (layered) ex |= Native.WS_EX_LAYERED;
        var p = new HwndSourceParameters("LiveWallSurface")
        {
            ParentWindow = parent,
            WindowStyle = unchecked((int)(Native.WS_CHILD | Native.WS_VISIBLE | Native.WS_CLIPSIBLINGS | Native.WS_CLIPCHILDREN)),
            ExtendedWindowStyle = (int)ex,
            PositionX = x, PositionY = y, Width = w, Height = h,
        };
        _source = new HwndSource(p) { RootVisual = root, SizeToContent = SizeToContent.Manual };
        if (layered) Native.SetLayeredWindowAttributes(_source.Handle, 0, 255, Native.LWA_ALPHA);
        Native.SetWindowPos(_source.Handle, insertAfter, x, y, w, h, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        if (clip is { Count: > 0 })
        {
            // Only show on the chosen displays, even when the box around them covers another one.
            var rgn = Native.CreateRectRgn(0, 0, 0, 0);
            foreach (var c in clip)
            {
                var part = Native.CreateRectRgn(c.X, c.Y, c.X + c.Width, c.Y + c.Height);
                Native.CombineRgn(rgn, rgn, part, Native.RGN_OR);
                Native.DeleteObject(part);
            }
            Native.SetWindowRgn(_source.Handle, rgn, true); // Windows owns the region now
        }

        if (useWeb) _ = InitWebAsync(path, fit, w, h);
        else _video?.Play();
    }

    private async System.Threading.Tasks.Task InitWebAsync(string path, FitMode fit, int w, int h)
    {
        try
        {
            var folder = Path.Combine(AppSettings.WebViewDir, "Surface");
            Directory.CreateDirectory(folder);
            var options = new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions(
                // Keep playing even though Windows thinks the desktop is "hidden", and allow sound without a click.
                "--disable-features=CalculateNativeWinOcclusion --disable-background-timer-throttling " +
                "--disable-renderer-backgrounding --autoplay-policy=no-user-gesture-required");
            var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, folder, options);
            var controller = await env.CreateCoreWebView2ControllerAsync(_source.Handle);
            if (_disposed) { controller.Close(); return; }
            _web = controller;
            controller.DefaultBackgroundColor = System.Drawing.Color.Black;
            controller.Bounds = new System.Drawing.Rectangle(0, 0, w, h);
            controller.IsVisible = true;
            var core = controller.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.SetVirtualHostNameToFolderMapping("livewall.media", Path.GetDirectoryName(path)!,
                Microsoft.Web.WebView2.Core.CoreWebView2HostResourceAccessKind.Allow);
            core.NavigateToString(PlayerHtml(path, fit, _muted));
            WallpaperEngine.Log($"  web engine ready (WebView2 {env.BrowserVersionString}), bounds {w}x{h}");
            if (Paused) SetPaused(true);
        }
        catch (Exception ex)
        {
            WallpaperEngine.Log("  web engine FAILED: " + ex.Message);
        }
    }

    private static string PlayerHtml(string path, FitMode fit, bool muted)
    {
        var src = "https://livewall.media/" + Uri.EscapeDataString(Path.GetFileName(path));
        var objectFit = fit switch { FitMode.Fit => "contain", FitMode.Stretch => "fill", FitMode.Center => "none", _ => "cover" };
        bool video = MediaTypes.Of(path) == MediaKind.Video;
        var media = video
            ? $"<video id=m src=\"{src}\" autoplay loop playsinline {(muted ? "muted" : "")}></video>"
            : $"<img id=m src=\"{src}\">";
        return "<!doctype html><html><head><meta charset=utf-8><style>" +
               "html,body{margin:0;height:100%;background:#000;overflow:hidden}" +
               $"#m,#c{{position:absolute;inset:0;width:100%;height:100%;object-fit:{objectFit};display:block}}#c{{display:none}}" +
               "</style></head><body>" + media + "<canvas id=c></canvas><script>" +
               "const m=document.getElementById('m'),c=document.getElementById('c');" +
               "window.lw={pause(){if(m.pause){m.pause();return}c.width=m.naturalWidth;c.height=m.naturalHeight;" +
               "c.getContext('2d').drawImage(m,0,0);c.style.display='block';m.style.visibility='hidden'}," +
               "play(){if(m.play){m.play().catch(()=>{});return}c.style.display='none';m.style.visibility='visible';m.src=m.src}," +
               "mute(b){if('muted' in m)m.muted=b}};" +
               "</script></body></html>";
    }

    public void SetPaused(bool paused)
    {
        Paused = paused;
        if (_web != null)
        {
            _ = _web.CoreWebView2.ExecuteScriptAsync(paused ? "lw.pause()" : "lw.play()");
            return;
        }
        if (_video != null)
        {
            if (paused) _video.Pause(); else _video.Play();
        }
        else if (_gif != null)
        {
            var c = ImageBehavior.GetAnimationController(_gif);
            if (paused) c?.Pause(); else c?.Play();
        }
    }

    public void SetMuted(bool muted)
    {
        _muted = muted;
        if (_web != null) _ = _web.CoreWebView2.ExecuteScriptAsync($"lw.mute({(muted ? "true" : "false")})");
        if (_video != null) _video.IsMuted = muted;
    }

    public void Dispose()
    {
        _disposed = true;
        try { _web?.Close(); } catch { }
        _web = null;
        _video?.Stop();
        _video?.Close();
        if (_gif != null) ImageBehavior.SetAnimatedSource(_gif, null);
        _source.Dispose();
    }
}
