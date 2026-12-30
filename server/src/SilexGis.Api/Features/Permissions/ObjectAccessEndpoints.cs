// SPDX-License-Identifier: AGPL-3.0-or-later
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Messaging;
using SilexGis.Domain.Notifications;
using SilexGis.Domain.Permissions;
using Microsoft.Extensions.Options;
using SilexGis.Infrastructure.Notifications;
using SilexGis.Infrastructure.Geodata;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Features.Permissions;

/// <summary>One rule written straight onto an object, as the Permissions tab shows it.</summary>
/// <param name="GrantedViaExpeditionId">
/// The camp whose sharing wrote this rule, or null when somebody authored it here. A rule with a
/// camp on it is shown but is not this surface's to rewrite — a replace here leaves it alone — and
/// it is withdrawn from the camp that granted it. Shown rather than hidden because the alternative
/// is a trip whose permissions page says nobody has access while a partner club holds Read on it,
/// with no surface anywhere that would tell its owner.
/// </param>
public sealed record ObjectAccessEntryDto(
    long Id,
    AccessSubjectKind SubjectKind,
    Guid SubjectId,
    string? SubjectName,
    AccessEffect Effect,
    AccessAction Actions,
    AccessScopeKind ScopeKind,
    Guid? GrantedViaExpeditionId);

public sealed record ObjectAccessEntryWrite(
    AccessSubjectKind SubjectKind,
    Guid SubjectId,
    AccessEffect Effect,
    AccessAction Actions,
    AccessScopeKind ScopeKind);

public sealed record ObjectAccessReplaceRequest(IReadOnlyList<ObjectAccessEntryWrite> Entries);

public sealed class ObjectAccessReplaceRequestValidator : AbstractValidator<ObjectAccessReplaceRequest>
{
    public ObjectAccessReplaceRequestValidator()
    {
        RuleFor(x => x.Entries).NotNull();
        // A null item binds from `[null]` and the child rules skip it.
        RuleForEach(x => x.Entries).NotNull().ChildRules(entry =>
        {
            entry.RuleFor(x => x.SubjectId).NotEmpty();
            entry.RuleFor(x => x.SubjectKind).IsInEnum();
            entry.RuleFor(x => x.Effect).IsInEnum();
            entry.RuleFor(x => x.Actions)
                .Must(a => a != AccessAction.None)
                .WithMessage("A rule needs at least one action.");
            // The tab offers exactly two reaches: this object, or it and everything
            // contained in it. Wider scopes are ruleset territory.
            entry.RuleFor(x => x.ScopeKind)
                .Must(s => s is AccessScopeKind.Object or AccessScopeKind.Subtree)
                .WithMessage("A per-object rule covers this object or its subtree.");
        });
        RuleFor(x => x.Entries)
            .Must(e => e.Select(x => (x.SubjectKind, x.SubjectId, x.Effect, x.ScopeKind)).Distinct().Count() == e.Count)
            .WithMessage("Duplicate rules for the same subject, effect and reach.")
            .When(x => x.Entries is not null && x.Entries.All(e => e is not null));
    }
}

/// <summary>
/// The rules written directly onto one object, and what the caller may do to it. This is
/// the per-object half of the one access model: same table, same precedence, same
/// explainer as a ruleset — the difference is only where the rule lives.
/// </summary>
/// <remarks>
/// A one-off grant here therefore gets everything the model has, which the old ACL never
/// did: an explicit deny, a reach that covers everything contained in the object, and an
/// answer to "why can this person see it?".
/// </remarks>
public static class ObjectAccessEndpoints
{
    /// <summary>
    /// The one route name of the whole feature world. Caves, entrances, centerlines and
    /// generic features share it because a rule on a feature is keyed by its id alone —
    /// the kind adds nothing the route needs and would only invite callers to guess wrong.
    /// </summary>
    private const string FeatureTargetName = "feature";

