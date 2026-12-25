using System.Text.Json;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Options;

namespace Cue4X.Core;

internal sealed class MaterialExport(GameMount mount, ResourceIndex index, LocalProfile profile, string directory,
    bool overwrite, HashSet<string> paths, CancellationToken token, bool images)
{
    private sealed record Parameter(string Kind, string Name, string Source, object? Value, string? File = null);

    private readonly Dictionary<string, MemberReceipt> published = new();

    public Artifact[] Write(string[] ids)
    {
        var plans = ids.Select(id =>
        {
            var selection = index.Resolve(id);
            var slot = selection.Slot ?? throw new SelectionError("invalid_argument");
            var package = mount.Provider.LoadPackage(selection.File);
            if (slot >= package.ExportMapLength) throw new SelectionError("not_found");
            var path = Path.Combine(directory, $"{selection.File.NameWithoutExtension}.{slot}.material.json");
            if (AssetExport.Unsafe(selection.File.NameWithoutExtension) || AssetExport.Unsafe(Path.GetFileName(path), 251) ||
                !paths.Add(path) || AssetExport.Linked(path))
                throw new SelectionError("invalid_argument");
            return (id, package, slot, path);
        }).ToArray();
        return plans.Select(plan => WriteOne(plan.id, plan.package, plan.slot, plan.path)).ToArray();
    }

    private Artifact WriteOne(string id, IPackage package, int slot, string path)
    {
        var receipts = new List<MemberReceipt>();
        try
        {
            // Read local arrays before walking parents. GetParams recursively loads parents
            // and flattens names before we can check cycles, duplicates or provenance.
            var chain = new List<string>();
            var parameters = new Dictionary<string, Parameter>(StringComparer.OrdinalIgnoreCase);
            var references = new Dictionary<string, (FPackageIndex Pointer, string Source)>(StringComparer.OrdinalIgnoreCase);
            var textures = new Dictionary<string, (IPackage Package, int Slot, string? File)>();
            var source = id;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (chain.Count >= 32 || chain.Contains(source)) throw new SelectionError("decode_failed");
                chain.Add(source);
                var obj = Inspection.Decode(package, slot);
                if (obj is UMaterial { ExportType: "Material" } && chain.Count > 1) break;
                if (obj is not UMaterialInstanceConstant { ExportType: "MaterialInstanceConstant" } instance)
                    throw new SelectionError("unsupported");
                var local = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                void Add(string kind, string name, FMaterialParameterInfo? info, object? value)
                {
                    if (info != null && info.Association != EMaterialParameterAssociation.GlobalParameter)
                        throw new SelectionError("unsupported");
                    var key = kind + ":" + name;
                    if (string.IsNullOrWhiteSpace(name) || name.Equals("None", StringComparison.OrdinalIgnoreCase))
                        throw new SelectionError("decode_failed");
                    if (!local.Add(key)) throw new SelectionError("ambiguous_source");
                    if (parameters.ContainsKey(key)) return;
                    if (value is FPackageIndex pointer && !pointer.IsNull) references.Add(key, (pointer, source));
                    else if (value == null || value is FPackageIndex) throw new SelectionError("not_found");
                    parameters.Add(key, new Parameter(kind, name, source, value is FPackageIndex ? null : value));
                }
                foreach (var item in instance.ScalarParameterValues)
                    Add("scalar", item.Name, item.ParameterInfo, item.ParameterValue);
                foreach (var item in instance.VectorParameterValues)
                {
                    var color = item.ParameterValue ?? throw new SelectionError("decode_failed");
                    Add("vector", item.Name, item.ParameterInfo, new[] { color.R, color.G, color.B, color.A });
                }
                foreach (var item in instance.TextureParameterValues)
                    Add("texture", item.Name, item.ParameterInfo, item.ParameterValue);
                if (instance.Parent == null || instance.Parent.IsNull) break;
                (source, package, slot) = Resolve(instance.Parent, source);
            }

            foreach (var (key, (pointer, origin)) in references)
            {
                token.ThrowIfCancellationRequested();
                var (target, owner, position) = Resolve(pointer, origin);
                if (Inspection.Decode(owner, position) is not UTexture2D { ExportType: "Texture2D" })
                    throw new SelectionError("unsupported");
                if (textures.Count >= 128 && !textures.ContainsKey(target)) throw new SelectionError("unsupported");
                var file = images ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(target))) + ".png" : null;
                textures.TryAdd(target, (owner, position, file));
                parameters[key] = parameters[key] with { Value = target, File = file };
            }
            var json = JsonSerializer.SerializeToUtf8Bytes(new { id, chain, parameters = parameters.Values },
                JsonSerializerOptions.Web);
            Directory.CreateDirectory(directory);
            void Check(string destination)
            {
                AssetExport.CheckDirectory(directory, profile.Root);
                if (AssetExport.Linked(destination) || Directory.Exists(destination)) throw new IOException();
                if (!overwrite && File.Exists(destination)) throw new SelectionError("output_exists");
            }
            Check(path);
            foreach (var (target, texture) in textures)
                if (texture.File != null && !published.ContainsKey(target))
                    Check(Path.Combine(directory, texture.File));
            var options = new ExportOptions(texturePlatform: profile.Versions.Platform,
                textureFormat: ETextureFormat.Png, exportHdrTexturesAsHdr: false);
            foreach (var (target, texture) in textures)
            {
                if (texture.File == null) continue;
                if (!published.TryGetValue(target, out var receipt))
                {
                    var destination = Path.Combine(directory, texture.File);
                    var bytes = AssetExport.Decode(texture.Package, texture.Slot, options, false);
                    Check(destination);
                    AssetExport.Publish(directory, destination, bytes, overwrite, token);
                    receipt = new MemberReceipt("texture", destination, bytes.LongLength);
                    published.Add(target, receipt);
                }
                receipts.Add(receipt);
            }
            Check(path);
            AssetExport.Publish(directory, path, json, overwrite, token);
            return new Artifact(id, true, path, json.LongLength,
                Artifacts: [new("primary", path, json.LongLength), .. receipts]);
        }
        catch (Exception error)
        {
            var code = error switch
            {
                SelectionError failure => failure.Code,
                OperationCanceledException => "canceled",
                CUE4Parse.UE4.Exceptions.MappingException => "mapping_required",
                IOException or UnauthorizedAccessException => "io_error",
                _ => "decode_failed"
            };
            return new Artifact(id, false, Code: code, Artifacts: receipts.Count == 0 ? null : receipts.ToArray());
        }
    }

    private (string Id, IPackage Package, int Slot) Resolve(FPackageIndex pointer, string source)
    {
        if (pointer.IsExport && pointer.Owner is { } owner && pointer.Index <= owner.ExportMapLength)
            return (ResourceId.Parse(source).Object(pointer.Index - 1).ToString(), owner, pointer.Index - 1);
        if (!pointer.IsImport || pointer.Owner is not Package legacy) throw new SelectionError("not_found");
        var import = legacy.ImportMap[-pointer.Index - 1];
        if (import.OuterIndex?.IsImport != true) throw new SelectionError("not_found");
        var outer = legacy.ImportMap[-import.OuterIndex.Index - 1];
        if (outer.OuterIndex?.IsNull != true) throw new SelectionError("unsupported");
        var resource = new ResourceId(index.Version, mount.Provider.FixPath(outer.ObjectName.Text), true);
        var file = index.Resolve(resource.ToString()).File;
        var package = mount.Provider.LoadPackage(file);
        if (package is not Package dependency) throw new SelectionError("unsupported");
        var matches = Enumerable.Range(0, package.ExportMapLength)
            .Where(i => dependency.ExportMap[i].OuterIndex?.IsNull == true &&
                dependency.ExportMap[i].ObjectName.Text.Equals(import.ObjectName.Text, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches.Length != 1) throw new SelectionError(matches.Length == 0 ? "not_found" : "ambiguous_source");
        return (resource.Object(matches[0]).ToString(), package, matches[0]);
    }
}
