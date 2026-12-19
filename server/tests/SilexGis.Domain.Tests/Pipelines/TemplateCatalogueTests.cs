// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>Which templates a definition can name: shipped ones always, the installation's once published, never a draft.</summary>
public sealed class TemplateCatalogueTests
{
    private const string Kind = PipelineDefinition.TherionProjectKind;

    private static PipelineTemplate Local(int version, PipelineTemplateState state, string kind = Kind, string name = "local/invented") =>
        PipelineTemplates.Default with { Name = name, Version = version, Kind = kind, BuiltIn = false, State = state };

    [Fact]
    public void The_shipped_templates_are_found_without_any_row()
    {
        TemplateCatalogue.BuiltInOnly.Find(PipelineDefinition.DefaultTemplate, Kind).ShouldBe(PipelineTemplates.Default);
        TemplateCatalogue.BuiltInOnly.Find("local/invented@1", Kind).ShouldBeNull();
    }

    [Fact]
    public void A_published_version_is_found_and_a_draft_never_is()
    {
        var catalogue = TemplateCatalogue.BuiltInOnly.With([Local(1, PipelineTemplateState.Published), Local(2, PipelineTemplateState.Draft)]);

        catalogue.Find("local/invented@1", Kind).ShouldNotBeNull();
        catalogue.Find("local/invented@2", Kind).ShouldBeNull();
    }

    [Fact]
    public void A_retired_version_is_still_found()
    {
        var catalogue = TemplateCatalogue.BuiltInOnly.With([Local(3, PipelineTemplateState.Retired)]);

        catalogue.Find("local/invented@3", Kind)!.State.ShouldBe(PipelineTemplateState.Retired);
    }

    [Fact]
    public void A_template_of_another_kind_is_not_found()
    {
        var catalogue = TemplateCatalogue.BuiltInOnly.With([Local(1, PipelineTemplateState.Published, kind: "survex-project")]);

        catalogue.Find("local/invented@1", Kind).ShouldBeNull();
        catalogue.Find("local/invented@1", "survex-project").ShouldNotBeNull();
        TemplateCatalogue.BuiltInOnly.Find(PipelineDefinition.DefaultTemplate, "survex-project").ShouldBeNull();
    }

    [Fact]
    public void Only_the_installations_namespace_is_taken_from_rows()
    {
        // A row can never stand in for a shipped template, nor bring a namespace of its own.
        var shadow = Local(1, PipelineTemplateState.Published, name: "silexgis/default") with { Title = "A shadow" };
        var other = Local(1, PipelineTemplateState.Published, name: "club/invented");
        var catalogue = TemplateCatalogue.BuiltInOnly.With([shadow, other]);

        catalogue.Find(PipelineDefinition.DefaultTemplate, Kind)!.Title.ShouldNotBe("A shadow");
        catalogue.Find("club/invented@1", Kind).ShouldBeNull();
    }

    [Theory]
    [InlineData("local/x@1", true, "local/x", 1)]
    [InlineData("silexgis/default@9999", true, "silexgis/default", 9999)]
    [InlineData("local/x@0", false, "", 0)]
    [InlineData("local/x@10000", false, "", 0)]
    [InlineData("local/x@1\n", false, "", 0)]
    [InlineData("Local/x@1", false, "", 0)]
    [InlineData("x@1", false, "", 0)]
    public void A_reference_is_a_name_and_a_version(string reference, bool valid, string name, int version)
    {
        PipelineTemplates.TryParseReference(reference, out var parsedName, out var parsedVersion).ShouldBe(valid);
        parsedName.ShouldBe(name);
        parsedVersion.ShouldBe(version);
    }
}
