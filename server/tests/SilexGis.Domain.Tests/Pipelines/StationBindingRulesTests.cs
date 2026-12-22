// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Data;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>What a flagged station is read as beside the register, at the edges of each distance.</summary>
public class StationBindingRulesTests
{
    private const PipelineStationKind Entrance = PipelineStationKind.Entrance;
    private const PipelineStationKind Lead = PipelineStationKind.Lead;

    [Theory]
    [InlineData(0, StationVerdict.Matches)]
    [InlineData(15, StationVerdict.Matches)]
    [InlineData(15.01, StationVerdict.Near)]
    [InlineData(500, StationVerdict.Near)]
    [InlineData(500.01, StationVerdict.New)]
    public void An_entrance_station_by_its_distance_to_the_nearest_entrance(double nearest, StationVerdict verdict) =>
        StationBindingRules.Classify(Entrance, nearest, 600, nearest, georeferenced: true).ShouldBe(verdict);

    [Theory]
    [InlineData(5, StationVerdict.Matches)]
    [InlineData(5.01, StationVerdict.New)]
    [InlineData(400, StationVerdict.New)]
    public void A_lead_station_by_its_distance_to_the_nearest_continuation_point(double nearest, StationVerdict verdict) =>
        StationBindingRules.Classify(Lead, nearest, 300, 300, georeferenced: true).ShouldBe(verdict);

    [Fact]
    public void Far_from_the_caves_point_and_from_every_entrance_is_far()
    {
        StationBindingRules.Classify(Entrance, 2000.5, 2000.5, 2000.5, true).ShouldBe(StationVerdict.Far);
        StationBindingRules.Classify(Entrance, null, 5000, null, true).ShouldBe(StationVerdict.Far);
        StationBindingRules.Classify(Lead, null, 5000, 9000, true).ShouldBe(StationVerdict.Far);
        StationBindingRules.Classify(Entrance, null, 2000, null, true).ShouldBe(StationVerdict.New);
    }

    [Fact]
    public void Far_from_the_caves_point_and_near_an_entrance_is_not_far()
    {
        StationBindingRules.Classify(Entrance, 1500, 3000, 1500, true).ShouldBe(StationVerdict.New);
        StationBindingRules.Classify(Lead, 40, 3000, 1800, true).ShouldBe(StationVerdict.New);
        StationBindingRules.Classify(Lead, null, 3000, 100, true).ShouldBe(StationVerdict.New);
    }

    [Fact]
    public void No_distance_is_new()
    {
        StationBindingRules.Classify(Entrance, null, null, null, true).ShouldBe(StationVerdict.New);
        StationBindingRules.Classify(Lead, null, null, null, true).ShouldBe(StationVerdict.New);
    }

    [Fact]
    public void A_survey_with_no_coordinate_system_gives_no_verdict() =>
        StationBindingRules.Classify(Entrance, 3, 3, 3, georeferenced: false).ShouldBeNull();

    [Fact]
    public void The_verdicts_are_spelled_as_the_answer_spells_them() =>
        Enum.GetValues<StationVerdict>().Select(StationBindingRules.Name).ShouldBe(["matches", "near", "far", "new"]);
}
