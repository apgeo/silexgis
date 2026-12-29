// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Planning;
using SilexGis.Infrastructure.Pipelines.Steps;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Joins;

/// <summary>An upload's survey as a join takes it.</summary>
/// <param name="Entry">The survey file's name.</param>
/// <param name="Tree">It and its drawings, by their names.</param>
public sealed record JoinUploadFiles(string Entry, JoinTree Tree);

/// <summary>Where the files of the two sides come from: the commit from the repository or the build store, the survey from its upload.</summary>
public sealed class PipelineJoinFiles(
    SilexGisDbContext db,
    IFileStore files,
    GitRemote git,
    PipelineSources sources,
    PipelineArtefactStore store,
    PipelineTemplateStore templates,
    IOptions<PipelineOptions> options)
{
    /// <summary>
    /// Writes the newest commit of the link's branch into <paramref name="tar"/> and answers which
    /// one it is; a commit a build has fetched already is taken from the store.
    /// </summary>
    public async Task<string> FetchAsync(PipelineProject project, string work, string tar, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        var source = await sources.OfAsync(project, ct);
        var head = await git.HeadAsync(source, work, ct);
        if (await StoredSnapshots.FindAsync(db, store, project.Id, head, besides: null, ct) is { } stored)
        {
            await store.MaterialiseAsync(stored.Sha256, stored.SizeBytes, tar, ct);
            return head;
        }

        await using var file = new FileStream(tar, FileMode.Create, FileAccess.Write);
        return await git.ArchiveAsync(source, work, file, ct);
    }

    /// <summary>The commit's files, written out into <paramref name="folder"/>: links left out, and every path that leaves the folder refused.</summary>
    public async Task<JoinTree> UnpackAsync(string tar, string folder, CancellationToken ct)
    {
        await using var stream = File.OpenRead(tar);
        var settings = options.Value;
        var read = await RepositorySnapshot.ExtractAsync(stream, folder, settings.MaxRepositoryBytes, settings.MaxRepositoryFiles, ct);
        return JoinTree.Of(folder, read.Files);
    }

    /// <summary>
    /// The build targets the commit's own pipeline file names, or, when it has none, those of the
    /// link's settings: read, checked and resolved as a build does.
    /// </summary>
    /// <exception cref="JoinRefusal">The definition cannot be read, or names no target.</exception>
    public async Task<IReadOnlyList<JoinBuildTarget>> TargetsAsync(PipelineProject project, JoinTree tree, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(tree);
        PipelineFileResult read;
        if (tree.Read(PipelineDefinition.FileName) is { } file)
        {
            if (file.Length > PipelineFile.MaxBytes)
            {
                throw new JoinRefusal(JoinCodes.DefinitionUnreadable, PipelineDefinition.FileName);
            }

            var yaml = PipelineYamlReader.Read(file);
            read = yaml.Root is null
                ? throw new JoinRefusal(JoinCodes.DefinitionUnreadable, PipelineDefinition.FileName)
                : PipelineFileValidator.Validate(
                    yaml.Root, yaml.Positions, yaml.PlainScalars, await templates.CatalogueForAsync(yaml.Root, ct), templates.Limits);
        }
        else
        {
            read = JsonNode.Parse(project.Definition) is JsonObject stored
                ? PipelineFileValidator.Validate(stored, null, null, await templates.CatalogueForAsync(stored, ct), templates.Limits)
                : new PipelineFileResult(null, []);
        }

        return read.Definition is { Targets.Count: > 0 } definition
            ? [.. definition.Targets.Select(t => new JoinBuildTarget(t.Id, t.Thconfig.Replace('\\', '/')))]
            : throw new JoinRefusal(JoinCodes.DefinitionUnreadable);
    }

    /// <summary>
    /// The upload's one Therion survey and its drawings: the bytes that came with the upload, found by
    /// their digest, whatever has been added to their documents since.
    /// </summary>
    /// <exception cref="JoinRefusal">There is no survey, more than one, or a file is gone or too large.</exception>
    public async Task<JoinUploadFiles> UploadAsync(Guid uploadId, JoinLimits limits, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var rows = await db.SurveyUploadFiles.AsNoTracking()
            .Where(f => f.SurveyUploadId == uploadId
                && (f.Role == SurveyUploadFileRole.TherionSource || f.Role == SurveyUploadFileRole.TherionSketch))
            .OrderBy(f => f.Name)
            .ToListAsync(ct);
        var surveys = rows.Where(f => f.Role == SurveyUploadFileRole.TherionSource).ToList();
        if (surveys.Count != 1)
        {
            throw new JoinRefusal(surveys.Count == 0 ? JoinCodes.NoTherionSource : JoinCodes.SeveralSources);
        }

        var documents = rows.Select(r => r.DocumentId).OfType<Guid>().ToArray();
        var stored = await (
            from version in db.DocumentVersions.AsNoTracking()
            join blob in db.StoredFiles.AsNoTracking() on version.Id equals blob.DocumentVersionId
            where documents.Contains(version.DocumentId) && blob.ConvertedFromFileId == null
            select new { version.DocumentId, blob.Sha256, blob.StoragePath, blob.SizeBytes })
            .ToListAsync(ct);
        var contents = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        long total = 0;
        foreach (var row in rows)
        {
            var blob = stored.FirstOrDefault(s => s.DocumentId == row.DocumentId && string.Equals(s.Sha256, row.Sha256, StringComparison.OrdinalIgnoreCase))
                ?? throw new JoinRefusal(JoinCodes.SourceMissing, row.Name);
            total += blob.SizeBytes;
            if (blob.SizeBytes > limits.FileBytes || total > limits.SideBytes)
            {
                throw new JoinRefusal(JoinCodes.TooLarge, row.Name);
            }

            contents[row.Name] = await ReadAsync(blob.StoragePath, blob.SizeBytes, row.Name, ct);
        }

        return new JoinUploadFiles(surveys[0].Name, JoinTree.Of(contents));
    }

    private async Task<byte[]> ReadAsync(string storagePath, long size, string name, CancellationToken ct)
    {
        try
        {
            await using var stream = await files.OpenReadAsync(storagePath, ct);
            var bytes = new byte[size];
            await stream.ReadExactlyAsync(bytes, ct);
            return bytes;
        }
        catch (IOException)
        {
            throw new JoinRefusal(JoinCodes.SourceMissing, name);
        }
    }
}
