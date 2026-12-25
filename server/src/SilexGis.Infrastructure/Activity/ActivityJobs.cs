// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using SilexGis.Domain.Activity;
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.Activity;

/// <summary>
/// A background job as an act in the activity log: who asked for it, what it was, how long its last
/// attempt took and whether it was done or failed.
/// </summary>
/// <remarks>
/// Kept once, when the job is over: an attempt that will be tried again is not an end. A pass the
/// installation runs on its own schedule is kept only when it failed or changed something — most
/// find nothing to do, some of them every few minutes, and those would bury everything else. Why a
/// job failed is on the job itself, which the row names; the words are not copied, since they can
/// quote what the job was reading.
/// </remarks>
public static class ActivityJobs
{
    /// <summary>What a job's row says it was about; its number is the row's key.</summary>
    public const string TargetType = "jobs";

    private const short Done = 200;
    private const short Failed = 500;

    /// <summary>Hands the job to the log when jobs are kept. Never fails the worker, nor waits.</summary>
    public static void Record(
        IServiceProvider services, ProcessingJob job, bool succeeded, DateTimeOffset at, TimeSpan? elapsed, Guid? changeSetId)
    {
        // Absent in a worker built by hand without the application's services, which has no log.
        if (services.GetService<ActivitySwitches>()?.Current is not { BackgroundJobs: true }
            || services.GetService<ActivityQueue>() is not { } queue)
        {
            return;
        }

        if (succeeded && job.RequestedBy is null && changeSetId is null) return;

        queue.Enqueue(new ActivityRecord(
            at,
            job.RequestedBy is { } asker ? new ActivityWho(UserId: asker) : ActivityWho.Server,
            ActivityWhere.ServerItself,
            ActivityKind.Job,
            job.Kind)
        {
            TargetType = TargetType,
            TargetKey = job.Id.ToString(CultureInfo.InvariantCulture),
            Status = succeeded ? Done : Failed,
            DurationMs = elapsed is { } taken ? (int)Math.Min(taken.TotalMilliseconds, int.MaxValue) : null,
            ChangeSetId = changeSetId,
            Data = job.Attempts > 1 ? JsonSerializer.Serialize(new { attempts = job.Attempts }) : null,
        });
    }
}
