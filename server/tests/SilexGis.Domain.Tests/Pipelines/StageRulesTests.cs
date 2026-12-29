// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Checks;
using SilexGis.Domain.Pipelines.Stages;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>What a stage asks of a release, and the order of things that need one another.</summary>
public class StageRulesTests
{
    private static readonly string Failed = CheckReport.Write([new CheckResult(PipelineChecks.TherionLog, "main", CheckResult.Failed, [], null, true)]);

    private static PipelineStageRule Stage(string checks, params string[] needs) => new("reviewed", null, StageRules.WhoPublish, checks, needs);

    private static HashSet<string> Been(params string[] stages) => new(stages, StringComparer.Ordinal);

    [Fact]
    public void A_release_a_check_holds_back_is_kept_from_a_stage_that_asks_that_all_passed()
    {
        StageRules.Refusal(Stage(StageRules.ChecksPassed), Failed, Been()).ShouldNotBeNull().Code.ShouldBe(StageRules.ChecksNeeded);
        StageRules.Refusal(Stage(StageRules.ChecksAny), Failed, Been()).ShouldBeNull();
        StageRules.Refusal(Stage(StageRules.ChecksPassed), "[]", Been()).ShouldBeNull();
    }

    [Fact]
    public void A_release_must_have_been_on_every_stage_a_stage_needs_and_is_told_which_it_was_not()
    {
        var refusal = StageRules.Refusal(Stage(StageRules.ChecksPassed, "drawn", "checked"), Failed, Been("drawn")).ShouldNotBeNull();
        refusal.Code.ShouldBe(StageRules.StageNeeded);
        refusal.Stages.ShouldBe(["checked"]);
        StageRules.Refusal(Stage(StageRules.ChecksPassed, "drawn", "checked"), "[]", Been("drawn", "checked")).ShouldBeNull();
    }

    [Theory]
    [InlineData("null", true)]
    [InlineData("[null]", false)]
    [InlineData("[{}]", false)]
    [InlineData("""[{"id":"a","who":"publish","checks":"any"}]""", false)]
    [InlineData("""{"id":"a"}""", false)]
    [InlineData("not json", false)]
    public void Stages_that_are_not_what_was_written_are_refused_and_never_read_as_none(string stored, bool none)
    {
        if (none)
        {
            StageRules.Read(stored).ShouldBeEmpty();
            return;
        }

        Should.Throw<JsonException>(() => StageRules.Read(stored));
    }

    [Fact]
    public void What_is_written_is_read_back()
    {
        var stage = new PipelineStageRule("reviewed", "Reviewed", StageRules.WhoBuild, StageRules.ChecksAny, ["drawn"]);
        var read = StageRules.Read(StageRules.Write([stage])).ShouldHaveSingleItem();
        (read.Id, read.Title, read.Who, read.Checks).ShouldBe((stage.Id, stage.Title, stage.Who, stage.Checks));
        read.Needs.ShouldBe(["drawn"]);
        StageRules.Write(null).ShouldBe("[]");
    }

    private sealed record Item(string Id, params string[] Needs);

    [Fact]
    public void Things_come_after_those_they_need_and_otherwise_keep_their_order()
    {
        var (ordered, circular) = NeedsOrder.Of<Item>([new("c", "b"), new("a"), new("b", "a"), new("d")], i => i.Id, i => i.Needs);
        ordered.Select(i => i.Id).ShouldBe(["a", "b", "c", "d"]);
        circular.ShouldBeEmpty();
    }

    [Fact]
    public void A_circle_is_left_over_with_what_waits_for_it()
    {
        var (ordered, circular) = NeedsOrder.Of<Item>([new("a", "a"), new("b", "c"), new("c", "b"), new("d", "c"), new("e")], i => i.Id, i => i.Needs);
        ordered.Select(i => i.Id).ShouldBe(["e"]);
        circular.Select(i => i.Id).ShouldBe(["a", "b", "c", "d"]);
    }
}
