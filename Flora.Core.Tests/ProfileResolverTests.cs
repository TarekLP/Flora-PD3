using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Versions;
using Flora.Core.Profiles;
using Newtonsoft.Json;

namespace Flora.Core.Tests;

public sealed class ProfileResolverTests : IDisposable
{
    private readonly string _dir;
    private const string KeyHex = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private const string GuidText = "11111111-2222-3333-4444-555555555555";

    public ProfileResolverTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "flora-profile-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        Directory.CreateDirectory(Path.Combine(_dir, "game"));
        File.WriteAllBytes(Path.Combine(_dir, "mappings.usmap"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_dir, "mappings.jmap"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(_dir, "mappings.txt"), new byte[] { 1, 2, 3 });
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string WriteProfile(string fileName, string? usmap = "./mappings.usmap", string? jmap = "./mappings.jmap",
        string ueVersion = "GAME_UE4_27", string texturePlatform = "DesktopMobile", object? aesKeys = null)
    {
        var json = JsonConvert.SerializeObject(new Dictionary<string, object?>
        {
            ["gameDirectory"] = "./game",
            ["ueVersion"] = ueVersion,
            ["texturePlatform"] = texturePlatform,
            ["usmap"] = usmap,
            ["jmap"] = jmap,
            ["aesKeys"] = aesKeys ?? new Dictionary<string, object>
            {
                ["main"] = "0x" + KeyHex,
                ["dynamic"] = new Dictionary<string, string> { [GuidText] = KeyHex },
            },
        });
        var path = Path.Combine(_dir, fileName);
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Load_IsCaseInsensitive_ResolvesRelativePaths_AndListsSorted()
    {
        WriteProfile("payday3.json");

        var profile = ProfileResolver.Load("PAYDAY3", _dir);

        Assert.Equal("payday3", profile.Name);
        Assert.Equal(Path.Combine(_dir, "game"), profile.GameDirectory);
        Assert.Equal(EGame.GAME_UE4_27, profile.UeVersion);
        Assert.Equal(ETexturePlatform.DesktopMobile, profile.TexturePlatform);
        Assert.Equal(Path.Combine(_dir, "mappings.usmap"), profile.UsmapPath);
        Assert.Equal(Path.Combine(_dir, "mappings.jmap"), profile.JmapPath);
        Assert.Equal(profile.UsmapPath, profile.MappingsPath);
        Assert.Equal(2, ProfileResolver.GetAesKeys(profile).Count);

        WriteProfile("alpha.json");
        var list = ProfileResolver.ListProfiles(_dir);
        Assert.Equal(new[] { "alpha", "payday3" }, list.Select(p => p.Name).ToArray());
    }

    [Fact]
    public void ListProfiles_ReturnsEmpty_ForMissingDirectory()
    {
        var missing = Path.Combine(_dir, "does-not-exist");
        Assert.Empty(ProfileResolver.ListProfiles(missing));
    }

    [Fact]
    public void MappingsPath_FallsBackToJmap_WhenUsmapOmitted()
    {
        WriteProfile("jmaponly.json", usmap: null);
        var profile = ProfileResolver.Load("jmaponly", _dir);
        Assert.Null(profile.UsmapPath);
        Assert.Equal(Path.Combine(_dir, "mappings.jmap"), profile.MappingsPath);
    }

    [Fact]
    public void ToDisplayObject_RedactsSecrets_UnlessRequested()
    {
        WriteProfile("redact.json");
        var profile = ProfileResolver.Load("redact", _dir);

        var redacted = JsonConvert.SerializeObject(profile.ToDisplayObject(false));
        var shown = JsonConvert.SerializeObject(profile.ToDisplayObject(true));

        Assert.DoesNotContain(KeyHex, redacted, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("*", redacted);
        Assert.Contains(KeyHex, shown, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(GuidText, redacted);
    }

    [Fact]
    public void WithOverrides_ReplacesValues_AndKeepsNameAndKeys()
    {
        WriteProfile("override.json");
        var profile = ProfileResolver.Load("override", _dir);
        var newGame = Path.Combine(_dir, "game");
        var newMappings = Path.Combine(_dir, "mappings.jmap");

        var updated = profile.WithOverrides(newGame, EGame.GAME_UE5_3, ETexturePlatform.NintendoSwitch, null, newMappings);

        Assert.Equal("override", updated.Name);
        Assert.Equal(EGame.GAME_UE5_3, updated.UeVersion);
        Assert.Equal(ETexturePlatform.NintendoSwitch, updated.TexturePlatform);
        Assert.Equal(Path.Combine(_dir, "mappings.usmap"), updated.UsmapPath);
        Assert.Equal(newMappings, updated.JmapPath);
        Assert.Same(profile.AesKeys, updated.AesKeys);
    }

    [Fact]
    public void Load_RejectsMissingProfile()
    {
        var error = Assert.Throws<ProfileException>(() => ProfileResolver.Load("nope", _dir));
        Assert.Contains("not found", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_RejectsMissingProfileDirectory()
    {
        WriteProfile("valid.json");
        var error = Assert.Throws<ProfileException>(() => ProfileResolver.Load("valid", Path.Combine(_dir, "missing")));
        Assert.Contains("does not exist", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_RejectsInvalidUeVersion_AndInvalidKey_AndMissingFiles()
    {
        WriteProfile("bad-ue.json", ueVersion: "NOT_A_VERSION");
        Assert.Throws<ProfileException>(() => ProfileResolver.Load("bad-ue", _dir));

        WriteProfile("bad-key.json", aesKeys: new Dictionary<string, object> { ["main"] = "0x1234" });
        var keyError = Assert.Throws<ProfileException>(() => ProfileResolver.Load("bad-key", _dir));
        Assert.Contains("64 hex", keyError.Message);

        WriteProfile("missing-file.json", usmap: "./missing.usmap");
        var fileError = Assert.Throws<ProfileException>(() => ProfileResolver.Load("missing-file", _dir));
        Assert.Contains("does not exist", fileError.Message);

        WriteProfile("bad-ext.json", usmap: "./mappings.txt", jmap: null);
        var extError = Assert.Throws<ProfileException>(() => ProfileResolver.Load("bad-ext", _dir));
        Assert.Contains("usmap", extError.Message);
    }

    [Fact]
    public void ResolveProfilesDirectory_UsesExplicitFlagFirst()
    {
        var resolved = ProfileResolver.ResolveProfilesDirectory(_dir);
        Assert.Equal(Path.GetFullPath(_dir), resolved);
    }
}
