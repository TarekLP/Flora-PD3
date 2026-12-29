using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Flora.Core.Profiles;

/// <summary>One AES key entry of a profile (GUID is the map key in the JSON schema).</summary>
public sealed class ProfileAesKey
{
    public string? Guid { get; set; }
    public string? Key { get; set; }
}

/// <summary>Profile AES schema: <c>{ "main": "0x...", "dynamic": { "guid": "0x..." } }</c>.</summary>
public sealed class ProfileAesKeys
{
    [JsonProperty("main")]
    public string? Main { get; set; }

    [JsonProperty("dynamic")]
    public Dictionary<string, string>? Dynamic { get; set; }

    public IEnumerable<ProfileAesKey> DynamicEntries() =>
        Dynamic == null
            ? Enumerable.Empty<ProfileAesKey>()
            : Dynamic.Select(kv => new ProfileAesKey { Guid = kv.Key, Key = kv.Value });
}

/// <summary>Raw profile JSON shape (the only fields the CLI understands).</summary>
public sealed class FloraProfileJson
{
    public string? GameDirectory { get; set; }
    public string? UeVersion { get; set; }
    public string? TexturePlatform { get; set; }
    public string? Usmap { get; set; }
    public string? Jmap { get; set; }
    public ProfileAesKeys? AesKeys { get; set; }

    [JsonExtensionData]
    public IDictionary<string, JToken>? Extra { get; set; }
}

/// <summary>A validated, resolved profile.</summary>
public sealed class FloraProfile
{
    public required string Name { get; init; }
    public required string FilePath { get; init; }
    public required string ProfileDirectory { get; init; }
    public required string GameDirectory { get; init; }
    public required EGame UeVersion { get; init; }
    public required ETexturePlatform TexturePlatform { get; init; }
    public string? UsmapPath { get; init; }
    public string? JmapPath { get; init; }
    public ProfileAesKeys? AesKeys { get; init; }

    /// <summary>Property mappings file: usmap wins, otherwise jmap.</summary>
    public string? MappingsPath => UsmapPath ?? JmapPath;

    /// <summary>Returns a copy with command-line overrides applied.</summary>
    public FloraProfile WithOverrides(string? gameDirectory, EGame? ueVersion, ETexturePlatform? texturePlatform, string? usmap, string? jmap)
    {
        return new FloraProfile
        {
            Name = Name,
            FilePath = FilePath,
            ProfileDirectory = ProfileDirectory,
            GameDirectory = gameDirectory ?? GameDirectory,
            UeVersion = ueVersion ?? UeVersion,
            TexturePlatform = texturePlatform ?? TexturePlatform,
            UsmapPath = usmap ?? UsmapPath,
            JmapPath = jmap ?? JmapPath,
            AesKeys = AesKeys,
        };
    }

    public object ToDisplayObject(bool includeSecrets = false) => new
    {
        name = Name,
        file = FilePath,
        gameDirectory = GameDirectory,
        ueVersion = UeVersion.ToString(),
        texturePlatform = TexturePlatform.ToString(),
        usmap = UsmapPath,
        jmap = JmapPath,
        aesKeys = AesKeys == null ? null : new
        {
            main = RedactOrShow(AesKeys.Main, includeSecrets),
            dynamic = AesKeys.Dynamic?.ToDictionary(
                kv => kv.Key,
                kv => RedactOrShow(kv.Value, includeSecrets)),
        },
    };

    private static string? RedactOrShow(string? value, bool show)
    {
        if (string.IsNullOrEmpty(value) || show) return value;
        return value.Length <= 8 ? new string('*', value.Length) : value[..4] + new string('*', value.Length - 8) + value[^4..];
    }
}
