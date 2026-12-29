using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Vfs;
using CUE4Parse.GameTypes.AshEchoes.FileProvider;
using CUE4Parse.MappingsProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using CUE4Parse_Conversion.Textures.BC;
using Flora.Core.Profiles;

namespace Flora.Core.Session;

/// <summary>Opens a read-only CUE4Parse provider for a resolved profile, with no GUI state.</summary>
public sealed class FloraProviderSession : IDisposable
{
    private static readonly object NativeLock = new();
    private static bool _nativesInitialized;

    public AbstractVfsFileProvider Provider { get; }
    public FloraProfile Profile { get; }
    public string CacheDirectory { get; }
    public AbstractTypeMappingsProvider? MappingsProvider { get; }

    private FloraProviderSession(AbstractVfsFileProvider provider, FloraProfile profile, string cacheDirectory, AbstractTypeMappingsProvider? mappingsProvider)
    {
        Provider = provider;
        Profile = profile;
        CacheDirectory = cacheDirectory;
        MappingsProvider = mappingsProvider;
    }

    public static string DefaultCacheDirectory()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(local, "Flora", "CliCache");
    }

    public static FloraProviderSession Open(FloraProfile profile, string? cacheDirectory = null)
    {
        if (!Directory.Exists(profile.GameDirectory))
            throw new ProfileException($"Game directory does not exist: {profile.GameDirectory}");

        var cache = Path.GetFullPath(cacheDirectory ?? DefaultCacheDirectory());
        Directory.CreateDirectory(cache);
        EnsureNatives(cache);

        var versionContainer = new VersionContainer(profile.UeVersion, profile.TexturePlatform);
        var provider = CreateProvider(profile, versionContainer);

        AbstractTypeMappingsProvider? mappings = null;
        if (profile.MappingsPath is { } mappingsPath)
        {
            try
            {
                mappings = ProfileResolver.LoadMappingsProvider(mappingsPath);
                provider.MappingsContainer = mappings;
            }
            catch (Exception e)
            {
                throw new ProfileException($"Failed to load mappings '{mappingsPath}': {e.Message}", e);
            }
        }

        provider.ReadScriptData = true;
        provider.ReadNaniteData = true;
        try
        {
            provider.Initialize();
            provider.SubmitKeys(ProfileResolver.GetAesKeys(profile));
            provider.PostMount();
        }
        catch
        {
            provider.Dispose();
            throw;
        }

        return new FloraProviderSession(provider, profile, cache, mappings);
    }

    public static AbstractVfsFileProvider CreateProvider(FloraProfile profile, VersionContainer versionContainer)
    {
        var gameDirectory = profile.GameDirectory;
        var pathComparer = StringComparer.OrdinalIgnoreCase;
        var project = DetectProjectName(gameDirectory);

        if (string.Equals(profile.Name, "Fortnite", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(profile.Name, "VALORANT", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(project, "FortniteGame", StringComparison.OrdinalIgnoreCase))
        {
            throw new ProfileException($"Profile '{profile.Name}' targets a live-service game; the CLI only supports local game directories.");
        }

        return project switch
        {
            "StateOfDecay2" => new DefaultFileProvider(new DirectoryInfo(gameDirectory),
            [
                new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StateOfDecay2", "Saved", "Paks")),
                new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StateOfDecay2", "Saved", "DisabledPaks")),
            ], SearchOption.AllDirectories, versionContainer, pathComparer),

            "eFootball" => new DefaultFileProvider(new DirectoryInfo(gameDirectory),
            [
                new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KONAMI", "eFootball", "ST", "Download")),
            ], SearchOption.AllDirectories, versionContainer, pathComparer),

            _ when versionContainer.Game is EGame.GAME_AshEchoes => new AEDefaultFileProvider(gameDirectory, SearchOption.AllDirectories, versionContainer, pathComparer),
            _ when versionContainer.Game is EGame.GAME_BlackStigma => new DefaultFileProvider(gameDirectory, SearchOption.AllDirectories, versionContainer, StringComparer.Ordinal),
            _ => new DefaultFileProvider(gameDirectory, SearchOption.AllDirectories, versionContainer, pathComparer),
        };
    }

    private static string DetectProjectName(string gameDirectory)
    {
        var normalized = gameDirectory.Replace('\\', '/').TrimEnd('/');
        if (normalized.Contains("eFootball/pak", StringComparison.OrdinalIgnoreCase))
            return "eFootball";
        var marker = normalized.LastIndexOf("/Content", StringComparison.OrdinalIgnoreCase);
        var basePath = marker >= 0 ? normalized[..marker] : normalized;
        var last = basePath[(basePath.LastIndexOf('/') + 1)..];
        return last;
    }

    private static void EnsureNatives(string cacheDirectory)
    {
        lock (NativeLock)
        {
            if (_nativesInitialized) return;
            try
            {
                if (OodleHelper.Instance == null)
                {
                    var oodle = new[] { OodleHelper.OODLE_NAME_CURRENT, OodleHelper.OODLE_NAME_OLD }
                        .Select(n => Path.Combine(cacheDirectory, n))
                        .FirstOrDefault(File.Exists);
                    OodleHelper.Initialize(oodle);
                }
            }
            catch
            {
                // Oodle is only needed for games that use Oodle compression; package loading will report it if required.
            }

            try
            {
                if (ZlibHelper.Instance == null)
                {
                    var zlib = Path.Combine(cacheDirectory, ZlibHelper.DllName);
                    ZlibHelper.Initialize(zlib);
                }
            }
            catch
            {
                // Same as above: only needed for zlib-compressed archives.
            }

            try
            {
                var detex = Path.Combine(cacheDirectory, DetexHelper.DLL_NAME);
                if (!File.Exists(detex))
                    DetexHelper.LoadDllAsync(detex).GetAwaiter().GetResult();
                if (File.Exists(detex))
                    DetexHelper.Initialize(detex);
            }
            catch
            {
                // Detex is required only for BC/ETC texture decoding; decoding errors surface per asset.
            }

            _nativesInitialized = true;
        }
    }

    public bool TryFindFile(string path, out CUE4Parse.FileProvider.Objects.GameFile file)
    {
        return Provider.Files.TryGetValue(path, out file!);
    }

    public IEnumerable<CUE4Parse.FileProvider.Objects.GameFile> FindPackageFiles()
    {
        return Provider.Files.Values
            .Where(f => f.IsUePackage)
            .GroupBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First());
    }

    public void Dispose()
    {
        Provider.Dispose();
    }
}
