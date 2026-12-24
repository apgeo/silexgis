// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Options;

namespace SilexGis.Infrastructure.Pipelines.Sharing;

/// <summary>
/// How many files of public shares are being written out at once, for the whole installation and for
/// each client address. One more than either limit is refused at once rather than queued: a large
/// model fetched by many people at the same time is bounded by this and by the store's own streaming,
/// not by a queue that grows, and one address cannot take every place by opening downloads it never
/// reads.
/// </summary>
public sealed class PublicShareDownloads(IOptions<PipelineOptions> options)
{
    private readonly int limit = options.Value.EffectivePublicSharingMaxConcurrentDownloads;
    private readonly int perAddress = options.Value.EffectivePublicSharingMaxConcurrentDownloadsPerAddress;
    private readonly ConcurrentDictionary<string, int> byAddress = new(StringComparer.Ordinal);
    private int running;

    /// <summary>
    /// A place for one more download from <paramref name="address"/>, or null when every place is taken,
    /// or every place that address may hold. Disposing it gives the place back, once. Requests with no
    /// address are counted as one address.
    /// </summary>
    public IDisposable? TryEnter(IPAddress? address)
    {
        var key = address?.ToString() ?? string.Empty;
        if (byAddress.AddOrUpdate(key, 1, (_, n) => n + 1) > perAddress)
        {
            Leave(key);
            return null;
        }

        if (Interlocked.Increment(ref running) > limit)
        {
            Interlocked.Decrement(ref running);
            Leave(key);
            return null;
        }

        return new Place(this, key);
    }

    private void Leave(string key)
    {
        // A count that reaches zero is removed only while it is still zero, so a concurrent entry is
        // never lost and the map holds only addresses that are downloading.
        var now = byAddress.AddOrUpdate(key, 0, (_, n) => n - 1);
        if (now <= 0)
        {
            byAddress.TryRemove(new KeyValuePair<string, int>(key, now));
        }
    }

    private sealed class Place(PublicShareDownloads owner, string key) : IDisposable
    {
        private int left;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref left, 1) == 0)
            {
                Interlocked.Decrement(ref owner.running);
                owner.Leave(key);
            }
        }
    }
}
