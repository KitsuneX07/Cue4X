using CUE4Parse.UE4.Assets.Exports.Paper2D;
using CUE4Parse_Conversion.Textures.Paper2D;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;

namespace Cue4X.Core;

internal static class TextureExport
{
    private sealed record Target(int Level, int? Slice, string Path);

    public static Func<Artifact> Plan(string id, IPackage package, int slot, string path, string? mip,
        HashSet<string> paths, ExportOptions options, string extension, string directory, string root,
        bool overwrite, CancellationToken token)
    {
        Artifact Failed(string code) => new(id, false, Code: code);
        UTexture texture;
        int[] levels;
        try
        {
            var obj = Inspection.Decode(package, slot);
            if (obj is UPaperSprite or UPaperFlipbook)
            {
                if (mip != null || extension is not ("png" or "webp" or "gif") ||
                    obj is UPaperSprite && extension == "gif") return () => Failed("unsupported");
                if (!paths.Add(path) || AssetExport.Linked(path)) throw new SelectionError("invalid_argument");
                return () => RawExport.Publish(id, [new RawExport.Output(path, () => Paper(obj))],
                    directory, root, overwrite, token);
            }
            if (extension == "gif" || obj is not UTexture source || source is not (UTexture2D or UTexture2DArray or UTextureCube)
                || source.ExportType is not ("Texture2D" or "Texture2DArray" or "TextureCube")
                || source.PlatformData.VTData != null && source is not UTexture2D)
                return () => Failed("unsupported");
            if (extension == "hdr" && (source is UTextureCube || source.PlatformData.VTData != null ||
                source.Format is not (EPixelFormat.PF_FloatRGBA or EPixelFormat.PF_R16F or EPixelFormat.PF_R32_FLOAT)))
                return () => Failed("unsupported");
            texture = source;
            if (texture.PlatformData.VTData != null)
                levels = VirtualTexture.Levels(texture, mip);
            else
            {
                var count = texture.PlatformData.Mips.Length;
                levels = mip switch
                {
                    null => [texture.GetFirstMipIndex()],
                    "all" => Enumerable.Range(0, count).Where(i => texture.GetMip(i) != null).ToArray(),
                    _ => [int.Parse(mip, System.Globalization.CultureInfo.InvariantCulture)]
                };
                if (levels.Length == 0 || levels.Any(i => texture.GetMip(i) == null))
                    return () => Failed(mip is null or "all" ? "decode_failed" : "not_found");
            }
        }
        catch (SelectionError error) { return () => Failed(error.Code); }
        catch (Exception) { return () => Failed("decode_failed"); }

        var targets = new List<Target>();
        foreach (var level in levels)
        {
            var data = texture.PlatformData.VTData == null ? texture.PlatformData.Mips[level] : null;
            var layers = texture is UTexture2DArray ? data!.SizeZ : 1;
            if (layers < 1 || layers > 2048 || texture is UTexture2DArray && layers != texture.PlatformData.GetNumSlices()
                || texture is UTexture2D && data != null && data.SizeZ != 1 || texture is UTextureCube &&
                (texture.PlatformData.GetNumSlices() != 6 || data!.SizeZ is not (1 or 6) || data.SizeX != data.SizeY))
                return () => Failed("decode_failed");
            for (var layer = 0; layer < layers; layer++)
            {
                int? slice = texture is UTexture2DArray ? layer : null;
                var suffix = mip == null ? "" : $".mip{level}";
                if (slice != null) suffix += $".slice{layer}";
                if (texture is UTextureCube) suffix += ".panorama";
                var destination = Path.Combine(directory, Path.GetFileNameWithoutExtension(path) + suffix + "." + extension);
                if (Path.GetFileName(destination).Length > 255 || !paths.Add(destination) || AssetExport.Linked(destination))
                    throw new SelectionError("invalid_argument");
                targets.Add(new(level, slice, destination));
            }
        }
        UTexture2DArray? array = texture as UTexture2DArray;
        CTexture[]? slices = null;
        var members = targets.Select(target => new RawExport.Output(target.Path, () => Encode(target),
            target.Slice != null ? "slice" : texture is UTextureCube ? "panorama" : "mip",
            target.Level, target.Slice)).ToArray();
        return () => RawExport.Publish(id, members, directory, root, overwrite, token);

        byte[] Paper(CUE4Parse.UE4.Assets.Exports.UObject obj)
        {
            try
            {
                if (obj is UPaperSprite sprite)
                {
                    Validate(sprite);
                    var image = sprite.Decode(options, cancellationToken: token) ?? throw new SelectionError("decode_failed");
                    return image.Encode(options, out _);
                }

                var book = (UPaperFlipbook)obj;
                var fps = book.FramesPerSecond;
                if (!float.IsFinite(fps) || fps <= 0 || book.KeyFrames.Length < 2)
                    throw new SelectionError("decode_failed");
                var limit = extension switch { "gif" => 100, "webp" => 1000, _ => 65535 };
                long ticks = 0;
                foreach (var frame in book.KeyFrames)
                {
                    ticks += frame.FrameRun;
                    var duration = frame.FrameRun / (double)fps;
                    if (ticks > int.MaxValue || duration < 1d / limit ||
                        duration > (extension == "gif" ? 655.35 : extension == "webp" ? 16777.215 : 65535))
                        throw new SelectionError("decode_failed");
                    Validate(frame.LoadSprite() ?? throw new SelectionError("decode_failed"));
                }
                var animation = book.Decode(options, cancellationToken: token);
                if (animation == null || animation.Frames.Any(f => f.Texture == null) ||
                    animation.Width <= 0 || animation.Height <= 0 ||
                    (long)animation.Width * animation.Height > 67108864 / animation.Frames.Count)
                    throw new SelectionError("decode_failed");
                return animation.Encode(options, out _, token);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { throw new SelectionError("decode_failed"); }
        }

        static void Validate(UPaperSprite sprite)
        {
            var sheet = sprite.BakedSourceTexture?.Load<UTexture2D>();
            var uv = sprite.BakedSourceUV;
            var size = sprite.BakedSourceDimension;
            var width = sheet?.ImportedSize.X > 0 ? sheet.ImportedSize.X : sheet?.PlatformData.SizeX ?? 0;
            var height = sheet?.ImportedSize.Y > 0 ? sheet.ImportedSize.Y : sheet?.PlatformData.SizeY ?? 0;
            if (sheet == null || sheet.PlatformData.VTData != null ||
                sheet.PlatformData.SizeX <= 0 || sheet.PlatformData.SizeY <= 0 ||
                (long)sheet.PlatformData.SizeX * sheet.PlatformData.SizeY > 67108864 ||
                !(uv.X >= 0 && uv.Y >= 0 && size.X >= 1 && size.Y >= 1 &&
                uv.X + size.X <= width && uv.Y + size.Y <= height))
                throw new SelectionError("decode_failed");
        }

        byte[] Encode(Target target)
        {
            try
            {
                var count = 1;
                if (texture.PlatformData.VTData == null)
                {
                    var data = texture.PlatformData.Mips[target.Level];
                    var pixels = (long)data.SizeX * data.SizeY;
                    count = array == null ? 1 : data.SizeZ;
                    if (data.SizeX <= 0 || data.SizeY <= 0 || pixels > 67108864 / count ||
                        texture is UTextureCube && data.SizeX > 2048)
                        throw new SelectionError("unsupported");
                }

                // Publication stages members in mip/slice order. Retain only the current level.
                CTexture image;
                if (array != null)
                {
                    var layer = target.Slice!.Value;
                    if (layer == 0) slices = array.DecodeTextureArray(target.Level, options, token);
                    if (slices == null || slices.Length != count) throw new SelectionError("decode_failed");
                    image = slices[layer] ?? throw new SelectionError("decode_failed");
                    if (layer == count - 1) slices = null;
                }
                else
                {
                    image = texture.DecodeMip(target.Level, options, cancellationToken: token)
                        ?? throw new SelectionError("decode_failed");
                }
                if (texture is UTextureCube)
                {
                    // The projection reads the stacked faces through an unmanaged pointer.
                    var stride = image.PixelFormat switch
                    {
                        EPixelFormat.PF_R8G8B8A8 or EPixelFormat.PF_B8G8R8A8 or EPixelFormat.PF_A8R8G8B8 => 4,
                        EPixelFormat.PF_R8 => 1,
                        EPixelFormat.PF_G16 => 2,
                        EPixelFormat.PF_G16R16 => 4,
                        _ => throw new SelectionError("unsupported")
                    };
                    var data = texture.PlatformData.Mips[target.Level];
                    if (image.Width != data.SizeX || image.Height != 6 * data.SizeY ||
                        image.Data.LongLength < (long)data.SizeX * data.SizeY * 6 * stride) throw new SelectionError("decode_failed");
                    image = image.ToPanorama();
                }
                if (extension == "hdr")
                {
                    // The upstream RGBE writer reads raw components through an unchecked pointer.
                    if (image.PixelFormat != texture.Format) throw new SelectionError("unsupported");
                    var stride = PixelFormatUtils.PixelFormats[image.PixelFormat].BlockBytes;
                    if (image.Width is < 8 or > 32767) throw new SelectionError("unsupported");
                    if (image.Height <= 0 || image.Data.LongLength != (long)image.Width * image.Height * stride)
                        throw new SelectionError("decode_failed");
                }
                var bytes = image.Encode(options, out var ext);
                if (ext.TrimStart('.') != extension || bytes.Length == 0) throw new SelectionError("decode_failed");
                return bytes;
            }
            catch (SelectionError) { throw; }
            catch (OperationCanceledException) { throw; }
            catch (NotImplementedException) { throw new SelectionError("unsupported"); }
            catch (Exception) { throw new SelectionError("decode_failed"); }
        }
    }
}
