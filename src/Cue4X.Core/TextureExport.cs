using System.Text.RegularExpressions;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;

namespace Cue4X.Core;

public sealed record Artifact(string Id, bool Written, string? Path = null, long? Bytes = null, string? Code = null);

public static class TextureExport
{
    public static Artifact[] Write(LocalProfile profile, GameMount mount, ResourceIndex index,
        string[] ids, string directory, bool overwrite)
    {
        if (mount.Info.Partial) throw new SelectionError("mount_failed");
        if (ids.Length is < 1 or > 20 || !Path.IsPathFullyQualified(directory) ||
            LocalProfile.Resolve(directory, Environment.CurrentDirectory, "output") != directory)
            throw new SelectionError("invalid_argument");
        CheckDirectory(directory, profile.Root);
        for (var source = new DirectoryInfo(profile.Root); source != null; source = source.Parent)
            if (Linked(source.FullName) || source.Name.Contains('~')) throw new SelectionError("invalid_argument");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plans = new List<(string Id, IPackage Package, int Slot, string Path)>();
        foreach (var id in ids)
        {
            IPackage? loaded = null;
            var selection = index.ResolveObject(id, file => (loaded = mount.Provider.LoadPackage(file)).ExportMapLength);
            var package = loaded!;
            var slot = selection.Slot!.Value;
            var name = package is Package legacy ? legacy.ExportMap[slot].ObjectName.Text :
                package.ResolvePackageIndex(new FPackageIndex(package, slot + 1))?.Name.Text;
            if (string.IsNullOrWhiteSpace(name) || Unsafe(name)) throw new SelectionError("invalid_argument");
            var path = Path.Combine(directory, name + ".png");
            if (!paths.Add(path) || Linked(path)) throw new SelectionError("invalid_argument");
            plans.Add((id, package, slot, path));
        }

        var options = new ExportOptions(texturePlatform: profile.Versions.Platform, exportHdrTexturesAsHdr: false);
        return plans.Select(WriteOne).ToArray();

        Artifact WriteOne((string Id, IPackage Package, int Slot, string Path) plan)
        {
            byte[] bytes;
            try { bytes = Decode(plan.Package, plan.Slot, options, false); }
            catch (SelectionError error) { return new Artifact(plan.Id, false, Code: error.Code); }

            try
            {
                Directory.CreateDirectory(directory);
                CheckDirectory(directory, profile.Root);
                if (Linked(plan.Path)) return new Artifact(plan.Id, false, Code: "io_error");
                Publish(directory, plan.Path, bytes, overwrite);
                return new Artifact(plan.Id, true, plan.Path, bytes.LongLength);
            }
            catch (IOException) when (!overwrite && File.Exists(plan.Path))
            {
                return new Artifact(plan.Id, false, Code: "output_exists");
            }
            catch (Exception) { return new Artifact(plan.Id, false, Code: "io_error"); }
        }
    }

    internal static byte[] Decode(IPackage package, int slot, ExportOptions options, bool bounded)
    {
        try
        {
            if (package.HasFlags(EPackageFlags.PKG_UnversionedProperties) && package.Mappings == null)
                throw new SelectionError("mapping_required");
            var obj = package.GetExport(slot);
            if (obj == null) throw new SelectionError("decode_failed");
            if (obj is not UTexture2D texture || texture.ExportType != "Texture2D")
                throw new SelectionError("unsupported");
            var level = texture.GetFirstMipIndex();
            if (bounded)
            {
                var mip = texture.PlatformData.Mips[level];
                if (mip.SizeX <= 0 || mip.SizeY <= 0 || (long)mip.SizeX * mip.SizeY > 16777216 ||
                    mip.SizeX > 8192 || mip.SizeY > 8192 || mip.SizeZ != 1)
                    throw new SelectionError("decode_failed");
            }
            var image = texture.DecodeMip(level, options);
            if (image == null) throw new SelectionError("decode_failed");
            var bytes = image.Encode(options, out var extension);
            if (extension.TrimStart('.') != "png" || bytes.Length == 0)
                throw new SelectionError("decode_failed");
            return bytes;
        }
        catch (SelectionError) { throw; }
        catch (Exception) { throw new SelectionError("decode_failed"); }
    }

    internal static void Publish(string directory, string destination, byte[] bytes, bool overwrite)
    {
        var temp = Path.Combine(directory, Path.GetRandomFileName());
        var ownsTemp = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                stream.Write(bytes);
            }
            File.Move(temp, destination, overwrite);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp) File.Delete(temp);
        }
    }

    private static bool Unsafe(string name) =>
        name.Length > 251 || name.EndsWith('.') || name.EndsWith(' ') ||
        name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
        Regex.IsMatch(name.Split('.')[0].TrimEnd().ToUpperInvariant(),
            "^(CON|PRN|AUX|NUL|CONIN\\$|CONOUT\\$|(?:COM|LPT)[0-9¹²³])$");

    private static bool Linked(string path)
    {
        try { return File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static void CheckDirectory(string directory, string root)
    {
        for (var current = new DirectoryInfo(directory); current != null; current = current.Parent)
            if (current.FullName.Equals(Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase) ||
                current.Parent != null && (Unsafe(current.Name) || current.Name.Contains('~')) || Linked(current.FullName))
                throw new SelectionError("invalid_argument");
    }
}
