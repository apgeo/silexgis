// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>What a change of a link's source or settings did to its automatic publishing.</summary>
public enum AutoPublishChange
{
    /// <summary>Nothing: it publishes by hand, or the change was made by the account it runs as.</summary>
    Unchanged,

    /// <summary>It was switched off: the change was made by somebody who could not publish it themselves.</summary>
    SwitchedOff,

    /// <summary>It now runs as the account that made the change, which could publish every target itself.</summary>
    TakenOver,

    /// <summary>
    /// It runs as before, in the name of the account that bound a target to another cave, but what
    /// that account had agreed to it creating is cleared: it was agreed for the caves the link fed then.
    /// </summary>
    PowersCleared,
}

/// <summary>
/// The one rule for a change of what a linked repository builds while its builds are published
/// automatically: called by every route that changes the link's source or its settings.
/// </summary>
/// <remarks>
/// <para>
/// Automatic publishing writes the cave in one person's name, with the powers that person agreed
/// to. Editing a link's settings is Write on the link, which every editor and every member of its
/// club holds; without this rule somebody else's change of what is compiled, from where and into
/// what would be published in that person's name with nobody looking. So a change by anybody else
/// either moves the name to them — when they could publish every target themselves, and then with
/// no power agreed, so the first release that needs one waits for them — or switches automatic
/// publishing off. The person it ran as is told either way, and the audit trail keeps the change.
/// </para>
/// <para>
/// A pipeline file kept in the repository changes by a commit, not by a route, and nobody in
/// SilexGIS made that change: this rule cannot see it. What bounds that is that automatic
/// publishing creates nothing new after its first publication.
/// </para>
/// </remarks>
public sealed class PipelineAutoPublish(
    SilexGisDbContext db,
    PublisherFitness fitness,
    PipelineAudience audience,
    TimeProvider clock)
{
    /// <summary>The audit trail's name for a linked repository.</summary>
    public const string AuditEntityType = nameof(PipelineProject);

    /// <summary>What the answer of a route that changed the link says happened to automatic publishing.</summary>
    public static string Word(AutoPublishChange change) => change switch
    {
        AutoPublishChange.SwitchedOff => "switchedOff",
        AutoPublishChange.TakenOver => "takenOver",
        AutoPublishChange.PowersCleared => "powersCleared",
        _ => "unchanged",
    };

    /// <summary>
    /// Applies the rule to <paramref name="project"/>, tracked and already holding the change
    /// <paramref name="callerId"/> made, before it is saved; the caller saves. The notice and the
    /// audit row are added to the same save.
    /// </summary>
    public async Task<AutoPublishChange> OnDefinitionChangeAsync(PipelineProject project, Guid callerId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.PublishMode == PipelinePublishMode.Manual || project.AutoPublishBy == callerId)
        {
            return AutoPublishChange.Unchanged;
        }

        var before = project.AutoPublishBy;
        var mode = project.PublishMode;
        AutoPublishChange change;
        if (await fitness.CheckAsync(callerId, project, release: null, targets: null, ct) == PublisherVerdict.Fit)
        {
            project.AutoPublishBy = callerId;
            project.AutoPublishSince = clock.GetUtcNow();
            change = AutoPublishChange.TakenOver;
        }
        else
        {
            project.PublishMode = PipelinePublishMode.Manual;
            project.AutoPublishBy = null;
            project.AutoPublishSince = null;
            change = AutoPublishChange.SwitchedOff;
        }

        // The new name agreed to nothing; a name taken away takes its agreement with it.
        project.AutoPublishPowers = [];

        db.AuditEntries.Add(new AuditEntry
        {
            UserId = callerId,
            Action = AuditActions.PermissionChanged,
            EntityType = AuditEntityType,
            EntityId = project.Id.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, string?>>
            {
                ["publishMode"] = new() { ["old"] = mode.ToString(), ["new"] = project.PublishMode.ToString() },
                ["autoPublishBy"] = new() { ["old"] = before?.ToString(), ["new"] = project.AutoPublishBy?.ToString() },
            }),
        });

        if (before is { } told)
        {
            await TellAsync(told, project, change, ct);
        }

        return change;
    }

    /// <summary>
    /// <see cref="OnDefinitionChangeAsync"/> for a binding of one of the link's targets, which also
    /// changes which caves automatic publishing writes. Bound to another cave by the very account
    /// it runs as, the name stays, but the powers that account agreed to — creating documents, sheets
    /// and layers, writing the cave record — were agreed for the caves the link fed then, and are
    /// cleared, so the first release that needs one in the new cave waits for the account to agree
    /// again. The caller saves.
    /// </summary>
    /// <param name="toAnotherCave">Whether the target is bound to a cave other than the link's own, not unbound back to it.</param>
    public async Task<AutoPublishChange> OnBindingAsync(PipelineProject project, Guid callerId, bool toAnotherCave, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var change = await OnDefinitionChangeAsync(project, callerId, ct);
        if (change != AutoPublishChange.Unchanged
            || !toAnotherCave
            || project.PublishMode == PipelinePublishMode.Manual
            || project.AutoPublishPowers.Length == 0)
        {
            return change;
        }

        var before = project.AutoPublishPowers;
        project.AutoPublishPowers = [];
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = callerId,
            Action = AuditActions.PermissionChanged,
            EntityType = AuditEntityType,
            EntityId = project.Id.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, string?>>
            {
                ["autoPublishPowers"] = new() { ["old"] = string.Join(",", before), ["new"] = string.Empty },
            }),
        });
        return AutoPublishChange.PowersCleared;
    }

    /// <summary>
    /// Sets how <paramref name="project"/> (tracked) publishes, as <paramref name="callerId"/> asked
    /// through the mode route, whose rights the route has decided: by hand clears the name, the time
    /// and the powers; either automatic mode puts them in the caller's name from now, with the
    /// powers they agreed to. Either way a pause is cleared — choosing again is the decision a pause
    /// waits for. An audit row records a change of the mode or of its name, and the account it ran as
    /// is told when somebody else switched it off or took it over; the caller saves.
    /// Answers whether anything changed.
    /// </summary>
    public async Task<bool> SetModeAsync(
        PipelineProject project, PipelinePublishMode mode, Guid callerId, IReadOnlyCollection<string> powers, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(powers);
        var beforeMode = project.PublishMode;
        var beforeBy = project.AutoPublishBy;
        var beforePowers = project.AutoPublishPowers;
        var wasPaused = project.PublishPausedCode is not null;
        string[] agreed = [.. powers.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        project.PublishMode = mode;
        project.PublishPausedCode = null;
        project.PublishPausedSince = null;
        if (mode == PipelinePublishMode.Manual)
        {
            project.AutoPublishBy = null;
            project.AutoPublishSince = null;
            project.AutoPublishPowers = [];
        }
        else
        {
            project.AutoPublishBy = callerId;
            project.AutoPublishSince = clock.GetUtcNow();
            project.AutoPublishPowers = agreed;
        }

        var changed = beforeMode != project.PublishMode
            || beforeBy != project.AutoPublishBy
            || !beforePowers.SequenceEqual(project.AutoPublishPowers, StringComparer.Ordinal);
        if (changed)
        {
            db.AuditEntries.Add(new AuditEntry
            {
                UserId = callerId,
                Action = AuditActions.PermissionChanged,
                EntityType = AuditEntityType,
                EntityId = project.Id.ToString(),
                Changes = JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, string?>>
                {
                    ["publishMode"] = new() { ["old"] = beforeMode.ToString(), ["new"] = project.PublishMode.ToString() },
                    ["autoPublishBy"] = new() { ["old"] = beforeBy?.ToString(), ["new"] = project.AutoPublishBy?.ToString() },
                    ["autoPublishPowers"] = new() { ["old"] = string.Join(',', beforePowers), ["new"] = string.Join(',', project.AutoPublishPowers) },
                }),
            });
        }

        // Somebody else ended what ran in this account's name: told, as a change of the settings or
        // a rollback tells it. Choosing a mode again oneself tells nobody.
        if (beforeBy is { } told && told != callerId && AutoPublishRules.IsAutomatic(beforeMode))
        {
            await TellAsync(told, project, mode == PipelinePublishMode.Manual ? AutoPublishChange.SwitchedOff : AutoPublishChange.TakenOver, ct);
        }

        return changed || wasPaused;
    }

    /// <summary>
    /// A rollback stops automatic publishing: the next build would otherwise publish forward over
    /// the state somebody chose to go back to. Applied to <paramref name="project"/>, tracked; the
    /// caller saves, with the audit row and the notice to the account it ran as.
    /// </summary>
    public async Task<AutoPublishChange> OnRollbackAsync(PipelineProject project, Guid callerId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.PublishMode == PipelinePublishMode.Manual)
        {
            return AutoPublishChange.Unchanged;
        }

        var before = project.AutoPublishBy;
        var mode = project.PublishMode;
        project.PublishMode = PipelinePublishMode.Manual;
        project.AutoPublishBy = null;
        project.AutoPublishSince = null;
        project.AutoPublishPowers = [];
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = callerId,
            Action = AuditActions.PermissionChanged,
            EntityType = AuditEntityType,
            EntityId = project.Id.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, Dictionary<string, string?>>
            {
                ["publishMode"] = new() { ["old"] = mode.ToString(), ["new"] = project.PublishMode.ToString() },
                ["autoPublishBy"] = new() { ["old"] = before?.ToString(), ["new"] = null },
            }),
        });

        if (before is { } told && told != callerId)
        {
            await TellAsync(told, project, AutoPublishChange.SwitchedOff, ct);
        }

        return AutoPublishChange.SwitchedOff;
    }

    /// <summary>
    /// Tells the account automatic publishing ran as, when it may still be told about the link; a
    /// notice of a link whose caves it can no longer place would name a repository it may not see.
    /// </summary>
    private async Task TellAsync(Guid accountId, PipelineProject project, AutoPublishChange change, CancellationToken ct)
    {
        var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == project.CaveFeatureId, ct);
        if (cave is null
            || !await db.Users.AsNoTracking().AnyAsync(u => u.Id == accountId, ct)
            || await audience.MayBeToldAsync(accountId, project, cave, ct) is null)
        {
            return;
        }

        PipelineAudience.Enqueue(
            db,
            accountId,
            NotificationCategory.JobCompleted,
            change == AutoPublishChange.TakenOver
                ? MessageTemplateCatalog.NotifyPipelineAutoPublishTakenOver
                : MessageTemplateCatalog.NotifyPipelineAutoPublishSwitchedOff,
            new Dictionary<string, string>
            {
                ["projectName"] = project.Name,
                ["caveName"] = cave.Name ?? string.Empty,
                ["url"] = $"/caves/{project.CaveFeatureId}",
            },
            project.CaveFeatureId);
    }
}
