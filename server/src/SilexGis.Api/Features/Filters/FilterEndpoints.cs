// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using SilexGis.Api.ActivityLog;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Filters;
using SilexGis.Infrastructure.Filters;

namespace SilexGis.Api.Features.Filters;

/// <summary>
/// One way to ask what this installation holds, across every kind of thing it holds.
/// </summary>
/// <remarks>
/// <para>
/// The alternative was a filter per list screen, which is what was here before: each page with its
/// own parameters, its own idea of what "search" meant, and its own opportunity to forget a
/// visibility check. One route means one place where a question is validated, compiled and composed
/// around what the caller may see — and one place to read when somebody asks whether a filter can
/// be used to learn something it should not.
/// </para>
/// <para>
/// Nothing here decides what any caller may see. Each world does that for its own rows, and the
/// order in which that happens is fixed by the base they all share; this route checks the question
/// is well formed and hands it on.
/// </para>
/// </remarks>
public static class FilterEndpoints
{
    /// <summary>
    /// Above this many worlds a request stops counting.
    /// </summary>
    /// <remarks>
    /// A count is a whole pass over a world; asking for nine at once is nine of them for a number
    /// nobody reads, since a screen showing nine kinds of result has no room to show a total beside
    /// each. Two is where a person is still comparing "how many of these against how many of those",
    /// which is the case where the number is worth what it costs.
    /// </remarks>
    private const int CountingWorldLimit = 2;

    public static RouteGroupBuilder MapFilterEndpoints(this RouteGroupBuilder api)
    {
        var filters = api.MapGroup("/filters").WithTags("Filters");

        filters.MapGet("/vocabulary", VocabularyAsync)
            .WithSummary("What each kind of object can be filtered by, and the limits on a filter.");

        filters.MapPost("/query", QueryAsync)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .WithSummary(
                "Runs a filter across the kinds of object it names. Refused with 400 for a filter it "
                + "cannot read or run — among them a place to measure from that is missing, nested, "
                + "too large or not an outline.");

        filters.MapPost("/resolve", ResolveAsync)
            .WithValidation<FilterResolveRequest>()
            .WithSummary("Describes rows named by id, for a control showing an existing choice.");

        return api;
    }

    private static async Task<Results<Ok<FilterVocabularyResponse>, ProblemHttpResult>> VocabularyAsync(
        FilterWorldRegistry registry,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return ApiProblems.Forbidden();
        }

