// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Api.Tests.Support;

/// <summary>A thing of a cave a fake writer keeps: its role and the file it holds, by hash.</summary>
internal sealed class FakeThing(Guid id, PipelineSlotRole role, string? sha256)
{
    public Guid Id { get; } = id;

    public PipelineSlotRole Role { get; } = role;

    public string? Sha256 { get; set; } = sha256;

    public bool Busy { get; set; }
}

/// <summary>One write a fake writer was asked for: the thing (null for a create), the output, the kind.</summary>
internal sealed record FakeWrite(Guid? EntityId, string TargetId, string OutputId, PublishActionKind Kind);

/// <summary>
/// The stand-ins for publishing's writers and the switches a test throws on them: the things of the
/// caves, kept in memory; what each writer was asked; the call that fails, and how.
/// </summary>
/// <remarks>
/// <para>
/// A thing is written the moment the writer is asked, in memory and outside the transaction: a test
/// that makes a publication fail reads the database and the file store afterwards, never these.
/// The survey versions and the cave record are written as rows, in the publication's transaction.
/// </para>
/// <para>
/// A thing the test marks <see cref="BusyUnderLock"/> is free when its facts are read for advice
/// and busy when they are read under the lock — a sheet made busy between the plan and the apply.
/// A write of a busy thing is refused as a real writer refuses it, and recorded, so a test can say
/// the apply never asked.
/// </para>
/// </remarks>
internal sealed class FakePublishing
{
    private int writeCalls;

    public ConcurrentDictionary<Guid, FakeThing> Things { get; } = new();

    public ConcurrentBag<FakeWrite> Writes { get; } = [];

    /// <summary>Things that are free when read for advice and busy once read under the lock.</summary>
    public ConcurrentDictionary<Guid, bool> BusyUnderLock { get; } = new();

    /// <summary>Given the write's number, counted from one over the test, what it throws instead of writing.</summary>
    public Func<int, Exception?>? FailWrite { get; set; }

    /// <summary>By output id, the code a writer refuses that output's write with.</summary>
    public ConcurrentDictionary<string, string> Refuse { get; } = new(StringComparer.Ordinal);

    /// <summary>What making a survey version does first: throw, or cancel the run, or nothing.</summary>
    public Action? OnVersion { get; set; }

    /// <summary>What reading a thing's facts under the lock does first: a change made by hand meanwhile.</summary>
    public Action<FakeThing>? OnLockedFacts { get; set; }

    /// <summary>What reserving a file in the file store does first: a change made while the files are staged.</summary>
    public Func<Task>? OnStage { get; set; }

    public int VersionsMade;
    public int VersionsWithdrawn;

    public int Tended;

    /// <summary>What tending a slot does first: throw, failing the apply past its writes, or nothing.</summary>
    public Action? OnTend { get; set; }

    public int WriteCalls => writeCalls;

    public FakeThing Add(Guid id, PipelineSlotRole role, string? sha256)
    {
        var thing = new FakeThing(id, role, sha256);
        Things[thing.Id] = thing;
        return thing;
    }

    /// <summary>
    /// A thing of <paramref name="role"/> as rows of <paramref name="db"/>, added and not saved: the
    /// slots name real rows. A model and a sheet hold a stored file, of <paramref name="file"/> or made up.
    /// </summary>
    public static Guid AddRows(SilexGisDbContext db, PipelineSlotRole role, Guid caveId, Guid ownerId, StoredContent? file)
    {
        var document = new Document { Title = "Invented published document", OwnerUserId = ownerId, Visibility = Visibility.Private };
        db.Documents.Add(document);
        if (role == PipelineSlotRole.Document)
        {
            return document.Id;
        }

        var version = new DocumentVersion { DocumentId = document.Id, VersionNumber = 1, IsCurrent = true, UploadedBy = ownerId };
        db.DocumentVersions.Add(version);
        var stored = new StoredFile
        {
            DocumentVersionId = version.Id,
            StoragePath = file?.StoragePath ?? Guid.NewGuid().ToString("N"),
            OriginalName = file?.OriginalName ?? "invented.bin",
            MimeType = "application/octet-stream",
            SizeBytes = file?.SizeBytes ?? 1,
            Sha256 = file?.Sha256 ?? Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
            Kind = role == PipelineSlotRole.Model ? FileKind.Survey : FileKind.Raster,
        };
        db.StoredFiles.Add(stored);
        if (role == PipelineSlotRole.Model)
        {
            var model = new SurveyModel { CaveFeatureId = caveId, Name = "Invented published model", FileId = stored.Id, Format = SurveyModelFormat.Lox };
            db.SurveyModels.Add(model);
            return model.Id;
        }

        var map = new GeoreferencedMap
        {
            Name = "Invented published sheet",
            FileId = stored.Id,
            OwnerUserId = ownerId,
            CaveFeatureId = caveId,
            Status = RasterStatus.Ready,
            PlacementSource = PlacementSource.Manual,
        };
        db.GeoreferencedMaps.Add(map);
        return map.Id;
    }

