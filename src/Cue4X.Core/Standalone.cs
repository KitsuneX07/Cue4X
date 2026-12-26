using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.AssetRegistry;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.BinaryConfig;
using CUE4Parse.UE4.BinaryConfig.Objects;
using CUE4Parse.UE4.GameFeatures;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Oodle.Objects;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.Localization;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Readers;
using CUE4Parse.UE4.Shaders;

namespace Cue4X.Core;

internal static class Standalone
{
    private const int MaxBytes = 8 * 1024 * 1024;
    private const int MaxCount = 100_000;
    private const uint VerseLookupMagic = 0x50564647;
    private const uint OodleDictionaryMagic = 0x1B1BACD4;
    private const int OodleDictionaryHeaderSize = 40;
    private const uint MaxOodleBuffer = 1024u * 1024u * 2047u;

    private static bool BinaryConfig(GameFile file) =>
        file.Extension.Equals("ini", StringComparison.OrdinalIgnoreCase) &&
        file.Name.Contains("BinaryConfig", StringComparison.OrdinalIgnoreCase);

    private static bool Lua(GameFile file) =>
        file.Extension.ToLowerInvariant() is "lua" or "luac";

    // Unguarded lazy-text cases from pinned FModel 0c760df; project or preset guarded cases stay unsupported.
    private static bool PlainText(GameFile file) =>
        file.Extension.ToLowerInvariant() is
            "apx" or "archive" or "bat" or "bf" or "bl" or "bm" or "br" or "cfg" or "code-workspace" or
            "cpp" or "cptake" or "crn" or "cs" or "css" or "csv" or "cube" or "dat" or "ddr" or
            "dnearchive" or "doc" or "gitattributes" or "gitignore" or "glslfx" or "h" or "html" or "ide" or
            "ini" or "ipl" or "js" or "json5" or "license" or "log" or "lsd" or "lua" or "luac" or
            "manifest" or "md" or "ocio" or "pem" or "playstats" or "po" or "projectstore" or "py" or
            "scss" or "spi1d" or "sql" or "stumeta" or "template" or "tgc" or "tps" or "tsv" or "txt" or
            "udn" or "uefnproject" or "uparam" or "uplugin" or "upluginmanifest" or "uproject" or "uref" or
            "usda" or "uwt" or "vdf" or "verse" or "vmodule" or "wvh" or "xml" or "yaml" or "yml" or "zon";

    private static bool LuaBytecode(ReadOnlySpan<byte> data) =>
        data.StartsWith("\x1bLua"u8) || data.StartsWith("\x1bLJ"u8);

    internal static bool Searchable(GameFile file) =>
        !BinaryConfig(file) && (PlainText(file) || file.Extension.ToLowerInvariant() is "json" or "locres" or "locmeta");

    public static Inspection Open(GameFile file, Func<byte[], string>? decodeLua = null)
    {
        if (!BinaryConfig(file) && PlainText(file))
        {
            var data = Read(file);
            if (Lua(file) && LuaBytecode(data))
                return new("", null, "text", decodeLua?.Invoke(data) ?? throw new SelectionError("unsupported"));
            return new("", null, "text", Text(data));
        }
        using var document = Parse(file);
        return Describe(document.RootElement.Clone(), "", null);
    }

