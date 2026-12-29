using System;
using System.Collections.Generic;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Objects.Engine;
using Flora.Core.Extraction;
using Flora.Core.Session;

namespace Flora.Core.Blueprints;

public sealed record BlueprintProbeResult(bool IsBlueprint, string? Error);

/// <summary>Cheap blueprint check used for dry runs and never decompiles graphs.</summary>
public static class BlueprintClassifier
{
    private static readonly object LoadLock = new();

    public static BlueprintProbeResult Probe(FloraProviderSession session, SelectedPackage package)
    {
        IPackage loaded;
        try
        {
            lock (LoadLock)
            {
                loaded = session.Provider.LoadPackage(package.Entry);
            }
        }
        catch (Exception e)
        {
            return new BlueprintProbeResult(false, $"failed to load package: {e.GetType().Name}: {e.Message}");
        }

        try
        {
            var index = loaded.GetExportIndex(package.Entry.NameWithoutExtension + "_C", StringComparison.OrdinalIgnoreCase);
            if (index >= 0 && index < loaded.ExportsLazy.Length)
            {
                try
                {
                    if (loaded.ExportsLazy[index].Value is UBlueprintGeneratedClass)
                        return new BlueprintProbeResult(true, null);
                }
                catch
                {
                    // fall through to the full scan
                }
            }

            Exception? firstError = null;
            for (var i = 0; i < loaded.ExportsLazy.Length; i++)
            {
                try
                {
                    if (loaded.ExportsLazy[i].Value is UBlueprintGeneratedClass)
                        return new BlueprintProbeResult(true, null);
                }
                catch (Exception e)
                {
                    firstError ??= e;
                }
            }

            return new BlueprintProbeResult(false, firstError != null
                ? $"package is not a blueprint ({firstError.GetType().Name}: {firstError.Message})"
                : null);
        }
        catch (Exception e)
        {
            return new BlueprintProbeResult(false, $"{e.GetType().Name}: {e.Message}");
        }
    }
}
