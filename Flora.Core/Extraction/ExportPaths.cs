using System;
using System.Collections.Generic;
using System.IO;
using CUE4Parse.UE4.Assets.Exports;
using Flora.Core.Session;

namespace Flora.Core.Extraction;

/// <summary>Computes output locations mirroring the exporter package hierarchy.</summary>
public static class ExportPaths
{
    /// <summary>
    /// Relative base path for an export: provider-fixed package path (without extension), plus export name when
    /// it differs from the package file name. Mirrors <c>ExporterBase.GetExportSavePath</c>.
    /// </summary>
    public static string GetExportBaseRelative(FloraProviderSession session, string packagePath, UObject export)
    {
        var fixedPath = session.Provider.FixPath(packagePath).Replace('\\', '/');
        var extension = Path.GetExtension(fixedPath);
        if (extension.Equals(".uasset", StringComparison.OrdinalIgnoreCase) ||
            extension.Equals(".umap", StringComparison.OrdinalIgnoreCase))
            fixedPath = fixedPath[..^extension.Length];

        var lastSlash = fixedPath.LastIndexOf('/');
        var lastPart = lastSlash >= 0 ? fixedPath[(lastSlash + 1)..] : fixedPath;
        if (string.Equals(lastPart, export.Name, StringComparison.OrdinalIgnoreCase))
            return fixedPath;
        return fixedPath + "/" + export.Name;
    }

    /// <summary>Relative base path for a loose (non-package) provider file, without its extension.</summary>
    public static string GetLooseFileBaseRelative(FloraProviderSession session, string packagePath)
    {
        var fixedPath = session.Provider.FixPath(packagePath).Replace('\\', '/');
        var extension = Path.GetExtension(fixedPath);
        return extension.Length > 0 ? fixedPath[..^extension.Length] : fixedPath;
    }

    public static string ToAbsolute(string outputDirectory, string relativePath) =>
        Path.Combine(outputDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public static string RelativeFile(string outputDirectory, string absolutePath) =>
        Path.GetRelativePath(outputDirectory, absolutePath).Replace('\\', '/');

    public static void EnsureParentDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
    }

    public static void WriteAllBytes(string outputDirectory, string relativePath, byte[] bytes, List<string> files)
    {
        var absolute = ToAbsolute(outputDirectory, relativePath);
        EnsureParentDirectory(absolute);
        File.WriteAllBytes(absolute, bytes);
        files.Add(RelativeFile(outputDirectory, absolute));
    }
}
