using System.CommandLine;
using System.Text.Json;
using Cue4X.Core;

namespace Cue4X.Cli;

internal static class Profiles
{
    public const string Example = "cue4x profile check ./demo.json";

    public static Command Create()
    {
        var file = new Argument<string>("file.json") { Description = "Local JSON profile. Resolve inputs beside it." };
        var check = new CliCommand("check", "Validate a local profile and its inputs offline.", Example,
            new { game = "string", root = "boolean", mappings = "boolean|null", keysFile = "boolean|null" })
        {
            Cost = "Local reads only, no mount or network.",
            Errors = ["invalid_argument", "invalid_field", "io_error", "internal"],
            Recovery = "Check root and game in the JSON and verify access to configured files.",
        };
        check.Add(file);
        check.SetAction(parsed => Check(parsed.GetValue(file)!));
        return new Command("profile", "Validate local game profiles.") { check };
    }

    private static int Check(string path)
    {
        try
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidSetting("file.json");
            var profile = LocalProfile.Read(LocalProfile.Resolve(path, Environment.CurrentDirectory, "file.json"));
            var report = ProfileCheck.Check(profile);
            if (report.Root && report.Mappings != false && report.KeysFile != false)
                return Output.Json(report);

            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                code = "io_error", message = "A configured input is unavailable.",
                hint = "Check directory access, mapping data and key file format for inputs marked false.",
                root = report.Root, mappings = report.Mappings, keysFile = report.KeysFile
            }));
            return (int)Exit.Unavailable;
        }
        catch (InvalidSetting error)
        {
            return Output.Error(Exit.InvalidRequest, "invalid_field", "Invalid or unsupported profile setting.",
                "Check the field name, type and exact preset or platform spelling.", error.Field);
        }
        catch (JsonException)
        {
            return Output.Error(Exit.InvalidRequest, "invalid_argument", "Invalid profile JSON.",
                "Use a JSON object with unique fields including root and game.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Output.Error(Exit.Unavailable, "io_error", "Cannot read the profile.",
                "Check the file location and read permissions.", "file.json");
        }
    }
}
