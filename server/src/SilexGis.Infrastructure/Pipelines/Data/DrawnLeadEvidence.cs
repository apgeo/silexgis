// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Data;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Infrastructure.Pipelines.Data;

/// <summary>
/// The continuations drawn on the maps of a target's survey, kept as leads beside the stations
/// flagged as continuations: read from the list the compile writes of them, each with its text and
/// the station near it.
/// </summary>
/// <remarks>
/// <para>
/// They are rows of the stations' own table, so the list, the acts and the rights over them are the
/// ones a flagged station has. Which station a row stands at is settled here, by name, against the
/// model the station evidence was taken from; until that model is read nothing is written, and the
/// end of its reading reads the list again.
/// </para>
/// <para>
/// A reading adds what is new, finds again what it knew (<see cref="DrawnLeads.Match"/>), and takes
/// away only what nobody decided about: a decided row that left the drawings stays, marked as no
/// longer there. What somebody decided about a row is never changed.
/// </para>
/// </remarks>
public static class DrawnLeadEvidence
{
    /// <summary>
    /// Whether the target's drawn leads are what <paramref name="list"/> says against the stations'
    /// model as last read; with no list, whether none are left of an earlier one.
    /// </summary>
    public static bool IsRead(PipelineDataState state, PipelineReleaseOutput? list)
    {
        ArgumentNullException.ThrowIfNull(state);
        return string.Equals(state.DrawnSha256, list?.Sha256, StringComparison.Ordinal)
            && (list is null || (state.DrawnModelId == state.StationsModelId && state.DrawnModelReadAt == state.StationsReadAt));
    }

    /// <summary>Reads the list's file; one the store no longer holds is refused by its own code.</summary>
    public static ContinuationListResult Read(PipelineArtefactStore store, PipelineReleaseOutput list, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(list);
        if (!store.Holds(list.Sha256, list.SizeBytes))
        {
            return ContinuationListResult.Refused(DataOutCodes.Data.FilesGone);
        }

        using var file = store.OpenRead(list.Sha256);
        return TherionContinuationList.Parse(file, ContinuationListLimits.Default, ct);
    }

    /// <summary>
    /// Writes the reading into the context; the caller holds the target's state locked and saves.
    /// Without a list — the target makes none, or its leads are not asked for — the drawn leads
    /// are taken as gone.
    /// </summary>
    public static async Task ReplaceAsync(
        SilexGisDbContext db, PipelineDataState state, SqlExport export, PipelineReleaseOutput? list, ContinuationListResult? read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(export);
        if (list is null || read is null)
        {
            await SettleAsync(db, state, new DrawnLeadsReading([], new Dictionary<string, string>()), ct);
            (state.DrawnSha256, state.DrawnModelId, state.DrawnModelReadAt, state.DrawnError) = (null, null, null, null);
            return;
        }

        if (state.StationsModelId is not { } modelId
            || !await db.PipelineSlots.AnyAsync(
                s => s.PipelineProjectId == state.PipelineProjectId && s.TargetId == state.TargetId
                    && s.Role == PipelineSlotRole.Model && s.RetiredAt == null && s.SurveyModelId == modelId, ct))
        {
            return;
        }

        (state.DrawnSha256, state.DrawnModelId, state.DrawnModelReadAt, state.DrawnError) = (list.Sha256, modelId, state.StationsReadAt, read.Code);
        if (read.Code is not null)
        {
            return;
        }

        var stations = read.Rows.Count == 0
            ? []
            : await db.SurveyStations.AsNoTracking()
                .Where(s => s.SurveyModelId == modelId && (s.Flags & SurveyStationFlags.Anonymous) == 0)
                .Select(s => new ListedStation(s.Name, s.SurveyName, (s.Flags & SurveyStationFlags.Continuation) != 0))
                .ToListAsync(ct);
        await SettleAsync(db, state, DrawnLeads.Read(read.Rows, export, stations), ct);
    }

    private static async Task SettleAsync(SilexGisDbContext db, PipelineDataState state, DrawnLeadsReading reading, CancellationToken ct)
    {
        var rows = await db.PipelineStationBindings
            .Where(b => b.PipelineProjectId == state.PipelineProjectId && b.TargetId == state.TargetId && b.Kind == PipelineStationKind.Lead)
            .ToListAsync(ct);
        foreach (var flagged in rows.Where(r => r.Source == PipelineStationSource.Station))
        {
            flagged.LeadText = reading.StationTexts.GetValueOrDefault(flagged.StationName);
        }

        var kept = rows.Where(r => r.Source == PipelineStationSource.Drawing).ToDictionary(r => r.Id);
        var again = DrawnLeads.Match(
            reading.Drawn,
            [.. kept.Values.Select(r => new KeptDrawnLead(
                r.Id, r.State != PipelineEvidenceState.Open, r.LeadText ?? "", r.SurveyLabel, r.StationName.Length == 0 ? null : r.StationName))]);
        for (var i = 0; i < reading.Drawn.Count; i++)
        {
            var lead = reading.Drawn[i];
            if (again.TryGetValue(i, out var id))
            {
                kept.Remove(id, out var row);
                Write(row!, lead);
                continue;
            }

            var added = new PipelineStationBinding
            {
                PipelineProjectId = state.PipelineProjectId,
                TargetId = state.TargetId,
                Kind = PipelineStationKind.Lead,
                Source = PipelineStationSource.Drawing,
                StationName = "",
            };
            Write(added, lead);
            db.PipelineStationBindings.Add(added);
        }

        foreach (var gone in kept.Values)
        {
            if (gone.State == PipelineEvidenceState.Open)
            {
                db.PipelineStationBindings.Remove(gone);
            }
            else
            {
                gone.Present = false;
            }
        }
    }

    private static void Write(PipelineStationBinding row, DrawnLead lead)
    {
        row.StationName = lead.StationName ?? "";
        row.LeadText = lead.Text;
        row.ExploredM = lead.ExploredM;
        row.SurveyLabel = lead.Survey;
        row.Present = true;
    }
}
