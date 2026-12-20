using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace LiveWall;

/// <summary>
/// Checks GitHub Releases for a newer LiveWall and installs it. No server of our own:
/// each version is a release in the GitHub repo with LiveWall.exe (or a zip holding it) attached.
/// </summary>
public static class Updater
{
    public const string Repo = "DivyDan92/LiveWall";
    public static string ReleasesPage => $"https://github.com/{Repo}/releases";
    static readonly HttpClient Http = MakeClient();

    public sealed record Release(Version Version, string Tag, string Notes, string AssetUrl, bool IsZip, string Page);

    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version is { } v
        ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);
    public static string CurrentText => Current.ToString(3);
    public static bool Busy { get; private set; }

    static HttpClient MakeClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("LiveWall-Updater");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    static Version? ParseVersion(string tag)
    {
        var t = tag.Trim().TrimStart('v', 'V');
        var cut = t.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut > 0) t = t[..cut];
        if (!Version.TryParse(t.Contains('.') ? t : t + ".0", out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>The newest release on GitHub, or null if there's none (or no internet).</summary>
    public static async Task<Release?> GetLatestAsync()
    {
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest");
        if (!resp.IsSuccessStatusCode) { Install.Log($"Update check: GitHub answered {(int)resp.StatusCode}"); return null; }
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        var ver = ParseVersion(tag);
        if (ver == null) return null;
        string? exeUrl = null, zipUrl = null;
        if (root.TryGetProperty("assets", out var assets))
            foreach (var a in assets.EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                var url = a.GetProperty("browser_download_url").GetString() ?? "";
                if (name.Equals("LiveWall.exe", StringComparison.OrdinalIgnoreCase)) exeUrl = url;
                else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && name.Contains("LiveWall", StringComparison.OrdinalIgnoreCase)) zipUrl ??= url;
            }
        var asset = exeUrl ?? zipUrl;
        if (asset == null) return null;
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        var page = root.TryGetProperty("html_url", out var h) ? h.GetString() ?? ReleasesPage : ReleasesPage;
        return new Release(ver, tag, notes, asset, exeUrl == null, page);
    }

    /// <summary>Quiet check after startup, at most about once a day. Prompts only when there's something new.</summary>
    public static async Task CheckOnStartupAsync()
    {
        var s = App.Current.Settings;
        if (!s.AutoUpdateCheck) return;
        if (s.LastUpdateCheck is { } last && DateTime.UtcNow - last < TimeSpan.FromHours(20)) return;
        await Task.Delay(TimeSpan.FromSeconds(10)); // let the wallpaper come back first
        try
        {
            var r = await GetLatestAsync();
            s.LastUpdateCheck = DateTime.UtcNow;
            s.Save();
            if (r == null || r.Version <= Current || r.Tag == s.SkippedVersion) return;
            Prompt(r, fromButton: false);
        }
        catch (Exception ex) { Install.Log("Update check failed: " + ex.Message); }
    }

    /// <summary>Settings › Updates › Check now. Returns a short status line.</summary>
    public static async Task<string> CheckNowAsync()
    {
        try
        {
            var r = await GetLatestAsync();
            App.Current.Settings.LastUpdateCheck = DateTime.UtcNow;
            App.Current.Settings.Save();
            if (r == null) return "Couldn't find any releases. Check your internet connection and try again.";
            if (r.Version <= Current) return $"You're up to date (version {CurrentText}).";
            Prompt(r, fromButton: true);
            return $"Version {r.Version.ToString(3)} is available.";
        }
        catch (Exception ex)
        {
            Install.Log("Update check failed: " + ex.Message);
            return "Couldn't check for updates. Check your internet connection and try again.";
        }
    }

    static void Prompt(Release r, bool fromButton)
    {
        // Markdown pictures in the notes are for the GitHub page; leave them out of the prompt.
        var notes = Regex.Replace(r.Notes, @"!\[[^\]]*\]\([^)]*\)", "").Trim();
        if (notes.Length > 700) notes = notes[..700].TrimEnd() + "…";
        var msg = $"LiveWall {r.Version.ToString(3)} is available. You have {CurrentText}.\n\n" +
                  (notes.Length > 0 ? notes + "\n\n" : "") +
                  "Update now? LiveWall will close, update and reopen in a few seconds. Your library and settings are kept." +
                  (fromButton ? "" : "\n\nChoose No to skip this version, or Cancel to be reminded later.");
        var answer = MessageBox.Show(msg, "LiveWall update", fromButton ? MessageBoxButton.YesNo : MessageBoxButton.YesNoCancel,
            MessageBoxImage.Information, MessageBoxResult.Yes);
        if (answer == MessageBoxResult.Yes) _ = InstallAsync(r);
        else if (answer == MessageBoxResult.No && !fromButton) { App.Current.Settings.SkippedVersion = r.Tag; App.Current.Settings.Save(); }
    }

    /// <summary>
    /// Downloads the new exe with a progress window, starts it, and quits. The new exe waits for this one
    /// to close, installs itself over it and reopens LiveWall (see <see cref="FinishInstall"/>).
    /// </summary>
    public static async Task InstallAsync(Release r)
    {
        if (Busy) return;
        Busy = true;
        bool background = !App.Current.IsMainWindowVisible;
        var win = new UpdateWindow($"Updating to LiveWall {r.Version.ToString(3)}");
        using var cts = new CancellationTokenSource();
        win.CancelRequested += () => cts.Cancel();
        win.Set("Starting download…", 0, canCancel: true);
        win.Show();
        try
        {
            var dir = Path.Combine(AppSettings.DataDir, "update");
            if (Directory.Exists(dir)) try { Directory.Delete(dir, true); } catch { }
            Directory.CreateDirectory(dir);
            var exe = Path.Combine(dir, "LiveWall.exe");
            var download = r.IsZip ? Path.Combine(dir, "update.zip") : exe;
            using (var resp = await Http.GetAsync(r.AssetUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token))
            {
                resp.EnsureSuccessStatusCode();
                long? total = resp.Content.Headers.ContentLength;
                await using var src = await resp.Content.ReadAsStreamAsync(cts.Token);
                await using var fs = File.Create(download);
                var buf = new byte[81920];
                long got = 0;
                var lastUi = DateTime.MinValue;
                int n;
                while ((n = await src.ReadAsync(buf, cts.Token)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), cts.Token);
                    got += n;
                    if ((DateTime.UtcNow - lastUi).TotalMilliseconds > 100)
                    {
                        lastUi = DateTime.UtcNow;
                        win.Set(total is > 0
                            ? $"Downloading…  {got / 1048576.0:0.0} of {total.Value / 1048576.0:0.0} MB"
                            : $"Downloading…  {got / 1048576.0:0.0} MB", total is > 0 ? got * 100.0 / total.Value : null, canCancel: true);
                    }
                }
            }
            win.Set("Installing…", 100);
            if (r.IsZip)
            {
                await Task.Run(() =>
                {
                    using var zip = ZipFile.OpenRead(download);
                    var entry = zip.Entries.FirstOrDefault(e => e.Name.Equals("LiveWall.exe", StringComparison.OrdinalIgnoreCase))
                                ?? throw new InvalidDataException("The download doesn't contain LiveWall.exe.");
                    entry.ExtractToFile(exe, true);
                });
            }
            if (new FileInfo(exe).Length < 1_000_000) throw new InvalidDataException("The download looks incomplete.");

            win.Set("Restarting LiveWall…", null);
            await Task.Delay(400);
            Install.Log($"Updating to {r.Tag}");
            Process.Start(new ProcessStartInfo(exe, $"--wait-for {Environment.ProcessId}" + (background ? " --background" : ""))
                { UseShellExecute = true, WorkingDirectory = dir });
            App.Current.ExitApp();
        }
        catch (OperationCanceledException)
        {
            win.Close();
            Busy = false;
        }
        catch (Exception ex)
        {
            Install.Log("Update failed: " + ex.Message);
            win.Close();
            Busy = false;
            var open = MessageBox.Show($"The update couldn't be installed.\n\n{ex.Message}\n\nOpen the download page instead?",
                "LiveWall", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (open == MessageBoxResult.Yes)
                try { Process.Start(new ProcessStartInfo(r.Page) { UseShellExecute = true }); } catch { }
        }
    }

    /// <summary>
    /// Run by a freshly downloaded exe (started with --wait-for &lt;pid&gt;): shows "Updating", waits for the
    /// old copy to close, copies itself over it, then opens the installed copy. Returns the exit code.
    /// </summary>
    public static void FinishInstall(Application app, string[] args)
    {
        var win = new UpdateWindow("Updating LiveWall");
        win.Set("Waiting for LiveWall to close…", null);
        win.Show();
        bool background = args.Contains("--background");
        _ = Task.Run(() =>
        {
            string? error = null;
            try
            {
                WaitForOldCopy(args, 15000);
                if (!Install.CopyToInstallDir()) error = "LiveWall's old copy is still in use, so the update couldn't replace it.";
                else
                {
                    win.Dispatcher.Invoke(() => win.Set("Opening LiveWall…", 100));
                    Process.Start(new ProcessStartInfo(Install.InstalledExe, background ? "--background" : "")
                        { UseShellExecute = true, WorkingDirectory = Install.InstallDir });
                    Thread.Sleep(1200);
                }
            }
            catch (Exception ex) { error = ex.Message; Install.Log("Update install failed: " + ex.Message); }
            app.Dispatcher.Invoke(() =>
            {
                win.Close();
                if (error != null)
                    MessageBox.Show($"The update couldn't be installed.\n\n{error}\n\nRestart your PC, then open LiveWall again. " +
                                    $"If it still won't update, download LiveWall.exe from {ReleasesPage} and run it.",
                        "LiveWall", MessageBoxButton.OK, MessageBoxImage.Warning);
                app.Shutdown(error == null ? 0 : 1);
            });
        });
    }

    static void WaitForOldCopy(string[] args, int timeoutMs)
    {
        int i = Array.IndexOf(args, "--wait-for");
        if (i < 0 || i + 1 >= args.Length || !int.TryParse(args[i + 1], out var pid)) return;
        try
        {
            using var p = Process.GetProcessById(pid);
            p.WaitForExit(timeoutMs);
        }
        catch { } // already gone
        Thread.Sleep(300);
    }
}
