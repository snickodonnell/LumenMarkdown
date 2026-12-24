using System.IO;
using System.Text.Json;

namespace LumenMarkdown;

internal static class Settings
{
    private static string PathName => Path.Combine(AppDataPaths.DirectoryPath, "theme.txt");
    private static string SessionPath => Path.Combine(AppDataPaths.DirectoryPath, "session.json");
    public static bool LoadDarkMode()
    {
        try { return File.Exists(PathName) ? File.ReadAllText(PathName).Trim() == "dark" : IsSystemDark(); }
        catch { return IsSystemDark(); }
    }
    public static void SaveDarkMode(bool dark)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(PathName)!); File.WriteAllText(PathName, dark ? "dark" : "light"); } catch { }
    }
    public static SessionState? LoadSession()
    {
        try
        {
            if (!File.Exists(SessionPath)) return null;
            var state = JsonSerializer.Deserialize<SessionState>(File.ReadAllText(SessionPath));
            // JSON deserialization drops the case-insensitive comparer that Windows paths need.
            if (state is not null) state.Positions = new Dictionary<string, ReadingPosition>(state.Positions ?? [], StringComparer.OrdinalIgnoreCase);
            return state;
        }
        catch { return null; }
    }

    public static void SaveSession(SessionState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SessionPath)!);
            File.WriteAllText(SessionPath, JsonSerializer.Serialize(state));
        }
        catch { }
    }
    private static bool IsSystemDark()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch { return false; }
    }
}

internal sealed class SessionState
{
    public string[] Paths { get; set; } = [];
    public string? ActivePath { get; set; }
    public Dictionary<string, ReadingPosition> Positions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Left, top, right and bottom of the unmaximized window in physical pixels, which mean the same at any display scale.</summary>
    public int[]? Bounds { get; set; }
    public bool Maximized { get; set; }
    public double Zoom { get; set; } = 1;
}
