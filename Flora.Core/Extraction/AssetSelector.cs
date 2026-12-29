using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using CUE4Parse.FileProvider.Objects;
using Flora.Core.Session;

namespace Flora.Core.Extraction;

public sealed class AssetSelectorException : Exception
{
    public AssetSelectorException(string message) : base(message) { }
}

public sealed record SelectedPackage(string PackagePath, string ProviderPath, GameFile Entry, bool Explicit, string? ExplicitObject = null);

/// <summary>Resolves user supplied package selectors against a mounted provider.</summary>
public sealed class AssetSelector
{
    private readonly FloraProviderSession _session;
    private readonly Dictionary<string, SelectedPackage> _packages = new(StringComparer.OrdinalIgnoreCase);

    public AssetSelector(FloraProviderSession session, bool includeLooseAudio = false)
    {
        _session = session;
        var provider = session.Provider;
        var project = provider.ProjectName;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in provider.Files.Values.Where(f => f.IsUePackage))
        {
            var providerPath = file.Path.Replace('\\', '/');
            var canonical = ProviderPathToPackage(providerPath, project);
            if (canonical == null)
                continue;
            if (!seen.Add(canonical))
                continue;
            _packages[canonical] = new SelectedPackage(canonical, providerPath, file, false);
        }

        if (includeLooseAudio)
        {
            foreach (var file in provider.Files.Values)
            {
                if (!AudioExporter.IsLooseAudioFile(file))
                    continue;
                var providerPath = file.Path.Replace('\\', '/');
                var canonical = ProviderPathToLooseFile(providerPath, project);
                if (canonical == null || !seen.Add(canonical))
                    continue;
                _packages[canonical] = new SelectedPackage(canonical, providerPath, file, false);
            }
        }
    }

    public IReadOnlyList<SelectedPackage> AllPackages =>
        _packages.Values.OrderBy(p => p.PackagePath, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Reads newline-separated sources from a file; blank lines and # comments are ignored.</summary>
    public static List<string> ReadSourcesFile(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new AssetSelectorException($"Source file does not exist: {full}");

        var result = new List<string>();
        foreach (var raw in File.ReadLines(full))
        {
            var line = raw.Trim();
            var comment = line.IndexOf('#');
            if (comment >= 0)
                line = line[..comment].Trim();
            if (line.Length > 0)
                result.Add(line);
        }
        return result;
    }

    public List<SelectedPackage> Resolve(IEnumerable<string> sources, IEnumerable<string>? includes = null, IEnumerable<string>? excludes = null)
    {
        var sourceList = sources.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim()).ToList();
        if (sourceList.Count == 0)
            throw new AssetSelectorException("At least one source plus is required.");

        var selected = new Dictionary<string, SelectedPackage>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in sourceList)
        {
            var (spec, objectName) = NormalizeSource(raw);
            var isGlob = spec.Contains('*') || spec.Contains('?');
            var found = new List<SelectedPackage>();

            if (isGlob)
            {
                foreach (var package in _packages.Values)
                {
                    if (GlobMatcher.IsMatch(package.PackagePath, spec))
                        found.Add(package with { Explicit = false });
                }
            }
            else
            {
                // exact package or object path
                if (_packages.TryGetValue(spec, out var exact))
                    found.Add(exact with { Explicit = true, ExplicitObject = objectName });

                // folder prefix (recursive)
                var prefix = spec.EndsWith('/') ? spec : spec + "/";
                foreach (var package in _packages.Values)
                {
                    if (package.PackagePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                        found.Add(package with { Explicit = false });
                }

                if (found.Count == 0)
                    throw new AssetSelectorException($"No package matched source '{raw}' (resolved to '{spec}').");
            }

            if (found.Count == 0)
                continue;

            foreach (var package in found)
            {
                if (selected.TryGetValue(package.PackagePath, out var existing))
                {
                    if (package.Explicit && !existing.Explicit)
                        selected[package.PackagePath] = existing with { Explicit = true, ExplicitObject = package.ExplicitObject };
                }
                else
                {
                    selected[package.PackagePath] = package;
                }
            }
        }

        var includeGlobs = (includes ?? Array.Empty<string>()).Where(g => !string.IsNullOrWhiteSpace(g)).ToList();
        var excludeGlobs = (excludes ?? Array.Empty<string>()).Where(g => !string.IsNullOrWhiteSpace(g)).ToList();

        var filtered = selected.Values
            .Where(p => includeGlobs.Count == 0 || includeGlobs.Any(g => GlobMatcher.IsMatch(p.PackagePath, g)))
            .Where(p => excludeGlobs.Count == 0 || !excludeGlobs.Any(g => GlobMatcher.IsMatch(p.PackagePath, g)))
            .OrderBy(p => p.PackagePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.PackagePath, StringComparer.Ordinal)
            .ToList();

        return filtered;
    }

    private (string Package, string? ObjectName) NormalizeSource(string raw)
    {
        var value = raw.Trim().Replace('\\', '/');
        if (value.Length == 0)
            throw new AssetSelectorException("Empty source selector.");

        if (value.StartsWith("/", StringComparison.Ordinal))
        {
            // absolute /Game/... or /Engine/...
        }
        else if (value.StartsWith("Game/", StringComparison.OrdinalIgnoreCase) ||
                 value.StartsWith("Engine/", StringComparison.OrdinalIgnoreCase))
        {
            value = "/" + value;
        }
        else
        {
            var project = _session.Provider.ProjectName;
            if (!string.IsNullOrEmpty(project) &&
                (value.StartsWith(project + "/Content/", StringComparison.OrdinalIgnoreCase) ||
                 value.StartsWith(project + "/Plugins/", StringComparison.OrdinalIgnoreCase) ||
                 value.StartsWith(project + "/Config/", StringComparison.OrdinalIgnoreCase)))
            {
                var normalizedProvider = value;
                if (IsLooseAudioSourcePath(normalizedProvider))
                {
                    var looseCanonical = ProviderPathToLooseFile(normalizedProvider, project);
                    if (looseCanonical != null)
                        return (looseCanonical, null);
                }
                var canonical = ProviderPathToPackage(normalizedProvider + (normalizedProvider.Contains('.') ? "" : ".uasset"), project);
                if (canonical != null)
                {
                    var (pkg, obj) = SplitObjectSuffix(canonical);
                    return (pkg, obj);
                }
            }
            value = "/Game/" + value;
        }

        value = value.TrimEnd('/');
        if (value.Length == 0)
            throw new AssetSelectorException($"Invalid source selector '{raw}'.");

        // Loose audio files keep their extension and are addressed directly.
        if (IsLooseAudioSourcePath(value))
            return (value, null);

        // Strip .uasset/.umap extension then an object suffix (.ObjectName) from the last path part.
        value = StripPackageExtension(value);
        return SplitObjectSuffix(value);
    }

    private static bool IsLooseAudioSourcePath(string path)
    {
        var lastSlash = path.LastIndexOf('/');
        var lastDot = path.LastIndexOf('.');
        if (lastDot <= lastSlash || lastDot == path.Length - 1)
            return false;
        return AudioExporter.IsLooseAudioExtension(path[(lastDot + 1)..]);
    }

    private static string? ProviderPathToLooseFile(string providerPath, string projectName)
    {
        var normalized = providerPath.Replace('\\', '/').TrimStart('/');
        if (!string.IsNullOrEmpty(projectName) &&
            normalized.StartsWith(projectName + "/Content/", StringComparison.OrdinalIgnoreCase))
            return "/Game/" + normalized[(projectName.Length + "/Content/".Length)..];

        if (normalized.StartsWith("Engine/Content/", StringComparison.OrdinalIgnoreCase))
            return "/Engine/" + normalized["Engine/Content/".Length..];

        return null;
    }

    private static (string Package, string? ObjectName) SplitObjectSuffix(string path)
    {
        var lastSlash = path.LastIndexOf('/');
        var lastDot = path.LastIndexOf('.');
        if (lastDot > lastSlash)
            return (path[..lastDot], path[(lastDot + 1)..]);
        return (path, null);
    }

    private static string StripPackageExtension(string path)
    {
        var lastSlash = path.LastIndexOf('/');
        var lastDot = path.LastIndexOf('.');
        if (lastDot > lastSlash)
        {
            var ext = path[(lastDot + 1)..];
            if (ext.Equals("uasset", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals("umap", StringComparison.OrdinalIgnoreCase))
                path = path[..lastDot];
        }
        return path;
    }

    private static string StripObjectSuffix(string path)
    {
        var lastSlash = path.LastIndexOf('/');
        var lastDot = path.LastIndexOf('.');
        if (lastDot > lastSlash)
            path = path[..lastDot];
        return path;
    }

    private static string? ProviderPathToPackage(string providerPath, string projectName)
    {
        var normalized = providerPath.Replace('\\', '/').TrimStart('/');
        var lastSlash = normalized.LastIndexOf('/');
        var lastDot = normalized.LastIndexOf('.');
        if (lastDot > lastSlash)
            normalized = normalized[..lastDot];

        if (!string.IsNullOrEmpty(projectName) &&
            normalized.StartsWith(projectName + "/Content/", StringComparison.OrdinalIgnoreCase))
            return "/Game/" + normalized[(projectName.Length + "/Content/".Length)..];

        if (normalized.StartsWith("Engine/Content/", StringComparison.OrdinalIgnoreCase))
            return "/Engine/" + normalized["Engine/Content/".Length..];

        if (!string.IsNullOrEmpty(projectName) &&
            normalized.StartsWith(projectName + "/", StringComparison.OrdinalIgnoreCase))
            return "/" + projectName + "/" + normalized[(projectName.Length + 1)..];

        return null;
    }

    /// <summary>Canonical package path to a relative output path (no leading slash), e.g. /Game/A/B -> Game/A/B.</summary>
    public static string PackageToOutputRelative(string packagePath) =>
        packagePath.TrimStart('/').Replace('\\', '/');
}

