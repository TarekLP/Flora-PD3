using System;
using System.Collections.Generic;
using System.IO;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse.UE4.Assets.Exports.Sound.Node;
using CUE4Parse.UE4.Assets.Exports.Wwise;
using CUE4Parse_Conversion.Sounds;
using Flora.Core.Session;

namespace Flora.Core.Extraction;

public static class AudioExporter
{
    private static readonly HashSet<string> LooseAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "wem", "wav", "ogg", "at9", "adx", "hca", "binka", "rada", "opus", "xvag",
    };

    private static readonly object FileReadLock = new();

    public static bool IsAudioExport(UObject export) =>
        export is USoundWave or UAkMediaAssetData or USoundNodeWave;

    public static bool IsLooseAudioExtension(string extension) =>
        !string.IsNullOrEmpty(extension) && LooseAudioExtensions.Contains(extension.TrimStart('.'));

    public static bool IsLooseAudioFile(GameFile file) =>
        !file.IsUePackage && IsLooseAudioExtension(file.Extension);

    public static ExportOutcome Export(FloraProviderSession session, SelectedPackage package, UObject export, ExtractionOptions options)
    {
        var outcome = new ExportOutcome();
        try
        {
            export.Decode(shouldDecompress: true, out var audioFormat, out var data);
            if (string.IsNullOrWhiteSpace(audioFormat) || data == null || data.Length == 0)
            {
                outcome.Error = string.IsNullOrWhiteSpace(audioFormat)
                    ? "unsupported audio export (no audio format returned)"
                    : $"unsupported audio format '{audioFormat}'";
                return outcome;
            }

            var nativeExt = audioFormat.Trim().TrimStart('.').ToLowerInvariant();
            if (string.IsNullOrEmpty(nativeExt))
                nativeExt = "bin";

            var baseRelative = ExportPaths.GetExportBaseRelative(session, package.PackagePath, export);
            WriteConverted(session, package, export.Name, baseRelative, nativeExt, data, options, outcome);
        }
        catch (Exception e)
        {
            outcome.Error = $"{e.GetType().Name}: {e.Message}";
        }
        return outcome;
    }

    /// <summary>Exports a loose provider audio file (e.g. a Wwise .wem) found outside any package.</summary>
    public static ExportOutcome ExportRawFile(FloraProviderSession session, SelectedPackage package, ExtractionOptions options)
    {
        var outcome = new ExportOutcome();
        try
        {
            byte[]? data;
            lock (FileReadLock)
            {
                data = package.Entry.Read();
            }
            if (data == null || data.Length == 0)
            {
                outcome.Error = "audio file is empty or could not be read";
                return outcome;
            }

            var nativeExt = package.Entry.Extension.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(nativeExt))
                nativeExt = "bin";

            var baseRelative = ExportPaths.GetLooseFileBaseRelative(session, package.PackagePath);
            WriteConverted(session, package, package.Entry.Name, baseRelative, nativeExt, data, options, outcome);
        }
        catch (Exception e)
        {
            outcome.Error = $"{e.GetType().Name}: {e.Message}";
        }
        return outcome;
    }

    private static void WriteConverted(
        FloraProviderSession session,
        SelectedPackage package,
        string displayName,
        string baseRelative,
        string nativeExt,
        byte[] data,
        ExtractionOptions options,
        ExportOutcome outcome)
    {
        if (options.RawAudio || nativeExt == "wav")
        {
            var relative = $"{baseRelative}.{nativeExt}";
            ExportPaths.WriteAllBytes(options.OutputDirectory, relative, data, outcome.Files);
            outcome.Success = true;
            return;
        }

        var conversion = AudioConverter.Convert(data, nativeExt, session.CacheDirectory);
        if (conversion.Success && conversion.WavData is { Length: > 0 })
        {
            var relative = $"{baseRelative}.wav";
            ExportPaths.WriteAllBytes(options.OutputDirectory, relative, conversion.WavData, outcome.Files);
            outcome.Success = true;
            return;
        }

        outcome.Warnings.Add($"{package.PackagePath}: {displayName}: WAV conversion failed ({conversion.Error ?? "converter unavailable"}); wrote native .{nativeExt} output");
        var nativeRelative = $"{baseRelative}.{nativeExt}";
        ExportPaths.WriteAllBytes(options.OutputDirectory, nativeRelative, data, outcome.Files);
        outcome.Success = true;
    }
}
