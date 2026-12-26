// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Options;

namespace SilexGis.Infrastructure.Karstnet;

/// <summary>
/// The optional karstnet worker: a container of its own that runs the published reference
/// implementation of the karst network figures over the surveys this installation reads.
/// </summary>
public sealed class KarstnetOptions
{
    public const string SectionName = "Karstnet";

    /// <summary>Whether this installation runs the worker. Off, nothing is queued for it and no page mentions it.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The directory the application and the worker meet in. Relative paths are resolved against the
    /// application's own directory.
    /// </summary>
    public string HandoffRoot { get; set; } = "data/karstnet";

    /// <summary>How long a job may wait for a worker that has shown itself to be running, in seconds.</summary>
    public int PickupSeconds { get; set; } = 120;

    /// <summary>The most one job may run, in seconds, after which it is called off.</summary>
    public int JobTimeoutSeconds { get; set; } = 3600;

    /// <summary>
    /// The largest network handed over, in stations. The path lengths and the betweenness grow with
    /// the square of the branches, so an enormous one would hold the worker for its whole time limit.
    /// </summary>
    public int MaxStations { get; set; } = 100_000;

    public TimeSpan PickupWait => TimeSpan.FromSeconds(Math.Clamp(PickupSeconds, 1, 3600));

    public TimeSpan JobTimeout => TimeSpan.FromSeconds(Math.Clamp(JobTimeoutSeconds, 5, 7 * 24 * 3600));
}

/// <summary>Refuses, at start, a worker switched on with nowhere to meet it.</summary>
public sealed class KarstnetOptionsValidator : IValidateOptions<KarstnetOptions>
{
    public ValidateOptionsResult Validate(string? name, KarstnetOptions options) =>
        options.Enabled && string.IsNullOrWhiteSpace(options.HandoffRoot)
            ? ValidateOptionsResult.Fail("SILEXGIS__Karstnet__Enabled is true, so SILEXGIS__Karstnet__HandoffRoot must name the directory shared with the worker.")
            : ValidateOptionsResult.Success;
}
