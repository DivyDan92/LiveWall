using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LiveWall;

/// <summary>One connected display. Bounds are in physical pixels on the virtual screen.</summary>
public sealed class DisplayInfo
{
    public required string Id { get; init; }      // monitor device path, as Windows' wallpaper API names it
    public required string Name { get; init; }
    public required Int32Rect Bounds { get; init; }
    public bool Primary { get; init; }
    public int Number { get; set; }
    public string Resolution => $"{Bounds.Width}×{Bounds.Height}";
}

/// <summary>Where a wallpaper goes: a set of displays, each with its own copy or one picture spanned across them.</summary>
public sealed class DisplayTarget
{
    public List<string> Ids { get; set; } = new();
    public bool Span { get; set; }
}

/// <summary>Finds displays and sets still wallpapers per display, using Windows' IDesktopWallpaper.</summary>
public static class Displays
{
    /// <summary>All active displays, numbered left to right.</summary>
    public static List<DisplayInfo> Get()
    {
        var list = new List<DisplayInfo>();
        try
        {
            var names = FriendlyNames();
            var dw = Create();
            uint count = dw.GetMonitorDevicePathCount();
            for (uint i = 0; i < count; i++)
            {
                string id = dw.GetMonitorDevicePathAt(i);
                Native.RECT r;
                try { r = dw.GetMonitorRECT(id); } catch { continue; } // listed but not attached
                if (r.Right <= r.Left) continue;
                list.Add(new DisplayInfo
                {
                    Id = id,
                    Name = names.TryGetValue(id, out var n) && n.Length > 0 ? n : "Display",
                    Bounds = new Int32Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top),
                    Primary = r.Left == 0 && r.Top == 0,
                });
            }
        }
        catch (Exception ex)
        {
            WallpaperEngine.Log("display list failed: " + ex.Message);
        }

