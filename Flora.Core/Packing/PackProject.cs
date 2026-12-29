using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace Flora.Core.Packing;

public sealed class PackItem
{
    public string PakPath { get; set; } = "";
    public string Origin { get; set; } = "";
    public long Size { get; set; }
    public bool Modified { get; set; }

    [JsonIgnore] public string DiskPath { get; set; } = "";
    [JsonIgnore] public string Extension => Path.GetExtension(PakPath).TrimStart('.').ToLowerInvariant();
    [JsonIgnore] public string FileName => Path.GetFileName(PakPath);
    [JsonIgnore] public string Folder => Path.GetDirectoryName(PakPath)?.Replace('\\', '/') ?? "";
}

public static class PackPaths
{
    public static string Normalize(string path)
    {
        var normalized = (path ?? "").Replace('\\', '/').Trim().Trim('/');
        while (normalized.Contains("//", StringComparison.Ordinal))
            normalized = normalized.Replace("//", "/", StringComparison.Ordinal);
        return normalized;
    }

    public static bool IsValid(string path) =>
        !string.IsNullOrWhiteSpace(path) && !path.Split('/').Any(o => o is "." or ".." || o.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0);

    public static readonly string[] PackageParts = [".uasset", ".umap", ".uexp", ".ubulk", ".uptnl"];

    public static bool IsPackagePart(string path) => PackageParts.Contains(Path.GetExtension(path).ToLowerInvariant());
}

public sealed class PackSettings
{
    public string MountPoint { get; set; } = "../../../";
    public int PakVersion { get; set; } = (int) UAssetAPI.PakVersion.V11;
    public bool Compress { get; set; }
    public string OutputPath { get; set; } = "";
}

public sealed class PackProject
{
    private const int FormatVersion = 1;

    private sealed class ItemRecord
    {
        public string PakPath { get; set; } = "";
        public string File { get; set; } = "";
        public string Origin { get; set; } = "";
        public bool Modified { get; set; }
    }

    private sealed class ProjectRecord
    {
        public int Version { get; set; } = FormatVersion;
        public string Name { get; set; } = "";
        public PackSettings Settings { get; set; } = new();
        public List<ItemRecord> Items { get; set; } = [];
    }

    public string Name { get; set; } = "Untitled";
    public PackSettings Settings { get; } = new();
    public List<PackItem> Items { get; } = [];

    public string? FilePath { get; private set; }
    public string WorkspaceDirectory { get; private set; }

    private PackProject(string workspace) => WorkspaceDirectory = workspace;

    public static PackProject CreateNew()
    {
        var workspace = Path.Combine(Path.GetTempPath(), "FloraPack", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        return new PackProject(workspace);
    }

    public string DiskPathOf(string pakPath) => Path.Combine(WorkspaceDirectory, "files", pakPath.Replace('/', Path.DirectorySeparatorChar));

    public PackItem? Find(string pakPath) => Items.FirstOrDefault(o => string.Equals(o.PakPath, pakPath, StringComparison.OrdinalIgnoreCase));

    public void Save(string projectFile)
    {
        projectFile = Path.GetFullPath(projectFile);
        var record = new ProjectRecord { Name = Name, Settings = Settings };
        foreach (var item in Items)
            record.Items.Add(new ItemRecord
            {
                PakPath = item.PakPath,
                File = Path.GetRelativePath(WorkspaceDirectory, item.DiskPath).Replace('\\', '/'),
                Origin = item.Origin,
                Modified = item.Modified,
            });

        Directory.CreateDirectory(Path.GetDirectoryName(projectFile)!);
        File.WriteAllText(projectFile, JsonConvert.SerializeObject(record, Formatting.Indented));
        FilePath = projectFile;
    }

    public static PackProject Load(string projectFile)
    {
        projectFile = Path.GetFullPath(projectFile);
        if (!File.Exists(projectFile))
            throw new FileNotFoundException($"Pack project not found: {projectFile}", projectFile);

        var record = JsonConvert.DeserializeObject<ProjectRecord>(File.ReadAllText(projectFile))
                     ?? throw new InvalidDataException("The project file is empty.");
        if (record.Version > FormatVersion)
            throw new InvalidDataException($"The project was saved by a newer version of Flora (format {record.Version}).");

        var workspace = projectFile + ".files";
        var project = new PackProject(workspace) { Name = record.Name, FilePath = projectFile };
        project.Settings.MountPoint = record.Settings?.MountPoint ?? "../../../";
        project.Settings.PakVersion = record.Settings?.PakVersion ?? (int) UAssetAPI.PakVersion.V11;
        project.Settings.Compress = record.Settings?.Compress ?? false;
        project.Settings.OutputPath = record.Settings?.OutputPath ?? "";
        foreach (var entry in record.Items ?? [])
        {
            var disk = Path.Combine(workspace, entry.File.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(disk))
                continue;
            project.Items.Add(new PackItem
            {
                PakPath = PackPaths.Normalize(entry.PakPath),
                DiskPath = disk,
                Origin = entry.Origin,
                Modified = entry.Modified,
                Size = new FileInfo(disk).Length,
            });
        }
        return project;
    }
}
