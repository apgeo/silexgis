// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Domain.Scans;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Store;
using SilexGis.Infrastructure.Surveys;
using Therion.Cave3D;
using Therion.Cave3D.Parsing;

namespace SilexGis.Infrastructure.Pipelines.Releases;

/// <summary>The survey a build made of one target, placed on the earth; or the code of why there is none to compare.</summary>
/// <param name="Extraction">Its stations and legs, as a published model's are kept.</param>
/// <param name="Refusal">One of <see cref="ScanComparisonRefusals"/>.</param>
public sealed record ReleaseSurvey(SurveyGraphExtraction? Extraction, string? Refusal);

/// <summary>
/// Reads the survey of a release out of the model its build made, whether or not anybody published
/// it: seeing how a survey lies in a scan is of most use before it is published.
/// </summary>
public sealed class ReleaseSurveyReader(
    SilexGisDbContext db, PipelineArtefactStore store, SurveyGraphExtractor extractor, ILogger<ReleaseSurveyReader> logger)
{
    /// <summary>The largest model read, in bytes.</summary>
    public const long MaxModelBytes = 256L * 1024 * 1024;

    /// <summary>
    /// A target's models in the order they are tried in for what is said of its survey: the one that
    /// is published into the cave first, and a Loch model before a Survex one.
    /// </summary>
    public static IOrderedEnumerable<T> Models<T>(IEnumerable<T> files, Func<T, string> path, Func<T, bool> published)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(published);
        return files
            .Where(f => PublishDefaults.Extension(path(f)) is ".lox" or ".3d")
            .OrderBy(f => published(f) ? 0 : 1)
            .ThenBy(f => PublishDefaults.Extension(path(f)) == ".lox" ? 0 : 1);
    }

    /// <summary>The survey <paramref name="targetId"/>'s compile made for this release.</summary>
    public async Task<ReleaseSurvey> ReadAsync(Guid releaseId, string targetId, CancellationToken ct)
    {
        var figures = await db.PipelineReleases.AsNoTracking().Where(r => r.Id == releaseId).Select(r => r.Figures).FirstOrDefaultAsync(ct);
        var files = await db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == releaseId && o.TargetId == targetId && o.Part == 0)
            .OrderBy(o => o.Id)
            .ToListAsync(ct);
        var refusal = ScanComparisonRefusals.NoSurvey;
        foreach (var file in Models(files, f => f.Path, f => PublishingRoles.IsModel(f.Publish)))
        {
            if (file.SizeBytes > MaxModelBytes || !PipelineArtefactStore.IsBlobName(file.Sha256))
            {
                continue;
            }

            try
            {
                var bytes = new byte[file.SizeBytes];
                await using (var stream = store.OpenRead(file.Sha256))
                {
                    await stream.ReadExactlyAsync(bytes, ct);
                }

                // What reads a model does not look at the token. It is waited for only as long as the
                // caller has time: one made to be read slowly holds up itself and nobody else.
                var name = Path.GetFileName(file.Path);
                var model = await Task.Run(() => CaveModelReader.Read(bytes, name), CancellationToken.None).WaitAsync(ct);

                // An extended elevation is a drawing, and a model without a passage says nothing.
                if (model.IsExtendedElevation || ReleaseFigures.OfPassages(model) is null)
                {
                    continue;
                }

                // Placed as the published version would be. One that names no coordinate system would
                // be put at the cave's own point, which is a guess and no place to measure from.
                return (EpsgOf(figures, targetId) ?? SurveyPlacement.EpsgFrom(model.CoordinateSystem)) is { } epsg
                    ? new ReleaseSurvey(
                        await Task.Run(() => extractor.Extract(model, Guid.Empty, new SurveySourceDeclaration(epsg, null, null, 0)), CancellationToken.None).WaitAsync(ct),
                        null)
                    : new ReleaseSurvey(null, ScanComparisonRefusals.SurveyNotPlaced);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                refusal = ScanComparisonRefusals.SurveyGone;
            }
            catch (SurveySourceException e)
            {
                logger.LogWarning("The model {Sha256} of a release could not be placed: {ExceptionType}", file.Sha256, e.GetType().Name);
                return new ReleaseSurvey(null, ScanComparisonRefusals.SurveyUnreadable);
            }
            catch (Exception e) when (e is CaveFileFormatException or EndOfStreamException)
            {
                logger.LogWarning("The model {Sha256} of a release could not be read: {ExceptionType}", file.Sha256, e.GetType().Name);
                refusal = ScanComparisonRefusals.SurveyUnreadable;
            }
        }

        return new ReleaseSurvey(null, refusal);
    }

    private static int? EpsgOf(string? figures, string targetId)
    {
        if (string.IsNullOrWhiteSpace(figures))
        {
            return null;
        }

        using var document = JsonDocument.Parse(figures);
        return document.RootElement is { ValueKind: JsonValueKind.Object } root
            && root.TryGetProperty(targetId, out var own) && own.ValueKind == JsonValueKind.Object
            && own.TryGetProperty(ReleaseFigures.Epsg, out var epsg) && epsg.ValueKind == JsonValueKind.Number && epsg.TryGetInt32(out var code)
                ? code
                : null;
    }
}
