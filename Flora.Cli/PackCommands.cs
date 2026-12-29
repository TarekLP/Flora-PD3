using System;
using System.IO;
using Flora.Core.Packing;
using Flora.Core.Results;
using Newtonsoft.Json;

namespace Flora.Cli;

internal static class PackCommands
{
    public static int Build(CliContext ctx, ParsedArgs args)
    {
        CliParser.ValidateAllowed(args, new[] { "manifest" }, Array.Empty<string>());
        var projectArg = CliParser.RequireSinglePositional(args, 2, "project.florapack");
        var projectFile = Path.GetFullPath(projectArg);
        if (!File.Exists(projectFile))
            throw new CliException($"Pack project file does not exist: {projectFile}");

        PackProject project;
        try
        {
            project = PackProject.Load(projectFile);
        }
        catch (Exception e) when (e is FileNotFoundException or JsonException or InvalidDataException or IOException or FormatException)
        {
            throw new CliException($"Failed to load pack project '{projectFile}': {e.Message}", ExitCodes.UsageError);
        }

        string outputPath;
        var outputFlag = args.Value("output");
        if (outputFlag != null)
        {
            if (outputFlag.Length == 0)
                throw new CliException("Option '--output' requires a value.");
            if (outputFlag == "-")
                throw new CliException("pack build requires --output <file.pak>; '-' (stdout) is not supported.");
            outputPath = Path.GetFullPath(outputFlag);
        }
        else if (!string.IsNullOrWhiteSpace(project.Settings.OutputPath))
        {
            var configured = project.Settings.OutputPath;
            outputPath = Path.IsPathRooted(configured)
                ? Path.GetFullPath(configured)
                : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(projectFile)!, configured));
        }
        else
        {
            outputPath = Path.ChangeExtension(projectFile, ".pak");
        }

        if (Directory.Exists(outputPath))
            throw new CliException($"Output path is a directory; pack build expects a .pak file path: {outputPath}");

        PackBuildResult result;
        try
        {
            result = PackBuildService.Build(project, outputPath);
        }
        catch (Exception e) when (e is InvalidOperationException or FileNotFoundException)
        {
            throw new CliException(e.Message, ExitCodes.UsageError);
        }
        catch (Exception e)
        {
            throw new CliException($"Failed to build pak: {e.GetType().Name}: {e.Message}", ExitCodes.RuntimeError);
        }

        ctx.Progress($"built {result.PakPath} ({result.FileCount} files, {result.PakSize} bytes)");

        var manifest = new RunManifest
        {
            Command = "pack.build",
            Profile = null,
            Output = result.PakPath,
            Items =
            {
                new ManifestItem
                {
                    Package = projectFile.Replace('\\', '/'),
                    Object = project.Name,
                    Type = "Pak",
                    Status = ManifestStatus.Exported,
                    Files = { result.PakPath.Replace('\\', '/') },
                },
            },
        };

        return CliCommon.FinishManifest(ctx, args, manifest, () =>
        {
            Console.Out.WriteLine(result.PakPath);
        });
    }
}
