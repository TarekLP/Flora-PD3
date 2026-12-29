using System;
using System.Linq;
using Flora.Core.Extraction;
using Flora.Core.Profiles;

namespace Flora.Cli;

internal static class Program
{
    public const string Version = "1.0.0";

    public static int Main(string[] args)
    {
        var verbose = args.Any(a => a is "-v" or "--verbose");
        try
        {
            return Run(args);
        }
        catch (CliException e)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return e.ExitCode;
        }
        catch (ProfileException e)
        {
            Console.Error.WriteLine("error: " + e.Message);
            return ExitCodes.UsageError;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"error: {e.GetType().Name}: {e.Message}");
            if (verbose)
                Console.Error.WriteLine(e);
            return ExitCodes.RuntimeError;
        }
    }

    private static int Run(string[] argv)
    {
        var args = CliParser.Parse(argv);

        if (args.HasFlag("help"))
        {
            Console.Out.WriteLine(CliCommon.HelpText);
            return ExitCodes.Success;
        }
        if (args.HasFlag("version"))
        {
            Console.Out.WriteLine($"flora {Version}");
            return ExitCodes.Success;
        }
        if (args.Positionals.Count == 0)
            throw new CliException("No command specified. Run 'flora --help' for usage.");

        var ctx = CliCommon.CreateContext(args);
        var command = args.Positionals[0].ToLowerInvariant();

        switch (command)
        {
            case "profile":
            {
                if (args.Positionals.Count < 2)
                    throw new CliException("Missing profile subcommand (list, show, validate).");
                return args.Positionals[1].ToLowerInvariant() switch
                {
                    "list" => ProfileCommands.List(ctx, args),
                    "show" => ProfileCommands.Show(ctx, args),
                    "validate" => ProfileCommands.Validate(ctx, args),
                    _ => throw new CliException($"Unknown profile subcommand '{args.Positionals[1]}'."),
                };
            }
            case "extract":
            {
                if (args.Positionals.Count < 2)
                    throw new CliException("Missing extract kind (mesh, texture, audio).");
                var kind = args.Positionals[1].ToLowerInvariant() switch
                {
                    "mesh" => AssetKind.Mesh,
                    "texture" => AssetKind.Texture,
                    "audio" => AssetKind.Audio,
                    _ => throw new CliException($"Unknown extract kind '{args.Positionals[1]}'."),
                };
                return ExtractCommands.Run(ctx, args, kind);
            }
            case "blueprint":
            {
                if (args.Positionals.Count < 2)
                    throw new CliException("Missing blueprint subcommand (pseudo, t3d).");
                return args.Positionals[1].ToLowerInvariant() switch
                {
                    "pseudo" => BlueprintCommands.Run(ctx, args, t3d: false),
                    "t3d" => BlueprintCommands.Run(ctx, args, t3d: true),
                    _ => throw new CliException($"Unknown blueprint subcommand '{args.Positionals[1]}'."),
                };
            }
            case "pack":
            {
                if (args.Positionals.Count < 2)
                    throw new CliException("Missing pack subcommand (build).");
                if (!string.Equals(args.Positionals[1], "build", StringComparison.OrdinalIgnoreCase))
                    throw new CliException($"Unknown pack subcommand '{args.Positionals[1]}'.");
                return PackCommands.Build(ctx, args);
            }
            default:
                throw new CliException($"Unknown command '{args.Positionals[0]}'. Run 'flora --help' for usage.");
        }
    }
}
