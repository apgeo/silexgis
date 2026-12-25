// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Checklists;

/// <summary>A list of things to settle before a party sets off, and the lines on it.</summary>
/// <remarks>
/// <c>Version</c> is filled on the rows of the listing: the entity tag a read of that one list
/// answers with, so an edit or a delete opened from a row sends it as <c>If-Match</c> without
/// reading the list again. An answer about one list leaves it empty and carries the version in
/// its <c>ETag</c> header instead.
/// </remarks>
public sealed record ChecklistDto(
    Guid Id,
    string Title,
    string? Description,
    Guid OwnerUserId,
    Guid? CavingGroupId,
    Visibility Visibility,
    IReadOnlyList<ChecklistItemDto> Items,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? Version = null);

/// <summary>One line, and the identity a confirmation names.</summary>
public sealed record ChecklistItemDto(Guid Id, string Text, int SortOrder);

/// <summary>
/// The trip purposes a delete would leave without a list: how many there are, and the ones this
/// caller may read by name. The two differ for a caller who may not read the purposes — one they
/// cannot see is counted and never named.
/// </summary>
public sealed record ChecklistUseDto(int TripTypeCount, IReadOnlyList<ChecklistUseTripTypeDto> TripTypes);

/// <summary>One purpose that names the list. The code travels because clients word shipped purposes by it.</summary>
public sealed record ChecklistUseTripTypeDto(string Code, string Name);

/// <summary>
/// A line as its author asks for it to be. An id that names a line already on the list keeps
/// that line's confirmations; one that names nothing, or is absent, is a new line.
/// </summary>
public sealed record ChecklistItemRequest(Guid? Id, string Text);

/// <summary>
/// A list as its author asks for it to be, lines included.
/// </summary>
/// <remarks>
/// The lines travel with the list rather than through routes of their own. A list is edited as
/// one thing — text corrected, a line added, the order changed — and splitting that across four
/// requests would let a reader see a list halfway through somebody rewriting it. The order is
/// the order they arrive in, so an author reordering them sends them reordered.
/// </remarks>
public sealed record ChecklistWriteRequest(
    string Title,
    string? Description,
    Guid? CavingGroupId,
    Visibility Visibility,
    IReadOnlyList<ChecklistItemRequest> Items);

public sealed class ChecklistWriteRequestValidator : AbstractValidator<ChecklistWriteRequest>
{
    /// <summary>
    /// Enough lines for any list somebody would actually work through, and a bound so that one
    /// request cannot be used to write an unbounded number of rows.
    /// </summary>
    /// <remarks>
    /// A list is read down by a party before it sets off, and the ones clubs keep on paper run to
    /// a page, ten to thirty lines. Two hundred is several times that, so nobody writing a real
    /// list meets it. It has to stay small because every line comes back with every list in the
    /// listing, unpaged, and every line can carry a confirmation for every trip that uses it.
    /// </remarks>
    public const int MaxItems = 200;

    /// <summary>
    /// How long one line may be: two or three sentences. A line is one thing to settle and is
    /// drawn beside a box to tick; anything longer is an instruction, which belongs in the list's
    /// description or in a document.
    /// </summary>
    public const int MaxLineLength = 500;

    /// <summary>The refusal of a rewrite that names one stored line more than once.</summary>
    public const string LineRepeatedCode = "checklist.line_repeated";

    public ChecklistWriteRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(2000);
        // A value outside the vocabulary is not a narrower audience than the ones in it: the
        // readability walk asks whether the number is at least "any account", so an unknown one
        // reads as world-visible while the surface drawing it has no word for it.
        RuleFor(x => x.Visibility).IsInEnum();
        RuleFor(x => x.Items).NotNull().Must(x => x is null || x.Count <= MaxItems)
            .WithMessage($"A list may hold at most {MaxItems} lines.");
        RuleForEach(x => x.Items).ChildRules(item =>
            item.RuleFor(x => x.Text).NotEmpty().MaximumLength(MaxLineLength));
        // One stored line stands in one place of one list. Named twice, the rewrite would answer
        // the line twice while the store kept it once, at whichever place came last.
        RuleFor(x => x.Items)
            .Must(items => items is null
                || items.Where(i => i.Id is not null).GroupBy(i => i.Id).All(g => g.Count() == 1))
            .WithProblemCode(LineRepeatedCode)
            .WithMessage("A line may appear only once in a list.");
    }
}

