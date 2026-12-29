using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CUE4Parse_Conversion.Textures.BC;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.VirtualFileSystem;
using FModel.Extensions;
using FModel.Framework;
using FModel.Services;
using FModel.Settings;
using FModel.ViewModels.Commands;
using FModel.Views;
using FModel.Views.Resources.Controls;
using MessageBox = AdonisUI.Controls.MessageBox;
using MessageBoxButton = AdonisUI.Controls.MessageBoxButton;
using MessageBoxImage = AdonisUI.Controls.MessageBoxImage;

namespace FModel.ViewModels;

public class ApplicationViewModel : ViewModel
{
    private EBuildKind _build;
    public EBuildKind Build
    {
        get => _build;
        private init
        {
            SetProperty(ref _build, value);
            RaisePropertyChanged(nameof(TitleExtra));
        }
    }

    private FStatus _status;
    public FStatus Status
    {
        get => _status;
        private init => SetProperty(ref _status, value);
    }

    public IEnumerable<EAssetCategory> Categories { get; } = AssetCategoryExtensions.GetBaseCategories();

    private bool _isAssetsExplorerVisible;
    public bool IsAssetsExplorerVisible
    {
        get => _isAssetsExplorerVisible;
        set
        {
            if (value && !UserSettings.Default.FeaturePreviewNewAssetExplorer)
                return;

            SetProperty(ref _isAssetsExplorerVisible, value);
        }
    }

    private int _selectedLeftTabIndex;
    public int SelectedLeftTabIndex
    {
        get => _selectedLeftTabIndex;
        set
        {
            if (value is < 0 or > 2) return;
            SetProperty(ref _selectedLeftTabIndex, value);
        }
    }

    public RightClickMenuCommand RightClickMenuCommand => _rightClickMenuCommand ??= new RightClickMenuCommand(this);
    private RightClickMenuCommand _rightClickMenuCommand;
    public MenuCommand MenuCommand => _menuCommand ??= new MenuCommand(this);
    private MenuCommand _menuCommand;
    public CopyCommand CopyCommand => _copyCommand ??= new CopyCommand(this);
    private CopyCommand _copyCommand;

    public string InitialWindowTitle => $"Flora ({Constants.APP_SHORT_COMMIT_ID} - {Constants.APP_BUILD_DATE:MMM d, yyyy})";
    public string GameDisplayName => CUE4Parse.Provider.GameDisplayName ?? "Unknown";
    public string TitleExtra => $"({UserSettings.Default.CurrentDir.UeVersion}){(Build != EBuildKind.Release ? $" ({Build})" : "")}";

    public LoadingModesViewModel LoadingModes { get; }
    public CustomDirectoriesViewModel CustomDirectories { get; }
    public CUE4ParseViewModel CUE4Parse { get; }
    public SettingsViewModel SettingsView { get; }
    public AesManagerViewModel AesManager { get; }
    public AudioPlayerViewModel AudioPlayer { get; }
    public ImportManagerViewModel ImportManager { get; set; }

    public ApplicationViewModel()
    {
        Status = new FStatus();
#if DEBUG
        Build = EBuildKind.Debug;
#elif RELEASE
        Build = EBuildKind.Release;
#else
        Build = EBuildKind.Unknown;
#endif
        LoadingModes = new LoadingModesViewModel();

        UserSettings.Default.EnsureProfiles();
        UserSettings.Default.CurrentDir = AvoidEmptyGameDirectory(false);
        if (UserSettings.Default.CurrentDir != null)
            UserSettings.Default.SaveCurrentProfile();
        if (UserSettings.Default.CurrentDir is null)
        {
            //If no game is selected, many things will break before a shutdown request is processed in the normal way.
            //A hard exit is preferable to an unhandled exception in this case
            Environment.Exit(0);
        }

        CUE4Parse = new CUE4ParseViewModel();
        CUE4Parse.Provider.VfsRegistered += (sender, count) =>
        {
            if (sender is not IAesVfsReader reader) return;
            Status.UpdateStatusLabel($"{count} Archives ({reader.Name})", "Registered");
            CUE4Parse.GameDirectory.Add(reader);
        };
        CUE4Parse.Provider.VfsMounted += (sender, count) =>
        {
            if (sender is not IAesVfsReader reader) return;
            Status.UpdateStatusLabel($"{count:N0} Packages ({reader.Name})", "Mounted");
            CUE4Parse.GameDirectory.Verify(reader);
        };
        CUE4Parse.Provider.VfsUnmounted += (sender, _) =>
        {
            if (sender is not IAesVfsReader reader) return;
            CUE4Parse.GameDirectory.Disable(reader);
        };
        CustomDirectories = new CustomDirectoriesViewModel();
        SettingsView = new SettingsViewModel();
        AesManager = new AesManagerViewModel(CUE4Parse);
        AudioPlayer = new AudioPlayerViewModel();

        Status.SetStatus(EStatusKind.Ready);
    }

