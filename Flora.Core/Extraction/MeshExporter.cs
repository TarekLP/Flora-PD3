using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion;
using Flora.Core.Session;

namespace Flora.Core.Extraction;

public static class MeshExporter
{
    public static ExportOutcome Export(FloraProviderSession session, SelectedPackage package, USkeletalMesh mesh, ExtractionOptions options)
    {
        var outcome = new ExportOutcome();
        var staging = Path.Combine(session.CacheDirectory, "tmp", "mesh-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(options.OutputDirectory);
            Directory.CreateDirectory(staging);

            var exporterOptions = new ExporterOptions
            {
                MeshFormat = options.MeshFormat,
                LodFormat = options.LodFormat,
                Platform = session.Profile.TexturePlatform,
                ExportMaterials = options.ExportMaterials,
                ExportMorphTargets = options.ExportMorphTargets,
            };

            var exporter = new Exporter(mesh, exporterOptions);
            var succeeded = exporter.TryWriteToDir(new DirectoryInfo(staging), out var label, out var savedFilePath);
            if (!succeeded)
            {
                outcome.Error = $"exporter could not write {mesh.Name}" + (string.IsNullOrEmpty(label) ? string.Empty : $" ({label})");
                return outcome;
            }

            WaitForStableFiles(staging);

            var files = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(staging, p).Replace('\\', '/'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p, StringComparer.Ordinal)
                .ToList();

            if (files.Count == 0)
            {
                outcome.Error = $"exporter reported success for {mesh.Name} but wrote no files (saved path: {savedFilePath})";
                return outcome;
            }

            foreach (var relative in files)
            {
                var source = Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar));
                var destination = Path.Combine(options.OutputDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
                ExportPaths.EnsureParentDirectory(destination);
                File.Copy(source, destination, overwrite: true);
                outcome.Files.Add(relative);
            }

            outcome.Success = true;
        }
        catch (Exception e)
        {
            outcome.Error = $"{e.GetType().Name}: {e.Message}";
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
            }
            catch
            {
                // Staging cleanup is best-effort.
            }
        }
        return outcome;
    }

    // MaterialExporter2 writes material JSON and textures with unawaited async calls. Wait until
    // every staged file exists and can be opened exclusively before copying the staging tree.
    private static void WaitForStableFiles(string staging)
    {
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            var files = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).ToList();
            if (files.Count > 0)
            {
                var ready = true;
                foreach (var file in files)
                {
                    try
                    {
                        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
                    }
                    catch (IOException)
                    {
                        ready = false;
                        break;
                    }
                }
                if (ready)
                    return;
            }
            Thread.Sleep(25);
        }
    }
}
