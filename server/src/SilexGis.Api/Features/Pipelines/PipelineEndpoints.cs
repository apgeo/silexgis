// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Json;
using SilexGis.Domain.Permissions;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Domain.Settings;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Planning;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// Git repositories linked to caves and built into versions of a survey of the cave: experimental,
/// and offered only where the installation switches it on.
/// </summary>
/// <remarks>
/// <para>
/// A linked repository has rights of its own — an owner, a club, an audience and the rules written
/// on it — asked only of somebody who places its cave exactly, through <see cref="PipelineAccess"/>.
/// A link the caller may not see is not found; one they may see but not act on as asked is
/// forbidden. The routes of a build — its steps, its log, stopping it and running it again — are in
/// <see cref="PipelineRunEndpoints"/>; who owns a link, and handing links over, in
/// <see cref="PipelineOwnerEndpoints"/>.
/// </para>
/// <para>
/// Off, every route but the status and the ownership routes answers not-found, as if it were not
/// there.
/// </para>
/// </remarks>
public static class PipelineEndpoints
{
    public const string NotFoundCode = PipelineAccess.ProjectNotFoundCode;
    public const string CaveNotFoundCode = PipelineAccess.CaveNotFoundCode;
    public const string CaveWriteRequiredCode = PipelineAccess.CaveWriteRequiredCode;
    public const string BusyCode = "pipeline_project.busy";
    public const string DisabledCode = "pipeline.disabled";
    public const string AudienceManageRequiredCode = "pipeline_project.audience_manage_required";
    public const string CavingGroupUnknownCode = "pipeline_project.caving_group_unknown";
    public const string KeptBuildsCode = "pipeline_project.kept_builds";
    public const int MaxRuns = 50;

    // The builds list reads this many rows at a time while it leaves out the ones the caller may not
    // open, so a link with a long history is not read whole to fill a short page.
    private const int RunsReadAtOnce = 100;

    /// <summary>The media type a link's settings are answered in as a pipeline file.</summary>
    public const string FileContentType = "text/yaml; charset=utf-8";

    public static RouteGroupBuilder MapPipelineEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/pipelines/status", StatusAsync)
            .WithTags("Pipelines")
            .WithName("getPipelineStatus")
            .WithSummary("Whether repository builds are offered here, and whether they are compiled.");

        var caves = api.MapGroup("/caves/{caveId:guid}/pipeline-projects")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        caves.MapGet("/", ListAsync)
            .WithName("listPipelineProjects")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The repositories linked to a cave that the caller may see.");
        caves.MapGet("/link-options", LinkOptionsAsync)
            .WithName("getPipelineLinkOptions")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("Whether the caller may link a repository to this cave, the caving groups they may bind one to, and what the installation's own git server offers; name, when given, is the link's name, from which a repository name is proposed.");
        caves.MapPost("/", CreateAsync)
            .WithName("createPipelineProject")
            .WithValidation<PipelineProjectRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Links a repository to a cave; its branch is watched and built into a survey of the cave. Needs the right to change the cave; the caller owns the link. Settings that do not validate are answered 422 pipeline.definition_invalid with their problems.");

        var projects = api.MapGroup("/pipeline-projects")
            .WithTags("Pipelines")
            .AddEndpointFilter<PipelineEnabledFilter>();
        projects.MapPut("/{id:guid}", UpdateAsync)
            .WithName("updatePipelineProject")
            .WithValidation<PipelineProjectRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .WithSummary("Changes a linked repository's settings; the token is replaced only when one is given. Changing where it is fetched from needs the right to change the cave as well; changing who it is shown to, or its caving group, needs the right to manage the link. Settings that do not validate are answered 422 pipeline.definition_invalid with their problems. Under automatic publishing, a change of where it is fetched from or of its settings by anybody but the account it publishes as switches it off, or makes the caller that account when they could publish every target themselves; the answer's autoPublish says which.");
        projects.MapDelete("/{id:guid}", DeleteAsync)
            .WithName("deletePipelineProject")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Unlinks a repository. The survey it built, and every version of it, stay with the cave; its builds go, kept ones too. Refused while a build of it has not ended: stop the build first. Refused with pipeline_publish.in_progress while a publication of it is being applied. Refused with pipeline_project.kept_builds (409, carrying count) while builds of it are kept, unless deleteKept is true.");
        projects.MapPut("/{id:guid}/draft-settings", PipelineHostedSource.DraftSettingsAsync)
            .WithName("setPipelineDraftSettings")
            .WithValidation<PipelineDraftSettingsRequest>()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Who may push a link's branch on the installation's own git server. Needs the right to change where the link fetches from. Answered git_server.not_enabled (409) on an installation without a git server, pipeline_project.not_hosted (409) for a link to an address.");
        projects.MapPost("/{id:guid}/builds", BuildAsync)
            .WithName("buildPipelineProject")
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .WithSummary("Builds the head of the repository's branch now. A build writes nothing to the cave, so it needs no right on the cave.");
        projects.MapGet("/{id:guid}/definition/file", DefinitionFileAsync)
            .WithName("getPipelineDefinitionFile")
            .Produces<string>(StatusCodes.Status200OK, "text/yaml")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The repository link's settings as the text of a pipeline file, to commit to the repository by hand. Comments are not kept.");
        projects.MapGet("/{id:guid}/runs", RunsAsync)
            .WithName("listPipelineRuns")
            .ProducesProblem(StatusCodes.Status404NotFound)
            .WithSummary("The repository's builds, newest first, with their steps; with kept=true, only its kept builds.");

