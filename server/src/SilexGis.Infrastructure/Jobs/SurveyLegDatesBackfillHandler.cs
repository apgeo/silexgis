// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Infrastructure.Jobs;

/// <summary>
/// Queues another reading of every line-plot survey whose rows an older reader produced.
/// <para>
/// A Survex <c>.3d</c> file may say on which day each leg was surveyed, and a reading keeps that
/// day on the leg. Surveys read before the day was kept hold their legs without it, and nothing
/// would ever revisit them: a model is read when it arrives and at no other time. Each model now
/// records which version of the reader filled it (<see cref="SurveyModel.ReaderVersion"/>), so the
/// sweep takes exactly the models an older reader read — see
/// <see cref="SurveyModelReading.ReadByOlderReader"/> — and not, as it once had to, every Survex
/// survey none of whose legs has a date, which could not tell a file that gives no dates from a
/// reading that did not keep them. A model read by the present reader is passed over whatever its
/// legs say, so a file without dates is read once and not on every run.
/// </para>
/// <para>
/// Therion <c>.lox</c> surveys an older reader read are taken as well. One a survey upload compiled
/// gains its days from the <c>.3d</c> of the same compile (reader version 2); one uploaded by hand
/// gains none — the format has none — but the version is the reader's as a whole, and a model left
/// at an older version would go on being counted as one; reading it again costs its time and
/// nothing else. A model never
/// read has no version and is not taken; a survey that could not be read is left to the sweep over
/// every line plot, which is the one that retries those.
/// </para>
/// <para>
/// What a re-reading does, and that nothing is out of use while it waits and runs, is the
/// reading's own: see <see cref="SurveyModelReading"/>. A model whose reading is already queued or
/// running is passed over, so starting the sweep twice queues nothing twice.
/// </para>
/// </summary>
public sealed class SurveyLegDatesBackfillHandler(SilexGisDbContext db) : IProcessingJobHandler
{
    public string Kind => ProcessingJobKinds.SurveyLegDatesBackfill;

    public async Task ExecuteAsync(ProcessingJob job, CancellationToken ct)
    {
        var candidates = await SurveyModelReading.ReadByOlderReader(db.SurveyModels.AsNoTracking())
            .Where(m => m.Status == SurveyModelStatus.Ready)
            .OrderBy(m => m.CreatedAt).ThenBy(m => m.Id)
            .ToListAsync(ct);

        foreach (var model in candidates)
        {
            // Nobody is named as having asked: a sweep is not a request for one message a survey.
            await SurveyModelReading.QueueAgainAsync(db, model, requestedBy: null, ct);
        }
    }
}
