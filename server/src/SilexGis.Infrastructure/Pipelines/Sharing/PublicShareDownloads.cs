// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Options;

namespace SilexGis.Infrastructure.Pipelines.Sharing;

/// <summary>
/// How many files of public shares are being written out at once, for the whole installation. One more
/// than the limit is refused at once rather than queued: a large model fetched by many people at the
/// same time is bounded by this and by the store's own streaming, not by a queue that grows.
/// </summary>
public sealed class PublicShareDownloads(IOptions<PipelineOptions> options)
{
    private readonly int limit = options.Value.EffectivePublicSharingMaxConcurrentDownloads;
    private int running;

    /// <summary>A place for one more download, or null when every place is taken. Disposing it gives the place back, once.</summary>
    public IDisposable? TryEnter()
    {
        if (Interlocked.Increment(ref running) > limit)
        {
            Interlocked.Decrement(ref running);
            return null;
        }

        return new Place(this);
    }

    private sealed class Place(PublicShareDownloads owner) : IDisposable
    {
        private int left;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref left, 1) == 0)
            {
                Interlocked.Decrement(ref owner.running);
            }
        }
    }
}
