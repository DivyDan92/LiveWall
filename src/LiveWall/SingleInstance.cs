using System;
using System.Threading;
using System.Windows;

namespace LiveWall;

/// <summary>
/// Keeps one LiveWall running per user session. Opening LiveWall again (shortcut, Start menu)
/// just brings the running copy's window forward. The installer and updater can also ask the
/// running copy to quit cleanly so its live wallpaper is taken down properly.
/// </summary>
public static class SingleInstance
{
    const string MutexName = @"Local\LiveWall.Instance";
    const string ShowName = @"Local\LiveWall.Show";
    const string QuitName = @"Local\LiveWall.Quit";
    static Mutex? _mutex;

    /// <summary>True if this is the only copy. Otherwise the running copy is told to show itself.</summary>
    public static bool Claim()
    {
        _mutex = new Mutex(true, MutexName, out bool created);
        if (created) return true;
        try { if (EventWaitHandle.TryOpenExisting(ShowName, out var ev)) using (ev) ev.Set(); } catch { }
        _mutex.Dispose();
        _mutex = null;
        return false;
    }

    /// <summary>Listens for "show" and "quit" signals from other copies.</summary>
    public static void Listen(Action show, Action quit)
    {
        var showEv = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
        var quitEv = new EventWaitHandle(false, EventResetMode.AutoReset, QuitName);
        var t = new Thread(() =>
        {
            var handles = new WaitHandle[] { showEv, quitEv };
            while (true)
            {
                int i = WaitHandle.WaitAny(handles);
                var d = Application.Current?.Dispatcher;
                if (d == null) return;
                if (i == 0) d.BeginInvoke(show);
                else { d.BeginInvoke(quit); return; }
            }
        }) { IsBackground = true, Name = "LiveWall signals" };
        t.Start();
    }

    public static void SignalQuit()
    {
        try { if (EventWaitHandle.TryOpenExisting(QuitName, out var ev)) using (ev) ev.Set(); } catch { }
    }

    public static void Release()
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        _mutex?.Dispose();
        _mutex = null;
    }
}
