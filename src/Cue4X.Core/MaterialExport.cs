using CUE4Parse_Conversion.Dto;
using System.Text.Json;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports.Material;
using CUE4Parse.UE4.Assets.Exports.Material.Parameters;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse_Conversion.Options;
using CUE4Parse_Conversion.Writers.USD;

namespace Cue4X.Core;

internal sealed class MaterialExport(GameMount mount, ResourceIndex index, LocalProfile profile, string directory,
    bool overwrite, HashSet<string> paths, CancellationToken token, bool images)
{
    private readonly ObjectDependency dependencies = new(mount, index);
    private sealed record Parameter(string Kind, string Name, string Source, object? Value, string? File = null);

    private readonly Dictionary<string, MemberReceipt> published = new();

    internal static IEnumerable<FStaticSwitchParameter> Overrides(FStaticSwitchParameter[]? switches) =>
        (switches ?? []).Where(item => item.bOverride);

    public Func<Artifact>[] Plan(string[] ids)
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
        return plans.Select(plan => (Func<Artifact>)(() => WriteOne(plan.id, plan.package, plan.slot, plan.path))).ToArray();
    }

    private (byte[] Primary, Dictionary<string, (IPackage Package, int Slot, string? File)> Textures)
        Prepare(string id, IPackage package, int slot, string path)
    {
        // Read local arrays before walking parents. GetParams recursively loads parents
        // and flattens names before we can check cycles, duplicates or provenance.
        var chain = new List<string>();
        var parameters = new Dictionary<string, Parameter>(StringComparer.OrdinalIgnoreCase);
        var references = new Dictionary<string, (FPackageIndex Pointer, string Source)>(StringComparer.OrdinalIgnoreCase);
        var textures = new Dictionary<string, (IPackage Package, int Slot, string? File)>();
        var usd = path.EndsWith(".usda", StringComparison.Ordinal);
        var source = id;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (chain.Count >= 32 || chain.Contains(source)) throw new SelectionError("decode_failed");
            chain.Add(source);
            var obj = Inspection.Decode(package, slot);
            if (obj is UMaterial { ExportType: "Material" } material && (usd || chain.Count > 1))
            {
                if (usd)
                {
                    foreach (var pointer in material.ReferencedTextures.OfType<FPackageIndex>().Where(p => !p.IsNull))
                    {
                        var name = $"Reference{references.Count}";
                        references.Add("reference:" + name, (pointer, source));
                        parameters.Add("reference:" + name, new Parameter("reference", name, source, null));
                    }
                }
                break;
            }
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
            foreach (var item in Overrides(instance.StaticParameters?.StaticSwitchParameters))
                Add("staticSwitch", item.Name, item.ParameterInfo, item.Value);
            if (instance.Parent == null || instance.Parent.IsNull) break;
            (source, package, slot) = dependencies.ResolveAsset(instance.Parent, source);
        }
        foreach (var (key, (pointer, origin)) in references)
        {
            token.ThrowIfCancellationRequested();
            var (target, owner, position) = dependencies.ResolveAsset(pointer, origin);
            if (Inspection.Decode(owner, position) is not UTexture2D { ExportType: "Texture2D" })
                throw new SelectionError("unsupported");
            if (textures.Count >= 128 && !textures.ContainsKey(target)) throw new SelectionError("unsupported");
            var file = images ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(target))) + ".png" : null;
            textures.TryAdd(target, (owner, position, file));
            parameters[key] = parameters[key] with { Value = target, File = file };
        }
        var primary = usd
            ? Preview(Path.GetFileNameWithoutExtension(path), parameters)
            : JsonSerializer.SerializeToUtf8Bytes(new { id, chain, parameters = parameters.Values },
            JsonSerializerOptions.Web);
        return (primary, textures);
    }

    private readonly Dictionary<string, MemberReceipt> meshFiles = new();

    internal Dictionary<string, string> Bind(string source, MeshMaterialDto[] slots, IEnumerable<int> indices,
        List<RawExport.Output> outputs, List<MemberReceipt> shared,
        string? scene = null, FPackageIndex?[]? overrides = null)
    {
        // The USD writer deduplicates names before indexing prims by source slot.
        var original = slots.ToArray();
        for (var i = 0; i < slots.Length; i++) slots[i] = new MeshMaterialDto($"Slot_{i}");
        var bindings = new Dictionary<string, string>();
        var layers = new Dictionary<string, string>();
        var textures = new HashSet<string>();
        var options = new ExportOptions(texturePlatform: profile.Versions.Platform,
            textureFormat: ETextureFormat.Png, exportHdrTexturesAsHdr: false);
        foreach (var i in indices.Distinct())
        {
            if ((uint)i >= slots.Length) throw new SelectionError("decode_failed");
            var replacement = overrides?.ElementAtOrDefault(i);
            var overridden = replacement is { IsNull: false };
            var pointer = overridden ? replacement : original[i].Material;
            if (pointer == null || pointer.IsNull) throw new SelectionError("not_found");
            var (id, package, slot) = dependencies.ResolveAsset(pointer, overridden ? scene! : source);
            if (!layers.TryGetValue(id, out var file))
            {
                file = "M_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(id))) + ".usda";
                var path = Path.Combine(directory, file);
                var (primary, imagesForLayer) = Prepare(id, package, slot, path);
                foreach (var (target, texture) in imagesForLayer)
                    if (textures.Add(target))
                        Include(Path.Combine(directory, texture.File!), "texture",
                            () => AssetExport.Decode(texture.Package, texture.Slot, options, false));
                Include(path, "material", () => primary);
                layers.Add(id, file);
            }
            bindings.Add(slots[i].Name, file);
        }
        return bindings;

        void Include(string path, string role, Func<byte[]> read)
        {
            if (AssetExport.Linked(path)) throw new SelectionError("invalid_argument");
            if (outputs.Any(output => output.Path == path) || shared.Any(member => member.Path == path)) return;
            if (meshFiles.TryGetValue(path, out var receipt))
            {
                shared.Add(receipt);
                return;
            }
            if (paths.Contains(path)) throw new SelectionError("invalid_argument");
            outputs.Add(new(path, read, role));
        }
    }

    internal void Remember(MemberReceipt[] members)
    {
        foreach (var member in members.Where(member => member.Role is "texture" or "material"))
        {
            paths.Add(member.Path);
            meshFiles[member.Path] = member;
        }
    }

    internal Artifact WriteOne(string id, IPackage package, int slot, string path)
    {
        var receipts = new List<MemberReceipt>();
        try
        {
            var (primary, textures) = Prepare(id, package, slot, path);
            Directory.CreateDirectory(directory);
            void Check(string destination)
            {
                profile.CheckDestination(directory);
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
            AssetExport.Publish(directory, path, primary, overwrite, token);
            return new Artifact(id, true, path, primary.LongLength,
                Artifacts: [new("primary", path, primary.LongLength), .. receipts]);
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

    private static byte[] Preview(string name, Dictionary<string, Parameter> parameters)
    {
        var material = UsdPrim.Def("Material", name);
        var shader = UsdPrim.Def("Shader", "PBRShader");
        material.Add(shader);
        material.Add(new UsdAttribute("token", "outputs:surface.connect",
            UsdValue.Path($"/{material.Name}/PBRShader.outputs:surface")));
        shader.Add(UsdAttribute.Uniform("token", "info:id", UsdValue.Token("UsdPreviewSurface")));
        shader.Add(new UsdAttribute("token", "outputs:surface", UsdValue.Declared));

        // Preserve unclassified inputs without guessing sampler channels from filenames.
        var index = 0;
        foreach (var parameter in parameters.Values)
        {
            var input = $"inputs:ue:{parameter.Kind}:p{index++}";
            material.Add(new UsdAttribute("string", input + ":name", UsdValue.String(parameter.Name)));
            var attribute = parameter.Value switch
            {
                float scalar => new UsdAttribute("float", input, scalar),
                bool flag => new UsdAttribute("bool", input, flag),
                float[] color => new UsdAttribute("float4", input, UsdValue.Tuple(color[0], color[1], color[2], color[3])),
                _ => new UsdAttribute("asset", input, UsdValue.AssetPath(parameter.File!))
            };
            material.Add(attribute);
        }

        shader.Add(new UsdAttribute("float", "inputs:roughness", Scalar("Roughness", 1)));
        shader.Add(new UsdAttribute("float", "inputs:metallic", Scalar("Metallic", 0)));
        shader.Add(new UsdAttribute("float", "inputs:opacity", Scalar("Opacity", 1)));

        float Scalar(string key, float fallback) => parameters.GetValueOrDefault("scalar:" + key)?.Value is float value
            ? Math.Clamp(value, 0f, 1f) : fallback;

        if (parameters.GetValueOrDefault("vector:BaseColor")?.Value is float[] rgb)
            shader.Add(new UsdAttribute("color3f", "inputs:diffuseColor", UsdValue.Tuple(rgb[0], rgb[1], rgb[2])));
        if (parameters.GetValueOrDefault("texture:BaseColor")?.File is { } file)
        {
            var reader = UsdPrim.Def("Shader", "Primvar");
            reader.Add(UsdAttribute.Uniform("token", "info:id", UsdValue.Token("UsdPrimvarReader_float2")));
            reader.Add(new UsdAttribute("token", "inputs:varname", UsdValue.Token("st")));
            reader.Add(new UsdAttribute("float2", "outputs:result", UsdValue.Declared));
            var diffuse = UsdPrim.Def("Shader", "Diffuse");
            diffuse.Add(UsdAttribute.Uniform("token", "info:id", UsdValue.Token("UsdUVTexture")));
            diffuse.Add(new UsdAttribute("asset", "inputs:file", UsdValue.AssetPath(file)));
            diffuse.Add(new UsdAttribute("float2", "inputs:st.connect", UsdValue.Path($"/{material.Name}/Primvar.outputs:result")));
            diffuse.Add(UsdAttribute.Uniform("token", "inputs:sourceColorSpace", UsdValue.Token("sRGB")));
            diffuse.Add(new UsdAttribute("float3", "outputs:rgb", UsdValue.Declared));
            shader.Add(new UsdAttribute("color3f", "inputs:diffuseColor.connect",
                UsdValue.Path($"/{material.Name}/Diffuse.outputs:rgb")));
            material.Add(reader, diffuse);
        }
        return new UsdStage(material).SerializeToBinary();
    }
}
