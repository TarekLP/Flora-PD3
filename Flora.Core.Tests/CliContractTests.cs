using Flora.Cli;
using Flora.Core.Results;
using Newtonsoft.Json.Linq;

namespace Flora.Core.Tests;

public sealed class CliContractTests
{
    private static ParsedArgs Parse(params string[] args) => CliParser.Parse(args);

    [Fact]
    public void Parser_AcceptsGlobalOptionsAnywhere_AndValuesWithEquals()
    {
        var args = Parse(
            "--profile", "PAYDAY3",
            "extract", "mesh", "/Game/A/One",
            "--output=out",
            "--jobs", "4",
            "--include", "**/BP_*",
            "--include=**/SK_*",
            "-q",
            "--no-materials",
            "/Game/A/Two");

        Assert.Equal(new[] { "extract", "mesh", "/Game/A/One", "/Game/A/Two" }, args.Positionals);
        Assert.Equal("PAYDAY3", args.Value("profile"));
        Assert.Equal("out", args.Value("output"));
        Assert.Equal("4", args.Value("jobs"));
        Assert.Equal(new[] { "**/BP_*", "**/SK_*" }, args.AllValues("include"));
        Assert.True(args.HasFlag("quiet"));
        Assert.True(args.HasFlag("no-materials"));
    }

    [Fact]
    public void Parser_RejectsUnknownOptions_AndMissingValues()
    {
        var unknown = Assert.Throws<CliException>(() => Parse("--bogus"));
        Assert.Equal(ExitCodes.UsageError, unknown.ExitCode);

        var missing = Assert.Throws<CliException>(() => Parse("--output", "--json"));
        Assert.Equal(ExitCodes.UsageError, missing.ExitCode);

        var trailing = Assert.Throws<CliException>(() => Parse("extract", "mesh", "/Game/A", "--output"));
        Assert.Equal(ExitCodes.UsageError, trailing.ExitCode);
    }

    [Fact]
    public void ValidateAllowed_RejectsOptionsNotValidForCommand()
    {
        var args = Parse("extract", "mesh", "/Game/A", "--raw");
        var error = Assert.Throws<CliException>(() => CliParser.ValidateAllowed(args,
            new[] { "jobs", "format" }, new[] { "dry-run" }));
        Assert.Equal(ExitCodes.UsageError, error.ExitCode);
        Assert.Contains("--raw", error.Message);
    }

    [Fact]
    public void ManifestJson_UsesSchemaVersionOne_AndCamelCaseFields()
    {
        var manifest = new RunManifest
        {
            Command = "extract.texture",
            Profile = "PAYDAY3",
            Output = "out",
        };
        manifest.Items.Add(new ManifestItem
        {
            Package = "/Game/T_Tex",
            Object = "T_Tex",
            Type = "UTexture2D",
            Status = ManifestStatus.Exported,
            Files = { "Game/T_Tex.png" },
        });
        manifest.Recalculate();

        var json = JObject.Parse(manifest.ToJson());

        Assert.Equal(1, (int) json["schemaVersion"]!);
        Assert.True((bool) json["ok"]!);
        Assert.Equal("extract.texture", (string?) json["command"]);
        Assert.Equal("PAYDAY3", (string?) json["profile"]);
        Assert.Equal("out", (string?) json["output"]);
        Assert.Equal(1, (int) json["summary"]!["matched"]!);
        Assert.Equal(1, (int) json["summary"]!["exported"]!);
        Assert.Equal(0, (int) json["summary"]!["skipped"]!);
        Assert.Equal(0, (int) json["summary"]!["failed"]!);
        Assert.Equal(0, (int) json["summary"]!["warnings"]!);
        Assert.Equal("exported", (string?) json["items"]![0]!["status"]);
        Assert.Equal("Game/T_Tex.png", (string?) json["items"]![0]!["files"]![0]);
        Assert.Null(json["items"]![0]!["error"]);
    }

    [Fact]
    public void ManifestRecalculate_MarksFailedItems_AndCountsWarnings()
    {
        var manifest = new RunManifest { Command = "extract.mesh" };
        manifest.Items.Add(new ManifestItem
        {
            Package = "/Game/SK_A",
            Status = ManifestStatus.Failed,
            Error = "boom",
            Warnings = { "warn-1" },
        });
        manifest.Items.Add(new ManifestItem { Package = "/Game/SK_B", Status = ManifestStatus.Exported });
        manifest.Recalculate();

        Assert.False(manifest.Ok);
        Assert.Equal(2, manifest.Summary.Matched);
        Assert.Equal(1, manifest.Summary.Exported);
        Assert.Equal(1, manifest.Summary.Failed);
        Assert.Equal(1, manifest.Summary.Warnings);
    }

