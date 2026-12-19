// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The one rule for the time a compile is stamped with: the given time inside the bounds, else the
/// fallback, else the floor — and the engine's request carrying the same number for every attempt
/// of a run, whatever the clock says between them.
/// </summary>
public sealed class CompileEpochTests
{
    private static readonly DateTimeOffset Commit = new(2023, 11, 14, 22, 13, 20, TimeSpan.Zero);
    private static readonly DateTimeOffset Created = new(2024, 2, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_time_within_the_bounds_is_itself()
    {
        CompileEpoch.For(Commit, Created).ShouldBe(1_700_000_000);
        CompileEpoch.For(DateTimeOffset.FromUnixTimeSeconds(CompileEpoch.Floor), Created).ShouldBe(CompileEpoch.Floor);
        CompileEpoch.For(DateTimeOffset.FromUnixTimeSeconds(CompileEpoch.Ceiling - 1), Created).ShouldBe(CompileEpoch.Ceiling - 1);
    }

    [Fact]
    public void No_time_or_one_out_of_bounds_gives_the_fallback()
    {
        var fallback = Created.ToUnixTimeSeconds();
        CompileEpoch.For(null, Created).ShouldBe(fallback);
        CompileEpoch.For(new DateTimeOffset(1979, 12, 31, 23, 59, 59, TimeSpan.Zero), Created).ShouldBe(fallback);
        CompileEpoch.For(new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero), Created).ShouldBe(fallback);
        CompileEpoch.For(DateTimeOffset.FromUnixTimeSeconds(CompileEpoch.Ceiling), Created).ShouldBe(fallback);
        CompileEpoch.For(new DateTimeOffset(2300, 1, 1, 0, 0, 0, TimeSpan.Zero), Created).ShouldBe(fallback);
    }

    [Fact]
    public void A_fallback_out_of_bounds_too_gives_the_floor()
    {
        CompileEpoch.For(null, DateTimeOffset.UnixEpoch).ShouldBe(CompileEpoch.Floor);
        CompileEpoch.For(new DateTimeOffset(1975, 6, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2200, 1, 1, 0, 0, 0, TimeSpan.Zero))
            .ShouldBe(CompileEpoch.Floor);
        CompileEpoch.Floor.ShouldBe(new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds());
        CompileEpoch.Ceiling.ShouldBe(new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds());
    }

    [Fact]
    public void Every_attempt_of_a_run_is_given_the_same_time_and_it_is_the_runs_never_the_clocks()
    {
        // A run whose commit gave no usable time: the run's creation stands in, for the first
        // attempt and for one made later, whenever it is made.
        var first = Attempt(1, commitTime: null);
        var epochOfFirst = PipelineStepJobHandler.SourceDateEpochOf(first);
        var second = Attempt(2, commitTime: null);

        PipelineStepJobHandler.SourceDateEpochOf(second).ShouldBe(epochOfFirst);
        epochOfFirst.ShouldBe(Created.ToUnixTimeSeconds());

        // With a commit time, that time, for every attempt.
        PipelineStepJobHandler.SourceDateEpochOf(Attempt(1, Commit)).ShouldBe(1_700_000_000);
        PipelineStepJobHandler.SourceDateEpochOf(Attempt(3, Commit)).ShouldBe(1_700_000_000);
    }

    private static OpenedAttempt Attempt(int attempt, DateTimeOffset? commitTime)
    {
        var run = Guid.Parse("6f1c0c2e-0000-4000-8000-000000000001");
        return new OpenedAttempt(
            Guid.NewGuid(),
            attempt,
            Guid.Parse("6f1c0c2e-0000-4000-8000-000000000002"),
            "compile",
            "therion.compile@2",
            StepPlacements.TherionWorker,
            600,
            Cancellable: true,
            run,
            Guid.Parse("6f1c0c2e-0000-4000-8000-000000000003"),
            Guid.Parse("6f1c0c2e-0000-4000-8000-000000000004"),
            RequestedBy: null,
            "refs/heads/main",
            "0123456789abcdef0123456789abcdef01234567",
            commitTime,
            PlanStep: null,
            Inputs: [],
            RunCreatedAt: Created);
    }
}
