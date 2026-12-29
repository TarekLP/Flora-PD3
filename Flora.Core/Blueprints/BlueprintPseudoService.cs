using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider;
using CUE4Parse.MappingsProvider.Jmap;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Objects.UObject.Editor;
using CUE4Parse.UE4.Versions;
using FModel.Framework.Mappings;
using Flora.Core.Session;
using UAssetApiAsset = UAssetAPI.UAsset;
using UAssetApiUsmap = UAssetAPI.Unversioned.Usmap;

namespace Flora.Core.Blueprints;

public sealed record PseudoResult(string Text, bool IsBlueprint, IReadOnlyList<string> Warnings, bool UsedFallback);

/// <summary>Headless port of Flora's pseudo C++ pipeline (CUE4Parse + UAssetAPI fallback).</summary>
public sealed class BlueprintPseudoService
{
    private static readonly Regex PseudoFunctionDeclarationRegex = new(
        @"\b(?:public|private|protected)\s+[^\r\n;{}]+\s+(?<name>[A-Za-z_]\w*)\s*\(",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static readonly object JmapCacheLock = new();

    private readonly FloraProviderSession _session;
    private readonly bool _includeParents;
    private readonly bool _useUAssetApi;

    public BlueprintPseudoService(FloraProviderSession session, bool includeParents = true, bool useUAssetApi = true)
    {
        _session = session;
        _includeParents = includeParents;
        _useUAssetApi = useUAssetApi;
    }

    private IFileProvider Provider => _session.Provider;

    public PseudoResult Decompile(GameFile entry)
    {
        var warnings = new List<string>();
        var package = Provider.LoadPackage(entry);
        var pseudo = TryDecompileBlueprintToPseudo(package, Provider.MappingsForGame ?? new TypeMappings(), warnings);
        if (string.IsNullOrWhiteSpace(pseudo))
            return new PseudoResult(string.Empty, false, warnings, false);

        if (!_useUAssetApi)
            return new PseudoResult(pseudo, true, warnings, false);

        try
        {
            var augmented = TryAugmentPseudoWithUAssetApi(entry, package, pseudo, warnings, out var used);
            return new PseudoResult(augmented, true, warnings, used);
        }
        catch (Exception e)
        {
            warnings.Add($"{entry.Path}: UAssetAPI annotations failed: {e.GetType().Name}: {e.Message}");
            return new PseudoResult(pseudo, true, warnings, false);
        }
    }

    private string? TryDecompileBlueprintToPseudo(IPackage package, TypeMappings mappings, List<string> warnings)
    {
        var classExports = new List<UClass>();
        UClassCookedMetaData? cookedMetaData = null;
        for (var i = 0; i < package.ExportMapLength; i++)
        {
            var pointer = new FPackageIndex(package, i + 1).ResolvedObject;
            if (pointer?.Object is null)
                continue;

            var dummy = ((AbstractUePackage) package).ConstructObject(pointer.Class, package);
            if (dummy is UClass && pointer.Object.Value is UClass uc)
            {
                if (!classExports.Contains(uc))
                    classExports.Add(uc);
            }
            else if (dummy is UClassCookedMetaData && pointer.Object.Value is UClassCookedMetaData cmd)
            {
                cookedMetaData ??= cmd;
            }
        }

        if (classExports.Count == 0)
            return null;

        var orderedClasses = classExports
            .OrderByDescending(x => x is UBlueprintGeneratedClass)
            .ThenBy(x => x.Name)
            .ToList();

        var classesWithParents = _includeParents ? ExpandWithParentBlueprintClasses(orderedClasses) : orderedClasses;

        var builder = new StringBuilder(8192);
        builder.AppendLine($"/* Decompiled {classesWithParents.Count} class export(s) including parent blueprint chain */");
        for (var idx = 0; idx < classesWithParents.Count; idx++)
        {
            var cls = classesWithParents[idx];
            string pseudo;
            try
            {
                pseudo = cls.DecompileBlueprintToPseudo(mappings, cookedMetaData);
            }
            catch (Exception e)
            {
                warnings.Add($"{package.Name}: could not decompile class {cls.Name}: {e.GetType().Name}: {e.Message}");
                var frame = e.StackTrace?.Split('\n').Select(o => o.Trim()).FirstOrDefault(o => o.StartsWith("at ", StringComparison.Ordinal));
                pseudo = $"/* CLASS DECOMPILE FAILED ({cls.Name}): {e.GetType().Name}: {e.Message} */\n// {frame}";
            }
            if (string.IsNullOrWhiteSpace(pseudo))
                continue;

            if (builder.Length > 0)
                builder.AppendLine();
            builder.AppendLine($"// ===== Export {idx + 1}/{classesWithParents.Count}: {cls.Name} ({cls.GetType().Name}) =====");
            builder.AppendLine(pseudo.TrimEnd());
        }

        return builder.ToString().TrimEnd();
    }

    private static List<UClass> ExpandWithParentBlueprintClasses(List<UClass> classes)
    {
        var result = new List<UClass>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cls in classes)
        {
            var chain = new List<UClass>();
            var current = cls;
            var guard = 0;
            while (current != null && guard++ < 32)
            {
                chain.Add(current);
                var super = current.SuperStruct?.Load<UStruct>();
                if (super is not UClass superClass)
                    break;

                var generatedBy = superClass.ClassGeneratedBy;
                var isBlueprintLikeParent = superClass is UBlueprintGeneratedClass || (generatedBy != null && !generatedBy.IsNull);
                if (!isBlueprintLikeParent)
                    break;
                current = superClass;
            }

            chain.Reverse();
            foreach (var entry in chain)
            {
                var key = $"{entry.Name}|{entry.GetType().FullName}|{entry.ClassGeneratedBy}";
                if (seen.Add(key))
                    result.Add(entry);
            }
        }
        return result;
    }

