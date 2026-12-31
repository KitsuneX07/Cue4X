using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Profiles
{
    public const string Example = "cue4x profile check ./demo.json";

    private static object Input(bool named) => new
    {
        location = named ? "--from" : "direct .json file",
        required = new[] { "game" },
        exactlyOneOf = new[] { "root", "roots" },
        fields = LocalProfile.InputFields.Where(pair => named || !LocalProfile.EndpointFields.ContainsKey(pair.Key))
            .ToDictionary(),
        nullable = false,
        uniqueNames = true,
        additionalProperties = false,
        versioning = new
        {
            customVersions = "array of {Key: GUID string, Version: int32}",
            options = "object of boolean values",
            mapStructTypes = "object of {Key: string, Value: string} pairs"
        },
        saved = "Named profiles store resolved local paths and accept the same fields as --from.",
        endpoints = named ? new
        {
            conflictsWith = LocalProfile.EndpointFields,
            required = new[] { "url", "path" },
            url = "string (authorized HTTPS)",
            path = "string (selection expression)",
            keysEndpointPath = new { root = "$", nested = "$.inputs[0]", selects = "exactly one keysFile object" },
            refresh = "Only profile update NAME without --from contacts configured endpoints. Requires at least one endpoint."
        } : null
    };

    public static Command Create()
    {
        var file = new Argument<string>("name-or-file") { Description = "Saved name or local .json file. Resolve inputs beside it. Require game and either root or a nonempty roots array. Optional excludeDirectories lists relative subtrees under each root. mappingsEndpoint and keysEndpoint require a saved name. See schema profile check." };
        var check = new CliCommand("check", "Validate every configured directory and local input offline.", Example,
            new { game = "string", root = "boolean", mappings = "boolean|null", keysFile = "boolean|null", keys = "null or {main: boolean, dynamic: integer}" })
        {
            ProfileInput = Input(false),
            Cost = "Local reads only, no mount or network.",
            Errors = ["invalid_argument", "invalid_field", "io_error", "internal"],
            Recovery = "Check game and either root or roots in the JSON and verify access to configured files.",
        };
        check.Add(file);
        check.SetAction(p => Execute(() => Check(Read(p.GetValue(file)!))));
        var (limit, cursor) = Paging.Options();
        var list = new CliCommand("list", "List saved profiles in ordinal name order.", "cue4x profile list",
            new { items = new[] { new { name = "string", game = "string" } }, next = "string|null" })
        {
            Cost = "Read saved settings only.",
            Errors = ["invalid_argument", "invalid_cursor", "stale_cursor", "invalid_field", "io_error", "internal"],
            Recovery = "Restart without --cursor after changes."
        };
        list.Add(limit);
        list.Add(cursor);
        list.SetAction(p => Execute(() => List(p.GetValue(limit), p.GetValue(cursor))));
        var group = new Command("profile", "Manage local game profiles.") { check, list, Save(false), Save(true) };
        group.SetAction(_ => Output.Invalid("Specify a profile command."));
        return group;
    }

    private static Command Save(bool update)
    {
        var name = new Argument<string>("name") { Description = "Saved name without a .json suffix." };
        var from = new Option<string>("--from") { Required = !update, HelpName = "file", Description = "Offline JSON with game and either root or a nonempty roots array. Optional excludeDirectories lists relative subtrees under each root. Use mappings or mappingsEndpoint, keysFile or keysEndpoint. Each endpoint requires HTTPS url and path strings. See schema profile create." };
        var verb = update ? "update" : "create";
        var description = update
            ? "Refresh mappingsEndpoint and keysEndpoint over HTTPS or replace settings offline with --from."
            : "Save a new profile.";
        object result = update
            ? new { name = "string", game = "string", changed = "string[] (mappings, keysFile on refresh)", keys = "on refresh: null or {main: boolean, dynamic: integer}" }
            : new { name = "string", game = "string" };
        var command = new CliCommand(verb, description, $"cue4x profile {verb} demo --from ./demo.json", result)
        {
            ProfileInput = Input(true),
            Cost = update ? "HTTPS only on explicit refresh. --from is offline." : "Validate local inputs and save resolved settings.",
            Errors = ["invalid_argument", "invalid_field", "io_error", "output_exists", "internal"],
            Recovery = "Check profile list, source settings and local input access."
        };
        command.Add(name);
        command.Add(from);
        command.SetAction(p => Execute(() => p.GetValue(from) is string source
            ? Write(p.GetValue(name)!, source, update)
            : Refresh(p.GetValue(name)!)));
        return command;
    }

    internal static string ConfigHome => UserStorage.ConfigHome;

    internal static string DirectoryPath => ProfileDirectory(ConfigHome);

    private static string ProfileDirectory(string config)
    {
        var directory = Path.Combine(UserStorage.Data(config), "profiles");
        for (var current = new DirectoryInfo(directory); current != null; current = current.Parent)
        {
            if (current.LinkTarget != null)
                throw new InvalidSetting("name");
        }
        return directory;
    }

    internal static LocalProfile ReadSavedLocation(string file)
    {
        var parent = new FileInfo(file).Directory?.Parent?.Parent ?? throw new InvalidSetting("name");
        var expected = Saved(Path.GetFileNameWithoutExtension(file), ProfileDirectory(parent.FullName));
        if (expected != file)
            throw new InvalidSetting("name");
        return LocalProfile.ReadSaved(expected);
    }

    private static string Saved(string name, string? directory = null)
    {
        if (string.IsNullOrWhiteSpace(name) || name.StartsWith('-') || name.EndsWith('.') ||
            name.EndsWith(' ') || name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
            name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) ||
            System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new InvalidSetting("name");
        var path = Path.Combine(directory ?? DirectoryPath, name + ".json");
        if (new FileInfo(path).LinkTarget != null)
            throw new InvalidSetting("name");
        return path;
    }

    internal static string Location(string selection) =>
        selection.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? LocalProfile.Resolve(selection, Environment.CurrentDirectory, "file.json")
            : Saved(selection);

    internal static LocalProfile Read(string selection) =>
        selection.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            ? LocalProfile.Read(Location(selection))
            : LocalProfile.ReadSaved(Location(selection));

    private static int List(int limit, string? cursor)
    {
        var directory = DirectoryPath;
        var inventory = new SortedDictionary<string, string>(StringComparer.Ordinal);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var json = File.ReadAllText(Saved(name));
                inventory.Add(name, LocalProfile.Parse(file, json, true).Game);
                hash.AppendData(JsonSerializer.SerializeToUtf8Bytes(new { name, json }));
            }
        }
        var paging = new Paging("profile list", Convert.ToHexString(hash.GetHashAndReset()), "");
        if (paging.Validate(limit, cursor, out var offset) is int error)
            return error;
        if (offset > 0 && offset >= inventory.Count)
            return Paging.InvalidCursor();
        var items = inventory.Skip(offset).Take(limit).Select(pair => new { name = pair.Key, game = pair.Value });
        return Output.Json(new { items, next = paging.Next(offset + limit < inventory.Count, offset + limit) });
    }

    private static void CheckStore(LocalProfile profile)
    {
        if (profile.KeyCache != null) profile.CheckDestination(Path.GetDirectoryName(profile.KeyCache)!);
        if (profile.MappingsEndpoint != null)
            profile.CheckDestination(Path.Combine(UserStorage.Data(ConfigHome), "cache", "mappings"));
        foreach (var root in profile.Roots)
        {
            var relative = Path.GetRelativePath(root, DirectoryPath);
            if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar))
                throw new InvalidSetting(profile.Roots.Count == 1 ? "root" : "roots");
        }
    }

    private static int Refresh(string name)
    {
        var profile = LocalProfile.ReadSaved(Saved(name));
        CheckStore(profile);
        if (profile.MappingsEndpoint == null && profile.KeysEndpoint == null)
            throw new InvalidSetting("mappingsEndpoint", "Configure mappingsEndpoint or keysEndpoint with profile update NAME --from FILE before refreshing.");
        if (Validate(ProfileCheck.Check(profile.LocalInputs())) is int failure)
            return failure;
        try
        {
            var changed = MappingEndpoint.RefreshInputs(profile);
            return Output.Json(new { name, profile.Game, changed, keys = ProfileCheck.CountKeys(profile) });
        }
        catch (Exception)
        {
            var report = ProfileCheck.Check(profile);
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                code = "io_error", message = "Profile refresh failed.",
                hint = "Check the HTTPS endpoint, selection path and authorized inputs, then retry profile update.",
                mappings = report.Mappings, keysFile = report.KeysFile
            }));
            return (int)Exit.Unavailable;
        }
    }

    private static int Write(string name, string source, bool update)
    {
        var target = Saved(name);
        var file = LocalProfile.Resolve(source, Environment.CurrentDirectory, "--from");
        var json = File.ReadAllText(file);
        var profile = LocalProfile.Parse(file, json, true, target);
        var local = profile.LocalInputs();
        if (Validate(ProfileCheck.Check(local)) is int failure)
            return failure;
        CheckStore(profile);

        var data = JsonNode.Parse(json)!;
        if (data["roots"] != null)
            data["roots"] = JsonSerializer.SerializeToNode(profile.Roots);
        else
            data["root"] = profile.Root;
        if (profile.MappingsEndpoint == null && profile.Mappings != null)
            data["mappings"] = profile.Mappings;
        if (profile.KeysFile != null)
            data["keysFile"] = profile.KeysFile;

        var previous = update ? LocalProfile.ReadSaved(target) : null;
        var next = LocalProfile.Parse(target, data.ToJsonString(), true);
        Directory.CreateDirectory(DirectoryPath);
        var temp = Path.Combine(DirectoryPath, Path.GetRandomFileName() + ".tmp");
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temp, options))
                JsonSerializer.Serialize(stream, data);
            if (update)
                File.Replace(temp, target, null);
            else
                File.Move(temp, target);
        }
        catch (IOException) when (!update && File.Exists(target))
        {
            return Output.Error(Exit.Conflict, "output_exists", "Profile already exists.",
                "Choose another name or use profile update.", "name");
        }
        finally
        {
            File.Delete(temp);
        }
        if (previous?.KeyCache != null && previous.KeyCache != next.KeyCache && File.Exists(previous.KeyCache))
            previous.RemoveAuthorizedCache();
        if (previous?.Mappings != null && previous.MappingsEndpoint != null && previous.Mappings != next.Mappings && File.Exists(previous.Mappings))
            File.Delete(previous.Mappings);
        return Output.Json(new { name, profile.Game });
    }

    private static int? Validate(ProfileCheck report)
    {
        if (report.Root && report.Mappings != false && report.KeysFile != false)
            return null;

        Console.Error.WriteLine(JsonSerializer.Serialize(new
        {
            code = "io_error", message = "A configured input is unavailable.",
            hint = "For cached inputs run profile update <name>. Check directory access, mapping data and key file format for inputs marked false.",
            root = report.Root, mappings = report.Mappings, keysFile = report.KeysFile
        }));
        return (int)Exit.Unavailable;
    }

    private static int Check(LocalProfile profile)
    {
        var report = ProfileCheck.Check(profile);
        return Validate(report) ?? Output.Json(report);
    }

    internal static int Execute(Func<int> action)
    {
        try
        {
            return action();
        }
        catch (SelectionError error) when (error.Code == "invalid_argument")
        {
            return Output.Invalid("Keep storage outside game directories and links.");
        }
        catch (InvalidSetting error)
        {
            return Output.Error(Exit.InvalidRequest, "invalid_field", "Invalid or unsupported profile setting.",
                error.Hint ?? "Check the field name, type and exact preset or platform spelling.", error.Field);
        }
        catch (JsonException)
        {
            return Output.Error(Exit.InvalidRequest, "invalid_argument", "Invalid profile JSON.",
                "Remove duplicate fields and check JSON syntax. Include game and either root or roots.", "profile");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Output.Error(Exit.Unavailable, "io_error", "Cannot access profile storage or source.",
                "Check the profile name, file location and permissions.");
        }
    }
}
