using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace LiveWall;

public sealed class GalleryItem
{
    public required string Source { get; init; }     // "Wallhaven", "Pixabay", "Openverse"
    public required string Id { get; init; }
    public required string ThumbUrl { get; init; }
    public required string DownloadUrl { get; init; }
    public required string PageUrl { get; init; }
    public string PreviewUrl { get; init; } = "";    // bigger image, or a small video
    public string Title { get; init; } = "";
    public string Credit { get; init; } = "";
    public int Width { get; init; }
    public int Height { get; init; }
    public bool IsVideo { get; init; }
    public string Duration { get; init; } = "";
    public string OriginId => $"{Source.ToLowerInvariant()}:{Id}";
}

public enum MediaFilter { All, Images, Videos }

/// <summary>One search across the free sources with official APIs. Nothing is scraped.</summary>
public sealed class GallerySearch
{
    private static readonly HttpClient Http = CreateClient();

    private sealed class SourceState
    {
        public required string Name;
        public required Func<int, Task<(List<GalleryItem> items, int total, bool more)>> Fetch;
        public int Page;
        public bool More = true;
        public int Total;
        public string? Error;
    }

    private readonly List<SourceState> _sources = new();
    public string Query { get; }
    public IReadOnlyDictionary<string, int> Totals => _sources.ToDictionary(s => s.Name, s => s.Total);
    public IEnumerable<string> Errors => _sources.Where(s => s.Error != null).Select(s => $"{s.Name}: {s.Error}");
    public bool HasMore => _sources.Any(s => s.More && s.Error == null);

    public GallerySearch(string query, MediaFilter filter, int minWidth, string pixabayKey)
    {
        Query = query.Trim();
        var q = Uri.EscapeDataString(Query);
        if (filter != MediaFilter.Videos)
        {
            _sources.Add(new SourceState { Name = "Wallhaven", Fetch = p => Wallhaven(q, p, minWidth) });
            _sources.Add(new SourceState { Name = "Openverse", Fetch = p => Openverse(q, p, minWidth) });
        }
        if (filter != MediaFilter.Images && !string.IsNullOrWhiteSpace(pixabayKey))
            _sources.Add(new SourceState { Name = "Pixabay", Fetch = p => Pixabay(q, p, minWidth, pixabayKey.Trim()) });
    }

    public bool PixabaySkipped(MediaFilter filter, string key) => filter != MediaFilter.Images && string.IsNullOrWhiteSpace(key);

    /// <summary>Fetches the next page from every source in parallel and mixes the results.</summary>
    public async Task<List<GalleryItem>> NextPageAsync()
    {
        var active = _sources.Where(s => s.More && s.Error == null).ToList();
        var tasks = active.Select(async s =>
        {
            try
            {
                var (items, total, more) = await s.Fetch(s.Page + 1);
                s.Page++; s.Total = total; s.More = more && items.Count > 0;
                return items;
            }
            catch (Exception ex)
            {
                s.Error = ex is HttpRequestException h && h.StatusCode != null ? $"HTTP {(int)h.StatusCode}" : ex.Message;
                return new List<GalleryItem>();
            }
        }).ToList();
        var lists = await Task.WhenAll(tasks);

        // Round-robin so every source shows up near the top.
        var mixed = new List<GalleryItem>();
        for (int i = 0; lists.Any(l => i < l.Count); i++)
            foreach (var l in lists)
                if (i < l.Count) mixed.Add(l[i]);
        return mixed;
    }