    private string TryAugmentPseudoWithUAssetApi(GameFile entry, IPackage package, string pseudo, List<string> warnings, out bool usedFallback)
    {
        usedFallback = false;
        var pseudoFunctionNames = ExtractPseudoFunctionNames(pseudo);

        if (!TryStagePackage(entry, out var stagedUassetPath, out var tempDirectory, out var stageError))
        {
            if (!string.IsNullOrWhiteSpace(stageError))
                warnings.Add($"{entry.Path}: {stageError}");
            return pseudo;
        }

        try
        {
            var objectVersion = ResolveObjectVersion(package);
            var objectVersionUE5 = ResolveObjectVersionUE5(package);
            var customVersions = ResolveCustomVersions(package, objectVersion, objectVersionUE5);
            var mappings = ResolveUsmap(warnings);
            if (package.HasFlags(EPackageFlags.PKG_UnversionedProperties) && mappings == null)
            {
                warnings.Add($"{entry.Path}: unversioned package has no usable usmap; UAssetAPI fallback skipped.");
                return pseudo;
            }

            var asset = LoadBlueprintAssetWithDependencyPreload(entry, stagedUassetPath, tempDirectory, objectVersion, objectVersionUE5, customVersions, mappings, warnings);
            var fallbackBlocks = BuildFallbackBlocks(asset, pseudoFunctionNames);
            if (fallbackBlocks.Count == 0)
                return pseudo;

            usedFallback = true;
            var builder = new StringBuilder(pseudo.Length + 2048);
            builder.AppendLine(pseudo.TrimEnd());
            builder.AppendLine();
            builder.AppendLine("/*");
            builder.AppendLine(" * UAssetAPI Fallback");
            builder.AppendLine(" * The following functions were not fully emitted by CUE4Parse pseudo decompiler.");
            builder.AppendLine(" * Generated from UAssetAPI function export metadata for manual reconstruction.");
            builder.AppendLine(" */");
            foreach (var block in fallbackBlocks)
            {
                builder.AppendLine();
                builder.AppendLine(block);
            }
            return builder.ToString();
        }
        catch (Exception ex)
        {
            warnings.Add($"{entry.Path}: UAssetAPI fallback failed: {ex.GetType().Name}: {ex.Message}");
            return pseudo;
        }
        finally
        {
            TryDeleteDirectory(tempDirectory);
        }
    }