/// <summary>
/// Authoring the lists trips work through: anyone may keep their own, and share it as far as
/// its audience says.
/// </summary>
/// <remarks>
/// <para>
/// There is one kind of list. What an administrator publishes for the whole installation is a
/// row created through these same routes with an audience everyone falls inside — no separate
/// shape, no separate route, and nothing that reads a list asks whether it is "the default".
/// </para>
/// <para>
/// The audience is the visibility column and the entries about the row, and there is no
/// capability token: what a visitor with no account may reach is a short named allow-list, and
/// a list of preparations has no reason to join it.
/// </para>
/// <para>
/// Nothing here knows what a trip has settled. How much of a list a party has worked through is
/// read on the trip, is worked out from rows rather than stored, and is never consulted when
/// deciding who may read anything.
/// </para>
/// </remarks>
public static class ChecklistEndpoints
{
    /// <summary>Absent, and unreachable-so, read alike: a refusal never confirms a list exists.</summary>
    public const string NotFoundCode = "checklist.not_found";

    /// <summary>
    /// Trip purposes name the list and the request did not say it knew how many. The answer
    /// carries them as <c>use</c>, a <see cref="ChecklistUseDto"/>.
    /// </summary>
    public const string InUseCode = "checklist.in_use";

    public static RouteGroupBuilder MapChecklistEndpoints(this RouteGroupBuilder api)
    {
        var checklists = api.MapGroup("/checklists").WithTags("Checklists");

        checklists.MapGet("/", ListAsync)
            .WithSummary("The lists this caller may read, lines included.");
        checklists.MapGet("/{id:guid}", GetAsync)
            .WithSummary("One list. Answered as absent where the caller may not read it.");
        checklists.MapPost("/", CreateAsync).WithValidation<ChecklistWriteRequest>()
            .WithSummary("Writes a list; the caller becomes its owner.");
        checklists.MapPut("/{id:guid}", UpdateAsync).WithValidation<ChecklistWriteRequest>()
            .WithSummary("Rewrites a list and its lines (Write permission).");
        checklists.MapDelete("/{id:guid}", DeleteAsync)
            .WithSummary("Deletes a list and its lines (Delete permission). While trip purposes name it, the request must confirm how many it clears.");

        return api;
    }

    private static async Task<Results<Ok<List<ChecklistDto>>, UnauthorizedHttpResult>> ListAsync(
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        // One snapshot for the rows, their lines and their versions: read apart, a rewrite landing
        // between them would pair a list's older lines with its newer version, and an edit opened
        // from that row would then be taken over the rewrite it never saw.
        await using var snapshot = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, ct);
        var lists = await db.Checklists.AsNoTracking()
            .VisibleTo(ctx, AccessDomain.Checklists)
            .OrderBy(x => x.Title)
            .ToListAsync(ct);

