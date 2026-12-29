using System;
using System.Buffers.Binary;
using System.IO;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Textures;

namespace Flora.Core.Extraction;

/// <summary>Writes an uncompressed 8-bit DDS file from a decoded CTexture.</summary>
public static class DdsWriter
{
    private const uint DdsMagic = 0x20534444; // "DDS "
    private const uint DdsdCaps = 0x1;
    private const uint DdsdHeight = 0x2;
    private const uint DdsdWidth = 0x4;
    private const uint DdsdPitch = 0x8;
    private const uint DdsdPixelFormat = 0x1000;
    private const uint DdpfAlphapixels = 0x1;
    private const uint DdpfRgb = 0x40;
    private const uint DdpfLuminance = 0x20000;
    private const uint DdscapsTexture = 0x1000;

    public static byte[] Encode(CTexture texture)
    {
        if (texture.Width <= 0 || texture.Height <= 0 || texture.Data.Length == 0)
            throw new InvalidOperationException("Texture has no decodable pixels.");

        var width = texture.Width;
        var height = texture.Height;
        byte[] pixels;
        uint bitCount;
        uint rMask, gMask, bMask, aMask, pixelFlags;

        var expected32 = width * height * 4;
        var expected8 = width * height;

        if ((texture.PixelFormat is EPixelFormat.PF_B8G8R8A8 or EPixelFormat.PF_A8R8G8B8) && texture.Data.Length >= expected32)
        {
            pixels = texture.Data[..expected32];
            bitCount = 32;
            pixelFlags = DdpfRgb | DdpfAlphapixels;
            rMask = 0x00FF0000;
            gMask = 0x0000FF00;
            bMask = 0x000000FF;
            aMask = 0xFF000000;
        }
        else if (texture.PixelFormat is EPixelFormat.PF_R8G8B8A8 && texture.Data.Length >= expected32)
        {
            pixels = texture.Data[..expected32];
            bitCount = 32;
            pixelFlags = DdpfRgb | DdpfAlphapixels;
            rMask = 0x000000FF;
            gMask = 0x0000FF00;
            bMask = 0x00FF0000;
            aMask = 0xFF000000;
        }
        else if (texture.PixelFormat is EPixelFormat.PF_R8 or EPixelFormat.PF_G8 && texture.Data.Length >= expected8)
        {
            pixels = texture.Data[..expected8];
            bitCount = 8;
            pixelFlags = DdpfLuminance;
            rMask = 0xFF;
            gMask = 0;
            bMask = 0;
            aMask = 0;
        }
        else
        {
            pixels = ConvertToRgba(texture, width, height);
            bitCount = 32;
            pixelFlags = DdpfRgb | DdpfAlphapixels;
            rMask = 0x000000FF;
            gMask = 0x0000FF00;
            bMask = 0x00FF0000;
            aMask = 0xFF000000;
        }

        var bytesPerPixel = bitCount / 8;
        using var stream = new MemoryStream(4 + 124 + pixels.Length);
        using var writer = new BinaryWriter(stream);

        writer.Write(DdsMagic);
        writer.Write(124u);
        writer.Write(DdsdCaps | DdsdHeight | DdsdWidth | DdsdPitch | DdsdPixelFormat);
        writer.Write((uint)height);
        writer.Write((uint)width);
        writer.Write((uint)(width * bytesPerPixel));
        writer.Write(0u); // depth
        writer.Write(1u); // mip count
        for (var i = 0; i < 11; i++)
            writer.Write(0u);

        // DDS_PIXELFORMAT
        writer.Write(32u);
        writer.Write(pixelFlags);
        writer.Write(0u); // fourCC
        writer.Write(bitCount);
        writer.Write(rMask);
        writer.Write(gMask);
        writer.Write(bMask);
        writer.Write(aMask);

        writer.Write(DdscapsTexture);
        writer.Write(0u); // caps2
        writer.Write(0u); // caps3
        writer.Write(0u); // caps4
        writer.Write(0u); // reserved2
        writer.Write(pixels);
        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] ConvertToRgba(CTexture texture, int width, int height)
    {
        using var bitmap = texture.ToSkBitmap();
        var result = new byte[width * height * 4];
        var colors = bitmap.Pixels;
        var offset = 0;
        for (var i = 0; i < colors.Length && i < width * height; i++)
        {
            var color = colors[i];
            result[offset++] = color.Red;
            result[offset++] = color.Green;
            result[offset++] = color.Blue;
            result[offset++] = color.Alpha;
        }
        return result;
    }
}
