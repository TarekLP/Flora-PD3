using Flora.Core.Extraction;

namespace Flora.Core.Tests;

public sealed class GlobAndSelectorTests
{
    [Theory]
    [InlineData("/Game/Blueprints/BP_Foo", "/Game/Blueprints/**", true)]
    [InlineData("/Game/Blueprints/Sub/BP_Foo", "/Game/Blueprints/**", true)]
    [InlineData("/Game/Blueprints/Sub/BP_Foo", "/Game/Blueprints/*", false)]
    [InlineData("/Game/Blueprints/BP_Foo", "/Game/Blueprints/*", true)]
    [InlineData("/Game/Blueprints/BP_Foo", "/Game/Blueprints/BP_*", true)]
    [InlineData("/Game/Blueprints/BP_Foo", "/game/blueprints/bp_*", true)]
    [InlineData("/Game/Blueprints/BP_Foo", "BP_Foo", true)]
    [InlineData("/Game/Blueprints/BP_Foo", "BP_*", true)]
    [InlineData("/Game/Blueprints/BP_Foo", "SK_*", false)]
    [InlineData("/Game/A/B/BP_X", "/Game/**/BP_*", true)]
    [InlineData("/Game/BP_X", "/Game/**/BP_*", true)]
    [InlineData("/Game/Blueprints/BP_Foo", "/Game/Blueprints/BP_?oo", true)]
    [InlineData("/Game/Blueprints/BP_Foo", "/Game/Blueprints/BP_?o", false)]
    public void GlobMatcher_HandlesWildcardsAndCase(string path, string glob, bool expected)
    {
        Assert.Equal(expected, GlobMatcher.IsMatch(path, glob));
    }

    [Fact]
    public void PackageToOutputRelative_StripsLeadingSlashAndKeepsFolders()
    {
        Assert.Equal("Game/Blueprints/BP_Foo", AssetSelector.PackageToOutputRelative("/Game/Blueprints/BP_Foo"));
        Assert.Equal("Engine/Content/BasicShapes/Cube", AssetSelector.PackageToOutputRelative("/Engine/Content/BasicShapes/Cube"));
    }

    [Fact]
    public void ReadSourcesFile_IgnoresBlankLinesAndComments_AndPreservesOrder()
    {
        var file = Path.Combine(Path.GetTempPath(), "flora-sources-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            File.WriteAllText(file, "\n# comment\n/Game/A/One\r\n  /Game/A/Two  # trailing comment\n\n/Game/B/Three\n");
            var sources = AssetSelector.ReadSourcesFile(file);
            Assert.Equal(new[] { "/Game/A/One", "/Game/A/Two", "/Game/B/Three" }, sources);
        }
        finally
        {
            try { File.Delete(file); } catch { }
        }
    }

    [Fact]
    public void ReadSourcesFile_ThrowsSelectorException_ForMissingFile()
    {
        var missing = Path.Combine(Path.GetTempPath(), "flora-missing-" + Guid.NewGuid().ToString("N") + ".txt");
        Assert.Throws<AssetSelectorException>(() => AssetSelector.ReadSourcesFile(missing));
    }
}