    public DirectorySettings AvoidEmptyGameDirectory(bool bAlreadyLaunched)
    {
        var gameDirectory = UserSettings.Default.GameDirectory;
        if (!bAlreadyLaunched)
        {
            // profiles are the source of truth; PerDirectory is only the pre-profile fallback
            var activeProfile = UserSettings.Default.Profiles.FirstOrDefault(profile => profile.Id == UserSettings.Default.CurrentProfileId);
            if (activeProfile?.Settings != null)
                return activeProfile.Settings;
            if (UserSettings.Default.PerDirectory.TryGetValue(gameDirectory, out var currentDir))
                return currentDir;
        }

        Status.SetStatus(EStatusKind.Configuring);
        var gameLauncherViewModel = new GameSelectorViewModel(gameDirectory);
        var result = new DirectorySelector(gameLauncherViewModel).ShowDialog();
        Status.SetStatus(EStatusKind.Ready);
        if (!result.HasValue || !result.Value) return null;

        var previous = UserSettings.Default.CurrentDir;
        var profile = gameLauncherViewModel.SelectedProfile;
        if (profile?.Settings == null)
            return null;

        UserSettings.Default.ActivateProfile(profile);
        UserSettings.Default.GameDirectory = profile.Settings.GameDirectory;
        if (!bAlreadyLaunched || previous == null || ReferenceEquals(previous, profile.Settings))
            return profile.Settings;

        RestartWithWarning();
        return null;
    }

    public DirectorySettings AddGameDirectory(string directory)
    {
        if (Status.Kind is EStatusKind.Configuring)
        {
            var directorySelector = Helper.GetWindow<DirectorySelector>("Directory Selector", null);
            directorySelector.AddManualGame(directory);
            return null;
        }
        else
        {
            Status.SetStatus(EStatusKind.Configuring);
            var gameLauncherViewModel = new GameSelectorViewModel(UserSettings.Default.GameDirectory);
            var directorySelector = new DirectorySelector(gameLauncherViewModel);
            directorySelector.AddManualGame(directory);
            var result = directorySelector.ShowDialog();
            Status.SetStatus(EStatusKind.Ready);
            if (!result.HasValue || !result.Value)
                return null;

            var previous = UserSettings.Default.CurrentDir;
            var profile = gameLauncherViewModel.SelectedProfile;
            if (profile?.Settings == null)
                return null;

            UserSettings.Default.ActivateProfile(profile);
            UserSettings.Default.GameDirectory = profile.Settings.GameDirectory;
            if (previous == null || ReferenceEquals(previous, profile.Settings))
                return profile.Settings;

            RestartWithWarning();
            return null;
        }
    }

    public void RestartWithWarning()
    {
        MessageBox.Show("It looks like you just changed something.\nFlora will restart to apply your changes.", "Uh oh, a restart is needed", MessageBoxButton.OK, MessageBoxImage.Warning);
        Restart();
    }

