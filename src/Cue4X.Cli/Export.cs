using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Export
{
    internal sealed record Result(Artifact[]? Items = null, string? Error = null);

    internal sealed record Query(string[] Ids, string Directory, bool Overwrite)
    {
        public Result Run(LocalProfile profile, GameMount mount, Func<ResourceIndex> index)
        {
            try { return new(TextureExport.Write(profile, mount, index(), Ids, Directory, Overwrite)); }
            catch (SelectionError error) { return new(Error: error.Code); }
            catch (InvalidSetting) { return new(Error: "invalid_argument"); }
            catch (Exception) { return new(Error: "io_error"); }
        }
    }

    public static Command Create()
    {
        var ids = new Argument<string[]>("object-id") { Arity = new ArgumentArity(1, 20), Description = "1–20 object IDs from inspect." };
        var format = new Option<string>("--format") { Required = true, Description = "png" };
        var output = new Option<string>("--output") { Required = true, Description = "Destination directory relative to caller or absolute." };
        var overwrite = new Option<bool>("--overwrite") { Arity = ArgumentArity.Zero, Description = "Replace existing files atomically." };
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var command = new CliCommand("export", "Write selected 2D textures as PNG.",
            "cue4x export 'obj:<version>:Fixture/Content/Shield.uasset#1' --format png --output ./out",
            new { partial = "boolean", items = new[] { new { id = "object ID", written = "boolean", path = "absolute path on success", bytes = "integer on success", code = "failure only" } } })
        {
            Errors = ["invalid_argument", "stale_id", "not_found", "ambiguous_source", "profile_required", "mount_failed",
                "mapping_required", "unsupported", "decode_failed", "io_error", "output_exists", "daemon_unavailable", "partial"],
            Cost = "Mount once, decode and publish up to 20 PNGs synchronously.",
            Recovery = "Retry only failed IDs after fixing the destination or data."
        };
        command.Add(ids);
        command.Add(format);
        command.Add(output);
        command.Add(overwrite);
        command.Add(profile);
        command.Add(independent);
        command.SetAction((p, cancellation) => Task.FromResult(Profiles.Execute(() =>
        {
            if (p.GetValue(format) != "png") return Output.Invalid("Use --format png.");
            var values = p.GetValue(ids)!;
            try
            {
                foreach (var value in values)
                    if (ResourceId.Parse(value).Slot == null) return Output.Invalid("Pass object IDs from inspect.");
            }
            catch (SelectionError) { return Output.Invalid("Pass object IDs from inspect."); }
            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            if (string.IsNullOrWhiteSpace(selection))
                return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile or set CUE4X_PROFILE.");
            string directory;
            try { directory = LocalProfile.Resolve(p.GetValue(output)!, Environment.CurrentDirectory, "output"); }
            catch (InvalidSetting) { return Output.Invalid("Invalid output path."); }
            var settings = Profiles.Read(selection);
            try
            {
                var query = new Query(values, directory, p.GetValue(overwrite));
                var result = Daemon.Query(selection, settings, p.GetValue(independent), null, cancellation, export: query).Export!;
                if (result.Error != null) return Failure(result.Error);
                var items = result.Items!;
                var failures = items.Where(item => !item.Written).ToArray();
                var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
                if (failures.Length == items.Length)
                {
                    foreach (var item in items)
                        Console.Error.WriteLine(JsonSerializer.Serialize(new { item.Id, item.Code, message = "Export failed.", hint = command.Recovery }, options));
                    return (int)Class(items[0].Code!);
                }
                Console.WriteLine(JsonSerializer.Serialize(new { partial = failures.Length > 0, items }, options));
                return failures.Length == 0 ? 0 : Failure("partial");
            }
            catch (Daemon.Unavailable) { return Daemon.Error(); }
            catch (Exception) { return Failure("mount_failed"); }

            int Failure(string code) => Output.Error(Class(code), code, "Could not export every texture.", command.Recovery!);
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
