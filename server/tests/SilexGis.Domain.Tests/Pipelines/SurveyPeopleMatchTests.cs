// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Data;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>A survey's name matched against the roster through the house's one ladder, with the rung that found it.</summary>
public class SurveyPeopleMatchTests
{
    private static readonly Guid Ion = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Ioana = Guid.Parse("00000000-0000-0000-0000-000000000002");
    private static readonly Guid Maria = Guid.Parse("00000000-0000-0000-0000-000000000003");

    private static readonly IReadOnlyList<(Guid Key, string? Name)> Roster =
    [
        (Ion, "Ion Popescu"),
        (Ioana, "Ioana Popescu"),
        (Maria, "Maria Ștefănescu"),
        (Maria, "Mia"),
    ];

    [Fact]
    public void One_hit_is_matched_with_the_whole_name_rung()
    {
        var match = SurveyPeopleMatch.Match("Ion", "Popescu", Roster);

        match.ShouldBe(new SurveyPersonMatch(PipelineSurveyMatch.Matched, Ion, PipelineSurveyMatchRung.FullName));
        match.IsWholeName.ShouldBeTrue();
    }

    [Fact]
    public void A_name_in_the_register_order_is_matched_on_the_any_order_rung()
    {
        var match = SurveyPeopleMatch.Match("Popescu", "Ion", Roster);

        match.Rung.ShouldBe(PipelineSurveyMatchRung.FullNameAnyOrder);
        match.Person.ShouldBe(Ion);
        match.IsWholeName.ShouldBeTrue();
    }

    [Fact]
    public void Several_hits_are_ambiguous_and_name_nobody()
    {
        var match = SurveyPeopleMatch.Match("I.", "Popescu", Roster);

        match.ShouldBe(new SurveyPersonMatch(PipelineSurveyMatch.Ambiguous, null, null));
        match.IsWholeName.ShouldBeFalse();
    }

    [Fact]
    public void No_hit_is_unmatched()
    {
        SurveyPeopleMatch.Match("Vasile", "Ionescu", Roster)
            .ShouldBe(new SurveyPersonMatch(PipelineSurveyMatch.Unmatched, null, null));
        SurveyPeopleMatch.Match(null, "  ", Roster).Match.ShouldBe(PipelineSurveyMatch.Unmatched);
    }

    [Fact]
    public void A_weak_rung_is_answered_with_the_hit_and_is_not_a_whole_name()
    {
        var match = SurveyPeopleMatch.Match("Maria", "Ș.", Roster);

        match.Person.ShouldBe(Maria);
        match.Rung.ShouldBe(PipelineSurveyMatchRung.GivenAndInitial);
        match.IsWholeName.ShouldBeFalse();

        var alone = SurveyPeopleMatch.Match("Maria", null, Roster);
        alone.Rung.ShouldBe(PipelineSurveyMatchRung.GivenName);
        alone.IsWholeName.ShouldBeFalse();
    }

    [Fact]
    public void A_name_without_its_diacritics_matches_the_rosters_with_them()
    {
        var match = SurveyPeopleMatch.Match("Maria", "Stefanescu", Roster);

        match.Person.ShouldBe(Maria);
        match.Rung.ShouldBe(PipelineSurveyMatchRung.FullName);
    }

    [Fact]
    public void A_short_name_matches_the_person_who_goes_by_it()
    {
        var match = SurveyPeopleMatch.Match("Mia", null, Roster);

        match.Person.ShouldBe(Maria);
        match.Rung.ShouldBe(PipelineSurveyMatchRung.FullName);
    }
}
