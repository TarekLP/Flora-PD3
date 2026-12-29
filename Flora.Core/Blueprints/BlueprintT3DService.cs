using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Objects.UObject;
using FModel.BlueprintGraph;
using FModel.BlueprintGraph.Assets;
using FModel.BlueprintGraph.Decompiler;
using FModel.BlueprintGraph.Export;
using Flora.Core.Session;

namespace Flora.Core.Blueprints;

public sealed record T3DResult(string Text, int GraphCount, bool IsBlueprint, IReadOnlyList<string> Warnings);

/// <summary>Exports every graph of one blueprint into a single concatenated T3D clipboard file.</summary>
public sealed class BlueprintT3DService
{
    private readonly FloraProviderSession _session;
    private readonly Action<string>? _warn;

    public BlueprintT3DService(FloraProviderSession session, Action<string>? warn = null)
    {
        _session = session;
        _warn = warn;
    }

    public T3DResult Export(GameFile entry)
    {
        var warnings = new List<string>();
        var provider = _session.Provider;

        var context = BlueprintContextFactory.Create(
            provider,
            _session.Profile.JmapPath,
            signatureJmapPath: null,
            reorderEvents: true,
            selectedEventFirst: false,
            warn: w => warnings.Add(w));

        var package = provider.LoadPackage(entry);
        var asset = new Asset(package, entry.NameWithoutExtension, context.Options.ReorderEvents);
        if (!asset.IsBP)
            return new T3DResult(string.Empty, 0, false, warnings);

        asset.LoadAllProperties(context);

        var graphs = new List<(string Name, UFunction Function)>();
        foreach (var pair in asset.Events.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            graphs.Add((pair.Key, pair.Value));
        foreach (var fn in asset.Functions.OrderBy(f => f.Name.ToString(), StringComparer.OrdinalIgnoreCase))
            graphs.Add((fn.Name.ToString(), fn));

        var slices = new List<string>();
        var seen = new HashSet<UFunction>();
        foreach (var (name, fn) in graphs)
        {
            if (fn == null || !seen.Add(fn))
                continue;

            try
            {
                var decompiler = new FunctionDecompiler(new GlobalDecompilerContext(asset, context, fn));
                var result = decompiler.Decompile(null);
                if (result != null && !result.IsSuccessful)
                {
                    var problems = result.Problems?.Where(p => p.IsCritical).Select(p => p.Message).ToList() ?? new List<string>();
                    if (problems.Count > 0)
                        warnings.Add($"{entry.Path}: graph '{name}' decompiled with critical errors: {string.Join("; ", problems.Take(3))}");
                    else
                        warnings.Add($"{entry.Path}: graph '{name}' decompiled with warnings.");
                }

                var graph = decompiler.Graph;
                if (graph == null || graph.Nodes == null || graph.Nodes.Count == 0)
                    continue;

                try { graph.LayoutNodesMsagl(null, context.Options.UseMsagl); }
                catch (Exception e) { warnings.Add($"{entry.Path}: layout of graph '{name}' failed: {e.Message}"); }

                var text = BlueprintClipboardExporter.Export(
                    graph,
                    nodes: null,
                    new BlueprintClipboardOptions
                    {
                        BlueprintClassPath = asset.GeneratedClass?.GetPathName(),
                        ParentClassPath = asset.SuperStruct,
                        FunctionName = name,
                    });
                if (!string.IsNullOrWhiteSpace(text))
                    slices.Add(text.TrimEnd());
            }
            catch (Exception e)
            {
                warnings.Add($"{entry.Path}: graph '{name}' failed: {e.GetType().Name}: {e.Message}");
            }
        }

        var combined = CombineSlices(slices);
        return new T3DResult(combined, slices.Count, true, warnings);
    }

    /// <summary>Joins graph slices with exactly one blank line, without headers or synthetic comments.</summary>
    public static string CombineSlices(IEnumerable<string> slices)
    {
        var cleaned = slices
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.TrimEnd('\r', '\n', ' ', '\t'))
            .ToList();
        return cleaned.Count == 0 ? string.Empty : string.Join("\n\n", cleaned);
    }
}
