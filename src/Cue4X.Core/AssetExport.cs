using CUE4Parse.UE4.Assets.Exports.Component.SplineMesh;
using CUE4Parse.UE4.Assets.Exports.Paper2D;
using CUE4Parse_Conversion.Textures.Paper2D;
using System.Text.RegularExpressions;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.SkeletalMesh;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse.UE4.Assets.Exports.Animation;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.Engine;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Textures;

namespace Cue4X.Core;

public sealed record MemberReceipt(string Role, string Path, long Bytes, string? Owner = null, int? Index = null, int? Mip = null, int? Slice = null,
    string? MediaId = null, string? Source = null, int? Offset = null, uint? Folder = null);
public sealed record Artifact(string Id, bool Written, string? Path = null, long? Bytes = null, string? Code = null, MemberReceipt[]? Artifacts = null, string? StreamingLevel = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    MountChange? MountChange = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? Hint = null);

public static class AssetExport
{
    public static IEnumerable<string> MatchingObjects(GameMount mount, ResourceIndex index, IEnumerable<ResourceId> packages,
        string format, string? mip, string? lod, string? nanite, bool morphs, bool materials, CancellationToken token)
    {
        foreach (var id in packages)
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<Inspection> slots;
            try { slots = Inspection.Open(mount, index, id).Children!; }
            catch (SelectionError) { throw; }
            catch (CUE4Parse.UE4.Exceptions.MappingException) { throw new SelectionError("mapping_required"); }
            catch (Exception) { throw new SelectionError("decode_failed"); }
            for (var i = 0; i < slots.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                string? type;
                try { type = slots[i].Type; }
                catch (Exception) { throw new SelectionError("decode_failed"); }
                if (type == null) throw new SelectionError("decode_failed");
                if (Matches(type, format, mip, lod, nanite, morphs, materials)) yield return id.Object(i).ToString();
            }
        }
    }

    public static bool Matches(string type, string format, string? mip = null, string? lod = null,
        string? nanite = null, bool morphs = false, bool materials = false)
    {
        if (morphs) return type == "SkeletalMesh";
        if (nanite != null) return type == "StaticMesh";
        if (lod != null && type is not ("StaticMesh" or "SkeletalMesh")) return false;
        if (materials) return type is "StaticMesh" or "SkeletalMesh" or "World" or "BlueprintGeneratedClass";
        return format switch
        {
            "audio" or "wav" => type == "SoundWave",
            "gif" => type == "PaperFlipbook",
            "png" or "webp" when mip == null && type is "PaperSprite" or "PaperFlipbook" => true,
            "hdr" => type is "Texture2D" or "Texture2DArray",
            "png" or "jpeg" or "webp" or "tga" => type is "Texture2D" or "Texture2DArray" or "TextureCube",
            "material" or "material-png" => type == "MaterialInstanceConstant",
            "cpp" => ObjectTypeRegistry.GetClass(type)?.IsAssignableTo(typeof(UClass)) == true,
            "heightmap" or "weightmap" => type is "Landscape" or "LandscapeStreamingProxy" or "LandscapeComponent",
            "abc" => type == "GroomAsset",
            "uepose" => type == "PoseAsset",
            "psa" or "ueanim" => type is "AnimSequence" or "AnimMontage" or "AnimComposite",
            "psk" => type == "SkeletalMesh",
            "pskx" or "uemodel" when type == "Skeleton" => true,
            "usda" when type is "World" or "BlueprintGeneratedClass" or "Material" or "MaterialInstanceConstant"
                or "AnimSequence" or "AnimMontage" or "AnimComposite" => true,
            "glb" or "pskx" or "uemodel" or "usda" => type is "StaticMesh" or "GeometryCollection" or
                "Landscape" or "LandscapeStreamingProxy" or "LandscapeComponent" || format != "pskx" && type == "SkeletalMesh",
            _ => false
        };
    }

    public sealed class Batch
    {
        internal readonly HashSet<string> Paths = new(StringComparer.OrdinalIgnoreCase);
        internal readonly Dictionary<string, MaterialExport> Materials = new(StringComparer.Ordinal);

        internal readonly Dictionary<string, string> RawOwners = new(StringComparer.OrdinalIgnoreCase);

        public void ReserveDirectory(string directory) => Paths.Add(directory);

        public string? FileBlockingManifest(string manifest)
        {
            for (var parent = Path.GetDirectoryName(manifest); parent != null; parent = Path.GetDirectoryName(parent))
                if (Paths.Contains(parent)) return parent;
            return null;
        }
    }

    public static Func<Artifact>[] Plan(LocalProfile profile, GameMount mount, ResourceIndex index,
        string[] ids, string directory, bool overwrite, string format, int? quality = null, CancellationToken token = default, Batch? batch = null, string? lod = null, string? mip = null, bool sockets = false, string? nanite = null, bool morphs = false, string? streamingLevel = null, string? audioFormat = null, bool materials = false, int? mediaIndex = null)
    {
        if (morphs && (nanite != null || format is not ("glb" or "psk" or "uemodel" or "usda")))
            throw new SelectionError("invalid_argument");
        if (nanite != null && (format is not ("glb" or "pskx" or "uemodel" or "usda") ||
            nanite is not ("none" or "only" or "first" or "last") || nanite == "only" && lod != null))
            throw new SelectionError("invalid_argument");
        var plans = WithOptions(() => Export(profile, mount, index, ids, directory, overwrite, format, quality, token, batch, lod, mip, sockets, nanite, morphs, streamingLevel, audioFormat, materials, mediaIndex));
        return plans.Select(plan => (Func<Artifact>)(() => WithOptions(plan))).ToArray();

        T WithOptions<T>(Func<T> action)
        {
            var previous = mount.Provider.ReadNaniteData;
            var scripts = mount.Provider.ReadScriptData;
            try
            {
                mount.Provider.ReadScriptData = format == "cpp";
                mount.Provider.ReadNaniteData = nanite is "only" or "first" or "last";
                return action();
            }
            finally
            {
                mount.Provider.ReadScriptData = scripts;
                mount.Provider.ReadNaniteData = previous;
            }
        }
    }

    private static Func<Artifact>[] Export(LocalProfile profile, GameMount mount, ResourceIndex index,
        string[] ids, string directory, bool overwrite, string format, int? quality, CancellationToken token,
        Batch? batch, string? lod, string? mip, bool sockets, string? nanite, bool morphs, string? streamingLevel, string? audioFormat, bool includeMaterials, int? mediaIndex)
    {
        var textureFormat = format switch
        {
            "media" => (ETextureFormat?)null,
            "png" or "hdr" or "gif" => ETextureFormat.Png,
            "jpeg" => ETextureFormat.Jpeg,
            "webp" => ETextureFormat.Webp,
            "tga" => ETextureFormat.Tga,
            "heightmap" or "weightmap" or "embedded" or "material" or "material-png" or "raw" or "audio" or "wav" or "glb" or "psk" or "pskx" or "uemodel" or "usda" or "abc" or "psa" or "ueanim" or "uepose" or "cpp" or "json" or "metadata" => (ETextureFormat?)null,
            _ => throw new SelectionError("invalid_argument")
        };
        if (includeMaterials && format != "usda") throw new SelectionError("unsupported");
        if (streamingLevel != null && (format != "usda" || ids.Length != 1)) throw new SelectionError("invalid_argument");
        if (!ValidMip(format, mip)) throw new SelectionError("invalid_argument");
        var mesh = format is "glb" or "psk" or "pskx" or "uemodel" or "usda";
        if (sockets && format is not ("psk" or "pskx" or "uemodel" or "usda")) throw new SelectionError("invalid_argument");
        if (lod != null && (!mesh || lod != "all" && !uint.TryParse(lod, System.Globalization.NumberStyles.None, null, out _)))
            throw new SelectionError("invalid_argument");
        if (quality.HasValue && (format is not ("jpeg" or "webp") || quality is < 1 or > 100))
            throw new SelectionError("invalid_argument");
        var extension = format switch
        {
            "heightmap" or "weightmap" => format + ".png",
            "jpeg" => "jpg",
            "metadata" => "metadata.json",
            _ => format
        };
        if (ids.Length is < 1 or > 20 || !Path.IsPathFullyQualified(directory) ||
            LocalProfile.Resolve(directory, Environment.CurrentDirectory, "output") != directory)
            throw new SelectionError("invalid_argument");
        profile.CheckDestination(directory);
        foreach (var root in profile.Roots)
            for (var source = new DirectoryInfo(root); source != null; source = source.Parent)
                if (Linked(source.FullName) || source.Name.Contains('~')) throw new SelectionError("invalid_argument");
        batch ??= new Batch();
        var paths = batch.Paths;
        MaterialExport Materials()
        {
            if (!batch.Materials.TryGetValue(directory, out var exporter))
            {
                exporter = new MaterialExport(mount, index, profile, directory, overwrite, paths, token, format != "material");
                batch.Materials.Add(directory, exporter);
            }
            return exporter;
        }
        if (format is "material" or "material-png")
            return Materials().Plan(ids);
        if (format == "media")
            return EmbeddedExport.Plan(mount, index, ids, directory, profile.Root, overwrite, paths, token, true, mediaIndex);
        if (format == "embedded")
            return EmbeddedExport.Plan(mount, index, ids, directory, profile.Root, overwrite, paths, token);
        if (format == "raw")
            return RawExport.Plan(mount.Provider, index, ids, directory, profile.Root, overwrite, paths, token, batch.RawOwners);
        var plans = new List<(string Id, IPackage? Package, int Slot, GameFile File, string Path)>();
        foreach (var id in ids)
        {
            IPackage? package = null;
            var selection = index.Resolve(id);
            var slot = selection.Slot ?? -1;
            if (audioFormat != null && (slot < 0 || ids.Length != 1 || format is not ("audio" or "wav")))
                throw new SelectionError("invalid_argument");
            string? name;
            if (format == "metadata" && slot >= 0) throw new SelectionError("invalid_argument");
            if (slot >= 0)
            {
                try { package = mount.Provider.LoadPackage(selection.File); }
                catch (CUE4Parse.UE4.Exceptions.MappingException) { throw new SelectionError("mapping_required"); }
                if (slot >= package.ExportMapLength) throw new SelectionError("not_found");
            }
            if (format is "cpp" or "json" or "metadata")
            {
                if (format != "json" && !selection.File.IsUePackage) throw new SelectionError("invalid_argument");
                name = selection.File.NameWithoutExtension + (slot < 0 ? "" : $".{slot}");
            }
            else if (package != null)
            {
                name = package is Package legacy ? legacy.ExportMap[slot].ObjectName.Text :
                    package.ResolvePackageIndex(new FPackageIndex(package, slot + 1))?.Name.Text;
            }
            else
            {
                if (mesh || format is "heightmap" or "weightmap" or "abc" or "psa" or "ueanim" || selection.File.IsUePackage ||
                    textureFormat.HasValue && (mip != null || format == "gif" || !ResourceId.Parse(id).IsImageFile)) throw new SelectionError("invalid_argument");
                name = selection.File.NameWithoutExtension;
            }
            if (string.IsNullOrWhiteSpace(name) || Unsafe(name)) throw new SelectionError("invalid_argument");
            var path = Path.Combine(directory, name + "." + extension);
            if ((!textureFormat.HasValue || slot < 0) && (name.Length + extension.Length > 254 || !paths.Add(path) || Linked(path))) throw new SelectionError("invalid_argument");
            plans.Add((id, package, slot, selection.File, path));
        }

        var socketFormat = sockets ? ESocketFormat.Socket : ESocketFormat.None;
        var options = new ExportOptions(socketFormat: sockets ? ESocketFormat.Socket : ESocketFormat.Bone,
            texturePlatform: profile.Versions.Platform,
            animatedTextureFormat: format == "gif" ? EAnimatedTextureFormat.Gif : EAnimatedTextureFormat.Auto,
            textureFormat: textureFormat ?? ETextureFormat.Png, textureQuality: quality ?? 100, exportHdrTexturesAsHdr: format == "hdr");
        if (textureFormat.HasValue)
        {
            var images = plans.Select(plan => plan.Package == null
                ? () => RawExport.Publish(plan.Id, [new RawExport.Output(plan.Path, () => BitmapFile.Encode(plan.File, options))],
                    directory, profile.Root, overwrite, token)
                : TextureExport.Plan(plan.Id, plan.Package, plan.Slot, plan.Path,
                mip, paths, options, extension, directory, profile.Root, overwrite, token)).ToArray();
            return images;
        }

        return plans.Select(plan => (Func<Artifact>)(() => WriteOne(plan))).ToArray();

        Artifact WriteOne((string Id, IPackage? Package, int Slot, GameFile File, string Path) plan)
        {
            byte[] bytes;
            try
            {
                if (format == "json" && !plan.File.IsUePackage)
                    bytes = Standalone.Json(plan.File);
                else if (format is "cpp" or "json" or "metadata")
                {
                    var package = plan.Package ?? mount.Provider.LoadPackage(plan.File);
                    var resource = ResourceId.Parse(plan.Id);
                    bytes = format switch
                    {
                        "metadata" => PackageMetadata.Encode(package, resource),
                        "cpp" => BlueprintExport.Encode(package, resource),
                        _ => JsonExport.Encode(package, resource)
                    };
                }
                else if (plan.Package == null)
                {
                    if (!AudioExport.Supports(plan.File.Extension.ToLowerInvariant()))
                        return new Artifact(plan.Id, false, Code: "unsupported");
                    bytes = AudioExport.Convert(plan.File.Read(), format, codec: plan.File.Extension.ToLowerInvariant());
                }
                else
                {
                    if (mesh || format is "heightmap" or "weightmap" or "abc" or "psa" or "ueanim" or "uepose")
                    {
                        var obj = Inspection.Decode(plan.Package, plan.Slot);
                        if (includeMaterials && obj is not (USplineMeshComponent or UStaticMesh or USkeletalMesh or UWorld or UBlueprintGeneratedClass)) throw new SelectionError("unsupported");
                        if (format is "heightmap" or "weightmap")
                            return LandscapeImages.Write(plan.Id, obj, profile.Versions.Platform, format, plan.Path,
                                directory, profile.Root, overwrite, paths, token);
                        if (streamingLevel != null && obj is not UWorld) throw new SelectionError("invalid_argument");
                        if (morphs && obj.ExportType != "SkeletalMesh") throw new SelectionError("invalid_argument");
                        if (nanite != null && obj.ExportType != "StaticMesh") throw new SelectionError("invalid_argument");
                        if (sockets && obj.ExportType is not ("StaticMesh" or "SkeletalMesh" or "Skeleton"))
                            throw new SelectionError("invalid_argument");
                        if (format == "usda" && obj is UMaterialInterface)
                        {
                            if (lod != null) throw new SelectionError("invalid_argument");
                            return Materials().WriteOne(plan.Id, plan.Package!, plan.Slot, plan.Path);
                        }
                        if (format == "usda" && obj is UWorld or UBlueprintGeneratedClass)
                        {
                            if (lod != null) throw new SelectionError("invalid_argument");
                            return SceneExport.Write(obj, plan.Id, new ObjectDependency(mount, index), profile,
                                plan.Path, directory, overwrite, paths, token, streamingLevel, includeMaterials ? Materials() : null);
                        }
                        if (format == "uepose")
                            bytes = RigExport.Pose(obj, options);
                        else if (format == "abc")
                            bytes = GroomExport.Encode(obj, options, token);
                        else if (format == "usda" && obj is UAnimSequence or UAnimMontage or UAnimComposite ||
                                 format is "psa" or "ueanim" || obj.ExportType == "Skeleton" && format is "pskx" or "uemodel")
                        {
                            if (lod != null) throw new SelectionError("invalid_argument");
                            if (obj is UAnimCompositeBase animation)
                                return RigExport.WriteSegments(animation, format, options, plan.Id, plan.Path,
                                    directory, profile.Root, overwrite, paths, token);
                            bytes = RigExport.Encode(obj, format, options);
                        }
                        else
                            return MeshExport.Write(plan.Id, obj, profile.Versions.Platform, format, lod, socketFormat, nanite, morphs,
                                plan.Path, directory, profile.Root, overwrite, paths, token, includeMaterials ? Materials() : null);
                    }
                    else
                    {
                        var wave = Sound(plan.Package, plan.Slot) ?? throw new SelectionError("unsupported");
                        bytes = AudioExport.Extract(wave, format, audioFormat: audioFormat);
                    }
                }
            }
            catch (SelectionError error) { return new Artifact(plan.Id, false, Code: error.Code, MountChange: error.MountChange); }
            catch (CUE4Parse.UE4.Exceptions.MappingException) when (format is "metadata" or "json")
            {
                return new Artifact(plan.Id, false, Code: "mapping_required");
            }
            catch (NotSupportedException) { return new Artifact(plan.Id, false, Code: "unsupported"); }
            catch (OperationCanceledException) { return new Artifact(plan.Id, false, Code: "canceled"); }
            catch (Exception) { return new Artifact(plan.Id, false, Code: "decode_failed"); }

            try
            {
                Directory.CreateDirectory(directory);
                profile.CheckDestination(directory);
                if (Linked(plan.Path)) return new Artifact(plan.Id, false, Code: "io_error");
                Publish(directory, plan.Path, bytes, overwrite, token);
                return new Artifact(plan.Id, true, plan.Path, bytes.LongLength);
            }
            catch (OperationCanceledException) { return new Artifact(plan.Id, false, Code: "canceled"); }
            catch (IOException) when (!overwrite && File.Exists(plan.Path))
            {
                return new Artifact(plan.Id, false, Code: "output_exists");
            }
            catch (Exception) { return new Artifact(plan.Id, false, Code: "io_error"); }
        }
    }

    public static bool ValidMip(string format, string? mip) =>
        mip == null || format is ("png" or "jpeg" or "webp" or "tga" or "hdr") &&
        (mip == "all" || int.TryParse(mip, System.Globalization.NumberStyles.None, null, out _));

    internal static USoundWave? Sound(IPackage package, int slot)
    {
        if (package.HasFlags(EPackageFlags.PKG_UnversionedProperties) && package.Mappings == null)
            throw new SelectionError("mapping_required");
        var obj = package.GetExport(slot);
        if (obj == null) throw new SelectionError("decode_failed");
        return obj is USoundWave { ExportType: "SoundWave" } wave ? wave : null;
    }

    internal static byte[] Decode(IPackage package, int slot, ExportOptions options, bool bounded, string expectedExtension = "png")
    {
        try
        {
            if (package.HasFlags(EPackageFlags.PKG_UnversionedProperties) && package.Mappings == null)
                throw new SelectionError("mapping_required");
            var obj = package.GetExport(slot);
            if (obj == null) throw new SelectionError("decode_failed");
            if (bounded && obj is UPaperSprite or UPaperFlipbook)
            {
                if (obj is UPaperFlipbook book)
                {
                    if (book.KeyFrames.Length == 0 || book.KeyFrames[0].FrameRun <= 0)
                        throw new SelectionError("decode_failed");
                    obj = book.KeyFrames[0].LoadSprite() ?? throw new SelectionError("decode_failed");
                }
                var sprite = (UPaperSprite)obj;
                var sheet = TextureExport.Validate(sprite, 16777216);
                CheckMip(sheet, sheet.GetFirstMipIndex());
                return Encode(sprite.Decode(options));
            }
            if (obj is not UTexture texture || !(texture is UTexture2D && texture.ExportType == "Texture2D" ||
                bounded && texture.PlatformData.VTData == null &&
                (texture is UTexture2DArray && texture.ExportType == "Texture2DArray" ||
                 texture is UTextureCube && texture.ExportType == "TextureCube")))
                throw new SelectionError("unsupported");
            var vt = texture.PlatformData.VTData;
            var level = vt == null ? texture.GetFirstMipIndex() : VirtualTexture.Levels(texture, null)[0];
            if (bounded && vt != null)
            {
                var width = vt.Width >> level;
                var height = vt.Height >> level;
                if (width > 8192 || height > 8192 || (long)width * height > 16777216)
                    throw new SelectionError("decode_failed");
            }
            else if (bounded)
            {
                CheckMip(texture, level);
            }
            if (texture is UTexture2DArray array)
            {
                var slices = array.DecodeTextureArray(level, options);
                if (slices == null || slices.Length != array.PlatformData.GetNumSlices())
                    throw new SelectionError("decode_failed");
                return Encode(slices[0]);
            }
            var decoded = texture.DecodeMip(level, options) ?? throw new SelectionError("decode_failed");
            return Encode(texture is UTextureCube ? TextureExport.Panorama(decoded, texture.PlatformData.Mips[level]) : decoded);

            static void CheckMip(UTexture texture, int level)
            {
                var mip = texture.PlatformData.Mips[level];
                var layers = texture is UTextureCube ? 6 : mip.SizeZ;
                if (layers is < 1 or > 2048 || texture is UTexture2DArray && layers != texture.PlatformData.GetNumSlices() ||
                    texture is UTextureCube && (texture.PlatformData.GetNumSlices() != 6 || mip.SizeZ is not (1 or 6) ||
                        mip.SizeX != mip.SizeY || mip.SizeX > 2048) ||
                    mip.SizeX <= 0 || mip.SizeY <= 0 || (long)mip.SizeX * mip.SizeY > 16777216 / layers ||
                    mip.SizeX > 8192 || mip.SizeY > 8192 || texture is UTexture2D && mip.SizeZ != 1)
                    throw new SelectionError("decode_failed");
            }

            byte[] Encode(CTexture? image)
            {
                if (image == null) throw new SelectionError("decode_failed");
                var bytes = image.Encode(options, out var extension);
                if (extension.TrimStart('.') != expectedExtension || bytes.Length == 0)
                    throw new SelectionError("decode_failed");
                return bytes;
            }
        }
        catch (SelectionError) { throw; }
        catch (Exception) { throw new SelectionError("decode_failed"); }
    }

    internal static void Publish(string directory, string destination, byte[] bytes, bool overwrite, CancellationToken token = default)
    {
        var temp = Path.Combine(directory, Path.GetRandomFileName());
        var ownsTemp = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemp = true;
                token.ThrowIfCancellationRequested();
                stream.Write(bytes);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, destination, overwrite);
            ownsTemp = false;
        }
        finally
        {
            if (ownsTemp) File.Delete(temp);
        }
    }

    public static void CheckManifest(string path, bool overwrite)
    {
        var name = Path.GetFileName(path);
        if (Unsafe(name, 255) || name.Contains('~') || Linked(path) || Directory.Exists(path))
            throw new SelectionError("invalid_argument");
        if (!overwrite && File.Exists(path)) throw new SelectionError("output_exists");
    }

    public static void WriteManifest(LocalProfile profile, string path, bool overwrite, IEnumerable<string> lines)
    {
        var parent = Path.GetDirectoryName(path)!;
        profile.CheckDestination(parent);
        Directory.CreateDirectory(parent);
        var temp = Path.Combine(parent, Path.GetRandomFileName());
        var created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                using var writer = new StreamWriter(stream);
                foreach (var line in lines) writer.WriteLine(line);
            }
            profile.CheckDestination(parent);
            CheckManifest(path, overwrite);
            File.Move(temp, path, overwrite);
        }
        finally { if (created) File.Delete(temp); }
    }

    internal static bool Unsafe(string name, int maxLength = 251) =>
        name.Length > maxLength || name.EndsWith('.') || name.EndsWith(' ') ||
        name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
        Regex.IsMatch(name.Split('.')[0].TrimEnd().ToUpperInvariant(),
            "^(CON|PRN|AUX|NUL|CONIN\\$|CONOUT\\$|(?:COM|LPT)[0-9¹²³])$");

    internal static bool Linked(string path)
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
