using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Textures;

namespace Cue4X.Core;

internal static class VirtualTexture
{
    public static int[] Levels(UTexture texture, string? mip)
    {
        var vt = texture.PlatformData.VTData!;
        var index = mip is null or "all" ? -1 : int.Parse(mip, System.Globalization.CultureInfo.InvariantCulture);
        if (index >= vt.NumMips)
            throw new SelectionError("not_found");
        if (texture is not UTexture2D || texture.PlatformData.FirstMipToSerialize < 0 ||
            vt.IsLegacyData() || vt.NumLayers != 1)
            throw new SelectionError("unsupported");
        if (!vt.IsInitialized() || vt.NumMips is 0 or > 32 || vt.TileSize > 8192 ||
            vt.TileBorderSize > vt.TileSize || vt.TileOffsetData!.Length < vt.NumMips)
            throw new SelectionError("decode_failed");

        var first = TextureDecoder.GetMinLevel(vt);
        if (mip is null or "all")
        {
            var available = Enumerable.Range(first, (int)vt.NumMips - first).Where(Available);
            var levels = (mip == null ? available.Take(1) : available).ToArray();
            return levels.Length > 0 ? levels : throw new SelectionError("unsupported");
        }

        if (index < first || !Available(index)) throw new SelectionError("unsupported");
        return [index];

        bool Available(int level)
        {
            var grid = vt.GetTileOffsetData(level);
            var width = vt.Width >> level;
            var height = vt.Height >> level;
            if (width == 0 || height == 0 || (ulong)grid.Width * vt.TileSize != width ||
                (ulong)grid.Height * vt.TileSize != height || (ulong)width * height > 67108864 ||
                grid.MaxAddress > 67108864 || grid.MaxAddress > 1 && grid.Width == 1 && grid.Height == 1)
                return false;

            // DecodeVT skips missing tiles in an uninitialized buffer and overlays layers.
            var format = PixelFormatUtils.PixelFormats[vt.LayerTypes[0]];
            var side = (int)vt.GetPhysicalTileSize();
            if (side > 8192) return false;
            if (!format.Supported || format.BlockBytes == 0 ||
                format.Get2DImageSizeInBytes(side, side) != vt.TileDataOffsetPerLayer![0])
                return false;
            var seen = 0;
            for (uint address = 0; address < grid.MaxAddress; address++)
            {
                if (!vt.IsValidAddress(level, address)) continue;
                var (chunkIndex, offset, _) = vt.GetTileData(level, address, 0);
                if (offset == uint.MaxValue) return false;
                var chunk = vt.Chunks[chunkIndex];
                if (chunk.CodecType[0] != EVirtualTextureCodec.RawGPU) return false;
                if (chunk.BulkData.Data is not { } bytes || (long)offset + vt.TileDataOffsetPerLayer[0] > bytes.Length)
                    throw new SelectionError("decode_failed");
                seen++;
            }
            return seen == grid.Width * grid.Height;
        }
    }
}