    // ------------------------------------------------------------------ sources

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LiveWall/0.2 (desktop wallpaper app)");
        return c;
    }

    // https://wallhaven.cc/help/api — SFW search needs no key.
    private static async Task<(List<GalleryItem>, int, bool)> Wallhaven(string q, int page, int minWidth)
    {
        var url = $"https://wallhaven.cc/api/v1/search?q={q}&purity=100&categories=111&sorting=relevance&page={page}";
        if (minWidth > 0) url += $"&atleast={minWidth}x{minWidth * 9 / 16}";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        var items = new List<GalleryItem>();
        foreach (var w in doc.RootElement.GetProperty("data").EnumerateArray())
        {
            var thumbs = w.GetProperty("thumbs");
            items.Add(new GalleryItem
            {
                Source = "Wallhaven",
                Id = w.GetProperty("id").GetString()!,
                ThumbUrl = thumbs.GetProperty("large").GetString()!,
                PreviewUrl = w.GetProperty("path").GetString()!,
                DownloadUrl = w.GetProperty("path").GetString()!,
                PageUrl = w.GetProperty("url").GetString()!,
                Width = w.GetProperty("dimension_x").GetInt32(),
                Height = w.GetProperty("dimension_y").GetInt32(),
                Title = "Wallhaven " + w.GetProperty("id").GetString(),
                Credit = "wallhaven.cc",
            });
        }
        var meta = doc.RootElement.GetProperty("meta");
        return (items, meta.GetProperty("total").GetInt32(),
            meta.GetProperty("current_page").GetInt32() < meta.GetProperty("last_page").GetInt32());
    }

    // https://api.openverse.org/v1/ — Creative Commons images, no key needed (rate limited).
    private static async Task<(List<GalleryItem>, int, bool)> Openverse(string q, int page, int minWidth)
    {
        var url = $"https://api.openverse.org/v1/images/?q={q}&page={page}&page_size=20&aspect_ratio=wide&size=large&mature=false";
        using var doc = JsonDocument.Parse(await Http.GetStringAsync(url));
        var items = new List<GalleryItem>();
        foreach (var r in doc.RootElement.GetProperty("results").EnumerateArray())
        {
            int w = r.TryGetProperty("width", out var wv) && wv.ValueKind == JsonValueKind.Number ? wv.GetInt32() : 0;
            int h = r.TryGetProperty("height", out var hv) && hv.ValueKind == JsonValueKind.Number ? hv.GetInt32() : 0;
            if (minWidth > 0 && w > 0 && w < minWidth) continue;
            string Str(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            var license = $"CC {Str("license").ToUpperInvariant()} {Str("license_version")}".Trim();
            items.Add(new GalleryItem
            {
                Source = "Openverse",
                Id = Str("id"),
                ThumbUrl = Str("thumbnail"),
                PreviewUrl = Str("thumbnail"),
                DownloadUrl = Str("url"),
                PageUrl = Str("foreign_landing_url"),
                Width = w, Height = h,
                Title = Str("title"),
                Credit = $"{(Str("creator") is { Length: > 0 } c ? c : "Unknown creator")} · {license} · via {Str("source")}",
            });
        }
        int total = doc.RootElement.GetProperty("result_count").GetInt32();
        int pages = doc.RootElement.GetProperty("page_count").GetInt32();
        return (items, total, page < pages);
    }

    // https://pixabay.com/api/docs/ — free key; results must be cached for 24 hours.
    private static async Task<(List<GalleryItem>, int, bool)> Pixabay(string q, int page, int minWidth, string key)
    {
        const int perPage = 20;
        var url = $"https://pixabay.com/api/videos/?key={Uri.EscapeDataString(key)}&q={q}&safesearch=true&per_page={perPage}&page={page}";
        if (minWidth > 0) url += $"&min_width={minWidth}";
        using var doc = JsonDocument.Parse(await GetCachedAsync(url));
        var items = new List<GalleryItem>();
        foreach (var h in doc.RootElement.GetProperty("hits").EnumerateArray())
        {
            var videos = h.GetProperty("videos");
            var large = videos.GetProperty("large");
            var medium = videos.GetProperty("medium");
            var best = large.GetProperty("url").GetString() is { Length: > 0 } ? large : medium;
            int secs = h.TryGetProperty("duration", out var d) ? d.GetInt32() : 0;
            items.Add(new GalleryItem
            {
                Source = "Pixabay",
                IsVideo = true,
                Id = h.GetProperty("id").GetInt64().ToString(),
                ThumbUrl = medium.TryGetProperty("thumbnail", out var t) ? t.GetString() ?? "" : "",
                PreviewUrl = videos.GetProperty("small").GetProperty("url").GetString()!,
                DownloadUrl = best.GetProperty("url").GetString()!,
                PageUrl = h.GetProperty("pageURL").GetString()!,
                Width = best.GetProperty("width").GetInt32(),
                Height = best.GetProperty("height").GetInt32(),
                Title = h.GetProperty("tags").GetString() ?? "",
                Credit = $"{h.GetProperty("user").GetString()} · Pixabay",
                Duration = secs > 0 ? $"{secs / 60}:{secs % 60:00}" : "",
            });
        }
        int total = doc.RootElement.GetProperty("totalHits").GetInt32();
        return (items, total, page * perPage < total);
    }

    private static async Task<string> GetCachedAsync(string url)
    {
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..32] + ".json";
        var file = Path.Combine(AppSettings.CacheDir, name);
        if (File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromHours(24))
            return await File.ReadAllTextAsync(file);
        var json = await Http.GetStringAsync(url);
        Directory.CreateDirectory(AppSettings.CacheDir);
        await File.WriteAllTextAsync(file, json);
        return json;
    }

    /// <summary>Downloads the full file into the library and returns its path.</summary>
    public static async Task<string> DownloadAsync(GalleryItem item)
    {
        if (Library.FindByOrigin(item.OriginId) is { } existing) return existing;

        var ext = Path.GetExtension(new Uri(item.DownloadUrl).AbsolutePath).ToLowerInvariant();
        if (MediaTypes.Of("x" + ext) == MediaKind.Unsupported) ext = item.IsVideo ? ".mp4" : ".jpg";
        var title = string.IsNullOrWhiteSpace(item.Title) ? $"{item.Source} {item.Id}" : item.Title;
        if (title.Length > 60) title = title[..60];

        Directory.CreateDirectory(AppSettings.DownloadTempDir);
        var temp = Path.Combine(AppSettings.DownloadTempDir, Guid.NewGuid().ToString("N") + ext);
        using (var response = await Http.GetAsync(item.DownloadUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            await using var input = await response.Content.ReadAsStreamAsync();
            await using var output = File.Create(temp);
            await input.CopyToAsync(output);
        }
        var renamed = Path.Combine(AppSettings.DownloadTempDir, Library.UniquePath(title + ext) is var u ? Path.GetFileName(u) : title + ext);
        File.Move(temp, renamed, overwrite: true);
        return Library.Import(renamed, new LibraryInfo
        {
            Title = title, Source = item.Source, Credit = item.Credit, PageUrl = item.PageUrl, OriginId = item.OriginId,
        }, move: true) ?? throw new InvalidOperationException("Downloaded file isn't a supported wallpaper.");
    }
}
