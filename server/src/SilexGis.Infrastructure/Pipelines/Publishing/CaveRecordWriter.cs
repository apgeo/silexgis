// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Pipelines.Publishing;

/// <summary>
/// Writes the surveyed length and the depth a publication changes into the cave's record, through the
/// tracked cave, so the cave's history has each value before and after under the publisher's name and
/// the cave's version moves as for any edit of it.
/// </summary>
/// <remarks>
/// Nothing else of the cave is written: its other lengths, its altitude and its statistics follow the
/// model once it is read. A value is rounded and bounded by the one rule the plan used
/// (<see cref="CaveRecordFigures"/>), so what the publisher agreed to is what is written; a value the
/// record does not hold is withheld with its code, and so is a second change of the same field of the
/// same cave — a cave has one surveyed length.
/// </remarks>
public sealed class CaveRecordWriter(SilexGisDbContext db, IChangeContext changeContext) : ICaveRecordWriter
{
    public async Task<IReadOnlyList<CaveRecordChange>> WriteAsync(
        Guid caveFeatureId,
        IReadOnlyList<CaveRecordChange> changes,
        AccessContext publisher,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(publisher);
        var answered = new List<CaveRecordChange>(changes.Count);
        var written = new HashSet<CaveRecordField>();
        Domain.Entities.Cave? cave = null;
        foreach (var change in changes)
        {
            if (change.CaveId != caveFeatureId)
            {
                throw new ArgumentException("Every change written in one call is of the one cave.", nameof(changes));
            }

            if (change.WithheldCode is not null)
            {
                answered.Add(change);
                continue;
            }

            if (!written.Add(change.Field))
            {
                answered.Add(change with { WithheldCode = PublishCodes.CaveRecordTwice });
                continue;
            }

            var (value, withheld) = CaveRecordFigures.ToRecord(change.New);
            if (withheld is not null)
            {
                written.Remove(change.Field);
                answered.Add(change with { WithheldCode = withheld });
                continue;
            }

            if (cave is null)
            {
                cave = await db.Caves.FirstOrDefaultAsync(c => c.Id == caveFeatureId, ct)
                    ?? throw new InvalidOperationException($"The cave {caveFeatureId} has no record to write.");

                // The history of the cave names whoever the publication is for.
                changeContext.ActFor(publisher.UserId);
            }

            switch (change.Field)
            {
                case CaveRecordField.Length:
                    cave.SurveyedLength = value;
                    break;
                case CaveRecordField.Depth:
                    cave.Depth = value;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(changes), change.Field, "A publication writes the surveyed length and the depth only.");
            }

            answered.Add(change with { New = (double)value!.Value });
        }

        return answered;
    }
}