    /// <summary>
    /// The route's target vocabulary, read case-insensitively (the JSON contract writes these
    /// names camelCase, and a client that read one out of a payload must be able to put it back
    /// in a URL). Caving groups, permission groups and feature sets are deliberately absent —
    /// rules on those are authored on their own pages, where the rest of their administration
    /// lives.
    /// </summary>
    private static readonly Dictionary<string, Func<Guid, ObjectAccessTarget>> Targets = new(StringComparer.OrdinalIgnoreCase)
    {
        [FeatureTargetName] = id => new ObjectAccessTarget.Feature(id),
        ["tripLog"] = id => new ObjectAccessTarget.Attached(AttachedEntityType.TripLog, id),
        ["geofile"] = id => new ObjectAccessTarget.Attached(AttachedEntityType.Geofile, id),
        ["georeferencedMap"] = id => new ObjectAccessTarget.Attached(AttachedEntityType.GeoreferencedMap, id),
        ["mapView"] = id => new ObjectAccessTarget.Attached(AttachedEntityType.MapView, id),
        ["expedition"] = id => new ObjectAccessTarget.Attached(AttachedEntityType.Expedition, id),
        ["event"] = id => new ObjectAccessTarget.Attached(AttachedEntityType.Event, id),
        ["checklist"] = id => new ObjectAccessTarget.Attached(AttachedEntityType.Checklist, id),
        ["pipelineProject"] = id => new ObjectAccessTarget.PipelineProject(id),
    };

    private static readonly string TargetVocabulary =
        "entityType is 'feature' (any feature, any kind) or one of "
        + string.Join(", ", Targets.Keys.Skip(1).Select(name => $"'{name}'")) + " (case-insensitive).";

    public const string NotFoundCode = "access.entity_not_found";

    public static RouteGroupBuilder MapObjectAccessEndpoints(this RouteGroupBuilder api)
    {
        var objects = api.MapGroup("/objects/{entityType}/{id:guid}").WithTags("Permissions")
            .WithMetadata(new ParameterWords("entityType", [.. Targets.Keys]));

        objects.MapGet("/access", GetAsync)
            .WithSummary(
                "Rules anchored on this object (ManagePermissions). A rule carrying a camp was "
                + "written by that camp's sharing: it is shown here and withdrawn there.")
            .WithDescription(TargetVocabulary);
        objects.MapPut("/access", ReplaceAsync).WithValidation<ObjectAccessReplaceRequest>()
            .WithSummary(
                "Replaces the rules authored here, bounded by what the caller holds. A rule a "
                + "camp's sharing wrote is left exactly as it is.")
            .WithDescription(TargetVocabulary);
        objects.MapGet("/effective-access", EffectiveAsync)
            .WithSummary("What the caller may do here; ?explain=true names the deciding rule.")
            .WithDescription(TargetVocabulary);

        return api;
    }

