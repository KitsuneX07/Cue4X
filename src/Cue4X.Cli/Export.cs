using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Export
{
    internal static T[] Bounded<T>(IEnumerable<T> selection)
    {
        var items = selection.Take(101).ToArray();
        if (items.Length > 100) throw new SelectionError("invalid_argument");
        return items;
    }

    internal sealed record Result(Artifact[]? Items = null, string? Error = null, int? Unavailable = null, MountChange? MountChange = null, string? Hint = null);

    internal sealed record Query(string[] Ids, string Directory, bool Overwrite, string Format, int? Quality,
        string? Folder = null, bool Batch = false, bool Flat = false, string? Lod = null, string? Mip = null, bool Sockets = false, string? Nanite = null, bool Morphs = false, string? StreamingLevel = null, string? AudioFormat = null, bool Materials = false, int? MediaIndex = null, bool Strict = false, string? Manifest = null)
    {
        public Result Run(LocalProfile profile, GameMount mount, Func<ResourceIndex> index,
            CancellationToken token = default, Action<int>? progress = null)
        {
            try
            {
                if (MediaIndex != null && (MediaIndex < 0 || Format != "media" || Ids.Length != 1 || Folder != null || !Flat && Batch))
                    return new(Error: "invalid_argument");
                if (mount.Info.Partial && (Strict || mount.Info.Mounted + mount.Info.LooseFiles == 0)) return new(Error: "mount_failed", Unavailable: mount.Info.Unavailable);
                if (!Path.IsPathFullyQualified(Directory) || LocalProfile.Resolve(Directory, Environment.CurrentDirectory, "output") != Directory) return new(Error: "invalid_argument");
                profile.CheckDestination(Directory);
                profile.CheckDestination(AppContext.BaseDirectory);
                if (Format == "wav") profile.CheckDestination(Path.Combine(UserStorage.Temp, "decode"));
                var resources = index();
                var values = Ids;
                var scanFailures = new Dictionary<string, SelectionError>();
                if (Folder != null)
                {
                    if (Folder.Length < 66 || Folder[64] != ':' || !ResourceId.ValidVersion(Folder[..64]))
                        return new(Error: "invalid_argument");
                    if (Folder[..64] != resources.Version) return new(Error: "stale_id", MountChange: new(Folder[..64], resources.Version));
                    var prefix = Folder[65..] + "/";
                    if (!ResourceId.ValidPath(Folder[65..]) || Format == "media")
                        return new(Error: "invalid_argument");
                    if (resources.Conflicts.Any(c => c.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                        return new(Error: "ambiguous_source");
                    var inputs = Bounded(resources.Entries.Where(e => e.Id.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                        && (Format == "raw" || e.Id.IsPackage)).Select(e => e.Id));
                    var selected = new List<string>();
                    foreach (var input in inputs)
                    {
                        token.ThrowIfCancellationRequested();
                        if (Format is "embedded" or "raw" or "json" or "metadata")
                        {
                            selected.Add(input.ToString());
                            continue;
                        }
                        try
                        {
                            selected.AddRange(Bounded(AssetExport.MatchingObjects(mount, resources, [input], Format,
                                Mip, Lod, Nanite, Morphs, Materials, token)));
                        }
                        catch (SelectionError error) when (!Strict && error.Code != "invalid_argument")
                        {
                            var package = input.ToString();
                            scanFailures.Add(package, error);
                            selected.Add(package);
                        }
                        if (selected.Count > 100) return new(Error: "invalid_argument");
                    }
                    values = selected.ToArray();
                }
                if (values.Length == 0) return new(Error: "not_found");
                if (Manifest != null)
                {
                    if (!Path.IsPathFullyQualified(Manifest) || Manifest != LocalProfile.Resolve(Manifest, Environment.CurrentDirectory, "manifest"))
                        return new(Error: "invalid_argument");
                    profile.CheckDestination(Path.GetDirectoryName(Manifest)!);
                    if (Directory.Equals(Manifest, StringComparison.OrdinalIgnoreCase) ||
                        Directory.StartsWith(Manifest + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        return new(Error: "invalid_argument", Hint: $"Choose a manifest file outside the directory chain of {Directory}.");
                    if (File.Exists(Manifest) && !Overwrite)
                        return new(Error: "output_exists", Hint: $"Choose a new --manifest path or use --overwrite for {Manifest}.");
                    AssetExport.CheckManifest(Manifest, Overwrite);
                }
                if (values.Length > (Folder != null ? 100 : Batch && !Flat ? BatchInput.MaxItems : 20)) return new(Error: "invalid_argument");
                var destinations = new Dictionary<string, string>(StringComparer.Ordinal);
                var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var sharedRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var isolated = Batch && !Flat && !Strict;
                if (Batch && !Flat)
                {
                    foreach (var value in values.Distinct(StringComparer.Ordinal))
                    {
                        token.ThrowIfCancellationRequested();
                        var resource = ResourceId.Parse(value);
                        if (resource.Path.Contains(':'))
                            return new(Error: "invalid_argument", Hint: $"Invalid mounted path for {value}. Select an ID without a drive or stream separator.");
                        var destination = Path.Combine(Directory, resource.Path.Replace('/', Path.DirectorySeparatorChar));
                        if (resource.Slot is int slot)
                            destination = Path.Combine(destination, slot.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        profile.CheckDestination(destination);
                        if (!owners.TryAdd(destination, value))
                            return new(Error: "invalid_argument", Hint: $"IDs {owners[destination]} and {value} share {destination}. Split them across output roots.");
                        destinations.Add(value, destination);
                    }
                    foreach (var (value, destination) in destinations)
                    {
                        var resource = ResourceId.Parse(value);
                        for (var parent = Path.GetDirectoryName(destination); parent != null && parent != Directory; parent = Path.GetDirectoryName(parent))
                        {
                            if (!owners.TryGetValue(parent, out var otherId)) continue;
                            var other = destinations[otherId];
                            var sibling = ResourceId.Parse(otherId);
                            if (!resource.IsPackage || resource.Path != sibling.Path || resource.Version != sibling.Version ||
                                resource.Slot.HasValue == sibling.Slot.HasValue || File.Exists(destination) || File.Exists(other))
                                return new(Error: "invalid_argument", Hint: $"IDs {otherId} and {value} overlap at {other}. Split them across output roots.");
                            sharedRoots.Add(resource.Slot.HasValue ? other : destination);
                        }
                        // Existing descendants may contain links or alias a generated companion.
                        if (System.IO.Directory.Exists(destination) && System.IO.Directory.EnumerateFileSystemEntries(destination)
                            .Any(entry => (File.GetAttributes(entry) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0))
                            isolated = false;
                    }
                }
                var receipts = new List<Artifact>();
                // Shared output trees need a complete planning pass before any publication.
                var replay = values.Length > 100 && (!isolated || Manifest != null);
                for (var pass = replay ? 0 : 1; pass <= 1; pass++)
                {
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    var batch = new AssetExport.Batch();
                    if (Manifest != null)
                    {
                        batch.ReserveDirectory(Manifest);
                        foreach (var path in destinations.Values)
                            if (path.Equals(Manifest, StringComparison.OrdinalIgnoreCase) ||
                                path.StartsWith(Manifest + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                                return new(Error: "invalid_argument", Hint: $"Move --manifest away from {path}.");
                    }
                    foreach (var destination in destinations.Values)
                        if (sharedRoots.Contains(Path.GetDirectoryName(destination)!))
                            batch.ReserveDirectory(destination);
                    foreach (var group in values.Chunk(100))
                    {
                        if (token.IsCancellationRequested && receipts.Count > 0) break;
                        var plans = new List<Func<Artifact>>();
                        foreach (var value in group)
                        {
                            if (receipts.Count == 0) token.ThrowIfCancellationRequested();
                            try
                            {
                                if (scanFailures.TryGetValue(value, out var failure)) throw failure;
                                if (!seen.Add(value))
                                {
                                    if (Strict || Flat || !Batch)
                                        return new(Error: "invalid_argument", Hint: $"Remove duplicate ID {value} targeting {destinations.GetValueOrDefault(value, Directory)}.");
                                    plans.Add(() => new(value, false, Code: "invalid_argument",
                                        Hint: $"Remove duplicate ID {value} targeting {destinations.GetValueOrDefault(value, Directory)}."));
                                    continue;
                                }
                                var destination = destinations.GetValueOrDefault(value, Directory);
                                if (Batch && !Flat && Format == "raw" && !ResourceId.Parse(value).IsPackage)
                                    destination = Path.GetDirectoryName(destination)!;
                                Func<Artifact> Plan() => AssetExport.Plan(profile, mount, resources, [value], destination, Overwrite, Format, Quality, token, batch, Lod, Mip, Sockets, Nanite, Morphs, StreamingLevel, AudioFormat, Materials, MediaIndex).Single();
                                if (Manifest == null && isolated && !sharedRoots.Contains(destination) && !sharedRoots.Contains(Path.GetDirectoryName(destination)!))
                                {
                                    resources.Resolve(value);
                                    plans.Add(() =>
                                    {
                                        try
                                        {
                                            var publish = Plan();
                                            return publish();
                                        }
                                        catch (SelectionError error) { return new(value, false, Code: error.Code, MountChange: error.MountChange); }
                                        catch (OperationCanceledException) { return new(value, false, Code: "canceled"); }
                                        catch (Exception) { return new(value, false, Code: "decode_failed"); }
                                    });
                                }
                                else plans.Add(Plan());
                            }
                            catch (SelectionError error)
                            {
                                if (error.Code == "invalid_argument" && error.Sources.Count == 0)
                                    return new(Error: error.Code, Hint: $"Check ID {value}, options and destination {destinations.GetValueOrDefault(value, Directory)}. Use a fresh valid output path.");
                                if (error.Code == "invalid_argument" || Strict) throw;
                                plans.Add(() => new(value, false, Code: error.Code, MountChange: error.MountChange));
                            }
                            catch (InvalidSetting) { throw; }
                            catch (Exception) when (!token.IsCancellationRequested)
                            {
                                if (Strict) return new(Error: "decode_failed");
                                plans.Add(() => new(value, false, Code: "decode_failed"));
                            }
                        }
                        if (Manifest != null && batch.FileBlockingManifest(Manifest) is { } file)
                            return new(Error: "invalid_argument", Hint: $"Move --manifest outside the planned file {file}.");
                        if (pass == 0) continue;
                        foreach (var publish in plans)
                        {
                            if (token.IsCancellationRequested) break;
                            receipts.Add(publish());
                            progress?.Invoke(receipts.Count);
                        }
                    }
                }
                if (Manifest != null)
                {
                    var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
                    var lines = values.Select((id, i) => JsonSerializer.Serialize(ConversionError.Receipt(
                        i < receipts.Count ? receipts[i] : new Artifact(id, false, Code: "canceled"), Format), options));
                    try { AssetExport.WriteManifest(profile, Manifest, Overwrite, lines); }
                    catch (Exception) when (receipts.Count > 0)
                    {
                        return new(receipts.ToArray(), Error: "io_error", Unavailable: mount.Info.Partial ? mount.Info.Unavailable : null, Hint: $"Could not publish {Manifest}. Check permissions and reconcile the returned receipts.");
                    }
                }
                if (receipts.Count == 0 && token.IsCancellationRequested && progress == null)
                    return new(Error: "canceled");
                return new(receipts.ToArray(), Unavailable: mount.Info.Partial ? mount.Info.Unavailable : null);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return new(Error: "canceled"); }
            catch (SelectionError error)
            {
                var hint = error.Code == "invalid_argument" && error.Sources.Count == 3
                    ? $"IDs {error.Sources[0]} and {error.Sources[1]} target {error.Sources[2]}. Use --ids-file to preserve directories or separate output roots."
                    : null;
                return new(Error: error.Code, MountChange: error.MountChange, Hint: hint);
            }
            catch (PathTooLongException) { return new(Error: "io_error", Hint: "Path too long. Shorten --output or --manifest."); }
            catch (InvalidSetting) { return new(Error: "invalid_argument"); }
            catch (Exception) { return new(Error: "io_error"); }
        }
    }

    private static readonly string[] Formats = ["heightmap", "weightmap", "media", "embedded", "raw", "gif", "png", "jpeg", "webp", "tga", "hdr", "audio", "wav", "glb", "psk", "pskx", "uemodel", "usda", "abc", "psa", "ueanim", "uepose", "material", "material-png", "cpp", "json", "metadata"];

    private static Dictionary<string, string[]> ObjectFormats()
    {
        string[] types = ["SoundWave", "PaperFlipbook", "PaperSprite", "Texture2D", "Texture2DArray", "TextureCube",
            "MaterialInstanceConstant", "Landscape", "LandscapeStreamingProxy", "LandscapeComponent", "GroomAsset",
            "PoseAsset", "AnimSequence", "AnimMontage", "AnimComposite", "SkeletalMesh", "StaticMesh", "Skeleton",
            "World", "BlueprintGeneratedClass", "Material", "GeometryCollection", "SplineMeshComponent"];
        return types.ToDictionary(type => type, type => Formats.Where(format =>
            format != "cpp" && AssetExport.Matches(type == "SplineMeshComponent" ? "StaticMesh" : type, format)).ToArray());
    }

    public static Command Create()
    {
        var ids = new Argument<string[]>("id") { Arity = new ArgumentArity(0, 20), Description = "1–20 package or file IDs from search for raw, package IDs for metadata, package or object IDs for embedded, cpp or JSON, standalone document IDs for JSON, object IDs from inspect for meshes, textures or audio, or standalone audio or image file IDs from search." };
        var format = new Option<string>("--format") { Required = true, Description = "media (AFS2 AWB or ACB with embedded or directory-matched sibling AWB as plaintext ADX, plaintext FMOD BANK/FSB5 PCM16 as headerless .pcm, unsigned PCM8 and signed PCM32 as native-depth .wav, full-block GCADPCM (1, 2, 6 or 8 channels) with DSP coefficients, IMA ADPCM and FADPCM as PCM16 .wav, single-stream Layer III as .mp3, Vorbis as .ogg or standalone Wwise BNK/PCK indexed bytes as .wem, no event resolution), embedded (original HDA, SWF, SvgAsset SVG or Wwise payloads, UTF-8 Lua from the LuaScript Code text field, or VerseDigest ReadableCode bytes when valid UTF-8, from a package or object; no decoding, execution or decompilation), material (MaterialInstanceConstant global scalar/vector/texture/static switch overrides through instance parents), material-png (also referenced Texture2D PNGs), uepose (additive PoseAsset), abc (GroomAsset strands and guides), psa, ueanim or usda (AnimSequence, AnimMontage or AnimComposite, no --lod, with raw or UE-compressed tracks and Skeleton), pskx (Skeleton or StaticMesh), psk (SkeletalMesh up to 65536 vertices), uemodel (Skeleton or either mesh), usda (also Material or MaterialInstanceConstant preview with Texture2D PNGs, World persistent level with StaticMeshActor roots or Landscape proxies or BlueprintGeneratedClass with static mesh default root, no --lod), glb or usda (StaticMesh or SkeletalMesh), explicit SplineMeshComponent (glb, pskx, uemodel or usda with conventional LODs only), GeometryCollection (conventional LOD 0), Landscape proxies and LandscapeComponent (heightmap for 16-bit PNG, weightmap for allocated layer PNGs, glb, usda, pskx or uemodel), cpp (Blueprint class pseudocode from package or class object, never executed), metadata (legacy or IoStore package summary, imports and exports as JSON), json (package or object properties including UE structs in original coordinates and units, tables, explicit standalone JSON, locres, locmeta, AssetRegistry.bin (UE4.27 v6 or UE5.8/UE6.0 cooked v24), BinaryConfig.ini (ten branches), GlobalShaderCache.bin (header only, declared resource count), stinfo, ushaderbytecode, ushadercode, upipelinecache, GameFeatureVersePaths.bin (Verse path lookup) or udic (Oodle dictionary header) IDs), raw (mounted files with available package companions), hdr (Radiance RGBE for floating-point texture objects), png or webp for PaperSprite, animated png (APNG), webp or gif for PaperFlipbook, png, jpeg (.jpg, drops alpha), webp (100 lossless), tga (32-bit RLE) for PNG/JPG/JPEG/BMP/SVG file IDs (no --mip), Texture2D, Texture2DArray or TextureCube, audio (original .audio payload), wav (PCM16 WAV). Mono/stereo SoundWave or standalone tracks. PCM16 WAV, Ogg Vorbis, WEM, BINKA, OPUS, FLAC, AT9, XVAG via vgmstream, RADA via radadec and built-in HCA/ADX." };
        var mip = new Option<string>("--mip") { Description = "Texture2D, Texture2DArray (all slices), TextureCube (panorama). Stored mip index or all available levels in order, default first available. Virtual Texture2D and UDIM require modern single-layer complete tiles matching mip dimensions (no partial tails)." };
        var materials = new Option<bool>("--materials") { Description = "Bind external USDA preview materials and PNG textures for static and skeletal meshes and static meshes in World and BlueprintGeneratedClass scenes including component overrides." };
        var morphs = new Option<bool>("--morph-targets") { Description = "Require skeletal mesh morph deltas on each selected LOD (glb, psk, uemodel, usda)." };
        var sockets = new Option<bool>("--sockets") { Description = "Include available mesh sockets in PSK, PSKX, USDA or skinned UEModel, or Skeleton sockets in PSKX or UEModel." };
        var nanite = new Option<string>("--nanite") { Description = "Static mesh geometry: only (no --lod), none (normal), first or last (both). --lod selects normal levels." };
        var audioFormat = new Option<string>("--audio-format") { Description = "Exact audioFormats key from inspect on a multi-format SoundWave object." };
        var streaming = new Option<string>("--streaming-level") { Description = "Export only one direct LevelStreamingAlwaysLoaded instance by object ID from inspect on the World package (USDA, default persistent level)." };
        var lod = new Option<string>("--lod") { Description = "Mesh source index (0-based) or all, default highest available. One file per LOD, use --materials for USDA dependencies." };
        var mediaIndex = new Option<int?>("--media-index") { Description = "One positional Wwise BNK/PCK file ID with --format media. Use the zero-based inspect index of the confirmed media row. Omit for all media." };
        var quality = new Option<int?>("--quality") { Description = "JPEG or WebP only, 1–100 (default 100). JPEG is lossy. WebP below 100 is lossy and preserves alpha." };
        var output = new Option<string>("--output") { Required = true, Description = "Destination directory relative to caller or absolute." };
        var overwrite = new Option<bool>("--overwrite") { Arity = ArgumentArity.Zero, Description = "Replace each existing file atomically." };
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var command = new CliCommand("export", "Write JSON properties, raw files, texture images, meshes, PoseAsset (UEPOSE), AnimSequence, AnimMontage or AnimComposite (PSA, UEANIM or USDA) or single audio tracks.",
            "cue4x export 'obj:<version>:Fixture/Content/Shield.uasset#1' --format png --output ./out",
            new Func<object>(() => new
            {
                required = new[] { "partial" },
                summary = new
                {
                    when = "--summary with published --manifest. Otherwise items is required. All failed: one stderr diagnostic for the first error and summary on stdout.",
                    succeeded = "integer", failed = "integer", errors = "counts by code", bytes = "integer across published members",
                    manifest = "absolute path", partial = "boolean", unavailable = "optional inaccessible source count"
                },
                when = "Synchronous only. For --async follow submission then schema jobs result result.modes.export.",
                modes = new
                {
                    package = new { formats = new[] { "metadata", "json", "raw", "embedded", "cpp" } },
                    file = new { formats = new[] { "raw", "json", "media", "audio", "wav", "png", "jpeg", "webp", "tga" }, when = "Check --format description for supported file types. No --mip." },
                    @object = new { formats = ObjectFormats(), common = new[] { "json", "embedded" }, explicitOnly = "SplineMeshComponent", cpp = "UClass objects" },
                    selection = new { exactlyOne = new[] { "id", "--ids-file", "--folder" }, folder = "Excludes media", asyncConflict = "--no-daemon", destination = "--output outside the data root", batch = "1-20 positional IDs, 1-10000 IDs from --ids-file or 100 folder results" },
                    receipt = new { success = new[] { "id", "written", "path", "bytes" }, failure = new[] { "id", "written", "code", "message", "hint" },
                        artifacts = "Optional even on failure when members were published. Each requires role, path and bytes. Other fields depend on role." }
                },
                constraints = new Dictionary<string, string>
                {
                    ["--manifest"] = "Optional ordered JSONL receipt file outside game data. Use --overwrite to replace.",
                    ["--audio-format"] = "One positional SoundWave, audio or wav. Copy an audioFormats key from inspect.",
                    ["--streaming-level"] = "One positional World, usda, direct streaming object ID",
                    ["--media-index"] = mediaIndex.Description!,
                    ["--quality"] = "jpeg or webp", ["--mip"] = "Texture object, png jpeg webp tga hdr",
                    ["--lod"] = "Mesh glb psk pskx uemodel usda. Conflicts with --nanite=only.",
                    ["--nanite"] = "StaticMesh glb pskx uemodel usda. Excludes --morph-targets.",
                    ["--morph-targets"] = "SkeletalMesh glb psk uemodel usda",
                    ["--sockets"] = "StaticMesh or SkeletalMesh psk pskx uemodel usda, Skeleton pskx uemodel", ["--materials"] = "usda scenes and meshes"
                },
                structValues = Inspect.StructValues,
                failure = ConversionError.BatchFailure,
                unavailable = "Optional count of inaccessible sources. Newer versions may be missing.",
                partial = "boolean", items = new[] { new { id = "package, object or file ID", written = "boolean", streamingLevel = "selected direct streaming object ID only on successful sublevel export", path = "absolute path on success", bytes = "integer on success", artifacts = new[] { new { mediaId = "decimal string", source = "allocated Landscape layer object path or bank or package table or fsb/pcm8 or fsb/pcm16 or fsb/pcm32 or fsb/gcadpcm or fsb/imaadpcm or fsb/fadpcm or fsb/mpeg or fsb/vorbis or awb/adx or acb/adx", offset = "absolute byte offset", folder = "package folder ID", mip = "stored mip index", slice = "array layer index", owner = "embedded object or media file ID", index = "zero-based segment, embedded file or bank row", role = "primary with source layer path then weightmap with source layer paths for weightmap, primary then sequence (_SEQ1 onward) for segmented PSA and UEANIM, primary then media for banks, primary then mip, slice or panorama for images, primary then embedded for embedded, primary then GeometryCollection (glb, usda, pskx, uemodel, LOD 0) or Landscape proxy or LandscapeComponent geometry (glb, usda, pskx, uemodel), mesh for World or BlueprintGeneratedClass USDA, lod or nanite for meshes, companion for raw or material and texture for --materials, or texture for material-png or USDA materials", path = "absolute path", bytes = "integer" } }, code = "failure only", message = "failure summary", hint = "recovery for this code", stage = "known failure stage only", mountChange = ConversionError.VersionFields } } }))
        {
            Conversions = Formats,
            Errors = ["invalid_argument", "stale_id", "not_found", "ambiguous_source", "profile_required", "mount_failed",
                "mapping_required", "missing_skeleton", "codec_unavailable", "vgmstream_missing", "radadec_missing", "decoder_timeout", "unsupported", "decode_failed", "io_error", "output_exists", "daemon_unavailable", "partial"],
            Cost = "1–20 positional IDs or up to 10000 IDs from file. Folder conversions scan up to 100 packages in mounted order and select matching object IDs in slot order. Default synchronous.",
            Recovery = "Check code and hint on stderr and failed items. Check info for mount_failed. Retry failed IDs only."
        };
        var folder = new Option<string>("--folder") { Description = "VERSION:mounted/path, recursive raw, embedded, json, metadata or matching package objects except media. Narrow to 100 packages and 100 results. Use a fresh output directory." };
        var strict = new Option<bool>("--strict") { Arity = ArgumentArity.Zero, Description = "Require complete mounts and valid selections before writing. Runtime failures may leave published files." };
        command.Add(strict);
        var manifest = new Option<string>("--ids-file") { Description = "UTF-8 file with 1–10000 exact IDs, one per line (4 MiB). Standalone raw files mirror mounted paths." };
        var background = new Option<bool>("--async") { Arity = ArgumentArity.Zero, Description = "Queue export and page receipts with jobs result." };
        command.Add(folder);
        command.Add(manifest);
        command.Add(background);
        command.Add(ids);
        command.Add(format);
        command.Add(sockets);
        command.Add(materials);
        command.Add(morphs);
        command.Add(nanite);
        command.Add(streaming);
        command.Add(audioFormat);
        command.Add(lod);
        command.Add(mip);
        command.Add(mediaIndex);
        command.Add(quality);
        var report = new Option<string>("--manifest") { Description = "Write ordered JSONL receipts outside game data. Existing files require --overwrite." };
        var summary = new Option<bool>("--summary") { Arity = ArgumentArity.Zero, Description = "With --manifest return counts, errors by code, published bytes, path and coverage. Synchronous only. Manifest publication failure returns receipts." };
        command.Add(summary);
        command.Add(report);
        command.Add(output);
        command.Add(overwrite);
        command.Add(profile);
        command.Add(independent);
        command.SetAction((p, cancellation) => Task.FromResult(Profiles.Execute(() =>
        {
            var target = p.GetValue(format);
            if (target == null || !Formats.Contains(target)) return Output.Invalid("Use --format heightmap, weightmap, media, embedded, raw, gif, png, jpeg, webp, tga, hdr, audio, wav, glb, psk, pskx, uemodel, usda, abc, psa, ueanim, uepose, material, material-png, cpp, json or metadata.");
            var mipSelection = p.GetValue(mip);
            if (!AssetExport.ValidMip(target!, mipSelection))
                return Output.Invalid("Use --mip INDEX or all with png, jpeg, webp, tga or hdr.");
            if (p.GetValue(morphs) && p.GetValue(nanite) != null)
                return Output.Invalid("--morph-targets conflicts with --nanite. Omit one of them.");
            if (p.GetValue(morphs) && target is not ("psk" or "glb" or "uemodel" or "usda"))
                return Output.Invalid("Use --morph-targets with glb, psk, uemodel or usda without --nanite.");
            var includeSockets = p.GetValue(sockets);
            if (includeSockets && target is not ("psk" or "pskx" or "uemodel" or "usda"))
                return Output.Invalid("Use --sockets with psk, pskx, uemodel or usda.");
            var geometry = p.GetValue(nanite);
            if (geometry == "only" && p.GetValue(lod) != null)
                return Output.Invalid("--nanite only conflicts with --lod. Omit --lod to use Nanite geometry.");
            if (geometry != null && (geometry is not ("only" or "none" or "first" or "last") ||
                target is not ("glb" or "pskx" or "uemodel" or "usda")))
                return Output.Invalid("Use --nanite only, none, first or last with a static mesh format. Omit --lod with only.");
            if (p.GetValue(streaming) != null && target != "usda")
                return Output.Invalid("Use --streaming-level with --format usda.");
            var meshLod = p.GetValue(lod);
            if (meshLod != null && (target is not ("glb" or "psk" or "pskx" or "uemodel" or "usda") ||
                meshLod != "all" && !uint.TryParse(meshLod, System.Globalization.NumberStyles.None, null, out _)))
                return Output.Invalid("Use --lod INDEX or all with a mesh format.");
            var level = p.GetValue(quality);
            if (level.HasValue && (target is not ("jpeg" or "webp") || level is < 1 or > 100))
                return Output.Invalid("Use --quality 1–100 only with jpeg or webp.");
            var values = p.GetValue(ids) ?? [];
            if (p.GetValue(streaming) != null && values.Length != 1)
                return Output.Invalid("Select one World ID with --streaming-level.");
            var scope = p.GetValue(folder);
            var file = p.GetValue(manifest);
            if (p.GetValue(summary) && (p.GetValue(report) == null || p.GetValue(background)))
                return Output.Invalid("Use --summary with --manifest on a synchronous export.");
            var selections = (values.Length > 0 ? 1 : 0) + (scope != null ? 1 : 0) + (file != null ? 1 : 0);
            if (selections == 0)
                return Output.Invalid("Supply an ID, --folder or --ids-file.",
                    "Example: cue4x export <id> --format <format> --output <dir>.", "id");
            if (selections > 1)
                return Output.Invalid("Choose exactly one of positional IDs, --folder or --ids-file.");
            if (p.GetValue(background) && p.GetValue(independent))
                return Output.Invalid("--async conflicts with --no-daemon. Omit one of them.");
            var row = p.GetValue(mediaIndex);
            if (row != null && (row < 0 || target != "media" || values.Length != 1 || file != null || scope != null))
                return Output.Invalid("Use --media-index with one positional Wwise BNK/PCK file ID and --format media. Copy a nonnegative media row index from inspect.");
            if (file != null)
            {
                if (BatchInput.Read(file) is not { } input)
                    return Output.Invalid("Invalid --ids-file: supply 1–10000 UTF-8 IDs, one per line, up to 4 MiB.",
                        "Write 1–10000 UTF-8 IDs to a file, then run cue4x export --ids-file <file> --format <format> --output <dir>.", "--ids-file");
                values = input;
            }
            try
            {
                if (p.GetValue(audioFormat) != null && file != null)
                    return Output.Invalid("--audio-format conflicts with --ids-file. Pass one SoundWave object directly.");
                if (p.GetValue(audioFormat) is { } key && (string.IsNullOrWhiteSpace(key) || values.Length != 1 ||
                    target is not ("audio" or "wav") || ResourceId.Parse(values[0]).Slot == null))
                    return Output.Invalid("Use --audio-format with one SoundWave object and --format audio or wav.");
                if (p.GetValue(streaming) is { } selector && ResourceId.Parse(selector).Slot == null)
                    return Output.Invalid("Pass a streaming object ID from inspect.");
                foreach (var value in values)
                {
                    var id = ResourceId.Parse(value);
                    var valid = target switch
                    {
                        "media" => !id.IsPackage,
                        "json" => true,
                        "embedded" or "cpp" => id.IsPackage,
                        "metadata" => id.IsPackage && id.Slot == null,
                        "raw" => id.Slot == null,
                        "hdr" => id.Slot != null,
                        "png" or "jpeg" or "webp" or "tga" => id.Slot != null || id.IsImageFile && mipSelection == null,
                        "heightmap" or "weightmap" or "gif" or "glb" or "psk" or "pskx" or "uemodel" or "usda" or "abc" or "psa" or "ueanim" or "uepose" or "material" or "material-png" => id.Slot != null,
                        _ => !id.IsPackage || id.Slot != null
                    };
                    if (!valid && mipSelection != null && id.IsImageFile && target is ("png" or "jpeg" or "webp" or "tga"))
                        return Output.Invalid("--mip requires a texture object. Omit --mip for an image file.");
                    if (!valid)
                        return Output.Invalid("Pass file IDs for media, package/file IDs for raw, package IDs for metadata, package/object IDs for embedded, cpp or JSON, JSON/LOCRES/LOCMETA/shader, pipeline-cache, Verse path lookup or Oodle dictionary metadata file IDs for JSON, PNG/JPG/JPEG/BMP/SVG file IDs for raster output without --mip, object IDs for textures, materials and meshes or object/file IDs for audio.");
                }
            }
            catch (SelectionError) { return Output.Invalid("Pass valid resource IDs."); }
            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            if (string.IsNullOrWhiteSpace(selection))
                return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile or set CUE4X_PROFILE.");
            string directory;
            string? reportPath = null;
            try
            {
                directory = LocalProfile.Resolve(p.GetValue(output)!, Environment.CurrentDirectory, "output");
                if (p.GetValue(report) is { } path) reportPath = LocalProfile.Resolve(path, Environment.CurrentDirectory, "manifest");
            }
            catch (InvalidSetting) { return Output.Invalid("Invalid output path."); }
            if (scope != null && target == "media")
                return Output.Invalid("--folder conflicts with --format media. Select media banks by file ID.");
            if (scope != null && (scope.Length < 66 || scope[64] != ':' || !ResourceId.ValidVersion(scope[..64]) ||
                !ResourceId.ValidPath(scope[65..])))
                return Output.Invalid("Use --folder VERSION:mounted/path.");
            var settings = Profiles.Read(selection);
            try
            {
                var query = new Query(values, directory, p.GetValue(overwrite), target, level, scope, file != null || scope != null || p.GetValue(background), file == null && scope == null, meshLod, mipSelection, includeSockets, geometry, p.GetValue(morphs), p.GetValue(streaming), p.GetValue(audioFormat), p.GetValue(materials), row, p.GetValue(strict), reportPath);
                if (p.GetValue(background))
                    return Jobs.Call(() => Daemon.Jobs("submit", cancellation, selection: selection, export: query));
                var result = Daemon.Query(selection, settings, p.GetValue(independent), null, cancellation, export: query).Export!;
                if (result.Error != null && result.Items == null && result.Hint != null)
                    return (ConversionError.Describe(result.Error, target) with { Hint = result.Hint }).Write(Class(result.Error));
                if (result.Error != null && result.Items == null) return Failure(result.Error, result.Unavailable, result.MountChange);
                var items = result.Items!;
                var failures = items.Where(item => !item.Written).ToArray();
                var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
                if (result.Error != null)
                {
                    Console.WriteLine(JsonSerializer.Serialize(new { partial = true, result.Unavailable, items = items.Select(item => ConversionError.Receipt(item, target!)) }, options));
                    return (ConversionError.Describe(result.Error, target) with { Hint = result.Hint! }).Write(Exit.Partial);
                }
                if (p.GetValue(summary))
                {
                    var errors = failures.GroupBy(item => item.Code!).ToDictionary(group => group.Key, group => group.Count());
                    var bytes = items.Sum(item => item.Artifacts?.Sum(member => member.Bytes) ?? item.Bytes ?? 0);
                    var partial = failures.Length > 0 || result.Unavailable != null;
                    Console.WriteLine(JsonSerializer.Serialize(new
                    {
                        succeeded = items.Length - failures.Length, failed = failures.Length, errors, bytes,
                        manifest = reportPath, partial, result.Unavailable
                    }, options));
                    if (failures.Length == items.Length) return Failure(items[0].Code!, result.Unavailable, items[0].MountChange);
                    return partial ? Failure("partial", result.Unavailable) : 0;
                }
                if (failures.Length == items.Length)
                {
                    foreach (var item in items)
                        Console.Error.WriteLine(JsonSerializer.Serialize(ConversionError.Receipt(item, target!), options));
                    return (int)Class(items[0].Code!);
                }
                Console.WriteLine(JsonSerializer.Serialize(new { partial = failures.Length > 0 || result.Unavailable != null, result.Unavailable, items = items.Select(item => ConversionError.Receipt(item, target!)) }, options));
                return failures.Length == 0 && result.Unavailable == null ? 0 : Failure("partial", result.Unavailable);
            }
            catch (Daemon.Unavailable unavailable) { return Daemon.Error(unavailable); }
            catch (Exception) { return Failure("mount_failed"); }

            int Failure(string code, int? unavailable = null, MountChange? change = null) =>
                ConversionError.Describe(code, target, unavailable, scope != null, change).Write(Class(code));
        })));
        return command;
    }

    internal static Exit Class(string code) => code switch
    {
        "invalid_argument" => Exit.InvalidRequest,
        "not_found" => Exit.NotFound,
        "ambiguous_source" or "stale_id" or "output_exists" => Exit.Conflict,
        "partial" => Exit.Partial,
        _ => Exit.Unavailable
    };
}
