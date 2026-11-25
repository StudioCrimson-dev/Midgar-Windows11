namespace Midgar.Core;

/// <summary>Where Midgar keeps things on this machine. Everything is local to the Windows user account.</summary>
public static class AppPaths
{
    /// <summary><c>%MIDGAR_DATA_DIR%</c> if set, else <c>%LOCALAPPDATA%\Midgar</c>.</summary>
    public static string DataDir
    {
        get
        {
            var overrideDir = Environment.GetEnvironmentVariable("MIDGAR_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(overrideDir)) return Environment.ExpandEnvironmentVariables(overrideDir);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return System.IO.Path.Combine(local, "Midgar");
        }
    }

    public static string LibraryPath => System.IO.Path.Combine(DataDir, "library.db");
    public static string SnapshotDir => System.IO.Path.Combine(DataDir, "snapshots");
    public static string SafetyDir => System.IO.Path.Combine(DataDir, "safety");
}
