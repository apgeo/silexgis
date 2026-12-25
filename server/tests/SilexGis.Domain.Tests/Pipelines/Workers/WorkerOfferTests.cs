// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Workers;

namespace SilexGis.Domain.Tests.Pipelines.Workers;

/// <summary>
/// What a worker is not offered, of what can be told without the database: what its record allows,
/// what it announced, and how much of that is believed.
/// </summary>
public class WorkerOfferTests
{
    private const string Therion = "therion";

    private const long Repository = 268_435_456;

    private static readonly WorkerRunnerReport Shipped = new(
        CancelStep: true, LiveLogs: true, NetworkIsolation: true, ResourceLimits: true, Confined: true, PerJobIsolation: true,
        ResourceMetrics: true, RunnerCapabilities.CopyInputs, Repository, 1000);

    private static readonly WorkerFacts Trusted = new(Enabled: true, [Therion], SandboxAttested: true, HasOperator: true);

    private static readonly WorkerTaskFacts Compile = new(
        Guid.NewGuid(), Therion, PipelineSteps.TherionCompile,
        PipelineSteps.Find(PipelineSteps.TherionCompile)!.Sandbox, DisclosesLocation: true, 1080, 500, 1000);

    [Fact]
    public void A_worker_that_meets_everything_is_refused_nothing() =>
        WorkerOffer.Refusal(Trusted, Announced(), Compile).ShouldBe(WorkerRefusal.None);

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void A_promise_of_isolation_counts_only_when_it_is_reported_and_vouched_for(bool reported, bool attested, bool counts)
    {
        var report = Shipped with { Confined = reported, NetworkIsolation = reported, PerJobIsolation = reported, ResourceLimits = reported };

        var effective = WorkerOffer.Effective(report, attested);

        effective.Confined.ShouldBe(counts);
        effective.NetworkIsolation.ShouldBe(counts);
        effective.PerJobIsolation.ShouldBe(counts);
        effective.ResourceLimits.ShouldBe(counts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_is_not_about_isolation_is_kept_as_reported(bool attested)
    {
        var effective = WorkerOffer.Effective(Shipped, attested);

        effective.CancelStep.ShouldBeTrue();
        effective.LiveLogs.ShouldBeTrue();
        effective.ResourceMetrics.ShouldBeTrue();
        effective.InputProtection.ShouldBe(RunnerCapabilities.CopyInputs);
        effective.MaxInputBytes.ShouldBe(Repository);
        effective.MaxOutputBytes.ShouldBe(1000);
        effective.ToolVersion.ShouldBeNull();
    }

    /// <summary>
    /// Everything that can be wrong with a worker is wrong, and is put right one thing at a time, in
    /// the order of the questions: each time the next reason answers.
    /// </summary>
    [Fact]
    public void The_first_reason_that_applies_answers_in_the_order_of_the_questions()
    {
        var worker = new WorkerFacts(Enabled: false, [], SandboxAttested: false, HasOperator: false);
        var announcement = Announced() with
        {
            Steps = [],
            Runner = Shipped with { Confined = false },
        };

        WorkerOffer.Refusal(worker, announcement, Compile).ShouldBe(WorkerRefusal.Disabled);
        worker = worker with { Enabled = true };
        WorkerOffer.Refusal(worker, announcement, Compile).ShouldBe(WorkerRefusal.CapabilityNotAllowed);
        worker = worker with { Capabilities = [Therion] };
        WorkerOffer.Refusal(worker, announcement, Compile).ShouldBe(WorkerRefusal.StepTypeNotAnnounced);
        announcement = announcement with { Steps = [new WorkerStepSupport(PipelineSteps.TherionCompile, "6.3.4", null, 600)] };
        WorkerOffer.Refusal(worker, announcement, Compile).ShouldBe(WorkerRefusal.LimitsTooSmall);
        announcement = announcement with { Steps = Announced().Steps };
        WorkerOffer.Refusal(worker, announcement, Compile).ShouldBe(WorkerRefusal.SandboxNotAttested);
        worker = worker with { SandboxAttested = true };
        WorkerOffer.Refusal(worker, announcement, Compile).ShouldBe(WorkerRefusal.SandboxUnmet);
        announcement = announcement with { Runner = Shipped };
        WorkerOffer.Refusal(worker, announcement, Compile).ShouldBe(WorkerRefusal.OperatorMissing);
        worker = worker with { HasOperator = true };
        WorkerOffer.Refusal(worker, announcement, Compile).ShouldBe(WorkerRefusal.None);
    }

    [Fact]
    public void A_worker_that_never_called_has_announced_nothing() =>
        WorkerOffer.Refusal(Trusted, null, Compile).ShouldBe(WorkerRefusal.StepTypeNotAnnounced);

    [Fact]
    public void Another_version_of_the_step_or_a_capability_left_out_of_the_announcement_is_not_announced()
    {
        WorkerOffer.Refusal(
                Trusted, Announced() with { Steps = [new WorkerStepSupport("therion.compile@3", "6.3.4", null, 1080)] }, Compile)
            .ShouldBe(WorkerRefusal.StepTypeNotAnnounced);
        WorkerOffer.Refusal(Trusted, Announced() with { Capabilities = [] }, Compile).ShouldBe(WorkerRefusal.StepTypeNotAnnounced);
    }

    /// <summary>
    /// The figure a worker announces bounds a repository's files, and the snapshot it is sent is their
    /// archive: a repository at the bound is still taken, and one past the archive's own room is not.
    /// </summary>
    [Theory]
    [InlineData(1080, Repository + StepLimits.SnapshotHeadroomBytes, 1000, WorkerRefusal.None)]
    [InlineData(1080, Repository + StepLimits.SnapshotHeadroomBytes + 1, 1000, WorkerRefusal.LimitsTooSmall)]
    [InlineData(1081, 500, 1000, WorkerRefusal.LimitsTooSmall)]
    [InlineData(1080, 500, 1001, WorkerRefusal.LimitsTooSmall)]
    public void A_step_the_workers_own_settings_would_cut_short_is_not_offered(int seconds, long input, long output, WorkerRefusal expected) =>
        WorkerOffer.Refusal(
                Trusted, Announced(), Compile with { TimeoutSeconds = seconds, InputBytes = input, MaxOutputBytes = output })
            .ShouldBe(expected);

    [Fact]
    public void A_step_that_asks_for_no_sandbox_needs_nobodys_word() =>
        WorkerOffer.Refusal(Trusted with { SandboxAttested = false }, Announced(), Compile with { Sandbox = null }).ShouldBe(WorkerRefusal.None);

    [Fact]
    public void Every_reason_has_a_code_of_its_own_and_only_those_about_the_worker_are_told_to_it()
    {
        var reasons = Enum.GetValues<WorkerRefusal>().Where(r => r != WorkerRefusal.None).ToList();

        WorkerRefusals.All.ShouldBe(reasons.Select(r => WorkerRefusals.Code(r).ShouldNotBeNull()));
        WorkerRefusals.All.ShouldBeUnique();
        WorkerRefusals.Code(WorkerRefusal.None).ShouldBeNull();
        reasons.Where(r => !WorkerRefusals.IsAboutTheWorker(r)).ShouldBe(
            [WorkerRefusal.LimitsTooSmall, WorkerRefusal.OperatorMayNotHold, WorkerRefusal.ExactLocationsOff, WorkerRefusal.Busy]);
    }

    [Theory]
    [InlineData(WorkerTaskClosings.Expired, PipelineFailureSentences.WorkerLost)]
    [InlineData(WorkerTaskClosings.Unclaimed, PipelineFailureSentences.WorkerUnavailable)]
    [InlineData(WorkerTaskClosings.Failed, PipelineFailureSentences.WorkerUnavailable)]
    [InlineData(WorkerTaskClosings.Completed, null)]
    [InlineData(WorkerTaskClosings.Cancelled, null)]
    [InlineData(WorkerTaskClosings.Withdrawn, null)]
    [InlineData(null, null)]
    public void How_a_task_ended_says_whether_the_step_should_go_to_a_worker_again(string? closedAs, string? code) =>
        WorkerTaskClosings.FailureCode(closedAs).ShouldBe(code);

    [Fact]
    public void What_can_be_offered_at_all_is_told_for_each_capability_with_a_reason_about_the_worker_itself()
    {
        WorkerOffer.KnownCapabilities.ShouldBe([Therion]);
        Reason(Trusted, Announced()).ShouldBeNull();
        Reason(Trusted with { Enabled = false }, Announced()).ShouldBe("disabled");
        Reason(Trusted with { Capabilities = [] }, Announced()).ShouldBe("capability_not_allowed");
        Reason(Trusted, null).ShouldBe("step_type_not_announced");
        Reason(Trusted with { SandboxAttested = false }, Announced()).ShouldBe("sandbox_not_attested");
        Reason(Trusted, Announced() with { Runner = Shipped with { Confined = false } }).ShouldBe("sandbox_unmet");
        Reason(Trusted with { HasOperator = false }, Announced()).ShouldBe("operator_missing");

        // A machine too small for anything is told nothing of it: that is about a build.
        Reason(Trusted, Announced() with { Runner = Shipped with { MaxInputBytes = 0, MaxOutputBytes = 0 } }).ShouldBeNull();

        // One it can do and nobody asks for, beside the one it may have.
        WorkerOffer.Offers(Trusted, Announced() with { Capabilities = [Therion, "blender"] })
            .ShouldBe([new(Therion, true), new("blender", false, "capability_not_allowed")]);
        WorkerOffer.Offers(Trusted, Announced() with { Capabilities = [.. Enumerable.Range(0, 16).Select(i => $"c{i}")] })
            .Count.ShouldBe(16);

        static string? Reason(WorkerFacts worker, WorkerAnnouncement? announcement)
        {
            var offer = WorkerOffer.Offers(worker, announcement).ShouldHaveSingleItem();
            offer.Capability.ShouldBe(Therion);
            offer.Offered.ShouldBe(offer.Reason is null);
            return offer.Reason;
        }
    }

    private static WorkerAnnouncement Announced() => new(
        WorkerProtocol.Version, "silexgis-worker 0.1.0", [Therion],
        [new WorkerStepSupport(PipelineSteps.TherionCompile, "6.3.4", "9f2c", 1080)], Shipped);
}
