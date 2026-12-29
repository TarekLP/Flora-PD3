using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Flora.Core.Blueprints;
using Flora.Core.Extraction;
using Flora.Core.Results;

namespace Flora.Cli;

internal static class BlueprintCommands
{
    private sealed record BlueprintWork(SelectedPackage Package);

    public static int Run(CliContext ctx, ParsedArgs args, bool t3d)
    {
        var allowedValues = new List<string> { "include", "exclude", "from-file", "jobs", "manifest" };
        var allowedFlags = new List<string> { "dry-run", "fail-fast" };
        if (!t3d)
            allowedFlags.AddRange(new[] { "no-parents", "no-uassetapi" });
        CliParser.ValidateAllowed(args, allowedValues, allowedFlags);

        var sources = BuildSources(args, 2);
        if (sources.Count == 0)
            throw new CliException($"At least one <source> selector is required for blueprint {(t3d ? "t3d" : "pseudo")}.");

        var jobs = CliCommon.ParsePositiveInt(args, "jobs", Math.Clamp(Environment.ProcessorCount, 1, 4));
        var dryRun = args.HasFlag("dry-run");
        var failFast = args.HasFlag("fail-fast");
        var includeParents = !args.HasFlag("no-parents");
        var useUAssetApi = !args.HasFlag("no-uassetapi");

        var profile = CliCommon.LoadEffectiveProfile(args);
        using var session = CliCommon.OpenSession(args, profile, ctx);

        var selector = new AssetSelector(session);
        List<SelectedPackage> packages;
        try
        {
            packages = selector.Resolve(sources, args.AllValues("include"), args.AllValues("exclude"));
        }
        catch (AssetSelectorException e)
        {
            throw new CliException(e.Message, ExitCodes.NoMatches);
        }

        var manifest = new RunManifest
        {
            Command = t3d ? "blueprint.t3d" : "blueprint.pseudo",
            Profile = profile.Name,
        };

        var outputValue = args.Value("output");
        var singleMode = packages.Count == 1 && packages[0].Explicit;

        bool stdoutMode;
        string? singleFile = null;
        string? outputDirectory = null;

        if (singleMode)
        {
            if (string.IsNullOrEmpty(outputValue) || outputValue == "-")
            {
                stdoutMode = true;
            }
            else
            {
                stdoutMode = false;
                var full = Path.GetFullPath(outputValue);
                if (Directory.Exists(full) || outputValue.EndsWith("/", StringComparison.Ordinal) || outputValue.EndsWith("\\", StringComparison.Ordinal))
                    throw new CliException($"Single blueprint output must be a file path (or '-' for stdout); use a directory for multiple inputs: {full}");
                singleFile = full;
            }
        }
        else
        {
            stdoutMode = false;
            if (packages.Count == 0)
            {
                // No matches: output is optional and reported as given.
            }
            else if (string.IsNullOrEmpty(outputValue) || outputValue == "-")
            {
                throw new CliException("Multiple blueprint inputs require --output <dir>.");
            }
            else
            {
                outputDirectory = Path.GetFullPath(outputValue);
                if (File.Exists(outputDirectory))
                    throw new CliException($"Output path exists as a file; multiple blueprint inputs require a directory: {outputDirectory}");
            }
        }

        if (packages.Count == 0)
        {
            if (!string.IsNullOrEmpty(outputValue) && outputValue != "-")
                manifest.Output = Path.GetFullPath(outputValue);
            return CliCommon.FinishManifest(ctx, args, manifest);
        }

        // Probe which packages are blueprints; never decompile during probing.
        var work = new List<BlueprintWork>();
        foreach (var package in packages)
        {
            var probe = BlueprintClassifier.Probe(session, package);
            if (probe.IsBlueprint)
            {
                work.Add(new BlueprintWork(package));
                continue;
            }

            var skipped = new ManifestItem
            {
                Package = package.PackagePath,
                Object = package.Entry.NameWithoutExtension,
                Status = ManifestStatus.Skipped,
            };
            if (package.Explicit)
            {
                skipped.Error = "package is not a blueprint" + (probe.Error != null ? $": {probe.Error}" : string.Empty);
            }
            else if (probe.Error != null)
            {
                skipped.Warnings.Add($"{package.PackagePath}: package skipped during blueprint probe ({probe.Error})");
            }
            manifest.Items.Add(skipped);
        }

        if (singleMode && stdoutMode && !dryRun && work.Count > 0 && ctx.Json)
            throw new CliException("--json requires --output <file> when exporting a single blueprint (stdout would carry both the blueprint and the JSON manifest).");

        if (singleMode)
            manifest.Output = stdoutMode ? null : singleFile;
        else
            manifest.Output = outputDirectory;

        if (dryRun)
        {
            foreach (var item in work)
            {
                manifest.Items.Add(new ManifestItem
                {
                    Package = item.Package.PackagePath,
                    Object = item.Package.Entry.NameWithoutExtension,
                    Type = "Blueprint",
                    Status = ManifestStatus.Matched,
                });
            }
            return CliCommon.FinishManifest(ctx, args, manifest, () =>
            {
                foreach (var item in manifest.Items
                             .Where(i => i.Status == ManifestStatus.Matched)
                             .OrderBy(i => i.Package, StringComparer.OrdinalIgnoreCase))
                {
                    Console.Out.WriteLine(item.Package);
                }
            });
        }

        if (work.Count == 0)
        {
            SortItems(manifest);
            return CliCommon.FinishManifest(ctx, args, manifest);
        }

        var results = new ManifestItem?[work.Count];
        var stdoutTexts = new string?[work.Count];
        var stop = 0;
        var extension = t3d ? ".t3d" : ".cpp";

        void Process(int index)
        {
            if (Volatile.Read(ref stop) != 0)
                return;

            var item = work[index];
            ctx.Progress($"{(t3d ? "exporting t3d" : "decompiling pseudo")} {item.Package.PackagePath}");

            var manifestItem = new ManifestItem
            {
                Package = item.Package.PackagePath,
                Object = item.Package.Entry.NameWithoutExtension,
                Type = "Blueprint",
                Status = ManifestStatus.Failed,
            };

            try
            {
                string text;
                IReadOnlyList<string> warnings;
                bool isBlueprint;
                int? graphs = null;

                if (t3d)
                {
                    var service = new BlueprintT3DService(session);
                    var result = service.Export(item.Package.Entry);
                    text = result.Text;
                    warnings = result.Warnings;
                    isBlueprint = result.IsBlueprint;
                    graphs = result.GraphCount;
                }
                else
                {
                    var service = new BlueprintPseudoService(session, includeParents, useUAssetApi);
                    var result = service.Decompile(item.Package.Entry);
                    text = result.Text;
                    warnings = result.Warnings;
                    isBlueprint = result.IsBlueprint;
                }

                manifestItem.Warnings.AddRange(warnings);
                manifestItem.Graphs = graphs;

                if (!isBlueprint)
                {
                    manifestItem.Status = ManifestStatus.Skipped;
                    manifestItem.Error = "package is not a blueprint";
                }
                else if (string.IsNullOrEmpty(text))
                {
                    if (t3d)
                    {
                        manifestItem.Status = ManifestStatus.Skipped;
                        manifestItem.Error = "blueprint has no exportable graphs";
                    }
                    else
                    {
                        manifestItem.Status = ManifestStatus.Failed;
                        manifestItem.Error = "decompiler produced no text";
                    }
                }
                else
                {
                    if (singleMode)
                    {
                        if (stdoutMode)
                        {
                            stdoutTexts[index] = text;
                        }
                        else
                        {
                            var dir = Path.GetDirectoryName(singleFile!);
                            if (!string.IsNullOrEmpty(dir))
                                Directory.CreateDirectory(dir);
                            File.WriteAllText(singleFile!, text);
                            manifestItem.Files.Add(singleFile!.Replace('\\', '/'));
                        }
                    }
                    else
                    {
                        var relative = AssetSelector.PackageToOutputRelative(item.Package.PackagePath) + extension;
                        var absolute = ExportPaths.ToAbsolute(outputDirectory!, relative);
                        ExportPaths.EnsureParentDirectory(absolute);
                        File.WriteAllText(absolute, text);
                        manifestItem.Files.Add(relative);
                    }
                    manifestItem.Status = ManifestStatus.Exported;
                }
            }
            catch (Exception e)
            {
                manifestItem.Status = ManifestStatus.Failed;
                manifestItem.Error = $"{e.GetType().Name}: {e.Message}";
            }

            if (manifestItem.Status == ManifestStatus.Failed && failFast)
                Interlocked.Exchange(ref stop, 1);

            results[index] = manifestItem;
        }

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

        var orderedResults = results.Where(r => r != null).Select(r => r!).ToList();
        manifest.Items.AddRange(orderedResults);
        SortItems(manifest);

        // For single-stdout mode, emit the payload before any stderr diagnostics and before Finish.
        if (singleMode && stdoutMode && stdoutTexts[0] is { } stdoutText)
        {
            Console.Out.Write(stdoutText);
            if (!stdoutText.EndsWith("\n", StringComparison.Ordinal))
                Console.Out.WriteLine();
        }

        return CliCommon.FinishManifest(ctx, args, manifest, () =>
        {
            if (singleMode)
            {
                if (!stdoutMode && manifest.Items.Any(i => i.Status == ManifestStatus.Exported))
                    Console.Out.WriteLine(singleFile);
                return;
            }

            foreach (var item in manifest.Items.Where(i => i.Status == ManifestStatus.Exported))
            {
                foreach (var file in item.Files)
                    Console.Out.WriteLine(file);
            }
        });
    }

    private static void SortItems(RunManifest manifest)
    {
        manifest.Items = manifest.Items
            .OrderBy(i => i.Package, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Package, StringComparer.Ordinal)
            .ThenBy(i => i.Object ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> BuildSources(ParsedArgs args, int skip)
    {
        var sources = CliParser.RemainingPositionals(args, skip);
        foreach (var fromFile in args.AllValues("from-file"))
        {
            if (fromFile.Length == 0)
                throw new CliException("Option '--from-file' requires a value.");
            try
            {
                sources.AddRange(AssetSelector.ReadSourcesFile(fromFile));
            }
            catch (AssetSelectorException e)
            {
                throw new CliException(e.Message, ExitCodes.UsageError);
            }
        }
        return sources;
    }
}
