// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SilexGis.Domain.Entities;
using SilexGis.Domain.GitAccess;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.GitServer;

/// <summary>
/// Leaves a publication's tag on its release's commit in the repository on the installation's own
/// git server, after the publication and apart from it.
/// </summary>
/// <remarks>
/// <para>
/// Queued in the publication's own transaction, so a publication that was undone leaves no tag, and
/// one that applied stands whatever becomes of its tag: a server that does not answer, or refuses,
/// is asked again with a growing delay for a week, and what became of it is on the publication's row.
/// </para>
/// <para>
/// The link is read as it is now, not as it was then: one that is no longer of a hosted repository,
/// or whose tags were switched off meanwhile, gets none. The repository is only ever the hosted
/// one the link names, on the installation's own server and still the one SilexGIS made there; there
/// is no path from here to an address somebody typed.
/// </para>
/// <para>
/// Run twice, it writes one tag: a tag of the name on the same commit is this one, already written.
/// On another commit it is somebody else's, and is left alone — a tag is never moved.
/// </para>
/// </remarks>
public sealed class GitPublishTagHandler(
    SilexGisDbContext db,
    GitServerBootstrap bootstrap,
    IGitServer server,
    IOptions<GitServerOptions> options,
    TimeProvider clock,
    ILogger<GitPublishTagHandler> logger) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.GitPublishTag;

    // A second run writes nothing twice, so a database that was away for a moment costs the tag nothing.
    public bool RetriesPassingFailures => true;

    /// <summary>
    /// A tag whose job was given up says so, instead of reading as one still being written for good.
    /// Nothing is asked of the server: whether the lost attempt wrote it is not known, and a tag that is
    /// there is harmless.
    /// </summary>
    public Task AbandonedAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        return PayloadOf(job) is { } payload ? GiveUpAsync(payload.PublicationId, ct) : Task.CompletedTask;
    }

    /// <summary>
    /// Gives an applied publication its tag's name and queues the writing of it, both added to the
    /// context for the caller's transaction. Nothing for a link of an address, one whose tags are off,
    /// or an installation without a git server.
    /// </summary>
    public static void Queue(SilexGisDbContext db, PipelineProject project, PipelinePublication publication, bool serverEnabled)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(publication);
        if (!serverEnabled || project.HostedRepository is null || !project.TagPublications)
        {
            return;
        }

        publication.TagName = PublicationTags.NameOf(project.Id, publication.Number);
        db.ProcessingJobs.Add(JobOf(publication.Id, retries: 0, notBefore: null));
    }

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (PayloadOf(job) is not { } payload)
        {
            return;
        }

        try
        {
            await TagAsync(payload, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && !JobRetry.WillBeRetried(job, e, ct))
        {
            db.ChangeTracker.Clear();
            await GiveUpAsync(payload.PublicationId, CancellationToken.None);
            throw;
        }
    }

    private Task GiveUpAsync(Guid publicationId, CancellationToken ct) =>
        db.PipelinePublications
            .Where(p => p.Id == publicationId && p.TagName != null && p.TaggedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.TagErrorCode, PublicationTags.FailedCode), ct);

    private async Task TagAsync(TagPayload payload, CancellationToken ct)
    {
        if (await db.PipelinePublications.FirstOrDefaultAsync(p => p.Id == payload.PublicationId, ct) is not { } publication
            || publication is not { Status: PipelinePublicationStatus.Applied, TaggedAt: null, TagName: { } tag })
        {
            return;
        }

        var project = await db.PipelineProjects.AsNoTracking().FirstAsync(p => p.Id == publication.PipelineProjectId, ct);
        if (!options.Value.Enabled || project.HostedRepository is not { } name || !project.TagPublications)
        {
            publication.TagName = null;
            publication.TagErrorCode = null;
            await db.SaveChangesAsync(ct);
            return;
        }

        var release = await db.PipelineReleases.AsNoTracking().FirstAsync(r => r.Id == publication.PipelineReleaseId, ct);
        try
        {
            if (await IsOursAsync(name, ct))
            {
                var message = PublicationTags.MessageOf(
                    release.Number, publication.Number, publication.Kind, publication.FinishedAt ?? publication.CreatedAt);
                publication.TagErrorCode = await WriteAsync(name, tag, release.CommitSha, message, ct) ? null : PublicationTags.NameTakenCode;
                publication.TaggedAt = publication.TagErrorCode is null ? clock.GetUtcNow() : null;
                await db.SaveChangesAsync(ct);
                return;
            }
        }
        catch (GitServerException e)
        {
            logger.LogWarning(
                "The tag of publication {PublicationId} was not written ({Failure}); the publication stands", publication.Id, e.Failure);
        }

        await LaterAsync(publication, payload.Retries + 1, ct);
    }

    /// <summary>Whether the server answers as SilexGIS's own and holds the repository SilexGIS made under this name, open to be written.</summary>
    private async Task<bool> IsOursAsync(string name, CancellationToken ct)
    {
        if (await bootstrap.EnsureAsync(ct) != GitServerStanding.Ready)
        {
            return false;
        }

        // A held repository is one whose git data and database disagree about their age: nothing is
        // written to it until an administrator has looked.
        var row = await db.GitHostedRepositories.AsNoTracking().FirstOrDefaultAsync(r => r.Name == name, ct);
        return row is { State: GitHostedRepositoryState.Active, HeldAt: null, RemoteId: { } id }
            && (await server.RepositoryAsync(name, ct)).Id == id;
    }

    /// <summary>Whether the tag is there on the commit when this ends; false when the name is another commit's.</summary>
    private async Task<bool> WriteAsync(string name, string tag, string commit, string message, CancellationToken ct)
    {
        try
        {
            await server.CreateTagAsync(name, tag, commit, message, ct);
            return true;
        }
        catch (GitServerException e) when (e.Failure is GitServerFailure.Conflict or GitServerFailure.Refused)
        {
            if (await server.TagCommitAsync(name, tag, ct) is not { } on)
            {
                throw;
            }

            return string.Equals(on, commit, StringComparison.OrdinalIgnoreCase);
        }
    }

    private async Task LaterAsync(PipelinePublication publication, int retries, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        if (now - (publication.FinishedAt ?? publication.CreatedAt) >= PublicationTags.TriedFor)
        {
            publication.TagErrorCode = PublicationTags.FailedCode;
        }
        else
        {
            publication.TagErrorCode = PublicationTags.RetryingCode;
            db.ProcessingJobs.Add(JobOf(publication.Id, retries, now.Add(PublicationTags.DelayBefore(retries))));
        }

        await db.SaveChangesAsync(ct);
    }

    private static ProcessingJob JobOf(Guid publicationId, int retries, DateTimeOffset? notBefore) => new()
    {
        Kind = ProcessingJobKinds.GitPublishTag,
        Payload = JsonSerializer.Serialize(new TagPayload(publicationId, retries), JsonSerializerOptions.Web),
        NotBefore = notBefore,
    };

    private static TagPayload? PayloadOf(ProcessingJob job)
    {
        try
        {
            return JsonSerializer.Deserialize<TagPayload>(job.Payload, JsonSerializerOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record TagPayload(Guid PublicationId, int Retries);
}
