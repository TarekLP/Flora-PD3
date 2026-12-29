using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse_Conversion.Meshes;
using CUE4Parse_Conversion.Textures;
using Flora.Core.Extraction;
using Flora.Core.Results;

namespace Flora.Cli;

internal static class ExtractCommands
{
    public static int Run(CliContext ctx, ParsedArgs args, AssetKind kind)
    {
        var kindName = kind switch
        {
            AssetKind.Mesh => "mesh",
            AssetKind.Texture => "texture",
            AssetKind.Audio => "audio",
            _ => throw new CliException("Unsupported extract kind."),
        };

        var allowedValues = new List<string> { "include", "exclude", "from-file", "jobs", "manifest" };
        var allowedFlags = new List<string> { "dry-run", "fail-fast" };
        switch (kind)
        {
            case AssetKind.Mesh:
                allowedValues.AddRange(new[] { "format", "lod" });
                allowedFlags.AddRange(new[] { "materials", "no-materials", "morph-targets", "no-morph-targets" });
                break;
            case AssetKind.Texture:
                allowedValues.Add("format");
                allowedFlags.AddRange(new[] { "hdr", "no-hdr" });
                break;
            case AssetKind.Audio:
                allowedFlags.Add("raw");
                break;
        }
        CliParser.ValidateAllowed(args, allowedValues, allowedFlags);

        var outputValue = args.Value("output");
        if (string.IsNullOrWhiteSpace(outputValue))
            throw new CliException("Missing required option --output <dir>.");
        if (outputValue == "-")
            throw new CliException("extract requires --output <dir>; '-' (stdout) is not supported.");
        var outputDirectory = Path.GetFullPath(outputValue);
        if (File.Exists(outputDirectory))
            throw new CliException($"Output path is a file; extract requires a directory: {outputDirectory}");

        var sources = BuildSources(args, 2);
        if (sources.Count == 0)
            throw new CliException($"At least one <source> selector is required for extract {kindName}.");

        if (kind == AssetKind.Mesh && args.HasFlag("materials") && args.HasFlag("no-materials"))
            throw new CliException("Options --materials and --no-materials cannot be combined.");
        if (kind == AssetKind.Mesh && args.HasFlag("morph-targets") && args.HasFlag("no-morph-targets"))
            throw new CliException("Options --morph-targets and --no-morph-targets cannot be combined.");
        if (kind == AssetKind.Texture && args.HasFlag("hdr") && args.HasFlag("no-hdr"))
            throw new CliException("Options --hdr and --no-hdr cannot be combined.");

        var options = new ExtractionOptions
        {
            OutputDirectory = outputDirectory,
            Jobs = CliCommon.ParsePositiveInt(args, "jobs", Math.Clamp(Environment.ProcessorCount, 1, 4)),
            DryRun = args.HasFlag("dry-run"),
            FailFast = args.HasFlag("fail-fast"),
        };

        switch (kind)
        {
            case AssetKind.Mesh:
                options.MeshFormat = ParseMeshFormat(args.Value("format"));
                options.LodFormat = ParseLodFormat(args.Value("lod"));
                options.ExportMaterials = !args.HasFlag("no-materials");
                options.ExportMorphTargets = !args.HasFlag("no-morph-targets");
                break;
            case AssetKind.Texture:
                options.TextureFormat = ParseTextureFormat(args.Value("format"));
                options.Hdr = !args.HasFlag("no-hdr");
                break;
            case AssetKind.Audio:
                options.RawAudio = args.HasFlag("raw");
                break;
        }

        var profile = CliCommon.LoadEffectiveProfile(args);
        using var session = CliCommon.OpenSession(args, profile, ctx);

        RunManifest manifest;
        try
        {
            var service = new AssetExtractionService(session, progress: ctx.Progress);
            manifest = service.Extract(kind, sources, args.AllValues("include"), args.AllValues("exclude"), options, $"extract.{kindName}");
        }
        catch (AssetSelectorException e)
        {
            throw new CliException(e.Message, ExitCodes.NoMatches);
        }

        return CliCommon.FinishManifest(ctx, args, manifest, () =>
        {
            if (options.DryRun)
            {
                foreach (var item in manifest.Items.Where(i => i.Status == ManifestStatus.Matched))
                {
                    if (!string.IsNullOrEmpty(item.Object))
                        Console.Out.WriteLine($"{item.Package}\t{item.Object}\t{item.Type}");
                    else
                        Console.Out.WriteLine(item.Package);
                }
            }
            else
            {
                foreach (var item in manifest.Items.Where(i => i.Status == ManifestStatus.Exported))
                {
                    foreach (var file in item.Files)
                        Console.Out.WriteLine(file);
                }
            }
        });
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

    private static EMeshFormat ParseMeshFormat(string? value)
    {
        if (value == null)
            return EMeshFormat.Gltf2;
        return value.Trim().ToLowerInvariant() switch
        {
            "gltf" or "gltf2" => EMeshFormat.Gltf2,
            "ueformat" => EMeshFormat.UEFormat,
            "fbx" => EMeshFormat.FBX,
            "obj" => EMeshFormat.OBJ,
            "actorx" => EMeshFormat.ActorX,
            _ => throw new CliException($"Invalid --format '{value}'. Expected gltf, ueformat, fbx, obj, or actorx."),
        };
    }

    private static ELodFormat ParseLodFormat(string? value)
    {
        if (value == null)
            return ELodFormat.FirstLod;
        return value.Trim().ToLowerInvariant() switch
        {
            "first" or "firstlod" => ELodFormat.FirstLod,
            "all" or "alllods" => ELodFormat.AllLods,
            _ => throw new CliException($"Invalid --lod '{value}'. Expected first or all."),
        };
    }

    private static ETextureFormat ParseTextureFormat(string? value)
    {
        if (value == null)
            return ETextureFormat.Png;
        return value.Trim().ToLowerInvariant() switch
        {
            "png" => ETextureFormat.Png,
            "jpeg" or "jpg" => ETextureFormat.Jpeg,
            "tga" => ETextureFormat.Tga,
            "dds" => ETextureFormat.Dds,
            _ => throw new CliException($"Invalid --format '{value}'. Expected png, jpeg, tga, or dds."),
        };
    }
}