    public void Restart()
    {
        var path = Path.GetFullPath(Environment.GetCommandLineArgs()[0]);
        if (path.EndsWith(".dll"))
        {
            new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "dotnet",
                    Arguments = $"\"{path}\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false,
                    CreateNoWindow = true
                }
            }.Start();
        }
        else if (path.EndsWith(".exe"))
        {
            new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = false,
                    RedirectStandardOutput = false,
                    RedirectStandardError = false,
                    CreateNoWindow = true
                }
            }.Start();
        }

        Application.Current.Shutdown();
    }

    public async Task UpdateProvider(bool isLaunch)
    {
        if (!isLaunch && !AesManager.HasChange) return;

        CUE4Parse.ClearProvider();
        var aes = GetCurrentAesKeys();
        await ApplicationService.ThreadWorkerView.Begin(cancellationToken =>
        {
            cancellationToken.ThrowIfCancellationRequested(); // cancel if needed
            CUE4Parse.LoadVfs(aes);
            AesManager.SetAesKeys();
        });
        RaisePropertyChanged(nameof(GameDisplayName));
    }

    private List<KeyValuePair<FGuid, FAesKey>> GetCurrentAesKeys()
    {
        // TODO: refactor after release, select updated keys only
        return AesManager.AesKeys.Select(x =>
        {
            var k = x.Key.Trim();
            if (k.Length != 66) k = Constants.ZERO_64_CHAR;
            return new KeyValuePair<FGuid, FAesKey>(x.Guid, new FAesKey(k));
        }).ToList();
    }

    /// <summary>Marks or unmarks archives as game file paks and reloads the provider with the new filter.</summary>
    public async Task<bool> SetGameFilePaksAsync(IEnumerable<FileItem> archives, bool marked)
    {
        if (UserSettings.Default.CurrentDir is not { } settings || !Status.IsReady) return false;

        var keys = archives.Select(archive => archive.ArchiveKey).Where(key => !string.IsNullOrEmpty(key)).ToList();
        if (keys.Count == 0) return false;

        var changed = keys.Any(key => GameFilePaks.IsMarked(settings, key) != marked);
        if (!changed) return true;
        if (!CanReloadArchives()) return false;

        GameFilePaks.SetMarked(settings, keys, marked);
        UserSettings.Save();
        await ReloadArchivesAsync();
        return true;
    }

    /// <summary>Shows or hides unmarked (modded) archives while game file paks are configured.</summary>
    public async Task<bool> SetShowModdedPaksAsync(bool show)
    {
        if (UserSettings.Default.CurrentDir is not { } settings || !Status.IsReady) return false;
        if (settings.ShowModdedPaks == show) return true;
        if (!CanReloadArchives()) return false;

        settings.ShowModdedPaks = show;
        UserSettings.Save();
        if (GameFilePaks.HasMarks(settings))
            await ReloadArchivesAsync();
        return true;
    }

    private bool CanReloadArchives()
    {
        if (!FModel.Framework.BlueprintAgent.GameReload.HasPendingEdits())
            return true;

        MessageBox.Show("Save or close open blueprints and DataTables with unsaved edits before changing game file paks.", "Game file paks",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private async Task ReloadArchivesAsync()
    {
        if (CUE4Parse.Provider is StreamedFileProvider) return;

        await FModel.Framework.BlueprintAgent.GameReload.ReloadAsync(false);
        RaisePropertyChanged(nameof(GameDisplayName));
    }

    public static async Task InitVgmStream()
    {
        var vgmZipFilePath = Path.Combine(UserSettings.Default.OutputDirectory, ".data", "vgmstream-win.zip");
        var vgmFileInfo = new FileInfo(vgmZipFilePath);

        if (!vgmFileInfo.Exists || vgmFileInfo.LastWriteTimeUtc < DateTime.UtcNow.AddMonths(-4))
        {
            await ApplicationService.ApiEndpointView.DownloadFileAsync("https://github.com/vgmstream/vgmstream/releases/latest/download/vgmstream-win.zip", vgmZipFilePath);
            vgmFileInfo.Refresh();

            if (vgmFileInfo.Length > 0)
            {
                var zipDir = Path.GetDirectoryName(vgmZipFilePath)!;
                await using var zipFs = File.OpenRead(vgmZipFilePath);
                using var zip = new ZipArchive(zipFs, ZipArchiveMode.Read);

                foreach (var entry in zip.Entries)
                {
                    var entryPath = Path.Combine(zipDir, entry.FullName);
                    await using var entryFs = File.Create(entryPath);
                    await using var entryStream = entry.Open();
                    await entryStream.CopyToAsync(entryFs);
                }
            }
            else
            {
                FLogger.Append(ELog.Error, () => FLogger.Text("Could not download vgmstream", Constants.WHITE, true));
            }
        }
    }

    public static async Task InitImGuiSettings(bool forceDownload)
    {
        const string imgui = "imgui.ini";
        var imguiPath = Path.Combine(UserSettings.Default.OutputDirectory, ".data", imgui);

        if (File.Exists(imgui)) File.Move(imgui, imguiPath, true);
        if (File.Exists(imguiPath) && !forceDownload) return;

        await ApplicationService.ApiEndpointView.DownloadFileAsync($"https://cdn.fmodel.app/d/configurations/{imgui}", imguiPath);
        if (new FileInfo(imguiPath).Length == 0)
        {
            FLogger.Append(ELog.Error, () => FLogger.Text("Could not download ImGui settings", Constants.WHITE, true));
        }
    }

    public static async Task InitOodle()
    {
        var oodlePath = Path.Combine(UserSettings.Default.OutputDirectory, ".data", OodleHelper.OODLE_NAME_OLD);
        if (!File.Exists(oodlePath))
        {
            oodlePath = Path.Combine(UserSettings.Default.OutputDirectory, ".data", OodleHelper.OODLE_NAME_CURRENT);
        }

        OodleHelper.Initialize(oodlePath);
        if (OodleHelper.Instance is null)
            FLogger.Append(ELog.Error, () => FLogger.Text("Failed to download Oodle", Constants.WHITE, true));
    }

    public static async Task InitZlib()
    {
        var zlibPath = Path.Combine(UserSettings.Default.OutputDirectory, ".data", ZlibHelper.DLL_NAME);
        var zlibFileInfo = new FileInfo(zlibPath);

        if (!zlibFileInfo.Exists || zlibFileInfo.LastWriteTimeUtc < DateTime.UtcNow.AddMonths(-4))
        {
            if (!await ZlibHelper.DownloadDllAsync(zlibPath))
            {
                FLogger.Append(ELog.Error, () => FLogger.Text("Failed to download Zlib-ng", Constants.WHITE, true));
                if (!zlibFileInfo.Exists) return;
            }
        }

        ZlibHelper.Initialize(zlibPath);
    }

    public static async Task InitDetex()
    {
        var detexPath = Path.Combine(UserSettings.Default.OutputDirectory, ".data", DetexHelper.DLL_NAME);
        if (File.Exists(DetexHelper.DLL_NAME))
        {
            File.Move(DetexHelper.DLL_NAME, detexPath, true);
        }
        else if (!File.Exists(detexPath))
        {
            await DetexHelper.LoadDllAsync(detexPath);
        }

        DetexHelper.Initialize(detexPath);
    }
}
