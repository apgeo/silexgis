// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Data;
using SilexGis.Infrastructure.Pipelines.Releases;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>
/// A link's survey data as the API answers it: per target, what is asked and allowed and how the
/// last reading went; on the link's own answer, the counts its card's badge shows.
/// </summary>
/// <remarks>Counts, states and names only: nothing here carries a coordinate.</remarks>
internal static class PipelineDataMapping
{
    /// <summary>The link's answer with its survey data's counts and the caller's right to bind it.</summary>
    public static async Task<PipelineProjectDto> WithDataAsync(SilexGisDbContext db, PipelineProjectDto dto, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var can = dto.Can with { BindData = dto.Can.Edit };
        var states = await db.PipelineDataStates.AsNoTracking().Where(s => s.PipelineProjectId == dto.Id).ToListAsync(ct);
        if (states.Count == 0)
        {
            return dto with { Can = can };
        }

        var open = await db.PipelineSurveyPeople.CountAsync(
                p => p.PipelineProjectId == dto.Id && p.State == PipelineEvidenceState.Open && p.Present, ct)
            + await db.PipelineSurveySessions.CountAsync(
                s => s.PipelineProjectId == dto.Id && s.State == PipelineEvidenceState.Open && s.Present, ct)
            + await db.PipelineStationBindings.CountAsync(
                b => b.PipelineProjectId == dto.Id && b.State == PipelineEvidenceState.Open && b.Present, ct);
        return dto with
        {
            Can = can,
            Data = new PipelineDataSummaryDto(
                states.Count(s => s.Status == PipelineDataStatus.Asked), states.Count(s => s.AllowedAt is not null), open),
        };
    }

    /// <summary>
    /// Each target of the link that publishes its survey's data now, or has a state from when it did,
    /// in the targets' order; the publication read is named only when the caller may open it.
    /// </summary>
    public static async Task<PipelineDataDto> ToDtoAsync(
        SilexGisDbContext db, PipelineProject project, PipelineRowFloor floor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(floor);
        var states = (await db.PipelineDataStates.AsNoTracking().Where(s => s.PipelineProjectId == project.Id).ToListAsync(ct))
            .ToDictionary(s => s.TargetId, StringComparer.Ordinal);
        var live = await PipelineReleases.LiveAsync(db, project.Id, ct);
        var outputs = new Dictionary<string, PipelineDataOutput>(StringComparer.Ordinal);
        var figures = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var target in live)
        {
            if ((await PipelineDataReads.DataOutputsAsync(db, target.ReleaseId, ct)).TryGetValue(target.TargetId, out var output))
            {
                outputs[target.TargetId] = output;
                figures[target.TargetId] = await db.PipelineReleases.AsNoTracking()
                    .Where(r => r.Id == target.ReleaseId).Select(r => r.Figures).FirstAsync(ct);
            }
        }

        var publications = states.Values.Where(s => s.PipelinePublicationId is not null).Select(s => s.PipelinePublicationId!.Value).ToList();
        var read = await db.PipelinePublications.AsNoTracking()
            .Where(p => publications.Contains(p.Id))
            .Select(p => new { p.Id, p.Number, p.CoveredCaves })
            .ToListAsync(ct);
        var numbers = new Dictionary<Guid, int>();
        foreach (var publication in read)
        {
            if (await floor.OpensAsync(publication.CoveredCaves, ct))
            {
                numbers[publication.Id] = publication.Number;
            }
        }

        var answer = new List<TargetDataDto>();
        foreach (var targetId in states.Keys.Union(outputs.Keys).Order(StringComparer.Ordinal))
        {
            var state = states.GetValueOrDefault(targetId);
            var output = outputs.GetValueOrDefault(targetId);
            var counts = Counts(state?.Counts);
            var allowed = state?.AllowedAt is not null;
            var stations = await StationBindings.StateAsync(db, project.Id, targetId, state, ct);
            var list = await StationBindings.LiveListAsync(db, project.Id, targetId, ct);
            var listRead = list is not null && state is not null && DrawnLeadEvidence.IsRead(state, list);
            answer.Add(new TargetDataDto(
                targetId,
                Asked: !allowed && (output is not null || state?.Status == PipelineDataStatus.Asked),
                Allowed: allowed,
                Kinds: output?.Bind.Kinds() ?? [],
                ExportStatus: StatusName(state?.Status ?? (output is not null && !allowed ? PipelineDataStatus.Asked : PipelineDataStatus.Never)),
                ErrorCode: state?.ErrorCode,
                PublicationNumber: state?.PipelinePublicationId is { } id && numbers.TryGetValue(id, out var number) ? number : null,
                ReadAt: state?.ReadAt,
                Surveys: counts.Surveys,
                Sessions: counts.Sessions,
                People: counts.People,
                HasModel: await PipelineTargetModels.OfAsync(db, project.Id, targetId, ct) is not null,
                StationsFromOutput: stations.FromOutput,
                StationsModelGone: stations.ModelGone,
                StationsOtherOutputs: stations.OtherOutputs,
                UnnamedStations: stations.Unnamed,
                StationsReadAt: state?.StationsReadAt,
                Refreshing: false,
                Georeferenced: figures.TryGetValue(targetId, out var targetFigures) && StationBindings.Georeferenced(targetFigures, targetId),
                MayIncludeOtherSurveys: counts.MayIncludeOtherSurveys,
                LeftOut: counts.LeftOut,
                DrawnLeads: list is null ? "none" : !listRead ? "waiting" : state!.DrawnError is null ? "read" : "failed",
                DrawnLeadsError: listRead ? state!.DrawnError : null,
                DrawnLeadsUnreadable: listRead ? counts.DrawnUnreadable : 0));
        }

        return new PipelineDataDto(answer);
    }

    /// <summary>A state as the API names it.</summary>
    public static string StatusName(PipelineDataStatus status) => status switch
    {
        PipelineDataStatus.Asked => "asked",
        PipelineDataStatus.Queued => "queued",
        PipelineDataStatus.Reading => "reading",
        PipelineDataStatus.Ready => "ready",
        PipelineDataStatus.Failed => "failed",
        _ => "never",
    };

    private readonly record struct ReadCounts(int Surveys, int Sessions, int People, bool MayIncludeOtherSurveys, int LeftOut, int DrawnUnreadable);

    private static ReadCounts Counts(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return default;
        }

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return root.ValueKind != JsonValueKind.Object
            ? default
            : new ReadCounts(Whole(root, "surveys"), Whole(root, "sessions"), Whole(root, "people"),
                root.TryGetProperty("mayIncludeOtherSurveys", out var flag) && flag.ValueKind == JsonValueKind.True,
                Whole(root, "leftOut"),
                Whole(root, "drawnUnreadable"));
    }

    private static int Whole(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var whole) ? whole : 0;
}
