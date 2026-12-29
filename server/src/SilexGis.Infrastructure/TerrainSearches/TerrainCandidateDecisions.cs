// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Features;
using SilexGis.Domain.Import;
using SilexGis.Infrastructure.Features;
using SilexGis.Infrastructure.Import;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.TerrainSearches;

/// <summary>What the features made from accepted candidates are given. Private unless the person says otherwise.</summary>
public sealed record TerrainAcceptOptions(
    Visibility Visibility = Visibility.Private, Guid? CavingGroupId = null, bool LocationProtected = false);

/// <summary>A decision that cannot be carried out, with a stable code.</summary>
/// <param name="forbidden">Whether it is refused for want of a right rather than for how things stand.</param>
public sealed class TerrainDecisionException(string code, string message, bool forbidden = false) : Exception(message)
{
    public string Code { get; } = code;

    public bool Forbidden { get; } = forbidden;
}

/// <summary>
/// Carries out what a reviewer decides about the candidates of a search: sets them aside, makes
/// ordinary features of them, and takes those back.
/// </summary>
/// <remarks>
/// <para>
/// <b>Accepting is an ordinary creation</b>, under the same right, the same rules for the group and
/// through the same writer as a feature drawn by hand, and it is filed as an import so that it can
/// be found and undone like one. A depression becomes a sinkhole with the outline that was found. A
/// possible entrance becomes an exploration point at its lowest spot: nobody has stood there, and
/// recording a cave entrance is for somebody who has.
/// </para>
/// <para>
/// <b>It says nothing about what is already there.</b> Accepting a candidate where a sinkhole is
/// recorded makes a second one, silently: a refusal or a warning would tell whoever may not see the
/// first one that it exists. The recorded features a reviewer may place are marked on the list.
/// </para>
/// </remarks>
public sealed class TerrainCandidateDecisions(
    SilexGisDbContext db, FeatureWriteService writer, ImportCommitService imports, IChangeContext changes)
{
    /// <summary>The refusal of an account whose uploads wait for a reviewer.</summary>
    public const string HeldForReviewCode = "terrain_search.uploads_need_review";

    /// <summary>The refusal when the search was undone or added to by another request in the meantime.</summary>
    public const string ChangedCode = "terrain_search.changed";

    /// <summary>The refusal of an undo with nothing to undo.</summary>
    public const string NothingToUndoCode = "terrain_search.nothing_to_undo";

    /// <summary>
    /// Marks candidates new, rejected or unsure. One that has been accepted stays accepted: it has a
    /// feature, which only an undo takes away.
    /// </summary>
    public Task<int> ReviewAsync(
        TerrainSearch search, IReadOnlyCollection<Guid> candidateIds, TerrainCandidateState state, Guid userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (state == TerrainCandidateState.Accepted)
        {
            throw new ArgumentOutOfRangeException(nameof(state), state, "Accepting makes a feature.");
        }

        var cleared = state == TerrainCandidateState.New;
        var by = cleared ? (Guid?)null : userId;
        var at = cleared ? (DateTimeOffset?)null : DateTimeOffset.UtcNow;
        return db.TerrainCandidates
            .Where(c => c.TerrainSearchId == search.Id
                && candidateIds.Contains(c.Id)
                && c.State != TerrainCandidateState.Accepted)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.State, state)
                .SetProperty(c => c.DecidedByUserId, by)
                .SetProperty(c => c.DecidedAt, at), ct);
    }

    /// <summary>Makes a feature of each candidate that has none yet; answers how many were made.</summary>
    /// <exception cref="TerrainDecisionException">The account may not create these features, or the search changed meanwhile.</exception>
    /// <exception cref="FeatureWriteException">A feature was refused; nothing was made.</exception>
    public async Task<int> AcceptAsync(
        TerrainSearch search,
        IReadOnlyCollection<Guid> candidateIds,
        TerrainAcceptOptions options,
        AccessContext ctx,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(search);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(ctx);

        var typeCode = search.Kind == TerrainSearchKind.Entrances
            ? FeatureTypeSeeds.ExplorationPoint
            : FeatureTypeSeeds.Sinkhole;
        var typeId = await db.FeatureTypes.AsNoTracking()
            .Where(t => t.Code == typeCode)
            .Select(t => t.Id)
            .FirstAsync(ct);
        await RequireCreateAsync(ctx, options.CavingGroupId, typeId, ct);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);

        // The hierarchy lock first and the batch before the search, in the order the other writers
        // of imports and their undo take them, so that none of them waits on another in a circle.
        await writer.HoldHierarchyAsync(ct);
        var batch = await HeldBatchAsync(search.Id, ct);
        var row = await db.TerrainSearches.FirstAsync(s => s.Id == search.Id, ct);
        var chosen = await db.TerrainCandidates
            .Where(c => c.TerrainSearchId == search.Id
                && candidateIds.Contains(c.Id)
                && c.State != TerrainCandidateState.Accepted)
            .OrderBy(c => c.Number)
            .ToListAsync(ct);
        if (chosen.Count == 0)
        {
            return 0;
        }

        if (batch is null)
        {
            batch = new ImportBatch
            {
                Source = ImportSource.TerrainSearch,
                ConfirmedByUserId = ctx.UserId,
                Mode = ImportBatchMode.Reviewed,
                Options = JsonSerializer.Serialize(options, JsonSerializerOptions.Web),
            };
            db.ImportBatches.Add(batch);
            row.ImportBatchId = batch.Id;
        }

        changes.Begin(ChangeSource.FileImport, batch.Id);
        var now = DateTimeOffset.UtcNow;
        foreach (var candidate in chosen)
        {
            var feature = new Feature
            {
                FeatureTypeId = typeId,
                Geom = search.Kind == TerrainSearchKind.Entrances ? candidate.LowestPoint : candidate.Outline,
                Properties = search.Kind == TerrainSearchKind.Entrances || options.LocationProtected
                    ? "{}"
                    : SinkholeProperties(candidate),
                OwnerUserId = ctx.UserId,
                CavingGroupId = options.CavingGroupId,
                Visibility = options.Visibility,
                LocationProtected = options.LocationProtected,
            };
            await writer.CreateGenericAsync(feature, [], ct);
            db.ImportBatchItems.Add(new ImportBatchItem
            {
                ImportBatchId = batch.Id,
                FeatureId = feature.Id,
                Action = ImportDecisionAction.Create,
                SourceProperties = Provenance(row, candidate),
            });
            candidate.State = TerrainCandidateState.Accepted;
            candidate.DecidedByUserId = ctx.UserId;
            candidate.DecidedAt = now;
            candidate.FeatureId = feature.Id;
            candidate.ImportBatchId = batch.Id;
        }

        batch.CreatedCount += chosen.Count;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return chosen.Count;
    }

    /// <summary>
    /// Takes back the features made from these candidates, or from all of the search when none are
    /// named, and returns the candidates to the list undecided.
    /// </summary>
    public async Task<int> UndoAsync(
        TerrainSearch search, IReadOnlyCollection<Guid>? candidateIds, Guid userId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (candidateIds is null)
        {
            var whole = await db.ImportBatches
                .FirstOrDefaultAsync(b => b.Id == search.ImportBatchId && b.RevertedAt == null, ct)
                ?? throw NothingToUndo();
            var standing = await db.TerrainCandidates
                .CountAsync(c => c.ImportBatchId == whole.Id && c.State == TerrainCandidateState.Accepted, ct);
            await imports.RevertAsync(whole, userId, ct);
            return standing;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await writer.HoldHierarchyAsync(ct);
        var batch = await HeldBatchAsync(search.Id, ct) ?? throw NothingToUndo();
        var chosen = await db.TerrainCandidates
            .Where(c => c.TerrainSearchId == search.Id
                && candidateIds.Contains(c.Id)
                && c.ImportBatchId == batch.Id
                && c.State == TerrainCandidateState.Accepted)
            .ToListAsync(ct);
        if (chosen.Count == 0)
        {
            throw NothingToUndo();
        }

        changes.Begin(ChangeSource.Undo, batch.Id);
        var made = chosen.Where(c => c.FeatureId is not null).Select(c => c.FeatureId!.Value).ToList();
        foreach (var featureId in made)
        {
            await writer.SoftDeleteAsync(featureId, ct);
        }

        var now = DateTimeOffset.UtcNow;
        var lines = await db.ImportBatchItems
            .Where(i => i.ImportBatchId == batch.Id && i.UndoneAt == null)
            .ToListAsync(ct);
        foreach (var line in lines.Where(l => l.FeatureId is null || made.Contains(l.FeatureId.Value)))
        {
            line.UndoneAt = now;
        }

        foreach (var candidate in chosen)
        {
            Reopen(candidate);
        }

        // With its last line taken back the import is undone, exactly as if it had been undone whole.
        if (lines.TrueForAll(l => l.UndoneAt is not null))
        {
            batch.RevertedAt = now;
            batch.RevertedByUserId = userId;
            (await db.TerrainSearches.FirstAsync(s => s.Id == search.Id, ct)).ImportBatchId = null;
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return chosen.Count;
    }

    /// <summary>
    /// Returns to their lists the candidates whose features an undo of the whole import has just
    /// removed. Called by that undo inside its transaction, wherever it was asked for, and saved
    /// with it.
    /// </summary>
    internal static async Task ReopenAsync(
        SilexGisDbContext db, Guid batchId, IReadOnlySet<Guid> removedFeatureIds, CancellationToken ct)
    {
        var candidates = await db.TerrainCandidates
            .Where(c => c.ImportBatchId == batchId && c.State == TerrainCandidateState.Accepted)
            .ToListAsync(ct);
        foreach (var candidate in candidates.Where(c => c.FeatureId is not { } id || removedFeatureIds.Contains(id)))
        {
            Reopen(candidate);
        }

        foreach (var search in await db.TerrainSearches.Where(s => s.ImportBatchId == batchId).ToListAsync(ct))
        {
            search.ImportBatchId = null;
        }
    }

    private static void Reopen(TerrainCandidate candidate)
    {
        candidate.State = TerrainCandidateState.New;
        candidate.DecidedByUserId = null;
        candidate.DecidedAt = null;
        candidate.FeatureId = null;
        candidate.ImportBatchId = null;
    }

    private async Task RequireCreateAsync(AccessContext ctx, Guid? groupId, long typeId, CancellationToken ct)
    {
        if (groupId is { } group && !CavingGroupBindingRules.MayBind(ctx, AccessDomain.Features, group))
        {
            throw new TerrainDecisionException(
                CavingGroupBindingRules.ForbiddenCode, "You may not file features under that group.", forbidden: true);
        }

        if (!CreateRules.MayCreate(
            ctx,
            AccessDomain.Features,
            AccessTargetFacts.ForCreate(null, [], groupId, FeatureKind.Generic, typeId)))
        {
            throw new TerrainDecisionException(
                CreateRules.ForbiddenCode, "You may not create these features.", forbidden: true);
        }

        // Filed as an import, it would be the one import such an account could land unreviewed.
        if (await UploadReviewHold.AppliesToAsync(db, ctx.UserId, ct))
        {
            throw new TerrainDecisionException(
                HeldForReviewCode,
                "What this account brings in waits for a reviewer, and candidates cannot be held for one yet.",
                forbidden: true);
        }
    }

    /// <summary>The search's import record that is still open, with it and the search locked, or null when it has none.</summary>
    private async Task<ImportBatch?> HeldBatchAsync(Guid searchId, CancellationToken ct)
    {
        var expected = await BatchIdAsync();
        if (expected is { } id)
        {
            await ImportBatchLockSql.LockAsync(db, [id], ct);
        }

        await TerrainSearchSql.LockAsync(db, searchId, ct);
        if (await BatchIdAsync() != expected)
        {
            throw new TerrainDecisionException(ChangedCode, "The search was changed by another request; try again.");
        }

        return expected is null
            ? null
            : await db.ImportBatches.FirstOrDefaultAsync(b => b.Id == expected && b.RevertedAt == null, ct);

        Task<Guid?> BatchIdAsync() => db.TerrainSearches.AsNoTracking()
            .Where(s => s.Id == searchId)
            .Select(s => s.ImportBatchId)
            .FirstOrDefaultAsync(ct);
    }

    private static TerrainDecisionException NothingToUndo() =>
        new(NothingToUndoCode, "Nothing accepted from this search is left to take back.");

    /// <summary>The two figures the sinkhole form keeps; the diameter is that of a circle of the same area.</summary>
    /// <remarks>
    /// Left out of a sinkhole accepted as protected. Whoever may read it sees its properties, and
    /// may be able to search the same elevation: the depth and the width would pick it out of the list.
    /// </remarks>
    private static string SinkholeProperties(TerrainCandidate candidate) =>
        JsonSerializer.Serialize(new Dictionary<string, double>
        {
            ["depth_m"] = Math.Round(candidate.DepthM, 2),
            ["diameter_m"] = Math.Round(2d * Math.Sqrt(candidate.AreaM2 / Math.PI), 1),
        });

    /// <summary>Where a feature came from, kept on its import line after the search itself is gone.</summary>
    /// <remarks>
    /// How the search was made and which of its candidates this was, and nothing that was measured
    /// of the candidate: its figures would find it again in another search of the same ground.
    /// </remarks>
    private static string Provenance(TerrainSearch search, TerrainCandidate candidate) =>
        JsonSerializer.Serialize(
            new
            {
                TerrainSearchId = search.Id,
                Candidate = candidate.Number,
                Kind = candidate.Kind.ToString(),
                search.TerrainBuildId,
                search.ResolutionM,
                search.CellMeters,
                search.ToolVersion,
            },
            JsonSerializerOptions.Web);
}
