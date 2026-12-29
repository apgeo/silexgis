// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Access;
using SilexGis.Infrastructure.Statistics;

namespace SilexGis.Api.Tests;

/// <summary>
/// What the timeline's statements say before any of them is run: that the caller's rights are part
/// of what is counted, and which of the two access rules each statement carries. A wrong answer to
/// either returns a plausible number.
/// </summary>
public class RegistryTimelineSqlTests
{
    /// <summary>How the exact-view rule is recognised: it looks for a protected root above the row.</summary>
    private const string ExactViewMarker = "root.location_protected";

    private static readonly AccessContext Caller = new(Guid.NewGuid(), isFullAdmin: false, [], []);

    private static IEnumerable<(string Name, string Sql)> CaveCounts(RegistryTimelineScope scope) =>
    [
        ("discovered", RegistryTimelineSql.BuildDiscovered(Caller, scope, 2026).Sql),
        ("registered", RegistryTimelineSql.BuildRegistered(Caller, scope).Sql),
    ];

    private static IEnumerable<(string Name, string Sql)> Surveys(RegistryTimelineScope scope) =>
    [
        ("surveyed caves", RegistryTimelineSql.BuildSurveyedCaveCount(Caller, scope).Sql),
        ("surveyed length", RegistryTimelineSql.BuildSurveyedLength(Caller, scope, 2026).Sql),
    ];

    [Fact]
    public void The_access_walk_is_inside_every_statement()
    {
        var scope = new RegistryTimelineScope();
        foreach (var (name, sql) in CaveCounts(scope).Concat(Surveys(scope)))
        {
            sql.ShouldContain("@acc_user_id", customMessage: name);
            sql.ShouldContain("f.deleted_at IS NULL", customMessage: name);
        }
    }

    [Fact]
    public void Caves_are_placed_only_where_the_question_is_about_a_place()
    {
        foreach (var scope in new[] { new RegistryTimelineScope(), new RegistryTimelineScope(CavingGroupId: Guid.NewGuid()) })
        {
            CaveCounts(scope).ShouldAllBe(s => !s.Sql.Contains(ExactViewMarker, StringComparison.Ordinal));
        }

        CaveCounts(new RegistryTimelineScope(AreaId: Guid.NewGuid()))
            .ShouldAllBe(s => s.Sql.Contains(ExactViewMarker, StringComparison.Ordinal));
    }

    [Fact]
    public void The_dates_of_a_survey_are_read_only_where_the_cave_may_be_placed()
    {
        foreach (var scope in new[]
        {
            new RegistryTimelineScope(),
            new RegistryTimelineScope(CaveId: Guid.NewGuid()),
            new RegistryTimelineScope(CavingGroupId: Guid.NewGuid()),
            new RegistryTimelineScope(AreaId: Guid.NewGuid()),
        })
        {
            Surveys(scope).ShouldAllBe(s => s.Sql.Contains(ExactViewMarker, StringComparison.Ordinal));
        }
    }
}
