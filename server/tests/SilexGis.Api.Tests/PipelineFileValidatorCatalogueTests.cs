// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using Shouldly;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.Api.Tests;

/// <summary>
/// A pipeline file checked against a catalogue that holds the installation's templates beside the
/// shipped ones: a published version of the installation's resolves; a draft, a version nobody
/// loaded and another namespace do not; the form without a catalogue knows the shipped ones only.
/// </summary>
/// <remarks>Every file and template here is invented by the test.</remarks>
public sealed class PipelineFileValidatorCatalogueTests
{
    private const string File = """
        version: 1
        kind: therion-project
        extends: local/invented@2
        inputs:
          config: 2024
        """;

    private static PipelineTemplate Local(int version, PipelineTemplateState state) =>
        PipelineTemplates.FromDocument(PipelineTemplateRulesTests.Valid().ToJsonString()) with { Version = version, State = state };

    private static PipelineFileResult Validate(string text, TemplateCatalogue catalogue)
    {
        var read = PipelineYamlReader.Read(Encoding.UTF8.GetBytes(text));
        read.Problem.ShouldBeNull();
        return PipelineFileValidator.Validate(read.Root!, read.Positions, read.PlainScalars, catalogue);
    }

    [Fact]
    public void A_published_version_of_the_installations_resolves_through_the_catalogue()
    {
        var result = Validate(File, TemplateCatalogue.BuiltInOnly.With([Local(2, PipelineTemplateState.Published)]));

        result.Problems.ShouldBeEmpty();
        result.Definition!.Template.ShouldBe("local/invented@2");
        result.Definition.Targets[0].Thconfig.ShouldBe("2024");
        result.Definition.Targets[0].Scale.ShouldBe(500);
    }

    [Fact]
    public void The_validated_document_carries_a_plain_scalar_meant_as_text_as_text()
    {
        var result = Validate(File, TemplateCatalogue.BuiltInOnly.With([Local(2, PipelineTemplateState.Published)]));

        result.Document!["inputs"]!["config"]!.GetValue<string>().ShouldBe("2024");
        PipelineFileValidator.Validate(result.Document, null, null, TemplateCatalogue.BuiltInOnly.With([Local(2, PipelineTemplateState.Published)]))
            .Definition!.Hash().ShouldBe(result.Definition!.Hash());
    }

    [Fact]
    public void A_retired_version_still_resolves()
    {
        Validate(File, TemplateCatalogue.BuiltInOnly.With([Local(2, PipelineTemplateState.Retired)])).Problems.ShouldBeEmpty();
    }

    [Fact]
    public void A_draft_does_not_resolve()
    {
        var result = Validate(File, TemplateCatalogue.BuiltInOnly.With([Local(2, PipelineTemplateState.Draft)]));

        result.Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.TemplateUnknown);
    }

    [Fact]
    public void Another_version_and_another_namespace_do_not_resolve()
    {
        var catalogue = TemplateCatalogue.BuiltInOnly.With([Local(1, PipelineTemplateState.Published)]);

        Validate(File, catalogue).Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.TemplateUnknown);
        Validate(File.Replace("local/", "club/", StringComparison.Ordinal), catalogue).Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.TemplateUnknown);
    }

    [Fact]
    public void Without_a_catalogue_only_the_shipped_templates_are_known()
    {
        var read = PipelineYamlReader.Read(Encoding.UTF8.GetBytes(File));

        PipelineFileValidator.Validate(read.Root!, read.Positions, read.PlainScalars)
            .Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.TemplateUnknown);
    }

    [Fact]
    public void The_schemas_kept_built_stay_bounded_however_many_templates_are_tried()
    {
        // Every draft an author tries brings an inputs schema of its own, so the texts seen are not
        // a fixed set; the cache must not grow with them.
        for (var i = 0; i < PipelineFileValidator.MaxBuilt + 20; i++)
        {
            var document = PipelineTemplateRulesTests.Valid();
            document["inputs"]!["properties"]!["config"]!["maxLength"] = 200 + i;
            var template = PipelineTemplates.FromDocument(document.ToJsonString()) with { Version = 2, State = PipelineTemplateState.Published };

            Validate(File, TemplateCatalogue.BuiltInOnly.With([template])).Definition.ShouldNotBeNull();
            // A little over the cap is possible while other tests validate at the same moment: the
            // count and the add are not one step. Growth without end is what this holds against.
            PipelineFileValidator.BuiltCount.ShouldBeLessThanOrEqualTo(PipelineFileValidator.MaxBuilt + 32);
        }
    }
}