    /// <summary>The services: the writers of every role, the version and record writers, a counting file store.</summary>
    public void Register(IServiceCollection services)
    {
        services.RemoveAll<ISlotWriter>();
        services.RemoveAll<IPublishedVersionWriter>();
        services.RemoveAll<ICaveRecordWriter>();
        services.AddSingleton(this);
        foreach (var role in new[] { PipelineSlotRole.Model, PipelineSlotRole.Document, PipelineSlotRole.MapSheet, PipelineSlotRole.VectorLayer })
        {
            services.AddScoped<ISlotWriter>(sp => new FakeSlotWriter(role, this, sp.GetRequiredService<SilexGisDbContext>()));
        }

        services.AddScoped<IPublishedVersionWriter>(sp => new FakeVersionWriter(this, sp.GetRequiredService<SilexGisDbContext>()));
        services.AddScoped<ICaveRecordWriter>(sp => new FakeCaveRecordWriter(sp.GetRequiredService<SilexGisDbContext>()));
        services.RemoveAll<IFileStore>();
        services.AddSingleton<CountingFileStore>(sp => new CountingFileStore(ActivatorUtilities.CreateInstance<LocalFileStore>(sp), this));
        services.AddSingleton<IFileStore>(sp => sp.GetRequiredService<CountingFileStore>());
    }

    internal int NextWrite() => Interlocked.Increment(ref writeCalls);

    /// <summary>
    /// The files of the file store under <paramref name="filesRoot"/>: those it names by year and
    /// month, which is every file it was given, and nothing of the build store or the keys beside it.
    /// </summary>
    public static IReadOnlyList<string> StoredFiles(string filesRoot) =>
        !Directory.Exists(filesRoot)
            ? []
            : [.. Directory.EnumerateFiles(filesRoot, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(filesRoot, f))
                .Where(f => Regex.IsMatch(f.Split(Path.DirectorySeparatorChar)[0], @"^\d{4}$"))
                .Order(StringComparer.Ordinal)];
}

/// <summary>A writer of one role over the fake things.</summary>
internal sealed class FakeSlotWriter(PipelineSlotRole role, FakePublishing state, SilexGisDbContext db) : ISlotWriter
{
    public PipelineSlotRole Role => role;

    public Task<SlotFacts> FactsAsync(PipelineSlot slot, bool forUpdate, CancellationToken ct)
    {
        var id = EntityOf(slot);
        if (id is null || !state.Things.TryGetValue(id.Value, out var thing))
        {
            return Task.FromResult(new SlotFacts(slot.Id, slot.TargetId, slot.OutputId, slot.Role, null, null, slot.LastSha256, false));
        }

        if (forUpdate)
        {
            state.OnLockedFacts?.Invoke(thing);
            if (state.BusyUnderLock.ContainsKey(thing.Id))
            {
                thing.Busy = true;
            }

            if (!state.Things.ContainsKey(thing.Id))
            {
                return Task.FromResult(new SlotFacts(slot.Id, slot.TargetId, slot.OutputId, slot.Role, null, null, slot.LastSha256, false));
            }
        }

        return Task.FromResult(new SlotFacts(slot.Id, slot.TargetId, slot.OutputId, slot.Role, thing.Id, thing.Sha256, slot.LastSha256, thing.Busy));
    }

    public async Task<SlotWritten> WriteAsync(SlotWrite write, CancellationToken ct)
    {
        var number = state.NextWrite();
        var existing = write.Slot is { } slot ? EntityOf(slot) : null;
        state.Writes.Add(new FakeWrite(existing, write.Output.TargetId, write.Output.OutputId, write.Kind));
        if (state.FailWrite?.Invoke(number) is { } failure)
        {
            throw failure;
        }

        if (state.Refuse.TryGetValue(write.Output.OutputId, out var code))
        {
            throw new SlotRefused(code);
        }

        FakeThing thing;
        if (existing is { } id && state.Things.TryGetValue(id, out var held))
        {
            if (held.Busy)
            {
                throw new SlotRefused(PublishCodes.EntityBusy);
            }

            thing = held;
        }
        else if (write.Kind == PublishActionKind.Update)
        {
            throw new SlotRefused(PublishCodes.ChangedMeanwhile);
        }
        else
        {
            var made = FakePublishing.AddRows(db, role, write.Cave.Id, write.Publisher.UserId, write.Files[0]);
            await db.SaveChangesAsync(ct);
            thing = state.Add(made, role, null);
        }

        thing.Sha256 = write.Files[0].Sha256;
        return new SlotWritten(thing.Id, null, new SlotNotes());
    }

