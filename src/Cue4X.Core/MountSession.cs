using System.Security.Cryptography;

namespace Cue4X.Core;

// One caller at a time. Keep the provider inside the lease.
public sealed class MountSession : IDisposable
{
    private GameMount? current;
    private ResourceIndex? index;
    private (string Token, string? Mapping, string? Keys) identity;
    public int Opens { get; private set; }
    public int Hits { get; private set; }

    public MountInfo Explain(LocalProfile profile, int start, int count, CancellationToken cancellation) =>
        Use(profile, (mount, _) => mount.Explain(start, count), cancellation, true);

    public T Use<T>(LocalProfile profile, Func<GameMount, Func<ResourceIndex>, T> query, CancellationToken cancellation = default) =>
        Use(profile, query, cancellation, false);

    private T Use<T>(LocalProfile profile, Func<GameMount, Func<ResourceIndex>, T> query, CancellationToken cancellation, bool explain)
    {
        try
        {
            using var snapshot = GameMount.Scan(profile, cancellation);
            var next = (snapshot.Token, profile.Mappings, KeyIdentity(snapshot.Keys));
            if (current == null || identity != next)
            {
                Dispose();
                current = GameMount.Open(snapshot, cancellation, explain);
                if (!current.Usable)
                {
                    var result = query(current, () => throw new InvalidOperationException());
                    Dispose();
                    return result;
                }
                identity = next;
                Opens++;
            }
            else
                Hits++;

            return query(current, () => index ??= new ResourceIndex(current));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Keep this comparison private to the lease, separate from public mount versions.
    private static string? KeyIdentity(Dictionary<Guid, string>? keys)
    {
        if (keys == null) return null;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (id, key) in keys.OrderBy(pair => pair.Key))
        {
            hash.AppendData(id.ToByteArray());
            hash.AppendData(Convert.FromHexString(key));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public void Dispose()
    {
        var previous = current;
        identity = default;
        index = null;
        current = null;
        previous?.Dispose();
    }
}
