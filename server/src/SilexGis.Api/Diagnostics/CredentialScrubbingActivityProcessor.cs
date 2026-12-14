// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using OpenTelemetry;

namespace SilexGis.Api.Diagnostics;

/// <summary>
/// Takes the credential out of every address a trace span carries before the span is exported.
/// </summary>
/// <remarks>
/// <para>
/// <b>A span is a request log by another name.</b> The server span of a request records its path
/// (<c>url.path</c>), and a client span the address it called (<c>url.full</c>) — and some of this
/// application's addresses are the whole of a caller's claim: a follow link for a published trip,
/// a feature, view or album share, an upload's result page, a calendar feed. The request log is
/// scrubbed of them; a trace sent to a collector next to it, unscrubbed, would be the same list of
/// live credentials in a second place, and usually a less guarded one.
/// </para>
/// <para>
/// <b>Why a processor over every string attribute rather than a hook on each instrumentation.</b>
/// The ASP.NET Core and HttpClient instrumentations each offer an enrich callback, but each names
/// its own attributes, the attribute names have changed between versions of the conventions, and
/// the database driver and any later instrumentation offer nothing of the kind. A processor sees
/// every span from every source after its instrumentation has finished with it and before the
/// exporter is handed it, so a credential-bearing address is caught whichever attribute it went
/// into — including one added by an instrumentation that does not exist yet. The display name is
/// scrubbed too: a request that matched no route is named by its method alone today, but that is a
/// convention of the instrumentation, not a promise.
/// </para>
/// <para>
/// <b>Cost.</b> Runs once per finished span. <see cref="CredentialUrlScrubber.Scrub"/> returns the
/// same instance for a value with nothing to take out after a handful of ordinal comparisons, and
/// a tag is only rewritten when it changed, so a span with no credential in it is not touched.
/// </para>
/// <para>
/// <b>Outgoing calls keep only where they went.</b> An outgoing HTTP span's <c>url.full</c> is cut
/// to its origin — scheme, host and port. The paths are other services' paths, whose shapes this
/// application does not own: a photo library's picture address carries a token good for every
/// picture in the library as a path segment, which is why those clients' own log lines are switched
/// off. A table of other services' credential shapes would be complete only until the next
/// integration; the origin, the method, the status and the timing answer what an operator asks of
/// an outgoing call, which is which service was slow or failing.
/// </para>
/// <para>
/// <b>What it leaves.</b> The query string of a server or client span is already replaced with
/// <c>Redacted</c> values by the instrumentations' defaults, and this leaves that in place. The
/// status description is scrubbed like an attribute. A span's events cannot be: an event's
/// attributes are fixed once it is added. The one event recorded in practice is the database
/// driver's record of a failed command — the exception's type, message and stack — which is sent
/// as written, and can quote a value the database refused, exactly as the console log does.
/// </para>
/// </remarks>
public sealed class CredentialScrubbingActivityProcessor : BaseProcessor<Activity>
{
    /// <inheritdoc />
    public override void OnEnd(Activity data)
    {
        if (data.Kind == ActivityKind.Client && data.GetTagItem(UrlFull) is string full)
        {
            data.SetTag(UrlFull, Origin(full));
        }

        if (data.StatusDescription is { } description
            && CredentialUrlScrubber.Scrub(description) is { } scrubbedDescription
            && !ReferenceEquals(scrubbedDescription, description))
        {
            data.SetStatus(data.Status, scrubbedDescription);
        }

        var name = CredentialUrlScrubber.Scrub(data.DisplayName);
        if (!ReferenceEquals(name, data.DisplayName) && name is not null)
        {
            data.DisplayName = name;
        }

        // Collected first and written after: setting a tag while enumerating the span's tag list
        // would change the list under the enumerator.
        List<KeyValuePair<string, string>>? changed = null;
        foreach (var tag in data.TagObjects)
        {
            if (tag.Value is not string value)
            {
                continue;
            }

            var scrubbed = CredentialUrlScrubber.Scrub(value);
            if (!ReferenceEquals(scrubbed, value) && scrubbed is not null)
            {
                (changed ??= []).Add(new(tag.Key, scrubbed));
            }
        }

        if (changed is null)
        {
            return;
        }

        foreach (var (key, value) in changed)
        {
            data.SetTag(key, value);
        }
    }

    private const string UrlFull = "url.full";

    /// <summary>
    /// The scheme, host and port of an address, or a fixed word when it is not one. Built from the
    /// authority rather than with <c>GetLeftPart</c>, which keeps a <c>user:password@</c> part.
    /// </summary>
    private static string Origin(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? $"{uri.Scheme}://{uri.Authority}"
            : "[unparsed address]";
}
