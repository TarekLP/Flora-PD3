using System;
using System.Linq;
using Flora.Core.Profiles;
using Flora.Core.Session;
using Newtonsoft.Json;

namespace Flora.Cli;

internal static class ProfileCommands
{
    public static int List(CliContext ctx, ParsedArgs args)
    {
        CliParser.ValidateAllowed(args, Array.Empty<string>(), Array.Empty<string>());
        if (args.Positionals.Count != 2)
            throw new CliException("Usage: flora profile list");

        try
        {
            var profiles = ProfileResolver.ListProfiles(args.Value("profiles-dir"));
            if (ctx.Json)
            {
                var payload = profiles.Select(p => new { name = p.Name, file = p.FilePath }).ToList();
                Console.Out.WriteLine(JsonConvert.SerializeObject(payload, Formatting.Indented));
            }
            else
            {
                foreach (var profile in profiles)
                    Console.Out.WriteLine(profile.Name);
            }
            return ExitCodes.Success;
        }
        catch (ProfileException e)
        {
            throw new CliException(e.Message, ExitCodes.UsageError);
        }
    }

    public static int Show(CliContext ctx, ParsedArgs args)
    {
        CliParser.ValidateAllowed(args, Array.Empty<string>(), new[] { "show-secrets" });
        var name = CliParser.RequireSinglePositional(args, 2, "profile NAME");

        FloraProfile profile;
        try
        {
            profile = ProfileResolver.Load(name, args.Value("profiles-dir"));
        }
        catch (ProfileException e)
        {
            throw new CliException(e.Message, ExitCodes.UsageError);
        }

        var showSecrets = args.HasFlag("show-secrets");
        if (ctx.Json)
        {
            Console.Out.WriteLine(JsonConvert.SerializeObject(profile.ToDisplayObject(showSecrets), Formatting.Indented));
            return ExitCodes.Success;
        }

        Console.Out.WriteLine($"name: {profile.Name}");
        Console.Out.WriteLine($"file: {profile.FilePath}");
        Console.Out.WriteLine($"gameDirectory: {profile.GameDirectory}");
        Console.Out.WriteLine($"ueVersion: {profile.UeVersion}");
        Console.Out.WriteLine($"texturePlatform: {profile.TexturePlatform}");
        Console.Out.WriteLine($"usmap: {profile.UsmapPath ?? "(not set)"}");
        Console.Out.WriteLine($"jmap: {profile.JmapPath ?? "(not set)"}");
        if (profile.AesKeys == null)
        {
            Console.Out.WriteLine("aesKeys: (not set)");
        }
        else
        {
            Console.Out.WriteLine($"aesKeys.main: {DisplaySecret(profile.AesKeys.Main, showSecrets)}");
            if (profile.AesKeys.Dynamic is { Count: > 0 } dynamicKeys)
            {
                foreach (var pair in dynamicKeys)
                    Console.Out.WriteLine($"aesKeys.dynamic[{pair.Key}]: {DisplaySecret(pair.Value, showSecrets)}");
            }
        }
        return ExitCodes.Success;
    }

    private static string DisplaySecret(string? value, bool show)
    {
        if (string.IsNullOrEmpty(value))
            return "(not set)";
        if (show)
            return value;
        return value.Length <= 8 ? new string('*', value.Length) : value[..4] + new string('*', value.Length - 8) + value[^4..];
    }

    public static int Validate(CliContext ctx, ParsedArgs args)
    {
        CliParser.ValidateAllowed(args, Array.Empty<string>(), new[] { "deep" });
        var name = CliParser.RequireSinglePositional(args, 2, "profile NAME");
        var deep = args.HasFlag("deep");

        var profile = CliCommon.LoadEffectiveProfileByName(name, args, applyOverrides: true);

        string? project = null;
        long? files = null;
        long? packages = null;
        bool? mappingsLoaded = null;
        int? aesKeys = null;

        if (deep)
        {
            using var session = CliCommon.OpenSession(args, profile, ctx);
            project = session.Provider.ProjectName;
            files = session.Provider.Files.Count;
            packages = session.Provider.Files.Values.Count(f => f.IsUePackage);
            mappingsLoaded = session.MappingsProvider != null;
            aesKeys = ProfileResolver.GetAesKeys(profile).Count();
            ctx.VerboseLog($"deep validation mounted {files} files ({packages} packages)");
        }

        var payload = new
        {
            ok = true,
            valid = true,
            name = profile.Name,
            profile = profile.Name,
            file = profile.FilePath,
            gameDirectory = profile.GameDirectory,
            ueVersion = profile.UeVersion.ToString(),
            texturePlatform = profile.TexturePlatform.ToString(),
            usmap = profile.UsmapPath,
            jmap = profile.JmapPath,
            deep,
            project,
            files,
            packages,
            mappingsLoaded,
            aesKeys,
        };

        if (ctx.Json)
        {
            Console.Out.WriteLine(JsonConvert.SerializeObject(payload, Formatting.Indented, new JsonSerializerSettings
            {
                NullValueHandling = NullValueHandling.Ignore,
            }));
        }
        else
        {
            Console.Out.WriteLine($"ok: {profile.Name} is valid");
            Console.Out.WriteLine($"gameDirectory: {profile.GameDirectory}");
            Console.Out.WriteLine($"ueVersion: {profile.UeVersion}");
            Console.Out.WriteLine($"texturePlatform: {profile.TexturePlatform}");
            if (deep)
            {
                Console.Out.WriteLine($"project: {project}");
                Console.Out.WriteLine($"files: {files}");
                Console.Out.WriteLine($"packages: {packages}");
                Console.Out.WriteLine($"mappingsLoaded: {mappingsLoaded}");
                Console.Out.WriteLine($"aesKeys: {aesKeys}");
            }
        }
        return ExitCodes.Success;
    }
}
