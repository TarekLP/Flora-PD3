using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Versions;
using Flora.Core.Profiles;
using Flora.Core.Results;
using Flora.Core.Session;
using Newtonsoft.Json;

namespace Flora.Cli;

internal sealed class CliContext
{
    public bool Json { get; init; }
    public bool Quiet { get; init; }
    public bool Verbose { get; init; }

    public void Progress(string message)
    {
        if (!Quiet)
            Console.Error.WriteLine(message);
    }

    public void Warn(string message)
    {
        Console.Error.WriteLine("warning: " + message);
    }

    public void Error(string message)
    {
        Console.Error.WriteLine("error: " + message);
    }

    public void VerboseLog(string message)
    {
        if (Verbose)
            Console.Error.WriteLine(message);
    }
}

internal static class CliCommon
{
    public static CliContext CreateContext(ParsedArgs args) => new()
    {
        Json = args.HasFlag("json"),
        Quiet = args.HasFlag("quiet"),
        Verbose = args.HasFlag("verbose"),
    };

    public static FloraProfile LoadEffectiveProfile(ParsedArgs args, bool applyOverrides = true)
    {
        var name = args.Value("profile");
        if (string.IsNullOrWhiteSpace(name))
            throw new CliException("Missing required option --profile <NAME>.");
        return LoadEffectiveProfileByName(name, args, applyOverrides);
    }

    public static FloraProfile LoadEffectiveProfileByName(string name, ParsedArgs args, bool applyOverrides = true)
    {
        FloraProfile profile;
        try
        {
            var flagDir = args.Value("profiles-dir");
            if (flagDir != null && flagDir.Length == 0)
                throw new CliException("Option '--profiles-dir' requires a value.");
            profile = ProfileResolver.Load(name, flagDir);
        }
        catch (ProfileException e)
        {
            throw new CliException(e.Message, ExitCodes.UsageError);
        }

        if (!applyOverrides)
            return profile;

        try
        {
            string? gameDir = args.Value("game-dir");
            if (!string.IsNullOrWhiteSpace(gameDir))
            {
                gameDir = Path.GetFullPath(gameDir);
                if (!Directory.Exists(gameDir))
                    throw new CliException($"Game directory does not exist: {gameDir}");
            }

            EGame? ueVersion = null;
            if (args.Value("ue-version") is { Length: > 0 } ue)
                ueVersion = ProfileResolver.ParseUeVersion(ue);

            ETexturePlatform? platform = null;
            if (args.Value("texture-platform") is { Length: > 0 } tex)
                platform = ProfileResolver.ParseTexturePlatform(tex);

            var usmap = ResolveOverrideMappings(args.Value("usmap"), "--usmap", allowJmapExtension: true);
            var jmap = ResolveOverrideMappings(args.Value("jmap"), "--jmap", allowJmapExtension: false);

            return profile.WithOverrides(gameDir, ueVersion, platform, usmap, jmap);
        }
        catch (ProfileException e)
        {
            throw new CliException(e.Message, ExitCodes.UsageError);
        }
    }

    private static string? ResolveOverrideMappings(string? value, string optionName, bool allowJmapExtension)
    {
        if (value == null)
            return null;
        if (value.Length == 0)
            throw new CliException($"Option '{optionName}' requires a value.");
        var full = Path.GetFullPath(value);
        if (!File.Exists(full))
            throw new CliException($"Mappings file for {optionName} does not exist: {full}");
        var ext = Path.GetExtension(full);
        var ok = ext.Equals(".usmap", StringComparison.OrdinalIgnoreCase) ||
                 (allowJmapExtension && ext.Equals(".jmap", StringComparison.OrdinalIgnoreCase));
        if (!ok)
            throw new CliException(optionName == "--jmap"
                ? $"Mappings file for {optionName} must be a .jmap file: {full}"
                : $"Mappings file for {optionName} must be a .usmap or .jmap file: {full}");
        return full;
    }

    public static string? ResolveCacheDirectory(ParsedArgs args)
    {
        var value = args.Value("cache-dir");
        if (value == null)
            return null;
        if (value.Length == 0)
            throw new CliException("Option '--cache-dir' requires a value.");
        return Path.GetFullPath(value);
    }

    public static FloraProviderSession OpenSession(ParsedArgs args, FloraProfile profile, CliContext ctx)
    {
        var cache = ResolveCacheDirectory(args);
        try
        {
            return FloraProviderSession.Open(profile, cache);
        }
        catch (ProfileException e)
        {
            throw new CliException(e.Message, ExitCodes.UsageError);
        }
        catch (Exception e)
        {
            throw new CliException($"Failed to open provider for profile '{profile.Name}': {e.Message}", ExitCodes.RuntimeError);
        }
    }

    public static int ParsePositiveInt(ParsedArgs args, string optionName, int defaultValue)
    {
        var value = args.Value(optionName);
        if (value == null)
            return defaultValue;
        if (!int.TryParse(value, out var parsed) || parsed < 1 || parsed > 64)
            throw new CliException($"Option '--{optionName}' requires an integer between 1 and 64 (got '{value}').");
        return parsed;
    }

