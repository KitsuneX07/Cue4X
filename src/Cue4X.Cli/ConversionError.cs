using System.Text.Json;
using System.Text.Json.Serialization;
using Cue4X.Core;

namespace Cue4X.Cli;

internal sealed record ConversionError(string Code, string Message, string Hint, string? Stage = null, int? Unavailable = null, MountChange? MountChange = null, string? Field = null)
{
    internal static readonly object VersionFields = new { previousVersion = "selection mount version", currentVersion = "info.version at resolution" };
    internal const string Refresh = "Run search again and inspect the target to confirm its current ID before retrying.";
    internal const string ReceiptRecovery = "Check existing receipts, --manifest and written files before retrying only failed or unexecuted IDs.";
    internal const string BatchFailure = "Incomplete coverage may omit newer versions. Check stdout for published results and stderr for unavailable counts even on exit 6. Use --strict for complete mounts and selection preflight. Mixed results: stdout partial=true, stderr partial, exit 6. All items failed: empty stdout, one stderr JSON per item. First code sets exit: invalid_argument 2, not_found 3, ambiguous_source/stale_id/output_exists 4, otherwise 5. Request failures may have a single diagnostic. Failure stage is optional.";

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal static ConversionError Describe(string code, string? format = null, int? unavailable = null, bool folder = false, MountChange? change = null)
    {
        var operation = format == null ? "Preview" : "Export";
        return code switch
        {
            "mount_failed" => new(code, $"{operation} could not access all sources.", "Run info with the same profile. Check unavailable archives and confirm the target is mounted.", "mount", unavailable),
            "stale_id" => new(code, "The ID belongs to another mount version.", Refresh, "selection", MountChange: change),
            "not_found" => new(code, "No matching resource or selection was found.", "Check the path with search and verify object slots and available formats with inspect."),
            "ambiguous_source" => new(code, "Multiple sources match the selection.", "Check source conflicts with info and narrow the profile root.", "selection"),
            "invalid_argument" when folder => new(code, "Invalid folder selection or export options.", "Check --folder and narrow it to 100 inputs and 100 matching objects or use --ids-file."),
            "invalid_argument" when format != null => new(code, "Invalid export selection, options or destination.", "Check for duplicate IDs, verify --output is outside the game root and review export --help."),
            "invalid_argument" => new(code, "Invalid preview selection or options.", "Check the IDs and option combinations in preview --help."),
            "vgmstream_missing" => new(code, "This conversion requires vgmstream.", "Set CUE4X_VGMSTREAM to a trusted absolute vgmstream-cli.exe path or obtain explicit approval before install-vgmstream.", "decode"),
            "radadec_missing" => new(code, "This conversion requires radadec.", "Set CUE4X_RADADEC to a user-supplied trusted absolute radadec.exe path.", "decode"),
            "codec_unavailable" when format is "psa" or "ueanim" or "usda" =>
                new(code, "An animation sequence has no raw tracks or loaded compressed data.",
                    "Inspect the source sequence and its compression settings. Switching animation formats uses the same source tracks."),
            "codec_unavailable" => new(code, "A required codec is unavailable.", "Check codec support for the selected format and the runtime dependencies."),
            "decoder_timeout" => new(code, "The decoder timed out.", "Check the selected track and decoder configuration before retrying.", "decode"),
            "mapping_required" => new(code, "Package mappings are required.", "Configure mappings matching the game build and verify them with info."),
            "missing_skeleton" => new(code, "The skeleton could not be resolved.", "Inspect the skeleton reference and check that its package is mounted."),
            "unsupported" when format == null => new(code, "Preview does not support this input or option combination.", "Inspect the type. Use an image or texture for a sheet, or one audio ID without --size."),
            "unsupported" or "decode_failed" when format == "media" => new(code, "The bank could not be extracted.", "Inspect the bank and its ranges. Check supported codecs with export --help or use raw for the complete file."),
            "unsupported" => new(code, $"The input or selected options do not support --format {format}.",
                format is "material" or "material-png" ? $"Inspect the type and select a MaterialInstanceConstant for --format {format}. For Texture2D use --format png."
                : $"Inspect the input type and compare it with --format {format} in export --help."),
            "decode_failed" => new(code, $"{operation} could not decode the data.", "Check the game preset and verify package companions and bulk data."),
            "output_exists" => new(code, "An export destination already exists.", "Choose a fresh --output directory or use --overwrite to replace existing files."),
            "io_error" => new(code, $"{operation} encountered an I/O error.", format == null ? "Check input access and preview cache permissions." : "Check input access, --output permissions and free space."),
            "partial" when unavailable != null => new(code, $"{operation} used incomplete sources. Newer versions may be missing.", "Run info, restore unavailable sources and refresh IDs. Check item receipts.", "mount", unavailable),
            "partial" => new(code, $"{operation} completed with failed inputs.", "Check each failed item's code and hint. Retry only affected IDs."),
            "job_canceled" or "canceled" => new(code, "Export was canceled.", ReceiptRecovery),
            _ => new(code, $"{operation} failed.", "Inspect the selected IDs and verify source access with info.")
        };
    }

    internal int Write(Exit exit)
    {
        Console.Error.WriteLine(JsonSerializer.Serialize(this, Options));
        return (int)exit;
    }

    internal static object Receipt(Artifact item, string format)
    {
        if (item.Code == null) return item;
        var error = Describe(item.Code, format, change: item.MountChange);
        return new { item.Id, item.Written, item.Path, item.Bytes, item.Code, item.Artifacts, item.StreamingLevel, error.Message, Hint = item.Hint ?? error.Hint, error.Stage, error.MountChange };
    }

    internal static object Cell(PreviewItem item)
    {
        if (item.Code == null) return item;
        var error = Describe(item.Code, change: item.MountChange);
        return new { item.Number, item.Id, item.Width, item.Height, item.Code, error.Message, error.Hint, error.Stage, error.MountChange };
    }
}