    public Task<SlotNotes> TendAsync(
        PipelineSlot slot, Feature cave, IReadOnlyCollection<Guid> coveredCaves, SurveyUpload? version, AccessContext publisher, CancellationToken ct)
    {
        Interlocked.Increment(ref state.Tended);
        state.OnTend?.Invoke();
        return Task.FromResult(new SlotNotes());
    }

    private static Guid? EntityOf(PipelineSlot slot) => slot.Role switch
    {
        PipelineSlotRole.Model => slot.SurveyModelId,
        PipelineSlotRole.Document => slot.DocumentId,
        PipelineSlotRole.MapSheet => slot.GeoreferencedMapId,
        PipelineSlotRole.VectorLayer => slot.GeofileId,
        _ => null,
    };
}

/// <summary>Makes a publication's survey version as rows of its transaction, as the real one does.</summary>
internal sealed class FakeVersionWriter(FakePublishing state, SilexGisDbContext db) : IPublishedVersionWriter
{
    public Task<PublishedVersion> MakeAsync(
        PipelineProject link, PipelineRelease release, PipelinePublication publication, string? targetId, Feature cave,
        AccessContext publisher, PublishSources sources, CancellationToken ct)
    {
        state.OnVersion?.Invoke();
        Interlocked.Increment(ref state.VersionsMade);
        var survey = new CaveSurvey { CaveFeatureId = cave.Id, Title = "Invented published survey", Source = SurveyOrigin.Therion };
        db.CaveSurveys.Add(survey);
        var batch = new UploadBatch { StartedByUserId = publisher.UserId, Source = UploadSource.Interactive, Label = "invented publication" };
        db.UploadBatches.Add(batch);
        var version = new SurveyUpload
        {
            CaveFeatureId = cave.Id,
            CaveSurveyId = survey.Id,
            UploadBatchId = batch.Id,
            Source = SurveyOrigin.Therion,
            SurveyTitle = survey.Title,
            VersionAt = DateTimeOffset.UtcNow,
            RequestedBy = publisher.UserId,
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(24),
            Status = SurveyUploadStatus.Succeeded,
        };
        db.SurveyUploads.Add(version);
        return Task.FromResult(new PublishedVersion(survey, version));
    }

