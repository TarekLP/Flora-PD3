using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace Flora.Core.Results;

public static class ManifestStatus
{
    public const string Exported = "exported";
    public const string Skipped = "skipped";
    public const string Failed = "failed";
    public const string Matched = "matched";
}

public sealed class ManifestSummary
{
    [JsonProperty("matched")] public int Matched { get; set; }
    [JsonProperty("exported")] public int Exported { get; set; }
    [JsonProperty("skipped")] public int Skipped { get; set; }
    [JsonProperty("failed")] public int Failed { get; set; }
    [JsonProperty("warnings")] public int Warnings { get; set; }
}

public sealed class ManifestItem
{
    [JsonProperty("package")] public string Package { get; set; } = "";
    [JsonProperty("object")] public string? Object { get; set; }
    [JsonProperty("type")] public string? Type { get; set; }
    [JsonProperty("status")] public string Status { get; set; } = ManifestStatus.Matched;
    [JsonProperty("files")] public List<string> Files { get; set; } = new();
    [JsonProperty("error")] public string? Error { get; set; }
    [JsonProperty("warnings")] public List<string> Warnings { get; set; } = new();
    [JsonProperty("graphs")] public int? Graphs { get; set; }
}

public sealed class RunManifest
{
    public const int CurrentSchemaVersion = 1;

    [JsonProperty("schemaVersion")] public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    [JsonProperty("ok")] public bool Ok { get; set; }
    [JsonProperty("command")] public string Command { get; set; } = "";
    [JsonProperty("profile")] public string? Profile { get; set; }
    [JsonProperty("output")] public string? Output { get; set; }
    [JsonProperty("summary")] public ManifestSummary Summary { get; set; } = new();
    [JsonProperty("items")] public List<ManifestItem> Items { get; set; } = new();
    [JsonProperty("warnings")] public List<string> Warnings { get; set; } = new();

    public void Recalculate(int? totalWarnings = null)
    {
        Summary.Matched = Items.Count(i => i.Status is ManifestStatus.Matched or ManifestStatus.Exported or ManifestStatus.Failed or ManifestStatus.Skipped);
        Summary.Exported = Items.Count(i => i.Status == ManifestStatus.Exported);
        Summary.Skipped = Items.Count(i => i.Status == ManifestStatus.Skipped);
        Summary.Failed = Items.Count(i => i.Status == ManifestStatus.Failed);
        Summary.Warnings = totalWarnings ?? (Warnings.Count + Items.Sum(i => i.Warnings.Count));
        Ok = Summary.Failed == 0 && Summary.Skipped == 0;
    }

    public string ToJson() => JsonConvert.SerializeObject(this, Formatting.Indented, new JsonSerializerSettings
    {
        NullValueHandling = NullValueHandling.Ignore,
    });

    public void WriteTo(string path)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(full, ToJson());
    }
}
