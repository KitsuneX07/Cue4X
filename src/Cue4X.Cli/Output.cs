using System.Text.Json;

namespace Cue4X.Cli;

internal enum Exit
{
    Success = 0,
    Internal = 1,
    InvalidRequest = 2,
    NotFound = 3,
    Conflict = 4,
    Unavailable = 5,
    Partial = 6
}

internal static class Output
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static int Json(object result)
    {
        Console.WriteLine(JsonSerializer.Serialize(result, JsonOptions));
        return (int)Exit.Success;
    }

    public static int Invalid(string message, string? hint = null, string? field = null) =>
        Error(Exit.InvalidRequest, "invalid_argument", message, hint ?? "Run cue4x --help to see available commands.", field);

    public static int Error(Exit exit, string code, string message, string hint, string? field = null)
    {
        object diagnostic = field is null ? new { code, message, hint } : new { code, message, hint, field };
        return Diagnostic(exit, diagnostic);
    }

    public static int Diagnostic(Exit exit, object diagnostic)
    {
        Console.Error.WriteLine(JsonSerializer.Serialize(diagnostic, JsonOptions));
        return (int)exit;
    }
}
