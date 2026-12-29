using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.GameTypes.AshEchoes.FileProvider;
using CUE4Parse.MappingsProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using CUE4Parse.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Flora.Core.Profiles;

public sealed class ProfileException : Exception
{
    public ProfileException(string message) : base(message) { }
    public ProfileException(string message, Exception inner) : base(message, inner) { }
}

public static class ProfileResolver
{
    public static string ResolveProfilesDirectory(string? flagValue)
    {
        if (!string.IsNullOrWhiteSpace(flagValue))
            return Path.GetFullPath(flagValue);

        var env = Environment.GetEnvironmentVariable("FLORA_PROFILES");
        if (!string.IsNullOrWhiteSpace(env))
            return Path.GetFullPath(env);

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".tarek", "Flora", "profiles");
    }

    public static string ResolveProfileFile(string name, string? profilesDirectoryFlag)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ProfileException("A profile name is required (use --profile <NAME>).");
        if (name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || name.Contains("..", StringComparison.Ordinal))
            throw new ProfileException($"Profile name must not contain directory separators: '{name}'.");

        var directory = ResolveProfilesDirectory(profilesDirectoryFlag);
        if (!Directory.Exists(directory))
            throw new ProfileException($"Profiles directory does not exist: {directory}");

        var wanted = name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? name : name + ".json";
        var matches = Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            .Where(p => string.Equals(Path.GetFileName(p), wanted, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 0)
            throw new ProfileException($"Profile '{name}' was not found in {directory}.");
        if (matches.Count > 1)
            throw new ProfileException($"Profile '{name}' is ambiguous in {directory}: {string.Join(", ", matches.Select(Path.GetFileName))}");
        return matches[0];
    }

    public static IReadOnlyList<(string Name, string FilePath)> ListProfiles(string? profilesDirectoryFlag)
    {
        var directory = ResolveProfilesDirectory(profilesDirectoryFlag);
        if (!Directory.Exists(directory))
            return Array.Empty<(string, string)>();
        return Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            .Select(p => (Path.GetFileNameWithoutExtension(p), Path.GetFullPath(p)))
            .OrderBy(p => p.Item1, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static FloraProfile Load(string name, string? profilesDirectoryFlag, bool strict = true)
    {
        var file = ResolveProfileFile(name, profilesDirectoryFlag);
        return LoadFile(file, Path.GetFileNameWithoutExtension(file), strict);
    }

    public static FloraProfile LoadFile(string filePath, string name, bool strict = true)
    {
        var fullPath = Path.GetFullPath(filePath);
        var directory = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();

        FloraProfileJson? json;
        try
        {
            json = JsonConvert.DeserializeObject<FloraProfileJson>(File.ReadAllText(fullPath));
        }
        catch (JsonException e)
        {
            throw new ProfileException($"Profile '{name}' is not valid JSON: {e.Message}", e);
        }

        if (json == null)
            throw new ProfileException($"Profile '{name}' is empty: {fullPath}");

        if (json.Extra != null)
        {
            var unknown = json.Extra.Keys.Where(k => !string.Equals(k, "$schema", StringComparison.OrdinalIgnoreCase)).ToList();
            if (unknown.Count > 0)
                throw new ProfileException($"Profile '{name}' has unknown field(s): {string.Join(", ", unknown)}");
        }

        if (string.IsNullOrWhiteSpace(json.GameDirectory))
            throw new ProfileException($"Profile '{name}' is missing 'gameDirectory'.");

        var resolvedGameDir = ResolvePath(directory, json.GameDirectory!);
        if (!Directory.Exists(resolvedGameDir))
            throw new ProfileException($"Profile '{name}' gameDirectory does not exist: {resolvedGameDir}");

        if (string.IsNullOrWhiteSpace(json.UeVersion) ||
            !Enum.TryParse<EGame>(json.UeVersion, true, out var ueVersion) ||
            !Enum.IsDefined(typeof(EGame), ueVersion))
            throw new ProfileException($"Profile '{name}' has an invalid 'ueVersion': '{json.UeVersion}'.");

        var texturePlatform = ETexturePlatform.DesktopMobile;
        if (!string.IsNullOrWhiteSpace(json.TexturePlatform) &&
            !Enum.TryParse(json.TexturePlatform, true, out texturePlatform))
            throw new ProfileException($"Profile '{name}' has an invalid 'texturePlatform': '{json.TexturePlatform}'.");

        if (!Enum.IsDefined(typeof(ETexturePlatform), texturePlatform))
            throw new ProfileException($"Profile '{name}' has an invalid 'texturePlatform': '{json.TexturePlatform}'.");

        var usmap = ResolveOptionalFile(ResolvePath(directory, json.Usmap), name, "usmap");
        var jmap = ResolveOptionalFile(ResolvePath(directory, json.Jmap), name, "jmap");

        if (jmap != null && !FileJmapTypeMappingsProvider.IsJmapFile(jmap))
            throw new ProfileException($"Profile '{name}' jmap must end in .jmap or .jmap.gz: {jmap}");
        if (usmap != null && !FileJmapTypeMappingsProvider.IsJmapFile(usmap) && !usmap.EndsWith(".usmap", StringComparison.OrdinalIgnoreCase))
            throw new ProfileException($"Profile '{name}' usmap must end in .usmap or .jmap: {usmap}");

        ValidateAesKeys(name, json.AesKeys);

        return new FloraProfile
        {
            Name = name,
            FilePath = fullPath,
            ProfileDirectory = directory,
            GameDirectory = resolvedGameDir,
            UeVersion = ueVersion,
            TexturePlatform = texturePlatform,
            UsmapPath = usmap,
            JmapPath = jmap,
            AesKeys = json.AesKeys,
        };
    }

    private static void ValidateAesKeys(string name, ProfileAesKeys? keys)
    {
        if (keys == null) return;
        if (!string.IsNullOrWhiteSpace(keys.Main))
            ValidateKey(name, "aesKeys.main", keys.Main!);
        if (keys.Dynamic != null)
        {
            foreach (var kv in keys.Dynamic)
            {
                if (string.IsNullOrWhiteSpace(kv.Key))
                    throw new ProfileException($"Profile '{name}' has an empty GUID in aesKeys.dynamic.");
                if (!Guid.TryParse(kv.Key, out _) && !IsZeroGuid(kv.Key))
                    throw new ProfileException($"Profile '{name}' has an invalid GUID in aesKeys.dynamic: '{kv.Key}'.");
                ValidateKey(name, $"aesKeys.dynamic[{kv.Key}]", kv.Value);
            }
        }
    }

    private static bool IsZeroGuid(string value) => value.All(c => c == '0' || c == '-');

    private static void ValidateKey(string name, string field, string value)
    {
        var key = value.Trim();
        if (key.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) key = key[2..];
        if (key.Length != 64 || !key.All(Uri.IsHexDigit))
            throw new ProfileException($"Profile '{name}' {field} must be 64 hex characters (optional 0x prefix).");
    }

    public static EGame ParseUeVersion(string value)
    {
        if (!Enum.TryParse<EGame>(value, true, out var parsed) || !Enum.IsDefined(typeof(EGame), parsed))
            throw new ProfileException($"Invalid UE version '{value}'.");
        return parsed;
    }

    public static ETexturePlatform ParseTexturePlatform(string value)
    {
        if (!Enum.TryParse<ETexturePlatform>(value, true, out var parsed) || !Enum.IsDefined(typeof(ETexturePlatform), parsed))
            throw new ProfileException($"Invalid texture platform '{value}'.");
        return parsed;
    }

    public static string? ResolveOptionalFile(string? path, string profileName, string field)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        if (!File.Exists(path))
            throw new ProfileException($"Profile '{profileName}' {field} file does not exist: {path}");
        return path;
    }

    private static string? ResolvePath(string baseDirectory, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(baseDirectory, path));
    }

    public static string FixKey(string key)
    {
        var trimmed = key.Trim();
        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[2..];
        return "0x" + trimmed.ToUpperInvariant();
    }

    public static IReadOnlyList<KeyValuePair<FGuid, FAesKey>> GetAesKeys(FloraProfile profile)
    {
        var keys = new List<KeyValuePair<FGuid, FAesKey>>();
        var aes = profile.AesKeys;
        if (aes == null) return keys;

        if (!string.IsNullOrWhiteSpace(aes.Main))
            keys.Add(new KeyValuePair<FGuid, FAesKey>(new FGuid(0u), new FAesKey(FixKey(aes.Main))));

        foreach (var dynamic in aes.DynamicEntries())
        {
            if (string.IsNullOrWhiteSpace(dynamic.Key)) continue;
            var guid = new FGuid(0u);
            if (!string.IsNullOrWhiteSpace(dynamic.Guid) && Guid.TryParse(dynamic.Guid, out var parsed))
                guid = new FGuid(parsed.ToString("N"));
            keys.Add(new KeyValuePair<FGuid, FAesKey>(guid, new FAesKey(FixKey(dynamic.Key!))));
        }

        return keys;
    }

    public static AbstractTypeMappingsProvider LoadMappingsProvider(string path) =>
        FileJmapTypeMappingsProvider.IsJmapFile(path)
            ? new FileJmapTypeMappingsProvider(path)
            : new FileUsmapTypeMappingsProvider(path);
}