    public async Task WithdrawAsync(PublishedVersion made, CancellationToken ct)
    {
        Interlocked.Increment(ref state.VersionsWithdrawn);
        var batch = await db.UploadBatches.FirstOrDefaultAsync(b => b.Id == made.Version.UploadBatchId, ct);
        db.SurveyUploads.Remove(made.Version);
        await db.SaveChangesAsync(ct);
        if (batch is not null)
        {
            db.UploadBatches.Remove(batch);
        }

        db.CaveSurveys.Remove(made.Survey);
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Writes a cave record's figures through the change tracker, as the real one does.</summary>
internal sealed class FakeCaveRecordWriter(SilexGisDbContext db) : ICaveRecordWriter
{
    public async Task<IReadOnlyList<CaveRecordChange>> WriteAsync(
        Guid caveFeatureId, IReadOnlyList<CaveRecordChange> changes, AccessContext publisher, CancellationToken ct)
    {
        var cave = await db.Caves.FirstAsync(c => c.Id == caveFeatureId, ct);
        foreach (var change in changes)
        {
            var value = change.New is { } figure ? Math.Round((decimal)figure, 2) : (decimal?)null;
            if (change.Field == CaveRecordField.Length)
            {
                cave.SurveyedLength = value;
            }
            else
            {
                cave.Depth = value;
            }
        }

        return changes;
    }
}

/// <summary>The file store, counting what is written into it.</summary>
internal sealed class CountingFileStore(IFileStore inner, FakePublishing state) : IFileStore
{
    private int saves;
    private int exclusiveOpens;

    public int Saves => saves;

    public int ExclusiveOpens => exclusiveOpens;

    public async Task<string> SaveAsync(Stream content, string extension, CancellationToken ct = default)
    {
        Interlocked.Increment(ref saves);
        if (state.OnStage is { } hook)
        {
            await hook();
        }

        return await inner.SaveAsync(content, extension, ct);
    }

    public Task<IExclusiveContentWriter> OpenExclusiveAsync(string storagePath, CancellationToken ct = default)
    {
        Interlocked.Increment(ref exclusiveOpens);
        return inner.OpenExclusiveAsync(storagePath, ct);
    }

    public Task<Stream> OpenReadAsync(string storagePath, CancellationToken ct = default) => inner.OpenReadAsync(storagePath, ct);

    public Task DeleteAsync(string storagePath, CancellationToken ct = default) => inner.DeleteAsync(storagePath, ct);

    public string GetAbsolutePath(string storagePath) => inner.GetAbsolutePath(storagePath);
}

/// <summary>How a run of a publish job ended, as the queue would record it.</summary>
internal enum PublishRunEnd
{
    Succeeded,
    Failed,
    PutBack,
    Interrupted,
}

/// <summary>
/// Runs a queued publish job the way the queue's worker does: claimed, one change set recorded as
/// done for the account that asked for it, and a failure in passing put back for another attempt.
/// </summary>
internal static class PublishJob
{
    public static async Task<(PublishRunEnd End, Exception? Failure)> RunAsync(
        IServiceProvider hostServices, long jobId, CancellationToken ct = default)
    {
        await using var scope = hostServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var claimed = await db.ProcessingJobs
            .Where(j => j.Id == jobId && j.Status == ProcessingJobStatus.Queued)
            .ExecuteUpdateAsync(
                s => s
                    .SetProperty(j => j.Status, ProcessingJobStatus.Running)
                    .SetProperty(j => j.StartedAt, DateTimeOffset.UtcNow)
                    .SetProperty(j => j.Attempts, j => j.Attempts + 1)
                    .SetProperty(j => j.LeaseExpiresAt, DateTimeOffset.UtcNow.AddHours(1)),
                CancellationToken.None);
        if (claimed == 0)
        {
            throw new InvalidOperationException($"Job {jobId} is not queued.");
        }

        var job = await db.ProcessingJobs.SingleAsync(j => j.Id == jobId, CancellationToken.None);
        var changes = scope.ServiceProvider.GetRequiredService<IChangeContext>();
        changes.Begin(ChangeSource.Job);
        changes.ActFor(job.RequestedBy);
        var handler = scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == job.Kind);
        try
        {
            await handler.ExecuteAsync(job, ct);
        }
        catch (Exception e) when (ct.IsCancellationRequested)
        {
            // The process died under it: nothing more is recorded, the job stays as it was claimed.
            return (PublishRunEnd.Interrupted, e);
        }
        catch (Exception e) when (handler.RetriesPassingFailures && JobRetry.WillBeRetried(job, e, ct))
        {
            await SetAsync(hostServices, jobId, ProcessingJobStatus.Queued);
            return (PublishRunEnd.PutBack, e);
        }
        catch (Exception e)
        {
            // As the queue records a failure it will not retry: on the handler's own context, saving
            // whatever else it holds, unless the attempt left rows added.
            if (!db.ChangeTracker.Entries().Any(x => x.State == EntityState.Added))
            {
                job.Status = ProcessingJobStatus.Failed;
                job.CompletedAt = DateTimeOffset.UtcNow;
                job.LeaseExpiresAt = null;
                await db.SaveChangesAsync(CancellationToken.None);
                return (PublishRunEnd.Failed, e);
            }

            await SetAsync(hostServices, jobId, ProcessingJobStatus.Failed);
            return (PublishRunEnd.Failed, e);
        }

        await SetAsync(hostServices, jobId, ProcessingJobStatus.Succeeded);
        return (PublishRunEnd.Succeeded, null);
    }

    /// <summary>Puts a job's row where the queue would, through a context of its own.</summary>
    public static async Task SetAsync(IServiceProvider hostServices, long jobId, ProcessingJobStatus status)
    {
        await using var scope = hostServices.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var ended = status is ProcessingJobStatus.Succeeded or ProcessingJobStatus.Failed;
        await db.ProcessingJobs.Where(j => j.Id == jobId).ExecuteUpdateAsync(
            s => s
                .SetProperty(j => j.Status, status)
                .SetProperty(j => j.CompletedAt, ended ? DateTimeOffset.UtcNow : (DateTimeOffset?)null)
                .SetProperty(j => j.LeaseExpiresAt, (DateTimeOffset?)null));
    }
}