    private static int Finish(RunManifest manifest, string[]? extraArgs = null)
    {
        var cli = new ParsedArgs();
        if (extraArgs != null)
        {
            var parsed = CliParser.Parse(extraArgs);
            foreach (var kv in parsed.Values) cli.Values[kv.Key] = kv.Value;
            foreach (var f in parsed.Flags) cli.Flags.Add(f);
        }
        var ctx = CliCommon.CreateContext(cli);
        return CliCommon.FinishManifest(ctx, cli, manifest);
    }

    [Fact]
    public void FinishManifest_ReturnsDocumentedExitCodes()
    {
        var exported = new RunManifest { Command = "extract.mesh" };
        exported.Items.Add(new ManifestItem { Package = "/Game/SK_A", Status = ManifestStatus.Exported });
        Assert.Equal(ExitCodes.Success, Finish(exported));
        Assert.True(exported.Ok);

        var failed = new RunManifest { Command = "extract.mesh" };
        failed.Items.Add(new ManifestItem { Package = "/Game/SK_A", Status = ManifestStatus.Exported });
        failed.Items.Add(new ManifestItem { Package = "/Game/SK_B", Status = ManifestStatus.Failed, Error = "boom" });
        Assert.Equal(ExitCodes.PartialFailure, Finish(failed));
        Assert.False(failed.Ok);

        var explicitSkip = new RunManifest { Command = "blueprint.t3d" };
        explicitSkip.Items.Add(new ManifestItem
        {
            Package = "/Game/BP_NotABlueprint",
            Status = ManifestStatus.Skipped,
            Error = "package is not a blueprint",
        });
        Assert.Equal(ExitCodes.PartialFailure, Finish(explicitSkip));

        var matched = new RunManifest { Command = "extract.texture" };
        matched.Items.Add(new ManifestItem { Package = "/Game/T_A", Status = ManifestStatus.Matched });
        Assert.Equal(ExitCodes.Success, Finish(matched));

        var nothing = new RunManifest { Command = "extract.texture" };
        Assert.Equal(ExitCodes.NoMatches, Finish(nothing));

        var batchSkip = new RunManifest { Command = "blueprint.pseudo" };
        batchSkip.Items.Add(new ManifestItem { Package = "/Game/NotBP", Status = ManifestStatus.Skipped });
        Assert.Equal(ExitCodes.NoMatches, Finish(batchSkip));

        var batchSkipWithExport = new RunManifest { Command = "blueprint.pseudo" };
        batchSkipWithExport.Items.Add(new ManifestItem { Package = "/Game/NotBP", Status = ManifestStatus.Skipped });
        batchSkipWithExport.Items.Add(new ManifestItem { Package = "/Game/BP_Foo", Status = ManifestStatus.Exported });
        Assert.Equal(ExitCodes.Success, Finish(batchSkipWithExport));
        Assert.Equal(1, batchSkipWithExport.Summary.Skipped);
        Assert.True(batchSkipWithExport.Ok);
    }

    [Fact]
    public void FinishManifest_WritesManifestFile_EvenOnNoMatches()
    {
        var path = Path.Combine(Path.GetTempPath(), "flora-manifest-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var manifest = new RunManifest { Command = "extract.audio", Profile = "PAYDAY3", Output = "out" };
            var code = Finish(manifest, new[] { "--manifest", path });
            Assert.Equal(ExitCodes.NoMatches, code);
            Assert.True(File.Exists(path));
            var json = JObject.Parse(File.ReadAllText(path));
            Assert.Equal(1, (int) json["schemaVersion"]!);
            Assert.Equal("extract.audio", (string?) json["command"]);
            Assert.False((bool) json["ok"]!);
            Assert.Empty((JArray) json["items"]!);
        }
        finally
        {
            try { File.Delete(path); } catch { }
        }
    }

    [Fact]
    public void Program_ReturnsUsageError_ForUnknownCommands_AndHelpForVersion()
    {
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        try
        {
            Console.SetOut(TextWriter.Null);
            Console.SetError(TextWriter.Null);
            Assert.Equal(ExitCodes.UsageError, Program.Main(new[] { "nonsense" }));
            Assert.Equal(ExitCodes.UsageError, Program.Main(new[] { "profile" }));
            Assert.Equal(ExitCodes.UsageError, Program.Main(new[] { "extract", "mesh", "/Game/A" }));
            Assert.Equal(ExitCodes.Success, Program.Main(new[] { "--version" }));
            Assert.Equal(ExitCodes.Success, Program.Main(new[] { "--help" }));
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }
}
