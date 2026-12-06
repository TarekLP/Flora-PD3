using System;
using System.Collections.Generic;
using System.IO;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.GameTypes.AshEchoes.FileProvider;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.Core.Serialization;
using CUE4Parse.UE4.Versions;
using CUE4Parse.Utils;
using FModel.Settings;

namespace FModel.Framework;

/// <summary>
/// Builds the CUE4Parse provider for a game from its <see cref="DirectorySettings"/>.
/// Shared by the main explorer and by extra games mounted as Pak Packer sources.
/// </summary>
public static class GameProviderFactory
{
    public static AbstractVfsFileProvider Create(DirectorySettings settings)
    {
        var gameDirectory = settings.GameDirectory;
        var versionContainer = new VersionContainer(
            game: settings.UeVersion, platform: settings.TexturePlatform,
            customVersions: new FCustomVersionContainer(settings.Versioning.CustomVersions),
            optionOverrides: settings.Versioning.Options,
            mapStructTypesOverrides: settings.Versioning.MapStructTypes);
        var pathComparer = StringComparer.OrdinalIgnoreCase;

        switch (gameDirectory)
        {
            case Constants._FN_LIVE_TRIGGER:
                return new StreamedFileProvider("FortniteLive", versionContainer, pathComparer);
            case Constants._VAL_LIVE_TRIGGER:
                return new StreamedFileProvider("ValorantLive", versionContainer, pathComparer);
            default:
            {
                var project = gameDirectory.SubstringBeforeLast(gameDirectory.Contains("eFootball") ? "\\pak" : "\\Content").SubstringAfterLast("\\");
                return project switch
                {
                    "StateOfDecay2" => new DefaultFileProvider(new DirectoryInfo(gameDirectory),
                    [
                        new(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "\\StateOfDecay2\\Saved\\Paks"),
                        new(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "\\StateOfDecay2\\Saved\\DisabledPaks")
                    ], SearchOption.AllDirectories, versionContainer, pathComparer),
                    "eFootball" => new DefaultFileProvider(new DirectoryInfo(gameDirectory),
                    [
                        new(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData) + "\\KONAMI\\eFootball\\ST\\Download")
                    ], SearchOption.AllDirectories, versionContainer, pathComparer),
                    _ when versionContainer.Game is EGame.GAME_AshEchoes => new AEDefaultFileProvider(gameDirectory, SearchOption.AllDirectories, versionContainer, pathComparer),
                    _ when versionContainer.Game is EGame.GAME_BlackStigma => new DefaultFileProvider(gameDirectory, SearchOption.AllDirectories, versionContainer, StringComparer.Ordinal),
                    _ => new DefaultFileProvider(gameDirectory, SearchOption.AllDirectories, versionContainer, pathComparer)
                };
            }
        }
    }

    /// <summary>
    /// Creates a provider, mounts its archives and loads the ini configs. Streamed live games
    /// (Fortnite/VALORANT [LIVE]) need the app's network setup and are not supported here.
    /// </summary>
    public static AbstractVfsFileProvider CreateMounted(DirectorySettings settings)
    {
        if (settings.GameDirectory is Constants._FN_LIVE_TRIGGER or Constants._VAL_LIVE_TRIGGER)
            throw new NotSupportedException("Live-streamed games cannot be added as pack sources.");

        var provider = Create(settings);
        provider.ReadScriptData = UserSettings.Default.ReadScriptData;
        provider.ReadShaderMaps = UserSettings.Default.ReadShaderMaps;
        provider.ReadNaniteData = true;
        provider.Initialize();
        provider.SubmitKeys(GetAesKeys(settings));
        provider.PostMount();
        return provider;
    }

    public static IEnumerable<KeyValuePair<FGuid, FAesKey>> GetAesKeys(DirectorySettings settings)
    {
        var keys = new List<KeyValuePair<FGuid, FAesKey>>();
        var aes = settings.AesKeys;
        if (aes == null)
            return keys;

        if (!string.IsNullOrWhiteSpace(aes.MainKey) && TryParseKey(Helper.FixKey(aes.MainKey), out var main))
        {
            keys.Add(new KeyValuePair<FGuid, FAesKey>(Constants.ZERO_GUID, main));
        }

        if (aes.DynamicKeys == null)
            return keys;

        foreach (var dynamicKey in aes.DynamicKeys)
        {
            if (string.IsNullOrWhiteSpace(dynamicKey.Key) || !TryParseKey(Helper.FixKey(dynamicKey.Key), out var key))
                continue;

            var guid = Constants.ZERO_GUID;
            if (!string.IsNullOrWhiteSpace(dynamicKey.Guid) && Guid.TryParse(dynamicKey.Guid, out var parsedGuid))
                guid = new FGuid(parsedGuid.ToString("N"));

            keys.Add(new KeyValuePair<FGuid, FAesKey>(guid, key));
        }

        return keys;
    }

    private static bool TryParseKey(string key, out FAesKey aesKey)
    {
        try
        {
            aesKey = new FAesKey(key);
            return true;
        }
        catch (ArgumentException)
        {
            aesKey = null;
            return false;
        }
    }
}
