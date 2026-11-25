using Midgar.Core;

namespace Midgar;

/// <summary>
/// A small local log (<c>%LOCALAPPDATA%\Midgar\midgar.log</c>, rewritten on each start) recording
/// start-up steps and any crash, so problems can be diagnosed. It never leaves the PC.
/// </summary>
internal static class Diagnostics
{
    private static readonly object Gate = new();
    private static string LogPath => Path.Combine(AppPaths.DataDir, "midgar.log");

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(LogPath, $"Midgar {typeof(Diagnostics).Assembly.GetName().Version} — {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}" +
                                       $"Windows {Environment.OSVersion.Version}, .NET {Environment.Version}{Environment.NewLine}");
        }
        catch (Exception err) when (err is IOException or UnauthorizedAccessException) { }
        AppDomain.CurrentDomain.UnhandledException += (s, e) => Log($"FATAL (domain): {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (s, e) => { Log($"Unobserved task exception: {e.Exception}"); e.SetObserved(); };
    }

    public static void Log(string message)
    {
        try
        {
            lock (Gate) File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch (Exception err) when (err is IOException or UnauthorizedAccessException) { }
    }
}
