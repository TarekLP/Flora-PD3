using System;
using System.Collections.Generic;
using System.IO;
using CUE4Parse.FileProvider;
using FModel.BlueprintGraph;
using FModel.BlueprintGraph.Signatures;

namespace Flora.Core.Blueprints;

/// <summary>Headless blueprint context factory: explicit options, no GUI settings.</summary>
public static class BlueprintContextFactory
{
    private static readonly object Lock = new();
    private static readonly Dictionary<string, (DateTime Stamp, JmapData Data)> Jmaps = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<IReadOnlyDictionary<string, BPGraph>> Macros =
        new(() => BlueprintGraphOptions.LoadMacros(BlueprintGraphOptions.DefaultMacrosDirectory));

    public static BlueprintGraphContext Create(
        IFileProvider provider,
        string? mappingsJmapPath,
        string? signatureJmapPath = null,
        bool reorderEvents = true,
        bool selectedEventFirst = false,
        Action<string>? warn = null)
    {
        var jmaps = GetJmaps(mappingsJmapPath, signatureJmapPath, warn);
        var providers = new List<ISignatureProvider?>(jmaps);
        if (provider.MappingsForGame is { } mappings)
            providers.Add(new MappingsSignatureProvider(mappings));

        var options = new BlueprintGraphOptions
        {
            ReorderEvents = reorderEvents,
            SelectedEventFirst = selectedEventFirst,
            Macros = Macros.Value,
        };
        return new BlueprintGraphContext(new CompositeSignatureProvider(providers), options) { SignatureJmaps = jmaps };
    }

    public static bool HasSignatureJmap(string? mappingsJmapPath, string? signatureJmapPath = null) =>
        GetJmaps(mappingsJmapPath, signatureJmapPath, null).Count > 0;

    public static List<JmapData> GetJmaps(string? mappingsJmapPath, string? signatureJmapPath = null, Action<string>? warn = null)
    {
        var result = new List<JmapData>();
        if (LoadJmap(mappingsJmapPath, warn) is { } mappings)
            result.Add(mappings);
        if (!string.Equals(signatureJmapPath, mappingsJmapPath, StringComparison.OrdinalIgnoreCase) &&
            LoadJmap(signatureJmapPath, warn) is { } signatures)
            result.Add(signatures);
        return result;
    }

    private static JmapData? LoadJmap(string? path, Action<string>? warn)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return null;

        var stamp = File.GetLastWriteTimeUtc(path);
        lock (Lock)
        {
            if (Jmaps.TryGetValue(path, out var cached) && cached.Stamp == stamp)
                return cached.Data;
            try
            {
                var data = new JmapData(path);
                Jmaps[path] = (stamp, data);
                return data;
            }
            catch (Exception e)
            {
                warn?.Invoke($"Failed to load blueprint function signatures from {path}: {e.Message}");
                return null;
            }
        }
    }
}
