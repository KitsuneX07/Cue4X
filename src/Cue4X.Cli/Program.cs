using System.CommandLine;
using System.Text;
using Cue4X.Cli;

Console.OutputEncoding = new UTF8Encoding(false);
try
{
    return Run(args);
}
catch (Exception)
{
    return Output.Error(Exit.Internal, "internal", "An unexpected error occurred.",
        "Check the CLI version and report the failing command.");
}

static int Run(string[] args)
{
    var help = new Option<bool>("--help", "-h") { Recursive = true, Arity = ArgumentArity.Zero };
    var version = new Option<bool>("--version") { Arity = ArgumentArity.Zero };
    var root = new Command("cue4x", "Explore Unreal Engine game data.") { help, version };
    var target = new Argument<string[]>("command") { Arity = ArgumentArity.ZeroOrMore };
    var helpCommand = new Command("help", "Show help for a command.") { target };
    root.Add(helpCommand);
    root.SetAction(_ => { });

    var parsed = root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
    var command = parsed.CommandResult.Command;
    if (parsed.Errors.Count > 0)
        return Output.Invalid("Unknown command or invalid arguments.");
    if (parsed.GetValue(version))
    {
        if (args.Length != 1)
            return Output.Invalid("Use --version by itself.");
        Console.WriteLine($"cue4x {typeof(Program).Assembly.GetName().Version!.ToString(3)}");
        return 0;
    }

    if (command == helpCommand && !parsed.GetValue(help))
    {
        command = root;
        foreach (var name in parsed.GetValue(target) ?? [])
        {
            command = command.Subcommands.FirstOrDefault(c => c.Name == name);
            if (command is null)
                return Output.Invalid("Unknown help topic.");
        }
    }

    Console.WriteLine(command.Description);
    if (command == root)
        Console.WriteLine("Use cue4x help <command> for details or cue4x --version for the version.");
    foreach (var child in command.Subcommands)
        Console.WriteLine($"  {child.Name}  {child.Description}");
    return 0;
}
