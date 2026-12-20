// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Documents;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>Why staging could not take a release's files: the code the publication fails with.</summary>
public sealed class PublishStagingException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Takes a release's files out of the build store into the file store for the actions of a plan
/// that write one, outside any transaction, and lists each on the publication's row before its
/// bytes are written.
/// </summary>
/// <remarks>
/// <para>
/// The file store names a file only by writing one: it is not content-addressed, and the path a
/// save answers does not exist before the save. It does write into a path it is given, with
/// nobody else able to open it meanwhile, as resumable uploads do. So each file is made in two
/// steps — an empty file reserved under a name the store chose, that name added to the row in a
/// statement of its own, and only then the bytes written into it. A process killed at any point
/// leaves no content the row does not name; the one window left is between the store answering
/// the empty file's name and the row taking it, and what it can leave is an empty file.
/// </para>
/// <para>
/// An attempt started again uses what an earlier one staged for the same action: the file is read
/// back and checked against the release's hash, and copied again only when it does not match — a
/// copy cut short by the process dying.
/// </para>
/// </remarks>
public sealed class PublishStaging(
    SilexGisDbContext db,
    IFileStore fileStore,
    PipelineArtefactStore buildStore,
    ContentIntake intake,
    UploadAllowanceService allowances,
    ILogger<PublishStaging> logger)
{
    /// <summary>
    /// The stored content of every action of <paramref name="plan"/> that writes a file, keyed by
    /// the action it was taken for, with the row's <c>staged</c> list grown as each file is reserved.
    /// </summary>
    public async Task<IReadOnlyDictionary<StagedFor, StoredContent>> StageAsync(
        PipelinePublication publication,
        PublishPlan plan,
        IReadOnlyList<PipelineReleaseOutput> outputs,
        Guid publisherId,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(publication);
        ArgumentNullException.ThrowIfNull(plan);

        var wanted = new List<(StagedFor Key, PipelineReleaseOutput Output)>();
        foreach (var action in plan.Actions.Where(a => a.Kind is PublishActionKind.Create or PublishActionKind.Update))
        {
            var output = outputs.FirstOrDefault(o => o.TargetId == action.TargetId && o.OutputId == action.OutputId && o.Sha256 == action.Sha256)
                ?? throw new PublishStagingException(PublishCodes.ReleaseFilesGone, "The release has no file for an action of its plan.");
            wanted.Add((new StagedFor(action.TargetId, action.OutputId, action.Role, action.Kind, output.Sha256), output));
        }

        var staged = PublicationStaged.Read(publication).ToList();
        var toCopy = wanted.Where(w => staged.All(s => s.Key != w.Key)).ToList();
        if (toCopy.Count > 0)
        {
            var allowance = await allowances.ForAsync(publisherId, ct);
            var needed = toCopy.Sum(w => w.Output.SizeBytes);
            if (allowance.StoreQuotaBytes is { } cap && allowance.StoreUsedBytes + needed > cap)
            {
                throw new PublishStagingException(PublishCodes.FileStoreFull, "The file store has no room for the release's files.");
            }
        }

        var taken = new Dictionary<StagedFor, StoredContent>();
        foreach (var (key, output) in wanted)
        {
            var fileName = Path.GetFileName(output.Path);
            var entry = staged.FirstOrDefault(s => s.Key == key);
            if (entry is null)
            {
                // Reserved first and named on the row, so a process killed while the bytes are
                // being written leaves a file the row lists.
                var path = await fileStore.SaveAsync(Stream.Null, Path.GetExtension(fileName), ct);
                entry = new StagedFile(key.TargetId, key.OutputId, key.Role, key.Kind, key.Sha256, path);
                staged.Add(entry);
                publication.Staged = PublicationStaged.Write(staged);
                await db.SaveChangesAsync(ct);
            }

            taken[key] = await FillAsync(entry, output, fileName, ct);
        }

        return taken;
    }

    /// <summary>The file of a staged entry, its bytes written from the build store unless they are there already and whole.</summary>
    private async Task<StoredContent> FillAsync(StagedFile entry, PipelineReleaseOutput output, string fileName, CancellationToken ct)
    {
        try
        {
            var there = await intake.FromStoredAsync(entry.Path, fileName, null, ct);
            if (there.Sha256 == output.Sha256)
            {
                return there;
            }
        }
        catch (FileNotFoundException)
        {
            // Reserved and never written, or gone: written below.
        }

        Stream source;
        try
        {
            source = buildStore.OpenRead(output.Sha256);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new PublishStagingException(PublishCodes.ReleaseFilesGone, "A file of the release is no longer in the build store.");
        }

        await using (source)
        {
            await using var writer = await fileStore.OpenExclusiveAsync(entry.Path, ct);
            if (!await writer.WriteAtAsync(0, source, output.SizeBytes, ct))
            {
                throw new PublishStagingException(PublishCodes.ReleaseFilesGone, "A file of the release is shorter in the build store than the release says.");
            }
        }

        var stored = await intake.FromStoredAsync(entry.Path, fileName, null, ct);
        if (stored.Sha256 != output.Sha256)
        {
            logger.LogWarning(
                "A file of a release taken for publishing hashes to {Actual}, not {Expected}", stored.Sha256, output.Sha256);
            throw new PublishStagingException(PublishCodes.ReleaseFilesGone, "The build store does not hold what the release recorded.");
        }

        return stored;
    }
}
