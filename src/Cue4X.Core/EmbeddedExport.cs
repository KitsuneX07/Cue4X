using System.Text;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.Assets.Exports.Verse;
using CUE4Parse.UE4.Assets.Exports.Wwise;
using CUE4Parse_Conversion.Dto;
using CUE4Parse.GameTypes.ACE8.Assets.Exports;
using CUE4Parse.GameTypes.KRD.Assets.Exports;

namespace Cue4X.Core;

internal static class EmbeddedExport
{
    private sealed record Member(string Owner, int Index, string Path, Func<byte[]> Read, MediaBank.Entry? Media = null);

    internal static byte[]? VerseCode(UVerseDigest digest, int slot)
    {
        // The optional export populates its outer digest only when deserialized.
        if (digest.Game >= EGame.GAME_UE6_0 && digest.DigestCode is null && digest.Owner is { } package)
        {
            for (var i = 0; i < package.ExportMapLength; i++)
            {
                var export = package.ResolvePackageIndex(new FPackageIndex(package, i + 1));
                if (export?.Outer is { } outer && outer.Package == package && outer.ExportIndex == slot &&
                    export.Class?.Name.Text == "VerseDigestEditorOptionalData")
                    Inspection.Decode(package, i);
            }
        }
        return digest.ReadableCode;
    }

