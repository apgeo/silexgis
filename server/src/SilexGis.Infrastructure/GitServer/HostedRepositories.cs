// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>How a request to make a hosted repository ended: the row, or a stable code.</summary>
public sealed record HostedRepositoryOutcome(GitHostedRepository? Repository, string? Problem);

/// <summary>
/// The repositories SilexGIS makes on the installation's own git server for links: made with a
/// link, archived when the last link goes, and how a build reaches one.
/// </summary>
/// <remarks>
/// <para>
/// <b>Made in one request, undone in one.</b> The row and its first cave, then the empty repository
/// on the server, then its branch's rule; the caller then writes the link. A step that fails undoes
/// those before it — the repository, being empty, is deleted — so a failed request leaves nothing
/// behind on either side.
/// </para>
/// <para>
/// <b>The branch is protected from the start.</b> A rule is set with the repository, for a branch
/// that does not exist yet: pushes by the service account alone until the reconciliation, queued at
/// once, adds the people the link lets push.
/// </para>
/// </remarks>
public sealed class HostedRepositories(
    SilexGisDbContext db,
    IGitServer server,
    GitServerSyncQueue sync,
    TimeProvider clock,
    ILogger<HostedRepositories> logger)
{
    /// <summary>
    /// The one place a trusted source is made: a hosted repository at the git server's internal
    /// address, read with the service account's own token. Its address is built here from the
    /// installation's settings and the repository's name, never taken from a row or a request: a
    /// trusted source may name an http address on the server's own network, which no address a
    /// person types may.
    /// </summary>
    public static GitSource SourceOf(GitServerOptions options, string repository, string branch, string serviceToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrEmpty(repository);
        var url = $"{options.InternalUrl.TrimEnd('/')}/{Uri.EscapeDataString(options.Organization)}/{Uri.EscapeDataString(repository)}.git";
        return GitSource.MadeTrusted(url, branch, options.ServiceUser, serviceToken);
    }

    /// <summary>Where people clone a hosted repository from, with a token of their own.</summary>
    public static string CloneUrl(GitServerOptions options, string repository) =>
        $"{CloneUrlPrefix(options)}{Uri.EscapeDataString(repository)}.git";

    /// <summary>
    /// What every clone address of the installation's organisation starts with: the public address
    /// and the organisation, ending in a slash. A repository's address is this, its name and <c>.git</c>.
    /// </summary>
    public static string CloneUrlPrefix(GitServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return $"{(options.PublicUrl ?? string.Empty).TrimEnd('/')}/{Uri.EscapeDataString(options.Organization)}/";
    }

    /// <summary>
    /// Whether <paramref name="url"/>, an address somebody typed, names the installation's own git
    /// server — whose repositories are linked by choosing them, never by their address.
    /// </summary>
    public static bool NamesTheServer(GitServerOptions options, string? url)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled || !Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var typed) || string.IsNullOrEmpty(typed.Host))
        {
            return false;
        }

        foreach (var own in new[] { options.PublicUrl, options.InternalUrl })
        {
            if (Uri.TryCreate(own, UriKind.Absolute, out var address)
                && string.Equals(address.Host, typed.Host, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Makes the repository <paramref name="name"/> for the link <paramref name="projectId"/>, which
    /// the caller writes next: the row and its first cave, the repository, its branch's rule.
    /// Refused with <c>pipeline_project.repository_name_unavailable</c> for a name that is taken or
    /// that the server does not allow — one code for both, so the answer does not say which names
    /// exist — or <c>git_server.unreachable</c>.
    /// </summary>
    public async Task<HostedRepositoryOutcome> CreateAsync(
        string name, string branch, Guid projectId, Guid caveId, Guid createdBy, CancellationToken ct)
    {
        if (await db.GitHostedRepositories.AnyAsync(r => r.Name == name, ct))
        {
            return new(null, GitAccessCodes.RepositoryNameUnavailable);
        }

        var now = clock.GetUtcNow();
        var row = new GitHostedRepository { Name = name, CreatedBy = createdBy };
        db.GitHostedRepositories.Add(row);
        db.GitHostedRepositoryCaves.Add(new GitHostedRepositoryCave
        {
            RepositoryName = name, CaveFeatureId = caveId, AddedAt = now, AddedByProject = projectId,
        });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return new(null, GitAccessCodes.RepositoryNameUnavailable);
        }

        GitRemoteRepository made;
        try
        {
            made = await server.CreateRepositoryAsync(name, branch, ct);
        }
        catch (GitServerException e)
        {
            logger.LogWarning("A hosted repository could not be made ({Failure}, {Status})", e.Failure, e.Status);
            await ForgetAsync(name, ct);
            return new(null, e.Failure is GitServerFailure.Conflict or GitServerFailure.Refused
                ? GitAccessCodes.RepositoryNameUnavailable
                : GitAccessCodes.ServerUnreachable);
        }

        row.RemoteId = made.Id;
        try
        {
            await server.SetBranchRuleAsync(name, branch, [], ct);
            await db.SaveChangesAsync(ct);
        }
        catch (GitServerException e)
        {
            logger.LogWarning("A new hosted repository's branch rule could not be set ({Failure}, {Status})", e.Failure, e.Status);
            await UndoAsync(name, ct);
            return new(null, GitAccessCodes.ServerUnreachable);
        }

        return new(row, null);
    }

    /// <summary>
    /// Takes back a repository <see cref="CreateAsync"/> made, when writing its link failed: the
    /// repository on the server, which is still empty, and the row.
    /// </summary>
    public async Task UndoAsync(string name, CancellationToken ct)
    {
        try
        {
            await server.DeleteRepositoryAsync(name, ct);
        }
        catch (GitServerException e) when (e.Failure != GitServerFailure.NotFound)
        {
            // Left for the reconciliation, which closes a repository of the organisation that no row names.
            logger.LogWarning("A hosted repository made for a link that was not written could not be deleted ({Failure})", e.Failure);
        }

        await ForgetAsync(name, ct);
    }

    /// <summary>
    /// After a link's branch changed: the old branch's rule goes unless another link builds it, the
    /// new branch's is set, and the reconciliation puts the push list back at once.
    /// </summary>
    public async Task BranchChangedAsync(PipelineProject project, string oldBranch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.HostedRepository is not { } name)
        {
            return;
        }

        try
        {
            if (!await BuiltByAnotherAsync(name, oldBranch, project.Id, ct))
            {
                await RemoveRuleAsync(name, oldBranch, ct);
            }

            if (await server.BranchRuleAsync(name, project.Branch, ct) is null)
            {
                await server.SetBranchRuleAsync(name, project.Branch, [], ct);
            }
        }
        catch (GitServerException e)
        {
            logger.LogWarning("A hosted link's branch rules could not be changed now ({Failure}); the reconciliation will", e.Failure);
        }

        await sync.NowAsync(ct);
    }

    /// <summary>
    /// After a link of <paramref name="name"/> was removed. Its caves stay in the repository's set.
    /// When it was the last link: every collaborator removed, then the repository archived — now when
    /// the server answers, else by the reconciliation.
    /// </summary>
    public async Task UnlinkedAsync(string name, string branch, CancellationToken ct)
    {
        var row = await db.GitHostedRepositories.FirstOrDefaultAsync(r => r.Name == name, ct);
        if (row is null)
        {
            return;
        }

        var stillUsed = await db.PipelineProjects.AnyAsync(p => p.HostedRepository == name, ct);
        try
        {
            if (!await BuiltByAnotherAsync(name, branch, null, ct))
            {
                await RemoveRuleAsync(name, branch, ct);
            }

            if (!stillUsed && row.State == GitHostedRepositoryState.Active)
            {
                foreach (var collaborator in (await server.ListCollaboratorsAsync(name, ct)).Keys)
                {
                    await server.RemoveCollaboratorAsync(name, collaborator, ct);
                }

                await server.SetArchivedAsync(name, true, ct);
            }
        }
        catch (GitServerException e)
        {
            logger.LogWarning("A hosted repository could not be closed after its link went ({Failure}); the reconciliation will", e.Failure);
        }

        if (!stillUsed && row.State == GitHostedRepositoryState.Active)
        {
            row.State = GitHostedRepositoryState.Archived;
            row.ArchivedAt = clock.GetUtcNow();
            await db.SaveChangesAsync(ct);
        }

        await sync.NowAsync(ct);
    }

    private Task<bool> BuiltByAnotherAsync(string name, string branch, Guid? except, CancellationToken ct) =>
        db.PipelineProjects.AnyAsync(p => p.HostedRepository == name && p.Branch == branch && p.Id != except, ct);

    private async Task RemoveRuleAsync(string name, string branch, CancellationToken ct)
    {
        try
        {
            await server.RemoveBranchRuleAsync(name, branch, ct);
        }
        catch (GitServerException e) when (e.Failure == GitServerFailure.NotFound)
        {
            // Already gone.
        }
    }

    // The rows go by statement, with nothing tracked: the row and its first cave were saved together
    // and are still tracked, and a tracked delete would try the cave a second time.
    private async Task ForgetAsync(string name, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        await db.GitHostedRepositoryCaves.Where(c => c.RepositoryName == name).ExecuteDeleteAsync(ct);
        await db.GitHostedRepositories.Where(r => r.Name == name).ExecuteDeleteAsync(ct);
    }
}

