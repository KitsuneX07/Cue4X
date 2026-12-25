using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.UE4.AssetRegistry;
using CUE4Parse.UE4.BinaryConfig;
using CUE4Parse.UE4.BinaryConfig.Objects;
using CUE4Parse.UE4.IO.Objects;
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

    private static bool BinaryConfig(GameFile file) =>
        file.Extension.Equals("ini", StringComparison.OrdinalIgnoreCase) &&
        file.Name.Contains("BinaryConfig", StringComparison.OrdinalIgnoreCase);

    private static bool Lua(GameFile file) =>
        file.Extension.ToLowerInvariant() is "lua" or "luac";

    private static bool LuaBytecode(ReadOnlySpan<byte> data) =>
        data.StartsWith("\x1bLua"u8) || data.StartsWith("\x1bLJ"u8);

    public static Inspection Open(GameFile file)
    {
        if (!BinaryConfig(file) && file.Extension.ToLowerInvariant() is "txt" or "ini" or "csv" or "yaml" or "yml" or "xml" or "lua" or "luac")
        {
            var data = Read(file);
            if (Lua(file) && LuaBytecode(data)) throw new SelectionError("unsupported");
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
        var registry = new FAssetRegistryState(reader);
        return JsonSerializer.SerializeToDocument(new
        {
            version = (int)FAssetRegistryVersionType.AddedCookedMD5Hash,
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
        if (BinaryConfig(file) || (extension == "bin" && file.Name.Contains("AssetRegistry", StringComparison.OrdinalIgnoreCase)))
        {
            if (file.Size is < 0 or > MaxBytes) throw new SelectionError("unsupported");
            using var source = file.CreateReader();
            if (source.Game != EGame.GAME_UE4_27) throw new SelectionError("unsupported");
            var bytes = source.ReadBytes(checked((int)file.Size));
            using var reader = new FByteArchive(file.Name, bytes, source.Versions);
            Validate(bytes, extension);
            if (extension == "bin") return Registry(reader);
            var cache = new FConfigCacheIni(reader);
            if (reader.Length - reader.Position is not (0 or 4) || !Enum.IsDefined(cache.Type))
                throw new InvalidDataException();
            return JsonDocument.Parse(Newtonsoft.Json.JsonConvert.SerializeObject(cache));
        }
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

    // Check lengths, dictionary capacities and lookup indices before the native-style archive reads.
    private static void Validate(byte[] data, string extension)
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
            if (format != FAssetRegistryVersionType.AddedCookedMD5Hash)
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
                    FString();
                }
                reader.ReadInt32();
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
