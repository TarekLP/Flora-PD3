using System;
using System.Collections.Generic;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Versions;
using FModel.Framework;
using FModel.ViewModels.ApiEndpoints.Models;
using Newtonsoft.Json;

namespace FModel.Settings;

public class DirectorySettings : ViewModel, ICloneable
{
    public static DirectorySettings Default(
        string gameName, string gameDir, bool manual = false, EGame ue = EGame.GAME_UE4_LATEST, string aes = "")
    {
        UserSettings.Default.PerDirectory.TryGetValue(gameDir, out var old);
        return new DirectorySettings
        {
            GameName = gameName,
            GameDirectory = gameDir,
            IsManual = manual,
            UeVersion = old?.UeVersion ?? ue,
            TexturePlatform = old?.TexturePlatform ?? ETexturePlatform.DesktopMobile,
            Versioning = old?.Versioning ?? new VersioningSettings(),
            Endpoints = old?.Endpoints ?? EndpointSettings.Default(gameName),
            Directories = old?.Directories ?? CustomDirectory.Default(gameName),
            AesKeys = old?.AesKeys ?? new AesResponse { MainKey = aes, DynamicKeys = null },
            LastAesReload = old?.LastAesReload ?? DateTime.Today.AddDays(-1),
            CriwareDecryptionKey = old?.CriwareDecryptionKey ?? 0,
            GameFilePaks = old?.GameFilePaks ?? new List<string>(),
            ShowModdedPaks = old?.ShowModdedPaks ?? false
        };
    }

    private string _gameName;
    public string GameName
    {
        get => _gameName;
        set => SetProperty(ref _gameName, value);
    }

    private string _gameDirectory;
    public string GameDirectory
    {
        get => _gameDirectory;
        set => SetProperty(ref _gameDirectory, value);
    }

    private bool _isManual;
    public bool IsManual
    {
        get => _isManual;
        set => SetProperty(ref _isManual, value);
    }

    private EGame _ueVersion;
    public EGame UeVersion
    {
        get => _ueVersion;
        set => SetProperty(ref _ueVersion, value);
    }

    private ETexturePlatform _texturePlatform;
    public ETexturePlatform TexturePlatform
    {
        get => _texturePlatform;
        set => SetProperty(ref _texturePlatform, value);
    }

    private VersioningSettings _versioning;
    public VersioningSettings Versioning
    {
        get => _versioning;
        set => SetProperty(ref _versioning, value);
    }

    private EndpointSettings[] _endpoints;
    public EndpointSettings[] Endpoints
    {
        get => _endpoints;
        set => SetProperty(ref _endpoints, value);
    }

    private IList<CustomDirectory> _directories;
    public IList<CustomDirectory> Directories
    {
        get => _directories;
        set => SetProperty(ref _directories, value);
    }

    private AesResponse _aesKeys;
    public AesResponse AesKeys
    {
        get => _aesKeys;
        set => SetProperty(ref _aesKeys, value);
    }

    private DateTime _lastAesReload;
    public DateTime LastAesReload
    {
        get => _lastAesReload;
        set => SetProperty(ref _lastAesReload, value);
    }

    private ulong _criwareDecryptionKey;
    public ulong CriwareDecryptionKey
    {
        get => _criwareDecryptionKey;
        set => SetProperty(ref _criwareDecryptionKey, value);
    }

    private IList<string> _gameFilePaks = new List<string>();
    /// <summary>Archives marked as original game files, stored relative to the game directory.</summary>
    public IList<string> GameFilePaks
    {
        get => _gameFilePaks;
        set => SetProperty(ref _gameFilePaks, value ?? new List<string>());
    }

    private bool _showModdedPaks;
    /// <summary>Also show and mount unmarked (modded) archives while game file paks are configured.</summary>
    public bool ShowModdedPaks
    {
        get => _showModdedPaks;
        set => SetProperty(ref _showModdedPaks, value);
    }

    private bool Equals(DirectorySettings other)
    {
        return GameDirectory == other.GameDirectory && UeVersion == other.UeVersion;
    }

    public override bool Equals(object obj)
    {
        return obj is DirectorySettings other && Equals(other);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(GameDirectory, (int) UeVersion);
    }

    public override string ToString()
    {
        return GameName;
    }

    public object Clone()
    {
        return DeepClone();
    }

    /// <summary>Copies every nested setting so a profile can be edited without touching the original.</summary>
    public DirectorySettings DeepClone()
    {
        return JsonConvert.DeserializeObject<DirectorySettings>(JsonConvert.SerializeObject(this));
    }
}
