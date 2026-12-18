// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The walk: which steps start, which never will, and when a run ends.</summary>
public class RunWalkTests
{
    private static readonly RunPlan Diamond = PlanFixtures.Diamond();

    private static Dictionary<string, StepSnapshot> States(RunPlan plan, params (string Id, PipelineStatus Status, bool Enqueued)[] set)
    {
        var states = plan.Steps.ToDictionary(s => s.Id, s => new StepSnapshot(s.Id, PipelineStatus.Queued, false), StringComparer.Ordinal);
        foreach (var (id, status, enqueued) in set)
        {
            states[id] = new StepSnapshot(id, status, enqueued);
        }

        return states;
    }

    [Fact]
    public void A_line_starts_one_step_at_a_time_in_order()
    {
        var line = PlanFixtures.Plan(
            PlanFixtures.Step("fetch", PlanFixtures.Fetch, [], [], new Dictionary<string, object?> { ["ref"] = "r" }),
            PlanFixtures.Step("a", PlanFixtures.Make, ["fetch"], [new("source", "fetch", "source")]));

        RunWalk.Next(line, States(line), false).Start.ShouldBe(["fetch"]);
        RunWalk.Next(line, States(line, ("fetch", PipelineStatus.Succeeded, true)), false).Start.ShouldBe(["a"]);
        var done = RunWalk.Next(line, States(line, ("fetch", PipelineStatus.Succeeded, true), ("a", PipelineStatus.Succeeded, true)), false);
        done.Start.ShouldBeEmpty();
        done.RunEnds.ShouldBe(PipelineStatus.Succeeded);
    }

    [Fact]
    public void A_diamond_starts_both_branches_together_and_the_join_only_after_both()
    {
        var afterFetch = RunWalk.Next(Diamond, States(Diamond, ("fetch", PipelineStatus.Succeeded, true)), false);
        afterFetch.Start.ShouldBe(["a", "b"]);
        afterFetch.RunEnds.ShouldBeNull();

        RunWalk.Next(Diamond, States(Diamond, ("fetch", PipelineStatus.Succeeded, true), ("a", PipelineStatus.Succeeded, true), ("b", PipelineStatus.Running, true)), false)
            .Start.ShouldBeEmpty();
        RunWalk.Next(Diamond, States(Diamond, ("fetch", PipelineStatus.Succeeded, true), ("a", PipelineStatus.Succeeded, true), ("b", PipelineStatus.Succeeded, true)), false)
            .Start.ShouldBe(["c"]);
    }

    [Fact]
    public void Two_independent_branches_both_start()
    {
        var plan = PlanFixtures.Plan(
            PlanFixtures.Step("fetch", PlanFixtures.Fetch, [], [], new Dictionary<string, object?> { ["ref"] = "r" }),
            PlanFixtures.Step("x", PlanFixtures.Make, ["fetch"], [new("source", "fetch", "source")]),
            PlanFixtures.Step("y", PlanFixtures.Make, ["fetch"], [new("source", "fetch", "source")]));
        RunWalk.Next(plan, States(plan, ("fetch", PipelineStatus.Succeeded, true)), false).Start.ShouldBe(["x", "y"]);
    }

    [Fact]
    public void A_step_whose_job_is_queued_is_not_started_twice()
    {
        var decision = RunWalk.Next(Diamond, States(Diamond, ("fetch", PipelineStatus.Succeeded, true), ("a", PipelineStatus.Queued, true)), false);
        decision.Start.ShouldBe(["b"]);
    }

    [Fact]
    public void A_failure_skips_every_queued_step_and_lets_a_running_one_finish()
    {
        var decision = RunWalk.Next(
            Diamond, States(Diamond, ("fetch", PipelineStatus.Succeeded, true), ("a", PipelineStatus.Failed, true), ("b", PipelineStatus.Running, true)), false);

        decision.Start.ShouldBeEmpty();
        decision.Skip.ShouldBe(["c"]);
        decision.Cancel.ShouldBeEmpty();
        decision.RunEnds.ShouldBeNull();

        var ended = RunWalk.Next(
            Diamond,
            States(Diamond, ("fetch", PipelineStatus.Succeeded, true), ("a", PipelineStatus.Failed, true), ("b", PipelineStatus.Succeeded, true), ("c", PipelineStatus.Skipped, false)),
            false);
        ended.RunEnds.ShouldBe(PipelineStatus.Failed);
    }

    [Fact]
    public void A_cancel_before_anything_started_cancels_every_step_and_ends_the_run()
    {
        var decision = RunWalk.Next(Diamond, States(Diamond), cancelRequested: true);
        decision.Start.ShouldBeEmpty();
        decision.Cancel.ShouldBe(["fetch", "a", "b", "c"]);
        decision.RunEnds.ShouldBe(PipelineStatus.Cancelled);
    }

    [Fact]
    public void A_cancel_mid_run_cancels_what_is_queued_and_waits_for_what_runs()
    {
        var decision = RunWalk.Next(
            Diamond, States(Diamond, ("fetch", PipelineStatus.Succeeded, true), ("a", PipelineStatus.Running, true), ("b", PipelineStatus.Queued, true)), true);
        decision.Cancel.ShouldBe(["b", "c"]);
        decision.RunEnds.ShouldBeNull();

        RunWalk.Next(
            Diamond,
            States(Diamond, ("fetch", PipelineStatus.Succeeded, true), ("a", PipelineStatus.Cancelled, true), ("b", PipelineStatus.Cancelled, true), ("c", PipelineStatus.Cancelled, false)),
            true).RunEnds.ShouldBe(PipelineStatus.Cancelled);
    }

