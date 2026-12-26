using System.CommandLine;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Versions
{
    internal sealed record Receipt(int Format, string Version, string Checksum, int Resources);
    internal sealed record Page(string Before, string After, int Added, int Modified, int Removed, int Unchanged,
        Inventory.Change[] Items, string? Next);
    internal static readonly object SnapshotShape = new { format = "1", version = "mount version", checksum = "SHA-256", resources = "integer" };
    internal static readonly object DiffShape = new
    {
        before = "snapshot checksum", after = "snapshot checksum", added = "integer", modified = "integer",
        removed = "integer", unchanged = "integer",
        items = new[] { new { path = "virtual path", changeType = "added|modified|removed", currentId = "live ID|null" } },
        next = "string|null"
    };

    internal sealed record Query(string File, bool Save, int Limit, string? Cursor)
    {
        public JobQueue.Result Run(LocalProfile profile, MountSession session, CancellationToken token, Action<int> progress)
        {
            if (!Path.IsPathFullyQualified(File) || Limit is < 1 or > 100)
                throw new SelectionError("invalid_argument");
            if (Save)
                foreach (var root in profile.Roots) Inventory.CheckOutput(File, root);
            var before = Save ? null : Inventory.Load(File);
            // Open fresh handles even for same-size replacements with preserved timestamps.
            session.Dispose();
            return session.Use(profile, (mount, index) =>
            {
                var resources = index();
                var inventory = Inventory.Capture(mount, resources, token, progress);
                if (before != null)
                    return new JobQueue.Result(Diff: Compare(before, inventory, resources, token));
                inventory.Save(File, profile.Root, token);
                return new JobQueue.Result(Snapshot: new(inventory.Format, inventory.Version, inventory.Checksum, inventory.Entries.Length));
            }, token);
        }

        public Page Compare(Inventory before, Inventory after, ResourceIndex? live, CancellationToken token)
        {
            var paging = new Paging("diff", before.Checksum + after.Checksum, live == null ? "offline" : "live");
            var error = paging.Parse(Limit, Cursor, out var start);
            if (error != null) throw new SelectionError(error);
            int added = 0, removed = 0, modified = 0;
            var items = new List<Inventory.Change>();
            foreach (var item in before.Compare(after, live, token))
            {
                var position = added + removed + modified;
                if (position >= start && items.Count < Limit) items.Add(item);
                switch (item.ChangeType)
                {
                    case "added": added++; break;
                    case "removed": removed++; break;
                    case "modified": modified++; break;
                }
            }
            if (start > 0 && items.Count == 0) throw new SelectionError("invalid_cursor");
            return new(before.Checksum, after.Checksum, added, modified, removed, before.Entries.Length - modified - removed,
                items.ToArray(), paging.Next(added + removed + modified > start + items.Count, start + items.Count));
        }
    }

    public static Command Create(bool save)
    {
        var file = new Argument<string>("file") { Description = save ? "New snapshot outside the game root." : "Earlier format 1 snapshot." };
        var to = new Option<string>("--to") { Description = "Later snapshot for offline comparison. Excludes --profile and --async." };
        var profile = new Option<string>("--profile") { Description = "Profile name or JSON file. Defaults to CUE4X_PROFILE." };
        var independent = new Option<bool>("--no-daemon") { Arity = ArgumentArity.Zero, Description = "Mount in this process." };
        var background = new Option<bool>("--async") { Arity = ArgumentArity.Zero, Description = "Queue live scan with jobs. Excludes --no-daemon." };
        var (limit, cursor) = Paging.Options();
        var command = new CliCommand(save ? "snapshot" : "diff",
            save ? "Save SHA-256 hashes of all effective resources and companions. Refuses overwrite." :
                "Compare effective paths and raw content with a snapshot, including companions.",
            save ? "cue4x snapshot before.json" : "cue4x diff before.json --limit 5",
            new { submission = Jobs.Shape, result = save ? SnapshotShape : DiffShape })
        {
            Cost = "Reads all mounted bytes per live page. Offline diff reads two inventories.",
            Errors = ["invalid_argument", "invalid_field", "profile_required", "invalid_snapshot", "incompatible_snapshot",
                "output_exists", "missing_source", "mount_failed", "partial", "ambiguous_source", "io_error", "invalid_cursor",
                "stale_cursor", "queue_full", "daemon_unavailable", "internal"],
            Recovery = "Verify complete sources and preset. Use fresh snapshot files and restart paging after changes."
        };
        command.Add(file);
        command.Add(profile);
        command.Add(independent);
        command.Add(background);
        if (!save)
        {
            command.Add(to);
            command.Add(limit);
            command.Add(cursor);
        }
        command.SetAction((p, token) => Task.FromResult(Profiles.Execute(() =>
        {
            var target = save ? null : p.GetValue(to);
            var queued = p.GetValue(background);
            if (queued && p.GetValue(independent) || target != null && (queued || p.GetValue(profile) != null))
                return Output.Invalid("Use --async only for daemon scans and --profile only for live data.");
            var query = new Query(LocalProfile.Resolve(p.GetValue(file)!, Environment.CurrentDirectory, "file"),
                save, save ? 20 : p.GetValue(limit), save ? null : p.GetValue(cursor));
            if (query.Limit is < 1 or > 100) return Output.Invalid("Choose --limit from 1 through 100.");
            try
            {
                if (target != null)
                {
                    var later = LocalProfile.Resolve(target, Environment.CurrentDirectory, "to");
                    return Output.Json(query.Compare(Inventory.Load(query.File), Inventory.Load(later), null, token));
                }
                var selection = p.GetValue(profile) ?? Environment.GetEnvironmentVariable("CUE4X_PROFILE");
                if (string.IsNullOrWhiteSpace(selection))
                    return Output.Error(Exit.Unavailable, "profile_required", "A profile is required.", "Pass --profile.");
                var settings = Profiles.Read(selection);
                if (queued || Daemon.Supported && !p.GetValue(independent))
                    return Jobs.Call(() => Daemon.Jobs(queued ? "submit" : "inventory", token, selection: selection, inventory: query));
                using var session = new MountSession();
                return Jobs.Call(() => Execute(query, settings, session, token, _ => { }));
            }
            catch (SelectionError error) { return Error(error.Code); }
            catch (ArgumentException) { return Output.Invalid("Choose a valid local inventory file."); }
        })));
        return command;
    }

    public static JobQueue.Response Execute(Query query, LocalProfile profile, MountSession session,
        CancellationToken token, Action<int> progress)
    {
        try { return new(Data: query.Run(profile, session, token, progress)); }
        catch (SelectionError error) { return new(Error: error.Code); }
        catch (ArgumentException) { return new(Error: "invalid_argument"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return new(Error: "io_error"); }
        catch (Exception) { return new(Error: "mount_failed"); }
    }

    internal static int Error(string code) => Output.Error(code switch
    {
        "stale_cursor" or "output_exists" or "ambiguous_source" or "incompatible_snapshot" => Exit.Conflict,
        "invalid_argument" or "invalid_cursor" or "invalid_snapshot" => Exit.InvalidRequest,
        "partial" => Exit.Partial,
        _ => Exit.Unavailable
    }, code, "Cannot complete the inventory operation.", "Check snapshots, output location and source coverage. Restart paging.");
}
