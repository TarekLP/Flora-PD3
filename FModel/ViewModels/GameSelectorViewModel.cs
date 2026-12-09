using FModel.Framework;
using Newtonsoft.Json;
using Serilog;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Core.Serialization;
using CUE4Parse.UE4.Versions;
using CUE4Parse.Utils;
using FModel.Settings;
using FModel.ViewModels.ApiEndpoints.Models;
using Microsoft.Win32;

namespace FModel.ViewModels;

public class GameSelectorViewModel : ViewModel
{
    public class DetectedGame
    {
        public string GameName { get; set; }
        public string GameDirectory { get; set; }
        public EGame OverridedGame { get; set; }
        public bool IsManual { get; set; }

        // the followings are only used when game is manually added
        public AesResponse AesKeys { get; set; }
        public List<FCustomVersion> OverridedCustomVersions { get; set; }
        public Dictionary<string, bool> OverridedOptions { get; set; }
        public Dictionary<string, KeyValuePair<string, string>> OverridedMapStructTypes { get; set; }
        public IList<CustomDirectory> CustomDirectories { get; set; }
    }

    private GameProfile _selectedProfile;
    public GameProfile SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            if (!SetProperty(ref _selectedProfile, value))
                return;

            _selectedDirectory = value?.Settings;
            RefreshProfileDetails();
        }
    }

    private DirectorySettings _selectedDirectory;
    /// <summary>Settings of <see cref="SelectedProfile"/>; kept for the existing dialog bindings.</summary>
    public DirectorySettings SelectedDirectory
    {
        get => _selectedDirectory;
        set
        {
            if (SelectedProfile != null)
                SelectedProfile.Settings = value;
            if (SetProperty(ref _selectedDirectory, value))
                RefreshProfileDetails();
        }
    }

    private readonly ObservableCollection<GameProfile> _profiles;
    public ReadOnlyObservableCollection<GameProfile> Profiles { get; }
    public ReadOnlyObservableCollection<EGame> UeGames { get; }
    public ReadOnlyObservableCollection<ETexturePlatform> Platforms { get; }

    private ObservableCollection<CustomDirectory> _customDirectories = [];
    public ObservableCollection<CustomDirectory> CustomDirectories
    {
        get => _customDirectories;
        private set => SetProperty(ref _customDirectories, value);
    }

    public EndpointSettings AesEndpoint => SelectedDirectory?.Endpoints?.ElementAtOrDefault(0);
    public EndpointSettings MappingEndpoint => SelectedDirectory?.Endpoints?.ElementAtOrDefault(1);

    public string AesMainKey
    {
        get => SelectedDirectory?.AesKeys?.MainKey ?? string.Empty;
        set
        {
            if (SelectedDirectory?.AesKeys == null)
                return;

            SelectedDirectory.AesKeys.MainKey = value;
            RaisePropertyChanged(nameof(AesMainKey));
        }
    }

    /// <summary>Per-profile blueprint signature JMAP; USMAP is configured through <see cref="MappingEndpoint"/>.</summary>
    public string JmapPath
    {
        get => SelectedProfile?.JmapPath ?? string.Empty;
        set
        {
            if (SelectedProfile == null)
                return;

            SelectedProfile.JmapPath = value;
            RaisePropertyChanged(nameof(JmapPath));
        }
    }

    public GameSelectorViewModel(string gameDirectory)
    {
        UserSettings.Default.EnsureProfiles();
        _profiles = new ObservableCollection<GameProfile>(UserSettings.Default.Profiles);

        foreach (var detected in EnumerateDetectedGames().Where(x => x != null))
        {
            if (_profiles.Any(profile => IsSameDirectory(profile.Settings, detected.GameDirectory)))
                continue;

            _profiles.Add(new GameProfile
            {
                Name = detected.GameName,
                Settings = detected,
                IsDetected = true
            });
        }

        Profiles = new ReadOnlyObservableCollection<GameProfile>(_profiles);

        var selected = _profiles.FirstOrDefault(profile => profile.Id == UserSettings.Default.CurrentProfileId) ??
                       _profiles.FirstOrDefault(profile => IsSameDirectory(profile.Settings, gameDirectory));
        if (selected != null)
            SelectedProfile = selected;
        else if (!string.IsNullOrEmpty(gameDirectory))
            AddUndetectedDir(gameDirectory);
        else
            SelectedProfile = _profiles.FirstOrDefault();

        UeGames = new ReadOnlyObservableCollection<EGame>(new ObservableCollection<EGame>(EnumerateUeGames()));
        Platforms = new ReadOnlyObservableCollection<ETexturePlatform>(new ObservableCollection<ETexturePlatform>(Enum.GetValues<ETexturePlatform>()));
        RefreshProfileDetails();
    }

    public void AddUndetectedDir(string gameDirectory) => AddUndetectedDir(gameDirectory.SubstringAfterLast('\\'), gameDirectory);
    public void AddUndetectedDir(string gameName, string gameDirectory)
    {
        TryDetectUeVersion(gameDirectory, out var ueVersion, out var detectedDirectory);
        var targetDirectory = string.IsNullOrWhiteSpace(detectedDirectory) ? gameDirectory : detectedDirectory;

        if (_profiles.FirstOrDefault(profile => IsSameDirectory(profile.Settings, targetDirectory)) is { } existing)
        {
            SelectedProfile = existing;
            return;
        }

        var setting = DirectorySettings.Default(gameName, targetDirectory, true, ueVersion);
        var profile = new GameProfile
        {
            Name = UserSettings.Default.GetUniqueProfileName(gameName),
            Settings = setting
        };

        UserSettings.Default.Profiles.Add(profile);
        UserSettings.Default.PerDirectory[targetDirectory] = setting;
        _profiles.Add(profile);
        SelectedProfile = profile;
        UserSettings.Save();
    }

    /// <summary>Points the selected profile at another install without creating a second profile.</summary>
    public void SetSelectedDirectory(string gameDirectory)
    {
        if (SelectedDirectory == null || string.IsNullOrWhiteSpace(gameDirectory))
            return;

        TryDetectUeVersion(gameDirectory, out var ueVersion, out var detectedDirectory);
        var targetDirectory = string.IsNullOrWhiteSpace(detectedDirectory) ? gameDirectory : detectedDirectory;
        if (_profiles.FirstOrDefault(profile => profile != SelectedProfile && IsSameDirectory(profile.Settings, targetDirectory)) is { } existing)
        {
            SelectedProfile = existing;
            return;
        }

        SelectedDirectory.GameDirectory = targetDirectory;
        SelectedDirectory.UeVersion = ueVersion;
        UserSettings.Default.PerDirectory[targetDirectory] = SelectedDirectory;
        UserSettings.Save();
        RefreshProfileDetails();
    }

    /// <summary>Saves the selected game as a named profile so it survives switching games and moving installs.</summary>
    public GameProfile SaveSelectedAsProfile(string name)
    {
        if (SelectedProfile?.Settings == null)
            return null;

        if (SelectedProfile.IsDetected)
        {
            SelectedProfile.IsDetected = false;
            SelectedProfile.Name = UserSettings.Default.GetUniqueProfileName(name);
            if (!UserSettings.Default.Profiles.Contains(SelectedProfile))
                UserSettings.Default.Profiles.Add(SelectedProfile);
            UserSettings.Save();
            return SelectedProfile;
        }

        var profile = SelectedProfile.Clone();
        profile.Name = UserSettings.Default.GetUniqueProfileName(name);
        UserSettings.Default.Profiles.Add(profile);
        _profiles.Add(profile);
        SelectedProfile = profile;
        UserSettings.Save();
        return profile;
    }

    public void RenameSelectedProfile(string name)
    {
        if (SelectedProfile == null || string.IsNullOrWhiteSpace(name))
            return;

        var baseName = name.Trim();
        var candidate = baseName;
        var index = 2;
        while (_profiles.Any(profile => profile != SelectedProfile &&
                                        string.Equals(profile.Name, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{baseName} ({index++})";
        }

        SelectedProfile.Name = candidate;
        UserSettings.Save();
    }

    private bool TryDetectUeVersion(string gameDirectory, out EGame ueVersion, [MaybeNullWhen(false)] out string newGameDirectory)
    {
        var targetGameDir = gameDirectory;
        if (!targetGameDir.EndsWith("Paks", StringComparison.OrdinalIgnoreCase))
        {
            var dirs = Directory.GetDirectories(targetGameDir, "Paks", SearchOption.AllDirectories);
            var paksDir = dirs.Length == 1 ? dirs[0] : dirs.FirstOrDefault(x => !x.EndsWith("Engine\\Programs\\CrashReportClient\\Content\\Paks"));
            if (!string.IsNullOrEmpty(paksDir))
            {
                Log.Warning("Selected directory \"{GameDirectory}\" does not end with \"Paks\". Looking in \"{PaksDir}\" instead.", targetGameDir, paksDir);
                targetGameDir = paksDir;
            }

            if (Directory.GetFiles(gameDirectory, "*.exe") is { Length: 1 } exe && TryGetUeVersionFromExe(exe[0], out ueVersion))
            {
                // we checked the exe in the original directory, the BootstrapPackagedGame one
                // but we still want c4p to use the paks folder as the game directory (if any), not the original one
                newGameDirectory = targetGameDir;
                Log.Information("Detected UE version {UeVersion} from \"{Exe}\"", ueVersion, exe[0]);
                return true;
            }
        }

        // past this point, we assume targetGameDir is the correct Paks folder
        newGameDirectory = targetGameDir;
        var projectDir = Path.Combine(targetGameDir, "..", "..");

        var projectBinariesDir = Path.Combine(projectDir, "Binaries", "Win64");
        if (Directory.Exists(projectBinariesDir))
        {
            if (Directory.GetFiles(projectBinariesDir, "*-Win64-Shipping.exe") is { Length: > 0 } shipping)
            {
                foreach (var exe in shipping)
                {
                    if (TryGetUeVersionFromExe(exe, out ueVersion))
                    {
                        Log.Information("Detected UE version {UeVersion} from \"{Exe}\"", ueVersion, exe);
                        return true;
                    }
                }
            }
            else if (Directory.GetFiles(projectBinariesDir, "*.exe") is { Length: < 3 } exes)
            {
                foreach (var exe in exes)
                {
                    if (TryGetUeVersionFromExe(exe, out ueVersion))
                    {
                        Log.Information("Detected UE version {UeVersion} from \"{Exe}\"", ueVersion, exe);
                        return true;
                    }
                }
            }
        }

        var crashReportClientExe = Path.Combine(projectDir, "..", "Engine", "Binaries", "Win64", "CrashReportClient.exe");
        if (File.Exists(crashReportClientExe) && TryGetUeVersionFromExe(crashReportClientExe, out ueVersion))
        {
            Log.Information("Detected UE version {UeVersion} from \"{Exe}\"", ueVersion, crashReportClientExe);
            return true;
        }

        ueVersion = EGame.GAME_UE4_LATEST;
        Log.Warning("Failed to detect UE version for \"{GameDirectory}\".", gameDirectory);
        return false;
    }

    private bool TryGetUeVersionFromExe(string exePath, out EGame ueVersion)
    {
        ueVersion = EGame.GAME_UE4_LATEST;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            ueVersion = info.FileMajorPart switch
            {
                4 => (EGame) Math.Min((uint)(GameUtils.GameUe4Base + (info.FileMinorPart << 16)), (uint) EGame.GAME_UE4_LATEST),
                5 => (EGame) Math.Min((uint)(GameUtils.GameUe5Base + (info.FileMinorPart << 16)), (uint) EGame.GAME_UE5_LATEST),
                _ => throw new InvalidOperationException($"Unsupported UE major version {info.FileMajorPart} detected from {exePath}")
            };
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Rebuilds the detail-panel collections for the selected profile.</summary>
    private void RefreshProfileDetails()
    {
        RaisePropertyChanged(nameof(SelectedDirectory));
        RaisePropertyChanged(nameof(AesEndpoint));
        RaisePropertyChanged(nameof(MappingEndpoint));
        RaisePropertyChanged(nameof(AesMainKey));
        RaisePropertyChanged(nameof(JmapPath));
        CustomDirectories = new ObservableCollection<CustomDirectory>(SelectedDirectory?.Directories ?? []);
    }

    public void AddCustomDirectory(string header, string path)
    {
        if (SelectedDirectory == null || string.IsNullOrWhiteSpace(path))
            return;

        var directories = SelectedDirectory.Directories?.ToList() ?? [];
        directories.Add(new CustomDirectory(
            string.IsNullOrWhiteSpace(header) ? Path.GetFileName(path.TrimEnd('\\', '/')) : header.Trim(),
            path.Trim()));
        SelectedDirectory.Directories = directories;
        RefreshProfileDetails();
    }

    public void RemoveCustomDirectory(CustomDirectory directory)
    {
        if (SelectedDirectory?.Directories == null || directory == null)
            return;

        SelectedDirectory.Directories.Remove(directory);
        RefreshProfileDetails();
    }

    public void DeleteSelectedGame() => DeleteSelectedProfile();

    public void DeleteSelectedProfile()
    {
        if (SelectedProfile == null)
            return;

        var profile = SelectedProfile;
        var wasCurrent = profile.Id == UserSettings.Default.CurrentProfileId;
        UserSettings.Default.DeleteProfile(profile);
        _profiles.Remove(profile);
        SelectedProfile = _profiles.FirstOrDefault(candidate => !candidate.IsDetected) ?? _profiles.FirstOrDefault();

        if (wasCurrent)
        {
            if (SelectedProfile?.Settings != null)
                UserSettings.Default.ActivateProfile(SelectedProfile);
            else
                UserSettings.Default.CurrentDir = null;
        }

        UserSettings.Save();
    }

    private static bool IsSameDirectory(DirectorySettings settings, string directory)
    {
        if (settings == null || string.IsNullOrWhiteSpace(directory))
            return false;

        try
        {
            return string.Equals(
                Path.GetFullPath(settings.GameDirectory ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return string.Equals(settings.GameDirectory, directory, StringComparison.OrdinalIgnoreCase);
        }
    }

    private IEnumerable<EGame> EnumerateUeGames()
        => Enum.GetValues<EGame>()
            .GroupBy(value => (int)value)
            .Select(group => group.First())
            .OrderBy(value => ((int)value & 0xFF) == 0);
    private IEnumerable<DirectorySettings> EnumerateDetectedGames()
    {
        yield return GetUnrealEngineGame("Fortnite", "\\FortniteGame\\Content\\Paks", EGame.GAME_UE5_8);
        yield return DirectorySettings.Default("Fortnite [LIVE]", Constants._FN_LIVE_TRIGGER, ue: EGame.GAME_UE5_8);
        yield return GetUnrealEngineGame("Pewee", "\\RogueCompany\\Content\\Paks", EGame.GAME_RogueCompany);
        yield return GetUnrealEngineGame("Rosemallow", "\\Indiana\\Content\\Paks", EGame.GAME_UE4_21);
        yield return GetUnrealEngineGame("Catnip", "\\OakGame\\Content\\Paks", EGame.GAME_Borderlands3);
        yield return GetUnrealEngineGame("AzaleaAlpha", "\\Prospect\\Content\\Paks", EGame.GAME_UE4_27);
        yield return GetUnrealEngineGame("shoebill", "\\SwGame\\Content\\Paks", EGame.GAME_StarWarsJediFallenOrder);
        yield return GetUnrealEngineGame("Snoek", "\\StateOfDecay2\\Content\\Paks", EGame.GAME_StateOfDecay2);
        yield return GetUnrealEngineGame("711c5e95dc094ca58e5f16bd48e751d6", "\\MultiVersus\\Content\\Paks", EGame.GAME_UE4_26);
        yield return GetUnrealEngineGame("9361c8c6d2f34b42b5f2f61093eedf48", "\\TslGame\\Content\\Paks", EGame.GAME_PlayerUnknownsBattlegrounds);
        yield return GetRiotGame("VALORANT", "ShooterGame\\Content\\Paks", EGame.GAME_Valorant);
        yield return DirectorySettings.Default("VALORANT [LIVE]", Constants._VAL_LIVE_TRIGGER, ue: EGame.GAME_Valorant);
        yield return GetSteamGame(381210, "\\DeadByDaylight\\Content\\Paks", EGame.GAME_DeadByDaylight, aesKey: "0x22b1639b548124925cf7b9cbaa09f9ac295fcf0324586d6b37ee1d42670b39b3"); // Dead By Daylight
        yield return GetSteamGame(578080, "\\TslGame\\Content\\Paks", EGame.GAME_PlayerUnknownsBattlegrounds); // PUBG
        yield return GetSteamGame(1172380, "\\SwGame\\Content\\Paks", EGame.GAME_StarWarsJediFallenOrder); // STAR WARS Jedi: Fallen Order™
        yield return GetSteamGame(677620, "\\PortalWars\\Content\\Paks", EGame.GAME_Splitgate); // Splitgate
        yield return GetSteamGame(1172620, "\\Athena\\Content\\Paks", EGame.GAME_SeaOfThieves); // Sea of Thieves
        yield return GetSteamGame(1665460, "\\pak", EGame.GAME_UE4_26); // eFootball 2023
        yield return GetRockstarGamesGame("GTA III - Definitive Edition", "\\Gameface\\Content\\Paks", EGame.GAME_GTATheTrilogyDefinitiveEdition);
        yield return GetRockstarGamesGame("GTA San Andreas - Definitive Edition", "\\Gameface\\Content\\Paks", EGame.GAME_GTATheTrilogyDefinitiveEdition);
        yield return GetRockstarGamesGame("GTA Vice City - Definitive Edition", "\\Gameface\\Content\\Paks", EGame.GAME_GTATheTrilogyDefinitiveEdition);
        yield return GetLevelInfiniteGame("tof_launcher", "\\Hotta\\Content\\Paks", EGame.GAME_TowerOfFantasy);
    }

    private LauncherInstalled _launcherInstalled;
    private DirectorySettings GetUnrealEngineGame(string gameName, string pakDirectory, EGame ueVersion)
    {
        _launcherInstalled ??= GetDriveLauncherInstalls<LauncherInstalled>("ProgramData\\Epic\\UnrealEngineLauncher\\LauncherInstalled.dat");
        if (_launcherInstalled?.InstallationList != null)
        {
            foreach (var installationList in _launcherInstalled.InstallationList)
            {
                var gameDir = $"{installationList.InstallLocation}{pakDirectory}";
                if (installationList.AppName.Equals(gameName, StringComparison.OrdinalIgnoreCase) && Directory.Exists(gameDir))
                {
                    Log.Debug("Found {GameName} in LauncherInstalled.dat", gameName);
                    return DirectorySettings.Default(installationList.AppName, gameDir, ue: ueVersion);
                }
            }
        }

        return null;
    }

    private RiotClientInstalls _riotClientInstalls;
    private DirectorySettings GetRiotGame(string gameName, string pakDirectory, EGame ueVersion)
    {
        _riotClientInstalls ??= GetDriveLauncherInstalls<RiotClientInstalls>("ProgramData\\Riot Games\\RiotClientInstalls.json");
        if (_riotClientInstalls is { AssociatedClient: { } })
        {
            foreach (var (key, _) in _riotClientInstalls.AssociatedClient)
            {
                var gameDir = $"{key.Replace('/', '\\')}{pakDirectory}";
                if (key.Contains(gameName, StringComparison.OrdinalIgnoreCase) && Directory.Exists(gameDir))
                {
                    Log.Debug("Found {GameName} in RiotClientInstalls.json", gameName);
                    return DirectorySettings.Default(gameName, gameDir, ue: ueVersion);
                }
            }
        }

        return null;
    }

    private DirectorySettings GetSteamGame(int id, string pakDirectory, EGame ueVersion, string aesKey = "")
    {
        var steamInfo = SteamDetection.GetSteamGameById(id);
        if (steamInfo is not null)
        {
            Log.Debug("Found {GameName} in steam manifests", steamInfo.Name);
            return DirectorySettings.Default(steamInfo.Name, $"{steamInfo.GameRoot}{pakDirectory}", ue: ueVersion, aes: aesKey);
        }

        return null;
    }

    private DirectorySettings GetRockstarGamesGame(string key, string pakDirectory, EGame ueVersion)
    {
        var installLocation = string.Empty;
        try
        {
            installLocation = App.GetRegistryValue(@$"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{key}", "InstallLocation", RegistryHive.LocalMachine);
        }
        catch
        {
            // ignored
        }

        var gameDir = $"{installLocation}{pakDirectory}";
        if (Directory.Exists(gameDir))
        {
            Log.Debug("Found {GameName} in the registry", key);
            return DirectorySettings.Default(key, gameDir, ue: ueVersion);
        }

        return null;
    }

    private DirectorySettings GetLevelInfiniteGame(string key, string pakDirectory, EGame ueVersion)
    {
        var installLocation = string.Empty;
        var displayName = string.Empty;

        try
        {
            installLocation = App.GetRegistryValue($@"Software\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\{key}", "GameInstallPath", RegistryHive.CurrentUser);
            displayName = App.GetRegistryValue($@"Software\Microsoft\Windows\CurrentVersion\Uninstall\{key}", "DisplayName", RegistryHive.CurrentUser);
        }
        catch
        {
            // ignored
        }

        var gameDir = $"{installLocation}{pakDirectory}";
        if (Directory.Exists(gameDir))
        {
            Log.Debug("Found {GameName} in the registry", key);
            return DirectorySettings.Default(displayName, gameDir, ue: ueVersion);
        }

        return null;
    }

    private T GetDriveLauncherInstalls<T>(string jsonFile)
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            var launcher = $"{drive.Name}{jsonFile}";
            if (!File.Exists(launcher)) continue;

            Log.Debug("\"{Launcher}\" found in drive \"{DriveName}\"", launcher, drive.Name);
            return JsonConvert.DeserializeObject<T>(File.ReadAllText(launcher));
        }

        return default;
    }

#pragma warning disable 649
    private class LauncherInstalled
    {
        public Installation[] InstallationList;
    }

    private class Installation
    {
        public string InstallLocation;
        public string AppName;
        public string AppVersion;
    }

    private class RiotClientInstalls
    {
        [JsonProperty("associated_client", NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, string> AssociatedClient;

        [JsonProperty("patchlines", NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, string> Patchlines;

        [JsonProperty("rc_default", NullValueHandling = NullValueHandling.Ignore)]
        public string RcDefault;

        [JsonProperty("rc_live", NullValueHandling = NullValueHandling.Ignore)]
        public string RcLive;
    }

    private class LauncherSettings
    {
        [JsonProperty("channel", NullValueHandling = NullValueHandling.Ignore)]
        public string Channel;

        [JsonProperty("customChannels", NullValueHandling = NullValueHandling.Ignore)]
        public object[] CustomChannels;

        [JsonProperty("deviceId", NullValueHandling = NullValueHandling.Ignore)]
        public string DeviceId;

        [JsonProperty("formatVersion", NullValueHandling = NullValueHandling.Ignore)]
        public int FormatVersion;

        [JsonProperty("locale", NullValueHandling = NullValueHandling.Ignore)]
        public string Locale;

        [JsonProperty("productLibraryDir", NullValueHandling = NullValueHandling.Ignore)]
        public string ProductLibraryDir;
    }
#pragma warning restore 649

    // https://stackoverflow.com/questions/54767662/finding-game-launcher-executables-in-directory-c-sharp/67679123#67679123
    public static class SteamDetection
    {
        private static readonly List<AppInfo> _steamApps;

        static SteamDetection()
        {
            _steamApps = GetSteamApps(GetSteamLibs());
        }

        public static AppInfo GetSteamGameById(int id) => _steamApps.FirstOrDefault(app => app.Id == id.ToString());

        private static List<AppInfo> GetSteamApps(IEnumerable<string> steamLibs)
        {
            var apps = new List<AppInfo>();
            foreach (var files in steamLibs
                         .Select(lib => Path.Combine(lib, "SteamApps"))
                         .Select(appMetaDataPath => Directory.Exists(appMetaDataPath) ? Directory.GetFiles(appMetaDataPath, "*.acf") : null)
                         .Where(files => files != null))
            {
                apps.AddRange(files.Select(GetAppInfo).Where(appInfo => appInfo != null));
            }

            return apps;
        }

        private static AppInfo GetAppInfo(string appMetaFile)
        {
            var fileDataLines = File.ReadAllLines(appMetaFile);
            var dic = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in fileDataLines)
            {
                var match = Regex.Match(line, @"\s*""(?<key>\w+)""\s+""(?<val>.*)""");
                if (!match.Success) continue;
                var key = match.Groups["key"].Value;
                var val = match.Groups["val"].Value;
                dic[key] = val;
            }

            if (!dic.TryGetValue("appid", out var appId) ||
                !dic.TryGetValue("name", out var name) ||
                !dic.TryGetValue("installDir", out var installDir)) return null;

            var path = Path.GetDirectoryName(appMetaFile) ?? "";
            var libGameRoot = Path.Combine(path, "common", installDir);

            return Directory.Exists(libGameRoot) ? new AppInfo { Id = appId, Name = name, GameRoot = libGameRoot } : null;
        }

        private static List<string> GetSteamLibs()
        {
            var steamPath = GetSteamPath();
            if (steamPath == null || !Directory.Exists(steamPath)) return new List<string>();
            var libraries = new List<string> { steamPath };

            var listFile = Path.Combine(steamPath, @"steamapps\libraryfolders.vdf");
            if (!File.Exists(listFile)) return new List<string>();
            var lines = File.ReadAllLines(listFile);
            foreach (var line in lines)
            {
                var match = Regex.Match(line, @"""(?<path>\w:\\\\.*)""");
                if (!match.Success) continue;
                var path = match.Groups["path"].Value.Replace(@"\\", @"\");
                if (Directory.Exists(path) && !libraries.Contains(path))
                {
                    libraries.Add(path);
                }
            }

            return libraries;
        }

        private static string GetSteamPath() => (string) Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", ""); // Win64, we don't support Win32

        public class AppInfo
        {
            public string Id { get; internal set; }
            public string Name { get; internal set; }
            public string GameRoot { get; internal set; }

            public override string ToString()
            {
                return $"{Name} ({Id})";
            }
        }
    }
}