    private static Inspection Describe(JsonElement value, string at, string? name)
    {
        if (name?.Length > 256) name = Inspection.Slice(name, 0, 256).Text;
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                var properties = value.EnumerateObject().ToArray();
                return new(at, name, "object", null, new Inspection.ChildrenList(properties.Length, i =>
                    Describe(properties[i].Value, $"{at}/{i}", properties[i].Name)));
            case JsonValueKind.Array:
                var elements = value.EnumerateArray().ToArray();
                return new(at, name, "array", null, new Inspection.ChildrenList(elements.Length, i =>
                    Describe(elements[i], $"{at}/{i}", null)));
            case JsonValueKind.String:
                return new(at, name, "string", value.GetString());
            case JsonValueKind.Number:
                if (value.GetRawText().Length > 256) throw new SelectionError("unsupported");
                return new(at, name, "number", value);
            case JsonValueKind.Null:
                return new(at, name, "null", null);
            default:
                return new(at, name, "boolean", value.GetBoolean());
        }
    }

    private static byte[] Read(GameFile file)
    {
        if (file.Size is < 0 or > MaxBytes) throw new SelectionError("unsupported");
        return file.Read();
    }

    private static string Text(byte[] data)
    {
        ReadOnlySpan<byte> bytes = data;
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[3..];
        else if (bytes.StartsWith(Encoding.Unicode.Preamble) || bytes.StartsWith(Encoding.BigEndianUnicode.Preamble))
            return new UnicodeEncoding(bytes[0] == 0xfe, false, true).GetString(bytes[2..]);
        var text = new UTF8Encoding(false, true).GetString(bytes);
        if (text.Contains('\0')) throw new InvalidDataException();
        return text;
    }

    public static byte[] Json(GameFile file)
    {
        using var document = Parse(file);
        return JsonSerializer.SerializeToUtf8Bytes(document.RootElement);
    }

    private static JsonDocument Registry(FArchive reader)
    {
        FAssetRegistryVersion.TrySerializeVersion(reader, out var format);
        reader.Position = 0;
        var registry = new FAssetRegistryState(reader);
        if (format == FAssetRegistryVersionType.MemoryMappedTagDataStore && reader.Position != reader.Length)
            throw new InvalidDataException();
        return JsonSerializer.SerializeToDocument(new
        {
            version = (int)format,
            assets = registry.PreallocatedAssetDataBuffers.Select(asset => new
            {
                packageName = asset.PackageName.Text, packagePath = asset.PackagePath.Text,
                assetName = asset.AssetName.Text, assetClass = asset.AssetClass.Text,
                tags = asset.TagsAndValues.ToDictionary(pair => pair.Key.Text, pair => pair.Value),
                chunkIds = asset.ChunkIDs, packageFlags = (uint)asset.PackageFlags
            }),
            dependencies = registry.PreallocatedDependsNodeDataBuffers.Select(node => new
            {
                packageName = node.Identifier!.PackageName.Text,
                primaryAssetType = node.Identifier.PrimaryAssetType.Text,
                objectName = node.Identifier.ObjectName.Text, valueName = node.Identifier.ValueName.Text,
                packages = node.PackageDependencies, names = node.NameDependencies,
                manage = node.ManageDependencies, referencers = node.Referencers
            }),
            packages = registry.PreallocatedPackageDataBuffers.Select(package => new
            {
                packageName = package.PackageName.Text, diskSize = package.DiskSize,
                guid = package.PackageGuid.ToString(), cookedHash = package.CookedHash?.Hash is { } hash ? Convert.ToHexString(hash) : null
            })
        });
    }

    private static JsonDocument Parse(GameFile file)
    {
        var extension = file.Extension.ToLowerInvariant();
        if (extension == "stinfo") return ShaderTypes(file);
        if (extension is "ushaderbytecode" or "ushadercode") return ShaderArchive(file);
        if (extension == "upipelinecache") return PipelineCache(file);
        if (extension == "udic") return OodleDictionary(file);
        if (BinaryConfig(file) || (extension == "bin" && file.Name.Contains("AssetRegistry", StringComparison.OrdinalIgnoreCase)))
        {
            if (file.Size is < 0 or > MaxBytes) throw new SelectionError("unsupported");
            using var source = file.CreateReader();
            if (source.Game is not (EGame.GAME_UE4_27 or EGame.GAME_UE5_8 or EGame.GAME_UE6_0))
                throw new SelectionError("unsupported");
            var bytes = source.ReadBytes(checked((int)file.Size));
            using var reader = new FByteArchive(file.Name, bytes, source.Versions);
            Validate(bytes, extension, source.Game);
            if (extension == "bin") return Registry(reader);
            var cache = new FConfigCacheIni(reader);
            if (reader.Length - reader.Position is not (0 or 4) || !Enum.IsDefined(cache.Type))
                throw new InvalidDataException();
            return JsonDocument.Parse(Newtonsoft.Json.JsonConvert.SerializeObject(cache));
        }
        if (extension == "bin" && file.Name.Contains("GlobalShaderCache", StringComparison.OrdinalIgnoreCase))
        {
            using var reader = OpenBinary(file);
            var declaredResourceCount = ReadCount(reader);
            // Each FGlobalShaderMap includes at least frozen size, two patch counts,
            // three pointer-table counts, the shared-code flag and an 8-byte or longer hash.
            const int minimumResourceBytes = 7 * sizeof(int) + 8;
            var remaining = reader.Length - reader.Position;
            if (declaredResourceCount == 0 ? remaining != 0 : remaining < (long)declaredResourceCount * minimumResourceBytes)
                throw new InvalidDataException();
            return JsonSerializer.SerializeToDocument(new { headerOnly = true, declaredResourceCount });
        }
        if (extension == "bin" && file.Name.Contains("GameFeatureVersePaths", StringComparison.OrdinalIgnoreCase))
            return VersePathLookup(file);
        if (extension is not ("json" or "locres" or "locmeta")) throw new SelectionError("unsupported");
        var data = Read(file);
        if (extension == "json")
            return JsonDocument.Parse(Text(data));

        var metadata = extension == "locmeta";
        Validate(data, extension);
        using var archive = new FByteArchive("localization", data);
        if (metadata)
        {
            var meta = new FTextLocalizationMetaDataResource(archive);
            return JsonSerializer.SerializeToDocument(new
            {
                nativeCulture = meta.NativeCulture, nativeLocRes = meta.NativeLocRes,
                compiledCultures = meta.CompiledCultures, isUGC = meta.bIsUGC
            });
        }
        var resource = new FTextLocalizationResource(archive);
        return JsonSerializer.SerializeToDocument(resource.Entries.Select(ns => new
        {
            @namespace = ns.Key.Str,
            entries = ns.Value.Select(pair => new
            {
                key = pair.Key.Str, sourceStringHash = pair.Value.SourceStringHash,
                translation = pair.Value.LocalizedString
            })
        }));
    }

    private static FArchive OpenBinary(GameFile file)
    {
        if (file.Size is < 0 or > MaxBytes) throw new SelectionError("unsupported");
        return file.CreateReader();
    }

    private static int ReadCount(FArchive reader)
    {
        if (reader.Length - reader.Position < 4) throw new InvalidDataException();
        var count = reader.Read<int>();
        if (count is < 0 or > MaxCount) throw new InvalidDataException();
        return count;
    }

    private static void SkipBytes(FArchive reader, long length)
    {
        if (length < 0 || length > reader.Length - reader.Position) throw new InvalidDataException();
        reader.Position += length;
    }

    private static void SkipArray(FArchive reader, int elementSize)
    {
        var count = ReadCount(reader);
        SkipBytes(reader, (long)count * elementSize);
    }

    private static void ValidateShaderTypes(FArchive reader)
    {
        var groups = ReadCount(reader);
        for (var i = 0; i < groups; i++)
        {
            var count = ReadCount(reader);
            SkipBytes(reader, (long)count * sizeof(ulong));
        }
        if (reader.Position != reader.Length) throw new InvalidDataException();
    }

    private static void ValidateSerializedShaderArchive(FArchive reader)
    {
        var shaderHashSize = reader.Game switch
        {
            EGame.GAME_MarvelRivals => 28,
            >= EGame.GAME_UE5_8 => 8,
            _ => 20
        };
        SkipArray(reader, reader.Game >= EGame.GAME_UE5_8 ? 8 : 20);
        SkipArray(reader, shaderHashSize);
        if (reader.Game == EGame.GAME_MarvelRivals) SkipBytes(reader, 4);
        SkipArray(reader, 16); // FShaderMapEntry
        SkipArray(reader, 17); // FShaderCodeEntry
        SkipArray(reader, 16); // FFileCachePreloadEntry
        SkipArray(reader, 4); // ShaderIndices
    }

    private static void ValidateSerializedShaderCode(FArchive reader, FSerializedShaderArchive shaders)
    {
        var remaining = (ulong)(reader.Length - reader.Position);
        ulong total = 0;
        foreach (var entry in shaders.ShaderEntries)
        {
            if (entry.Offset > remaining || entry.Size > remaining - entry.Offset) throw new InvalidDataException();
            total += entry.Size;
        }
        if (total != remaining) throw new InvalidDataException();
    }

    private static void ValidateIoStoreShaderArchive(FArchive reader)
    {
        var hashSize = reader.Game >= EGame.GAME_UE5_8 ? 8 : 20;
        SkipArray(reader, hashSize); // ShaderMapHashes
        SkipArray(reader, hashSize); // ShaderHashes
        SkipArray(reader, 12); // FIoChunkId
        SkipArray(reader, 8); // FIoStoreShaderMapEntry
        SkipArray(reader, 8); // FIoStoreShaderCodeEntry
        SkipArray(reader, 16); // FIoStoreShaderGroupEntry
        SkipArray(reader, 4); // ShaderIndices
        if (reader.Position != reader.Length) throw new InvalidDataException();
    }

    private static string HashHex(FSHAHash hash, int length)
    {
        ReadOnlySpan<byte> bytes = hash.Hash;
        return Convert.ToHexString(bytes[..length]);
    }

    private static string ChunkIdHex(FIoChunkId id)
    {
        Span<byte> bytes = stackalloc byte[12];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[..8], id.ChunkId);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes[8..10], id._chunkIndex);
        bytes[10] = id._padding;
        bytes[11] = id.ChunkType;
        return Convert.ToHexString(bytes);
    }

    private static JsonDocument ShaderTypes(GameFile file)
    {
        using var source = OpenBinary(file);
        ValidateShaderTypes(source);
        source.Position = 0;
        var shaderTypes = new FShaderTypeHashes(source);
        return JsonSerializer.SerializeToDocument(new
        {
            data = shaderTypes.Data.Select(group => group.Select(name => name.Hash.ToString("X16")).ToArray()).ToArray()
        });
    }

    private static JsonDocument ShaderArchive(GameFile file)
    {
        using var source = OpenBinary(file);
        if (source.Length - source.Position < 4) throw new InvalidDataException();
        var archiveVersion = source.Read<uint>();
        var version = source.Game == EGame.GAME_ArenaBreakoutMobile ? 2u : archiveVersion;
        if (version is not (1u or 2u)) throw new SelectionError("unsupported");
        if (version == 1)
        {
            if (source.Game < EGame.GAME_UE5_0) throw new SelectionError("unsupported");
            ValidateIoStoreShaderArchive(source);
            source.Position = 0;
            var codeArchive = new FShaderCodeArchive(source);
            if (codeArchive.SerializedShaders is not FIoStoreShaderCodeArchive shaders) throw new InvalidDataException();
            var ioHashBytes = source.Game >= EGame.GAME_UE5_8 ? 8 : 20;
            return JsonSerializer.SerializeToDocument(new
            {
                archiveVersion,
                serializedShaders = new
                {
                    shaderMapHashes = shaders.ShaderMapHashes.Select(hash => HashHex(hash, ioHashBytes)).ToArray(),
                    shaderHashes = shaders.ShaderHashes.Select(hash => HashHex(hash, ioHashBytes)).ToArray(),
                    shaderGroupIoHashes = shaders.ShaderGroupIoHashes.Select(ChunkIdHex).ToArray(),
                    shaderMapEntries = shaders.ShaderMapEntries.Select(entry => new
                    {
                        shaderIndicesOffset = entry.ShaderIndicesOffset,
                        numShaders = entry.NumShaders
                    }).ToArray(),
                    shaderEntries = shaders.ShaderEntries.Select(entry => new
                    {
                        frequency = (int)entry.Frequency,
                        shaderGroupIndex = entry.ShaderGroupIndex,
                        uncompressedOffsetInGroup = entry.UncompressedOffsetInGroup
                    }).ToArray(),
                    shaderGroupEntries = shaders.ShaderGroupEntries.Select(entry => new
                    {
                        shaderIndicesOffset = entry.ShaderIndicesOffset,
                        numShaders = entry.NumShaders,
                        uncompressedSize = entry.UncompressedSize,
                        compressedSize = entry.CompressedSize
                    }).ToArray(),
                    shaderIndices = shaders.ShaderIndices
                }
            });
        }
        ValidateSerializedShaderArchive(source);
        source.Position = 4;
        var serialized = new FSerializedShaderArchive(source);
        ValidateSerializedShaderCode(source, serialized);
        var pakHashBytes = source.Game >= EGame.GAME_UE5_8 ? 8 : 20;
        return JsonSerializer.SerializeToDocument(new
        {
            archiveVersion,
            serializedShaders = new
            {
                shaderMapHashes = serialized.ShaderMapHashes.Select(hash => HashHex(hash, pakHashBytes)).ToArray(),
                shaderHashes = serialized.ShaderHashes.Select(hash => HashHex(hash, pakHashBytes)).ToArray(),
                shaderMapEntries = serialized.ShaderMapEntries.Select(entry => new
                {
                    shaderIndicesOffset = entry.ShaderIndicesOffset,
                    numShaders = entry.NumShaders,
                    firstPreloadIndex = entry.FirstPreloadIndex,
                    numPreloadEntries = entry.NumPreloadEntries
                }).ToArray(),
                shaderEntries = serialized.ShaderEntries.Select(entry => new
                {
                    offset = entry.Offset,
                    size = entry.Size,
                    uncompressedSize = entry.UncompressedSize,
                    frequency = entry.Frequency
                }).ToArray(),
                preloadEntries = serialized.PreloadEntries.Select(entry => new
                {
                    offset = entry.Offset,
                    size = entry.Size
                }).ToArray(),
                shaderIndices = serialized.ShaderIndices
            }
        });
    }

    private static object Float(float value) =>
        float.IsFinite(value) ? value : value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static object PipelineCachePso(uint key, FPipelineCacheFileFormatPSO pso, uint version)
    {
        if (pso.Type == DescriptorType.Compute)
        {
            var compute = pso.ComputeDesc!.Value;
            return new
            {
                key,
                type = "compute",
                compute = new { shader = HashHex(compute.ComputeShader, 20) }
            };
        }

        var graphics = pso.GraphicsDesc!.Value;
        var shaders = new Dictionary<string, object?>
        {
            ["vertex"] = HashHex(graphics.VertexShader, 20),
            ["fragment"] = HashHex(graphics.FragmentShader, 20),
            ["geometry"] = HashHex(graphics.GeometryShader, 20)
        };
        if (graphics.HullShader.HasValue) shaders["hull"] = HashHex(graphics.HullShader.Value, 20);
        if (graphics.DomainShader.HasValue) shaders["domain"] = HashHex(graphics.DomainShader.Value, 20);
        if (graphics.MeshShader.HasValue) shaders["mesh"] = HashHex(graphics.MeshShader.Value, 20);
        if (graphics.AmplificationShader.HasValue) shaders["amplification"] = HashHex(graphics.AmplificationShader.Value, 20);

        var rasterizer = new Dictionary<string, object?>
        {
            ["depthBias"] = Float(graphics.RasterizerState.DepthBias),
            ["slopeScaleDepthBias"] = Float(graphics.RasterizerState.SlopeScaleDepthBias),
            ["fillMode"] = (int)graphics.RasterizerState.FillMode,
            ["cullMode"] = (int)graphics.RasterizerState.CullMode,
            ["allowMSAA"] = graphics.RasterizerState.bAllowMSAA
        };
        if (graphics.RasterizerState.DepthClipMode.HasValue) rasterizer["depthClipMode"] = (int)graphics.RasterizerState.DepthClipMode.Value;
        if (version < 27) rasterizer["enableLineAA"] = graphics.RasterizerState.bEnableLineAA;

        var blend = new
        {
            renderTargets = graphics.BlendState.RenderTargets.Select(target => new
            {
                colorBlendOp = (int)target.ColorBlendOp,
                colorSrcBlend = (int)target.ColorSrcBlend,
                colorDestBlend = (int)target.ColorDestBlend,
                alphaBlendOp = (int)target.AlphaBlendOp,
                alphaSrcBlend = (int)target.AlphaSrcBlend,
                alphaDestBlend = (int)target.AlphaDestBlend,
                colorWriteMask = (int)target.ColorWriteMask
            }).ToArray(),
            independentRenderTargetBlendStates = graphics.BlendState.bUseIndependentRenderTargetBlendStates,
            alphaToCoverage = graphics.BlendState.bUseAlphaToCoverage
        };
        var depthStencil = new
        {
            enableDepthWrite = graphics.DepthStencilState.bEnableDepthWrite,
            depthTest = (int)graphics.DepthStencilState.DepthTest,
            enableFrontFaceStencil = graphics.DepthStencilState.bEnableFrontFaceStencil,
            frontFaceStencilTest = (int)graphics.DepthStencilState.FrontFaceStencilTest,
            frontFaceStencilFailStencilOp = (int)graphics.DepthStencilState.FrontFaceStencilFailStencilOp,
            frontFaceDepthFailStencilOp = (int)graphics.DepthStencilState.FrontFaceDepthFailStencilOp,
            frontFacePassStencilOp = (int)graphics.DepthStencilState.FrontFacePassStencilOp,
            enableBackFaceStencil = graphics.DepthStencilState.bEnableBackFaceStencil,
            backFaceStencilTest = (int)graphics.DepthStencilState.BackFaceStencilTest,
            backFaceStencilFailStencilOp = (int)graphics.DepthStencilState.BackFaceStencilFailStencilOp,
            backFaceDepthFailStencilOp = (int)graphics.DepthStencilState.BackFaceDepthFailStencilOp,
            backFacePassStencilOp = (int)graphics.DepthStencilState.BackFacePassStencilOp,
            stencilReadMask = (int)graphics.DepthStencilState.StencilReadMask,
            stencilWriteMask = (int)graphics.DepthStencilState.StencilWriteMask
        };
        var row = new Dictionary<string, object?>
        {
            ["shaders"] = shaders,
            ["vertexDescriptor"] = graphics.VertexDescriptor.Select(vertex => new
            {
                streamIndex = (int)vertex.StreamIndex,
                offset = (int)vertex.Offset,
                type = (int)vertex.Type,
                attributeIndex = (int)vertex.AttributeIndex,
                stride = (int)vertex.Stride,
                useInstanceIndex = (int)vertex.bUseInstanceIndex
            }).ToArray(),
            ["blendState"] = blend,
            ["rasterizerState"] = rasterizer,
            ["depthStencilState"] = depthStencil,
            ["renderTargetFormats"] = graphics.RenderTargetFormats.Select(format => (int)format).ToArray(),
            ["renderTargetFlags"] = graphics.RenderTargetFlags.Select(flags => (ulong)flags).ToArray(),
            ["renderTargetsActive"] = graphics.RenderTargetsActive,
            ["msaaSamples"] = graphics.MSAASamples,
            ["primitiveType"] = (int)graphics.PrimitiveType,
            ["depthStencilFormat"] = (int)graphics.DepthStencilFormat,
            ["depthStencilFlags"] = (ulong)graphics.DepthStencilFlags,
            ["depthLoad"] = (int)graphics.DepthLoad,
            ["stencilLoad"] = (int)graphics.StencilLoad,
            ["depthStore"] = (int)graphics.DepthStore,
            ["stencilStore"] = (int)graphics.StencilStore,
            ["subpassHint"] = (int)graphics.SubpassHint,
            ["subpassIndex"] = (int)graphics.SubpassIndex,
            ["multiViewCount"] = (int)graphics.MultiViewCount,
            ["hasFragmentDensityAttachment"] = graphics.bHasFragmentDensityAttachment
        };
        if (version >= 28) row["depthBounds"] = graphics.bDepthBounds;
        return new Dictionary<string, object?> { ["key"] = key, ["type"] = "graphics", ["graphics"] = row };
    }

    private static JsonDocument PipelineCache(GameFile file)
    {
        using var source = OpenBinary(file);
        if (source.Length is < 0 or > MaxBytes) throw new SelectionError("unsupported");
        var data = source.ReadBytes(checked((int)source.Length));
        var versions = (VersionContainer)source.Versions.Clone();
        if (versions.Game >= EGame.GAME_UE5_8) versions.Game = EGame.GAME_UE5_7;
        var sharedGuid = ValidatePipelineCache(data, versions.Game == EGame.GAME_GearsofWarEDay);
        using var reader = new FByteArchive(file.Name, data, versions);
        var cache = new FPipelineCacheFile(reader);
        var version = (uint)cache.Header.Version;

        var header = new Dictionary<string, object?>
        {
            ["version"] = version,
            ["gameVersion"] = cache.Header.GameVersion,
            ["platform"] = (int)cache.Header.Platform,
            ["guid"] = cache.Header.Guid.ToString(),
            ["tableOffset"] = cache.Header.TableOffset
        };
        if (cache.Header.LastGCUnixTime.HasValue) header["lastGCUnixTime"] = cache.Header.LastGCUnixTime.Value;

        var entries = cache.TOC.MetaData.Select(pair =>
        {
            var entry = pair.Value;
            var row = new Dictionary<string, object?>
            {
                ["key"] = pair.Key,
                ["fileOffset"] = entry.FileOffset,
                ["fileSize"] = entry.FileSize
            };
            if (entry.FileGuid.HasValue) row["fileGuid"] = entry.FileGuid.Value.ToString();
            row["stats"] = new
            {
                firstFrameUsed = entry.Stats.FirstFrameUsed,
                lastFrameUsed = entry.Stats.LastFrameUsed,
                createCount = entry.Stats.CreateCount,
                totalBindCount = entry.Stats.TotalBindCount,
                psoHash = entry.Stats.PSOHash
            };
            if (entry.IDs != null) row["ids"] = entry.IDs;
            if (entry.Shaders != null) row["shaders"] = entry.Shaders.Select(hash => HashHex(hash, 20)).ToArray();
            if (entry.UsageMask.HasValue) row["usageMask"] = entry.UsageMask.Value;
            if (entry.EngineFlags.HasValue) row["engineFlags"] = entry.EngineFlags.Value;
            if (entry.LastUsedUnixTime.HasValue) row["lastUsedUnixTime"] = entry.LastUsedUnixTime.Value;
            return row;
        }).ToArray();
        var toc = new Dictionary<string, object?>
        {
            ["sortedOrder"] = (int)cache.TOC.SortedOrder,
            ["entries"] = entries
        };
        if (sharedGuid != null) toc["sharedGuid"] = sharedGuid;
        var psos = cache.PSOs.Select(pair => PipelineCachePso(pair.Key, pair.Value, version)).ToArray();
        return JsonSerializer.SerializeToDocument(new Dictionary<string, object?>
        {
            ["header"] = header,
            ["toc"] = toc,
            ["psos"] = psos
        });
    }

    private static JsonDocument OodleDictionary(GameFile file)
    {
        using var source = OpenBinary(file);
        if (source.Length is < 0 or > MaxBytes) throw new SelectionError("unsupported");
        var data = source.ReadBytes(checked((int)source.Length));
        if (data.Length < OodleDictionaryHeaderSize) throw new InvalidDataException();
        using var reader = new FByteArchive(file.Name, data, source.Versions);
        var header = new FDictionaryHeader(reader);
        if (header.Magic != OodleDictionaryMagic) throw new InvalidDataException();
        if (header.DictionaryVersion > 1) throw new SelectionError("unsupported");
        ValidateOodleSection(header.DictionaryData, data.Length);
        ValidateOodleSection(header.CompressorData, data.Length);
        if (header.DictionaryData.CompressedLength == 0 && header.CompressorData.CompressedLength == 0)
            throw new InvalidDataException();
        if (header.DictionaryData.CompressedLength > 0 && header.CompressorData.CompressedLength > 0)
        {
            var dictionaryEnd = (ulong)header.DictionaryData.Offset + header.DictionaryData.CompressedLength;
            var compressorEnd = (ulong)header.CompressorData.Offset + header.CompressorData.CompressedLength;
            if (header.DictionaryData.Offset < compressorEnd && header.CompressorData.Offset < dictionaryEnd)
                throw new InvalidDataException();
        }
        return JsonSerializer.SerializeToDocument(new Dictionary<string, object?>
        {
            ["magic"] = header.Magic,
            ["dictionaryVersion"] = header.DictionaryVersion,
            ["oodleMajorHeaderVersion"] = header.OodleMajorHeaderVersion,
            ["hashTableSize"] = header.HashTableSize,
            ["dictionaryData"] = OodleSection(header.DictionaryData),
            ["compressorData"] = OodleSection(header.CompressorData)
        });
    }

    private static void ValidateOodleSection(FOodleCompressedData section, long length)
    {
        if (section.CompressedLength > MaxOodleBuffer || section.DecompressedLength > MaxOodleBuffer)
            throw new InvalidDataException();
        if ((section.CompressedLength == 0) != (section.DecompressedLength == 0)) throw new InvalidDataException();
        if ((ulong)section.Offset + section.CompressedLength > (ulong)length) throw new InvalidDataException();
        if (section.CompressedLength > 0 && section.Offset < OodleDictionaryHeaderSize) throw new InvalidDataException();
    }

    private static Dictionary<string, object?> OodleSection(FOodleCompressedData section) => new()
    {
        ["offset"] = section.Offset,
        ["compressedLength"] = section.CompressedLength,
        ["decompressedLength"] = section.DecompressedLength
    };

    private static JsonDocument VersePathLookup(GameFile file)
    {
        using var source = OpenBinary(file);
        if (source.Length is < 0 or > MaxBytes) throw new SelectionError("unsupported");
        var data = source.ReadBytes(checked((int)source.Length));
        var counts = ValidateVersePathLookup(data, source.Versions);
        using var reader = new FByteArchive(file.Name, data, source.Versions);
        var lookup = new FGameFeatureVersePathLookup(reader);
        if (reader.Position != reader.Length || lookup.VersePathToGfpMap.Count != counts.VersePaths ||
            lookup.GfpInfoMap.Count != counts.Gfps)
            throw new InvalidDataException();
        var versePaths = new Dictionary<string, string>();
        foreach (var pair in lookup.VersePathToGfpMap)
            versePaths.Add(pair.Key, pair.Value.Text);
        var gfpInfo = new Dictionary<string, object?>();
        foreach (var pair in lookup.GfpInfoMap)
        {
            var properties = new Dictionary<string, object?>();
            foreach (var property in pair.Value.Properties)
            {
                var name = property.ArrayIndex > 0 ? $"{property.Name.Text}[{property.ArrayIndex}]" : property.Name.Text;
                if (!properties.TryAdd(name, PropertyValue(property.Tag))) throw new InvalidDataException();
            }
            gfpInfo.Add(pair.Key.Text, properties);
        }
        return JsonSerializer.SerializeToDocument(new Dictionary<string, object?>
        {
            ["version"] = 1,
            ["versePathToGfpMap"] = versePaths,
            ["gfpInfoMap"] = gfpInfo
        });
    }

    private static object? PropertyValue(FPropertyTagType? tag) => tag switch
    {
        StrProperty value => value.Value,
        NameProperty value => value.Value.Text,
        ArrayProperty { Value: { } array } => array.Properties.Select(PropertyValue).ToArray(),
        _ => throw new InvalidDataException()
    };

    // Validate the pinned FGameFeatureVersePathLookup layout before its count-driven allocations and property reads.
    private static (int VersePaths, int Gfps) ValidateVersePathLookup(byte[] data, VersionContainer versions)
    {
        using var reader = new BinaryReader(new MemoryStream(data));
        var stream = reader.BaseStream;
        var limit = (long)data.Length;
        var completeTypeNames = versions.Ver >= EUnrealEngineObjectUE5Version.PROPERTY_TAG_COMPLETE_TYPE_NAME;

        bool At(long end, long length) => length >= 0 && stream.Position <= end - length;
        void Need(long end, long length)
        {
            if (!At(end, length)) throw new InvalidDataException();
        }
        uint U32(long end)
        {
            Need(end, 4);
            return reader.ReadUInt32();
        }
        int I32(long end)
        {
            Need(end, 4);
            return reader.ReadInt32();
        }
        void Skip(long end, long length)
        {
            Need(end, length);
            stream.Position += length;
        }
        string FString(long end)
        {
            var length = I32(end);
            if (length == int.MinValue) throw new InvalidDataException();
            var bytes = length < 0 ? -(long)length * 2 : length;
            Need(end, bytes);
            var offset = (int)stream.Position;
            var count = (int)bytes;
            string text;
            if (length > 0)
            {
                if (data[offset + count - 1] != 0) throw new InvalidDataException();
                text = Encoding.Latin1.GetString(data, offset, count - 1);
            }
            else if (length < 0)
            {
                if (data[offset + count - 1] != 0 || data[offset + count - 2] != 0) throw new InvalidDataException();
                text = Encoding.Unicode.GetString(data, offset, count - 2);
            }
            else
            {
                text = string.Empty;
            }
            stream.Position += bytes;
            if (text.Contains('\0')) throw new InvalidDataException();
            return text;
        }

        var totalProperties = 0;
        void TaggedStruct(long end)
        {
            while (true)
            {
                var name = FString(end);
                if (name == "None") return;
                if (++totalProperties > MaxCount) throw new InvalidDataException();
                string type;
                int size;
                if (completeTypeNames)
                {
                    var nodes = new List<(string Name, int Inner)>();
                    var remaining = 1;
                    while (remaining > 0)
                    {
                        if (nodes.Count >= 64) throw new InvalidDataException();
                        var nodeName = FString(end);
                        var inner = I32(end);
                        if (inner is < 0 or > 64) throw new InvalidDataException();
                        nodes.Add((nodeName, inner));
                        remaining += inner - 1;
                        if (remaining > 64) throw new InvalidDataException();
                    }
                    type = nodes[0].Name;
                    if (type == "ArrayProperty")
                    {
                        if (nodes.Count != 2 || nodes[0].Inner != 1 || nodes[1].Inner != 0 ||
                            nodes[1].Name is not ("NameProperty" or "StrProperty"))
                            throw new SelectionError("unsupported");
                    }
                    else if (type is not ("StrProperty" or "NameProperty") || nodes.Count != 1)
                    {
                        throw new SelectionError("unsupported");
                    }
                    size = I32(end);
                    if (size < 0) throw new InvalidDataException();
                    Need(end, 1);
                    var flags = reader.ReadByte();
                    if ((flags & ~0x3F) != 0) throw new InvalidDataException();
                    if ((flags & ~0x03) != 0) throw new SelectionError("unsupported");
                    if ((flags & 0x01) != 0) I32(end);
                    if ((flags & 0x02) != 0) Skip(end, 16);
                }
                else
                {
                    type = FString(end);
                    if (type is not ("StrProperty" or "NameProperty" or "ArrayProperty"))
                        throw new SelectionError("unsupported");
                    if (type == "ArrayProperty" &&
                        !(versions.Ver >= EUnrealEngineObjectUE4Version.ARRAY_PROPERTY_INNER_TAGS))
                        throw new SelectionError("unsupported");
                    size = I32(end);
                    if (size < 0) throw new InvalidDataException();
                    I32(end);
                    if (type == "ArrayProperty")
                    {
                        if (FString(end) is not ("NameProperty" or "StrProperty"))
                            throw new SelectionError("unsupported");
                    }
                    if (versions.Ver >= EUnrealEngineObjectUE4Version.PROPERTY_GUID_IN_PROPERTY_TAG)
                    {
                        Need(end, 1);
                        var hasGuid = reader.ReadByte();
                        if (hasGuid > 1) throw new InvalidDataException();
                        if (hasGuid == 1) Skip(end, 16);
                    }
                    if (versions.Ver >= EUnrealEngineObjectUE5Version.PROPERTY_TAG_EXTENSION_AND_OVERRIDABLE_SERIALIZATION)
                    {
                        Need(end, 1);
                        var extensions = reader.ReadByte();
                        if ((extensions & ~0x03) != 0) throw new InvalidDataException();
                        if ((extensions & 0x01) != 0) throw new SelectionError("unsupported");
                        if ((extensions & 0x02) != 0)
                        {
                            Skip(end, 1);
                            if (I32(end) is not (0 or 1)) throw new InvalidDataException();
                        }
                    }
                }

                Need(end, size);
                var valueEnd = stream.Position + size;
                if (type == "ArrayProperty")
                {
                    var count = I32(valueEnd);
                    if (count is < 0 or > MaxCount) throw new InvalidDataException();
                    for (var i = 0; i < count; i++) FString(valueEnd);
                }
                else
                {
                    FString(valueEnd);
                }
                if (stream.Position != valueEnd) throw new InvalidDataException();
            }
        }

        if (data.Length < 8) throw new InvalidDataException();
        if (U32(limit) != VerseLookupMagic) throw new InvalidDataException();
        if (U32(limit) != 1) throw new SelectionError("unsupported");
        var versePaths = I32(limit);
        if (versePaths is < 0 or > MaxCount || versePaths > (limit - stream.Position) / 8)
            throw new InvalidDataException();
        for (var i = 0; i < versePaths; i++)
        {
            FString(limit);
            FString(limit);
        }
        var gfps = I32(limit);
        if (gfps is < 0 or > MaxCount || gfps > (limit - stream.Position) / 13)
            throw new InvalidDataException();
        for (var i = 0; i < gfps; i++)
        {
            FString(limit);
            TaggedStruct(limit);
        }
        if (stream.Position != limit) throw new InvalidDataException();
        return (versePaths, gfps);
    }

    // Validate the pinned FPipelineCacheFile layout before its count-driven allocations.
    private static string? ValidatePipelineCache(byte[] data, bool gears)
    {
        using var reader = new BinaryReader(new MemoryStream(data));
        var stream = reader.BaseStream;
        bool At(long end, long length) => length >= 0 && stream.Position <= end - length;
        void Need(long end, long length) { if (!At(end, length)) throw new InvalidDataException(); }
        void Skip(long end, long length) { Need(end, length); stream.Position += length; }
        byte U8(long end) { Need(end, 1); return reader.ReadByte(); }
        uint U32(long end) { Need(end, 4); return reader.ReadUInt32(); }
        ulong U64(long end) { Need(end, 8); return reader.ReadUInt64(); }
        int I32(long end) { Need(end, 4); return reader.ReadInt32(); }
        int Count(long end, int elementSize)
        {
            var count = I32(end);
            if (count is < 0 or > MaxCount || elementSize > 0 && count > (end - stream.Position) / elementSize)
                throw new InvalidDataException();
            return count;
        }
        string GuidHex(long end)
        {
            Need(end, 16);
            var offset = (int)stream.Position;
            var guid = new FGuid(
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 8, 4)),
                BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 12, 4)));
            stream.Position += 16;
            return guid.ToString();
        }

        var fileLimit = (long)data.Length;
        var limit = fileLimit - 8;
        if (data.Length < 12 || U64(fileLimit) != 0x5049504543414348UL) throw new InvalidDataException();
        var version = U32(fileLimit);
        if (version is < 20 or > 28) throw new SelectionError("unsupported");
        Skip(fileLimit, 4 + 1 + 16);
        var tableOffset = U64(fileLimit);
        if (version >= 22) Skip(fileLimit, 8);
        var headerEnd = stream.Position;
        if (tableOffset > (ulong)fileLimit) throw new InvalidDataException();
        var table = (long)tableOffset;
        if (table < headerEnd || table > limit - 8) throw new InvalidDataException();
        stream.Position = table;
        if (U64(limit) != 0x544F435354415232UL) throw new InvalidDataException();
        stream.Position = limit;
        if (U64(fileLimit) != 0x454F462D4D41524BUL) throw new InvalidDataException();
        stream.Position = table + 8;

        var allSameGuid = U8(limit) != 0;
        var sharedGuid = allSameGuid ? GuidHex(limit) : null;
        if (U32(limit) > 2) throw new InvalidDataException(); // PSOOrder
        var metaEntries = I32(limit);
        var minEntry = 4 + 8 + 8 + 16 + 36 + 4 + 8 + 2 + (version >= 22 ? 8 : 0);
        if (metaEntries is < 0 or > MaxCount || metaEntries > (limit - stream.Position) / minEntry)
            throw new InvalidDataException();
        var keys = new HashSet<uint>((int)metaEntries);
        var entries = new List<(long Offset, long Size)>(metaEntries);
        for (var i = 0; i < metaEntries; i++)
        {
            var key = U32(limit);
            if (!keys.Add(key)) throw new InvalidDataException();
            var offset = U64(limit);
            var size = U64(limit);
            if (size < 4 || offset < (ulong)headerEnd || offset > tableOffset || size > tableOffset - offset)
                throw new InvalidDataException();
            Skip(limit, 16); // FileGuid
            Skip(limit, 36); // Stats
            var shaders = Count(limit, 20);
            Skip(limit, shaders * 20L);
            Skip(limit, 8); // UsageMask
            Skip(limit, 2); // EngineFlags
            if (version >= 22) Skip(limit, 8); // LastUsedUnixTime
            entries.Add(((long)offset, (long)size));
        }
        if (stream.Position != limit) throw new InvalidDataException();
        entries.Sort((left, right) => left.Offset.CompareTo(right.Offset));
        for (var i = 1; i < entries.Count; i++)
            if (entries[i - 1].Offset + entries[i - 1].Size > entries[i].Offset)
                throw new InvalidDataException();

        foreach (var (offset, size) in entries)
        {
            stream.Position = offset;
            var end = offset + size;
            var type = U32(end);
            if (gears) Skip(end, 4);
            if (type == 2) throw new SelectionError("unsupported"); // RayTracing descriptor is not read by the pinned reader.
            if (type > 2) throw new InvalidDataException();
            if (type == 0)
            {
                Skip(end, 20); // ComputeShader
            }
            else
            {
                Skip(end, 60); // Vertex, Fragment and Geometry shaders
                if (version < 21) Skip(end, 40); // Hull and Domain shaders
                if (version >= 20) Skip(end, 40); // Mesh and Amplification shaders
                var vertices = Count(end, 8);
                Skip(end, vertices * 8L);
                Skip(end, 8 * 7 + 2 * 4); // BlendState: eight FRenderTarget records and two 32-bit booleans
                Skip(end, 8); // DepthBias and SlopeScaleDepthBias
                Skip(end, 2); // FillMode and CullMode
                if (version >= 25) Skip(end, 1); // DepthClipMode
                Skip(end, 4); // bAllowMSAA
                if (version < 27) Skip(end, 4); // bEnableLineAA
                Skip(end, 23); // FDepthStencilStateInitializerRHI
                Skip(end, 8L * (4 + (version >= 23 ? 8 : 4) + 2)); // Render target formats, flags and load/store
                Skip(end, 16); // RenderTargetsActive, MSAASamples, PrimitiveType and DepthStencilFormat
                Skip(end, version >= 23 ? 8 : 4); // DepthStencilFlags
                Skip(end, 4); // Depth/stencil load and store actions
                Skip(end, 2); // SubpassHint and SubpassIndex
                Skip(end, 1); // MultiViewCount
                Skip(end, 4); // bHasFragmentDensityAttachment
                if (version >= 28) Skip(end, 4); // bDepthBounds
            }
            if (stream.Position != end) throw new InvalidDataException();
        }

        return sharedGuid;
    }

    // Check lengths, dictionary capacities and lookup indices before the native-style archive reads.
    private static void ValidateRegistry24(BinaryReader reader, byte[] data, Func<int> count, Action readString)
    {
        var stream = reader.BaseStream;
        void Skip(long bytes)
        {
            if (bytes < 0 || bytes > stream.Length - stream.Position) throw new InvalidDataException();
            stream.Position += bytes;
        }
        void Align() => Skip((16 - stream.Position % 16) % 16);
        if (reader.ReadInt32() != 1) throw new SelectionError("unsupported");
        var names = count();
        if (names == 0) throw new SelectionError("unsupported");
        var nameBytes = reader.ReadInt32();
        Skip(8 + 8L * names);
        var lengths = new int[names];
        for (var i = 0; i < names; i++)
        {
            var header = BinaryPrimitives.ReverseEndianness(reader.ReadUInt16());
            lengths[i] = (header & 32767) * (header >= 32768 ? 2 : 1);
        }
        if (lengths.Sum(length => (long)length) != nameBytes) throw new InvalidDataException();
        Skip(nameBytes);
        long expanded = 0;
        void Name(bool numbered = true)
        {
            var index = reader.ReadUInt32();
            if (numbered && index >= 0x80000000)
            {
                index &= 0x7fffffff;
                if (reader.ReadInt32() < 0) throw new InvalidDataException();
            }
            if (index >= names) throw new InvalidDataException();
            expanded += lengths[index];
            if (expanded > MaxBytes) throw new SelectionError("unsupported");
        }

        // Memory-mapped tag store, text-first order. Only the cooked ANSI layout is verified.
        Align();
        if (reader.ReadUInt32() != 0x12345679) throw new SelectionError("unsupported");
        var sizes = new int[11];
        for (var i = 0; i < sizes.Length; i++) sizes[i] = count();
        if (sizes[4] != 0 || sizes[6] != 0 || sizes[8] != 0 || reader.ReadInt32() != 0)
            throw new SelectionError("unsupported");
        for (var table = 0; table < 4; table++)
        {
            Align();
            var fields = table < 2 ? 1 : 4;
            for (var i = 0; i < sizes[table] * fields; i++) Name(table % 2 == 1);
        }
        Align();
        var offsets = new int[sizes[5]];
        for (var i = 0; i < offsets.Length; i++) offsets[i] = reader.ReadInt32();
        Align();
        var start = (int)stream.Position;
        Skip(sizes[7]);
        var strings = new int[offsets.Length];
        for (var i = 0; i < offsets.Length; i++)
        {
            var end = i + 1 < offsets.Length ? offsets[i + 1] : sizes[7];
            if (offsets[i] < 0 || end <= offsets[i] || end > sizes[7] || data[start + end - 1] != 0)
                throw new InvalidDataException();
            strings[i] = end - offsets[i];
        }
        Align();
        int[] valueCounts = [sizes[5], sizes[6], sizes[0], sizes[1], sizes[2], sizes[3], sizes[4]];
        var pairs = new int[sizes[9] + sizes[10]];
        for (var i = 0; i < pairs.Length; i++)
        {
            if (i == sizes[9]) Align();
            Name(i >= sizes[9]);
            var value = reader.ReadUInt32();
            var type = (int)(value & 7);
            var index = value >> 3;
            if (type == 7 || index >= valueCounts[type]) throw new InvalidDataException();
            pairs[i] = type == 0 ? strings[index] : 0;
        }
        if (sizes[10] == 0) Align(); // Empty numbered pair table still has an aligned start.
        if (reader.ReadUInt32() != 0x87654321) throw new InvalidDataException();

        long totalTags = 0;
        var assets = count();
        for (var i = 0; i < assets; i++)
        {
            for (var k = 0; k < 5; k++) Name();
            var handle = reader.ReadUInt64();
            var first = (uint)handle;
            var tags = (ushort)(handle >> 32);
            totalTags += tags;
            if (totalTags > MaxCount) throw new SelectionError("unsupported");
            var numberless = handle >> 63 != 0;
            if (first + (long)tags > sizes[numberless ? 9 : 10]) throw new InvalidDataException();
            for (var j = 0; j < tags; j++)
            {
                expanded += pairs[first + j + (numberless ? 0 : sizes[9])];
                if (expanded > MaxBytes) throw new SelectionError("unsupported");
            }
            var bundles = count();
            for (var j = 0; j < bundles; j++)
            {
                Name();
                var paths = count();
                for (var k = 0; k < paths; k++)
                {
                    Name();
                    Name();
                    readString();
                }
            }
            Skip(4L * count() + 4);
        }

        var size = reader.ReadInt64();
        if (size < 4 || size > stream.Length - stream.Position) throw new InvalidDataException();
        var sectionEnd = stream.Position + size;
        var nodes = count();
        void Edges(int bits)
        {
            var edges = count();
            for (var k = 0; k < edges; k++)
                if ((uint)reader.ReadInt32() >= nodes) throw new InvalidDataException();
            Skip(4L * ((edges * bits + 31) / 32));
        }
        for (var i = 0; i < nodes; i++)
        {
            var mask = reader.ReadByte();
            if (mask > 15) throw new InvalidDataException();
            for (var bit = 1; bit <= 8; bit *= 2)
                if ((mask & bit) != 0) Name();
            Edges(5);
            Edges(0);
            Edges(3);
            Edges(0);
        }
        if (stream.Position != sectionEnd) throw new InvalidDataException();
        var packages = count();
        for (var i = 0; i < packages; i++)
        {
            Name();
            Skip(28); // Disk size and saved hash
            var hasHash = reader.ReadUInt32();
            if (hasHash > 1) throw new InvalidDataException();
            if (hasHash == 1) Skip(16);
            Skip(32L * count() + 16); // Chunk hashes and version fields
            Skip(20L * count());
            var imports = count();
            for (var k = 0; k < imports; k++) Name();
            readString();
        }
        if (stream.Position != stream.Length) throw new InvalidDataException();
    }

    internal static void Validate(byte[] data, string extension, EGame game = EGame.GAME_UE4_27)
    {
        using var reader = new BinaryReader(new MemoryStream(data));
        var stream = reader.BaseStream;
        int Count()
        {
            var count = reader.ReadInt32();
            if (count is < 0 or > 100_000) throw new InvalidDataException();
            return count;
        }
        void FString()
        {
            var length = reader.ReadInt32();
            if (length == 0) return;
            var bytes = length < 0 ? -2L * length : length;
            if (bytes > stream.Length - stream.Position) throw new InvalidDataException();
            stream.Position += bytes - 1;
            if (reader.ReadByte() != 0 || length < 0 && data[(int)stream.Position - 2] != 0)
                throw new InvalidDataException();
        }

        if (extension == "bin")
        {
            if (data.Length < 20) throw new InvalidDataException();
            using var archive = new FByteArchive("registry", data);
            FAssetRegistryVersion.TrySerializeVersion(archive, out var format);
            if (format == FAssetRegistryVersionType.MemoryMappedTagDataStore && game is EGame.GAME_UE5_8 or EGame.GAME_UE6_0)
            {
                stream.Position = 20;
                ValidateRegistry24(reader, data, Count, FString);
                return;
            }
            if (game != EGame.GAME_UE4_27 || format != FAssetRegistryVersionType.AddedCookedMD5Hash)
                throw new SelectionError("unsupported");
            stream.Position = 20;
            var offset = reader.ReadInt64();
            if (offset < 40 || offset > data.Length - 4) throw new InvalidDataException();
            stream.Position = offset;
            var names = Count();
            var sizes = new long[names];
            for (var i = 0; i < names; i++)
            {
                var start = stream.Position;
                FString();
                sizes[i] = stream.Position - start;
                reader.ReadUInt32();
            }
            if (stream.Position != data.Length) throw new InvalidDataException();
            stream.Position = 28;
            long expandedNames = 0;
            void Name()
            {
                var index = reader.ReadInt32();
                if ((uint)index >= names || reader.ReadInt32() < 0) throw new InvalidDataException();
                expandedNames += sizes[index];
                if (expandedNames > MaxBytes) throw new SelectionError("unsupported");
            }
            var assets = Count();
            for (var i = 0; i < assets; i++)
            {
                for (var k = 0; k < 5; k++) Name();
                var tags = Count();
                for (var k = 0; k < tags; k++)
                {
                    Name();
                    FString();
                }
                var chunks = Count();
                stream.Position += chunks * 4L + 4;
            }
            var nodes = Count();
            for (var i = 0; i < nodes; i++)
            {
                var mask = reader.ReadByte();
                if (mask > 15) throw new InvalidDataException();
                for (var bit = 1; bit <= 8; bit *= 2)
                    if ((mask & bit) != 0) Name();
                var edges = 0;
                for (var k = 0; k < 6; k++) edges += Count();
                for (var k = 0; k < edges; k++)
                    if ((uint)reader.ReadInt32() >= nodes) throw new InvalidDataException();
            }
            var packages = Count();
            for (var i = 0; i < packages; i++)
            {
                Name();
                stream.Position += 24;
                if (reader.ReadInt32() != 0) stream.Position += 16;
            }
            if (stream.Position != offset) throw new InvalidDataException();
            return;
        }
        if (extension == "ini")
        {
            void Pairs()
            {
                var pairs = Count();
                for (var i = 0; i < pairs; i++)
                {
                    FString();
                    FString();
                }
            }
            void FileMap()
            {
                var sections = Count();
                for (var i = 0; i < sections; i++)
                {
                    FString();
                    Pairs();
                    Pairs();
                }
                stream.Position += 12;
                FString();
                FString();
                var objects = Count();
                for (var i = 0; i < objects; i++)
                {
                    FString();
                    Pairs();
                }
            }
            // FConfigCacheIni stores other branches first, then one branch per known INI.
            var other = Count();
            for (var i = 0; i < other + (int)EKnownIniFile.NumKnownFiles; i++)
            {
                if (i < other) FString();
                reader.ReadInt32();
                FileMap();
                var layers = Count();
                for (var k = 0; k < layers; k++)
                {
                    reader.ReadInt32();
                    if (game == EGame.GAME_UE4_27) FString();
                    else
                    {
                        var length = reader.ReadInt32();
                        if (length < 0 || length > stream.Length - stream.Position) throw new InvalidDataException();
                        stream.Position += length;
                    }
                }
                if (game == EGame.GAME_UE4_27) reader.ReadInt32(); // KeyGen
                FileMap();
                FileMap();
                FString();
                FString();
            }
            stream.Position += 9; // Two serialized booleans and EConfigCacheType.
            FString();
            var plugins = Count();
            void Strings()
            {
                var strings = Count();
                for (var i = 0; i < strings; i++) FString();
            }
            for (var i = 0; i < plugins; i++)
            {
                FString();
                Strings();
            }
            if (reader.ReadInt32() != 0) Strings();
            if (stream.Length - stream.Position is not (0 or 4)) throw new InvalidDataException();
            return;
        }

        var metadata = extension == "locmeta";
        var magic = metadata ? "4FEE4CA1684855836C4C46BD70DA507C" : "0E147475674A03FC4A15909DC3377F1B";
        var header = reader.ReadBytes(16).AsSpan().SequenceEqual(Convert.FromHexString(magic));
        if (!header) stream.Position = 0;
        var version = header ? reader.ReadByte() : 0;
        if (metadata)
        {
            if (version > 2) throw new SelectionError("unsupported");
            FString();
            FString();
            if (version >= 1)
            {
                var cultures = Count();
                for (var i = 0; i < cultures; i++) FString();
            }
            if (version >= 2 && reader.ReadInt32() is not (0 or 1)) throw new InvalidDataException();
        }
        else
        {
            if (version > 3) throw new SelectionError("unsupported");
            int[] sizes = [];
            long expanded = 0;
            var table = version >= 1 ? reader.ReadInt64() : -1;
            if (table != -1)
            {
                var resume = stream.Position;
                if (table < resume || table >= stream.Length) throw new InvalidDataException();
                stream.Position = table;
                sizes = new int[Count()];
                for (var i = 0; i < sizes.Length; i++)
                {
                    var before = stream.Position;
                    FString();
                    sizes[i] = (int)(stream.Position - before);
                    if (version >= 2) reader.ReadInt32();
                }
                if (stream.Position != stream.Length) throw new InvalidDataException();
                stream.Position = resume;
            }
            if (version >= 2) reader.ReadInt32();
            var namespaces = Count();
            for (var i = 0; i < namespaces; i++)
            {
                if (version >= 2) reader.ReadUInt32();
                FString();
                var keys = Count();
                for (var j = 0; j < keys; j++)
                {
                    if (version >= 2) reader.ReadUInt32();
                    FString();
                    reader.ReadUInt32();
                    if (version == 0) FString();
                    else
                    {
                        var index = reader.ReadInt32();
                        if ((uint)index >= sizes.Length) throw new InvalidDataException();
                        expanded += sizes[index];
                        if (expanded > MaxBytes) throw new SelectionError("unsupported");
                    }
                }
            }
            if (table != -1)
            {
                if (stream.Position != table) throw new InvalidDataException();
                return;
            }
        }
        if (stream.Position != stream.Length) throw new InvalidDataException();
    }
}
