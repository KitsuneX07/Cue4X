using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.HairStrands;
using CUE4Parse_Conversion.Dto;
using CUE4Parse_Conversion.Formats.Grooms;
using CUE4Parse_Conversion.Options;

namespace Cue4X.Core;

internal static class GroomExport
{
    internal static byte[] Encode(UObject obj, ExportOptions options, CancellationToken token)
    {
        if (obj is not UGroomAsset groom) throw new SelectionError("unsupported");
        var curves = new GroomDto(groom, token);
        try
        {
            return new AlembicGroomFormat().Build(obj.Name, obj.GetPathName(), "", options, curves, token).Single().Data;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            throw new SelectionError("unsupported");
        }
    }
}
