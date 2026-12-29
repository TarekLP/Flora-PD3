using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using Flora.Core.Results;
using Flora.Core.Session;

namespace Flora.Core.Extraction;

public sealed class AssetExtractionService
{
    private readonly FloraProviderSession _session;
    private readonly Action<string>? _progress;
    private readonly Action<string>? _warn;

    public AssetExtractionService(FloraProviderSession session, Action<string>? progress = null, Action<string>? warn = null)
    {
        _session = session;
        _progress = progress;
        _warn = warn;
    }

    private static readonly object PackageLock = new();

    private sealed class WorkItem
    {
        public SelectedPackage Package { get; init; } = null!;
        public UObject? Export { get; init; }
        public string ObjectName { get; init; } = "";
        public string TypeName { get; init; } = "";
    }

    public RunManifest Extract(
        AssetKind kind,
        IEnumerable<string> sources,
        IEnumerable<string>? includes,
        IEnumerable<string>? excludes,
        ExtractionOptions options,
        string commandName)
    {
        var manifest = new RunManifest
        {
            Command = commandName,
            Profile = _session.Profile.Name,
            Output = Path.GetFullPath(options.OutputDirectory),
        };

        var selector = new AssetSelector(_session, includeLooseAudio: kind == AssetKind.Audio);
        var packages = selector.Resolve(sources, includes, excludes);

        var work = new List<WorkItem>();
        var preselectedItems = new List<ManifestItem>();

        foreach (var package in packages)
        {
            var addedBefore = work.Count;
            var failedItemsBefore = preselectedItems.Count;
            var exportErrors = new List<(int Index, string Error)>();

            if (!package.Entry.IsUePackage)
            {
                if (kind == AssetKind.Audio && AudioExporter.IsLooseAudioFile(package.Entry))
                {
                    work.Add(new WorkItem
                    {
                        Package = package,
                        Export = null,
                        ObjectName = package.Entry.Name,
                        TypeName = "RawAudio",
                    });
                }
            }
            else
            {
                IPackage loaded;
                try
                {
                    lock (PackageLock)
                    {
                        loaded = _session.Provider.LoadPackage(package.Entry);
                    }
                }
                catch (Exception e)
                {
                    preselectedItems.Add(new ManifestItem
                    {
                        Package = package.PackagePath,
                        Object = package.Entry.NameWithoutExtension,
                        Status = ManifestStatus.Failed,
                        Error = $"failed to load package: {e.GetType().Name}: {e.Message}",
                    });
                    continue;
                }

                var exports = new List<UObject>();
                lock (PackageLock)
                {
                    for (var i = 0; i < loaded.ExportsLazy.Length; i++)
                    {
                        var lazy = loaded.ExportsLazy[i];
                        try
                        {
                            var obj = lazy.Value;
                            if (obj != null)
                                exports.Add(obj);
                        }
                        catch (Exception e)
                        {
                            exportErrors.Add((i, $"{e.GetType().Name}: {e.Message}"));
                        }
                    }
                }

                if (package.ExplicitObject != null)
                {
                    exports = exports
                        .Where(e => string.Equals(e.Name, package.ExplicitObject, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                }

                for (var i = 0; i < exports.Count; i++)
                {
                    var export = exports[i];
                    if (!Matches(kind, export))
                        continue;
                    work.Add(new WorkItem
                    {
                        Package = package,
                        Export = export,
                        ObjectName = export.Name,
                        TypeName = export.GetType().Name,
                    });
                }
            }

            if (package.Explicit && work.Count == addedBefore && preselectedItems.Count == failedItemsBefore)
            {
                var detail = exportErrors.Count > 0
                    ? $" ({exportErrors.Count} export(s) could not be loaded: {exportErrors[0].Error})"
                    : string.Empty;
                preselectedItems.Add(new ManifestItem
                {
                    Package = package.PackagePath,
                    Object = package.ExplicitObject ?? package.Entry.NameWithoutExtension,
                    Status = ManifestStatus.Skipped,
                    Error = package.ExplicitObject != null
                        ? $"export '{package.ExplicitObject}' was not found or is not a {KindLabel(kind)} export{detail}"
                        : $"package contains no {KindLabel(kind)} exports{detail}",
                });
            }
        }

        if (options.DryRun)
        {
            foreach (var item in work)
            {
                manifest.Items.Add(new ManifestItem
                {
                    Package = item.Package.PackagePath,
                    Object = item.ObjectName,
                    Type = item.TypeName,
                    Status = ManifestStatus.Matched,
                });
            }
            manifest.Items.AddRange(preselectedItems);
        }
        else if (work.Count > 0 || preselectedItems.Any(i => i.Status == ManifestStatus.Failed))
        {
            Directory.CreateDirectory(options.OutputDirectory);
            var results = RunWork(kind, work, options);
            manifest.Items.AddRange(results);
            manifest.Items.AddRange(preselectedItems);
        }
        else
        {
            manifest.Items.AddRange(preselectedItems);
        }

        manifest.Items = manifest.Items
            .OrderBy(i => i.Package, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Package, StringComparer.Ordinal)
            .ThenBy(i => i.Object ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Object ?? string.Empty, StringComparer.Ordinal)
            .ToList();

        foreach (var item in manifest.Items)
        {
            foreach (var warning in item.Warnings)
                _warn?.Invoke(warning);
        }

        manifest.Recalculate();
        manifest.Ok = manifest.Summary.Failed == 0 && manifest.Summary.Skipped == 0;
        return manifest;
    }

    private List<ManifestItem> RunWork(AssetKind kind, List<WorkItem> work, ExtractionOptions options)
    {
        if (work.Count == 0)
            return new List<ManifestItem>();

        var results = new ConcurrentDictionary<int, ManifestItem>();
        var stop = 0;

        void Process(int index)
        {
            if (Volatile.Read(ref stop) != 0)
                return;

            var item = work[index];
            _progress?.Invoke($"exporting {item.Package.PackagePath} [{item.ObjectName}]");

            ExportOutcome outcome;
            try
            {
                outcome = kind switch
                {
                    AssetKind.Mesh => MeshExporter.Export(_session, item.Package, (USkeletalMesh) item.Export!, options),
                    AssetKind.Texture => TextureExporter.Export(_session, item.Package, (UTexture) item.Export!, options),
                    AssetKind.Audio => item.Export != null
                        ? AudioExporter.Export(_session, item.Package, item.Export, options)
                        : AudioExporter.ExportRawFile(_session, item.Package, options),
                    _ => new ExportOutcome { Error = $"unsupported asset kind {kind}" },
                };
            }
            catch (Exception e)
            {
                outcome = new ExportOutcome { Error = $"{e.GetType().Name}: {e.Message}" };
            }

            var manifestItem = new ManifestItem
            {
                Package = item.Package.PackagePath,
                Object = item.ObjectName,
                Type = item.TypeName,
                Status = outcome.Success ? ManifestStatus.Exported : ManifestStatus.Failed,
                Error = outcome.Error,
            };
            manifestItem.Files.AddRange(outcome.Files);
            manifestItem.Warnings.AddRange(outcome.Warnings);
            results[index] = manifestItem;

            if (!outcome.Success && options.FailFast)
                Interlocked.Exchange(ref stop, 1);
        }

        var jobs = kind == AssetKind.Mesh ? 1 : Math.Max(1, options.Jobs);
        if (jobs <= 1 || work.Count <= 1)
        {
            for (var i = 0; i < work.Count; i++)
            {
                Process(i);
                if (Volatile.Read(ref stop) != 0)
                    break;
            }
        }
        else
        {
            Parallel.For(0, work.Count, new ParallelOptions { MaxDegreeOfParallelism = jobs }, Process);
        }

        var ordered = new List<ManifestItem>();
        for (var i = 0; i < work.Count; i++)
        {
            if (results.TryGetValue(i, out var result))
                ordered.Add(result);
            if (Volatile.Read(ref stop) != 0 && !results.ContainsKey(i))
                break;
        }
        return ordered;
    }

    public static bool Matches(AssetKind kind, UObject export) => kind switch
    {
        AssetKind.Mesh => export is USkeletalMesh,
        AssetKind.Texture => export is UTexture,
        AssetKind.Audio => AudioExporter.IsAudioExport(export),
        _ => false,
    };

    private static string KindLabel(AssetKind kind) => kind switch
    {
        AssetKind.Mesh => "skeletal mesh",
        AssetKind.Texture => "texture",
        AssetKind.Audio => "audio",
        _ => kind.ToString(),
    };
}
