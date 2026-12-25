using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Preview
{
    internal sealed record Result(PreviewPage? Page = null, string? Error = null);

    internal sealed record Query(string[] Ids, int? Size)
    {
        public Result Run(LocalProfile profile, GameMount mount, Func<ResourceIndex> index)
        {
            try
            {
                var cache = Path.Combine(Path.GetDirectoryName(Profiles.DirectoryPath)!, "previews");
                return new(TexturePreview.Create(profile, mount, index(), Ids, Size, cache));
            }
            catch (SelectionError error) { return new(Error: error.Code); }
            catch (Exception) { return new(Error: "io_error"); }
        }
    }

    public static Command Create()
    {
        var ids = new Argument<string[]>("object-id") { Arity = new ArgumentArity(1, 16), Description = "1–16 object IDs from inspect." };
        var size = new Option<int?>("--size") { Description = "Fit within 64–512 pixels. Default original for one, 256 per sheet cell." };
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var command = new CliCommand("preview", "Generate one PNG or a numbered contact sheet in input order.",
            "cue4x preview 'obj:<version>:Demo/Content/UI/T_Shield.uasset#1' --size 256",
            new { partial = "boolean", path = "absolute PNG path", width = "pixels", height = "pixels", bytes = "integer",
                items = new[] { new { number = "one-based cell", id = "original object ID", width = "source pixels", height = "source pixels", code = "failure only" } } })
        {
            Errors = ["invalid_argument", "stale_id", "not_found", "ambiguous_source", "profile_required", "mount_failed",
                "mapping_required", "unsupported", "decode_failed", "io_error", "daemon_unavailable", "partial"],
            Cost = "1–16 textures, up to 16,777,216 pixels each. Multiple IDs produce a numbered sheet.",
            Recovery = "Refresh stale IDs with search and inspect. Export the selected item's id. Failed cells keep their numbers."
        };
        command.Add(ids);
        command.Add(size);
        command.Add(profile);
        command.Add(independent);
        command.SetAction((p, cancellation) => Task.FromResult(Profiles.Execute(() =>
        {
            var edge = p.GetValue(size);
            if (edge is < 64 or > 512) return Output.Invalid("Use --size 64–512.");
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
            var settings = Profiles.Read(selection);
            try
            {
                var query = new Query(values, edge);
                var result = Daemon.Query(selection, settings, p.GetValue(independent), null, cancellation, preview: query).Preview!;
                if (result.Error != null) return Failure(result.Error);
                var page = result.Page!;
                var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
                if (page.Path == null)
                {
                    foreach (var item in page.Items)
                        Console.Error.WriteLine(JsonSerializer.Serialize(new { item.Number, item.Id, item.Code, message = "Preview failed.", hint = command.Recovery }, options));
                    return (int)Export.Class(page.Items[0].Code!);
                }
                Console.WriteLine(JsonSerializer.Serialize(page, options));
                return page.Partial ? Failure("partial") : 0;
            }
            catch (Daemon.Unavailable) { return Daemon.Error(); }
            catch (Exception) { return Failure("mount_failed"); }

            int Failure(string code) => Output.Error(Export.Class(code), code, "Could not preview every texture.", command.Recovery!);
        })));
        return command;
    }

}
