using System;
using System.Diagnostics;
using System.IO;

namespace FModel.Framework;

/// <summary>
/// Where Flora keeps its own files. Settings live under the user's home folder so they survive
/// reinstalls, roaming-profile changes and app-data cleanup.
/// </summary>
public static class FloraPaths
{
    public static string Root { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".tarek", "Flora");

    /// <summary>Pre-4.4 location. Only used to migrate existing settings once.</summary>
    public static string LegacyRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FModel");

    public static string SettingsFile
    {
        get
        {
#if DEBUG
            return Path.Combine(Root, "AppSettings_Debug.json");
#else
            return Path.Combine(Root, "AppSettings.json");
#endif
        }
    }

    public static string Logs => Path.Combine(Root, "Logs");
    public static string DockLayout => Path.Combine(Root, "DockLayout.xml");
    public static string WebView2 => Path.Combine(Root, "WebView2");
    public static string AgentSessions => Path.Combine(Root, "Agent", "Sessions");

    public static void EnsureDirectory() => Directory.CreateDirectory(Root);

    /// <summary>Copies settings from the old %AppData%\FModel folder without overwriting anything newer.</summary>
    public static void MigrateLegacy()
    {
        try
        {
            EnsureDirectory();
            CopyFile(Path.Combine(LegacyRoot,
#if DEBUG
                "AppSettings_Debug.json"
#else
                "AppSettings.json"
#endif
            ), SettingsFile);

            CopyFile(Path.Combine(LegacyRoot, "DockLayout.xml"), DockLayout);

            var legacySessions = Path.Combine(LegacyRoot, "Agent", "Sessions");
            if (!Directory.Exists(legacySessions))
                return;

            foreach (var file in Directory.EnumerateFiles(legacySessions, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(legacySessions, file);
                var target = Path.Combine(AgentSessions, relative);
                CopyFile(file, target);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Could not migrate Flora settings from {LegacyRoot}: {ex.Message}");
        }
    }

    private static void CopyFile(string source, string target)
    {
        if (!File.Exists(source) || File.Exists(target))
            return;

        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        File.Copy(source, target);
    }
}