        // One query for every line of the page rather than one per list: the lines are read for
        // the whole answer at once, the way anything belonging to a page of rows is.
        List<Guid> ids = [.. lists.Select(x => x.Id)];
        var items = await LinesOfAsync(db, ids, ct);
        var versions = await ConcurrencySql.VersionsAsync(db, VersionedTable.Checklists, ids, ct);
        await snapshot.CommitAsync(ct);
        return TypedResults.Ok(lists
            .Select(x => ToDto(x, items.GetValueOrDefault(x.Id, [])) with
            {
                Version = versions.TryGetValue(x.Id, out var version) ? Concurrency.ETagOf(version) : null,
            })
            .ToList());
    }

    private static async Task<Results<Ok<ChecklistDto>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        Guid id,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var list = await db.Checklists.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (list is null || !(await access.DecideAsync(ctx, AccessAction.Read, list, ct)).Allowed)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        var items = await LinesOfAsync(db, [list.Id], ct);
        await Concurrency.EmitETagAsync(http, db, VersionedTable.Checklists, list.Id, ct);
        return TypedResults.Ok(ToDto(list, items.GetValueOrDefault(list.Id, [])));
    }

    private static async Task<Results<Created<ChecklistDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAsync(
        ChecklistWriteRequest request,
        HttpContext http,
        SilexGisDbContext db,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (!CreateRules.MayCreate(ctx, AccessDomain.Checklists, request.CavingGroupId))
        {
            return ApiProblems.Forbidden(CreateRules.ForbiddenCode);
        }

        if (request.CavingGroupId is not null
            && !CavingGroupBindingRules.MayBind(ctx, AccessDomain.Checklists, request.CavingGroupId.Value))
        {
            return ApiProblems.Forbidden(CavingGroupBindingRules.ForbiddenCode);
        }

        var list = new Checklist { Title = request.Title, OwnerUserId = ctx.UserId };
        Apply(list, request);
        db.Checklists.Add(list);

        var lines = NewLines(list.Id, request.Items);
        db.ChecklistItems.AddRange(lines);
        await db.SaveChangesAsync(ct);

        await Concurrency.EmitETagAsync(http, db, VersionedTable.Checklists, list.Id, ct);
        return TypedResults.Created($"/api/v1/checklists/{list.Id}", ToDto(list, lines));
    }

    private static async Task<Results<Ok<ChecklistDto>, UnauthorizedHttpResult, ProblemHttpResult>> UpdateAsync(
        Guid id,
        ChecklistWriteRequest request,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var list = await db.Checklists.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (list is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (ctx is null || !(await access.DecideAsync(ctx, AccessAction.Write, list, ct)).Allowed)
        {
            return (await access.DecideAsync(ctx, AccessAction.Read, list, ct)).Allowed
                ? ApiProblems.Forbidden()
                : ApiProblems.NotFound(NotFoundCode);
        }

        // The rewrite is whole: every line the request does not name is taken off, and every
        // trip's confirmation of it with it. Made from an old reading, it would take off the lines
        // somebody added since, so it is held to the version it was read at when it names one.
        // Offered rather than required, so a caller that sends none keeps last-write-wins; the
        // row is held either way, and the lines are read under it.
        await using var hold = await Concurrency.HoldIfMatchAsync(
            http, db, VersionedTable.Checklists, list.Id, ct);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        // Decided again on the row as held: its audience, owner and club may have changed meanwhile.
        if (!(await access.DecideAsync(ctx, AccessAction.Write, list, ct)).Allowed)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        // Re-binding on update moves rights exactly as binding on create does: being allowed to
        // write a row is not consent to hand it to a club.
        if (request.CavingGroupId is { } requested
            && requested != list.CavingGroupId
            && !CavingGroupBindingRules.MayBind(ctx, AccessDomain.Checklists, requested))
        {
            return ApiProblems.Forbidden(CavingGroupBindingRules.ForbiddenCode);
        }

        Apply(list, request);

        // Stamped on every rewrite, so the version moves even when only the lines changed: the
        // lines are rows of their own and leave the list's row as it was.
        list.UpdatedAt = DateTimeOffset.UtcNow;

        var existing = await db.ChecklistItems.Where(x => x.ChecklistId == list.Id).ToListAsync(ct);
        var kept = new HashSet<Guid>();
        var lines = new List<ChecklistItem>();
        var order = 0;
        foreach (var wanted in request.Items ?? [])
        {
            // A line named by an id keeps that row, so every confirmation made against it stands.
            // Rewording a line is a correction of the same line, not a different one — and losing
            // the confirmations for a typo fixed the morning of the trip is exactly the failure
            // that makes people stop using the list.
            var row = wanted.Id is { } wantedId
                ? existing.FirstOrDefault(x => x.Id == wantedId)
                : null;
            if (row is null)
            {
                row = new ChecklistItem { ChecklistId = list.Id, Text = wanted.Text };
                db.ChecklistItems.Add(row);
            }

            row.Text = wanted.Text;
            row.SortOrder = order++;
            kept.Add(row.Id);
            lines.Add(row);
        }

        // A line taken off the list takes its confirmations with it, by the reference between
        // them: a confirmation of something that is no longer on the list is not a fact about
        // anything the list measures.
        db.ChecklistItems.RemoveRange(existing.Where(x => !kept.Contains(x.Id)));

        await db.SaveChangesAsync(ct);
        await hold.AnswerAsync(ct);
        return TypedResults.Ok(ToDto(list, lines));
    }

    private static async Task<Results<NoContent, ProblemHttpResult>> DeleteAsync(
        Guid id,
        int? clearsTripTypes,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var list = await db.Checklists.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (list is null)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        // Refused as absent rather than forbidden, so that probing for a list by trying to delete
        // it says no more than reading it does.
        if (ctx is null || !(await access.DecideAsync(ctx, AccessAction.Delete, list, ct)).Allowed)
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        // A purpose that named this list is left naming none, by the reference itself rather than
        // by a statement here: the column is set-null, so the purposes are cleared inside the same
        // transaction as the delete and cannot be cleared by a request that then fails to delete.
        // It is asked about first, below, and never refused for good: a list nobody can delete
        // because a purpose points at it would make an administrator's tidying depend on a
        // reference they may not even be able to see.
        //
        // The lines go with the list, and the confirmations go with the lines. Held to the version
        // it was read at when the caller names one, like the rewrite; offered, not required.
        await using var hold = await Concurrency.HoldIfMatchAsync(
            http, db, VersionedTable.Checklists, list.Id, ct);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        // Confirmed by number rather than by a bare yes: a purpose pointed at the list after the
        // question was drawn is one its reader never agreed to clear, and is asked about again.
        // Read under the held row, which a purpose starting to name the list has to wait for.
        var use = await UseOfAsync(db, ctx, list.Id, ct);
        if (use.TripTypeCount > 0 && clearsTripTypes != use.TripTypeCount)
        {
            return ApiProblems.Conflict(
                InUseCode, "Trip purposes name this checklist; deleting it leaves them naming none.", "use", use);
        }

        db.Checklists.Remove(list);
        await db.SaveChangesAsync(ct);
        await hold.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<ChecklistUseDto> UseOfAsync(
        SilexGisDbContext db, AccessContext ctx, Guid checklistId, CancellationToken ct)
    {
        var naming = await db.TripTypes.AsNoTracking()
            .Where(x => x.DefaultChecklistId == checklistId)
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .Select(x => new ChecklistUseTripTypeDto(x.Code, x.Name))
            .ToListAsync(ct);
        var mayName = AccessEvaluator.Decide(ctx, AccessDomain.Taxonomies, AccessAction.Read, null).Allowed;
        return new ChecklistUseDto(naming.Count, mayName ? naming : []);
    }

    private static async Task<Dictionary<Guid, List<ChecklistItem>>> LinesOfAsync(
        SilexGisDbContext db, IReadOnlyList<Guid> checklistIds, CancellationToken ct)
    {
        if (checklistIds.Count == 0)
        {
            return [];
        }

        var rows = await db.ChecklistItems.AsNoTracking()
            .Where(x => checklistIds.Contains(x.ChecklistId))
            .OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .ToListAsync(ct);
        return rows.GroupBy(x => x.ChecklistId).ToDictionary(g => g.Key, g => g.ToList());
    }

    private static List<ChecklistItem> NewLines(Guid checklistId, IReadOnlyList<ChecklistItemRequest>? items)
    {
        var order = 0;
        return [.. (items ?? []).Select(x => new ChecklistItem
        {
            ChecklistId = checklistId,
            Text = x.Text,
            SortOrder = order++,
        })];
    }

    private static void Apply(Checklist list, ChecklistWriteRequest request)
    {
        list.Title = request.Title;
        list.Description = request.Description;
        list.CavingGroupId = request.CavingGroupId;
        list.Visibility = request.Visibility;
    }

    private static ChecklistDto ToDto(Checklist list, IReadOnlyList<ChecklistItem> items) => new(
        list.Id,
        list.Title,
        list.Description,
        list.OwnerUserId,
        list.CavingGroupId,
        list.Visibility,
        [.. items.Select(x => new ChecklistItemDto(x.Id, x.Text, x.SortOrder))],
        list.CreatedAt,
        list.UpdatedAt);
}
