using System.CommandLine;

namespace Cue4X.Cli;

internal sealed class CliCommand(string name, string description, string example, object result)
    : Command(name, description)
{
    public object? ProfileInput { get; init; }
    public string Example => example;
    public object Result => result;
    public string Cost { get; init; } = "Local, no profile or mount.";
    public string Recovery { get; init; } = "Run cue4x --help to list commands.";
    public string[] Conversions { get; init; } = [];
    public string[] Fields { get; init; } = [];
    public string[] Errors { get; init; } = ["invalid_argument", "internal"];
}

internal static class Discovery
{
    private const int ContractMajor = 1;

    private static readonly Dictionary<int, string> ExitCodes = new()
    {
        [(int)Exit.Success] = "Success, including empty results or accepted submission",
        [(int)Exit.Internal] = "Internal failure",
        [(int)Exit.InvalidRequest] = "Invalid request",
        [(int)Exit.NotFound] = "Target absent in the available scope",
        [(int)Exit.Conflict] = "Conflict or job pending/canceled",
        [(int)Exit.Unavailable] = "Data, capability or I/O unavailable",
        [(int)Exit.Partial] = "Keep successes on stdout and inspect stderr. Treat coverage as incomplete"
    };
    private const string Recovery = "Branch on exit and stderr JSON code, never message text. Follow hint. For stale_id or a stale mount cursor, restart without --cursor, search again and inspect to confirm the target.";

    public static int Show(Command root, string[] path, bool schema)
    {
        var command = root;
        foreach (var name in path)
        {
            command = command.Subcommands.FirstOrDefault(c => c.Name == name);
            if (command is null)
                return Output.Invalid("Unknown command path.");
        }

        if (!schema)
            return Help(command);
        var execution = new
        {
            exitCodes = ExitCodes, recovery = Recovery,
            stderr = new { code = "string", message = "string", hint = "string", field = "optional string", stage = "optional string", unavailable = "optional integer", mountChange = ConversionError.VersionFields }
        };
        if (command is not CliCommand task)
            return Output.Json(new { contractMajor = ContractMajor, execution, commands = Commands(command) });

        return Output.Json(new
        {
            contractMajor = ContractMajor,
            execution,
            submission = task.Options.Any(o => o.Name == "--async") ? Jobs.Submission : null,
            command = Path(task),
            task.Description,
            arguments = task.Arguments.Select(a => new
            {
                a.Name, a.Description, required = a.Arity.MinimumNumberOfValues > 0,
                type = a.ValueType == typeof(string[]) ? "string[]" : "string"
            }),
            options = task.Options.Select(o => new
            {
                o.Name, o.Description, o.Required, type = o.ValueType == typeof(bool) ? "boolean" : (o.ValueType == typeof(int) || o.ValueType == typeof(int?)) ? "integer" : "string",
                @default = o.HasDefaultValue ? o.GetDefaultValue() : null
            }),
            task.ProfileInput,
            fields = task.Fields,
            task.Conversions,
            result = task.Result is Func<object> describe ? describe() : task.Result, task.Errors, task.Cost, task.Example, task.Recovery
        });
    }

    public static int Help(Command command)
    {
        Console.WriteLine(command.Description);
        if (command is CliCommand task)
        {
            var args = task.Arguments.Select(a => a.Arity.MinimumNumberOfValues > 0 ? $"<{a.Name}>" : $"[{a.Name}]");
            var options = task.Options.Select(o => o.ValueType == typeof(bool) ? $"[{o.Name}]" : $"[{o.Name} <{o.HelpName}>]");
            Console.WriteLine($"Usage: cue4x {Path(task)} {string.Join(' ', args.Concat(options))}");
            foreach (var symbol in task.Children)
                Console.WriteLine($"  {symbol.Name}  {symbol.Description}");
            if (task.Options.Any(o => o.Name == "--async"))
                Console.WriteLine(Jobs.Workflow);
            if (task.Name is "inspect" or "preview" or "export" or "refs")
                Console.WriteLine($"Use cue4x schema {task.Name} for result.modes. Look up object types in cue4x schema export under result.modes.object.formats.");
            if (task.Errors.Contains("stale_id") || task.Errors.Contains("stale_cursor") && task.Name == "search")
                Console.WriteLine("For stale selections, restart without --cursor. " + ConversionError.Refresh);
            Console.WriteLine($"Cost: {task.Cost}\nExample: {task.Example}\nRecovery: {task.Recovery}");
        }
        else
        {
            foreach (var name in Commands(command))
                Console.WriteLine($"  cue4x {name}");
            Console.WriteLine("Use cue4x help <command> for details or cue4x --version for the version.");
            Console.WriteLine($"Example: {(command.Name == "profile" ? Profiles.Example : Games.Example)}");
        }
        Console.WriteLine("Exit: " + string.Join(" | ", ExitCodes.Select(pair => $"{pair.Key} {pair.Value}")));
        Console.WriteLine(Recovery);
        return (int)Exit.Success;
    }

    private static IEnumerable<string> Commands(Command group) =>
        group.Subcommands.SelectMany(c => c is CliCommand ? [Path(c)] : Commands(c));

    public static string Path(Command command) =>
        command.Parents.SingleOrDefault() is Command parent && parent.Parents.Any()
            ? $"{Path(parent)} {command.Name}"
            : command.Name;
}
