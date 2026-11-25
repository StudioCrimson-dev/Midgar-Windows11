using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace Midgar;

public static class Program
{
    /// <summary>
    /// Only one Midgar may run at a time: two instances sharing a library could garbage-collect
    /// each other's not-yet-saved pictures. A second launch just brings the first window forward.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        Diagnostics.Start();
        WinRT.ComWrappersSupport.InitializeComWrappers();

        var main = AppInstance.FindOrRegisterForKey("StudioCrimson.Midgar.Main");
        if (!main.IsCurrent)
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            // Must not block the STA thread while redirecting.
            Task.Run(() => main.RedirectActivationToAsync(activation).AsTask()).Wait();
            return 0;
        }
        main.Activated += (_, _) => App.Current?.BringToFront();

        try
        {
            Application.Start(p =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                Diagnostics.Log("creating App");
                _ = new App();
            });
        }
        catch (Exception err)
        {
            Diagnostics.Log($"FATAL (Application.Start): {err}");
            throw;
        }
        Diagnostics.Log("exited normally");
        return 0;
    }
}

internal static partial class Native
{
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetForegroundWindow(IntPtr hWnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool ShowWindow(IntPtr hWnd, int nCmdShow);

    public const int SW_RESTORE = 9;
}
