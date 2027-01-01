// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The survey version a publication files under a cave it wrote to: one per publication, of the
/// link's survey (made with the first), ended succeeded, holding the commit's snapshot, the compiled
/// configuration and the compiler's log, recording the build and the release, and no output; none for
/// a build nobody published; an archive-only release's made once; and one taken back, survey and all,
/// when the publication in the end wrote nothing to the cave.
/// </summary>
/// <remarks>
/// The version writer is called as a publication calls it, inside a transaction; which caves a
/// publication wrote to — and so whether it asks for a version at all — is the publication's.
/// Builds and their files are written straight into the tables, every file a few invented bytes.
/// </remarks>
public sealed class PipelinePublishedVersionTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private const string Sha = "0f1e2d3c4b5a69788796a5b4c3d2e1f00f1e2d3c";

    private PipelineWriterKit kit = null!;

    public async ValueTask InitializeAsync() => kit = await PipelineWriterKit.StartAsync(postgres.ConnectionString, "pipe-pubversion");

    public ValueTask DisposeAsync() => kit.DisposeAsync();

    [Fact]
    public async Task A_publication_files_one_version_with_snapshot_configuration_and_log_and_no_output()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var release = await ReleaseWithBuildFilesAsync(projectId, caveId, ["main"], Plan("main"));

        var made = await MakeAsync(projectId, release, caveId);

        await kit.DbAsync(async db =>
        {
            var version = await db.SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == made.Version.Id);
            version.Status.ShouldBe(SurveyUploadStatus.Succeeded);
            version.Message.ShouldBe("Published as release 1.");
            version.Source.ShouldBe(SurveyOrigin.Therion);
            version.ClientName.ShouldBe("git");
            version.Description.ShouldBe($"main at {Sha}");
            version.RequestedBy.ShouldBe(kit.OwnerId);
            version.PublicLinkWanted.ShouldBe(
                false,
                "a published version asks for no public link: a repository's files reach the public only through a share of the link");
            var build = RepositoryBuildOptions.Read(version.Options).ShouldNotBeNull("known as a build's, so never run again on its own");
            build.Commit.ShouldBe(Sha);
            build.TargetId.ShouldBe("main");
            PublishedSurveyVersion.ReleaseOf(version.Options).ShouldBe(release.Id);
            version.Options.ShouldContain("\"publicationNumber\":");

            var survey = await db.CaveSurveys.AsNoTracking().SingleAsync(s => s.Id == version.CaveSurveyId);
            survey.ExternalKey.ShouldBe("repository-" + projectId.ToString("N"));
            (await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).CaveSurveyId.ShouldBe(survey.Id);

            var files = await db.SurveyUploadFiles.AsNoTracking().Where(f => f.SurveyUploadId == version.Id).ToListAsync();
            files.Select(f => f.Role).Order().ShouldBe(
                [SurveyUploadFileRole.Archive, SurveyUploadFileRole.GeneratedConfig, SurveyUploadFileRole.Log]);
            files.ShouldNotContain(f => f.Role == SurveyUploadFileRole.Output, "what a publication wrote is in its slots");
            (await db.SurveySources.CountAsync(s => s.SurveyUploadId == version.Id)).ShouldBe(3);
            (await db.SurveyCompilations.CountAsync(c => db.SurveySources.Any(s => s.Id == c.SurveySourceId && s.SurveyUploadId == version.Id)))
                .ShouldBe(1, "the log is read as any compiled version's is");
        });

        // The next publication is the survey's next version.
        var next = await ReleaseWithBuildFilesAsync(projectId, caveId, ["main"], Plan("main", "changed"));
        var later = await MakeAsync(projectId, next, caveId);
        later.Survey.Id.ShouldBe(made.Survey.Id);
        later.Version.VersionAt.ShouldBeGreaterThan(made.Version.VersionAt);
    }

    [Fact]
    public async Task A_version_is_filed_with_what_the_publication_staged_and_copies_nothing_itself()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var release = await ReleaseWithBuildFilesAsync(projectId, caveId, ["main"], Plan("main"));

        await using var scope = kit.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var publication = await PublishingTestData.PublicationAsync(db, release, kit.OwnerId, status: PipelinePublicationStatus.Applying);
        var sources = await PublishedSurveyVersion.SourcesToStageAsync(db, release, CancellationToken.None);
        var staged = await scope.ServiceProvider.GetRequiredService<PublishStaging>().StageAsync(
            publication, new PublishPlan(null, [], [], []), [], sources, kit.OwnerId, CancellationToken.None);

        // The snapshot, the configuration and the log are on the row before the apply begins.
        var listed = await kit.DbAsync(d => d.PipelinePublications.AsNoTracking().Where(p => p.Id == publication.Id).Select(p => p.Staged).SingleAsync());
        var entries = PublicationStaged.Read(listed);
        entries.Select(e => e.Source).Order(StringComparer.Ordinal)
            .ShouldBe([ArtefactKinds.GitSnapshot, ArtefactKinds.TherionConfig, ArtefactKinds.TherionLog]);
        var before = FakePublishing.StoredFiles(kit.FilesRoot);

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var link = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);
            var cave = await db.Features.AsNoTracking().SingleAsync(f => f.Id == caveId);
            var publisher = await AccessContextResolver.ResolveAsync(db, kit.OwnerId);
            await scope.ServiceProvider.GetRequiredService<PublishedSurveyVersion>()
                .MakeAsync(link, release, publication, null, cave, publisher, staged.Sources, CancellationToken.None);
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }

        // Nothing was copied under the lock, and every file the version holds is one the row listed.
        FakePublishing.StoredFiles(kit.FilesRoot).ShouldBe(before);
        var paths = entries.Select(e => e.Path).ToList();
        (await kit.DbAsync(d => d.StoredFiles.CountAsync(f => paths.Contains(f.StoragePath)))).ShouldBe(3);
    }

    [Fact]
    public async Task A_build_nobody_published_files_no_version()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        await ReleaseWithBuildFilesAsync(projectId, caveId, ["main"], Plan("main"));

        await kit.DbAsync(async db => (await db.SurveyUploads.CountAsync(u => u.CaveFeatureId == caveId)).ShouldBe(0));
    }

    [Fact]
    public async Task Two_targets_of_one_cave_have_their_configurations_and_logs_named_apart()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var release = await ReleaseWithBuildFilesAsync(projectId, caveId, ["north", "south"], Plan("north"), Plan("south"));

        var made = await MakeAsync(projectId, release, caveId);

        await kit.DbAsync(async db =>
        {
            var names = await db.SurveyUploadFiles.AsNoTracking()
                .Where(f => f.SurveyUploadId == made.Version.Id && f.Role != SurveyUploadFileRole.Archive)
                .Select(f => f.Name)
                .ToListAsync();
            names.Count.ShouldBe(4);
            names.Count(n => n.StartsWith("north-", StringComparison.Ordinal)).ShouldBe(2);
            names.Count(n => n.StartsWith("south-", StringComparison.Ordinal)).ShouldBe(2);
        });
    }

    /// <summary>
    /// The configuration and the log of a repository built into several caves name the stations of all of
    /// them, and whoever may place the version's own cave reads its files. So they are left with the build when
    /// the location of another is protected, and the version says only which compiler made it.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_configuration_and_the_log_are_not_filed_when_another_cave_of_the_repository_is_protected(bool neighbourProtected)
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var neighbour = await kit.CaveAsync(neighbourProtected);
        await kit.DbAsync(db => PublishingTestData.BindAsync(db, projectId, "south", neighbour, kit.OwnerId));
        var release = await ReleaseWithBuildFilesAsync(projectId, caveId, ["main", "south"], Plan("main"), Plan("south"));
        Guid[] covered = [caveId, neighbour];
        await kit.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Tools, """{"main":{"toolVersion":"6.9.9"}}""")
                .SetProperty(r => r.CoveredCaves, covered)));
        release = await kit.DbAsync(db => db.PipelineReleases.AsNoTracking().SingleAsync(r => r.Id == release.Id));

        var made = await MakeAsync(projectId, release, caveId);

        await kit.DbAsync(async db =>
        {
            var version = await db.SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == made.Version.Id);
            version.CompilerVersion.ShouldBe("6.9.9");
            (version.LogTail is null).ShouldBe(neighbourProtected);
            var roles = await db.SurveyUploadFiles.AsNoTracking().Where(f => f.SurveyUploadId == version.Id).Select(f => f.Role).ToListAsync();
            SurveyUploadFileRole[] filed = neighbourProtected ? [] : [SurveyUploadFileRole.GeneratedConfig, SurveyUploadFileRole.Log];
            roles.Order().ToArray().ShouldBe(filed, "of the cave's own target alone, and only while the neighbour is open");
            (await db.SurveySources.CountAsync(s => s.SurveyUploadId == version.Id)).ShouldBe(roles.Count);
            (await db.SurveyCompilations.CountAsync(c => db.SurveySources.Any(s => s.Id == c.SurveySourceId && s.CaveFeatureId == caveId)))
                .ShouldBe(neighbourProtected ? 0 : 1);
        });
    }

    [Fact]
    public async Task An_archive_only_releases_version_is_made_once()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var release = await ReleaseWithBuildFilesAsync(projectId, caveId, ["main"]);

        var first = await MakeAsync(projectId, release, caveId);
        var second = await MakeAsync(projectId, release, caveId);

        second.Version.Id.ShouldBe(first.Version.Id);
        await kit.DbAsync(async db =>
        {
            (await db.SurveyUploads.CountAsync(u => u.CaveFeatureId == caveId)).ShouldBe(1);
            (await db.SurveyUploads.AsNoTracking().SingleAsync(u => u.Id == first.Version.Id)).Message.ShouldBe(SurveyPipelineNotes.NoCompiler);
        });
    }

    [Fact]
    public async Task A_version_taken_back_leaves_no_version_and_no_survey_it_made()
    {
        var (caveId, projectId) = await CaveAndLinkAsync();
        var release = await ReleaseWithBuildFilesAsync(projectId, caveId, ["main"], Plan("main"));

        await using var scope = kit.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<PublishedSurveyVersion>();
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var made = await MakeInAsync(scope.ServiceProvider, projectId, release, caveId);
            var documents = await db.SurveySources.AsNoTracking().Where(s => s.SurveyUploadId == made.Version.Id).Select(s => s.DocumentId).ToListAsync();
            documents.Count.ShouldBe(3);

            await writer.WithdrawAsync(made, CancellationToken.None);
            await transaction.CommitAsync();

            (await db.SurveyUploads.CountAsync(u => u.CaveFeatureId == caveId)).ShouldBe(0);
            (await db.CaveSurveys.CountAsync(s => s.CaveFeatureId == caveId)).ShouldBe(0);
            (await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == projectId)).CaveSurveyId.ShouldBeNull();
            (await db.Documents.CountAsync(d => documents.Contains(d.Id))).ShouldBe(0);
            (await db.UploadBatches.CountAsync(b => b.Id == made.Version.UploadBatchId)).ShouldBe(0);
        }
    }

    private async Task<(Guid CaveId, Guid ProjectId)> CaveAndLinkAsync()
    {
        var caveId = await kit.CaveAsync(locationProtected: false);
        return (caveId, await kit.LinkAsync(caveId));
    }

    private static MadeUpOutput Plan(string target, string word = "plan") =>
        new(target, "plan", "document", Encoding.UTF8.GetBytes($"{word} of {target}"), $"{target}/plan.pdf");

    /// <summary>
    /// A release with its build, whose compiles of <paramref name="targets"/> left a configuration and a
    /// log each, and whose fetch left the commit's snapshot.
    /// </summary>
    private async Task<PipelineRelease> ReleaseWithBuildFilesAsync(Guid projectId, Guid caveId, string[] targets, params MadeUpOutput[] outputs)
    {
        await using var scope = kit.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var store = scope.ServiceProvider.GetRequiredService<PipelineArtefactStore>();
        var release = await PublishingTestData.ReleaseAsync(db, store, projectId, outputs, coveredCaves: [caveId], commitSha: Sha);
        var run = await ReleaseBuildTestData.BuildOfAsync(db, release);
        var steps = await db.PipelineStepRuns.Where(s => s.PipelineRunId == run.Id).ToListAsync();
        var fetch = new PipelineStepRun { PipelineRunId = run.Id, StepId = "fetch", StepType = PipelineSteps.GitFetch, Status = PipelineStatus.Succeeded };
        db.PipelineStepRuns.Add(fetch);
        await AddAsync(db, store, run, fetch, null, "source", ArtefactKinds.GitSnapshot, "snapshot.tar", $"snapshot {Guid.NewGuid():N}");
        foreach (var target in targets)
        {
            var compile = steps.FirstOrDefault(s => s.TargetId == target);
            if (compile is null)
            {
                compile = new PipelineStepRun
                {
                    PipelineRunId = run.Id,
                    StepId = PipelinePlanner.CompileStepPrefix + target,
                    StepType = PipelineSteps.TherionCompile,
                    TargetId = target,
                    Status = PipelineStatus.Succeeded,
                };
                db.PipelineStepRuns.Add(compile);
            }

            await AddAsync(db, store, run, compile, target, "config", ArtefactKinds.TherionConfig, "thconfig", $"source main.th of {target}\n");
            await AddAsync(db, store, run, compile, target, "log", ArtefactKinds.TherionLog, "therion.log", $"invented log of {target} {Guid.NewGuid():N}\n");
        }

        await db.SaveChangesAsync();
        return release;
    }

    private static async Task AddAsync(
        SilexGisDbContext db, PipelineArtefactStore store, PipelineRun run, PipelineStepRun step, string? target,
        string port, string kind, string path, string text)
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(text));
        var blob = await store.PutAsync(content, long.MaxValue, CancellationToken.None);
        db.PipelineArtefacts.Add(new PipelineArtefact
        {
            PipelineRunId = run.Id,
            PipelineStepRunId = step.Id,
            Port = port,
            Kind = kind,
            Path = path,
            Sha256 = blob.Sha256,
            SizeBytes = blob.SizeBytes,
            TargetId = target,
        });
    }

    private async Task<PublishedVersion> MakeAsync(Guid projectId, PipelineRelease release, Guid caveId)
    {
        await using var scope = kit.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var made = await MakeInAsync(scope.ServiceProvider, projectId, release, caveId);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return made;
    }

    private async Task<PublishedVersion> MakeInAsync(IServiceProvider services, Guid projectId, PipelineRelease release, Guid caveId)
    {
        var db = services.GetRequiredService<SilexGisDbContext>();
        var writer = services.GetRequiredService<PublishedSurveyVersion>();
        var publication = await PublishingTestData.PublicationAsync(db, release, kit.OwnerId);
        var link = await db.PipelineProjects.AsNoTracking().SingleAsync(p => p.Id == projectId);
        var cave = await db.Features.AsNoTracking().SingleAsync(f => f.Id == caveId);
        var publisher = await AccessContextResolver.ResolveAsync(db, kit.OwnerId);

        // The snapshot, configurations and logs are staged first, as a publication stages them.
        var sources = await PublishedSurveyVersion.SourcesToStageAsync(db, release, CancellationToken.None);
        var staged = await services.GetRequiredService<PublishStaging>().StageAsync(
            publication, new PublishPlan(null, [], [], []), [], sources, kit.OwnerId, CancellationToken.None);
        return await writer.MakeAsync(link, release, publication, null, cave, publisher, staged.Sources, CancellationToken.None);
    }
}
