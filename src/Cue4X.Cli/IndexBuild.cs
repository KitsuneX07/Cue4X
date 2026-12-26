using System.CommandLine;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class IndexBuild
{
    internal static Command Create()
    {
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var build = new CliCommand("build", "Replace the profile's Pak import index beside its JSON file in this process.",
            "cue4x index build --profile demo.json", new
            {
                version = "string", scope = "pak-imports", partial = "boolean",
                coverage = new { scanned = "integer", skipped = "integer", outside = "integer", failed = "integer" }
            })
        {
            Cost = "Read effective Pak import tables and write a temporary file beside the profile.",
            Errors = ["profile_required", "invalid_argument", "invalid_field", "io_error", "index_unavailable", "partial"],
            Recovery = "Check coverage, game roots and profile directory access, then rebuild."
        };
        build.Add(profile);
        build.SetAction((p, cancellation) => Task.FromResult(Profiles.Execute(() =>
        {
            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            if (string.IsNullOrWhiteSpace(selection))
                return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile.");
            var settings = Profiles.Read(selection);
            var file = Profiles.Location(selection) + ".refs";
            for (var current = new FileInfo(file).Directory; current != null; current = current.Parent)
                if (current.LinkTarget != null || settings.Roots.Any(root => Path.GetRelativePath(root, current.FullName) == "."))
                    return Output.Error(Exit.Unavailable, "index_unavailable", "Unsafe index directory.", "Move the profile outside game roots and links.");
            try
            {
                using var mount = GameMount.Open(settings, cancellation);
                var index = PakIndex.Build(mount, file, cancellation);
                var coverage = new { scanned = index.Scanned, skipped = index.Skipped + mount.Info.Unavailable, outside = index.Outside, failed = index.Failed };
                var partial = coverage.skipped > 0;
                Output.Json(new { version = index.Version, scope = "pak-imports", partial, coverage });
                return partial ? Refs.Partial() : 0;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return Output.Error(Exit.Unavailable, "index_unavailable", "Cannot build Pak index.", "Check mount and profile directory access.");
            }
        })));
        return new Command("index", "Manage incoming Pak imports.") { build };
    }
}