    private static async Task<Results<Ok<List<ObjectAccessEntryDto>>, UnauthorizedHttpResult, ProblemHttpResult>> GetAsync(
        string entityType,
        Guid id,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IOptions<PipelineOptions> pipelines,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        var (target, problem) = await ResolveAsync(db, access, protection, pipelines, ctx, entityType, id, ct);
        if (problem is not null)
        {
            return problem;
        }

        if (await GuardManageAsync(access, ctx, target!.Value, ct) is { } denied)
        {
            return denied;
        }

        // The rules and the version of the set a save replaces, in one snapshot: read apart, a
        // replacement landing between them would pair the older rules with the newer version.
        await using var snapshot = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, ct);
        var rules = await LoadAsync(db, user, target.Value, ct);
        var version = await DirectRulesVersionAsync(db, target.Value, ct);
        await snapshot.CommitAsync(ct);
        http.Response.Headers.ETag = $"\"{version}\"";
        return TypedResults.Ok(rules);
    }

    private static async Task<Results<Ok<List<ObjectAccessEntryDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ReplaceAsync(
        string entityType,
        Guid id,
        ObjectAccessReplaceRequest request,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IOptions<PipelineOptions> pipelines,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        GitServerSyncQueue gitSync,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        if (ctx is null || user is null)
        {
            return TypedResults.Unauthorized();
        }

        var (resolved, problem) = await ResolveAsync(db, access, protection, pipelines, ctx, entityType, id, ct);
        if (problem is not null)
        {
            return problem;
        }

        var target = resolved!.Value;
        if (await GuardManageAsync(access, ctx, target, ct) is { } denied)
        {
            return denied;
        }

        // A subtree rule only means anything where there is a hierarchy to descend.
        if (target.Kind is not ObjectAccessTarget.Feature
            && request.Entries.Any(e => e.ScopeKind == AccessScopeKind.Subtree))
        {
            return ApiProblems.BadRequest(AccessEntryRules.ScopeInvalidCode,
                "Only features contain other objects, so only they take a subtree rule.");
        }

        foreach (var entry in request.Entries)
        {
            var exists = entry.SubjectKind == AccessSubjectKind.User
                ? (await ProfileDirectory.ExistingIdsAsync(db, [entry.SubjectId], ct)).Count > 0
                : await db.CavingGroups.AnyAsync(g => g.Id == entry.SubjectId, ct);
            if (!exists)
            {
                return ApiProblems.BadRequest("access.subject_unknown", "A rule's subject does not exist.");
            }
        }

        var staged = new List<AccessEntry>(request.Entries.Count);
        foreach (var write in request.Entries)
        {
            var entry = ToEntity(target, write, ctx.UserId);
            if (await AccessEntryMapping.RejectAsync(db, access, ctx, entry, ct) is { } rejected)
            {
                return rejected;
            }

            staged.Add(entry);
        }

        // The replacement is whole: every rule authored here that the request does not name is
        // taken off. Made from an old reading it would take off the rules somebody added since, so
        // it is held to the version of that set it was read at when it names one — offered rather
        // than required, so a caller that sends none keeps last-write-wins. Replacements of this
        // object's rules are serialised from here to the commit, and the set is read under that
        // lock. A rule a camp's sharing wrote is not in the set and does not move its version.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ConcurrencySql.LockWholeSetAsync(db, $"object-rules:{target.Entity.Id}", ct);

        // Who already had a rule here, read before the replace wipes it: a full-replace
        // that leaves an existing grant untouched is not news, and mailing everyone on
        // every edit would train people to ignore the message that matters.
        var current = await DirectRulesOf(db, target).ToListAsync(ct);
        var version = await ConcurrencySql.AccessRuleSetVersionAsync(
            db, [.. current.Select(e => e.Id)], ct);
        if (Concurrency.CheckIfMatchVersion(http, version) is { } stale)
        {
            return stale;
        }

        var alreadyGranted = current
            .Where(e => e.Effect == AccessEffect.Allow)
            .Select(e => (e.SubjectKind, e.SubjectId))
            .ToList();

        if (await AccessEntryMapping.StageReplaceAsync(db, ctx, current, staged, ct) is { } refused)
        {
            return refused;
        }

        var newlyGranted = request.Entries
            .Where(e => e.Effect == AccessEffect.Allow
                && !alreadyGranted.Any(a => a.SubjectKind == e.SubjectKind && a.SubjectId == e.SubjectId))
            .ToList();
        // Saved first, so that who may be told is decided with the new rules in place; the notices
        // commit with them all the same.
        await db.SaveChangesAsync(ct);
        await NotifyGranteesAsync(db, access, protection, user, target, newlyGranted, ct);
        await db.SaveChangesAsync(ct);
        var rules = await LoadAsync(db, user, target, ct);
        var produced = await DirectRulesVersionAsync(db, target, ct);
        await transaction.CommitAsync(ct);

        // A rule on a link, or on a cave a link covers, moves who the git server lets in.
        await gitSync.NowAsync(ct);
        http.Response.Headers.ETag = $"\"{produced}\"";
        return TypedResults.Ok(rules);
    }

    /// <summary>The version of the set a replacement here rewrites: the rules authored here.</summary>
    private static async Task<string> DirectRulesVersionAsync(
        SilexGisDbContext db, AccessTarget target, CancellationToken ct)
    {
        var ids = await DirectRulesOf(db, target).Select(e => e.Id).ToListAsync(ct);
        return await ConcurrencySql.AccessRuleSetVersionAsync(db, ids, ct);
    }

    /// <summary>
    /// What the caller may do here, and — on request — which rule decided each action.
    /// The explanation is redacted where the caller may not read the anchor: a refusal
    /// must not disclose the name of an area somebody hid, nor the shape of the
    /// installation's policy.
    /// </summary>
    private static async Task<Results<Ok<EffectiveAccessDto>, UnauthorizedHttpResult, ProblemHttpResult>> EffectiveAsync(
        string entityType,
        Guid id,
        bool? explain,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IOptions<PipelineOptions> pipelines,
        AccessExplainer explainer,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var (target, problem) = await ResolveAsync(db, access, protection, pipelines, ctx, entityType, id, ct);
        if (problem is not null)
        {
            return problem;
        }

        var entity = target!.Value.Entity;
        var effective = await access.EffectiveAsync(ctx, entity, ct);
        if (!effective.HasFlag(AccessAction.Read))
        {
            return ApiProblems.NotFound(NotFoundCode);
        }

        if (explain != true)
        {
            return TypedResults.Ok(new EffectiveAccessDto(effective, null));
        }

        var facts = await access.FactsOfAsync(entity, ct);
        var explanations = await explainer.ExplainAsync(ctx, AccessDomains.Of(entity), facts, ct);
        return TypedResults.Ok(new EffectiveAccessDto(effective,
        [
            .. explanations.Select(e => new AccessExplanationDto(
                e.Action,
                e.Allowed,
                System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(e.Source.ToString()),
                e.Level,
                e.RuleName,
                e.Redacted)),
        ]));
    }

    /// <summary>
    /// Managing implies knowing the object exists, so a caller who cannot manage gets 403
    /// only when they can read it and 404 otherwise. Null means the caller may proceed.
    /// </summary>
    private static async Task<ProblemHttpResult?> GuardManageAsync(
        IAccessService access, AccessContext ctx, AccessTarget target, CancellationToken ct)
    {
        if ((await access.DecideAsync(ctx, AccessAction.ManagePermissions, target.Entity, ct)).Allowed)
        {
            return null;
        }

        return (await access.DecideAsync(ctx, AccessAction.Read, target.Entity, ct)).Allowed
            ? ApiProblems.Forbidden()
            : ApiProblems.NotFound(NotFoundCode);
    }

    /// <summary>
    /// Tells the people who just gained access. A grant to a caving group reaches each of
    /// its account-holding members, since that is how most people actually receive access.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Naming the record is nowhere near the location rules: names are shown in every list to
    /// anyone with Read, and what location protection hides is coordinates and address fields —
    /// never the name. The message carries the name and a link, and no geometry of any kind.
    /// </para>
    /// <para>
    /// A grant does not always confer Read — it may name other actions alone, or meet a deny that
    /// outranks it — and a notice names the record to whoever gets it. Where the notice says what
    /// it is about, that is decided when it is read and again when a copy is sent. A kind the
    /// notice cannot name has nothing to decide against later, so it is decided here.
    /// </para>
    /// </remarks>
    private static async Task NotifyGranteesAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        UserContext user,
        AccessTarget target,
        IReadOnlyList<ObjectAccessEntryWrite> granted,
        CancellationToken ct)
    {
        if (granted.Count == 0)
        {
            return;
        }

        var recipients = new HashSet<Guid>(granted
            .Where(e => e.SubjectKind == AccessSubjectKind.User)
            .Select(e => e.SubjectId));

        var cavingGroupIds = granted
            .Where(e => e.SubjectKind == AccessSubjectKind.CavingGroup)
            .Select(e => e.SubjectId).ToList();
        if (cavingGroupIds.Count > 0)
        {
            // Only the members who hold an account: a grant reaches people who can sign in
            // to use it, and there is nobody to notify for the rest of the roster.
            var members = await db.UsersOfCavingGroupsAsync(cavingGroupIds, ct);
            recipients.UnionWith(members.Select(m => m.UserId));
        }

        // Granting yourself access, or being in a caving group you just granted, is not news.
        recipients.Remove(user.UserId);

        // A linked repository is read only by somebody who places its cave exactly, whatever they
        // hold on the link. A notice is a copy of its name and of where the cave's page is, so it
        // goes only to those the cave's own floor admits — each judged with a context of their
        // own — and the grant stays silent, and inert, for the rest.
        if (target.Entity is PipelineProject link)
        {
            var cave = await db.Features.AsNoTracking().FirstOrDefaultAsync(f => f.Id == link.CaveFeatureId, ct);
            foreach (var candidate in recipients.ToList())
            {
                var reader = await AccessContextResolver.ResolveAsync(db, candidate, ct);
                if (cave is null || !await SurveyModelVisibility.VisibleAsync(access, protection, reader, cave, ct))
                {
                    recipients.Remove(candidate);
                }
            }
        }

        var targetKind = TargetKindOf(target);
        if (targetKind is null)
        {
            recipients = [.. await NotificationRecipients.WhoMayReadAsync(
                db, access, target.Entity, recipients, excluding: null, ct)];
        }

        if (recipients.Count == 0)
        {
            return;
        }

        var actorLabels = await ProfileDirectory.ResolveLabelsAsync(db, user, [user.UserId], ct);
        var actorName = actorLabels.GetValueOrDefault(user.UserId) ?? string.Empty;
        var objectName = NameOf(target);

        foreach (var recipient in recipients)
        {
            NotificationQueue.Enqueue(
                db,
                recipient,
                NotificationCategory.PermissionGranted,
                MessageTemplateCatalog.NotifyPermissionGranted,
                new Dictionary<string, string>
                {
                    ["actorName"] = actorName,
                    ["objectName"] = objectName,
                    ["url"] = LinkTo(target),
                },
                // The name and the link above are what this record looked like now. Whether the
                // recipient may still be shown either of them is a question for the moment they
                // read the message, and the target reference is the only thing that question can
                // be asked against.
                //
                // Kind and id travel together or not at all. A kind this has no arm for names
                // nothing a reader's access can be re-decided against, and an id beside a null
                // kind would read as "about nothing openable" — which is the one state that is
                // never re-checked, so the frozen name would be printed for ever.
                targetKind,
                targetKind is null ? null : TargetIdOf(target));
        }
    }

    /// <summary>
    /// What the notification is about, in the vocabulary a reader's access can be re-decided
    /// against. A kind with no arm here is one nothing points a reader at, so it names no target
    /// rather than one that could not be checked.
    /// </summary>
    /// <remarks>
    /// A linked repository is told of through its cave, as a placed cave: a reader's right to the
    /// notice turns on reading the cave and seeing its exact position, and the inbox re-decides
    /// both when the notice is opened — Read alone would go on showing the link's name to somebody
    /// who has lost the position since.
    /// </remarks>
    private static NotificationTargetKind? TargetKindOf(AccessTarget target) => target.Kind switch
    {
        ObjectAccessTarget.Feature => NotificationTargetKind.Feature,
        ObjectAccessTarget.PipelineProject => NotificationTargetKind.PlacedCave,
        ObjectAccessTarget.Attached { Type: AttachedEntityType.TripLog } => NotificationTargetKind.TripLog,
        ObjectAccessTarget.Attached { Type: AttachedEntityType.Geofile } => NotificationTargetKind.Geofile,
        ObjectAccessTarget.Attached { Type: AttachedEntityType.GeoreferencedMap } => NotificationTargetKind.GeoreferencedMap,
        ObjectAccessTarget.Attached { Type: AttachedEntityType.MapView } => NotificationTargetKind.MapView,
        ObjectAccessTarget.Attached { Type: AttachedEntityType.Expedition } => NotificationTargetKind.Expedition,
        ObjectAccessTarget.Attached { Type: AttachedEntityType.Event } => NotificationTargetKind.Event,
        _ => null,
    };

    /// <summary>The id of what <see cref="TargetKindOf"/> names: the object itself, or a linked repository's cave.</summary>
    private static Guid TargetIdOf(AccessTarget target) =>
        target.Entity is PipelineProject link ? link.CaveFeatureId : target.Entity.Id;

    private static string NameOf(AccessTarget target) => target.Entity switch
    {
        // A feature's name is optional (a boundary or a system may never have been named);
        // an unnamed one is identified by its kind plus the head of its id, as lists do.
        Feature feature => feature.Name is { Length: > 0 } name
            ? name
            : $"{feature.Kind} {feature.Id.ToString("N")[..8]}",
        TripLog trip => trip.Title,
        Event calendarEvent => calendarEvent.Title,
        Checklist checklist => checklist.Title,
        Geofile geofile => geofile.Name,
        GeoreferencedMap map => map.Name,
        MapView view => view.Name,
        Expedition expedition => expedition.Name,
        PipelineProject link => link.Name,
        _ => string.Empty,
    };

    private static string LinkTo(AccessTarget target) => target.Kind switch
    {
        ObjectAccessTarget.Feature => $"/features/{target.Entity.Id}",
        // A linked repository is shown on its cave's page.
        ObjectAccessTarget.PipelineProject => $"/caves/{TargetIdOf(target)}",
        ObjectAccessTarget.Attached { Type: AttachedEntityType.TripLog } => $"/trip-logs/{target.Entity.Id}",
        ObjectAccessTarget.Attached { Type: AttachedEntityType.Geofile or AttachedEntityType.GeoreferencedMap } => "/geodata",
        ObjectAccessTarget.Attached { Type: AttachedEntityType.MapView } => "/map",
        ObjectAccessTarget.Attached { Type: AttachedEntityType.Expedition } => $"/expeditions/{target.Entity.Id}",
        ObjectAccessTarget.Attached { Type: AttachedEntityType.Event } => $"/events/{target.Entity.Id}",
        // A list has no page of its own; the lists page draws every one the caller may read.
        ObjectAccessTarget.Attached { Type: AttachedEntityType.Checklist } => "/checklists",
        // A kind with no page in the client leads to the home page rather than to a URL that
        // renders the router's error screen. An arm is added here the day that page ships, never
        // before it.
        _ => "/",
    };

    /// <summary>
    /// Loads the entity a (type, id) route pair names, refusing unknown or non-target
    /// types. Features are read through the shared visibility filter, so one the caller
    /// cannot see is "not found" here exactly as it is everywhere else (and soft-deleted
    /// ones never resolve at all).
    /// </summary>
    /// <remarks>
    /// A linked repository resolves only for a caller who places its cave exactly, as on every
    /// pipeline route: somebody who may manage a link but not place its cave is told there is no
    /// such object. While the installation has builds switched off it resolves for nobody, as the
    /// pipeline routes answer for nobody then.
    /// </remarks>
    private static async Task<(AccessTarget? Target, ProblemHttpResult? Problem)> ResolveAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IOptions<PipelineOptions> pipelines,
        AccessContext ctx,
        string entityType,
        Guid id,
        CancellationToken ct)
    {
        if (TryParseTarget(entityType, id) is not { } parsed)
        {
            return (null, ApiProblems.BadRequest("access.entity_type_unknown", $"Unknown entity type '{entityType}'."));
        }

        IProtectedEntity? entity = parsed switch
        {
            ObjectAccessTarget.Feature => await db.Features.AsNoTracking()
                .Where(f => f.Id == id)
                .VisibleTo(ctx, db.Features, db.FeatureSetMembers)
                .FirstOrDefaultAsync(ct),
            ObjectAccessTarget.PipelineProject => await PlacedLinkAsync(db, access, protection, pipelines, ctx, id, ct),
            ObjectAccessTarget.Attached { Type: AttachedEntityType.TripLog } =>
                await db.TripLogs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct),
            // A layer tied to a cave the caller may not place is not there for them, rules included.
            ObjectAccessTarget.Attached { Type: AttachedEntityType.Geofile } =>
                await GeofileReads.FindAsync(db, protection, ctx, id, tracked: false, ct),
            // So is a map sheet or a raster tied to such a cave.
            ObjectAccessTarget.Attached { Type: AttachedEntityType.GeoreferencedMap } =>
                await GeoreferencedMapReads.FindAsync(db, protection, ctx, id, tracked: false, ct),
            ObjectAccessTarget.Attached { Type: AttachedEntityType.MapView } =>
                await db.MapViews.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct),
            ObjectAccessTarget.Attached { Type: AttachedEntityType.Expedition } =>
                await db.Expeditions.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct),
            ObjectAccessTarget.Attached { Type: AttachedEntityType.Event } =>
                await db.Events.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct),
            ObjectAccessTarget.Attached { Type: AttachedEntityType.Checklist } =>
                await db.Checklists.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct),
            _ => null,
        };

        return entity is null
            ? (null, ApiProblems.NotFound(NotFoundCode))
            : (new AccessTarget(entity, parsed), null);
    }

    /// <summary>
    /// A linked repository, when builds are offered, the caller places its cave exactly and may read
    /// the link; else nothing. Read is asked here as every pipeline route asks it, before any other
    /// right: an account that holds the right to manage a link's rules and not to read the link —
    /// a deny on Read, or an entry naming only that right — is told the link is not there, rather
    /// than shown who holds what on it.
    /// </summary>
    private static async Task<PipelineProject?> PlacedLinkAsync(
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IOptions<PipelineOptions> pipelines,
        AccessContext ctx,
        Guid id,
        CancellationToken ct)
    {
        if (!pipelines.Value.Enabled)
        {
            return null;
        }

        var link = await db.PipelineProjects.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        return link is not null
            && await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, link.CaveFeatureId, ct) is not null
            && (await access.DecideAsync(ctx, AccessAction.Read, link, ct)).Allowed
            ? link
            : null;
    }

    /// <summary>The target a name and an id mean, or null for a name that is not a target.</summary>
    private static ObjectAccessTarget? TryParseTarget(string entityType, Guid id) =>
        Targets.TryGetValue(entityType, out var target) ? target(id) : null;

    /// <summary>
    /// Every rule anchored on this object, at object or subtree reach, whoever wrote it. What
    /// the page shows. Ruleset entries are somebody else's page and are not here.
    /// </summary>
    private static IQueryable<AccessEntry> RulesAnchoredOn(SilexGisDbContext db, AccessTarget target)
    {
        var id = target.Entity.Id;
        var domain = AccessDomains.Of(target.Entity);
        var query = db.AccessEntries.Where(e =>
            e.SubjectKind != null
            && e.Domain == domain
            && (e.ScopeKind == AccessScopeKind.Object || e.ScopeKind == AccessScopeKind.Subtree));
        return target.Kind is ObjectAccessTarget.Feature
            ? query.Where(e => e.ScopeFeatureId == id)
            : query.Where(e => e.ScopeId == id);
    }

    /// <summary>
    /// The subset this surface owns and may rewrite: the ones authored here.
    /// </summary>
    /// <remarks>
    /// A rule a camp's sharing wrote onto a trip it gathered is anchored on the trip and so
    /// belongs to the set above — but not to this one, because this surface replaces the whole
    /// set it reads, and that would mean the first person to edit the trip's own rules silently
    /// revoked the camp's. It is withdrawn where it was granted, from the camp that granted it,
    /// and until then it is not this page's to rewrite. It is still shown: read and rewrite are
    /// two different questions, and hiding a live grant from the page whose whole subject is who
    /// may reach this object answers the second by lying about the first.
    /// </remarks>
    private static IQueryable<AccessEntry> DirectRulesOf(SilexGisDbContext db, AccessTarget target) =>
        RulesAnchoredOn(db, target).Where(e => e.GrantedViaExpeditionId == null);

    private static AccessEntry ToEntity(AccessTarget target, ObjectAccessEntryWrite write, Guid grantedBy) => new()
    {
        SubjectKind = write.SubjectKind,
        SubjectId = write.SubjectId,
        Effect = write.Effect,
        Domain = AccessDomains.Of(target.Entity),
        Actions = write.Actions,
        ScopeKind = write.ScopeKind,
        ScopeFeatureId = target.Kind is ObjectAccessTarget.Feature ? target.Entity.Id : null,
        ScopeId = target.Kind is ObjectAccessTarget.Feature ? null : target.Entity.Id,
        GrantedBy = grantedBy,
    };

    private static async Task<List<ObjectAccessEntryDto>> LoadAsync(
        SilexGisDbContext db, UserContext user, AccessTarget target, CancellationToken ct)
    {
        var rows = await RulesAnchoredOn(db, target).AsNoTracking()
            .OrderBy(e => e.SubjectKind).ThenBy(e => e.Id)
            .ToListAsync(ct);

        var userIds = rows.Where(x => x.SubjectKind == AccessSubjectKind.User)
            .Select(x => x.SubjectId!.Value).ToList();
        var cavingGroupIds = rows.Where(x => x.SubjectKind == AccessSubjectKind.CavingGroup)
            .Select(x => x.SubjectId!.Value).ToList();
        // Resolved rather than projected: the label a subject may be shown under is a rule
        // with one home, and it is never their address.
        var userNames = await ProfileDirectory.ResolveLabelsAsync(db, user, userIds, ct);
        var cavingGroupNames = await db.CavingGroups.AsNoTracking()
            .Where(g => cavingGroupIds.Contains(g.Id))
            .ToDictionaryAsync(g => g.Id, g => g.Name, ct);

        return
        [
            .. rows.Select(e => new ObjectAccessEntryDto(
                e.Id,
                e.SubjectKind!.Value,
                e.SubjectId!.Value,
                e.SubjectKind == AccessSubjectKind.User
                    ? userNames.GetValueOrDefault(e.SubjectId!.Value)
                    : cavingGroupNames.GetValueOrDefault(e.SubjectId!.Value),
                e.Effect,
                e.Actions,
                e.ScopeKind,
                e.GrantedViaExpeditionId)),
        ];
    }

    /// <summary>
    /// One resolved target: the row, and what the route named it as — a feature, whose rules
    /// are anchored by the feature key, or one of the id-anchored kinds.
    /// </summary>
    private readonly record struct AccessTarget(IProtectedEntity Entity, ObjectAccessTarget Kind);
}
