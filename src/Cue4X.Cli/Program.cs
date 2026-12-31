using System.CommandLine;
using System.CommandLine.Parsing;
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
    if (args is ["--decode-lua"]) return LuaDecoder.Worker();
    if (args is ["--serve-local"] && Daemon.Supported)
        return Daemon.Serve();
    Cue4X.Core.UserStorage.CleanExpiredWork();

    var help = new Option<bool>("--help", "-h") { Recursive = true, Arity = ArgumentArity.Zero };
    var version = new Option<bool>("--version") { Arity = ArgumentArity.Zero };
    var root = new Command("cue4x", "Explore Unreal Engine game data.") { help, version };
    var target = new Argument<string[]>("command")
    {
        Arity = ArgumentArity.ZeroOrMore,
        Description = "Command path, one word per argument. Omit for the index."
    };
    var helpCommand = new CliCommand("help", "Show command help.", "cue4x help schema", "text") { target };
    var schemaType = new Option<string>("--type") { Description = "Use schema export --type Texture2D. See schema export result.modes.object.formats for exact names." };
    var schemaMode = new Option<string>("--mode") { Description = "Use schema search --mode properties. See schema COMMAND result.modes for exact names." };
    var schema = new CliCommand("schema", "Describe the CLI contract.", "cue4x schema help",
        new { contractMajor = "integer", commands = "string[] (index)", command = "string (detail)" }) { target, schemaType, schemaMode };
    root.Add(helpCommand);
    root.Add(schema);
    root.Add(Storage.Paths());
    root.Add(Storage.Cache());
    root.Add(Cue4X.Cli.Decoder.Create());
    root.Add(Games.Create());
    root.Add(Profiles.Create());
    root.Add(Info.Create());
    root.Add(Search.Create());
    root.Add(Versions.Create(true));
    root.Add(Versions.Create(false));
    root.Add(Inspect.Create());
    root.Add(Placements.Create());
    root.Add(Refs.Create());
    root.Add(IndexBuild.Create());
    root.Add(Jobs.Create());
    root.Add(Preview.Create());
    root.Add(Export.Create());
    root.Add(Daemon.Create());
    root.SetAction(_ => Discovery.Help(root));
    helpCommand.SetAction(p => Discovery.Show(root, p.GetValue(target) ?? [], false));
    schema.SetAction(p => Discovery.Show(root, p.GetValue(target) ?? [], true, p.GetValue(schemaType), p.GetValue(schemaMode)));

    var parsed = root.Parse(args, new ParserConfiguration { ResponseFileTokenReplacer = null });
    if (parsed.GetValue(help) && parsed.CommandResult.Command is CliCommand command &&
        args.Length == Discovery.Path(command).Split(' ').Length + 1 && !parsed.UnmatchedTokens.Any())
        return Discovery.Help(parsed.CommandResult.Command);
    if (parsed.Errors.Count > 0)
    {
        if (parsed.CommandResult.Command is CliCommand task)
        {
            var commandPath = Discovery.Path(task);
            if (commandPath == "export" && MissingRequiredOption(parsed, "--output"))
                return Output.Error(Exit.InvalidRequest, "invalid_argument", "Missing required option --output.",
                    "Add --output <dir>. Example: cue4x export <id> --format <format> --output <dir>.", "--output");
            if (commandPath.StartsWith("jobs ", StringComparison.Ordinal) && commandPath != "jobs list" && MissingRequiredArgument(parsed, "id"))
                return Output.Error(Exit.InvalidRequest, "invalid_argument", "Missing required argument id.",
                    $"Example: cue4x {commandPath} <id>. Use the top-level id from --async stdout.", "id");
            return Output.Error(Exit.InvalidRequest, "invalid_argument", "Invalid arguments.",
                $"Run cue4x help {commandPath} for valid arguments.");
        }
        return Output.Invalid("Unknown command or invalid arguments.");
    }
    if (parsed.GetValue(version))
    {
        if (args.Length != 1)
            return Output.Invalid("Use --version by itself.");
        Console.WriteLine($"cue4x {typeof(Program).Assembly.GetName().Version!.ToString(3)}");
        return 0;
    }

    if (parsed.GetValue(help))
        return Discovery.Help(parsed.CommandResult.Command);
    return parsed.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
}

static bool MissingRequiredOption(ParseResult parsed, string name) =>
    parsed.Errors.Any(error => error.SymbolResult is OptionResult { Implicit: true } result &&
        result.Option.Required && result.Option.Name == name);

static bool MissingRequiredArgument(ParseResult parsed, string name) =>
    parsed.Errors.Any(error => error.SymbolResult is ArgumentResult result &&
        result.Argument.Arity.MinimumNumberOfValues > 0 && result.Argument.Name == name);
