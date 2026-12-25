using System.CommandLine;

namespace Cue4X.Cli;

internal sealed class CliCommand(string name, string description, string example, object result)
    : Command(name, description)
{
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
        if (command is not CliCommand task)
            return Output.Json(new { contractMajor = ContractMajor, commands = Commands(command) });

        return Output.Json(new
        {
            contractMajor = ContractMajor,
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
            fields = task.Fields,
            task.Conversions,
            task.Result, task.Errors, task.Cost, task.Example, task.Recovery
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
            Console.WriteLine($"Cost: {task.Cost}\nExample: {task.Example}\nRecovery: {task.Recovery}");
        }
        else
        {
            foreach (var name in Commands(command))
                Console.WriteLine($"  cue4x {name}");
            Console.WriteLine("Use cue4x help <command> for details or cue4x --version for the version.");
            Console.WriteLine($"Example: {(command.Name == "profile" ? Profiles.Example : Games.Example)}");
        }
        return (int)Exit.Success;
    }

    private static IEnumerable<string> Commands(Command group) =>
        group.Subcommands.SelectMany(c => c is CliCommand ? [Path(c)] : Commands(c));

    public static string Path(Command command) =>
        command.Parents.SingleOrDefault() is Command parent && parent.Parents.Any()
            ? $"{Path(parent)} {command.Name}"
            : command.Name;
}