    [Fact]
    public void A_cancel_after_the_last_step_has_succeeded_leaves_the_run_succeeded()
    {
        var all = States(Diamond, [.. Diamond.Steps.Select(s => (s.Id, PipelineStatus.Succeeded, true))]);
        var decision = RunWalk.Next(Diamond, all, cancelRequested: true);
        decision.Cancel.ShouldBeEmpty();
        decision.RunEnds.ShouldBe(PipelineStatus.Succeeded);
    }

    [Fact]
    public void A_step_skipped_or_cancelled_while_its_job_was_queued_does_not_hold_the_run_open()
    {
        RunWalk.Next(
            Diamond,
            States(Diamond, ("fetch", PipelineStatus.Succeeded, true), ("a", PipelineStatus.Failed, true), ("b", PipelineStatus.Skipped, true), ("c", PipelineStatus.Skipped, false)),
            false).RunEnds.ShouldBe(PipelineStatus.Failed);
        RunWalk.Next(
            Diamond,
            States(Diamond, ("fetch", PipelineStatus.Succeeded, true), ("a", PipelineStatus.Succeeded, true), ("b", PipelineStatus.Cancelled, true), ("c", PipelineStatus.Cancelled, false)),
            true).RunEnds.ShouldBe(PipelineStatus.Cancelled);
    }

    [Fact]
    public void A_step_the_snapshots_lack_is_a_defect() =>
        Should.Throw<InvalidOperationException>(() => RunWalk.Next(Diamond, new Dictionary<string, StepSnapshot>(), false));

    [Fact]
    public void A_retry_reuses_nothing_from_the_step_it_starts_from_on_and_everything_before_it()
    {
        RunWalk.Descendants(Diamond, "a").ShouldBe(["c"], ignoreOrder: true);
        RunWalk.Descendants(Diamond, "fetch").ShouldBe(["a", "b", "c"], ignoreOrder: true);
        RunWalk.Descendants(Diamond, "c").ShouldBeEmpty();

        RunWalk.MayReuse(Diamond, "a", "fetch").ShouldBeTrue();
        RunWalk.MayReuse(Diamond, "a", "b").ShouldBeTrue();
        RunWalk.MayReuse(Diamond, "a", "a").ShouldBeFalse();
        RunWalk.MayReuse(Diamond, "a", "c").ShouldBeFalse();
        RunWalk.MayReuse(Diamond, null, "c").ShouldBeTrue();
        Diamond.Steps.Select(s => s.Id).ShouldAllBe(id => !RunWalk.MayReuse(Diamond, "fetch", id));

        // A step the plan no longer has: nothing can be said to come before it, so nothing is reused.
        Diamond.Steps.Select(s => s.Id).ShouldAllBe(id => !RunWalk.MayReuse(Diamond, "gone", id));
    }

    [Fact]
    public void Walking_random_plans_to_random_endings_always_ends_once_and_never_starts_a_step_too_early()
    {
        var random = new Random(20261217);
        for (var round = 0; round < 500; round++)
        {
            var plan = RandomPlan(random, random.Next(1, 13));
            var cancelAt = random.Next(0, 3) == 0 ? random.Next(0, 20) : int.MaxValue;
            var states = plan.Steps.ToDictionary(s => s.Id, s => new StepSnapshot(s.Id, PipelineStatus.Queued, false), StringComparer.Ordinal);
            PipelineStatus? ended = null;
            for (var pass = 0; pass < 200 && ended is null; pass++)
            {
                var decision = RunWalk.Next(plan, states, pass >= cancelAt);
                foreach (var id in decision.Start)
                {
                    plan.Steps.Single(s => s.Id == id).DependsOn
                        .ShouldAllBe(d => states[d].Status == PipelineStatus.Succeeded, $"round {round}: {id} started too early");
                    states[id].Enqueued.ShouldBeFalse($"round {round}: {id} started twice");
                }

                foreach (var id in decision.Skip)
                {
                    states[id] = states[id] with { Status = PipelineStatus.Skipped };
                }

                foreach (var id in decision.Cancel)
                {
                    states[id] = states[id] with { Status = PipelineStatus.Cancelled };
                }

                foreach (var id in decision.Start)
                {
                    states[id] = states[id] with { Enqueued = true };
                }

                ended = decision.RunEnds;

                // A step that runs ends some way; queued work starts running.
                foreach (var id in states.Keys.ToList())
                {
                    var state = states[id];
                    if (state.Status == PipelineStatus.Running)
                    {
                        states[id] = state with { Status = random.Next(0, 6) == 0 ? PipelineStatus.Failed : PipelineStatus.Succeeded };
                    }
                    else if (state is { Status: PipelineStatus.Queued, Enqueued: true })
                    {
                        states[id] = state with { Status = PipelineStatus.Running };
                    }
                }
            }

            ended.ShouldNotBeNull($"round {round}: the run never ended");
            var final = states.Values.Select(s => s.Status).ToList();
            final.ShouldAllBe(s => PipelineStates.IsTerminal(s), $"round {round}");
            ended.ShouldBe(
                final.Any(s => s == PipelineStatus.Failed) ? PipelineStatus.Failed
                : final.All(s => s == PipelineStatus.Succeeded) ? PipelineStatus.Succeeded
                : PipelineStatus.Cancelled);
        }
    }

    private static RunPlan RandomPlan(Random random, int count)
    {
        var steps = new List<RunPlanStep>();
        for (var i = 0; i < count; i++)
        {
            string[] dependsOn = [.. Enumerable.Range(0, i).Where(_ => random.Next(0, 3) == 0).Select(j => $"s{j}")];
            var parameters = JsonSerializer.SerializeToElement(new { i });
            steps.Add(new RunPlanStep($"s{i}", "test.any@1", dependsOn, PlanFixtures.Placement, parameters, null));
        }

        return PlanFixtures.Plan([.. steps]);
    }
}