    public static int FinishManifest(CliContext ctx, ParsedArgs args, RunManifest manifest, Action? humanOutput = null)
    {
        var failed = manifest.Items.Any(i => i.Status == ManifestStatus.Failed);
        var skippedWithError = manifest.Items.Any(i => i.Status == ManifestStatus.Skipped && !string.IsNullOrEmpty(i.Error));
        var produced = manifest.Items.Any(i => i.Status is ManifestStatus.Exported or ManifestStatus.Matched);

        var exitCode = failed || skippedWithError
            ? ExitCodes.PartialFailure
            : produced
                ? ExitCodes.Success
                : ExitCodes.NoMatches;

        manifest.Recalculate();
        manifest.Ok = exitCode == ExitCodes.Success;

        foreach (var warning in manifest.Warnings)
            ctx.Warn(warning);
        foreach (var item in manifest.Items)
        {
            foreach (var warning in item.Warnings)
                ctx.Warn(warning);
            if (item.Status == ManifestStatus.Failed && !string.IsNullOrEmpty(item.Error))
                ctx.Error($"{item.Package}: {item.Error}");
            else if (item.Status == ManifestStatus.Skipped && !string.IsNullOrEmpty(item.Error))
                ctx.Warn($"{item.Package}: {item.Error}");
        }

        var manifestPath = args.Value("manifest");
        if (manifestPath != null)
        {
            if (manifestPath.Length == 0)
                throw new CliException("Option '--manifest' requires a value.");
            try
            {
                manifest.WriteTo(manifestPath);
            }
            catch (Exception e)
            {
                throw new CliException($"Failed to write manifest '{manifestPath}': {e.Message}", ExitCodes.RuntimeError);
            }
        }

        if (ctx.Json)
            Console.Out.WriteLine(manifest.ToJson());
        else
            humanOutput?.Invoke();

        return exitCode;
    }

    public static string HelpText => """
        flora - headless Flora asset extraction, blueprint export and pak building

        Usage:
          flora [global options] profile list [--json]
          flora [global options] profile show <NAME> [--show-secrets] [--json]
          flora [global options] profile validate <NAME> [--deep] [--json]
          flora [global options] extract mesh <source>... --output <dir> [options]
          flora [global options] extract texture <source>... --output <dir> [options]
          flora [global options] extract audio <source>... --output <dir> [options]
          flora [global options] blueprint pseudo <source>... [--output <path>|-] [options]
          flora [global options] blueprint t3d <source>... [--output <path>|-] [options]
          flora [global options] pack build <project.florapack> [--output <pak>] [--json]

        Global options:
          -p, --profile <NAME>          Profile name (loads <profiles-dir>/<NAME>.json)
              --profiles-dir <DIR>      Override profiles directory (else FLORA_PROFILES, else ~/.tarek/Flora/profiles)
          -o, --output <PATH>           Output directory/file (command specific)
              --cache-dir <DIR>         Cache directory (default %LOCALAPPDATA%/Flora/CliCache)
              --game-dir <DIR>          Override profile gameDirectory
              --ue-version <EGame>      Override profile ueVersion (e.g. GAME_UE4_27, GAME_UE5_3)
              --texture-platform <PLAT> Override profile texturePlatform (DesktopMobile, XboxAndPlaystation, NintendoSwitch)
              --usmap <FILE>            Override profile usmap mapping file
              --jmap <FILE>             Override profile jmap mapping file
              --json                    Emit a machine-readable JSON manifest on stdout
          -q, --quiet                   Suppress progress output
          -v, --verbose                 Extra diagnostics on stderr
          -h, --help                    Show this help
              --version                 Show version

        Source selectors (assets and blueprints):
          /Game/.../Package              Exact package (case-insensitive)
          /Game/.../Package.Object       Exact export inside a package
          /Game/.../Folder/              Package folder (recursive) or leading prefix
          Glob patterns (*, ?, **)       Matched against canonical /Game paths
          --from-file <FILE>             Add newline-separated sources (blank lines/# comments ignored)
          --include <GLOB>               Keep only matching packages (repeatable)
          --exclude <GLOB>               Drop matching packages (repeatable)

        Extraction options:
          --dry-run                      Resolve matches without writing files
          --fail-fast                    Stop after the first failed item
              --jobs <N>                 Parallel jobs (default min(CPU, 4))
              --manifest <FILE>          Also write the JSON manifest to FILE
          mesh:    --format <gltf|ueformat|fbx|obj|actorx>  --lod <first|all>
                   --materials / --no-materials              --morph-targets / --no-morph-targets
          texture: --format <png|jpeg|tga|dds>              --hdr / --no-hdr
          audio:   --raw                                    Write native encoded audio instead of WAV

        Blueprint options:
              --no-parents                   Pseudo C++: do not expand parent blueprint classes
              --no-uassetapi                 Pseudo C++: do not run the UAssetAPI annotation fallback
              --dry-run, --fail-fast, --jobs <N>, --manifest <FILE>
          Single blueprint: --output may be a file or '-' (stdout); multiple: --output must be a directory.

        Exit codes:
          0 success   1 runtime error   2 usage/config error   3 partial failure   4 no matches
        """;
}
