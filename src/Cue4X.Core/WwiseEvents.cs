using System.Buffers.Binary;
using CUE4Parse.UE4.Wwise;
using CUE4Parse.UE4.Wwise.Enums;
using CUE4Parse.UE4.Wwise.Enums.Flags;

namespace Cue4X.Core;

// One BKHD scope. Keep references to rows, including repeated references, in wire order.
internal sealed class WwiseEvents(uint version, uint bankId)
{
    internal readonly record struct Node(byte Type, uint Id, int Start, int Length);
    private readonly Dictionary<uint, List<Node>> nodes = [];
    private readonly Dictionary<uint, List<int>> media = [];
    private bool limited;
    private int eventCount;
    private int soundCount;
    private Node onlySound;
    private bool Supported => version is 140 or 172;

    internal void Record(Node node)
    {
        if (node.Type == 4) eventCount++;
        if (node.Type == 2)
        {
            soundCount++;
            onlySound = node;
        }
        if (!nodes.TryGetValue(node.Id, out var list)) nodes[node.Id] = list = [];
        list.Add(node);
    }

    internal void Limit() => limited = true;

    internal void Media(uint id, int index)
    {
        if (!media.TryGetValue(id, out var list)) media[id] = list = [];
        list.Add(index);
    }

    internal sealed record Link(string status, uint? actionId = null, uint? soundId = null,
        uint? mediaId = null, string? scope = null, int? index = null, string? fileId = null,
        uint? targetBankId = null, int? actionOffset = null, int? soundOffset = null, string? path = null,
        string? targetFileId = null, int? bankOffset = null, uint? folder = null, uint? bankFolder = null, bool? candidate = null, string? basis = null);

    internal object Resolve(Node root, byte[] data, Func<uint, IEnumerable<Link>> streams,
        WwiseLookup? lookup = null)
    {
        var links = new List<Link>();
        var complete = !limited && Supported;
        var remaining = 256;
        object Result(string status)
        {
            if (links.Any(link => link.targetFileId != null && link.status is "limit" or "unsupportedVersion") ||
                lookup?.Incomplete == true && links.Any(link => link.targetFileId != null || link.status == "incompleteScan"))
                complete = false;
            return new { version, bankId, eventId = root.Id, status, complete, links };
        }
        if (!Supported) return Result("unsupportedVersion");
        if (limited) return Result("limit");
        var body = data.AsSpan(root.Start, root.Length);
        if (version == 172)
        {
            // LimitScope, InstanceLimit and CooldownTime precede the action count.
            if (body.Length < 8) return Result("malformedEvent");
            body = body[7..];
        }
        // HierarchyEvent uses a big-endian base-128 count. Validate before allocating.
        var count = 0;
        while (true)
        {
            if (body.IsEmpty || count > 100000 || (count == 0 && body[0] == 128))
                return Result("malformedEvent");
            count = (count << 7) | (body[0] & 127);
            var more = body[0] >= 128;
            body = body[1..];
            if (!more) break;
        }
        if (body.Length != 4L * count) return Result("malformedEvent");
        if (count > 100000)
        {
            complete = false;
            return Result("limit");
        }
        if (count == 0) return Result("noActions");

        for (var i = 0; i < count; i++)
        {
            var id = BinaryPrimitives.ReadUInt32LittleEndian(body[(4 * i)..]);
            foreach (var link in Actions(root.Id, id, data, streams, lookup))
            {
                if (--remaining < 0)
                {
                    complete = false;
                    return Result("limit");
                }
                links.Add(link);
            }
        }
        // A missing action leaves the Sound unreferenced. Validate it like a direct source.
        if (eventCount == 1 && soundCount == 1 && links.Count == 1 && links[0].status == "missingAction" &&
            onlySound.Id != 0 && nodes[onlySound.Id].Count == 1 && nodes[root.Id].Count == 1)
        {
            var source = new Link("candidate", soundId: onlySound.Id, candidate: true, basis: "singleEventSingleSound");
            // A source can have a prefetch row and one stream. Duplicate rows or paths are ambiguous.
            var files = Sources(onlySound, source, data, streams).Take(3).ToArray();
            if (files.All(file => file.status is "matched" or "missingMedia") &&
                files[0].mediaId is > 0 && (media.Count == 0 || media.Count == 1 && files[0].index.HasValue && files[0].scope != "stream"))
            {
                foreach (var file in files)
                    links.Add(file.status == "matched" ? file with { status = "candidate" } : file);
                return Result("candidate");
            }
        }
        // Keep the failed reference intact. DIDX supplies a separate, weaker lead.
        if (eventCount == 1 && soundCount == 0 && media.Count == 1 && links.Count == 1 &&
            links[0].status is "missingAction" or "missingSound")
        {
            var row = media.Single();
            if (row.Value.Count == 1 && row.Key != 0)
            {
                links.Add(new Link("candidate", mediaId: row.Key, scope: "embedded", index: row.Value[0],
                    candidate: true, basis: "singleEventSingleMedia"));
                return Result("candidate");
            }
        }
        return Result(nodes[root.Id].Count > 1 || links.Any(link => link.status == "ambiguous") ? "ambiguous" :
            links.Any(link => link.status == "candidate") ? (links.All(link => link.status is "matched" or "candidate") ? "candidate" : "partial") :
            links.All(link => link.status == "matched") ? "matched" :
            links.Any(link => link.status == "matched") ? "partial" : "unresolved");
    }

