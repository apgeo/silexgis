// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>What publishing an output does when the file does not say, and the file's own word as a release records it.</summary>
public class PublishDefaultsTests
{
    [Theory]
    [InlineData("lox", "model", true)]
    [InlineData("3d", "model", false)]
    [InlineData("plan-pdf", "document", false)]
    [InlineData("extended-pdf", "document", false)]
    [InlineData("plan-svg", "document", false)]
    [InlineData("extended-svg", "document", false)]
    [InlineData("kml", "none", false)]
    [InlineData("dxf", "none", false)]
    [InlineData("shp", "none", false)]
    [InlineData("sql", "none", false)]
    [InlineData("csv", "none", false)]
    [InlineData("survey-list-html", "none", false)]
    [InlineData("continuation-list-html", "none", false)]
    public void An_export_of_the_catalogue_publishes_by_its_default(string export, string to, bool current)
    {
        var publish = PublishDefaults.For(new PipelineOutput("x", export));

        publish.ShouldBe(new OutputPublish(to, null, current, null));
        PublishDefaults.IsAction(publish).ShouldBe(to != "none");
    }

    [Fact]
    public void Every_export_of_the_catalogue_has_a_default()
    {
        foreach (var export in Surveys.SurveyOutputs.Catalogue)
        {
            PublishDefaults.For(new PipelineOutput(export, export)).To.ShouldBeOneOf("model", "document", "none");
        }
    }

    [Theory]
    [InlineData("cave/atlas.pdf", "document")]
    [InlineData("cave/ATLAS.PDF", "document")]
    [InlineData("cave/plan.svg", "document")]
    [InlineData("cave/outline.kml", "none")]
    [InlineData("gis/plan.shp", "none")]
    [InlineData("cave/model.lox", "none")]
    [InlineData("cave/list.html", "none")]
    public void A_taken_file_is_a_document_when_it_is_a_drawing_and_a_download_otherwise(string path, string to)
    {
        PublishDefaults.For(new PipelineOutput("x", null) { FromThconfig = path }).ShouldBe(new OutputPublish(to));
    }

    [Fact]
    public void The_files_own_word_wins_and_a_model_is_recorded_under_its_slots_name()
    {
        PublishDefaults.For(new PipelineOutput("x", "lox") { Publish = new PipelineOutputPublish("none") }).ShouldBe(new OutputPublish("none"));
        PublishDefaults.For(new PipelineOutput("x", "lox") { Publish = new PipelineOutputPublish("survey-model") })
            .ShouldBe(new OutputPublish("model", null, false, null));
        PublishDefaults.For(new PipelineOutput("x", "3d") { Publish = new PipelineOutputPublish("survey-model", "Twin", true) })
            .ShouldBe(new OutputPublish("model", "Twin", true, null));
        PublishDefaults.For(new PipelineOutput("x", null) { FromThconfig = "a/outline.kml", Publish = new PipelineOutputPublish("vector-layer") })
            .ShouldBe(new OutputPublish("vector-layer"));
    }

    [Fact]
    public void A_plan_laid_on_the_map_stays_a_document_placed_by_hand_unless_the_file_says_otherwise()
    {
        PublishDefaults.For(new PipelineOutput("plan", "plan-pdf") { Publish = new PipelineOutputPublish("document", null, null, new PipelineOverlay("map-sheet")) })
            .ShouldBe(new OutputPublish("document", null, false, "manual"));
        PublishDefaults.For(new PipelineOutput("plan", "plan-pdf") { Publish = new PipelineOutputPublish("document", null, null, new PipelineOverlay("map-sheet", "bbox")) })
            .ShouldBe(new OutputPublish("document", null, false, "bbox"));
    }

    [Fact]
    public void Current_is_kept_only_for_a_model()
    {
        PublishDefaults.Resolved(new PipelineOutputPublish("document", null, true)).Current.ShouldBeFalse();
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("a/b", "")]
    [InlineData("a/.hidden", "")]
    [InlineData("a.b/c.KML", ".kml")]
    [InlineData("c.tar.gz", ".gz")]
    public void A_paths_extension_is_its_last_dotted_part_in_lower_case(string? path, string extension)
    {
        PublishDefaults.Extension(path).ShouldBe(extension);
    }

    [Fact]
    public void A_file_may_name_five_destinations_and_data_is_one()
    {
        PublishDefaults.FileDestinations.ShouldBe(["none", "survey-model", "document", "vector-layer", "data"]);
    }

    [Fact]
    public void Data_is_read_with_every_kind_reviewed_unless_the_file_says_and_no_other_destination_binds()
    {
        PublishDefaults.Resolved(new PipelineOutputPublish("data", null, null, null)).ShouldBe(new OutputPublish("data", null, false, null) { Bind = PipelineDataBind.All });
        PublishDefaults.Resolved(new PipelineOutputPublish("data", null, null, null) { Bind = new PipelineDataBind(null, "off", null, null) })
            .Bind.ShouldBe(new PipelineDataBind("review", "off", "review", "review"));
        PublishDefaults.Resolved(new PipelineOutputPublish("document", null, null, null)).Bind.ShouldBeNull();
        PublishDefaults.For(new PipelineOutput("x", "sql")).Bind.ShouldBeNull();
    }
}
