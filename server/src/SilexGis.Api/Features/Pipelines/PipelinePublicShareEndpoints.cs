// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using SilexGis.Api.Common;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Sharing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// A linked repository's public share as anybody holding its address reads it: the page's answer and
/// each of its files, one by one or all as one zip. The only routes of the pipeline feature that need no session.
/// </summary>
/// <remarks>
/// <para>
/// Every route calls <see cref="PipelineShareGate"/> on every request — a file's route never trusts
/// that the page was just served, each range request of a file passes it again, and the zip asks it
/// again before each file it holds — and every
/// refusal is one status, one code and one body, whatever step refused: a token of any form or
/// length, a slug with a slash, a share of a protected cave, the feature switched off. Neither route
/// parameter has a constraint and nothing is validated before the gate, so none of them can be told
/// apart by a 400.
/// </para>
/// <para>
/// No address that outlives a withdrawal is handed out: a file is streamed from the build store on
/// the request that asked for it, so a withdrawn share's files stop at the next request. Nothing is
/// cached by the browser or a proxy, and nothing asks to be indexed.
/// </para>
/// </remarks>
internal static class PipelinePublicShareEndpoints
{
    /// <summary>The page's rate-limit policy.</summary>
    public const string PagePolicy = "public-build-share";

    /// <summary>The files' rate-limit policy, counted apart: one file fetched in ranges is many requests.</summary>
    public const string FilePolicy = "public-build-share-file";

    /// <summary>The page's requests a minute per address, by key.</summary>
    public const string PageLimitKey = "Pipeline:PublicSharingRateLimitPerMinute";

    /// <summary>The files' requests a minute per address, by key.</summary>
    public const string FileLimitKey = "Pipeline:PublicSharingFileRateLimitPerMinute";

    /// <summary>Asks a crawler that reaches either route not to index it nor follow it.</summary>
    public const string RobotsHeader = "X-Robots-Tag";

    public const string RobotsValue = "noindex, nofollow";

    public const string NoStore = "no-store";

    /// <summary>How long a download turned away for being one too many is told to wait.</summary>
    private const string RetryAfterSeconds = "5";

    internal static RouteGroupBuilder MapPipelinePublicShareEndpoints(this RouteGroupBuilder api)
    {
        // Not inside the slice's own filter, which answers a switched-off feature with a code of its
        // own: here that would be a second refusal a visitor could tell apart.
        var group = api.MapGroup("/public/builds")
            .WithTags("Pipelines")
            .AllowAnonymous()
            .AddEndpointFilter<PublicBuildShareFilter>();
        group.MapGet("/{token}", PageAsync)
            .WithName("publicBuildShare")
            .RequireRateLimiting(PagePolicy)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithSummary("A public share of a linked repository's published files: its title, its text, the caves' names and each file. One not-found answers every refusal.");
        group.MapGet("/{token}/files/{slug}", FileAsync)
            .WithName("publicBuildShareFile")
            .RequireRateLimiting(FilePolicy)
            .Produces(StatusCodes.Status200OK, contentType: PipelineRunEndpoints.ArtefactContentType)
            .Produces(StatusCodes.Status304NotModified)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithSummary("The newest published file of one item of a public share, as an attachment of bytes tagged by its hash; ranges are honoured. The same not-found as the page answers every refusal.");
        group.MapGet("/{token}/archive", ArchiveAsync)
            .WithName("publicBuildShareArchive")
            .RequireRateLimiting(FilePolicy)
            .Produces(StatusCodes.Status200OK, contentType: PublicShareArchive.ContentType)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .WithSummary("Every file of a public share as one zip, streamed; a file that is shared no longer is left out and named in a text inside. Counted and limited as one download. The same not-found as the page answers every refusal, and a share whose page offers no zip: one of a single file, or whose files are together over the server's limit.");
        return api;
    }

    /// <summary>The one refusal of every route.</summary>
    internal static ProblemHttpResult NotFound() => ApiProblems.NotFound(DataOutCodes.Share.NotFound);

    private static async Task<Results<Ok<PublicBuildShareDto>, ProblemHttpResult>> PageAsync(
        string token, PipelineShareGate gate, IConfiguration configuration, IOptions<PipelineOptions> options, CancellationToken ct)
    {
        var (answer, share) = await gate.ResolveAsync(token, ct);
        if (answer != ShareAnswer.Open || share is null)
        {
            return NotFound();
        }

        var address = NotificationLinks.SiteUrl(configuration) + "/api/v1/public/builds/" + Uri.EscapeDataString(token);
        var files = address + "/files/";
        return TypedResults.Ok(new PublicBuildShareDto(
            share.Share.Title,
            share.Share.Text,
            share.CaveNames,
            [.. share.Items.Select(i => new PublicBuildShareItemDto(
                i.Item.Slug,
                i.Item.Label ?? PipelineRunEndpoints.FileNameOf(i.File.Path),
                PipelineRunEndpoints.FileNameOf(i.File.Path),
                i.File.SizeBytes,
                i.File.Sha256,
                i.ReleaseNumber,
                i.PublishedAt,
                files + Uri.EscapeDataString(i.Item.Slug)))],
            share.Share.ExpiresAt,
            share.Fixed is { } version ? new PublicBuildShareVersionDto(version.ReleaseNumber, version.PublishedAt, version.NewerExists) : null,
            PublicShareArchive.SizeOf(share, options.Value.EffectivePublicSharingMaxArchiveBytes) is { } bytes
                ? new PublicBuildShareArchiveDto(address + "/archive", bytes)
                : null));
    }

