using System.CommandLine;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Storage
{
    private static readonly string[] Types = ["previews", "mappings", "indexes"];
    private sealed record Usage(string Type, string Path, int Files, long Bytes);

    internal static Command Cache()
    {
        var group = new Command("cache", "Inspect or clear generated previews, mappings and indexes.");
        foreach (var clean in new[] { false, true })
        {
            var type = new Option<string>("--type") { Description = "previews, mappings or indexes. Defaults to all." };
            var verb = clean ? "clean" : "info";
            var command = new CliCommand(verb, clean ? "Delete generated cache files and report removed totals." :
                "Show generated cache file counts and sizes.", $"cue4x cache {verb}",
                new { files = "integer", bytes = "integer", items = new[] { new { type = "string", path = "string", files = "integer", bytes = "integer" } } })
            {
                Cost = clean ? "Deletes generated files only. Profiles, authorized keys and exports are retained." : "Reads local file metadata.",
                Errors = ["invalid_argument", "invalid_field", "io_error"]
            };
            if (clean) command.Add(type);
            command.SetAction(p => Profiles.Execute(() =>
            {
                var selected = clean ? p.GetValue(type) : null;
                if (selected != null && !Types.Contains(selected)) return Output.Invalid("Choose previews, mappings or indexes.");
                var root = Path.Combine(UserStorage.Data(UserStorage.ConfigHome), "cache");
                try
                {
                    var items = Types.Where(t => selected == null || t == selected)
                        .Select(t => Measure(t, UserStorage.DirectoryPath(Path.Combine(root, t)), clean)).ToArray();
                    return Output.Json(new { items, files = items.Sum(i => i.Files), bytes = items.Sum(i => i.Bytes) });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    return Output.Error(Exit.Unavailable, "io_error", "Cannot access the cache.",
                        "Check links and permissions. Run cache info to see remaining files.");
                }
            }));
            group.Add(command);
        }
        return group;
    }

    private static Usage Measure(string type, string path, bool clean)
    {
        var files = 0;
        long bytes = 0;
        foreach (var file in Generated(type, new DirectoryInfo(path)))
        {
            if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            bytes += file.Length;
            if (clean) file.Delete();
            files++;
        }
        return new(type, path, files, bytes);
    }

    private static IEnumerable<FileInfo> Generated(string type, DirectoryInfo directory)
    {
        static bool IsHash(string name) => name.Length == 64 && name.All(char.IsAsciiHexDigit);
        if (!directory.Exists) yield break;
        foreach (var file in directory.EnumerateFiles())
        {
            if (type == "previews" ? PreviewCache.IsPreview(file) :
                file.Extension == (type == "indexes" ? ".refs" : ".usmap") && IsHash(Path.GetFileNameWithoutExtension(file.Name)))
                yield return file;
        }
        if (type != "indexes") yield break;
        foreach (var child in directory.EnumerateDirectories().Where(d => IsHash(d.Name)))
        {
            var generated = new DirectoryInfo(UserStorage.DirectoryPath(Path.Combine(child.FullName, "GeneratedIndex")));
            if (generated.Exists)
                foreach (var file in generated.EnumerateFiles("*.txt")) yield return file;
        }
    }

    internal static CliCommand Paths()
    {
        var command = new CliCommand("paths", "Show active Cue4X locations without creating them.", "cue4x paths",
            new { bin = "string", profiles = "string", cache = "string", secrets = "string", tools = "string",
                temp = "string", installTemp = "string", backups = "string", installationRecord = "string" })
        {
            Errors = ["invalid_field", "io_error"]
        };
        command.SetAction(_ => Profiles.Execute(() =>
        {
            var data = UserStorage.Data(UserStorage.ConfigHome);
            var local = UserStorage.LocalRoot;
            return Output.Json(new
            {
                bin = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory),
                profiles = Path.Combine(data, "profiles"),
                cache = Path.Combine(data, "cache"),
                secrets = Path.Combine(data, "secrets"),
                tools = Path.Combine(local, "tools"),
                temp = UserStorage.Temp,
                installTemp = Path.Combine(local, "temp", "install"),
                backups = Path.Combine(local, "backups"),
                installationRecord = Path.Combine(local, "installation.json")
            });
        }));
        return command;
    }
}
