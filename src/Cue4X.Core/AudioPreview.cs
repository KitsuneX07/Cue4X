using CUE4Parse.FileProvider;
using System.Buffers.Binary;

namespace Cue4X.Core;

public sealed record AudioClip(string Id, string Path, int Bytes, int SampleRateHz, int Channels, int Frames, double DurationMs);

public static class AudioPreview
{
    public static AudioClip? Create(GameMount mount, ResourceIndex index, string id, int durationMs, string cache, IReadOnlyList<string> roots, string? audioFormat = null)
    {
        if (mount.Info.Partial) throw new SelectionError("mount_failed");
        var bytes = TryDecode(mount, index.Resolve(id), durationMs, audioFormat);
        if (bytes == null) return null;
        var rate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(24));
        var channels = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(22));
        var frames = (bytes.Length - 44) / (channels * 2);
        var path = PreviewCache.Store(cache, roots, bytes, ".wav");
        return new(id, path, bytes.Length, rate, channels, frames, frames * 1000d / rate);
    }

    private static byte[]? TryDecode(GameMount mount, Selection selection, int durationMs, string? audioFormat)
    {
        if (durationMs is < 1 or > 30000) throw new SelectionError("invalid_argument");
        const int maxBytes = 64 * 1024 * 1024;
        var file = selection.File;
        try
        {
            if (selection.Slot is int slot)
            {
                var package = mount.Provider.LoadPackage(file);
                if (slot >= package.ExportMapLength) throw new SelectionError("not_found");
                var wave = AssetExport.Sound(package, slot);
                if (wave == null) return null;
                if (wave.RunningPlatformData?.Chunks.Sum(chunk => (long?)chunk?.BulkData.GetDataSize()) > maxBytes ||
                    wave.RawData?.GetDataSize() > maxBytes ||
                    wave.CompressedFormatData?.Formats.Count == 1 && wave.CompressedFormatData.Formats.Values.Any(data => data.GetDataSize() > maxBytes) == true)
                    throw new NotSupportedException();
                return AudioExport.Extract(wave, "wav", durationMs, audioFormat);
            }
            if (audioFormat != null || file.IsUePackage) throw new SelectionError("invalid_argument");
            if (!AudioExport.Supports(file.Extension.ToLowerInvariant()) || file.Size > maxBytes)
                throw new NotSupportedException();
            return AudioExport.Convert(file.Read(), "wav", durationMs, file.Extension.ToLowerInvariant());
        }
        catch (SelectionError) { throw; }
        catch (NotSupportedException) { throw new SelectionError("unsupported"); }
        catch (Exception) { throw new SelectionError("decode_failed"); }
    }
}
