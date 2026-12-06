using System;
using FModel.Framework;
using Newtonsoft.Json;

namespace FModel.Settings;

/// <summary>
/// A named set of per-game settings (directory, UE version, AES keys, mappings, custom directories...).
/// Profiles are independent of the install path, so a game can be moved or reinstalled without losing them.
/// </summary>
public sealed class GameProfile : ViewModel
{
    private string _id = Guid.NewGuid().ToString("N");
    public string Id
    {
        get => _id;
        set => SetProperty(ref _id, value);
    }

    private string _name = string.Empty;
    public string Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    private DirectorySettings _settings;
    public DirectorySettings Settings
    {
        get => _settings;
        set => SetProperty(ref _settings, value);
    }

    /// <summary>A game found on this machine that has not been saved as a profile yet.</summary>
    [JsonIgnore]
    public bool IsDetected { get; set; }

    public override string ToString() => Name;

    public GameProfile Clone()
    {
        var clone = new GameProfile
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = Name,
            Settings = (DirectorySettings) Settings?.Clone()
        };
        if (clone.Settings != null)
        {
            clone.Settings.GameName = Settings.GameName;
            clone.Settings.GameDirectory = Settings.GameDirectory;
        }
        return clone;
    }
}
