// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Settings;
using SilexGis.Domain.Storage;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Storage;

namespace SilexGis.Infrastructure.Pipelines.Store;

/// <summary>One repository whose builds climbed past a level of its space limit since the last pass.</summary>
public sealed record ProjectStoreCrossing(Guid ProjectId, StorageLevel From, StorageLevel To);

/// <summary>
/// Tells a linked repository's people when its builds fill its space limit: at the warning
/// percentage and when full, once per crossing, so they can stop keeping a build or ask for more
/// room before a build is refused.
/// </summary>
/// <remarks>
/// <para>
/// Who is told: the people who look after the link — its owner, and whoever holds the right to
/// manage its rules (<see cref="PipelineAudience.ManagersAsync"/>). They are the ones who decide
/// which of its builds are kept and who may build it. Full administrators are not told as such: a
/// full repository is its people's to deal with, and a build it refuses tells the administrators
/// by itself.
/// </para>
/// <para>
/// <b>Nobody is told about a cave whose survey they cannot see.</b> A build is a measured drawing of
/// the cave, so its builds' space is the survey's business: each recipient is held to the rule every
/// notice about a repository is (<see cref="PipelineAudience"/>), from their own access as it stands
/// at the pass. The notice points at the cave as a placed cave, so the inbox asks again, when it
/// is opened, whether the cave and its exact position are still theirs to read.
/// </para>
/// <para>
/// The notice level is not told (three quarters is the installation's administrators' concern);
/// it is recorded as normal, so the first message a repository's people get is at the warning.
/// Like <see cref="StorageAlerts"/>, a fall back is recorded silently, so filling up again after
/// room was made is a new crossing; and the recorded level moves only by an update that names the
/// level it moves from, in the transaction that queues the messages, so two passes racing over the
/// same crossing tell it once.
/// </para>
/// <para>
/// A level falls back only once the builds are clearly under its threshold (<see cref="StorageRules.LevelHeldFrom"/>).
/// Room is made before a build down to the limit and no further, and what the build then stores is
/// added to it: a repository in steady use lives just under and just over its limit by turns, and
/// would otherwise be told it is full after every clean-up.
/// </para>
/// </remarks>
public sealed class PipelineProjectStoreAlerts(
    SilexGisDbContext db,
    IAppSettingsService settings,
    PipelineAudience audience,
    IOptions<StorageOptions> storage,
    IOptions<PipelineOptions> pipeline,
    TimeProvider clock)
{
    /// <summary>Measures every linked repository's builds and tells its people about each level crossed upwards since the last pass.</summary>
    public async Task<IReadOnlyList<ProjectStoreCrossing>> CheckAsync(CancellationToken ct = default)
    {
        if (!pipeline.Value.Enabled)
        {
            return [];
        }

        var limits = await settings.GetRepositoryBuildLimitsAsync(ct);
        var thresholds = storage.Value.Thresholds;
        // A repository of a deleted cave is passed over — its crossings are neither told nor
        // recorded — until the cave is restored: its builds stay with it meanwhile, and the
        // administrators' builds page names them as the deleted cave's.
        var projects = await db.PipelineProjects.AsNoTracking()
            .Where(p => db.Features.Any(f => f.Id == p.CaveFeatureId))
            .Select(p => new { p.Id, p.StoreMaxBytes })
            .OrderBy(p => p.Id)
            .ToListAsync(ct);
        var recorded = await db.PipelineProjectStoreStates.AsNoTracking()
            .ToDictionaryAsync(s => s.PipelineProjectId, s => s.Level, ct);

        var crossings = new List<ProjectStoreCrossing>();
        foreach (var project in projects)
        {
            var cap = PipelineStoreCaps.ProjectCap(project.StoreMaxBytes, limits);
            var used = cap is null ? 0 : await PipelineStoreSql.ProjectBytesAsync(db, project.Id, ct);
            var known = recorded.TryGetValue(project.Id, out var last);
            var level = Told(StorageRules.LevelHeldFrom(known ? last : StorageLevel.Normal, used, cap, thresholds));
            if (known ? level == last : level == StorageLevel.Normal)
            {
                // No row is the same as a row at normal: only a level above it is worth a row.
                continue;
            }

            if (await RecordAsync(project.Id, known, last, level, used, cap ?? 0, ct) is { } crossing)
            {
                crossings.Add(crossing);
            }
        }

        return crossings;
    }

    /// <summary>The levels a repository's people are told about: the warning and full; below the warning is normal.</summary>
    private static StorageLevel Told(StorageLevel level) => level >= StorageLevel.Warning ? level : StorageLevel.Normal;

    private async Task<ProjectStoreCrossing?> RecordAsync(
        Guid projectId, bool known, StorageLevel last, StorageLevel level, long used, long cap, CancellationToken ct)
    {
        var at = clock.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!known)
        {
            // A racing pass inserting the same repository fails this save on the key, and its
            // transaction — with any message it queued — goes with it.
            db.PipelineProjectStoreStates.Add(new PipelineProjectStoreState { PipelineProjectId = projectId, Level = level, ChangedAt = at });
        }
        else
        {
            var moved = await db.PipelineProjectStoreStates
                .Where(s => s.PipelineProjectId == projectId && s.Level == last)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Level, level).SetProperty(s => s.ChangedAt, at), ct);
            if (moved == 0)
            {
                // Another pass moved it first and told whatever there was to tell.
                return null;
            }
        }

        var from = known ? last : StorageLevel.Normal;
        ProjectStoreCrossing? crossing = null;
        if (StorageRules.IsReportedCrossing(from, level))
        {
            crossing = new ProjectStoreCrossing(projectId, from, level);
            await TellAsync(projectId, used, cap, ct);
        }

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        db.ChangeTracker.Clear();
        return crossing;
    }

    private async Task TellAsync(Guid projectId, long used, long cap, CancellationToken ct)
    {
        var project = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == projectId, ct);
        var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId, ct);
        if (cave is null)
        {
            return;
        }

        var placeholders = new Dictionary<string, string>
        {
            ["projectName"] = project.Name,
            ["caveName"] = cave.Name ?? string.Empty,
            ["used"] = StorageRules.Describe(used),
            ["cap"] = StorageRules.Describe(cap),
            ["percent"] = StorageRules.PercentOf(used, cap).ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["url"] = $"/caves/{project.CaveFeatureId}",
        };

        foreach (var recipient in await audience.ManagersAsync(project, cave, ct))
        {
            PipelineAudience.Enqueue(
                db,
                recipient,
                NotificationCategory.JobCompleted,
                MessageTemplateCatalog.NotifyPipelineProjectStore,
                placeholders,
                project.CaveFeatureId);
        }
    }
}
