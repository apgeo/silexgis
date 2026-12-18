// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The moves a run's and a step's status may make, every pair of statuses tried.</summary>
public class PipelineStatesTests
{
    private static readonly PipelineStatus[] All = Enum.GetValues<PipelineStatus>();

    private static readonly HashSet<(PipelineStatus, PipelineStatus)> RunMoves =
    [
        (PipelineStatus.Queued, PipelineStatus.Running),
        (PipelineStatus.Queued, PipelineStatus.Cancelled),
        (PipelineStatus.Queued, PipelineStatus.Failed),
        (PipelineStatus.Running, PipelineStatus.Succeeded),
        (PipelineStatus.Running, PipelineStatus.Failed),
        (PipelineStatus.Running, PipelineStatus.Cancelled),
    ];

    private static readonly HashSet<(PipelineStatus, PipelineStatus)> StepMoves =
    [
        (PipelineStatus.Queued, PipelineStatus.Running),
        (PipelineStatus.Queued, PipelineStatus.Succeeded),
        (PipelineStatus.Queued, PipelineStatus.Skipped),
        (PipelineStatus.Queued, PipelineStatus.Cancelled),
        (PipelineStatus.Queued, PipelineStatus.Failed),
        (PipelineStatus.Running, PipelineStatus.Succeeded),
        (PipelineStatus.Running, PipelineStatus.Failed),
        (PipelineStatus.Running, PipelineStatus.Cancelled),
        (PipelineStatus.Running, PipelineStatus.Running),
    ];

    [Fact]
    public void A_run_makes_only_the_listed_moves_and_never_leaves_an_ending()
    {
        foreach (var from in All)
        {
            foreach (var to in All)
            {
                // Writing the status a row has is not a move.
                var expected = from == to || RunMoves.Contains((from, to));
                PipelineStates.MayMoveRun(from, to).ShouldBe(expected, $"run {from} -> {to}");
            }
        }
    }

    [Fact]
    public void A_step_makes_only_the_listed_moves_and_never_leaves_an_ending()
    {
        foreach (var from in All)
        {
            foreach (var to in All)
            {
                var expected = from == to || StepMoves.Contains((from, to));
                PipelineStates.MayMoveStep(from, to).ShouldBe(expected, $"step {from} -> {to}");
            }
        }
    }

    [Fact]
    public void A_new_attempt_of_a_running_step_is_a_checked_move_and_an_ended_row_is_never_moved()
    {
        StepMoves.ShouldContain((PipelineStatus.Running, PipelineStatus.Running));
        foreach (var ended in All.Where(PipelineStates.IsTerminal))
        {
            Should.Throw<InvalidOperationException>(() => PipelineStates.EnsureStepMove(ended, PipelineStatus.Running));
            Should.Throw<InvalidOperationException>(() => PipelineStates.EnsureRunMove(ended, PipelineStatus.Running));
        }

        PipelineStates.IsTerminal(PipelineStatus.Queued).ShouldBeFalse();
        PipelineStates.IsTerminal(PipelineStatus.Running).ShouldBeFalse();
        Should.NotThrow(() => PipelineStates.EnsureRunMove(PipelineStatus.Running, PipelineStatus.Running));
    }
}
