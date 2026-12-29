// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.RegularExpressions;
using Shouldly;

namespace SilexGis.Architecture.Tests;

/// <summary>
/// Disclosure questions that have one home stay in it: asked anywhere else, a second copy is free
/// to answer differently after the first is changed, and nothing would say so.
/// </summary>
public class SingleHomeRuleTests
{
    [Fact]
    public void Whether_people_may_be_read_at_all_is_asked_in_one_place()
    {
        // The domain-wide read over people (asked of no entry in particular) decides whether a
        // camp's roster, its write-up, a record's history and the relation chips may name anybody.
        // It is CaverDirectory.MayReadPeople; an installation that removes the right must find
        // people withheld everywhere at once.
        var asked = new Regex(@"AccessDomain\.Cavers,\s*AccessAction\.Read,\s*null\b");

        var elsewhere = TripSoftDeleteGuardTests.Sources()
            .Where(s => !s.File.EndsWith("/Common/CaverDirectory.cs", StringComparison.Ordinal))
            .Where(s => asked.IsMatch(s.Source))
            .Select(s => s.File)
            .ToList();

        elsewhere.ShouldBeEmpty("ask CaverDirectory.MayReadPeople instead of asking the evaluator directly");

        // The positive twin: the home itself asks it, so the scan above is looking at real text.
        TripSoftDeleteGuardTests.Sources()
            .Single(s => s.File.EndsWith("/Common/CaverDirectory.cs", StringComparison.Ordinal))
            .Source.ShouldMatch(asked.ToString());
    }

    [Fact]
    public void Whether_tags_may_be_read_at_all_is_asked_in_one_place()
    {
        // The domain-wide read over tags decides whether the tag list, the relations graph's
        // tag neighbourhood, its tag nodes and its seed search may name any tag. It is
        // TagCatalogue.MayRead; an installation that tightens the right must find tag names
        // withheld everywhere at once, not only on the list.
        var asked = new Regex(@"AccessDomain\.Tags,\s*AccessAction\.Read,\s*null\b");

        var elsewhere = TripSoftDeleteGuardTests.Sources()
            .Where(s => !s.File.EndsWith("/Common/TagCatalogue.cs", StringComparison.Ordinal))
            .Where(s => asked.IsMatch(s.Source))
            .Select(s => s.File)
            .ToList();

        elsewhere.ShouldBeEmpty("ask TagCatalogue.MayRead instead of asking the evaluator directly");

        TripSoftDeleteGuardTests.Sources()
            .Single(s => s.File.EndsWith("/Common/TagCatalogue.cs", StringComparison.Ordinal))
            .Source.ShouldMatch(asked.ToString());
    }

    [Fact]
    public void A_file_that_takes_the_injected_clock_reads_no_other()
    {
        // The clock is injected where a test reads a stamp back — a delivery's next attempt, a
        // job's retry delay, the moment a tracking report is judged to be in the future. A file
        // that takes it and also reads the wall clock directly has two clocks, and a test moving
        // one sees the other stay put: an assertion that passes or fails for a reason unrelated to
        // what it checks. The rest of the solution reads the wall clock and is left alone until a
        // test needs otherwise.
        var wall = new Regex(@"\bDateTime(Offset)?\.(UtcNow|Now)\b");
        var injected = new Regex(@"\bTimeProvider\b");

        var mixed = TripSoftDeleteGuardTests.Sources()
            .Where(s => injected.IsMatch(s.Source) && wall.IsMatch(s.Source))
            .Select(s => s.File)
            .ToList();

        mixed.ShouldBeEmpty("read the injected TimeProvider throughout a file that takes it");

        // The scan is looking at real text: files taking the clock exist.
        TripSoftDeleteGuardTests.Sources().Count(s => injected.IsMatch(s.Source)).ShouldBeGreaterThan(10);
    }

