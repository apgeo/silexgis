// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines.Workers;

namespace SilexGis.Domain.Tests.Pipelines.Workers;

/// <summary>
/// Which workers an administrator of the settings may keep, and how a step's row names the worker
/// that ran it.
/// </summary>
public class WorkerKeepingTests
{
    private static readonly Guid Caller = Guid.NewGuid();

    [Fact]
    public void A_full_administrator_keeps_every_worker()
    {
        foreach (var operatorId in new Guid?[] { Caller, Guid.NewGuid(), null })
        {
            WorkerKeeping.Refusal(isFullAdmin: true, Caller, operatorId, exactLocations: false).ShouldBeNull();
            WorkerKeeping.Refusal(isFullAdmin: true, Caller, operatorId, exactLocations: true).ShouldBeNull();
        }
    }

    [Fact]
    public void Anybody_else_keeps_only_one_that_answers_for_themselves_and_may_not_have_protected_caves()
    {
        WorkerKeeping.Refusal(isFullAdmin: false, Caller, Caller, exactLocations: false).ShouldBeNull();
        WorkerKeeping.Refusal(isFullAdmin: false, Caller, Guid.NewGuid(), exactLocations: false).ShouldBe(WorkerAdminCodes.OperatorForbidden);
        WorkerKeeping.Refusal(isFullAdmin: false, Caller, null, exactLocations: false).ShouldBe(WorkerAdminCodes.OperatorForbidden);
    }

    [Fact]
    public void The_switch_is_asked_first_whoever_the_operator_is()
    {
        foreach (var operatorId in new Guid?[] { Caller, Guid.NewGuid(), null })
        {
            WorkerKeeping.Refusal(isFullAdmin: false, Caller, operatorId, exactLocations: true)
                .ShouldBe(WorkerAdminCodes.ExactLocationsForbidden);
        }
    }

    [Fact]
    public void Workers_issued_at_the_same_moment_are_told_apart_by_their_steps()
    {
        // Ids made together share the digits of their time, which is why those are not the suffix.
        var now = DateTimeOffset.UtcNow;
        var ids = Enumerable.Range(0, 50).Select(_ => Guid.CreateVersion7(now)).ToList();
        ids.Select(i => i.ToString("N")[..8]).Distinct().Count().ShouldBe(1, "the fixture: the first digits are the time");

        ids.Select(WorkerStepName.Suffix).Distinct().Count().ShouldBe(ids.Count);
    }

    [Fact]
    public void A_step_names_its_worker_by_name_and_suffix()
    {
        var id = Guid.Parse("0193f1c2-0000-7000-8000-0000deadbeef");
        WorkerStepName.Of("karst#box", id).ShouldBe("worker:karst#box#deadbeef");
        WorkerStepName.Suffix(id).Length.ShouldBe(WorkerStepName.SuffixLength);
    }

    [Theory]
    [InlineData("invented box")]
    [InlineData("karst#box: 2")]
    [InlineData("worker:x#deadbeef")]
    [InlineData("#")]
    public void The_name_is_read_back_from_what_a_step_says(string name) =>
        WorkerStepName.NameOf(WorkerStepName.Of(name, Guid.CreateVersion7())).ShouldBe(name);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("in-process")]
    [InlineData("therion-compile")]
    [InlineData("remote-worker")]
    [InlineData("worker:")]
    [InlineData("worker:#deadbeef")]
    [InlineData("worker:box")]
    [InlineData("worker:a-longer-invented-name")]
    [InlineData("worker:box#DEADBEEF")]
    [InlineData("worker:box#deadbee")]
    [InlineData("other:box#deadbeef")]
    public void Anything_else_names_no_worker(string? stepWorker) => WorkerStepName.NameOf(stepWorker).ShouldBeNull();
}
