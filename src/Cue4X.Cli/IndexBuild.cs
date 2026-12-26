using System.CommandLine;
using System.Security.Cryptography;
using System.Text;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class IndexBuild
{
    internal static string? Location(string profile, LocalProfile settings, string? config)
    {
        try
        {
            if (config == null || !Path.IsPathFullyQualified(config)) return null;
            var directory = Path.Combine(LocalProfile.Resolve(config, Environment.CurrentDirectory, "config"), "Cue4X", "indexes");
            settings.CheckDestination(directory);
            for (var current = new DirectoryInfo(directory); current != null; current = current.Parent)
                if (File.Exists(current.FullName)) return null;
            foreach (var root in settings.Roots)
                for (var parent = new DirectoryInfo(root); parent != null; parent = parent.Parent)
                    if (parent.LinkTarget != null || parent.Name.Contains('~')) return null;

            var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile)));
            var file = Path.Combine(directory, name + ".refs");
            return Directory.Exists(file) || new FileInfo(file).LinkTarget != null ? null : file;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidSetting or SelectionError)
        {
            return null;
        }
    }

    internal static Command Create()
    {
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var build = new CliCommand("build", "Replace the profile's Pak import index in the user configuration directory.",
            "cue4x index build --profile demo.json", new
            {
                version = "string", scope = "pak-imports", partial = "boolean",
                coverage = new { scanned = "integer", skipped = "integer", outside = "integer", failed = "integer" }
            })
        {
            Cost = "Read effective Pak import tables and write a temporary file under Cue4X/indexes in the caller's configuration home.",
            Errors = ["profile_required", "invalid_argument", "invalid_field", "io_error", "index_unavailable", "partial"],
            Recovery = "Check coverage, game roots and user configuration directory access, then rebuild."
        };
        build.Add(profile);
        build.SetAction((p, cancellation) => Task.FromResult(Profiles.Execute(() =>
        {
            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            if (string.IsNullOrWhiteSpace(selection))
                return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile.");
            var settings = Profiles.Read(selection);
            try
            {
                var file = Location(Profiles.Location(selection), settings, Profiles.ConfigHome);
                if (file == null)
                    return Output.Error(Exit.Unavailable, "index_unavailable", "Unsafe index location.", "Use a private configuration directory outside game roots and links.");
                using var mount = GameMount.Open(settings, cancellation);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var index = PakIndex.Build(mount, file, cancellation);
                var coverage = new { scanned = index.Scanned, skipped = index.Skipped + mount.Info.Unavailable, outside = index.Outside, failed = index.Failed };
                var partial = coverage.skipped > 0;
                Output.Json(new { version = index.Version, scope = "pak-imports", partial, coverage });
                return partial ? Refs.Partial() : 0;
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return Output.Error(Exit.Unavailable, "index_unavailable", "Cannot build Pak index.", "Check mount and user configuration directory access.");
            }
        })));
        return new Command("index", "Manage incoming Pak imports.") { build };
    }
}
