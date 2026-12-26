using CUE4Parse_Conversion.Options;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Cue4X.Core;

public sealed record PreviewItem(int Number, string Id, int? Width = null, int? Height = null, string? Code = null, MountChange? MountChange = null);
public sealed record PreviewPage(bool Partial, PreviewItem[] Items, string? Path = null,
    int Width = 0, int Height = 0, long Bytes = 0);

public static class TexturePreview
{
    public static PreviewPage Create(LocalProfile profile, GameMount mount, ResourceIndex index,
        string[] ids, int? size, string cache, bool strict = false)
    {
        if (ids.Length is < 1 or > 16 || size is < 64 or > 512)
            throw new SelectionError("invalid_argument");

        var slots = new Selection?[ids.Length];
        var errors = new SelectionError?[ids.Length];
        for (var i = 0; i < ids.Length; i++)
        {
            try
            {
                slots[i] = ResourceId.Parse(ids[i]).IsImageFile ? index.Resolve(ids[i]) :
                    index.ResolveObject(ids[i], file => mount.Provider.LoadPackage(file).ExportMapLength);
            }
            catch (SelectionError error)
            {
                if (strict || error.Code == "invalid_argument") throw;
                errors[i] = error;
            }
            catch (Exception)
            {
                if (strict) throw new SelectionError("decode_failed");
                errors[i] = new SelectionError("decode_failed");
            }
        }
        var options = new ExportOptions(texturePlatform: profile.Versions.Platform, exportHdrTexturesAsHdr: false);
        var items = new List<PreviewItem>();
        var edge = size ?? 256;
        var columns = (int)Math.Ceiling(Math.Sqrt(ids.Length));
        var rows = (ids.Length + columns - 1) / columns;
        using var sheet = ids.Length == 1 ? null : new Image<Rgba32>(columns * edge, rows * (edge + 32), new Rgba32(34, 38, 45));
        for (var i = 0; i < slots.Length; i++)
        {
            var x = i % columns * edge;
            var y = i / columns * (edge + 32);
            if (sheet != null) Label(sheet, i + 1, x + 8, y + 6);
            byte[] png;
            try
            {
                if (errors[i] is { } failure) throw failure;
                var selection = slots[i]!;
                png = selection.Slot is int slot
                    ? AssetExport.Decode(mount.Provider.LoadPackage(selection.File), slot, options, true)
                    : BitmapFile.Encode(selection.File, options);
            }
            catch (SelectionError error)
            {
                items.Add(new(i + 1, ids[i], Code: error.Code, MountChange: error.MountChange));
                continue;
            }
            if (sheet == null && size == null)
            {
                var info = Image.Identify(png);
                items.Add(new(1, ids[i], info.Width, info.Height));
                return new(false, items.ToArray(), PreviewCache.Store(cache, profile.Roots, png, ".png"), info.Width, info.Height, png.LongLength);
            }
            using var image = Image.Load<Rgba32>(png);
            items.Add(new(i + 1, ids[i], image.Width, image.Height));
            if (Math.Max(image.Width, image.Height) > edge)
                image.Mutate(context => context.Resize(new ResizeOptions { Mode = ResizeMode.Max, Size = new Size(edge) }));
            if (sheet == null)
                return Save(image);
            var position = new Point(x + (edge - image.Width) / 2, y + 32 + (edge - image.Height) / 2);
            sheet.Mutate(context => context.DrawImage(image, position, 1f));
        }
        if (items.All(item => item.Code != null)) return new(false, items.ToArray());
        return Save(sheet!);

        PreviewPage Save(Image<Rgba32> image)
        {
            using var stream = new MemoryStream();
            image.SaveAsPng(stream);
            var bytes = stream.ToArray();
            var path = PreviewCache.Store(cache, profile.Roots, bytes, ".png");
            return new(mount.Info.Partial || items.Any(item => item.Code != null), items.ToArray(), path, image.Width, image.Height, bytes.LongLength);
        }
    }

    // Five rows of three bits per digit. Keep labels outside the image on a solid background.
    private static void Label(Image<Rgba32> sheet, int number, int x, int y)
    {
        string[] digits = ["75557", "26227", "71747", "71717", "55711", "74717", "74757", "71111", "75757", "75717"];
        foreach (var digit in number.ToString(System.Globalization.CultureInfo.InvariantCulture))
        {
            for (var row = 0; row < 20; row++)
                for (var column = 0; column < 12; column++)
                    if (((digits[digit - '0'][row / 4] - '0') & (4 >> (column / 4))) != 0)
                        sheet[x + column, y + row] = new Rgba32(255, 255, 255);
            x += 16;
        }
    }
}
