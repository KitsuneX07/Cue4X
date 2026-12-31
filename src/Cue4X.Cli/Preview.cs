using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Preview
{
    internal sealed record Result(PreviewPage? Page = null, string? Error = null, AudioClip? Audio = null, int? Unavailable = null, MountChange? MountChange = null);

    internal sealed record Query(string[] Ids, int? Size, int? DurationMs, string? AudioFormat, bool Strict, string ConfigHome)
    {
        public Result Run(LocalProfile profile, GameMount mount, Func<ResourceIndex> index)
        {
            try
            {
                profile.CheckDestination(AppContext.BaseDirectory);
                var cache = Path.Combine(UserStorage.Data(ConfigHome), "cache", "previews");
                if (mount.Info.Partial && (Strict || mount.Info.Mounted + mount.Info.LooseFiles == 0))
                    return new(Error: "mount_failed", Unavailable: mount.Info.Unavailable);
                int? unavailable = mount.Info.Partial ? mount.Info.Unavailable : null;
                var resources = index();
                if (Ids.Length == 1 && Size == null && !ResourceId.Parse(Ids[0]).IsImageFile)
                {
                    profile.CheckDestination(Path.Combine(UserStorage.Temp, "decode"));
                    var clip = AudioPreview.Create(mount, resources, Ids[0], DurationMs ?? 5000, cache, profile.Roots, AudioFormat);
                    if (clip != null) return new(Audio: clip, Unavailable: unavailable);
                }
                if (DurationMs != null || AudioFormat != null) return new(Error: "unsupported");
                return new(TexturePreview.Create(profile, mount, resources, Ids, Size, cache, Strict), Unavailable: unavailable);
            }
            catch (SelectionError error) { return new(Error: error.Code, MountChange: error.MountChange, Unavailable: error.Code == "mount_failed" && mount.Info.Partial ? mount.Info.Unavailable : null); }
            catch (Exception) { return new(Error: "io_error"); }
        }
    }

    public static Command Create()
    {
        var ids = new Argument<string[]>("object-id") { Arity = new ArgumentArity(1, 16), Description = "One SoundWave object or standalone audio file ID, or 1–16 texture object IDs or PNG/JPG/JPEG/BMP/SVG file IDs. Virtual Texture2D and UDIM use the first complete single-layer raw GPU mip with exact tile coverage." };
        var audioFormat = new Option<string>("--audio-format") { Description = "Exact audioFormats key from inspect on a multi-format SoundWave object." };
        var duration = new Option<int?>("--duration-ms") { Description = "Audio only. First 1–30000 milliseconds (default 5000), whole frames, no padding. PCM16 WAV, Ogg Vorbis, HCA, ADX, optional vgmstream tracks or RADA via radadec." };
        var size = new Option<int?>("--size") { Description = "Fit within 64–512 pixels. Default original for one, 256 per sheet cell." };
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var command = new CliCommand("preview", "Generate a WAV clip, PNG or numbered contact sheet in input order. Images use the first available mip, Texture2DArray slice 0, TextureCube panorama, PaperSprite crop or PaperFlipbook first key frame.",
            "cue4x preview 'obj:<version>:Demo/Content/UI/T_Shield.uasset#1' --size 256\ncue4x preview 'file:<version>:Fixture/Content/Impulse.ogg' --duration-ms 25",
            new
            {
                required = new[] { "path", "bytes" },
                modes = new
                {
                    image = new { required = new[] { "partial", "items", "width", "height" },
                        inputs = "1-16 Texture2D, Texture2DArray, TextureCube, PaperSprite, PaperFlipbook or PNG/JPG/JPEG/BMP/SVG IDs. --size excludes --duration-ms and --audio-format.",
                        success = new[] { "number", "id", "width", "height" },
                        failure = new[] { "number", "id", "code", "message", "hint" } },
                    audio = new { required = new[] { "id", "sampleRateHz", "channels", "frames", "durationMs" },
                        inputs = "One audio file or SoundWave. --audio-format requires a SoundWave key from inspect.", durationMs = "number" }
                },
                failure = ConversionError.BatchFailure,
                unavailable = "Optional count of inaccessible sources. Newer versions may be missing.",
                id = "audio input ID", sampleRateHz = "audio integer", channels = "audio integer",
                frames = "audio clip frames", durationMs = "actual audio clip milliseconds",
                partial = "image boolean", path = "absolute WAV or PNG path", width = "pixels", height = "pixels", bytes = "integer",
                items = new[] { new { number = "one-based cell", id = "original object or file ID", width = "source pixels", height = "source pixels", code = "failure only", message = "failure summary", hint = "recovery for this code", stage = "known failure stage only", mountChange = ConversionError.VersionFields } } })
        {
            Errors = ["invalid_argument", "stale_id", "not_found", "ambiguous_source", "profile_required", "mount_failed",
                "mapping_required", "vgmstream_missing", "radadec_missing", "decoder_timeout", "unsupported", "decode_failed", "io_error", "daemon_unavailable", "partial"],
            Cost = "One audio track up to 64 MiB, or 1–16 textures or bitmap files, up to 16,777,216 pixels each. Multiple IDs produce a numbered sheet.",
            Recovery = "Check code and hint on stderr and failed items. Check info for mount_failed. Failed cells keep their numbers."
        };
        command.Add(ids);
        command.Add(size);
        command.Add(duration);
        command.Add(audioFormat);
        command.Add(profile);
        var strict = new Option<bool>("--strict") { Arity = ArgumentArity.Zero, Description = "Require complete mounts and valid selections before preview." };
        command.Add(strict);
        command.Add(independent);
        command.SetAction((p, cancellation) => Task.FromResult(Profiles.Execute(() =>
        {
            var edge = p.GetValue(size);
            if (edge is < 64 or > 512) return Output.Invalid("Use --size 64–512.");
            var values = p.GetValue(ids)!;
            var ms = p.GetValue(duration);
            if (ms != null && edge != null) return Output.Invalid("--duration-ms conflicts with --size. Choose audio duration or image size.");
            if (ms is < 1 or > 30000 || ms != null && values.Length != 1)
                return Output.Invalid("Use --duration-ms 1–30000 with one audio ID and no --size.");
            if (edge != null && p.GetValue(audioFormat) != null)
                return Output.Invalid("--audio-format conflicts with --size. Omit --size for audio.");
            try
            {
                foreach (var value in values)
                {
                    var id = ResourceId.Parse(value);
                    if (p.GetValue(audioFormat) is { } key && (string.IsNullOrWhiteSpace(key) || values.Length != 1 || id.Slot == null))
                        return Output.Invalid("Use --audio-format with one SoundWave object and no --size.");
                    if (id.Slot == null && !id.IsImageFile && (id.IsPackage || values.Length != 1 || edge != null))
                        return Output.Invalid("Pass texture objects, PNG/JPG/JPEG/BMP/SVG files or one audio ID.");
                }
            }
            catch (SelectionError) { return Output.Invalid("Pass texture objects, PNG/JPG/JPEG/BMP/SVG files or one audio ID."); }
            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            if (string.IsNullOrWhiteSpace(selection))
                return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile or set CUE4X_PROFILE.");
            var settings = Profiles.Read(selection);
            try
            {
                var query = new Query(values, edge, ms, p.GetValue(audioFormat), p.GetValue(strict), Profiles.ConfigHome);
                var result = Daemon.Query(selection, settings, p.GetValue(independent), null, cancellation, preview: query).Preview!;
                if (result.Error != null) return Failure(result.Error, result.Unavailable, result.MountChange);
                if (result.Audio != null)
                {
                    Output.Json(result.Audio);
                    return result.Unavailable == null ? 0 : Failure("partial", result.Unavailable);
                }
                var page = result.Page!;
                var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
                if (page.Path == null)
                {
                    foreach (var item in page.Items)
                        Console.Error.WriteLine(JsonSerializer.Serialize(ConversionError.Cell(item), options));
                    return (int)Export.Class(page.Items[0].Code!);
                }
                Console.WriteLine(JsonSerializer.Serialize(new { partial = page.Partial || result.Unavailable != null, result.Unavailable, items = page.Items.Select(ConversionError.Cell), page.Path, page.Width, page.Height, page.Bytes }, options));
                return page.Partial || result.Unavailable != null ? Failure("partial", result.Unavailable) : 0;
            }
            catch (Daemon.Unavailable unavailable) { return Daemon.Error(unavailable); }
            catch (Exception) { return Failure("mount_failed"); }

            int Failure(string code, int? unavailable = null, MountChange? change = null) =>
                ConversionError.Describe(code, null, unavailable, change: change).Write(Export.Class(code));
        })));
        return command;
    }

}