    private IEnumerable<Link> Actions(uint eventId, uint id, byte[] data, Func<uint, IEnumerable<Link>> streams, WwiseLookup? lookup)
    {
        var edge = new Link("missingAction", id);
        if (!nodes.TryGetValue(id, out var actions))
        {
            yield return edge;
            yield break;
        }
        foreach (var action in actions)
        {
            var link = edge with { actionOffset = action.Start - 9 };
            var at = action.Start;
            if (id == eventId) yield return link with { status = "cycle" };
            else if (action.Type != 3) yield return link with { status = "unsupportedAction" };
            else if (action.Length < 7) yield return link with { status = "malformedAction" };
            else if ((EAkActionType)data[at + 1] != EAkActionType.Play || data[at + 6] != 0)
                yield return link with { status = "unsupportedAction" };
            else
            {
                // HierarchyEventAction stores its target before the variable AkPropBundle.
                var target = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 2));
                link = link with { soundId = target };
                // CAkActionPlay appends a uint BankType after BankId from v144.
                var end = at + action.Length - (version == 172 ? 4 : 0);
                // Minimal Play has no properties and still needs both counts, curve and bank ID.
                if (end - at < 14)
                {
                    yield return link with { status = "malformedAction" };
                    continue;
                }
                // Byte IDs followed by 4-byte values or 8-byte ranges.
                var ranges = at + 8 + data[at + 7] * 5;
                if (ranges >= end || ranges + 6 + data[ranges] * 9 != end)
                {
                    yield return link with { status = "malformedAction" };
                    continue;
                }
                var bank = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(end - 4));
                link = link with { targetBankId = bank };
                if (bank == 0) yield return link with { status = "invalidBank" };
                else if (bank != bankId && lookup == null) yield return link with { status = "crossBank" };
                else if (bank != bankId)
                {
                    foreach (var result in lookup!.Find(bank, target, link, actions.Count > 1))
                        yield return result;
                }
                else if (target == eventId || target == id) yield return link with { status = "cycle" };
                else if (!nodes.TryGetValue(target, out var sounds)) yield return link with { status = "missingSound" };
                else
                    foreach (var sound in sounds)
                    foreach (var candidate in Sources(sound, link, data, streams))
                        yield return actions.Count > 1 || sounds.Count > 1
                            ? candidate with { status = "ambiguous" } : candidate;
            }
        }
    }

    internal IEnumerable<Link> Candidates(uint target, Link edge, byte[] data, Func<uint, IEnumerable<Link>> streams)
    {
        if (!Supported) yield return edge with { status = "unsupportedVersion" };
        else if (limited) yield return edge with { status = "limit" };
        else if (!nodes.TryGetValue(target, out var sounds)) yield return edge with { status = "missingSound" };
        else
            foreach (var sound in sounds)
            foreach (var link in Sources(sound, edge, data, streams))
                yield return link with { candidate = link.index.HasValue || link.fileId != null,
                    status = sounds.Count > 1 && link.status == "matched" ? "ambiguous" : link.status };
    }

    private IEnumerable<Link> Sources(Node sound, Link edge, byte[] data, Func<uint, IEnumerable<Link>> streams)
    {
        var at = sound.Start;
        // AkBankSourceData adds CacheId between SourceId and the in-memory size.
        var flags = version == 172 ? 17 : 13;
        var link = edge with { soundOffset = at - 9 };
        if (sound.Type != 2) yield return link with { status = "unsupportedSound" };
        else if (sound.Length <= flags) yield return link with { status = "malformedSound" };
        else if (new AkPlugin(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at))).Type != EAkPluginType.Codec ||
            data[at + 4] > (byte)EAKBKSourceType.Streaming ||
            ((EBankSourceFlags)data[at + flags] & EBankSourceFlags.ExternallySupplied) != 0)
            yield return link with { status = "unsupportedSource" };
        else
        {
            var type = (EAKBKSourceType)data[at + 4];
            var id = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at + 5));
            link = link with { mediaId = id };
            if (type != EAKBKSourceType.Streaming)
            {
                var local = link with { scope = type == EAKBKSourceType.Data ? "embedded" : "prefetch" };
                if (!media.TryGetValue(id, out var rows)) yield return local with { status = "missingMedia" };
                else
                    foreach (var row in rows)
                        yield return local with { status = rows.Count > 1 ? "ambiguous" : "matched", index = row };
            }
            if (type != EAKBKSourceType.Data)
                foreach (var file in streams(id))
                    yield return link with { scope = "stream", status = file.status, fileId = file.fileId,
                        index = file.index, path = file.path, folder = file.folder };
        }
    }
}
