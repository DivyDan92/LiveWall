using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;

namespace LiveWall;

/// <summary>Extra details about a library file (where it came from, display name, fit).</summary>
public sealed class LibraryInfo
{
    public string? Title { get; set; }
    public string? Source { get; set; }
    public string? Credit { get; set; }
    public string? PageUrl { get; set; }
    public string? OriginId { get; set; }     // e.g. "wallhaven:abc123", to show "In library" in search results
    public FitMode? Fit { get; set; }
    public DateTime Added { get; set; } = DateTime.Now;
}

/// <summary>The library is the files in %AppData%\LiveWall\Library plus library.json with their details.</summary>
public static class Library
{
    private static Dictionary<string, LibraryInfo> _info = new(StringComparer.OrdinalIgnoreCase);
    private static string IndexPath => Path.Combine(AppSettings.DataDir, "library.json");

    public static event Action? Changed;

    public static void Load()
    {
        try
        {
            if (File.Exists(IndexPath))
                _info = JsonSerializer.Deserialize<Dictionary<string, LibraryInfo>>(File.ReadAllText(IndexPath), AppSettings.Json)
                        ?? new(StringComparer.OrdinalIgnoreCase);
            _info = new Dictionary<string, LibraryInfo>(_info, StringComparer.OrdinalIgnoreCase);
        }
        catch { _info = new(StringComparer.OrdinalIgnoreCase); }
    }

    private static void Save()
    {
        try { File.WriteAllText(IndexPath, JsonSerializer.Serialize(_info, AppSettings.Json)); } catch { }
    }

    public static IEnumerable<string> Files() =>
        Directory.EnumerateFiles(AppSettings.LibraryDir)
            .Where(f => MediaTypes.Of(f) != MediaKind.Unsupported)
            .OrderByDescending(f => Info(f).Added);

    public static LibraryInfo Info(string path)
    {
        var name = Path.GetFileName(path);
        if (!_info.TryGetValue(name, out var i))
        {
            i = new LibraryInfo { Added = File.Exists(path) ? File.GetCreationTime(path) : DateTime.Now };
            _info[name] = i;
        }
        return i;
    }

    public static string DisplayName(string path) =>
        Info(path).Title is { Length: > 0 } t ? t : Path.GetFileNameWithoutExtension(path);

    public static string? FindByOrigin(string originId) =>
        _info.FirstOrDefault(kv => kv.Value.OriginId == originId && File.Exists(Path.Combine(AppSettings.LibraryDir, kv.Key))).Key is { } name
            ? Path.Combine(AppSettings.LibraryDir, name) : null;

    public static void SetFit(string path, FitMode fit)
    {
        Info(path).Fit = fit;
        Save();
    }

    public static void Remove(string path)
    {
        File.Delete(path);
        _info.Remove(Path.GetFileName(path));
        Save();
        Changed?.Invoke();
    }

    /// <summary>Copies (or moves) a file into the library; a .zip is opened and its video or image taken out.</summary>
    public static string? Import(string source, LibraryInfo? info = null, bool move = false)
    {
        string? result;
        if (Path.GetExtension(source).Equals(".zip", StringComparison.OrdinalIgnoreCase))
        {
            result = ImportZip(source, info);
            if (move) TryDelete(source);
        }
        else
        {
            if (MediaTypes.Of(source) == MediaKind.Unsupported) return null;
            var dest = UniquePath(Path.GetFileName(source));
            if (move) File.Move(source, dest); else File.Copy(source, dest);
            result = dest;
            Register(dest, info);
        }
        Changed?.Invoke();
        return result;
    }

    private static string? ImportZip(string zipPath, LibraryInfo? info)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        // Prefer the biggest video; otherwise the biggest GIF or image.
        var entry = zip.Entries
            .Where(e => e.Length > 0 && MediaTypes.Of(e.Name) != MediaKind.Unsupported)
            .OrderBy(e => MediaTypes.Of(e.Name) switch { MediaKind.Video => 0, MediaKind.Gif => 1, _ => 2 })
            .ThenByDescending(e => e.Length)
            .FirstOrDefault();
        if (entry == null) return null;

        var baseName = Path.GetFileNameWithoutExtension(zipPath);
        var dest = UniquePath(baseName + Path.GetExtension(entry.Name));
        entry.ExtractToFile(dest);
        info ??= new LibraryInfo();
        info.Title ??= baseName;
        Register(dest, info);
        return dest;
    }

    private static void Register(string path, LibraryInfo? info)
    {
        info ??= new LibraryInfo();
        info.Added = DateTime.Now;
        _info[Path.GetFileName(path)] = info;
        Save();
    }

    public static string UniquePath(string fileName)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) fileName = fileName.Replace(c, '_');
        var name = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        if (name.Length > 80) name = name[..80];
        var dest = Path.Combine(AppSettings.LibraryDir, name + ext);
        for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(AppSettings.LibraryDir, $"{name} ({i}){ext}");
        return dest;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
