// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Infrastructure.Pipelines.Releases;
using SilexGis.Infrastructure.Surveys;
using Therion.Cave3D.Parsing;

namespace SilexGis.Api.Tests;

/// <summary>
/// The length and the depth a release records are those of the model's underground passages, in either
/// format. Every survey is invented, in the test that uses it.
/// </summary>
public sealed class PipelineReleaseFiguresTests
{
    [Fact]
    public void Surface_legs_and_wall_shots_count_in_neither_figure_and_a_repeated_passage_in_the_depth_alone()
    {
        InventedSurveyFile.Station[] stations =
            [new("a", 0, 0, 100), new("b", 0, 0, 90), new("c", 20, 0, 90), new("d", 20, 0, 84), new("hill", 0, 0, 160), new("pit", 20, 0, 30)];
        InventedSurveyFile.Leg[] legs =
        [
            new((0, 0, 100), (0, 0, 90)),
            new((0, 0, 90), (20, 0, 90)),
            new((20, 0, 90), (20, 0, 84), Duplicate: true),
            new((0, 0, 100), (0, 0, 160), Surface: true),
            new((20, 0, 90), (20, 0, 30), Splay: true),
        ];

        Measured(InventedSurveyFile.Lox(stations, legs), "cave.lox").ShouldBe((30, 16));
        Measured(InventedSurveyFile.Survex3d(stations, legs, []), "cave.3d").ShouldBe((30, 16));
    }

    [Fact]
    public void A_shot_at_an_unnamed_point_is_no_passage_also_when_its_file_does_not_flag_it()
    {
        var file = InventedSurveyFile.Lox(
            [new("a", 0, 0, 100), new("b", 0, 0, 90), new(".", 0, 0, 40)],
            [new((0, 0, 100), (0, 0, 90)), new((0, 0, 90), (0, 0, 40))]);

        Measured(file, "cave.lox").ShouldBe((10, 10));
    }

    [Fact]
    public void A_model_with_no_passage_has_neither_figure()
    {
        var file = InventedSurveyFile.Lox(
            [new("a", 0, 0, 100), new("b", 0, 0, 90)], [new((0, 0, 100), (0, 0, 90), Surface: true)]);

        Measured(file, "cave.lox").ShouldBeNull();
    }

    private static (double, double)? Measured(byte[] file, string name) =>
        ReleaseFigures.OfPassages(CaveModelReader.Read(file, name));
}
