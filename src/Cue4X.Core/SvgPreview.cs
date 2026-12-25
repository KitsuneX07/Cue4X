using System.Xml;
using System.Xml.Linq;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SkiaSharp;
using Svg.Skia;

namespace Cue4X.Core;

internal static class SvgPreview
{
    internal static Image<Rgba32> Render(byte[] data)
    {
        // Only pass reserialized geometry to the renderer. No CSS, resource loaders or references.
        using var reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true
        });
        var document = XDocument.Load(reader);
        XNamespace ns = "http://www.w3.org/2000/svg";
        var root = document.Root!;
        if (root.Name.LocalName != "svg" || root.Name.Namespace != ns && root.Name.Namespace != XNamespace.None)
            throw new SelectionError("decode_failed");
        var count = 0;
        foreach (var node in document.DescendantNodes())
        {
            if (node is XText text && string.IsNullOrWhiteSpace(text.Value)) continue;
            if (node is not XElement element || ++count > 1024 || element.Ancestors().Take(32).Count() == 32 ||
                element.Name.Namespace != root.Name.Namespace || element != root &&
                element.Name.LocalName is not ("g" or "rect" or "circle" or "ellipse" or "line" or "polyline" or "polygon" or "path"))
                throw new SelectionError("unsupported");
            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration) continue;
                if (attribute.Name.Namespace != XNamespace.None || attribute.Name.LocalName is not
                    ("width" or "height" or "viewBox" or "preserveAspectRatio" or "x" or "y" or "x1" or "x2" or "y1" or "y2" or
                     "cx" or "cy" or "r" or "rx" or "ry" or "d" or "points" or "transform" or "fill" or "fill-rule" or
                     "stroke" or "stroke-width" or "stroke-linecap" or "stroke-linejoin" or "opacity" or "fill-opacity" or "stroke-opacity") ||
                    attribute.Value.Length > 16384 || attribute.Value.Contains("url", StringComparison.OrdinalIgnoreCase) ||
                    attribute.Value.Contains((char)92))
                    throw new SelectionError("unsupported");
            }
        }

        using var svg = new SKSvg();
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting)));
        var picture = svg.Load(stream) ?? throw new SelectionError("decode_failed");
        var bounds = picture.CullRect;
        if (!(bounds.Width > 0 && bounds.Height > 0 && bounds.Width <= 8192 && bounds.Height <= 8192))
            throw new SelectionError("unsupported");
        const int size = 512;
        using var bitmap = new SKBitmap(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        canvas.Scale(size / Math.Max(bounds.Width, bounds.Height));
        canvas.Translate(-bounds.Left, -bounds.Top);
        canvas.DrawPicture(picture);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return Image.Load<Rgba32>(png.AsSpan());
    }
}
