// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Permissions;
using SilexGis.Infrastructure.GitServer;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// The link's side of the installation's own git server: a hosted repository made or attached when
/// a link is made, a hosted link's source held fixed, what the linking dialog is offered, and who
/// may push a hosted link's branch.
/// </summary>
/// <remarks>
/// <para>
/// <b>Made with the link.</b> The repository's name is typed by the person — proposed from the
/// link's name, never the cave's — and a name that is taken or that the server does not allow is
/// answered with one code, so that the answer does not say which names exist.
/// </para>
/// <para>
/// <b>Attached</b> only by somebody who may change the source of a link that already builds the
/// repository; for anybody else the repository is not found, as a name that does not exist. The
/// new link's caves join the repository's set, which can only narrow who may clone it.
/// </para>
/// </remarks>
internal static class PipelineHostedSource
{
    /// <summary>
    /// The refusal for a request whose source is not one a link may have, before anything is
    /// asked of the git server: a repository and an address both (422), a hosted source asked of a
    /// link that has another or a changed source asked of a hosted link (422), or a typed address
    /// that names the installation's own git server (422). Null for a request that may go on.
    /// </summary>
    public static ProblemHttpResult? Refusal(PipelineProjectRequest request, GitServerOptions options, PipelineProject? existing = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        var url = request.RepositoryUrl?.Trim() ?? string.Empty;

        // A hosted link's own repository named again — the form sends back what it was given — is
        // no change of source: what follows holds it to the rest of the hosted link's rules.
        var ownRepositoryAgain = existing is { HostedRepository: { } own }
            && request.Hosted is { } named
            && string.Equals(named.Name?.Trim(), own, StringComparison.Ordinal);
        if (request.Hosted is not null && !ownRepositoryAgain)
        {
            if (existing is null && url.Length > 0)
            {
                return ApiProblems.UnprocessableContent(
                    GitAccessCodes.SourceAmbiguous, "Give a repository on this installation's git server or an address, not both.");
            }

            if (!options.Enabled)
            {
                return GitServerProblems.Of(GitAccessCodes.ServerNotEnabled);
            }

            // A link's source is chosen when it is made: a link to an address is not turned into a
            // hosted one, nor a hosted one pointed at another repository.
            return existing is null ? null : HostedSourceFixed();
        }

        if (existing is { HostedRepository: not null })
        {
            // A hosted link's source is fixed: its address is the server's, and it carries no user
            // name and no token. Its branch may change, as any link's.
            return (url.Length > 0 && !string.Equals(url, existing.RepositoryUrl, StringComparison.Ordinal))
                || !string.IsNullOrWhiteSpace(request.Username)
                || !string.IsNullOrEmpty(request.Token)
                || request.ClearToken
                ? HostedSourceFixed()
                : null;
        }

        return HostedRepositories.NamesTheServer(options, url)
            ? ApiProblems.UnprocessableContent(
                GitAccessCodes.GitServerAddress,
                "That address is this installation's own git server: choose the repository there instead of typing its address.")
            : null;
    }

    /// <summary>
    /// Points the new link <paramref name="project"/> at the hosted repository the request names:
    /// one made for it now, or one another link already builds. Answers the refusal, or whether a
    /// repository was made — which the caller undoes if writing the link then fails.
    /// </summary>
    public static async Task<(ProblemHttpResult? Problem, bool Made)> PrepareAsync(
        PipelineProject project,
        PipelineHostedSourceRequest hosted,
        AccessContext ctx,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        GitServerBootstrap bootstrap,
        HostedRepositories repositories,
        GitServerOptions options,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(hosted);
        if (GitServerProblems.Of(await bootstrap.RefusalAsync(ct)) is { } refusal)
        {
            return (refusal, false);
        }

        var name = hosted.Name.Trim();
        if (!GitAccountRules.RepositoryNameValid(name))
        {
            return (ApiProblems.UnprocessableContent(
                GitAccessCodes.RepositoryNameInvalid,
                "Use 3 to 60 lower-case letters, digits and single hyphens, starting and ending with a letter or a digit."), false);
        }

        project.HostedRepository = name;
        project.RepositoryUrl = HostedRepositories.CloneUrl(options, name);
        project.Username = null;
        project.ProtectedToken = null;
        if (hosted.Existing)
        {
            return await MayAttachAsync(name, ctx, db, access, protection, ct)
                ? (null, false)
                : (ApiProblems.NotFound(GitAccessCodes.RepositoryNotFound), false);
        }

        var made = await repositories.CreateAsync(name, project.Branch, project.Id, project.CaveFeatureId, ctx.UserId, ct);
        return made.Problem switch
        {
            null => (null, true),
            GitAccessCodes.RepositoryNameUnavailable => (ApiProblems.Conflict(
                GitAccessCodes.RepositoryNameUnavailable, "That repository name cannot be used. Choose another."), false),
            GitAccessCodes.RepositoryLimit => (ApiProblems.Conflict(
                GitAccessCodes.RepositoryLimit,
                "You have made as many repositories on the git server as one person may. An administrator can delete one you no longer use."), false),
            _ => (GitServerProblems.Of(GitAccessCodes.ServerUnreachable), false),
        };
    }

