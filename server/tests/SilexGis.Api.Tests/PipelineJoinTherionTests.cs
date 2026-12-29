// SPDX-License-Identifier: AGPL-3.0-or-later
using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines.Joins;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// Joins of an invented survey to invented projects, tried by the real Therion in its sandbox: what is
/// written is what Therion takes, and the figures are the ones worked out by hand from the shots.
/// </summary>
[Trait("Category", "Therion")]
public sealed class PipelineJoinTherionTests(PostgresFixture postgres) : IClassFixture<PostgresFixture>
{
    // The invented survey without its date, for which Therion would work out a declination of its own
    // and turn the shape by it, which a sum on paper does not.
    private static readonly string Undated = JoinSurveys.New.Replace("    date 2026.10.25\n", string.Empty, StringComparison.Ordinal);

    private const double ProjectM = 10.0 + 8.5 + 6.0 + 7.0;
    private const double SurveyM = 5.2 + 4.1;

    private Task<JoinWorld> WorldAsync(IReadOnlyDictionary<string, string>? project = null) => JoinWorld.CreateAsync(
        postgres.ConnectionString,
        settings: new Dictionary<string, string?>
        {
            ["SurveyCompiler:Mode"] = SurveyCompilerOptions.ModeLocal,
            ["SurveyCompiler:TimeoutSeconds"] = "120",
        },
        configure: services => services.Replace(ServiceDescriptor.Singleton<ISurveyCompiler, LocalSurveyCompiler>()),
        project: project,
        survey: Undated,
        compiled: true);

    private static async Task<JsonElement> ComparedAsync(JoinWorld joins, Guid id, JoinRequest request)
    {
        var there = await joins.CheckedAsync(id, request);
        there.GetProperty("canTry").GetBoolean().ShouldBeTrue(there.ToString());
        var run = await joins.TriedAsync(id);
        var build = await joins.Owner.GetFromJsonAsync<JsonElement>($"/api/v1/pipeline-runs/{run}");
        build.GetProperty("status").GetString().ShouldBe("succeeded", build.ToString());
        var compared = await joins.Owner.GetFromJsonAsync<JsonElement>($"{JoinWorld.Route}/{id}/comparison");
        return compared.GetProperty("figures");
    }

    private static string[] Remarks(JsonElement figures) =>
        [.. figures.GetProperty("remarks").EnumerateArray().Select(r => r.GetProperty("code").GetString()!)];

    [TherionFact]
    public async Task A_survey_joined_to_a_small_project_has_the_figures_worked_out_by_hand()
    {
        await using var joins = await WorldAsync();
        await joins.Rights.RunBuildAsync(await joins.Rights.BuildAsync(joins.LinkId));
        var id = await joins.PreparedAsync();

        // One tie: the survey's start is the end of the northern cave, 0.53 m below its beginning, and
        // goes 0.90 m further down. Nothing closes a loop, and the comparison says what that means.
        var one = await ComparedAsync(joins, id, JoinSurveys.Request());
        one.GetProperty("project").GetProperty("lengthM").GetDouble().ShouldBe(ProjectM, 0.05);
        one.GetProperty("project").GetProperty("depthM").GetDouble().ShouldBe(8.5 * Math.Sin(Math.PI / 36), 0.02);
        one.GetProperty("newSurvey").GetProperty("lengthM").GetDouble().ShouldBe(SurveyM, 0.05);
        one.GetProperty("joined").GetProperty("lengthM").GetDouble().ShouldBe(ProjectM + SurveyM, 0.05);
        var end = (8.5 * Math.Sin(Math.PI / 36)) - (6.0 * Math.Sin(Math.PI / 90)) + (5.2 * Math.Sin(Math.PI / 18));
        one.GetProperty("joined").GetProperty("depthM").GetDouble().ShouldBe(end, 0.02);
        one.GetProperty("joined").GetProperty("loops").GetInt32().ShouldBe(0);
        one.GetProperty("newLoops").GetInt32().ShouldBe(0);
        Remarks(one).ShouldBe([JoinRemarks.OneTie]);

        // A second tie to a station it does not reach closes a loop of 33.8 m that misses by 28.0 m.
        var wrong = await ComparedAsync(joins, id, new JoinRequest(Ties:
        [
            JoinSurveys.Equate(JoinSurveys.Ours("0@branch"), JoinSurveys.Theirs("4@north.system")),
            JoinSurveys.Equate(JoinSurveys.Ours("2@branch"), JoinSurveys.Theirs("1@north.system")),
        ]));
        wrong.GetProperty("newLoops").GetInt32().ShouldBe(1);
        Remarks(wrong).ShouldBe([JoinRemarks.LoopErrorHigh, JoinRemarks.NewLoops]);
        var loop = wrong.GetProperty("loopsAfter").EnumerateArray().ShouldHaveSingleItem();
        loop.GetProperty("lengthM").GetDouble().ShouldBe(33.8, 0.1);
        loop.GetProperty("errorM").GetDouble().ShouldBe(28.0, 0.1);
        loop.GetProperty("errorPercent").GetDouble().ShouldBe(82.9, 0.5);
    }