/// <summary>
/// The set of caves a hosted repository is held to: every cave any of its links ever covered. A
/// repository's history keeps every survey ever pushed to it whatever its links cover now, so the
/// set only grows — by this function — and only a full administrator's typed act takes a cave out.
/// </summary>
public static class HostedRepositoryCaves
{
    /// <summary>
    /// Adds the caves <paramref name="project"/> covers now to its repository's set: its own cave
    /// and every cave a target is bound to, in the bin or not — a cave in the bin still holds the
    /// repository closed to whoever cannot place it. A binding whose cave was purged names no cave
    /// and adds nothing. Never removes.
    /// </summary>
    public static async Task RecordAsync(SilexGisDbContext db, PipelineProject project, TimeProvider clock, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(clock);
        if (project.HostedRepository is not { } name)
        {
            return;
        }

        var caves = (await PipelineCaves.HeldByBuildAsync(db, project, ct)).Where(c => c != PipelineCaves.GoneCave).ToList();
        var known = await db.GitHostedRepositoryCaves.AsNoTracking()
            .Where(c => c.RepositoryName == name)
            .Select(c => c.CaveFeatureId)
            .ToListAsync(ct);
        var added = false;
        foreach (var cave in caves.Where(c => !known.Contains(c)))
        {
            db.GitHostedRepositoryCaves.Add(new GitHostedRepositoryCave
            {
                RepositoryName = name, CaveFeatureId = cave, AddedAt = clock.GetUtcNow(), AddedByProject = project.Id,
            });
            added = true;
        }

        if (added)
        {
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Another request recorded the same cave meanwhile: the set holds it either way.
                foreach (var entry in db.ChangeTracker.Entries<GitHostedRepositoryCave>().Where(x => x.State == EntityState.Added).ToList())
                {
                    entry.State = EntityState.Detached;
                }
            }
        }
    }

    /// <summary>The caves a hosted repository is held to.</summary>
    public static async Task<IReadOnlyList<Guid>> OfAsync(SilexGisDbContext db, string name, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await db.GitHostedRepositoryCaves.AsNoTracking()
            .Where(c => c.RepositoryName == name)
            .OrderBy(c => c.AddedAt).ThenBy(c => c.CaveFeatureId)
            .Select(c => c.CaveFeatureId)
            .ToListAsync(ct);
    }
}
