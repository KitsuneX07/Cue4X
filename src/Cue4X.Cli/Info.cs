using System.CommandLine;
using System.Text.Json;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Info
{
    public static Command Create()
    {
        var profile = new Option<string>("--profile")
        {
            HelpName = "name-or-file",
            Description = "Saved name or local .json file with root or roots. Defaults to CUE4X_PROFILE."
        };
        var command = new CliCommand("info", "Report sources under all profile directories and mapping availability. Whole-game coverage is unknown.",
            "cue4x info --profile ./demo.json", new
            {
                version = "string", mounted = "integer", unavailable = "integer", looseFiles = "integer",
                mappings = "boolean", partial = "boolean",
                mappingProbe = new
                {
                    scope = "effective-packages", buildCompatibility = "unknown", status = "notLoaded|sampled|sourceChanged|probeFailed",
                    limit = "integer", scanned = "integer", truncated = "boolean", attempted = "integer", succeeded = "integer",
                    samples = new[] { new { id = "string", reason = "string", properties = "integer" } }
                }, coverage = new { sourceScope = "profile-root", unavailableRoots = "string[]", globalConflict = "boolean", globalSources = "string[]", gameCoverage = "unknown", mounted = "integer", looseFiles = "integer", scanned = "integer", skipped = "integer" }
            })
        {
            Cost = "Scan local files and mount archive indexes offline. Only --probe-mappings adds mappingProbe and up to two extra mounts.",
            Errors = ["invalid_argument", "invalid_field", "profile_required", "io_error", "mount_failed", "daemon_unavailable", "partial", "internal"],
            Recovery = "Run profile check and verify the preset, archives, payloads and authorized keys."
        };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var probe = new Option<bool>("--probe-mappings")
        {
            Arity = ArgumentArity.Zero,
            Description = "Compare local mappings with empty types on up to 16 packages using two isolated mounts. Build compatibility stays unknown."
        };
        command.Add(probe);
        command.Add(independent);
        command.Add(profile);
        command.SetAction((p, cancellation) =>
        {
            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            return Task.FromResult(Profiles.Execute(() => Run(selection, p.GetValue(independent), p.GetValue(probe), cancellation)));
        });
        return command;
    }

    private static int Run(string? selection, bool independent, bool probe, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(selection))
            return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.",
                "Pass --profile <name-or-file> or set CUE4X_PROFILE.");

        var settings = Profiles.Read(selection);
        MountInfo result;
        try
        {
            result = Daemon.Query(selection, settings, independent, null, cancellation, probeMappings: probe).Info;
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

        var summary = new
        {
            result.Version, result.Mounted, result.Unavailable, result.LooseFiles, result.Mappings, result.Partial,
            coverage = new { sourceScope = "profile-root", result.UnavailableRoots, result.GlobalConflict, result.GlobalSources, gameCoverage = "unknown", result.Mounted, result.LooseFiles, scanned = result.Mounted + result.LooseFiles, skipped = result.Unavailable }
        };
        if (result.MappingProbe == null)
            Output.Json(summary);
        else
        {
            var output = JsonSerializer.SerializeToNode(summary, JsonSerializerOptions.Web)!;
            output["mappingProbe"] = JsonSerializer.SerializeToNode(result.MappingProbe, JsonSerializerOptions.Web);
            Output.Json(output);
        }
        return result.Partial
            ? Output.Error(Exit.Partial, "partial", result.GlobalConflict ? "Conflicting global metadata prevents IoStore package decoding. Narrow the profile roots." : "Some sources are unavailable.",
                "Verify archive access, companion data and authorized keys.")
            : 0;
    }
}