    [TherionFact]
    public async Task A_project_whose_configuration_selects_one_cave_is_said_not_to_hold_the_joined_survey()
    {
        var files = JoinSurveys.Project();
        files["thconfig"] = files["thconfig"].Replace("export", "select north@system\nexport", StringComparison.Ordinal);
        await using var joins = await WorldAsync(files);
        await joins.Rights.RunBuildAsync(await joins.Rights.BuildAsync(joins.LinkId));
        var id = await joins.PreparedAsync();

        Remarks(await ComparedAsync(joins, id, JoinSurveys.Request())).ShouldContain(JoinRemarks.NotSelected);
        using var zip = new ZipArchive(await joins.Owner.GetStreamAsync($"{JoinWorld.Route}/{id}/download"));
        using var note = new StreamReader(await zip.GetEntry("README.txt")!.OpenAsync());
        (await note.ReadToEndAsync()).ShouldContain("does NOT hold the new survey");
    }

    /// <summary>Three caves under one survey, one of them with a loop of its own, their maps under one map.</summary>
    private static Dictionary<string, string> ThreeCaves()
    {
        var files = JoinSurveys.Project();
        files["caves/system.th"] = files["caves/system.th"]
            .Replace("  input south.th\n", "  input south.th\n  input east/east.th\n", StringComparison.Ordinal)
            .Replace("  equate 3@north 1@south\n", "  equate 3@north 1@south\n  equate 2@south 1@deep.east\n", StringComparison.Ordinal);
        files["caves/east/east.th"] = """
            encoding utf-8
            survey east
              survey deep
                centreline
                  data normal from to length compass clino
                  1 2 10.0 0 -90
                  2 3 10.0 90 0
                  3 4 10.0 210 0
                  4 2 10.0 330 0
                endcentreline
              endsurvey
            endsurvey

            """;
        return files;
    }

    [TherionFact]
    public async Task A_survey_put_deep_into_a_project_of_three_caves_with_its_map_and_a_position_is_taken_by_the_compiler()
    {
        await using var joins = await WorldAsync(ThreeCaves());
        await joins.Rights.RunBuildAsync(await joins.Rights.BuildAsync(joins.LinkId));
        var id = await joins.PreparedAsync();
        const double projectM = ProjectM + 40.0;

        // Inside the inner survey of the eastern cave, its map in the map of all, a declination written.
        var deep = await ComparedAsync(joins, id, new JoinRequest(
            Nest: true,
            Ties: [JoinSurveys.Equate(JoinSurveys.Ours("0@branch"), JoinSurveys.Theirs("3@deep.east.system"))],
            Declination: "4.5",
            Maps: [new JoinMap("branch-plan@branch", "all-plan@system")]));
        deep.GetProperty("project").GetProperty("lengthM").GetDouble().ShouldBe(projectM, 0.05);
        deep.GetProperty("project").GetProperty("loops").GetInt32().ShouldBe(1);
        deep.GetProperty("joined").GetProperty("lengthM").GetDouble().ShouldBe(projectM + SurveyM, 0.05);
        deep.GetProperty("joined").GetProperty("loops").GetInt32().ShouldBe(1);
        deep.GetProperty("newLoops").GetInt32().ShouldBe(0);
        Remarks(deep).ShouldBe([JoinRemarks.OneTie]);

        // Held by a position alone it stands in the project and is joined to nothing: one piece more.
        var placed = await ComparedAsync(joins, id, new JoinRequest(Ties:
        [
            new JoinTie(JoinTie.Fix, Station: JoinSurveys.Ours("0@branch"), Cs: "UTM34N", X: "500100", Y: "5100100", Z: "790"),
        ]));
        placed.GetProperty("joined").GetProperty("lengthM").GetDouble().ShouldBe(projectM + SurveyM, 0.05);
        placed.GetProperty("joined").GetProperty("loops").GetInt32().ShouldBe(1);

        // Its own fixed point kept places it too, in the system it names, and is no error for the compiler.
        var own = await ComparedAsync(joins, id, new JoinRequest(OwnFixes: JoinRequest.OwnFixesKeep));
        own.GetProperty("joined").GetProperty("lengthM").GetDouble().ShouldBe(projectM + SurveyM, 0.05);
    }
}
