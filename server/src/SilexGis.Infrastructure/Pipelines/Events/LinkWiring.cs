// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Events;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Events;

/// <summary>
/// The one writer of a link's wiring to outside addresses, called where its definition changes: by
/// the link's settings when the definition is kept in SilexGIS, and by planning when it is read from
/// the repository. So the link tells what its newest definition names, whichever release is
/// published later and whichever way the pointer moves.
/// </summary>
/// <remarks>
/// <para>
/// A repository's own file can ask; it cannot switch anything on. Planning writes the two lists and
/// never what was allowed, so a commit that names an address sends nothing until a person who may
/// change the link allows it once. Saving the settings is that person's act, so a save allows every
/// key it names whose address admits the link.
/// </para>
/// <para>
/// The link's row is kept out of the change history, so each allowing and each taking back is an
/// audit row written here by hand, naming the key and nothing of the address.
/// </para>
/// </remarks>
public static class LinkWiring
{
    /// <summary>The entity type an allowing's audit row is filed under: the link's.</summary>
    public const string AuditEntityType = nameof(PipelineProject);

    /// <summary>
    /// Writes the lists a definition read from the repository names onto the link, and leaves what
    /// was allowed exactly as it was: the file asks, a person allows.
    /// </summary>
    public static void Planned(SilexGisDbContext db, PipelineProject project, IReadOnlyList<string> build, IReadOnlyList<string> publish)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        Store(project, LinkEventWiring.Read(project.EventEndpoints).Planned(build, publish));
    }

    /// <summary>
    /// Writes the lists a person saved in the link's settings, and allows each named key whose
    /// address exists and admits the link by its scope — each newly allowed one with an audit row.
    /// Does nothing while the link's newest definition is the repository's own file: the settings are
    /// not what its builds read then, and the file's lists are planning's to write.
    /// </summary>
    /// <remarks>
    /// A key that names no address here, or one of another club, is written to the lists and is not
    /// allowed: otherwise an address an administrator defines under that key later — perhaps for
    /// another purpose — would start hearing from this link without anybody having chosen it.
    /// </remarks>
    public static async Task SettingsSavedAsync(
        SilexGisDbContext db, PipelineProject project, PipelineFileDefinition definition, Guid by, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(definition);
        if (await FromRepositoryAsync(db, project, ct))
        {
            return;
        }

        var wiring = LinkEventWiring.Read(project.EventEndpoints).Planned(definition.AfterBuild, definition.AfterPublish);
        foreach (var type in new[] { PipelineEventTypes.RunFinished, PipelineEventTypes.ReleasePublished })
        {
            var waiting = wiring.Named(type).Where(k => !wiring.IsAllowed(k, type)).ToList();
            if (waiting.Count == 0)
            {
                continue;
            }

            var endpoints = await db.PipelineWebhookEndpoints.AsNoTracking().Where(e => waiting.Contains(e.Key)).ToListAsync(ct);
            foreach (var endpoint in endpoints.Where(e => WebhookEndpointRules.ScopeAdmits(e, project)).OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                wiring = wiring.Allow(endpoint.Key, type);
                Audit(db, by, project, endpoint.Key, type, allowed: true);
            }
        }

        Store(project, wiring);
    }

    /// <summary>Allows the link to tell <paramref name="key"/> of events of <paramref name="eventType"/>; false when it already could.</summary>
    public static bool Allow(SilexGisDbContext db, PipelineProject project, string key, string eventType, Guid by)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        var wiring = LinkEventWiring.Read(project.EventEndpoints);
        if (wiring.IsAllowed(key, eventType))
        {
            return false;
        }

        Store(project, wiring.Allow(key, eventType));
        Audit(db, by, project, key, eventType, allowed: true);
        return true;
    }

    /// <summary>Takes back the link's allowing to tell <paramref name="key"/> of events of <paramref name="eventType"/>; false when it could not anyway.</summary>
    public static bool Disallow(SilexGisDbContext db, PipelineProject project, string key, string eventType, Guid by)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        var wiring = LinkEventWiring.Read(project.EventEndpoints);
        if (!wiring.IsAllowed(key, eventType))
        {
            return false;
        }

        Store(project, wiring.Disallow(key, eventType));
        Audit(db, by, project, key, eventType, allowed: false);
        return true;
    }

    /// <summary>
    /// Whether the link's newest definition is the repository's own file: the newest build of its
    /// branch that was planned, not a trial, read it from the commit. Before any such build, the
    /// settings kept in SilexGIS are what a build would use.
    /// </summary>
    public static async Task<bool> FromRepositoryAsync(SilexGisDbContext db, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var reference = GitRemote.RefOf(project.Branch);
        var source = await db.PipelineRuns.AsNoTracking()
            .Where(r => r.PipelineProjectId == project.Id && r.Ref == reference && r.DefinitionSource != null)
            .Where(PipelineRun.IsOrdinary)
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Select(r => r.DefinitionSource)
            .FirstOrDefaultAsync(ct);
        return source == PipelineDefinitionSource.Repository;
    }

    private static void Store(PipelineProject project, LinkEventWiring wiring) =>
        project.EventEndpoints = wiring.Build.Count == 0 && wiring.Publish.Count == 0 && wiring.AllowedBuild.Count == 0 && wiring.AllowedPublish.Count == 0 ? null : wiring.ToJson();

    private static void Audit(SilexGisDbContext db, Guid actorId, PipelineProject project, string key, string eventType, bool allowed) =>
        db.AuditEntries.Add(new AuditEntry
        {
            UserId = actorId,
            Action = AuditActions.LinkWebhookAllowed,
            EntityType = AuditEntityType,
            EntityId = project.Id.ToString(),
            Changes = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["endpoint"] = key,
                ["event"] = eventType,
                ["allowed"] = new Dictionary<string, bool> { ["old"] = !allowed, ["new"] = allowed },
            }),
        });
}
