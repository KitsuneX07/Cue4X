using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Export
{
    internal sealed record Result(Artifact[]? Items = null, string? Error = null);

    internal sealed record Query(string[] Ids, string Directory, bool Overwrite, string Format, int? Quality)
    {
        public Result Run(LocalProfile profile, GameMount mount, Func<ResourceIndex> index)
        {
            try { return new(AssetExport.Write(profile, mount, index(), Ids, Directory, Overwrite, Format, Quality)); }
            catch (SelectionError error) { return new(Error: error.Code); }
            catch (InvalidSetting) { return new(Error: "invalid_argument"); }
            catch (Exception) { return new(Error: "io_error"); }
        }
    }

    public static Command Create()
    {
        var ids = new Argument<string[]>("id") { Arity = new ArgumentArity(1, 20), Description = "1–20 package or file IDs from search for raw, package or object IDs for JSON, object IDs from inspect or standalone audio file IDs from search." };
        var format = new Option<string>("--format") { Required = true, Description = "json (package or object properties and tables), raw (mounted files with available package companions), png, jpeg (.jpg, drops alpha), webp (100 lossless), tga (32-bit RLE) for Texture2D, audio (original .audio payload), wav (PCM16 WAV or decoded Ogg Vorbis). Mono/stereo non-streaming SoundWave or standalone .wav/.ogg, PCM16 or Vorbis only." };
        var quality = new Option<int?>("--quality") { Description = "JPEG or WebP only, 1–100 (default 100). JPEG is lossy. WebP below 100 is lossy and preserves alpha." };
        var output = new Option<string>("--output") { Required = true, Description = "Destination directory relative to caller or absolute." };
        var overwrite = new Option<bool>("--overwrite") { Arity = ArgumentArity.Zero, Description = "Replace each existing file atomically." };
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var command = new CliCommand("export", "Write JSON properties, raw files, Texture2D images or single audio tracks.",
            "cue4x export 'obj:<version>:Fixture/Content/Shield.uasset#1' --format png --output ./out",
            new { partial = "boolean", items = new[] { new { id = "package, object or file ID", written = "boolean", path = "absolute path on success", bytes = "integer on success", artifacts = new[] { new { role = "primary or companion for multi-file raw", path = "absolute path", bytes = "integer" } }, code = "failure only" } } })
        {
            Conversions = ["raw", "png", "jpeg", "webp", "tga", "audio", "wav", "json"],
            Errors = ["invalid_argument", "stale_id", "not_found", "ambiguous_source", "profile_required", "mount_failed",
                "mapping_required", "unsupported", "decode_failed", "io_error", "output_exists", "daemon_unavailable", "partial"],
            Cost = "Mount once, export up to 20 resources synchronously.",
            Recovery = "Retry only failed IDs after fixing the destination or data."
        };
        command.Add(ids);
        command.Add(format);
        command.Add(quality);
        command.Add(output);
        command.Add(overwrite);
        command.Add(profile);
        command.Add(independent);
        command.SetAction((p, cancellation) => Task.FromResult(Profiles.Execute(() =>
        {
            var target = p.GetValue(format);
            if (target is not ("raw" or "png" or "jpeg" or "webp" or "tga" or "audio" or "wav" or "json")) return Output.Invalid("Use --format raw, png, jpeg, webp, tga, audio, wav or json.");
            var level = p.GetValue(quality);
            if (level.HasValue && (target is not ("jpeg" or "webp") || level is < 1 or > 100))
                return Output.Invalid("Use --quality 1–100 only with jpeg or webp.");
            var values = p.GetValue(ids)!;
            try
            {
                foreach (var value in values)
                {
                    var id = ResourceId.Parse(value);
                    var valid = target switch
                    {
                        "json" => id.IsPackage,
                        "raw" => id.Slot == null,
                        "png" or "jpeg" or "webp" or "tga" => id.Slot != null,
                        _ => !id.IsPackage || id.Slot != null
                    };
                    if (!valid)
                        return Output.Invalid("Pass package/file IDs for raw, package/object IDs for JSON, object IDs for textures or object/file IDs for audio.");
                }
            }
            catch (SelectionError) { return Output.Invalid("Pass valid resource IDs."); }
            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            if (string.IsNullOrWhiteSpace(selection))
                return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile or set CUE4X_PROFILE.");
            string directory;
            try { directory = LocalProfile.Resolve(p.GetValue(output)!, Environment.CurrentDirectory, "output"); }
            catch (InvalidSetting) { return Output.Invalid("Invalid output path."); }
            var settings = Profiles.Read(selection);
            try
            {
                var query = new Query(values, directory, p.GetValue(overwrite), target, level);
                var result = Daemon.Query(selection, settings, p.GetValue(independent), null, cancellation, export: query).Export!;
                if (result.Error != null) return Failure(result.Error);
                var items = result.Items!;
                var failures = items.Where(item => !item.Written).ToArray();
                var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
                if (failures.Length == items.Length)
                {
                    foreach (var item in items)
                        Console.Error.WriteLine(JsonSerializer.Serialize(new { item.Id, item.Code, item.Artifacts, message = "Export failed.", hint = command.Recovery }, options));
                    return (int)Class(items[0].Code!);
                }
                Console.WriteLine(JsonSerializer.Serialize(new { partial = failures.Length > 0, items }, options));
                return failures.Length == 0 ? 0 : Failure("partial");
            }
            catch (Daemon.Unavailable) { return Daemon.Error(); }
            catch (Exception) { return Failure("mount_failed"); }

            int Failure(string code) => Output.Error(Class(code), code, "Could not export every resource.", command.Recovery!);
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
