using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using FModel.Settings;

namespace FModel.Framework;

/// <summary>
/// Tracks which archives are original game files. Once a profile marks at least one archive as a game file pak,
/// unmarked archives (mods) are hidden and skipped when the provider scans the game directory on startup.
/// </summary>
public static class GameFilePaks
{
    private static readonly Regex VisibleArchive = new(@"^(?!global|pakchunk.+(optional|ondemand)\-).+(pak|utoc)$", // should be universal
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly string[] ArchiveExtensions = [".utoc", ".ucas", ".pak"];

    public static bool IsVisibleArchive(string name) => VisibleArchive.IsMatch(name);

    /// <summary>Stable key for an archive: its path relative to the game directory without the archive extension.</summary>
    public static string GetArchiveKey(string gameDirectory, string archivePath)
    {
        if (string.IsNullOrWhiteSpace(archivePath))
            return string.Empty;

        var path = archivePath.Replace('\\', '/');
        var key = path;
        if (!string.IsNullOrWhiteSpace(gameDirectory))
        {
            var root = gameDirectory.Replace('\\', '/').TrimEnd('/') + "/";
            if (path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                key = path[root.Length..];
        }

        foreach (var extension in ArchiveExtensions)
        {
            if (key.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                key = key[..^extension.Length];
                break;
            }
        }

        return key;
    }

    public static bool HasMarks(DirectorySettings settings) => settings?.GameFilePaks is { Count: > 0 };

    public static bool IsMarked(DirectorySettings settings, string archiveKey)
    {
        if (settings?.GameFilePaks == null || string.IsNullOrEmpty(archiveKey))
            return false;

        return settings.GameFilePaks.Any(pak => string.Equals(pak, archiveKey, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Whether the provider should register this archive. Hidden container archives (global, optional chunks)
    /// are always loaded; while the profile has marks, only marked archives (or everything when showing modded paks) are loaded.
    /// </summary>
    public static bool ShouldLoad(DirectorySettings settings, string archivePath)
    {
        if (settings == null)
            return true;
        if (!IsVisibleArchive(Path.GetFileName(archivePath)))
            return true;
        if (settings.ShowModdedPaks || !HasMarks(settings))
            return true;

        return IsMarked(settings, GetArchiveKey(settings.GameDirectory, archivePath));
    }

    public static void SetMarked(DirectorySettings settings, IEnumerable<string> archiveKeys, bool marked)
    {
        if (settings == null)
            return;

        var marks = new List<string>(settings.GameFilePaks ?? []);
        foreach (var key in archiveKeys)
        {
            if (string.IsNullOrWhiteSpace(key))
                continue;

            marks.RemoveAll(pak => string.Equals(pak, key, StringComparison.OrdinalIgnoreCase));
            if (marked)
                marks.Add(key);
        }

        settings.GameFilePaks = marks
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(pak => pak, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
