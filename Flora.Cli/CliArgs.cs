using System;
using System.Collections.Generic;
using System.Linq;

namespace Flora.Cli;

internal static class ExitCodes
{
    public const int Success = 0;
    public const int RuntimeError = 1;
    public const int UsageError = 2;
    public const int PartialFailure = 3;
    public const int NoMatches = 4;
}

internal sealed class CliException : Exception
{
    public int ExitCode { get; }

    public CliException(string message, int exitCode = ExitCodes.UsageError) : base(message)
    {
        ExitCode = exitCode;
    }
}

internal sealed class ParsedArgs
{
    public List<string> Positionals { get; } = new();
    public Dictionary<string, List<string>> Values { get; } = new(StringComparer.Ordinal);
    public HashSet<string> Flags { get; } = new(StringComparer.Ordinal);

    public string? Value(string name) =>
        Values.TryGetValue(name, out var list) && list.Count > 0 ? list[^1] : null;

    public IReadOnlyList<string> AllValues(string name) =>
        Values.TryGetValue(name, out var list) ? list : Array.Empty<string>();

    public bool HasFlag(string name) => Flags.Contains(name);
}

internal static class CliParser
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "profile", "profiles-dir", "output", "cache-dir", "game-dir", "ue-version", "texture-platform",
        "usmap", "jmap", "format", "lod", "jobs", "manifest", "include", "exclude", "from-file",
    };

    private static readonly HashSet<string> FlagOptions = new(StringComparer.Ordinal)
    {
        "json", "quiet", "verbose", "help", "version", "show-secrets", "deep", "dry-run", "fail-fast",
        "raw", "hdr", "no-hdr", "materials", "no-materials", "morph-targets", "no-morph-targets",
        "no-parents", "no-uassetapi",
    };

    private static readonly Dictionary<string, string> ShortOptions = new(StringComparer.Ordinal)
    {
        ["p"] = "profile",
        ["o"] = "output",
        ["q"] = "quiet",
        ["v"] = "verbose",
        ["h"] = "help",
    };

    public static ParsedArgs Parse(string[] args)
    {
        var result = new ParsedArgs();
        var stopOptions = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (stopOptions)
            {
                result.Positionals.Add(arg);
                continue;
            }

            if (arg == "--")
            {
                stopOptions = true;
                continue;
            }

            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                var body = arg[2..];
                string name;
                string? inlineValue = null;
                var eq = body.IndexOf('=');
                if (eq >= 0)
                {
                    name = body[..eq];
                    inlineValue = body[(eq + 1)..];
                }
                else
                {
                    name = body;
                }

                if (FlagOptions.Contains(name))
                {
                    if (inlineValue != null)
                        throw new CliException($"Option '--{name}' does not take a value.");
                    result.Flags.Add(name);
                }
                else if (ValueOptions.Contains(name))
                {
                    var value = inlineValue ?? TakeValue(args, ref i, "--" + name);
                    if (!result.Values.TryGetValue(name, out var list))
                        result.Values[name] = list = new List<string>();
                    list.Add(value);
                }
                else
                {
                    throw new CliException($"Unknown option '--{name}'.");
                }
                continue;
            }

            if (arg.StartsWith("-", StringComparison.Ordinal) && arg.Length > 1)
            {
                var key = arg.Substring(1);
                if (!ShortOptions.TryGetValue(key, out var longName))
                    throw new CliException($"Unknown option '{arg}'.");

                if (FlagOptions.Contains(longName))
                    result.Flags.Add(longName);
                else
                {
                    var value = TakeValue(args, ref i, "-" + key);
                    if (!result.Values.TryGetValue(longName, out var list))
                        result.Values[longName] = list = new List<string>();
                    list.Add(value);
                }
                continue;
            }

            result.Positionals.Add(arg);
        }

        return result;
    }

    private static string TakeValue(string[] args, ref int index, string displayName)
    {
        if (index + 1 >= args.Length)
            throw new CliException($"Option '{displayName}' requires a value.");
        var next = args[index + 1];
        if (IsKnownOptionToken(next))
            throw new CliException($"Option '{displayName}' requires a value.");
        index++;
        return next;
    }

    private static bool IsKnownOptionToken(string token)
    {
        if (token == "-" || token.StartsWith("--", StringComparison.Ordinal))
        {
            if (!token.StartsWith("--", StringComparison.Ordinal))
                return false;
            var name = token[2..];
            var eq = name.IndexOf('=');
            if (eq >= 0) name = name[..eq];
            return ValueOptions.Contains(name) || FlagOptions.Contains(name);
        }
        if (token.StartsWith("-", StringComparison.Ordinal) && token.Length > 1)
            return ShortOptions.ContainsKey(token[1..]);
        return false;
    }

    public static void ValidateAllowed(ParsedArgs args, IEnumerable<string> allowedValues, IEnumerable<string> allowedFlags)
    {
        var globalValues = new HashSet<string>(StringComparer.Ordinal)
        {
            "profile", "profiles-dir", "output", "cache-dir", "game-dir", "ue-version", "texture-platform",
            "usmap", "jmap",
        };
        var globalFlags = new HashSet<string>(StringComparer.Ordinal)
        {
            "json", "quiet", "verbose", "help", "version",
        };

        var valueSet = new HashSet<string>(globalValues, StringComparer.Ordinal);
        foreach (var v in allowedValues) valueSet.Add(v);
        var flagSet = new HashSet<string>(globalFlags, StringComparer.Ordinal);
        foreach (var f in allowedFlags) flagSet.Add(f);

        foreach (var name in args.Values.Keys)
        {
            if (!valueSet.Contains(name))
                throw new CliException($"Option '--{name}' is not valid for this command.");
        }
        foreach (var name in args.Flags)
        {
            if (!flagSet.Contains(name))
                throw new CliException($"Option '--{name}' is not valid for this command.");
        }
    }

    public static string RequireSinglePositional(ParsedArgs args, int skip, string what)
    {
        if (args.Positionals.Count != skip + 1)
            throw new CliException(args.Positionals.Count < skip + 1
                ? $"Missing required argument: {what}."
                : $"Unexpected extra argument '{args.Positionals[skip + 1]}'.");
        return args.Positionals[skip];
    }

    public static List<string> RemainingPositionals(ParsedArgs args, int skip) =>
        args.Positionals.Skip(skip).ToList();
}
