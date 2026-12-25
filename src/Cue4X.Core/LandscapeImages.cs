using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Actor;
using CUE4Parse.UE4.Assets.Exports.Component.Landscape;
using CUE4Parse.UE4.Assets.Exports.Texture;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace Cue4X.Core;

internal static class LandscapeImages
{
    internal record Tile(int X, int Y, int Quads, int Sections, int Stride, int Offset, byte[] Data,
        Dictionary<string, (byte[] Bytes, int Channel)> Layers);

    internal static Artifact Write(string id, UObject obj, ETexturePlatform platform, string format, string path,
        string directory, string root, bool overwrite, HashSet<string> paths, CancellationToken token)
    {
        ULandscapeComponent[] components = obj switch
        {
            ULandscapeComponent component => [component],
            ALandscapeProxy proxy => proxy.LandscapeComponents.Select(index =>
                index.Load<ULandscapeComponent>() ?? throw new SelectionError("decode_failed")).ToArray(),
            _ => throw new SelectionError("unsupported")
        };
        if (platform != ETexturePlatform.DesktopMobile) throw new SelectionError("unsupported");
        var weights = format == "weightmap";
        var tiles = components.Select(c => Read(c, weights)).ToArray();
        if (tiles.Length == 0) throw new SelectionError("decode_failed");
        string?[] layers = weights
            ? tiles.SelectMany(t => t.Layers.Keys).Distinct().Order(StringComparer.Ordinal).ToArray()
            : new string?[] { null };
        if (layers.Length == 0) throw new SelectionError("unsupported");
        if (layers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != layers.Length)
            throw new SelectionError("decode_failed");
        var outputs = layers.Select((layer, i) =>
        {
            var target = i == 0 ? path : Path.ChangeExtension(path, $"{i}.png");
            if (i > 0 && (AssetExport.Unsafe(Path.GetFileName(target)) || !paths.Add(target) || AssetExport.Linked(target)))
                throw new SelectionError("invalid_argument");
            var bytes = Encode(tiles, layer, token);
            return new RawExport.Output(target, () => bytes, "weightmap", Source: layer);
        }).ToArray();
        return RawExport.Publish(id, outputs, directory, root, overwrite, token);
    }

    private static Tile Read(ULandscapeComponent c, bool weights)
    {
        var size = checked((c.SubsectionSizeQuads + 1) * c.NumSubsections);
        if (c.NumSubsections is not (1 or 2) || c.SubsectionSizeQuads <= 0 ||
            c.ComponentSizeQuads != checked(c.NumSubsections * c.SubsectionSizeQuads))
            throw new SelectionError("decode_failed");

        byte[] Pixels(UTexture2D texture, int x, int y)
        {
            if (texture.Format != EPixelFormat.PF_B8G8R8A8) throw new SelectionError("unsupported");
            var mip = texture.GetMip(0) ?? throw new SelectionError("decode_failed");
            var data = mip.BulkData?.Data;
            if (x < 0 || y < 0 || x > mip.SizeX - size || y > mip.SizeY - size ||
                mip.SizeX != texture.PlatformData.SizeX || mip.SizeY != texture.PlatformData.SizeY ||
                data == null || data.Length != checked(mip.SizeX * mip.SizeY * 4))
                throw new SelectionError("decode_failed");
            return data;
        }

        var tile = new Tile(c.SectionBaseX, c.SectionBaseY, c.SubsectionSizeQuads, c.NumSubsections, size, 0, [], []);
        if (!weights)
        {
            var height = c.GetHeightmap() ?? throw new SelectionError("decode_failed");
            var stride = height.PlatformData.SizeX;
            var x = checked((int)Math.Round(stride * c.HeightmapScaleBias.Z));
            var y = checked((int)Math.Round(height.PlatformData.SizeY * c.HeightmapScaleBias.W));
            return tile with { Data = Pixels(height, x, y), Stride = stride, Offset = checked(y * stride + x) };
        }

        var used = new HashSet<(UTexture2D, byte)>();
        var textures = c.GetWeightmapTextures();
        foreach (var allocation in c.WeightmapLayerAllocations)
        {
            var layer = allocation.LayerInfo.ResolvedObject?.GetPathName();
            var channel = allocation.WeightmapTextureChannel;
            if (string.IsNullOrWhiteSpace(layer) || allocation.LayerInfo.IsNull || channel >= 4 ||
                allocation.WeightmapTextureIndex >= textures.Length)
                throw new SelectionError("decode_failed");
            var texture = textures[allocation.WeightmapTextureIndex];
            if (texture.PlatformData.SizeX != size || texture.PlatformData.SizeY != size)
                throw new SelectionError("unsupported");
            if (!used.Add((texture, channel)) || !tile.Layers.TryAdd(layer, (Pixels(texture, 0, 0), channel)))
                throw new SelectionError("decode_failed");
        }
        return tile;
    }

    internal static byte[] Encode(Tile[] tiles, string? layer, CancellationToken token = default)
    {
        var minX = tiles.Min(t => t.X);
        var minY = tiles.Min(t => t.Y);
        var side = checked(tiles[0].Sections * tiles[0].Quads);
        var width = checked(tiles.Max(t => t.X) - minX + side + 1);
        var height = checked(tiles.Max(t => t.Y) - minY + side + 1);
        if (tiles.Any(t => t.Sections * t.Quads != side || (t.X - minX) % side != 0 || (t.Y - minY) % side != 0)
            || tiles.DistinctBy(t => (t.X, t.Y)).Count() != tiles.Length ||
            (long)((width - 1) / side) * ((height - 1) / side) != tiles.Length)
            throw new SelectionError("unsupported");

        var values = new ushort[checked(width * height)];
        var seen = new bool[values.Length];
        foreach (var tile in tiles)
        {
            var allocated = tile.Layers.TryGetValue(layer ?? "", out var paint);
            ReadOnlySpan<int> bgra = [2, 1, 0, 3];
            var channel = allocated ? bgra[paint.Channel] : 0;
            // Each subsection repeats the previous subsection's last row and column.
            int Vertex(int texel) => texel - texel / (tile.Quads + 1);
            var size = side + tile.Sections;
            for (var y = 0; y < size; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = 0; x < size; x++)
                {
                    var index = (tile.Y - minY + Vertex(y)) * width + (tile.X - minX + Vertex(x));
                    var offset = (tile.Offset + y * tile.Stride + x) * 4;
                    var value = layer == null ? (tile.Data[offset + 2] << 8) | tile.Data[offset + 1]
                        : allocated ? paint.Bytes[offset + channel] : 0;
                    if (seen[index] && values[index] != value) throw new SelectionError("decode_failed");
                    values[index] = (ushort)value;
                    seen[index] = true;
                }
            }
        }
        using var stream = new MemoryStream();
        if (layer == null)
        {
            using var image = Image.LoadPixelData<L16>(System.Runtime.InteropServices.MemoryMarshal.AsBytes(values.AsSpan()), width, height);
            image.SaveAsPng(stream, new PngEncoder { BitDepth = PngBitDepth.Bit16 });
        }
        else
        {
            using var image = Image.LoadPixelData<L8>(Array.ConvertAll(values, v => (byte)v), width, height);
            image.SaveAsPng(stream);
        }
        return stream.ToArray();
    }
}