public static class GlobMatcher
{
    private static readonly Dictionary<string, Regex> Cache = new(StringComparer.Ordinal);

    public static bool IsMatch(string path, string glob)
    {
        var normalizedPath = path.Replace('\\', '/').TrimStart('/');
        var normalizedGlob = glob.Replace('\\', '/').Trim();

        if (normalizedGlob.Contains('/'))
        {
            normalizedGlob = normalizedGlob.TrimStart('/');
            return GetRegex(normalizedGlob).IsMatch(normalizedPath);
        }

        // A glob without a slash may match a single path segment (the package name).
        var name = normalizedPath[(normalizedPath.LastIndexOf('/') + 1)..];
        return GetRegex(normalizedGlob).IsMatch(name);
    }

    private static Regex GetRegex(string glob)
    {
        lock (Cache)
        {
            if (Cache.TryGetValue(glob, out var cached))
                return cached;

            var pattern = new StringBuilder("^");
            for (var i = 0; i < glob.Length; i++)
            {
                var c = glob[i];
                if (c == '*')
                {
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        i++;
                        if (i + 1 < glob.Length && glob[i + 1] == '/')
                        {
                            i++;
                            pattern.Append("(?:.*/)?");
                        }
                        else
                        {
                            pattern.Append(".*");
                        }
                    }
                    else
                    {
                        pattern.Append("[^/]*");
                    }
                }
                else if (c == '?')
                {
                    pattern.Append("[^/]");
                }
                else
                {
                    pattern.Append(Regex.Escape(c.ToString()));
                }
            }

            pattern.Append('$');
            var regex = new Regex(pattern.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
            Cache[glob] = regex;
            return regex;
        }
    }
}
