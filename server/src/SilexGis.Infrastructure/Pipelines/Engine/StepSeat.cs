// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Pipelines.Engine;

/// <summary>
/// The place a step's job takes among the steps this process runs at once, as its handler sees it:
/// one that has nothing left to do here but wait for another machine gives it up, and the worker that
/// claimed the job takes the next one beside it.
/// </summary>
/// <remarks>
/// One per job. The job goes on as it was — its lease kept, its step's fence held, its cancel looked
/// for — and nothing of it is written down, so whatever ends it, a stop of the application among
/// them, ends it as it would any other.
/// </remarks>
public sealed class StepSeat
{
    private Func<bool>? leave;

    /// <summary>Says what giving the place up does. Unsaid, as for a job no worker of the lane claimed, it does nothing.</summary>
    public void Given(Func<bool> leaving) => leave = leaving;

    /// <summary>Gives the place up for the rest of the job; false when it is kept, the worker having enough of these.</summary>
    public bool Leave() => leave?.Invoke() ?? false;
}
