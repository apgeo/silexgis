// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Options;

namespace SilexGis.Infrastructure.Pipelines.Workers;

/// <summary>Which side runs a step that this server and a build worker could both run.</summary>
public enum WorkerPreference
{
    /// <summary>This server's own compiler; a worker only when there is none.</summary>
    Local,

    /// <summary>A worker that may be sent the build and has room for it; this server when there is none, or none took it.</summary>
    Workers,
}

/// <summary>
/// Build workers: whether a step of a linked repository's build may run on another machine at all,
/// which side is preferred, and the times a worker and this server keep with each other.
/// </summary>
/// <remarks>
/// Off unless switched on. Off, every route a worker calls answers that it is not there, nothing is
/// offered to anybody, and no build reads anything about workers.
/// </remarks>
public sealed class PipelineWorkerOptions
{
    public const string SectionName = "Pipeline:Workers";

    public bool Enabled { get; set; }

    public WorkerPreference Prefer { get; set; } = WorkerPreference.Local;

    /// <summary>How long a claimed task stays its worker's without a heartbeat, 20 to 600.</summary>
    public int LeaseSeconds { get; set; } = 60;

    /// <summary>How often workers are told to send one: 2, to a third of the lease.</summary>
    public int HeartbeatSeconds { get; set; } = 10;

    /// <summary>
    /// The longest a claim is held open while there is nothing for it, 0 to 50: a proxy in front of
    /// the application gives up on a silent request after a minute.
    /// </summary>
    public int ClaimHoldSeconds { get; set; } = 20;

    /// <summary>
    /// How long one attempt of a step waits for a worker, 30 seconds to 2 hours. A step this server
    /// could run itself waits less for a worker that is there.
    /// </summary>
    public TimeSpan OfferWait { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>How recent a worker's last call makes it one that is there, 30 to 3600.</summary>
    public int OnlineSeconds { get; set; } = 90;

    /// <summary>What a step's time limit gains on a worker for its downloads and uploads, up to an hour.</summary>
    public TimeSpan TransferAllowance { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>Refuses start-up, naming the setting, on a value outside its bounds.</summary>
/// <remarks>
/// Whether or not workers are switched on: a value typed wrong is told when it is typed, not on the
/// day the switch is.
/// </remarks>
public sealed class PipelineWorkerOptionsValidator : IValidateOptions<PipelineWorkerOptions>
{
    public ValidateOptionsResult Validate(string? name, PipelineWorkerOptions o)
    {
        ArgumentNullException.ThrowIfNull(o);
        var failures = new List<string>();
        if (!Enum.IsDefined(o.Prefer))
        {
            failures.Add(Setting(nameof(o.Prefer)) + " must be local or workers.");
        }

        Between(nameof(o.LeaseSeconds), o.LeaseSeconds, 20, 600);
        if (o.HeartbeatSeconds < 2 || o.HeartbeatSeconds > o.LeaseSeconds / 3)
        {
            failures.Add(Setting(nameof(o.HeartbeatSeconds)) + $" must be from 2 to a third of {Setting(nameof(o.LeaseSeconds))}.");
        }

        Between(nameof(o.ClaimHoldSeconds), o.ClaimHoldSeconds, 0, 50);
        Within(nameof(o.OfferWait), o.OfferWait, TimeSpan.FromSeconds(30), TimeSpan.FromHours(2));
        Between(nameof(o.OnlineSeconds), o.OnlineSeconds, 30, 3600);
        Within(nameof(o.TransferAllowance), o.TransferAllowance, TimeSpan.Zero, TimeSpan.FromHours(1));
        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;

        void Between(string member, int value, int least, int most)
        {
            if (value < least || value > most)
            {
                failures.Add(Setting(member) + $" must be from {least} to {most}.");
            }
        }

        void Within(string member, TimeSpan value, TimeSpan least, TimeSpan most)
        {
            if (value < least || value > most)
            {
                failures.Add(Setting(member) + $" must be from {least:c} to {most:c}.");
            }
        }
    }

    private static string Setting(string member) =>
        $"SILEXGIS__{PipelineWorkerOptions.SectionName.Replace(":", "__", StringComparison.Ordinal)}__{member}";
}