        if (list.Count == 0)
        {
            // Fallback: one display covering the primary screen.
            list.Add(new DisplayInfo
            {
                Id = "primary", Name = "Display", Primary = true,
                Bounds = new Int32Rect(0, 0, Native.GetSystemMetrics(Native.SM_CXSCREEN), Native.GetSystemMetrics(Native.SM_CYSCREEN)),
            });
        }
        list = list.OrderBy(d => d.Bounds.X).ThenBy(d => d.Bounds.Y).ToList();
        for (int i = 0; i < list.Count; i++) list[i].Number = i + 1;
        return list;
    }

    public static Int32Rect Union(IEnumerable<DisplayInfo> displays)
    {
        int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
        foreach (var d in displays)
        {
            l = Math.Min(l, d.Bounds.X); t = Math.Min(t, d.Bounds.Y);
            r = Math.Max(r, d.Bounds.X + d.Bounds.Width); b = Math.Max(b, d.Bounds.Y + d.Bounds.Height);
        }
        return l == int.MaxValue ? Int32Rect.Empty : new Int32Rect(l, t, r - l, b - t);
    }

    /// <summary>The still image Windows currently shows on a display, if any.</summary>
    public static string? CurrentWallpaper(string id)
    {
        try { var p = Create().GetWallpaper(id); return string.IsNullOrEmpty(p) ? null : p; }
        catch { return null; }
    }

    // ------------------------------------------------------------------ still wallpapers

    /// <summary>Sets a still image on the chosen displays; the others keep theirs.</summary>
    public static void SetStill(string path, FitMode fit, IReadOnlyList<DisplayInfo> targets, bool span, IReadOnlyList<DisplayInfo> all)
    {
        if (targets.Count == 0) return;
        if (targets[0].Id == "primary") { SetStillLegacy(path, fit); return; }
        var dw = Create();
        if (!span || targets.Count == 1)
        {
            dw.SetPosition(ToPosition(fit)); // Windows keeps one fit for all displays
            foreach (var d in targets) dw.SetWallpaper(d.Id, path);
            return;
        }

        // Span: cut the picture into one exactly-sized piece per display, so unticked displays are left alone.
        var pieces = SpanPieces(path, fit, targets);
        dw.SetPosition(DesktopWallpaperPosition.Fill); // pieces are exactly display-sized; Windows' own Span mode would ignore them
        foreach (var (d, file) in pieces) dw.SetWallpaper(d.Id, file);
        CleanSpanFolder(all);
    }

    /// <summary>Shows the current still again on these displays (after a live wallpaper is removed).</summary>
    public static void Repaint(IEnumerable<string> ids)
    {
        try
        {
            var dw = Create();
            foreach (var id in ids)
            {
                if (id == "primary") { RepaintLegacy(); continue; }
                var p = dw.GetWallpaper(id);
                if (!string.IsNullOrEmpty(p)) dw.SetWallpaper(id, p);
            }
        }
        catch { RepaintLegacy(); }
    }

    private static string SpanDir => Path.Combine(AppSettings.DataDir, "Span");

    private static List<(DisplayInfo, string)> SpanPieces(string path, FitMode fit, IReadOnlyList<DisplayInfo> targets)
    {
        var box = Union(targets);
        var src = new BitmapImage();
        src.BeginInit();
        src.UriSource = new Uri(path);
        src.CacheOption = BitmapCacheOption.OnLoad;
        src.EndInit();
        src.Freeze();

        double iw = src.PixelWidth, ih = src.PixelHeight;
        Rect dest = fit switch
        {
            FitMode.Stretch => new Rect(0, 0, box.Width, box.Height),
            FitMode.Center => new Rect((box.Width - iw) / 2, (box.Height - ih) / 2, iw, ih),
            FitMode.Fit => Scaled(Math.Min(box.Width / iw, box.Height / ih)),
            _ => Scaled(Math.Max(box.Width / iw, box.Height / ih)),
        };
        Rect Scaled(double s) => new((box.Width - iw * s) / 2, (box.Height - ih * s) / 2, iw * s, ih * s);

        Directory.CreateDirectory(SpanDir);
        var stamp = DateTime.Now.Ticks.ToString("x");
        var result = new List<(DisplayInfo, string)>();
        foreach (var d in targets)
        {
            // Draw just this display's part of the big picture.
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.Black, null, new Rect(0, 0, d.Bounds.Width, d.Bounds.Height));
                var offset = new Rect(dest.X - (d.Bounds.X - box.X), dest.Y - (d.Bounds.Y - box.Y), dest.Width, dest.Height);
                dc.DrawImage(src, offset);
            }
            var rtb = new RenderTargetBitmap(d.Bounds.Width, d.Bounds.Height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            var enc = new JpegBitmapEncoder { QualityLevel = 95 };
            enc.Frames.Add(BitmapFrame.Create(rtb));
            var file = Path.Combine(SpanDir, $"span-{stamp}-{d.Number}.jpg");
            using (var fs = File.Create(file)) enc.Save(fs);
            result.Add((d, file));
        }
        return result;
    }

    /// <summary>Deletes span pieces no display uses any more.</summary>
    private static void CleanSpanFolder(IReadOnlyList<DisplayInfo> all)
    {
        try
        {
            var inUse = all.Select(d => CurrentWallpaper(d.Id)).Where(p => p != null).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.GetFiles(SpanDir, "span-*.jpg"))
                if (!inUse.Contains(f)) try { File.Delete(f); } catch { }
        }
        catch { }
    }

    private static void SetStillLegacy(string path, FitMode fit)
    {
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Control Panel\Desktop"))
        {
            key.SetValue("WallpaperStyle", fit switch { FitMode.Fit => "6", FitMode.Stretch => "2", FitMode.Center => "0", _ => "10" });
            key.SetValue("TileWallpaper", "0");
        }
        if (!Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, path, Native.SPIF_UPDATEINIFILE | Native.SPIF_SENDCHANGE))
            throw new InvalidOperationException("Windows refused to set that image as the wallpaper.");
    }

    private static void RepaintLegacy()
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
        var current = key?.GetValue("WallPaper") as string;
        Native.SystemParametersInfo(Native.SPI_SETDESKWALLPAPER, 0, current ?? string.Empty, Native.SPIF_SENDCHANGE);
    }

    private static DesktopWallpaperPosition ToPosition(FitMode f) => f switch
    {
        FitMode.Fit => DesktopWallpaperPosition.Fit,
        FitMode.Stretch => DesktopWallpaperPosition.Stretch,
        FitMode.Center => DesktopWallpaperPosition.Center,
        _ => DesktopWallpaperPosition.Fill,
    };

    // ------------------------------------------------------------------ COM: IDesktopWallpaper

    private static IDesktopWallpaper Create() =>
        (IDesktopWallpaper)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD"))!)!;

    private enum DesktopWallpaperPosition { Center = 0, Tile = 1, Stretch = 2, Fit = 3, Fill = 4, Span = 5 }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string? monitorId);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
        uint GetMonitorDevicePathCount();
        Native.RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(DesktopWallpaperPosition position);
        DesktopWallpaperPosition GetPosition();
        void SetSlideshow(IntPtr items);
        IntPtr GetSlideshow();
        void SetSlideshowOptions(uint options, uint slideshowTick);
        void GetSlideshowOptions(out uint options, out uint slideshowTick);
        void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string? monitorId, int direction);
        uint GetStatus();
        void Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
    }

    // ------------------------------------------------------------------ friendly monitor names

    private static Dictionary<string, string> FriendlyNames()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0) return map;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0) return map;
            for (int i = 0; i < pathCount; i++)
            {
                var name = new DISPLAYCONFIG_TARGET_DEVICE_NAME();
                name.header.type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME;
                name.header.size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>();
                name.header.adapterId = paths[i].targetInfo.adapterId;
                name.header.id = paths[i].targetInfo.id;
                if (DisplayConfigGetDeviceInfo(ref name) == 0 && !string.IsNullOrEmpty(name.monitorDevicePath))
                    map[name.monitorDevicePath] = name.monitorFriendlyDeviceName ?? "";
            }
        }
        catch { }
        return map;
    }

    private const uint QDC_ONLY_ACTIVE_PATHS = 2;
    private const uint DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME = 2;

    [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_SOURCE_INFO { public LUID adapterId; public uint id; public uint modeInfoIdx; public uint statusFlags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_TARGET_INFO
    {
        public LUID adapterId; public uint id; public uint modeInfoIdx; public uint outputTechnology; public uint rotation;
        public uint scaling; public uint refreshNumerator; public uint refreshDenominator; public uint scanLineOrdering;
        public int targetAvailable; public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO { public DISPLAYCONFIG_PATH_SOURCE_INFO sourceInfo; public DISPLAYCONFIG_PATH_TARGET_INFO targetInfo; public uint flags; }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO { public uint infoType; public uint id; public LUID adapterId; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER { public uint type; public uint size; public LUID adapterId; public uint id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags; public uint outputTechnology; public ushort edidManufactureId; public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] DISPLAYCONFIG_PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements, [Out] DISPLAYCONFIG_MODE_INFO[] modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME requestPacket);
}
