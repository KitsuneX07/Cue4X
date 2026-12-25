using CUE4Parse_Conversion.Options;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Cue4X.Core;

public sealed record PreviewItem(int Number, string Id, int? Width = null, int? Height = null, string? Code = null);
public sealed record PreviewPage(bool Partial, PreviewItem[] Items, string? Path = null,
    int Width = 0, int Height = 0, long Bytes = 0);

public static class TexturePreview
{
    public static PreviewPage Create(LocalProfile profile, GameMount mount, ResourceIndex index,
        string[] ids, int? size, string cache)
    {
        if (mount.Info.Partial) throw new SelectionError("mount_failed");
        if (ids.Length is < 1 or > 16 || size is < 64 or > 512)
            throw new SelectionError("invalid_argument");

        var slots = ids.Select(id => index.ResolveObject(id, file => mount.Provider.LoadPackage(file).ExportMapLength)).ToArray();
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
                var package = mount.Provider.LoadPackage(slots[i].File);
                png = TextureExport.Decode(package, slots[i].Slot!.Value, options, true);
            }
            catch (SelectionError error)
            {
                items.Add(new(i + 1, ids[i], Code: error.Code));
                continue;
            }
            if (sheet == null && size == null)
            {
                var info = Image.Identify(png);
                items.Add(new(1, ids[i], info.Width, info.Height));
                return new(false, items.ToArray(), Store(cache, profile.Root, png), info.Width, info.Height, png.LongLength);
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
            var path = Store(cache, profile.Root, bytes);
            return new(items.Any(item => item.Code != null), items.ToArray(), path, image.Width, image.Height, bytes.LongLength);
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

    internal static string Store(string cache, string root, byte[] png)
    {
        TextureExport.CheckDirectory(cache, root);
        Directory.CreateDirectory(cache);
        TextureExport.CheckDirectory(cache, root);
        using var gate = new Mutex(false, "Cue4X.Preview." + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(cache.ToUpperInvariant()))));
        try { gate.WaitOne(); }
        catch (AbandonedMutexException) { }
        try
        {
            long remaining = 256L * 1024 * 1024 - png.Length;
            var cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (var file in new DirectoryInfo(cache).EnumerateFiles("preview-*.png").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Name.Length != 44 ||
                    !Guid.TryParseExact(file.Name.AsSpan(8, 32), "N", out _)) continue;
                if (file.LastWriteTimeUtc < cutoff || file.Length > remaining) file.Delete();
                else remaining -= file.Length;
            }
            var path = Path.Combine(cache, $"preview-{Guid.NewGuid():N}.png");
            TextureExport.Publish(cache, path, png, false);
            return path;
        }
        finally { gate.ReleaseMutex(); }
    }
}