    [Fact]
    public void A_pipeline_route_asks_about_a_link_only_through_the_helper_that_asks_the_floor_first()
    {
        // A linked repository is reached only by somebody who may place its cave exactly, and a
        // grant on the link must never stand in for that. PipelineAccess asks the cave's floor and
        // then the link's own right, in that order, in one place; a route that asked the access
        // service about a link itself could ask the right and forget the floor, and a grant on a
        // link would then show a hidden cave's survey.
        var asked = new Regex(@"\b(DecideAsync|DecideByEntriesAsync|EffectiveAsync)\(");
        var routes = TripSoftDeleteGuardTests.Sources()
            .Where(s => s.File.Contains("/Features/Pipelines/", StringComparison.Ordinal)
                && s.File.EndsWith("Endpoints.cs", StringComparison.Ordinal))
            .ToList();

        // The scan is looking at real files.
        routes.Count.ShouldBeGreaterThanOrEqualTo(3);
        routes.Where(s => asked.IsMatch(s.Source)).Select(s => s.File).ToList()
            .ShouldBeEmpty("ask PipelineAccess instead of asking the access service directly");

        // The positive twin: the helper itself asks, so the pattern matches real text.
        TripSoftDeleteGuardTests.Sources()
            .Single(s => s.File.EndsWith("/Features/Pipelines/PipelineAccess.cs", StringComparison.Ordinal))
            .Source.ShouldMatch(asked.ToString());
    }

    [Fact]
    public void Whether_a_build_is_a_trial_is_asked_of_the_build_and_never_of_its_scale()
    {
        // There is more than one kind of trial build, and none of them may count as a version of a
        // survey: it records no release, tells nobody outside and is never a repository's latest
        // build. PipelineRun.IsTrial and PipelineRun.IsOrdinary say it for every kind. A file that
        // asked for the scale instead would take a trial of another kind for an ordinary build.
        var asked = new Regex(@"\bTrialScale\b");
        string[] ofAScale =
        [
            "/Features/Pipelines/PipelineDtos.cs",
            "/Features/Pipelines/PipelineRunMapping.cs",
            "/Features/Pipelines/PipelineTrialEndpoints.cs",
            "/Entities/PipelineRun.cs",
            "/Pipelines/PipelineBuilds.cs",
            "/Pipelines/PipelinePlanner.cs",
            "/Pipelines/RunPlan.cs",
            "/Planning/PipelineDefinitionReader.cs",
        ];
        var reading = TripSoftDeleteGuardTests.Sources().Where(s => asked.IsMatch(s.Source)).Select(s => s.File).ToList();

        reading.Where(f => !ofAScale.Any(o => f.EndsWith(o, StringComparison.Ordinal))).ToList()
            .ShouldBeEmpty("ask PipelineRun.IsTrial, or PipelineRun.IsOrdinary in a query, unless the question is about the scale itself");

        // Every file listed still reads it, so the list cannot outlive its reasons.
        ofAScale.Where(o => !reading.Any(f => f.EndsWith(o, StringComparison.Ordinal))).ToList().ShouldBeEmpty();
    }

    [Fact]
    public void A_join_route_asks_who_may_join_only_through_the_rule_every_job_asks_too()
    {
        // Joining carries one repository's text and one cave's survey to a person who must be allowed
        // both. PipelineJoinRights asks every part of that in one order and hides what the person may
        // not know of; the jobs ask it again. A route with a question of its own could differ.
        var asked = new Regex(@"\b(DecideAsync|DecideByEntriesAsync|EffectiveAsync)\(");
        var routes = TripSoftDeleteGuardTests.Sources()
            .Where(s => s.File.Contains("/Features/PipelineJoins/", StringComparison.Ordinal))
            .ToList();

        routes.ShouldNotBeEmpty();
        routes.Where(s => asked.IsMatch(s.Source)).Select(s => s.File).ToList().ShouldBeEmpty("ask PipelineJoinRights instead");
        TripSoftDeleteGuardTests.Sources()
            .Single(s => s.File.EndsWith("/Pipelines/Joins/PipelineJoinRights.cs", StringComparison.Ordinal))
            .Source.ShouldMatch(asked.ToString());
    }
}
