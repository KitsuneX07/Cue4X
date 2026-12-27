using CUE4Parse.FileProvider.Objects;
using Link = Cue4X.Core.WwiseEvents.Link;

namespace Cue4X.Core;

// One lazy scan per inspect request, including sibling banks inside the selected package.
internal sealed class WwiseLookup(ResourceIndex mount, GameFile source, WwiseBank current, bool batch = false)
{
    private readonly Dictionary<uint, List<(string File, int Offset, uint? Folder, WwiseBank Bank, WwiseEvents Graph)>> targets = [];
    private bool scanned;
    internal bool Incomplete { get; private set; }

    private static bool IsBank(string path) => Path.GetExtension(path).ToLowerInvariant() is ".bnk" or ".pck";

    private void Scan()
    {
        scanned = true;
        Incomplete = mount.Conflicts.Any(row => IsBank(row.Path));
        long remaining = 64 * 1024 * 1024;
        var files = 256;
        var records = 100000;
        foreach (var row in mount.Entries)
        {
            if (!IsBank(row.Id.Path)) continue;
            try
            {
                // Batch admission must be independent of which source triggered the scan.
                if (batch || row.File != source)
                {
                    if (--files < 0 || (remaining -= row.File.Size) < 0)
                    {
                        Incomplete = true;
                        break;
                    }
                }
                var bank = row.File == source ? current : new WwiseBank(row.File, current);
                records -= bank.RecordCount + bank.Entries.Count + bank.Banks.Count;
                if (records < 0)
                {
                    Incomplete = true;
                    break;
                }
                foreach (var (id, offset, folder, graph) in bank.Banks)
                {
                    if (!targets.TryGetValue(id, out var list)) targets[id] = list = [];
                    list.Add((row.Id.ToString(), offset, folder, bank, graph));
                }
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                Incomplete = true;
            }
        }
    }

    internal IEnumerable<Link> Find(uint bankId, uint target, Link edge, bool duplicateAction)
    {
        if (!scanned) Scan();
        if (!targets.TryGetValue(bankId, out var banks))
        {
            yield return edge with { status = Incomplete ? "incompleteScan" : "missingBank" };
            yield break;
        }
        foreach (var (file, offset, folder, bank, graph) in banks)
        {
            var local = edge with { targetFileId = file, bankOffset = offset, bankFolder = folder };
            foreach (var link in bank.Candidates(graph, target, local))
            {
                if (link.status == "matched")
                    yield return link with { status = banks.Count > 1 || duplicateAction ? "ambiguous" : "candidate" };
                else yield return link;
            }
        }
    }
}
