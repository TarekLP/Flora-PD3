using System.Buffers.Binary;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Textures;
using Flora.Core.Blueprints;
using Flora.Core.Extraction;

namespace Flora.Core.Tests;

public sealed class FormatAndT3DTests
{
    [Fact]
    public void CombineSlices_ReturnsEmpty_WhenNoUsableSlices()
    {
        Assert.Equal(string.Empty, BlueprintT3DService.CombineSlices(Array.Empty<string>()));
        Assert.Equal(string.Empty, BlueprintT3DService.CombineSlices(new[] { "", "  ", "\r\n" }));
    }

    [Fact]
    public void CombineSlices_JoinsWithOneBlankLine_TrimsTrailingWhitespace_AndAddsNoHeaders()
    {
        var events = "BEGIN OBJECT class=/Script/BlueprintGraph.K2Node_Event Name=\"EventGraph\"\r\nEND OBJECT\r\n\r\n";
        var function = "BEGIN OBJECT class=/Script/BlueprintGraph.K2Node_FunctionEntry Name=\"Foo\"\nEND OBJECT\n";
        var combined = BlueprintT3DService.CombineSlices(new[] { events, function });

        Assert.Equal(
            "BEGIN OBJECT class=/Script/BlueprintGraph.K2Node_Event Name=\"EventGraph\"\r\nEND OBJECT\n\n" +
            "BEGIN OBJECT class=/Script/BlueprintGraph.K2Node_FunctionEntry Name=\"Foo\"\nEND OBJECT",
            combined);
        Assert.DoesNotContain("//", combined);
        Assert.StartsWith("BEGIN OBJECT", combined);
    }

    [Fact]
    public void CombineSlices_PreservesOrder_ForDeterministicEventThenFunctionOutput()
    {
        var slices = new[] { "event-a", "event-b", "function-a", "function-b" };
        Assert.Equal("event-a\n\nevent-b\n\nfunction-a\n\nfunction-b", BlueprintT3DService.CombineSlices(slices));
    }

    [Fact]
    public void DdsWriter_EncodesRgba32HeaderAndPixels()
    {
        var pixels = new byte[]
        {
            1, 2, 3, 4,
            5, 6, 7, 8,
            9, 10, 11, 12,
            13, 14, 15, 16,
        };
        var texture = new CTexture(2, 2, EPixelFormat.PF_R8G8B8A8, pixels);

        var dds = DdsWriter.Encode(texture);

        Assert.Equal(128 + pixels.Length, dds.Length);
        Assert.Equal(0x20534444u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(0, 4)));
        Assert.Equal(124u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(4, 4)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(12, 4)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(16, 4)));
        Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(20, 4)));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(28, 4)));
        Assert.Equal(32u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(76, 4)));
        Assert.Equal(0x41u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(80, 4)));
        Assert.Equal(32u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(88, 4)));
        Assert.Equal(0x000000FFu, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(92, 4)));
        Assert.Equal(0x0000FF00u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(96, 4)));
        Assert.Equal(0x00FF0000u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(100, 4)));
        Assert.Equal(0xFF000000u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(104, 4)));
        Assert.Equal(0x1000u, BinaryPrimitives.ReadUInt32LittleEndian(dds.AsSpan(108, 4)));
        Assert.Equal(pixels, dds[128..]);
    }

    [Fact]
    public void DdsWriter_EncodesBgra32WithSwappedMasks_AndGray8AsLuminance()
    {
        var bgra = new byte[] { 10, 20, 30, 40 };
        var bgraDds = DdsWriter.Encode(new CTexture(1, 1, EPixelFormat.PF_B8G8R8A8, bgra));
        Assert.Equal(0x00FF0000u, BinaryPrimitives.ReadUInt32LittleEndian(bgraDds.AsSpan(92, 4)));
        Assert.Equal(0x000000FFu, BinaryPrimitives.ReadUInt32LittleEndian(bgraDds.AsSpan(100, 4)));
        Assert.Equal(bgra, bgraDds[128..]);

        var gray = new byte[] { 5, 250 };
        var grayDds = DdsWriter.Encode(new CTexture(2, 1, EPixelFormat.PF_R8, gray));
        Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(grayDds.AsSpan(88, 4)));
        Assert.Equal(0x20000u, BinaryPrimitives.ReadUInt32LittleEndian(grayDds.AsSpan(80, 4)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(grayDds.AsSpan(20, 4)));
        Assert.Equal(gray, grayDds[128..]);
    }

    [Fact]
    public void DdsWriter_RejectsEmptyTextureData()
    {
        var texture = new CTexture(2, 2, EPixelFormat.PF_R8G8B8A8, Array.Empty<byte>());
        Assert.Throws<InvalidOperationException>(() => DdsWriter.Encode(texture));
    }

    [Fact]
    public void AudioConverter_ReportsMissingExternalTools()
    {
        var cache = Path.Combine(Path.GetTempPath(), "flora-audio-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(cache);
        try
        {
            Assert.Null(AudioConverter.FindConverter(cache, "nonexistent-" + Guid.NewGuid().ToString("N") + ".exe"));

            var unknown = AudioConverter.Convert(new byte[] { 1, 2, 3 }, "unknownext", cache);
            Assert.False(unknown.Success);
            Assert.Null(unknown.WavData);
            Assert.Contains("vgmstream", unknown.Error, StringComparison.OrdinalIgnoreCase);

            var rada = AudioConverter.Convert(new byte[] { 1, 2, 3 }, "rada", cache);
            Assert.False(rada.Success);
            Assert.Contains("radadec", rada.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(cache, recursive: true); } catch { }
        }
    }
}
