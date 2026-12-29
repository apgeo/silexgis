// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines.Sharing;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests.Pipelines.Sharing;

/// <summary>Which outputs a public share may serve: drawings and models, never a table of people or a page.</summary>
public class PublicOutputsTests
{
    [Theory]
    [InlineData("lox", true)]
    [InlineData("3d", true)]
    [InlineData("plan-pdf", true)]
    [InlineData("extended-pdf", true)]
    [InlineData("plan-svg", true)]
    [InlineData("extended-svg", true)]
    [InlineData("kml", true)]
    [InlineData("dxf", true)]
    [InlineData("sql", false)]
    [InlineData("csv", false)]
    [InlineData("shp", false)]
    [InlineData("continuation-list-html", false)]
    [InlineData("survey-list-html", false)]
    public void A_catalogue_export_is_judged_by_its_name(string export, bool shareable) =>
        PublicOutputs.Shareable(export, "anything.pdf").ShouldBe(shareable);

    [Fact]
    public void Every_catalogue_export_has_an_answer_and_only_the_drawings_and_models_are_shareable()
    {
        var shareable = SurveyOutputs.Catalogue.Where(e => PublicOutputs.Shareable(e, null)).Order(StringComparer.Ordinal).ToList();
        shareable.ShouldBe(["3d", "dxf", "extended-pdf", "extended-svg", "kml", "lox", "plan-pdf", "plan-svg"]);
    }

    [Theory]
    [InlineData("out/plan.pdf", true)]
    [InlineData("out\\Plan.PDF", true)]
    [InlineData("cave.svg", true)]
    [InlineData("cave.lox", true)]
    [InlineData("cave.3d", true)]
    [InlineData("cave.kml", true)]
    [InlineData("cave.sql", false)]
    [InlineData("cave.csv", false)]
    [InlineData("cave.html", false)]
    [InlineData("cave.htm", false)]
    [InlineData("cave.pdf.html", false)]
    [InlineData("cave.dxf", false)]
    [InlineData(".pdf", false)]
    [InlineData("dir.pdf/cave", false)]
    [InlineData("files/step-files/everything.zip", false)]
    [InlineData("files/step-files/named-as-a-map.pdf", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_file_the_configuration_exports_itself_is_judged_by_its_extension(string? path, bool shareable) =>
        PublicOutputs.Shareable(null, path).ShouldBe(shareable);
}
