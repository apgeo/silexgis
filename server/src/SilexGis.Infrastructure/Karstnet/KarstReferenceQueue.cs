// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Karstnet;

/// <summary>Payload contract of <see cref="ProcessingJobKinds.KarstReferenceReading"/> jobs.</summary>
public sealed record KarstReferencePayload(Guid SurveyModelId);

public static class KarstReferenceQueue
{
    /// <summary>
    /// Queues the check of one survey's figures in the caller's unit of work. Nobody is named as having
    /// asked: the queue tells its requester how every job ended, and nobody asked for this one.
    /// </summary>
    public static void Add(SilexGisDbContext db, Guid surveyModelId)
    {
        ArgumentNullException.ThrowIfNull(db);
        db.ProcessingJobs.Add(new ProcessingJob
        {
            Kind = ProcessingJobKinds.KarstReferenceReading,
            Payload = JsonSerializer.Serialize(new KarstReferencePayload(surveyModelId), JsonSerializerOptions.Web),
        });
    }
}
