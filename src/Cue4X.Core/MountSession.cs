namespace Cue4X.Core;

// One caller at a time. Keep the provider inside the lease.
public sealed class MountSession : IDisposable
{
    private GameMount? current;
    private ResourceIndex? index;
    private (string Token, string? Mapping) identity;
    public int Opens { get; private set; }
    public int Hits { get; private set; }

    public T Use<T>(LocalProfile profile, Func<GameMount, Func<ResourceIndex>, T> query, CancellationToken cancellation = default)
    {
        try
        {
            using var snapshot = GameMount.Scan(profile, cancellation);
            var next = (snapshot.Token, profile.Mappings);
            if (current == null || profile.KeysFile != null || identity != next)
            {
                Dispose();
                current = GameMount.Open(snapshot, cancellation);
                identity = next;
                Opens++;
            }
            else
                Hits++;

            var result = query(current, () => index ??= new ResourceIndex(current));
            if (current.Info.Partial || profile.KeysFile != null)
                Dispose();
            return result;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        var previous = current;
        index = null;
        current = null;
        previous?.Dispose();
    }
}