    internal static Artifact[] Write(GameMount mount, ResourceIndex index, string[] ids, string directory,
        string root, bool overwrite, HashSet<string> paths, CancellationToken token, bool mediaBank = false, int? mediaIndex = null)
    {
        var plans = new List<(string Id, List<Member> Files, string? Error)>();
        foreach (var id in ids)
        {
            var resource = ResourceId.Parse(id);
            if (resource.IsPackage == mediaBank) throw new SelectionError("invalid_argument");
            var selection = index.Resolve(id);

            var files = new List<Member>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (mediaBank)
                {
                    var bank = MediaBank.Open(selection.File, index);
                    if (mediaIndex is int selected && (bank is not WwiseBank || selected < 0 ||
                        selected >= bank.Entries.Count || bank.Entries[selected].Bytes == 0))
                        throw new SelectionError("invalid_argument");
                    var total = 0L;
                    var mediaEnd = mediaIndex + 1 ?? bank.Entries.Count;
                    for (var i = mediaIndex ?? 0; i < mediaEnd; i++)
                    {
                        var entry = bank.Entries[i];
                        if (entry.Bytes == 0) continue;
                        total += entry.Source switch
                        {
                            "fsb/pcm8" or "fsb/pcm32" => entry.Bytes + 46 + (entry.Bytes & 1),
                            "fsb/gcadpcm" => entry.Bytes / 8 * 28 + 46,
                            "fsb/imaadpcm" => entry.Bytes / 36 * 128 + 46,
                            "fsb/fadpcm" => entry.Bytes / 140 * 512 + 46,
                            _ => entry.Bytes
                        };
                        if (total > 64 * 1024 * 1024) throw new SelectionError("unsupported");
                        var suffix = bank switch
                        {
                            AwbBank or AcbBank => $"{entry.Id}.adx",
                            FmodBank when entry.Source == "fsb/mpeg" => "mp3",
                            FmodBank when entry.Source == "fsb/vorbis" => "ogg",
                            FmodBank => entry.Source == "fsb/pcm16" ? "pcm" : "wav",
                            _ => $"{entry.Id}.wem"
                        };
                        var name = $"{selection.File.Name}.{i}.{suffix}";
                        Validate(name);
                        var path = Path.Combine(directory, name);
                        if (!paths.Add(path) || AssetExport.Linked(path)) throw new SelectionError("invalid_argument");
                        files.Add(new((bank as AcbBank)?.Owner ?? id, i, path, () => bank.Read(entry), entry));
                    }
                    plans.Add((id, files, files.Count == 0 ? "unsupported" : null));
                    continue;
                }
                var package = mount.Provider.LoadPackage(selection.File);
                if (selection.Slot >= package.ExportMapLength) throw new SelectionError("not_found");
                var start = selection.Slot ?? 0;
                var end = selection.Slot.HasValue ? start + 1 : package.ExportMapLength;
                for (var slot = start; slot < end; slot++)
                {
                    token.ThrowIfCancellationRequested();
                    var obj = Inspection.Decode(package, slot);
                    if (obj is UVerseDigest or ULuaScript)
                    {
                        string extension;
                        byte[] data;
                        if (obj is UVerseDigest digest)
                        {
                            extension = "verse";
                            if (VerseCode(digest, slot) is not { Length: > 0 } bytes) continue;
                            if (bytes.Length > 64 * 1024 * 1024) throw new SelectionError("unsupported");
                            if (!Text(bytes)) throw new SelectionError("decode_failed");
                            data = bytes;
                        }
                        else
                        {
                            extension = "lua";
                            var code = ((ULuaScript)obj).Code;
                            if (string.IsNullOrEmpty(code)) continue;
                            if (code.Length > 64 * 1024 * 1024 ||
                                code.StartsWith("\x1bLua", StringComparison.Ordinal) ||
                                code.StartsWith("\x1bLJ", StringComparison.Ordinal))
                                throw new SelectionError("unsupported");
                            if (code.Contains('\0')) throw new SelectionError("decode_failed");
                            try { data = new UTF8Encoding(false, true).GetBytes(code); }
                            catch (EncoderFallbackException) { throw new SelectionError("decode_failed"); }
                            if (data.Length > 64 * 1024 * 1024) throw new SelectionError("unsupported");
                        }
                        Validate(obj.Name);
                        var name = $"{obj.Name}.{extension}";
                        for (var suffix = 2; !names.Add(name); suffix++)
                            name = $"{obj.Name}_{suffix}.{extension}";
                        Validate(name);
                        var path = Path.Combine(directory, name);
                        if (!paths.Add(path) || AssetExport.Linked(path)) throw new SelectionError("invalid_argument");
                        files.Add(new(resource.Object(slot).ToString(), 0, path, () => data));
                        continue;
                    }
                    if (obj is USvgAsset svg)
                    {
                        var source = svg.GetOrDefault<string>("SourceFile");
                        var bytes = svg.GetOrDefault<byte[]>("SvgData");
                        if (string.IsNullOrWhiteSpace(source) || bytes is not { Length: > 0 })
                            throw new SelectionError("decode_failed");
                        var leaf = source.Replace('\\', '/').Split('/')[^1];
                        Validate(leaf);
                        if (!leaf.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) || bytes.Length > 64 * 1024 * 1024)
                            throw new SelectionError("unsupported");
                        var stem = Path.GetFileNameWithoutExtension(leaf);
                        Validate(stem);
                        var name = leaf;
                        for (var suffix = 2; !names.Add(name); suffix++)
                            name = $"{stem}_{suffix}.svg";
                        var path = Path.Combine(directory, name);
                        if (!paths.Add(path) || AssetExport.Linked(path)) throw new SelectionError("invalid_argument");
                        files.Add(new(resource.Object(slot).ToString(), 0, path, () => bytes));
                        continue;
                    }
                    if (!EmbeddedFilesDto.Supports(obj)) continue;
                    var owner = resource.Object(slot).ToString();
                    var child = 0;
                    var members = new EmbeddedFilesDto(obj).Files;
                    if (obj is UWwiseAssetLibrary { CookedData: { } library } &&
                        library.PackagedFiles.Count(f => f.PackagingStrategy == EWwisePackagingStrategy.BulkData) != members.Count)
                        throw new SelectionError("decode_failed");
                    foreach (var file in members)
                    {
                        Validate(file.Name);
                        Validate(file.Extension);
                        var name = $"{file.Name}.{file.Extension}";
                        for (var suffix = 2; !names.Add(name); suffix++)
                            name = $"{file.Name}_{suffix}.{file.Extension}";
                        Validate(name);
                        var path = Path.Combine(directory, name);
                        if (!paths.Add(path) || AssetExport.Linked(path)) throw new SelectionError("invalid_argument");
                        files.Add(new Member(owner, child++, path, () =>
                        {
                            var data = file.ReadData();
                            // The DTO substitutes empty arrays for missing media chunks.
                            if (obj is UAkMediaAssetData media && data.LongLength !=
                                media.DataChunks.Where(c => !c.IsPrefetch).Sum(c => (long)c.Data.GetDataSize()))
                                throw new SelectionError("decode_failed");
                            return data;
                        }));
                    }
                }
                plans.Add((id, files, files.Count == 0 ? "unsupported" : null));
            }
            catch (SelectionError error) when (error.Code is not ("invalid_argument" or "not_found"))
            {
                plans.Add((id, files, error.Code));
            }
            catch (Exception error) when (error is not SelectionError and not OperationCanceledException)
            {
                plans.Add((id, files, "decode_failed"));
            }
        }
        return plans.Select(plan => Publish(plan.Id, plan.Files, plan.Error)).ToArray();

        static void Validate(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || AssetExport.Unsafe(name) || name.IndexOfAny(['~', '/', '\\', ':']) >= 0)
                throw new SelectionError("invalid_argument");
        }

        static bool Text(byte[] bytes)
        {
            try { return !new UTF8Encoding(false, true).GetString(bytes).Contains('\0'); }
            catch (DecoderFallbackException) { return false; }
        }

        void Check(string path)
        {
            AssetExport.CheckDirectory(directory, root);
            if (AssetExport.Linked(path) || Directory.Exists(path)) throw new IOException();
            if (!overwrite && File.Exists(path)) throw new SelectionError("output_exists");
        }

        Artifact Publish(string id, List<Member> files, string? error)
        {
            if (error != null) return new(id, false, Code: error);
            var receipts = new List<MemberReceipt>();
            try
            {
                foreach (var file in files) Check(file.Path);
                Directory.CreateDirectory(directory);
                foreach (var file in files.Skip(1).Append(files[0]))
                {
                    token.ThrowIfCancellationRequested();
                    byte[] data;
                    try { data = file.Read(); }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception) { throw new SelectionError("decode_failed"); }
                    if (data.Length == 0) throw new SelectionError("decode_failed");
                    Check(file.Path);
                    try { AssetExport.Publish(directory, file.Path, data, overwrite, token); }
                    catch (IOException) when (!overwrite && File.Exists(file.Path))
                    {
                        throw new SelectionError("output_exists");
                    }
                    var role = file == files[0] ? "primary" : mediaBank ? "media" : "embedded";
                    receipts.Add(new(role, file.Path, data.LongLength, file.Owner, file.Index,
                        MediaId: file.Media?.Id, Source: file.Media?.Source, Offset: file.Media?.Offset, Folder: file.Media?.Folder));
                }
                var primary = receipts[^1];
                return new(id, true, primary.Path, primary.Bytes, Artifacts: [primary, .. receipts.SkipLast(1)]);
            }
            catch (Exception failure)
            {
                var code = failure switch
                {
                    SelectionError selection => selection.Code,
                    OperationCanceledException => "canceled",
                    _ => "io_error"
                };
                return new(id, false, Code: code, Artifacts: receipts.Count == 0 ? null : receipts.ToArray());
            }
        }
    }
}