    private static async Task<IResult> FileAsync(
        string token,
        string slug,
        PipelineShareGate gate,
        PublicShareDownloads downloads,
        SilexGisDbContext db,
        PipelineArtefactStore store,
        IOptions<PipelineOptions> options,
        HttpContext http,
        CancellationToken ct)
    {
        var (answer, share) = await gate.ResolveAsync(token, ct);
        var item = answer == ShareAnswer.Open ? share?.Items.FirstOrDefault(i => string.Equals(i.Item.Slug, slug, StringComparison.Ordinal)) : null;
        if (item is null)
        {
            return NotFound();
        }

        if (Occupy(http, downloads, options.Value) is { } busy)
        {
            return busy;
        }

        var served = await PipelineReleaseEndpoints.ServeAsync(
            http, db, store, item.Published, ct, namesCommit: false, notFoundCode: DataOutCodes.Share.NotFound, cacheControl: NoStore);
        return served.Result;
    }

    private static async Task<IResult> ArchiveAsync(
        string token,
        PipelineShareGate gate,
        PublicShareDownloads downloads,
        PipelineArtefactStore store,
        IOptions<PipelineOptions> options,
        HttpContext http,
        CancellationToken ct)
    {
        var maxBytes = options.Value.EffectivePublicSharingMaxArchiveBytes;
        var (answer, share) = await gate.ResolveAsync(token, ct);
        if (answer != ShareAnswer.Open || share is null || PublicShareArchive.SizeOf(share, maxBytes) is null)
        {
            return NotFound();
        }

        if (Occupy(http, downloads, options.Value) is { } busy)
        {
            return busy;
        }

        // The zip writer ends each entry, and the archive's directory, with synchronous writes even
        // through its asynchronous calls, which the web server refuses by default. Allowed for this
        // one answer: the alternative is to assemble the whole archive on disk first.
        if (http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpBodyControlFeature>() is { } control)
        {
            control.AllowSynchronousIO = true;
        }

        http.Response.Headers.XContentTypeOptions = "nosniff";
        var archive = new PublicShareArchive(gate, store);
        return TypedResults.Stream(
            body => archive.WriteAsync(token, share, maxBytes, body, ct), PublicShareArchive.ContentType, PublicShareArchive.NameOf(share));
    }

    /// <summary>
    /// Takes one download's place for the request, and the time a download may last; the refusal when
    /// every place is taken. Both are given back when the answer has been written out, or the request
    /// ends any other way.
    /// </summary>
    private static ProblemHttpResult? Occupy(HttpContext http, PublicShareDownloads downloads, PipelineOptions options)
    {
        if (downloads.TryEnter(http.Connection.RemoteIpAddress) is not { } place)
        {
            http.Response.Headers[HeaderNames.RetryAfter] = RetryAfterSeconds;
            return TypedResults.Problem(statusCode: StatusCodes.Status429TooManyRequests);
        }

        http.Response.RegisterForDispose(place);

        // A reader slower than the limit is cut off, so a place is never held for as long as somebody
        // cares to keep a connection open. Disposed with the request, which stops the timer.
        var limit = new CancellationTokenSource(options.EffectivePublicSharingMaxDownload);
        limit.Token.Register(http.Abort);
        http.Response.RegisterForDispose(limit);
        return null;
    }
}

/// <summary>
/// The public share routes' own switch: not found, with the share's one refusal, while the pipeline
/// feature or public sharing is switched off. Marks every answer of these routes — refusals too, so
/// they stay identical — as not to be stored and not to be indexed.
/// </summary>
internal sealed class PublicBuildShareFilter(IOptionsMonitor<PipelineOptions> options) : IEndpointFilter
{
    public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var headers = context.HttpContext.Response.Headers;
        headers.CacheControl = PipelinePublicShareEndpoints.NoStore;
        headers[PipelinePublicShareEndpoints.RobotsHeader] = PipelinePublicShareEndpoints.RobotsValue;
        return options.CurrentValue is { Enabled: true, PublicSharing: true }
            ? next(context)
            : ValueTask.FromResult<object?>(PipelinePublicShareEndpoints.NotFound());
    }
}

/// <summary>What the rate limiter adds to a refused request of the public share routes.</summary>
internal static class PublicBuildShareLimits
{
    /// <summary>When the refused request was one of the share routes': when to come back, and the same two marks as every answer of theirs.</summary>
    internal static void Rejected(Microsoft.AspNetCore.RateLimiting.OnRejectedContext context)
    {
        var http = context.HttpContext;
        var policy = http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName;
        if (policy is not (PipelinePublicShareEndpoints.PagePolicy or PipelinePublicShareEndpoints.FilePolicy))
        {
            return;
        }

        if (context.Lease.TryGetMetadata(System.Threading.RateLimiting.MetadataName.RetryAfter, out var retryAfter))
        {
            http.Response.Headers[HeaderNames.RetryAfter] =
                Math.Max(1, (long)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        http.Response.Headers.CacheControl = PipelinePublicShareEndpoints.NoStore;
        http.Response.Headers[PipelinePublicShareEndpoints.RobotsHeader] = PipelinePublicShareEndpoints.RobotsValue;
    }
}
