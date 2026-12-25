using System.CommandLine;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Info
{
    public static Command Create()
    {
        var profile = new Option<string>("--profile")
        {
            HelpName = "name-or-file",
            Description = "Saved name or local .json file. Defaults to CUE4X_PROFILE."
        };
        var command = new CliCommand("info", "Report mounted sources and mapping availability without decoding properties.",
            "cue4x info --profile ./demo.json", new
            {
                version = "string", mounted = "integer", unavailable = "integer", looseFiles = "integer",
                mappings = "boolean", partial = "boolean", coverage = new { scanned = "integer", skipped = "integer" }
            })
        {
            Cost = "Scan local files and mount archive indexes offline.",
            Errors = ["invalid_argument", "invalid_field", "profile_required", "io_error", "mount_failed", "daemon_unavailable", "partial", "internal"],
            Recovery = "Run profile check and verify the preset, archives, payloads and authorized keys."
        };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        command.Add(independent);
        command.Add(profile);
        command.SetAction((p, cancellation) =>
        {
            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            return Task.FromResult(Profiles.Execute(() => Run(selection, p.GetValue(independent), cancellation)));
        });
        return command;
    }

    private static int Run(string? selection, bool independent, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(selection))
            return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.",
                "Pass --profile <name-or-file> or set CUE4X_PROFILE.");

        var settings = Profiles.Read(selection);
        MountInfo result;
        try
        {
            if (!independent && Daemon.Supported)
                result = Daemon.Info(Profiles.Location(selection), !selection.EndsWith(".json", StringComparison.OrdinalIgnoreCase), cancellation);
            else
            {
                using var mount = GameMount.Open(settings, cancellation);
                result = mount.Info;
            }
        }
        catch (Daemon.Unavailable)
        {
            return Daemon.Error();
        }
        catch (Exception)
        {
            return Output.Error(Exit.Unavailable, "mount_failed", "Cannot open the configured game data.",
                "Run profile check and verify archives, mappings and authorized keys.");
        }

        Output.Json(new
        {
            result.Version, result.Mounted, result.Unavailable, result.LooseFiles, result.Mappings, result.Partial,
            coverage = new { scanned = result.Mounted + result.LooseFiles, skipped = result.Unavailable }
        });
        return result.Partial
            ? Output.Error(Exit.Partial, "partial", "Some archives are unavailable.",
                "Verify archive access, companion data and authorized keys.")
            : 0;
    }
}