        var worlds = await registry.VocabulariesAsync(ctx, ct);
        return TypedResults.Ok(new FilterVocabularyResponse(
            [.. worlds.Select(ToDto)], LimitsFor(registry.WithLimits(FeatureFilterFields.Vocabulary))));
    }

    private static async Task<Results<Ok<FilterQueryResponse>, ProblemHttpResult>> QueryAsync(
        FilterQueryRequest request,
        HttpContext http,
        FilterWorldRegistry registry,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return ApiProblems.Forbidden();
        }

        var document = request.Document;
        if (document is null)
        {
            return ApiProblems.BadRequest("filter.malformed", "A filter has to say what it is about.");
        }

        // A body that parsed with a member missing — a group without its list, a value without
        // its payload — is refused as unreadable, the same as a link token with the same hole.
        if (!FilterValidation.IsWellFormed(document))
        {
            return ApiProblems.BadRequest("filter.malformed", "This filter could not be read.");
        }

        ActivityItems.SearchedFor(http, ActivitySearches.WordsOf(document));

        // Validated against the vocabularies this caller may ask about, not against a global list.
        // A world absent from theirs is refused in the same words as a world that does not exist,
        // so a refusal never distinguishes "not for you" from "no such thing".
        var vocabularies = (await registry.VocabulariesAsync(ctx, ct))
            .ToDictionary(v => v.World, StringComparer.Ordinal);

        // The proximity anchor is the request's own and is checked here, not with the document:
        // a saved document never holds one and is given one by whoever runs it.
        var errors = FilterValidation.Validate(document, vocabularies)
            .Concat(SpatialConditions.ProximityProblems(document, vocabularies))
            .ToList();
        if (errors.Count > 0)
        {
            return SurfaceFilterProblems.Invalid(errors);
        }

        var (page, pageSize) = Paging.Normalize(request.Page, request.PageSize);
        // The request may lower this and never raise it: a caller who could ask for counting past
        // the ceiling would have back the arithmetic the ceiling exists to prevent.
        var counted = request.Count && document.Scope.Count <= CountingWorldLimit;

        // Taken in long and held below the int ceiling with room for one page more: a world adds
        // the page size to the offset (to know how many rows a proximity page needs), and an
        // offset that wrapped negative would reach the database as an OFFSET it refuses. A page
        // that far past the end is simply empty.
        var skip = (int)Math.Min((long)(page - 1) * pageSize, int.MaxValue - pageSize);

        var results = new List<FilterWorldResultDto>(document.Scope.Count);
        try
        {
            foreach (var scope in document.Scope)
            {
                // Present: validation refused any world this caller cannot ask about.
                var world = registry.Find(scope.World)!;
                // Only a world that ranks by distance is handed what to rank from; the others
                // answer in their own order, as they would for any sort they do not declare.
                var ranks = document.Sort == SortKey.Proximity
                    && vocabularies[scope.World].Supports(SortKey.Proximity);
                var answer = await world.QueryAsync(
                    new WorldQuery(
                        ctx,
                        scope.Where,
                        document.Sort,
                        document.Descending,
                        ranks ? document.Anchor : null,
                        skip,
                        pageSize,
                        counted),
                    ct);

                results.Add(new FilterWorldResultDto(
                    scope.World,
                    [.. answer.Hits.Select(ToDto)],
                    answer.Total));
            }
        }
        catch (FilterRefusedException refused)
        {
            // A spatial condition whose anchor this caller cannot use: refused as a whole, never
            // answered with the condition left out.
            return ApiProblems.BadRequest(refused.Code, refused.Detail);
        }

        return TypedResults.Ok(new FilterQueryResponse(results, page, pageSize, counted));
    }

    /// <summary>
    /// Describes rows somebody already chose.
    /// </summary>
    /// <remarks>
    /// The same walk as a query, narrowed to the named rows, so a control showing a saved choice
    /// cannot become a way to confirm that a row exists. An id the caller may not see comes back
    /// missing rather than refused — a refusal would answer the question the omission avoids, and
    /// the number returned is therefore never a count of what is there.
    /// </remarks>
    private static async Task<Results<Ok<IReadOnlyList<FilterHitDto>>, ProblemHttpResult>> ResolveAsync(
        FilterResolveRequest request,
        FilterWorldRegistry registry,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return ApiProblems.Forbidden();
        }

        // The validator has refused a world that does not exist and a list over the bound.
        var world = registry.Find(request.World ?? string.Empty);
        if (world is null)
        {
            return ApiProblems.BadRequest(FilterResolveRequestValidator.UnknownWorldCode);
        }

        var ids = (request.Ids ?? []).Distinct().ToArray();
        if (ids.Length == 0)
        {
            return TypedResults.Ok<IReadOnlyList<FilterHitDto>>([]);
        }

        var answer = await world.QueryAsync(
            new WorldQuery(
                ctx,
                Where: null,
                SortKey.Updated,
                Descending: true,
                Anchor: null,
                Skip: 0,
                Take: ids.Length,
                WantTotal: false,
                Ids: ids),
            ct);

        return TypedResults.Ok<IReadOnlyList<FilterHitDto>>([.. answer.Hits.Select(ToDto)]);
    }

    private static FilterWorldVocabularyDto ToDto(WorldVocabulary vocabulary) =>
        new(vocabulary.World,
            vocabulary.LabelKey,
            // The operator list travels with each field rather than being looked up from the kind
            // on the far side, so there is one table and the builder cannot drift from it.
            [.. vocabulary.Fields.Select(f => new FilterFieldDto(
                f.Key,
                f.LabelKey,
                f.Kind,
                f.Operators,
                f.Options,
                f.Label,
                f.Requires is { } r ? new FilterFieldRequirementDto(r.Field, r.Value) : null))],
            vocabulary.Sorts);

    private static FilterHitDto ToDto(FilterHit hit) =>
        new(hit.World, hit.Id, hit.Title, hit.Subtitle, hit.Symbol, hit.Placeable,
            hit.Matched is { } m ? new FilterHitMatchDto(m.Field, m.Text) : null);

    // The radius ceiling read off a vocabulary the registry stamped, so the published number is the
    // one every validator reads.
    private static FilterLimitsDto LimitsFor(WorldVocabulary stamped) => new(
        FilterValidation.MaxNodes,
        FilterValidation.MaxDepth,
        FilterValidation.MaxValuesPerCondition,
        FilterValidation.MaxWorlds,
        FilterValidation.MaxTextValueLength,
        Paging.MaxPageSize,
        stamped.MaxRadiusMeters);
}
