using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using Microsoft.Win32;

namespace LiveWall;

/// <summary>
/// LiveWall installs itself: run LiveWall.exe from anywhere and it copies itself to
/// %LocalAppData%\Programs\LiveWall, adds Desktop and Start menu shortcuts and an
/// entry in Settings › Apps › Installed apps, then opens the installed copy.
/// No admin rights needed, and updates can replace it without a UAC prompt.
/// </summary>
public static class Install
{
    public const string AppName = "LiveWall";
    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", AppName);
    public static string InstalledExe => Path.Combine(InstallDir, "LiveWall.exe");
    public static string CurrentExe => Environment.ProcessPath ?? InstalledExe;
    static string DesktopLnk => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "LiveWall.lnk");
    static string StartLnk => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "LiveWall.lnk");
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\LiveWall";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool IsInstalledCopy =>
        string.Equals(Path.GetFullPath(CurrentExe), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Copies this exe into the install folder (closing any other LiveWall first) and adds the
    /// shortcuts and Installed apps entry. Returns false if the copy couldn't be made.
    /// </summary>
    public static bool CopyToInstallDir()
    {
        try
        {
            CloseOtherCopies();
            Directory.CreateDirectory(InstallDir);
            // The old copy can take a moment to let go of its file.
            for (int i = 0; ; i++)
            {
                try { File.Copy(CurrentExe, InstalledExe, true); break; }
                catch (IOException) when (i < 30) { Thread.Sleep(500); }
            }
            Integrate();
            return true;
        }
        catch (Exception ex)
        {
            Log("Install failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>Shortcuts, Installed apps entry, and the start-with-Windows entry pointing at the installed exe.</summary>
    public static void Integrate()
    {
        MakeShortcut(DesktopLnk, InstalledExe);
        MakeShortcut(StartLnk, InstalledExe);
        WriteUninstallEntry();
        try
        {
            // Point "Start with Windows" at the installed copy if an older portable copy had set it.
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (k?.GetValue("LiveWall") != null) k.SetValue("LiveWall", $"\"{InstalledExe}\" --background");
        }
        catch { }
    }

    /// <summary>Keeps the version shown in Installed apps current (cheap; run on every start of the installed copy).</summary>
    public static void WriteUninstallEntry()
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
            k.SetValue("DisplayName", AppName);
            k.SetValue("DisplayVersion", Updater.CurrentText);
            k.SetValue("Publisher", AppName);
            k.SetValue("DisplayIcon", InstalledExe + ",0");
            k.SetValue("InstallLocation", InstallDir);
            k.SetValue("UninstallString", $"\"{InstalledExe}\" --uninstall");
            k.SetValue("QuietUninstallString", $"\"{InstalledExe}\" --uninstall --quiet");
            k.SetValue("URLInfoAbout", Updater.ReleasesPage);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            try
            {
                var kb = new FileInfo(InstalledExe).Length / 1024;
                k.SetValue("EstimatedSize", (int)kb, RegistryValueKind.DWord);
            }
            catch { }
        }
        catch (Exception ex) { Log("Couldn't write the Installed apps entry: " + ex.Message); }
    }

    /// <summary>
    /// Run from somewhere other than the install folder: install, then open the installed copy
    /// with the same arguments. Returns false to run in place if installing failed.
    /// </summary>
    public static bool TryInstallAndRelaunch(string[] args)
    {
        if (!CopyToInstallDir()) return false;
        try
        {
            var pass = string.Join(" ", args.Where(a => a != "--install").Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
            Process.Start(new ProcessStartInfo(InstalledExe, pass) { UseShellExecute = true, WorkingDirectory = InstallDir });
            return true;
        }
        catch (Exception ex)
        {
            Log("Couldn't open the installed copy: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Settings › Apps › Installed apps › Uninstall (or LiveWall.exe --uninstall [--quiet]).
    /// Removes the program, shortcuts and registry entries. Asks whether to keep your library unless quiet.
    /// </summary>
    public static int Uninstall(bool quiet)
    {
        bool deleteData = false;
        if (!quiet)
        {
            var a = MessageBox.Show("Uninstall LiveWall?\n\nYour wallpaper goes back to a plain Windows wallpaper.",
                "Uninstall LiveWall", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.OK);
            if (a != MessageBoxResult.OK) return 1;
            deleteData = MessageBox.Show($"Also delete your wallpaper library and settings?\n\n{AppSettings.DataDir}\n\nChoose No to keep them in case you reinstall.",
                "Uninstall LiveWall", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;
        }
        CloseOtherCopies();
        try { File.Delete(DesktopLnk); } catch { }
        try { File.Delete(StartLnk); } catch { }
        try { Registry.CurrentUser.OpenSubKey(RunKey, true)?.DeleteValue("LiveWall", false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        if (deleteData) try { Directory.Delete(AppSettings.DataDir, true); } catch { }

        // We can't delete our own exe while running: a hidden cmd waits for us to exit, then removes the folder.
        try
        {
            var dirs = $"\"{InstallDir}\"";
            Process.Start(new ProcessStartInfo("cmd.exe",
                $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q {dirs}")
            { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = Path.GetTempPath() });
        }
        catch { }
        if (!quiet) MessageBox.Show("LiveWall has been uninstalled.", "Uninstall LiveWall", MessageBoxButton.OK, MessageBoxImage.Information);
        return 0;
    }

    /// <summary>Closes every other running LiveWall (not this process) and waits for them to go.</summary>
    public static void CloseOtherCopies()
    {
        int me = Environment.ProcessId;
        foreach (var p in Process.GetProcessesByName("LiveWall"))
        {
            using (p)
            {
                if (p.Id == me) continue;
                try
                {
                    if (p.HasExited) continue;
                    // Ask nicely first (the tray copy listens for this), then make sure.
                    SingleInstance.SignalQuit();
                    if (!p.WaitForExit(4000)) { p.Kill(); p.WaitForExit(5000); }
                }
                catch (Exception ex) { Log($"Couldn't close the other copy {p.Id}: {ex.Message}"); }
            }
        }
    }

    static void MakeShortcut(string path, string exe)
    {
        try
        {
            var t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return;
            dynamic ws = Activator.CreateInstance(t)!;
            dynamic sc = ws.CreateShortcut(path);
            sc.TargetPath = exe;
            sc.WorkingDirectory = Path.GetDirectoryName(exe);
            sc.IconLocation = exe + ",0";
            sc.Description = "LiveWall wallpaper manager";
            sc.Save();
        }
        catch (Exception ex) { Log("Shortcut failed: " + ex.Message); }
    }

    public static void Log(string msg)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            File.AppendAllText(Path.Combine(AppSettings.DataDir, "install-log.txt"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}\n");
        }
        catch { }
    }
}
