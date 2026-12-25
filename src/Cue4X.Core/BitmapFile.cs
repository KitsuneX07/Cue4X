using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;

namespace Cue4X.Core;

internal static class BitmapFile
{
    internal static byte[] Encode(GameFile file, ExportOptions options)
    {
        var isSvg = file.Extension.Equals("svg", StringComparison.OrdinalIgnoreCase);
        if (file.Size > (isSvg ? 128 * 1024 : 64 * 1024 * 1024)) throw new SelectionError("unsupported");
        try
        {
            var data = file.Read();
            using var image = isSvg
                ? SvgPreview.Render(data) : DecodeBitmap(data, file.Extension);
            var pixels = new byte[checked(image.Width * image.Height * 4)];
            image.CopyPixelDataTo(pixels);
            var texture = new CTexture(image.Width, image.Height, EPixelFormat.PF_R8G8B8A8, pixels);
            var bytes = texture.Encode(options, out _);
            if (bytes.Length == 0) throw new SelectionError("decode_failed");
            return bytes;
        }
        catch (SelectionError) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception) { throw new SelectionError("decode_failed"); }
    }

    private static Image<Rgba32> DecodeBitmap(byte[] data, string extension)
    {
        var decoder = new DecoderOptions { MaxFrames = 1, SkipMetadata = true };
        var info = Image.Identify(decoder, data);
        var format = info.Metadata.DecodedImageFormat!;
        if (!format.FileExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase) ||
            info.Width > 8192 || info.Height > 8192 || (long)info.Width * info.Height > 16777216 || info.FrameMetadataCollection.Count > 1)
            throw new SelectionError("unsupported");
        return Image.Load<Rgba32>(decoder, data);
    }
}
