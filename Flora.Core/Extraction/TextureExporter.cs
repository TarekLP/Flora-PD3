using System;
using System.Collections.Generic;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Textures;
using Flora.Core.Session;

namespace Flora.Core.Extraction;

public static class TextureExporter
{
    public static ExportOutcome Export(FloraProviderSession session, SelectedPackage package, UTexture texture, ExtractionOptions options)
    {
        var outcome = new ExportOutcome();
        try
        {
            var platform = session.Profile.TexturePlatform;
            var baseRelative = ExportPaths.GetExportBaseRelative(session, package.PackagePath, texture);

            var slices = new List<(string Suffix, CTexture? Texture)>();
            if (texture is UTexture2DArray textureArray)
            {
                var decoded = textureArray.DecodeTextureArray(platform);
                if (decoded == null || decoded.Length == 0)
                {
                    outcome.Error = "texture array produced no decoded layers";
                    return outcome;
                }
                for (var i = 0; i < decoded.Length; i++)
                    slices.Add(($"_{i}", decoded[i]));
            }
            else
            {
                var decoded = texture.Decode(platform);
                if (decoded != null && texture is UTextureCube cube)
                    decoded = cube.AsPanorama(decoded);
                slices.Add((string.Empty, decoded));
            }

            foreach (var (suffix, slice) in slices)
            {
                if (slice == null)
                {
                    outcome.Warnings.Add($"{package.PackagePath}: {texture.Name}: decoded texture slice is null");
                    continue;
                }

                var (bytes, extension) = Encode(slice, options);
                var relative = $"{baseRelative}{suffix}.{extension}";
                ExportPaths.WriteAllBytes(options.OutputDirectory, relative, bytes, outcome.Files);
            }

            if (outcome.Files.Count == 0)
                outcome.Error = "texture could not be decoded";
            else
                outcome.Success = true;
        }
        catch (Exception e)
        {
            outcome.Error = $"{e.GetType().Name}: {e.Message}";
        }
        return outcome;
    }

    private static (byte[] Bytes, string Extension) Encode(CTexture texture, ExtractionOptions options)
    {
        if (options.Hdr && PixelFormatUtils.IsHDR(texture.PixelFormat))
        {
            var hdrBytes = texture.Encode(options.TextureFormat, true, out var hdrExtension);
            if (hdrBytes.Length == 0 || string.IsNullOrEmpty(hdrExtension) || hdrExtension == "unk")
                throw new InvalidOperationException("HDR texture encoding produced no data.");
            return (hdrBytes, hdrExtension);
        }

        if (options.TextureFormat == ETextureFormat.Dds)
            return (DdsWriter.Encode(texture), "dds");

        var bytes = texture.Encode(options.TextureFormat, false, out var extension);
        if (bytes.Length == 0 || string.IsNullOrEmpty(extension) || extension == "unk")
            throw new InvalidOperationException($"Texture format '{options.TextureFormat}' is not supported.");
        return (bytes, extension);
    }
}

internal static class TextureCubeExtensions
{
    public static CTexture AsPanorama(this UTextureCube _, CTexture decoded) => decoded.ToPanorama();
}
