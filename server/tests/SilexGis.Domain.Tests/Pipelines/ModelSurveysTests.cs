// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Pipelines.Data;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>Which of an export's surveys a model's own names stand for, on an invented survey tree.</summary>
public class ModelSurveysTests
{
    private static readonly SqlExport Export = new(
        [.. new[] { "system", "system.north", "system.north.upper", "system.south", "system.south.upper", "system.south.well" }.Select(p => new SqlSurvey(p, null))],
        [],
        []);

    [Fact]
    public void A_name_that_is_a_path_of_the_export_is_that_survey_and_the_empty_name_the_whole_project() =>
        ModelSurveys.In(Export, ["system.north", ""]).Order(StringComparer.Ordinal).ShouldBe(["", "system.north"]);

    [Fact]
    public void A_model_of_one_selected_survey_starts_its_names_there() =>
        ModelSurveys.In(Export, ["south", "south.upper", "south.well"]).Order(StringComparer.Ordinal)
            .ShouldBe(["system.south", "system.south.upper", "system.south.well"]);

    [Fact]
    public void A_name_two_surveys_end_with_and_one_none_does_stand_for_nothing() =>
        ModelSurveys.In(Export, ["upper", "elsewhere", "outh.well"]).ShouldBeEmpty();
}