        api.MapPipelineRunEndpoints();
        api.MapPipelinePublishEndpoints();
        api.MapPipelineCommandEndpoints();
        api.MapPipelineTrialEndpoints();
        api.MapPipelineOwnerEndpoints();
        api.MapPipelineTemplateEndpoints();
        api.MapPipelineValidateEndpoints();
        api.MapPipelineLinkWebhookEndpoints();
        api.MapPipelineShareEndpoints();
        api.MapPipelineShareAdminEndpoints();
        api.MapPipelinePublicShareEndpoints();
        api.MapPipelineDataEndpoints();
        api.MapPipelineDataBindingEndpoints();
        api.MapPipelineDataStationEndpoints();
        return api;
    }

    private static async Task<Results<Ok<PipelineStatusDto>, UnauthorizedHttpResult>> StatusAsync(
        IAccessContextAccessor accessAccessor,
        IOptions<PipelineOptions> options,
        IOptions<Infrastructure.Pipelines.Joins.PipelineJoinOptions> joins,
        StepRouter router,
        CancellationToken ct)
    {
        if (await accessAccessor.GetAsync(ct) is null)
        {
            return TypedResults.Unauthorized();
        }

        // With builds switched off the compiler is not asked: asking may try the local confinement once.
        var settings = options.Value;
        var compiles = settings.Enabled && (await router.CompileStateAsync(null, ct)).Confined;
        return TypedResults.Ok(new PipelineStatusDto(
            settings.Enabled,
            compiles,
            settings.Enabled && settings.PollInterval > TimeSpan.Zero ? (int)Math.Ceiling(settings.PollInterval.TotalMinutes) : 0,
            settings.Enabled && settings.AllowLocalRepositories,
            PipelineRunEndpoints.FileSchemaName,
            PipelineTemplateSchema.Name,
            settings.Enabled && settings.PublishEveryBuildOffered,
            Infrastructure.Pipelines.Joins.PipelineJoinOptions.Offered(settings, joins.Value),
            settings.Enabled ? [.. settings.ShellImages.Where(i => i.Usable).Select(i => i.Name)] : []));
    }

    private static async Task<Results<Ok<IReadOnlyList<PipelineProjectDto>>, UnauthorizedHttpResult, ProblemHttpResult>> ListAsync(
        Guid caveId,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        IAppSettingsService settings,
        Infrastructure.Pipelines.Sharing.PipelineShares shares,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.SeeCaveAsync(db, access, protection, ctx, caveId, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // The cave's floor is passed; which of its links the caller sees is the links' own rule,
        // in its query form. The single routes ask the same rule through the evaluator. The cave's
        // links are those hanging from it and those one of whose targets is bound to it.
        var projects = await db.PipelineProjects.AsNoTracking()
            .Where(p => p.CaveFeatureId == caveId
                || db.PipelineProjectTargets.Any(t => t.PipelineProjectId == p.Id && t.CaveFeatureId == caveId))
            .VisibleTo(ctx, AccessDomain.PipelineProjects)
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);
        var user = await userAccessor.GetAsync(ct);
        var owners = await ProfileDirectory.ResolveLabelsAsync(
            db, user, projects.SelectMany(NamedOn).Distinct(), ct);
        var states = await PipelineTemplateStore.StatesAsync(db, projects.Select(p => p.Template).OfType<string>(), ct);
        var limits = await settings.GetRepositoryBuildLimitsAsync(ct);
        var answer = new List<PipelineProjectDto>(projects.Count);
        foreach (var project in projects)
        {
            // A link bound to this cave through a binding that no longer counts — the cave is in the
            // bin — is listed on its own cave's page alone.
            if (project.CaveFeatureId != caveId && !(await PipelineCaves.CoveredAsync(db, project, ct)).Contains(caveId))
            {
                continue;
            }

            // A link that covers other caves too is listed only to whoever places them all.
            if (!await PipelineAccess.PlacesCoveredAsync(db, access, protection, ctx, project, caveId, ct))
            {
                continue;
            }

            // The link's rights and audience are those of its own cave, the page it is edited on.
            var own = project.CaveFeatureId == caveId
                ? found.Cave!
                : await SurveyModelAccess.MeasurableCaveAsync(db, access, protection, ctx, project.CaveFeatureId, ct);
            if (own is null)
            {
                continue;
            }

            var rights = await PipelineAccess.RightsAsync(db, access, ctx, project, own, ct);
            var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, project, ct);
            answer.Add(await PipelineShareEndpoints.WithSharesAsync(
                await PipelineReleaseMapping.WithReleasesAsync(
                    db,
                    ToDto(project, own, rights, owners, states, await StoreOfAsync(db, project, limits, ctx, ct)) with
                    {
                        Webhooks = await PipelineLinkWebhookEndpoints.CountsAsync(db, protection, project, rights.Edit, ct),
                        Hosted = await PipelineHostedSource.HostedOfAsync(db, project, ct),
                    },
                    own, floor, ct),
                access, ctx, project, shares, ct));
        }

        return TypedResults.Ok<IReadOnlyList<PipelineProjectDto>>(answer);
    }

    private static async Task<Results<Ok<PipelineLinkOptionsDto>, UnauthorizedHttpResult, ProblemHttpResult>> LinkOptionsAsync(
        Guid caveId,
        string? name,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IOptions<GitServerOptions> gitServer,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.SeeCaveAsync(db, access, protection, ctx, caveId, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // The caller's own groups they may bind a link to. Linking asks nothing of the domain but
        // the binding — a link is a change of its cave, asked of the cave — so the groups are not
        // filtered by a right to create, which this domain does not have.
        var bindable = ctx.CavingGroupIds
            .Where(id => CavingGroupBindingRules.MayBind(ctx, AccessDomain.PipelineProjects, id))
            .ToList();
        var groups = await db.CavingGroups.AsNoTracking()
            .Where(g => bindable.Contains(g.Id))
            .OrderBy(g => g.Name).ThenBy(g => g.Id)
            .Select(g => new PipelineCavingGroupDto(g.Id, g.Name))
            .ToListAsync(ct);
        return TypedResults.Ok(new PipelineLinkOptionsDto(
            await PipelineAccess.CaveWritableAsync(access, ctx, found.Cave!, ct),
            groups,
            await PipelineHostedSource.LinkOptionsAsync(name, ctx, db, access, protection, gitServer.Value, ct)));
    }

    private static async Task<Results<Created<PipelineProjectDto>, UnauthorizedHttpResult, ProblemHttpResult>> CreateAsync(
        Guid caveId,
        PipelineProjectRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        IPipelineTokenProtector tokens,
        PipelineTemplateStore templates,
        IAppSettingsService settings,
        Infrastructure.Pipelines.Sharing.PipelineShares shares,
        IOptions<GitServerOptions> gitServer,
        GitServerBootstrap gitBootstrap,
        HostedRepositories hostedRepositories,
        HostedRepositoryGenerations generations,
        GitServerAccessSync gitAccess,
        IGitServer gitServerClient,
        GitServerSyncQueue gitSync,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.LinkCaveAsync(db, access, protection, ctx, caveId, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        var cave = found.Cave!;
        if (PipelineHostedSource.Refusal(request, gitServer.Value) is { } hosted)
        {
            return hosted;
        }

        // Given nothing, a link is shown to whom its cave is shown and bound to its cave's club, so
        // whoever works with the cave works with its repository as before. A club named by the
        // caller is a binding they make, held to the rule every owned row's binding is held to;
        // the cave's own club is not — the link only follows its cave there.
        var visibility = request.Visibility ?? PipelineProjectRules.AudienceFromCave(cave.Visibility);
        var club = request.Visibility is null && request.CavingGroupId is null ? cave.CavingGroupId : request.CavingGroupId;
        if (club is { } named && named != cave.CavingGroupId)
        {
            if (!CavingGroupBindingRules.MayBind(ctx, AccessDomain.PipelineProjects, named))
            {
                return ApiProblems.Forbidden(CavingGroupBindingRules.ForbiddenCode);
            }

            if (!await db.CavingGroups.AnyAsync(g => g.Id == named, ct))
            {
                return CavingGroupUnknown();
            }
        }

        var (settled, invalid) = await PipelineSettings.ReadAsync(request, null, templates, ct);
        if (invalid is not null)
        {
            return invalid;
        }

        var project = new PipelineProject
        {
            CaveFeatureId = caveId,
            Name = request.Name.Trim(),
            RepositoryUrl = (request.RepositoryUrl ?? string.Empty).Trim(),
            Branch = request.Branch.Trim(),
            CreatedBy = ctx.UserId,
            OwnerUserId = ctx.UserId,
            Visibility = visibility,
            CavingGroupId = club,
            Definition = settled!.Document,
            Template = settled.Template,
        };
        Apply(project, request, tokens);

        // A repository on the installation's own git server is made, or attached, before the link
        // is written, and a repository made for it is taken back if writing the link fails.
        var madeRepository = false;
        if (request.Hosted is { } wanted)
        {
            var (refused, made) = await PipelineHostedSource.PrepareAsync(
                project, wanted, ctx, db, access, protection, gitBootstrap, hostedRepositories, gitServer.Value, ct);
            if (refused is not null)
            {
                return refused;
            }

            madeRepository = made;
        }

        db.PipelineProjects.Add(project);
        // The outside addresses the definition names are wired, and those a person may allow allowed;
        // the survey data it reads is allowed by the save that keeps it.
        await SilexGis.Infrastructure.Pipelines.Events.LinkWiring.SettingsSavedAsync(db, project, settled.Definition, ctx.UserId, ct);
        await PipelineDataEndpoints.SettingsSavedAsync(db, templates, project, ctx.UserId, clock.GetUtcNow(), ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (Exception) when (madeRepository)
        {
            await hostedRepositories.UndoAsync(project.HostedRepository!, CancellationToken.None);
            throw;
        }

        await PipelineHostedSource.LinkedAsync(project, db, gitServerClient, gitSync, generations, clock, ct);
        if (madeRepository)
        {
            await gitAccess.AdmitMakerAsync(project.HostedRepository!, ctx.UserId, ct);
        }

        return TypedResults.Created(
            $"/api/v1/pipeline-projects/{project.Id}",
            await AnswerAsync(db, access, protection, settings, ctx, await userAccessor.GetAsync(ct), project, cave, shares, ct));
    }

    private static async Task<Results<Ok<PipelineProjectDto>, UnauthorizedHttpResult, ProblemHttpResult>> UpdateAsync(
        Guid id,
        PipelineProjectRequest request,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IUserContextAccessor userAccessor,
        IPipelineTokenProtector tokens,
        PipelineTemplateStore templates,
        IAppSettingsService settings,
        PipelineAutoPublish autoPublish,
        TimeProvider clock,
        Infrastructure.Pipelines.Sharing.PipelineShares shares,
        IOptions<GitServerOptions> gitServer,
        HostedRepositories hostedRepositories,
        GitServerSyncQueue gitSync,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Edit, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        if (PipelineHostedSource.Refusal(request, gitServer.Value, found.Value) is { } hosted)
        {
            return hosted;
        }

        // The link's row is held to the end of the save, as the mode route and a publication's apply
        // hold it: what decides automatic publishing below is read as the row is, not as it was.
        await using var hold = await Concurrency.HoldIfMatchAsync(http, db, VersionedTable.PipelineProjects, id, ct);
        if (hold.Refusal is { } stale)
        {
            return stale;
        }

        found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Edit, ct);
        if (found.Problem is { } changed)
        {
            return changed;
        }

        var project = found.Value!;
        var cave = found.Cave!;
        var branch = request.Branch.Trim();

        // A hosted link keeps the server's address and carries no user name and no token: the
        // request was refused above if it asked otherwise.
        var hostedLink = project.HostedRepository is not null;
        var url = hostedLink ? project.RepositoryUrl : (request.RepositoryUrl ?? string.Empty).Trim();
        var username = hostedLink ? null : NormalisedUsername(request.Username);
        var oldBranch = project.Branch;

        // Which right a save needs is decided by what it changes. The address, the branch, the
        // user name and the token choose which repository is trusted and built in the owner's
        // name, so changing any of them needs Write on the cave as well as the right to edit the
        // link: otherwise somebody who may edit the link and not the cave could point it at a
        // repository of their own and have the watch write a survey version of the cave. A save
        // that sends them as they are, with no token and no clearing, changes only the settings.
        var anotherRepository = !string.Equals(project.RepositoryUrl, url, StringComparison.Ordinal);
        var anotherBranch = !string.Equals(project.Branch, branch, StringComparison.Ordinal);
        var sourceChanged = anotherRepository
            || anotherBranch
            || !string.Equals(project.Username, username, StringComparison.Ordinal)
            || !string.IsNullOrEmpty(request.Token)
            || request.ClearToken;
        if (sourceChanged && !await PipelineAccess.CaveWritableAsync(access, ctx, cave, ct))
        {
            return ApiProblems.Forbidden(CaveWriteRequiredCode);
        }

        // The settings are the link's own business, asked of Edit alone at every level: whichever
        // way they come, they pass the validation a repository's file passes, so no way can store
        // what another could not.
        var (settled, invalid) = await PipelineSettings.ReadAsync(request, project.Template, templates, ct);
        if (invalid is not null)
        {
            return invalid;
        }

        // A link the migration gave to its cave's owner, because whoever linked it was gone, builds
        // automatically again only once that owner says so: nobody else may switch watching on for
        // them, since the builds would be made in the owner's name.
        if (request.Watching && !project.Watching
            && project.WatchPausedCode == PipelineProjectRules.OwnerUnconfirmedCode)
        {
            if (project.OwnerUserId != ctx.UserId)
            {
                return ApiProblems.Forbidden(PipelineProjectRules.OwnerUnconfirmedCode);
            }

            project.WatchPausedCode = null;
            project.WatchPausedSince = null;
        }

        if (request.Visibility is { } visibility
            && (visibility != project.Visibility || request.CavingGroupId != project.CavingGroupId))
        {
            // Who the link is shown to, and which club's entry covers it, decide what other people
            // hold on it: a club's members hold Read, Write and Execute over the links bound to it.
            // Changing either is therefore a grant, and is asked of Manage, as every other grant on
            // the link is — not of Edit, which would let somebody given Write alone bind the link to
            // their own club and so give themselves, and the whole club, the logs and the stop.
            if (!await PipelineAccess.HoldsAsync(access, ctx, project, PipelineRight.Manage, ct))
            {
                return ApiProblems.Forbidden(AudienceManageRequiredCode);
            }

            if (request.CavingGroupId is { } club && club != project.CavingGroupId)
            {
                if (!CavingGroupBindingRules.MayBind(ctx, AccessDomain.PipelineProjects, club))
                {
                    return ApiProblems.Forbidden(CavingGroupBindingRules.ForbiddenCode);
                }

                if (!await db.CavingGroups.AnyAsync(g => g.Id == club, ct))
                {
                    return CavingGroupUnknown();
                }
            }

            PipelineOwnership.RecordChange(db, ctx.UserId, project, new()
            {
                ["visibility"] = (project.Visibility.ToString(), visibility.ToString()),
                ["cavingGroupId"] = (project.CavingGroupId?.ToString(), request.CavingGroupId?.ToString()),
            });
            project.Visibility = visibility;
            project.CavingGroupId = request.CavingGroupId;
        }

        if (anotherRepository || anotherBranch)
        {
            // Another repository or branch is another history: its head is built at the next look,
            // and the builds made before cannot be run again — a retry builds the stored snapshot of
            // the commit it names, which is the old repository's. The stamp is compared with the
            // builds' creation times, which the save stamps from the wall clock: the injected clock
            // is the system's here, as it is wherever the two are compared.
            project.LastSeenCommit = null;
            project.PollErrorCode = null;
            project.SourceChangedAt = clock.GetUtcNow();

            // An administrator allowed the commands of the repository and branch they looked at.
            PipelineCommandEndpoints.Set(db, project, allowed: false, ctx.UserId, clock.GetUtcNow());
        }

        // What is built changes with the source and with the settings. The settings are compared as
        // documents: the column is jsonb, which keeps neither the key order nor the spacing of the
        // canonical text written to it, so the text read back differs from the same settings sent again.
        var definitionChanged = !SameDocument(project.Definition, settled!.Document)
            || !string.Equals(project.Template, settled.Template, StringComparison.Ordinal);

        project.Name = request.Name.Trim();
        project.RepositoryUrl = url;
        project.Branch = branch;
        project.Definition = settled.Document;
        project.Template = settled.Template;
        Apply(project, request, tokens);

        // A token is used only for the repository it was given for. Any change of the address
        // forgets it unless a new one comes with the change: otherwise the owner's token could be
        // aimed at a server of somebody else's, or at another repository on the same server that
        // the token can read and they cannot, and that repository read through the build's log,
        // sources and outputs.
        if (anotherRepository && string.IsNullOrEmpty(request.Token))
        {
            project.ProtectedToken = null;
        }

        var published = sourceChanged || definitionChanged
            ? await autoPublish.OnDefinitionChangeAsync(project, ctx.UserId, ct)
            : AutoPublishChange.Unchanged;

        // The outside addresses the definition names are wired, and those a person may allow allowed;
        // the survey data it reads is allowed by the save that keeps it.
        await SilexGis.Infrastructure.Pipelines.Events.LinkWiring.SettingsSavedAsync(db, project, settled.Definition, ctx.UserId, ct);
        await PipelineDataEndpoints.SettingsSavedAsync(db, templates, project, ctx.UserId, clock.GetUtcNow(), ct);
        await db.SaveChangesAsync(ct);
        await hold.AnswerAsync(ct);
        if (hostedLink)
        {
            // Its branch's rule follows the branch; who may reach it follows its audience and club.
            if (anotherBranch)
            {
                await hostedRepositories.BranchChangedAsync(project, oldBranch, ct);
            }

            await gitSync.NowAsync(ct);
        }

        return TypedResults.Ok(await AnswerAsync(
            db, access, protection, settings, ctx, await userAccessor.GetAsync(ct), project, cave, shares, ct, PipelineAutoPublish.Word(published)));
    }

    private static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DeleteAsync(
        Guid id,
        bool? deleteKept,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        PublicationCleanup cleanup,
        HostedRepositories hostedRepositories,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Unlink, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // The checks and the removal are one step: under the store's lock, which a build is kept
        // under and every clean-up drops builds under, and with the repository's row locked, which
        // a build queued for it waits for. A build kept or queued meanwhile is then either seen by
        // the checks below or comes after the repository is gone; never deleted unasked.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await PipelineStoreSql.LockAsync(db, ct);
        await PipelineStoreSql.LockProjectAsync(db, id, ct);

        // A build under way is stopped first: unlinking under it would leave its steps writing
        // into rows that are gone.
        if (await PipelineBuilds.BusyAsync(db, id, ct))
        {
            return ApiProblems.Conflict(BusyCode, "A build of this repository has not finished yet; stop it first.");
        }

        // A publication under way writes the caves' things in one transaction under this same row
        // lock; unlinking under it would leave it writing slots of a link that is gone.
        if (await PipelinePublications.ApplyingAsync(db, id, ct))
        {
            return ApiProblems.Conflict(PublishCodes.InProgress, "A publication of this repository is under way.");
        }

        // Kept builds go with their repository: somebody chose to keep them, so the one unlinking
        // is asked first, told how many, and has to say so.
        if (deleteKept != true && await db.PipelineRuns.CountAsync(r => r.PipelineProjectId == id && r.KeptAt != null, ct) is > 0 and var kept)
        {
            return ApiProblems.Conflict(
                KeptBuildsCode,
                $"{kept} kept build(s) of this repository would be deleted with it; confirm to unlink it all the same.",
                "count",
                kept);
        }

        // A publication that ended still listing files — a delete that met an error, waiting for
        // the sweep — is the only record of them, and its row goes with the link: its files are
        // deleted once the link's removal has committed, never before.
        var leftOver = (await db.PipelinePublications.AsNoTracking()
                .Where(p => p.PipelineProjectId == id && p.Staged != "[]")
                .Select(p => p.Staged)
                .ToListAsync(ct))
            .SelectMany(PublicationStaged.Read)
            .ToList();

        // Removed through the change tracker, never by a statement of its own: the access rules
        // that name the link, and the members of groups that name it, go with it only when the
        // save sees the row leave. A link another request unlinked first is answered as gone.
        // What it published stays, judged by the caves its link named until now.
        await SlotCaves.KeepAsync(db, [id], ct);
        db.PipelineProjects.Remove(found.Value!);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException e)
        {
            return e.Entries.Any(entry => entry.Entity is PipelineProject)
                ? ApiProblems.NotFound(PipelineAccess.ProjectNotFoundCode)
                : ApiProblems.Conflict(PublishCodes.ChangedMeanwhile, "Something this repository's link wrote was deleted meanwhile; try again.");
        }

        await transaction.CommitAsync(ct);
        await cleanup.DeleteAsync(leftOver, ct);

        // Its caves stay in its repository's set; the repository is archived when it was the last link.
        if (found.Value!.HostedRepository is { } repository)
        {
            await hostedRepositories.UnlinkedAsync(repository, found.Value.Branch, ct);
        }

        return TypedResults.NoContent();
    }

    private static async Task<Results<Accepted<PipelineRunDto>, UnauthorizedHttpResult, ProblemHttpResult>> BuildAsync(
        Guid id,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        TimeProvider clock,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.Build, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        if (await PipelineBuilds.BusyAsync(db, id, ct))
        {
            return ApiProblems.Conflict(BusyCode, "A build of this repository has not finished yet.");
        }

        var run = PipelineBuilds.Queue(db, found.Value!, PipelineTrigger.Manual, commit: null, ctx.UserId, clock);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (PipelineBuilds.IsAlreadyBuilding(e))
        {
            return ApiProblems.Conflict(BusyCode, "A build of this repository has not finished yet.");
        }
        catch (DbUpdateException e) when (PipelineBuilds.IsGoneMeanwhile(e))
        {
            // Unlinked while this build was being queued.
            return ApiProblems.NotFound(PipelineAccess.ProjectNotFoundCode);
        }

        return TypedResults.Accepted($"/api/v1/pipeline-runs/{run.Id}", PipelineRunMapping.Queued(db, run));
    }

    private static async Task<Results<Ok<IReadOnlyList<PipelineRunDto>>, UnauthorizedHttpResult, ProblemHttpResult>> RunsAsync(
        Guid id,
        int? limit,
        bool? kept,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.See, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // A build is held to the caves on its own row: one made over a cave the caller may not place
        // is left out, as its page would be not found, and the page is taken after leaving it out.
        var take = Math.Clamp(limit ?? 20, 1, MaxRuns);
        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, found.Value!, ct);
        var shown = new List<Guid>(take);
        for (var skip = 0; shown.Count < take; skip += RunsReadAtOnce)
        {
            var rows = await db.PipelineRuns.AsNoTracking()
                .Where(r => r.PipelineProjectId == id && (kept != true || r.KeptAt != null))
                .OrderByDescending(r => r.CreatedAt)
                .ThenByDescending(r => r.Id)
                .Skip(skip)
                .Take(RunsReadAtOnce)
                .Select(r => new { r.Id, r.CoveredCaves })
                .ToListAsync(ct);
            foreach (var row in rows)
            {
                if (shown.Count < take && await floor.OpensAsync(row.CoveredCaves, ct))
                {
                    shown.Add(row.Id);
                }
            }

            if (rows.Count < RunsReadAtOnce)
            {
                break;
            }
        }

        var runs = await db.PipelineRuns.AsNoTracking()
            .Where(r => shown.Contains(r.Id))
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .ToListAsync(ct);
        var rights = await PipelineAccess.RightsAsync(db, access, ctx, found.Value!, found.Cave!, ct);
        var may = await PipelineRunMapping.MayActAsync(db, rights, id, ct);
        return TypedResults.Ok(await PipelineRunMapping.ToDtosAsync(db, runs, may, ct));
    }

    private static async Task<Results<ContentHttpResult, UnauthorizedHttpResult, ProblemHttpResult>> DefinitionFileAsync(
        Guid id,
        HttpContext http,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.See, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        // The settings are what whoever sees the link sees in its answer already — paths and
        // names its linker typed — written as a file. The file names the schema's public address
        // or none, never this installation's: it is meant for a repository, often a public one.
        var document = JsonNode.Parse(found.Value!.Definition) as JsonObject ?? [];
        http.Response.Headers.ContentDisposition = $"attachment; filename=\"{PipelineDefinition.FileName}\"";
        http.Response.Headers.CacheControl = "private, no-store";
        return TypedResults.Text(PipelineFileWriter.Write(document), "text/yaml", Encoding.UTF8);
    }

    /// <summary>Whether two settings documents say the same, whatever their key order and spacing.</summary>
    private static bool SameDocument(string stored, string canonical)
    {
        using var parsed = JsonDocument.Parse(stored);
        return string.Equals(Encoding.UTF8.GetString(CanonicalJson.Bytes(parsed.RootElement)), canonical, StringComparison.Ordinal);
    }

    /// <summary>The user name as it is stored: trimmed, and none for an empty one.</summary>
    private static string? NormalisedUsername(string? username) =>
        string.IsNullOrWhiteSpace(username) ? null : username.Trim();

    private static void Apply(PipelineProject project, PipelineProjectRequest request, IPipelineTokenProtector tokens)
    {
        project.Username = NormalisedUsername(request.Username);
        if (request.ClearToken)
        {
            project.ProtectedToken = null;
        }
        else if (!string.IsNullOrEmpty(request.Token))
        {
            project.ProtectedToken = tokens.Protect(request.Token.Trim());
        }

        project.Watching = request.Watching;
    }

    /// <summary>
    /// One link as the caller may be told of it, with what they may do with it — and, on the answer
    /// of a change of what it builds, what that did to its automatic publishing.
    /// </summary>
    internal static async Task<PipelineProjectDto> AnswerAsync(
        SilexGisDbContext db, IAccessService access, FeatureProtection protection, IAppSettingsService settings, AccessContext ctx, UserContext? user,
        PipelineProject project, Feature cave, Infrastructure.Pipelines.Sharing.PipelineShares shares, CancellationToken ct, string? autoPublish = null)
    {
        var rights = await PipelineAccess.RightsAsync(db, access, ctx, project, cave, ct);
        var owners = await ProfileDirectory.ResolveLabelsAsync(
            db, user, NamedOn(project), ct);
        var states = await PipelineTemplateStore.StatesAsync(db, project.Template is { } template ? [template] : [], ct);
        var store = await StoreOfAsync(db, project, await settings.GetRepositoryBuildLimitsAsync(ct), ctx, ct);
        var floor = await PipelineRowFloor.OfAsync(db, access, protection, ctx, project, ct);
        var answer = await PipelineReleaseMapping.WithReleasesAsync(
            db,
            ToDto(project, cave, rights, owners, states, store) with
            {
                AutoPublish = autoPublish,
                Webhooks = await PipelineLinkWebhookEndpoints.CountsAsync(db, protection, project, rights.Edit, ct),
                Hosted = await PipelineHostedSource.HostedOfAsync(db, project, ct),
            },
            cave, floor, ct);
        return await PipelineShareEndpoints.WithSharesAsync(answer, access, ctx, project, shares, ct);
    }

    /// <summary>The accounts a link's answer names: whose it is, whom it publishes as, and who allowed its commands.</summary>
    private static List<Guid> NamedOn(PipelineProject project) =>
        [.. new[] { project.OwnerUserId, project.AutoPublishBy, project.CommandsAllowedBy }.OfType<Guid>().Distinct()];

    /// <summary>What a repository's builds take, how many are kept, and its space limit, as its link shows them.</summary>
    private static async Task<ProjectStore> StoreOfAsync(
        SilexGisDbContext db, PipelineProject project, RepositoryBuildLimitSettings limits, AccessContext ctx, CancellationToken ct) =>
        new(
            await PipelineStoreSql.ProjectBytesAsync(db, project.Id, ct),
            await db.PipelineRuns.CountAsync(r => r.PipelineProjectId == project.Id && r.KeptAt != null, ct),
            project.StoreMaxBytes,
            PipelineStoreCaps.ProjectCap(project.StoreMaxBytes, limits),
            ctx.IsFullAdmin);

    private readonly record struct ProjectStore(long Bytes, int KeptRuns, long? LinkMaxBytes, long? LimitBytes, bool MaySetLimit);

    private static PipelineProjectDto ToDto(
        PipelineProject p, Feature cave, PipelineProjectRights can, IReadOnlyDictionary<Guid, string> owners,
        IReadOnlyDictionary<string, string> templateStates, ProjectStore store)
    {
        using var stored = JsonDocument.Parse(p.Definition);
        return new PipelineProjectDto(
            p.Id,
            p.CaveFeatureId,
            p.CaveSurveyId,
            p.Name,
            p.RepositoryUrl,
            p.Branch,
            p.Username,
            p.ProtectedToken is not null,
            p.Watching,
            PipelineSettings.EveryCommit(JsonNode.Parse(p.Definition) as JsonObject),
            p.LastSeenCommit,
            p.LastPolledAt,
            p.PollErrorCode,
            p.CreatedAt,
            new PipelineOwnerDto(p.OwnerUserId, owners.GetValueOrDefault(p.OwnerUserId) ?? string.Empty),
            p.Visibility,
            p.CavingGroupId,
            PipelineProjectRules.AudienceWiderThanCave(p.Visibility, p.CavingGroupId, cave.Visibility, cave.CavingGroupId),
            p.WatchPausedCode,
            p.WatchPausedSince,
            new PipelineProjectRightsDto(
                can.Edit, can.EditSource, can.Operate, can.Build, can.Logs, can.Manage, can.HandOver, can.Unlink,
                can.Publish, can.SetAutoPublish),
            stored.RootElement.Clone(),
            p.Template,
            p.Template is { } template ? templateStates.GetValueOrDefault(template, PipelineTemplateStore.Missing) : null,
            store.Bytes,
            store.KeptRuns,
            store.LinkMaxBytes,
            store.LimitBytes,
            store.MaySetLimit,
            PipelineRunEndpoints.MaxKeptRuns,
            new PipelinePublishingDto(
                p.PublishMode,
                p.AutoPublishBy is { } by ? new PipelineOwnerDto(by, owners.GetValueOrDefault(by) ?? string.Empty) : null,
                p.AutoPublishSince,
                [.. p.AutoPublishPowers],
                p.PublishPausedCode,
                p.PublishPausedSince))
        {
            Commands = new PipelineCommandsDto(
                p.CommandsAllowed,
                p.CommandsAllowedBy is { } allowedBy ? new PipelineOwnerDto(allowedBy, owners.GetValueOrDefault(allowedBy) ?? string.Empty) : null,
                p.CommandsAllowedAt,
                store.MaySetLimit),
        };
    }

    /// <summary>
    /// A club named for the link that is not there. Asked only of a caller who may bind to it — a
    /// full administrator binds to any id — so it tells nobody about a club they could not name.
    /// </summary>
    private static ProblemHttpResult CavingGroupUnknown() =>
        ApiProblems.UnprocessableContent(CavingGroupUnknownCode, "There is no such caving group.");
}
