using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using CUE4Parse.UE4.CriWare.Decoders.ADX;
using CUE4Parse.UE4.CriWare.Decoders.HCA;
using FModel.Framework.Audio.Binka;

namespace Flora.Core.Extraction;

public sealed record AudioConversionResult(bool Success, byte[]? WavData, bool IsWav, string? Error);

/// <summary>Converts provider audio payloads to WAV using built-in decoders or optional external tools.</summary>
public static class AudioConverter
{
    public static AudioConversionResult Convert(byte[] data, string extension, string cacheDirectory)
    {
        var ext = extension.ToLowerInvariant();

        // Built-in Bink Audio decoder.
        if (BinkaAudio.IsBinka(data))
        {
            if (BinkaAudio.TryDecodeToWav(data, out var wav, out var binkError) && wav is { Length: > 0 })
                return new AudioConversionResult(true, wav, true, null);

            // fall through to external converters
            var binkFallbackError = binkError;
            var external = TryExternal(data, ext, cacheDirectory);
            if (external.Success)
                return external;
            return new AudioConversionResult(false, null, false, $"built-in Bink decoder failed ({binkFallbackError}); {external.Error}");
        }

        if (ext == "hca")
        {
            try
            {
                var wav = HcaWaveStream.ConvertHcaToWav(data, 0);
                if (wav is { Length: > 0 })
                    return new AudioConversionResult(true, wav, false, null);
            }
            catch (Exception e)
            {
                var external = TryExternal(data, ext, cacheDirectory);
                if (external.Success)
                    return external;
                return new AudioConversionResult(false, null, false, $"HCA decode failed: {e.Message}; {external.Error}");
            }
        }
        else if (ext == "adx")
        {
            try
            {
                var wav = AdxDecoder.ConvertAdxToWav(data, 0);
                if (wav is { Length: > 0 })
                    return new AudioConversionResult(true, wav, false, null);
            }
            catch (Exception e)
            {
                var external = TryExternal(data, ext, cacheDirectory);
                if (external.Success)
                    return external;
                return new AudioConversionResult(false, null, false, $"ADX decode failed: {e.Message}; {external.Error}");
            }
        }

        if (ext == "rada")
        {
            var decoder = FindConverter(cacheDirectory, $"{ext}dec.exe");
            if (decoder == null)
                return new AudioConversionResult(false, null, false, $"rada decoder '{ext}dec.exe' was not found");
            return RunConverter(data, ext, decoder, cacheDirectory, vgmstreamStyle: false);
        }

        return TryExternal(data, ext, cacheDirectory);
    }

    private static AudioConversionResult TryExternal(byte[] data, string extension, string cacheDirectory)
    {
        var vgmstream = FindConverter(cacheDirectory, "test.exe") ?? FindConverter(cacheDirectory, "vgmstream-cli.exe");
        if (vgmstream == null)
            return new AudioConversionResult(false, null, false, "vgmstream (test.exe / vgmstream-cli.exe) was not found");
        return RunConverter(data, extension, vgmstream, cacheDirectory, vgmstreamStyle: true);
    }

    private static AudioConversionResult RunConverter(byte[] data, string extension, string converterPath, string cacheDirectory, bool vgmstreamStyle)
    {
        var tempDirectory = Path.Combine(cacheDirectory, "tmp", "audio-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDirectory);
            var input = Path.Combine(tempDirectory, "input." + (string.IsNullOrWhiteSpace(extension) ? "bin" : extension));
            var output = Path.Combine(tempDirectory, "output.wav");
            File.WriteAllBytes(input, data);

            var arguments = vgmstreamStyle
                ? $"-o \"{output}\" \"{input}\""
                : $"-i \"{input}\" -o \"{output}\"";

            var startInfo = new ProcessStartInfo
            {
                FileName = converterPath,
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            using var process = Process.Start(startInfo);
            if (process == null)
                return new AudioConversionResult(false, null, false, $"could not start converter '{Path.GetFileName(converterPath)}'");

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30000))
            {
                try { process.Kill(true); } catch { }
                return new AudioConversionResult(false, null, false, $"converter '{Path.GetFileName(converterPath)}' timed out");
            }

            var exitCode = process.ExitCode;
            _ = stdout.GetAwaiter().GetResult();
            _ = stderr.GetAwaiter().GetResult();
            if (exitCode != 0 || !File.Exists(output))
                return new AudioConversionResult(false, null, false, $"converter '{Path.GetFileName(converterPath)}' failed with exit code {exitCode}");

            var wav = File.ReadAllBytes(output);
            if (wav.Length == 0)
                return new AudioConversionResult(false, null, false, $"converter '{Path.GetFileName(converterPath)}' produced an empty WAV file");
            return new AudioConversionResult(true, wav, true, null);
        }
        catch (Exception e)
        {
            return new AudioConversionResult(false, null, false, $"{e.GetType().Name}: {e.Message}");
        }
        finally
        {
            try { if (Directory.Exists(tempDirectory)) Directory.Delete(tempDirectory, true); } catch { }
        }
    }

    public static string? FindConverter(string cacheDirectory, string fileName)
    {
        var baseDirectory = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(cacheDirectory, "tools", fileName),
            Path.Combine(cacheDirectory, ".data", fileName),
            Path.Combine(cacheDirectory, "tools", "vgmstream", fileName),
            Path.Combine(cacheDirectory, fileName),
            Path.Combine(baseDirectory, "tools", fileName),
            Path.Combine(baseDirectory, ".data", fileName),
            Path.Combine(baseDirectory, "tools", "vgmstream", fileName),
            Path.Combine(baseDirectory, fileName),
        };
        return candidates.FirstOrDefault(File.Exists);
    }
}
