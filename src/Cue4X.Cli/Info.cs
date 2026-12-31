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
        var command = new CliCommand("info", "Report sources under profile roots after excludeDirectories pruning and mapping availability. Whole-game coverage is unknown.",
            "cue4x info --profile ./demo.json", new
            {
                version = "string", mounted = "integer", ignored = "integer", unavailable = "integer", looseFiles = "integer",
                mappings = "boolean", partial = "boolean",
                reasons = "counts across unavailable sources (--explain)", next = "cursor|null",
                keys = "source counts: required, matched (configured only), missing",
                items = new[] { new { root = "rootN", path = "relative path", stage = "scan|open|register|companion|mount",
                    reason = "access_failed|global_conflict|cache_conflict|missing_companion|missing_key|unsupported|unknown" } },
                mappingProbe = new
                {
                    scope = "effective-packages", buildCompatibility = "unknown", status = "notLoaded|sampled|sourceChanged|probeFailed",
                    limit = "integer", scanned = "integer", truncated = "boolean", attempted = "integer", succeeded = "integer",
                    samples = new[] { new { id = "string", reason = "string", properties = "integer" } }
                }, coverage = new { sourceScope = "profile-root", unavailableRoots = "string[]", globalConflict = "boolean", globalSources = "string[]", gameCoverage = "unknown", excludeDirectories = "string[]", excluded = "integer (directories pruned)", mounted = "integer", ignored = "integer", looseFiles = "integer", scanned = "integer", skipped = "integer" }
            })
        {
            Cost = "Scan local files and mount archive indexes offline. Only --probe-mappings adds mappingProbe and up to two extra mounts.",
            Errors = ["invalid_argument", "invalid_cursor", "stale_cursor", "invalid_field", "profile_required", "io_error", "mount_failed", "daemon_unavailable", "partial", "internal"],
            Recovery = "Run profile check and verify the preset, archives, payloads and authorized keys."
        };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var probe = new Option<bool>("--probe-mappings")
        {
            Arity = ArgumentArity.Zero,
            Description = "Compare local mappings with empty types on up to 16 packages using two isolated mounts. Build compatibility stays unknown."
        };
        var explain = new Option<bool>("--explain") { Arity = ArgumentArity.Zero, Description = "Page unavailable sources and count reasons, even on mount failure. Excludes --probe-mappings." };
        var (limit, cursor) = Paging.Options();
        command.Add(explain);
        command.Add(limit);
        command.Add(cursor);
        command.Add(probe);
        command.Add(independent);
        command.Add(profile);
        command.SetAction((p, cancellation) =>
        {
            var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
            if (p.GetValue(explain) ? p.GetValue(probe) : p.GetResult(limit) is { Implicit: false } || p.GetValue(cursor) != null)
                return Task.FromResult(Output.Error(Exit.InvalidRequest, "invalid_argument", "Invalid info options.",
                    "Use info --explain [--limit N] [--cursor TOKEN] separately from --probe-mappings.", "--explain"));
            return Task.FromResult(Profiles.Execute(() => Run(selection, p.GetValue(independent), p.GetValue(probe),
                p.GetValue(explain), p.GetValue(limit), p.GetValue(cursor), cancellation)));
        });
        return command;
    }

    private static int Run(string? selection, bool independent, bool probe, bool explain, int limit, string? cursor, CancellationToken cancellation)
    {
        var version = cursor?.Split('.')[0] ?? "";
        var paging = new Paging("info", version, "explain");
        if (paging.Validate(limit, cursor, out var start) is int error) return error;
        if (string.IsNullOrWhiteSpace(selection))
            return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.",
                "Pass --profile <name-or-file> or set CUE4X_PROFILE.");

        var settings = Profiles.Read(selection);
        MountInfo result;
        try
        {
            result = Daemon.Query(selection, settings, independent, null, cancellation, probeMappings: probe,
                explainStart: start, explainCount: explain ? limit : 0).Info;
        }
        catch (Daemon.Unavailable unavailable)
        {
            return Daemon.Error(unavailable);
        }
        catch (Exception)
        {
            return Output.Error(Exit.Unavailable, "mount_failed", "Cannot open the configured game data.",
                "Run profile check and verify archives, mappings and authorized keys.");
        }

        var summary = new
        {
            result.Version, result.Mounted, result.Ignored, result.Unavailable, result.LooseFiles, result.Mappings, result.Partial,
            coverage = new { sourceScope = "profile-root", result.UnavailableRoots, result.GlobalConflict, result.GlobalSources, gameCoverage = "unknown", result.ExcludeDirectories, result.Excluded, result.Mounted, result.Ignored, result.LooseFiles, scanned = result.Mounted + result.LooseFiles, skipped = result.Unavailable }
        };
        if (result.Explanation is { } page)
        {
            if (cursor != null && version != result.Version) return Paging.StaleCursor(new(version, result.Version));
            var output = JsonSerializer.SerializeToNode(summary, JsonSerializerOptions.Web)!;
            output["reasons"] = JsonSerializer.SerializeToNode(page.Reasons);
            output["keys"] = JsonSerializer.SerializeToNode(page.Keys, JsonSerializerOptions.Web);
            output["items"] = JsonSerializer.SerializeToNode(page.Items, JsonSerializerOptions.Web);
            var position = start + page.Items.Length;
            output["next"] = new Paging("info", result.Version, "explain").Next(position < result.Unavailable, position);
            Output.Json(output);
            if (!page.Usable)
                return Output.Error(Exit.Unavailable, "mount_failed", "No usable mount.",
                    "Review the source diagnostics and verify the profile inputs.");
        }
        else if (result.MappingProbe == null)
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