    private static HashSet<string> ExtractPseudoFunctionNames(string pseudo)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in PseudoFunctionDeclarationRegex.Matches(pseudo))
        {
            if (match.Success && match.Groups.TryGetValue("name", out var group) && !string.IsNullOrWhiteSpace(group.Value))
                names.Add(group.Value);
        }
        return names;
    }

    private static List<string> BuildFallbackBlocks(UAssetApiAsset asset, HashSet<string> existingFunctionNames)
    {
        var result = new List<string>();
        if (asset?.Exports == null)
            return result;

        foreach (var function in asset.Exports.OfType<UAssetAPI.ExportTypes.FunctionExport>())
        {
            var functionName = function.ObjectName.Value?.Value;
            if (string.IsNullOrWhiteSpace(functionName) || existingFunctionNames.Contains(functionName))
                continue;

            var loadedPropertyCount = function.LoadedProperties?.Length ?? 0;
            var scriptCount = function.ScriptBytecode?.Length ?? 0;
            var scriptSize = function.ScriptBytecodeSize;
            var rawLength = function.ScriptBytecodeRaw?.Length ?? 0;
            var tokenPreview = function.ScriptBytecode == null
                ? "none"
                : string.Join(", ", function.ScriptBytecode.Take(32).Select(x => x?.Token.ToString() ?? "null"));
            if (function.ScriptBytecode is { Length: > 32 })
                tokenPreview += ", ...";

            var block = new StringBuilder(512);
            block.AppendLine($"// [UAssetAPI fallback] function {functionName}");
            block.AppendLine($"// Flags: {function.FunctionFlags}");
            block.AppendLine($"// LoadedProperties: {loadedPropertyCount}");
            block.AppendLine($"// ScriptBytecodeCount: {scriptCount}");
            block.AppendLine($"// ScriptBytecodeSize: {scriptSize}");
            block.AppendLine($"// ScriptBytecodeRawLength: {rawLength}");
            block.AppendLine($"// ScriptTokenPreview: {tokenPreview}");
            block.AppendLine($"void {functionName}()");
            block.AppendLine("{");
            block.AppendLine($"    // FunctionFlags: {function.FunctionFlags}");
            block.AppendLine("    // TODO: reconstruct body from ScriptTokenPreview + Blueprint JSON bytecode.");
            block.AppendLine("}");
            result.Add(block.ToString().TrimEnd());
        }
        return result;
    }

    private UAssetApiAsset LoadBlueprintAssetWithDependencyPreload(
        GameFile rootEntry,
        string stagedUassetPath,
        string tempDirectory,
        UAssetAPI.UnrealTypes.ObjectVersion objectVersion,
        UAssetAPI.UnrealTypes.ObjectVersionUE5 objectVersionUE5,
        List<UAssetAPI.CustomVersion> customVersions,
        UAssetApiUsmap? mappings,
        List<string> warnings)
    {
        var stagedDependencyKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var resolver = new ProviderAssetResolver(this);

        for (var iteration = 0; iteration < 3; iteration++)
        {
            mappings?.PathsAlreadyProcessedForSchemas.Clear();
            var preloadAsset = ReadBlueprintAsset(stagedUassetPath, objectVersion, objectVersionUE5, customVersions, mappings, UAssetAPI.CustomSerializationFlags.SkipLoadingExports, resolver);
            var missing = preloadAsset.OtherAssetsFailedToAccess?
                .Where(x => x != null)
                .Select(x => x.ToString())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (missing == null || missing.Count == 0)
                break;

            var stagedAny = false;
            foreach (var packageName in missing)
            {
                if (TryStageDependencyPackage(packageName, tempDirectory, stagedDependencyKeys))
                    stagedAny = true;
            }
            if (!stagedAny)
                break;
        }

        mappings?.PathsAlreadyProcessedForSchemas.Clear();
        var asset = ReadBlueprintAsset(stagedUassetPath, objectVersion, objectVersionUE5, customVersions, mappings, UAssetAPI.CustomSerializationFlags.None, resolver);
        var remaining = asset.OtherAssetsFailedToAccess?
            .Where(x => x != null)
            .Select(x => x.ToString())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (remaining is { Count: > 0 })
        {
            var preview = string.Join(", ", remaining.Take(12));
            var suffix = remaining.Count > 12 ? $" (+{remaining.Count - 12} more)" : string.Empty;
            warnings.Add($"{rootEntry.Path}: UAssetAPI could not access {remaining.Count} dependent package(s): {preview}{suffix}");
        }
        return asset;
    }

    private static UAssetApiAsset ReadBlueprintAsset(
        string stagedUassetPath,
        UAssetAPI.UnrealTypes.ObjectVersion objectVersion,
        UAssetAPI.UnrealTypes.ObjectVersionUE5 objectVersionUE5,
        List<UAssetAPI.CustomVersion> customVersions,
        UAssetApiUsmap? mappings,
        UAssetAPI.CustomSerializationFlags flags,
        UAssetAPI.IAssetResolver resolver)
    {
        var asset = new UAssetApiAsset(objectVersion, objectVersionUE5, customVersions, mappings, flags)
        {
            FilePath = stagedUassetPath,
            AssetResolver = resolver,
        };
        using var reader = asset.PathToReader(stagedUassetPath);
        asset.Read(reader);
        return asset;
    }

    private sealed class ProviderAssetResolver : UAssetAPI.IAssetResolver
    {
        private readonly BlueprintPseudoService _owner;
        private readonly ConcurrentDictionary<string, (byte[]? Uasset, byte[]? Uexp)?> _cache = new(StringComparer.OrdinalIgnoreCase);

        public ProviderAssetResolver(BlueprintPseudoService owner) => _owner = owner;

        public bool TryResolve(string packagePath, out byte[] uasset, out byte[] uexp)
        {
            var found = _cache.GetOrAdd(packagePath, _owner.ExtractPackageFiles);
            uasset = found?.Uasset!;
            uexp = found?.Uexp!;
            return found != null;
        }
    }

    private (byte[]? Uasset, byte[]? Uexp)? ExtractPackageFiles(string packagePath)
    {
        try
        {
            foreach (var candidate in BuildDependencyKeyCandidates(packagePath))
            {
                if (!Provider.Files.TryGetValue(candidate, out var file) || !Provider.TrySavePackage(file, out var assets))
                    continue;

                byte[]? uasset = null, uexp = null;
                foreach (var (path, bytes) in assets)
                {
                    var extension = Path.GetExtension(path);
                    if (extension.Equals(".uasset", StringComparison.OrdinalIgnoreCase) || extension.Equals(".umap", StringComparison.OrdinalIgnoreCase))
                        uasset = bytes;
                    else if (extension.Equals(".uexp", StringComparison.OrdinalIgnoreCase))
                        uexp = bytes;
                }
                if (uasset != null)
                    return (uasset, uexp);
            }
        }
        catch
        {
            // ignored; caller reports the UAssetAPI failure
        }
        return null;
    }

    private bool TryStageDependencyPackage(string packageName, string tempDirectory, HashSet<string> stagedDependencyKeys)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            return false;

        foreach (var candidate in BuildDependencyKeyCandidates(packageName))
        {
            if (stagedDependencyKeys.Contains(candidate))
                continue;
            if (!Provider.Files.TryGetValue(candidate, out var dependencyEntry))
                continue;
            if (!Provider.TrySavePackage(dependencyEntry, out var assets) || assets.Count == 0)
                continue;

            foreach (var kvp in assets)
            {
                var relativePath = kvp.Key.Replace('\\', '/').TrimStart('/');
                var absolutePath = Path.Combine(tempDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(absolutePath) ?? tempDirectory);
                File.WriteAllBytes(absolutePath, kvp.Value);
            }

            stagedDependencyKeys.Add(candidate);
            return true;
        }
        return false;
    }

    private IEnumerable<string> BuildDependencyKeyCandidates(string packageName)
    {
        var normalized = packageName.Trim().Trim('"').Replace('\\', '/');
        if (string.IsNullOrWhiteSpace(normalized) || normalized.StartsWith("/Script/", StringComparison.OrdinalIgnoreCase))
            yield break;

        var basePath = normalized;
        if (basePath.Contains('.'))
            basePath = basePath[..basePath.IndexOf('.')];
        basePath = basePath.Trim('/');
        if (string.IsNullOrWhiteSpace(basePath))
            yield break;

        var logical = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { basePath };
        if (basePath.StartsWith("Game/", StringComparison.OrdinalIgnoreCase))
        {
            var rest = basePath["Game/".Length..];
            logical.Add($"Content/{rest}");
            if (!string.IsNullOrWhiteSpace(Provider.ProjectName))
                logical.Add($"{Provider.ProjectName}/Content/{rest}");
        }

        foreach (var entry in logical)
        {
            foreach (var ext in new[] { ".uasset", ".umap" })
            {
                var suffix = $"{entry}{ext}";
                foreach (var key in Provider.Files.Keys)
                {
                    if (key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        yield return key;
                }
            }
        }
    }

    private bool TryStagePackage(GameFile entry, out string stagedUassetPath, out string tempDirectory, out string error)
    {
        stagedUassetPath = string.Empty;
        error = string.Empty;
        tempDirectory = Path.Combine(_session.CacheDirectory, "uassetapi", Guid.NewGuid().ToString("N"));
        if (!Provider.TrySavePackage(entry, out var assets) || assets.Count == 0)
        {
            error = "could not extract package bytes for UAssetAPI.";
            return false;
        }

        var expected = entry.Path.Replace('\\', '/').TrimStart('/');
        string? fallbackUasset = null;
        foreach (var kvp in assets)
        {
            var relative = kvp.Key.Replace('\\', '/').TrimStart('/');
            var absolute = Path.Combine(tempDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(absolute) ?? tempDirectory);
            File.WriteAllBytes(absolute, kvp.Value);

            if (relative.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) || relative.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
            {
                fallbackUasset ??= absolute;
                if (string.Equals(Path.GetFileName(relative), Path.GetFileName(expected), StringComparison.OrdinalIgnoreCase))
                    stagedUassetPath = absolute;
            }
        }

        if (string.IsNullOrEmpty(stagedUassetPath))
            stagedUassetPath = fallbackUasset ?? string.Empty;
        if (string.IsNullOrEmpty(stagedUassetPath))
        {
            error = "staged package did not contain a .uasset or .umap file.";
            TryDeleteDirectory(tempDirectory);
            return false;
        }
        return true;
    }

    private static void TryDeleteDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;
        try { Directory.Delete(path, true); } catch { }
    }

    private UAssetAPI.UnrealTypes.ObjectVersion ResolveObjectVersion(IPackage package)
    {
        var ue4Version = package.Summary.FileVersionUE.FileVersionUE4;
        if (ue4Version <= 0)
            ue4Version = Provider.Versions.Ver.FileVersionUE4;
        return (UAssetAPI.UnrealTypes.ObjectVersion) ue4Version;
    }

    private UAssetAPI.UnrealTypes.ObjectVersionUE5 ResolveObjectVersionUE5(IPackage package)
    {
        var ue5Version = package.Summary.FileVersionUE.FileVersionUE5;
        if (ue5Version < 0)
            ue5Version = Provider.Versions.Ver.FileVersionUE5;
        return (UAssetAPI.UnrealTypes.ObjectVersionUE5) ue5Version;
    }

    private List<UAssetAPI.CustomVersion> ResolveCustomVersions(
        IPackage package,
        UAssetAPI.UnrealTypes.ObjectVersion objectVersion,
        UAssetAPI.UnrealTypes.ObjectVersionUE5 objectVersionUE5)
    {
        var merged = new Dictionary<Guid, UAssetAPI.CustomVersion>();
        var guessedEngineVersion = UAssetApiAsset.GetEngineVersion(objectVersion, objectVersionUE5, null);
        if (guessedEngineVersion != UAssetAPI.UnrealTypes.EngineVersion.UNKNOWN)
        {
            foreach (var version in UAssetApiAsset.GetDefaultCustomVersionContainer(guessedEngineVersion))
                merged[version.Key] = version;
        }

        var source = package.Summary.CustomVersionContainer?.Versions;
        if (source == null || source.Length == 0)
            source = Provider.Versions.CustomVersions?.Versions;
        if (source == null || source.Length == 0)
            return merged.Values.ToList();

        foreach (var version in source)
        {
            var guid = UAssetAPI.UAPUtils.GUID(version.Key.A, version.Key.B, version.Key.C, version.Key.D);
            merged[guid] = new UAssetAPI.CustomVersion(guid, version.Version);
        }
        return merged.Values.ToList();
    }

    private UAssetApiUsmap? ResolveUsmap(List<string> warnings)
    {
        var candidates = new List<string>();
        if (Provider.MappingsContainer is FileJmapTypeMappingsProvider jmap)
        {
            if (EnsureJmapUsmapCache(jmap, warnings) is { } converted)
                candidates.Add(converted);
        }
        else if (Provider.MappingsContainer is FileUsmapTypeMappingsProvider usmap && File.Exists(usmap.FilePath))
        {
            candidates.Add(usmap.FilePath);
        }
        else if (!string.IsNullOrWhiteSpace(_session.Profile.UsmapPath) && File.Exists(_session.Profile.UsmapPath))
        {
            candidates.Add(_session.Profile.UsmapPath);
        }

        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { return new UAssetApiUsmap(path); }
            catch (Exception e)
            {
                warnings.Add($"Failed to load usmap for UAssetAPI from {path}: {e.Message}");
            }
        }
        return null;
    }

    private string? EnsureJmapUsmapCache(FileJmapTypeMappingsProvider jmap, List<string> warnings)
    {
        if (jmap.MappingsForGame is not { } mappings || !File.Exists(jmap.FilePath))
            return null;

        var source = new FileInfo(jmap.FilePath);
        var dir = Path.Combine(_session.CacheDirectory, "mappings");
        Directory.CreateDirectory(dir);
        var cachePath = Path.Combine(dir, $"{source.Name}.{source.Length:x}{source.LastWriteTimeUtc.Ticks:x}.usmap");

        lock (JmapCacheLock)
        {
            if (File.Exists(cachePath) && new FileInfo(cachePath).Length > 0)
                return cachePath;
            try
            {
                UsmapWriter.Write(mappings, cachePath);
                return cachePath;
            }
            catch (Exception e)
            {
                warnings.Add($"Failed to convert jmap mappings '{source.Name}' to usmap: {e.Message}");
                return null;
            }
        }
    }
}