    /// <summary>
    /// After a hosted link was written or its caves changed: its caves joined to its repository's
    /// set, the repository's number raised on both sides, its branch's rule there if it has none, and
    /// the reconciliation queued at once.
    /// </summary>
    public static async Task LinkedAsync(
        PipelineProject project,
        SilexGisDbContext db,
        IGitServer server,
        GitServerSyncQueue sync,
        HostedRepositoryGenerations generations,
        TimeProvider clock,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(generations);
        if (project.HostedRepository is not { } name)
        {
            return;
        }

        await HostedRepositoryCaves.RecordAsync(db, project, clock, ct);
        await generations.ChangedAsync(name, ct);
        try
        {
            if (await server.BranchRuleAsync(name, project.Branch, ct) is null)
            {
                await server.SetBranchRuleAsync(name, project.Branch, [], ct);
            }
        }
        catch (GitServerException)
        {
            // The reconciliation queued below sets it.
        }

        await sync.NowAsync(ct);
    }

    /// <summary>What a link to a hosted repository shows of it; null for a link to an address.</summary>
    public static async Task<PipelineHostedDto?> HostedOfAsync(SilexGisDbContext db, PipelineProject project, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.HostedRepository is not { } name)
        {
            return null;
        }

        var state = await db.GitServerStates.AsNoTracking().FirstOrDefaultAsync(s => s.Id == GitServerState.SingleId, ct);
        var pushers = GitServerFindings.Read(state?.Findings).PushListCount(name, project.Branch);
        return new PipelineHostedDto(name, project.RepositoryUrl, project.ProtectBranch, project.ProtectBranch ? 0 : pushers, project.TagPublications);
    }

    /// <summary>What the linking dialog is offered of the git server; null on an installation without one.</summary>
    public static async Task<PipelineGitServerOptionsDto?> LinkOptionsAsync(
        string? linkName,
        AccessContext ctx,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        GitServerOptions options,
        CancellationToken ct)
    {
        if (!options.Enabled)
        {
            return null;
        }

        // Asked of the state as the last look left it, never of the server: the dialog opens often.
        var available = await db.GitServerStates.AsNoTracking()
            .AnyAsync(s => s.Id == GitServerState.SingleId && s.AdoptedAt != null, ct);
        var attachable = new List<PipelineAttachableRepositoryDto>();
        if (available)
        {
            var names = await db.PipelineProjects.AsNoTracking()
                .Where(p => p.HostedRepository != null)
                .Select(p => p.HostedRepository!)
                .Distinct()
                .OrderBy(n => n)
                .ToListAsync(ct);
            foreach (var name in names)
            {
                if (await MayAttachAsync(name, ctx, db, access, protection, ct))
                {
                    attachable.Add(new PipelineAttachableRepositoryDto(name));
                }
            }
        }

        return new PipelineGitServerOptionsDto(
            available, options.PublicUrl, HostedRepositories.CloneUrlPrefix(options), GitAccountRules.ProposeRepositoryName(linkName), attachable);
    }

    /// <summary>
    /// <c>PUT /pipeline-projects/{id}/draft-settings</c>: who may push a hosted link's branch, and
    /// whether its publications leave tags in the repository. Needs
    /// the right to change where the link fetches from. Until drafts exist, "SilexGIS alone" is
    /// refused: pushing the branch is then the only way to change the repository.
    /// </summary>
    public static async Task<Results<NoContent, UnauthorizedHttpResult, ProblemHttpResult>> DraftSettingsAsync(
        Guid id,
        PipelineDraftSettingsRequest request,
        SilexGisDbContext db,
        IAccessService access,
        FeatureProtection protection,
        IAccessContextAccessor accessAccessor,
        IOptions<GitServerOptions> options,
        GitServerSyncQueue sync,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        var found = await PipelineAccess.ProjectAsync(db, access, protection, ctx, id, PipelineRight.EditSource, ct);
        if (found.Problem is { } problem)
        {
            return problem;
        }

        if (!options.Value.Enabled)
        {
            return GitServerProblems.Of(GitAccessCodes.ServerNotEnabled)!;
        }

        var project = found.Value!;
        if (project.HostedRepository is null)
        {
            return ApiProblems.Conflict(GitAccessCodes.NotHosted, "This link reads a repository at an address; its host decides who may push.");
        }

        if (request.ProtectBranch == true)
        {
            return ApiProblems.Conflict(
                GitAccessCodes.ProtectionNeedsDrafts,
                "Letting only SilexGIS push needs drafts, which this installation does not have: pushing the branch is the only way to change the repository.");
        }

        if (request.TagPublications is { } tags && project.TagPublications != tags)
        {
            project.TagPublications = tags;
            await db.SaveChangesAsync(ct);
        }

        if (request.ProtectBranch is { } protect && project.ProtectBranch != protect)
        {
            project.ProtectBranch = protect;
            await db.SaveChangesAsync(ct);
        }

        await sync.NowAsync(ct);
        return TypedResults.NoContent();
    }

    // Whether the caller may change the source of a link that already builds the repository.
    private static async Task<bool> MayAttachAsync(
        string name, AccessContext ctx, SilexGisDbContext db, IAccessService access, FeatureProtection protection, CancellationToken ct)
    {
        var users = await db.PipelineProjects.AsNoTracking().Where(p => p.HostedRepository == name).ToListAsync(ct);
        foreach (var link in users)
        {
            var (_, refused) = await PipelineAccess.CheckLinkAsync(
                db, access, protection, ctx, link, PipelineRight.EditSource, PipelineAccess.ProjectNotFoundCode, ct);
            if (refused is null)
            {
                return true;
            }
        }

        return false;
    }

    private static ProblemHttpResult HostedSourceFixed() =>
        ApiProblems.UnprocessableContent(
            GitAccessCodes.HostedSourceFixed,
            "A link's source on this installation's git server cannot be changed into another, nor another into one. Its branch can change.");
}
