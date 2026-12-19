// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The templates SilexGIS keeps, and a template's body filled from its inputs.</summary>
public class PipelineTemplatesTests
{
    public static TheoryData<string> BuiltIn() => [.. PipelineTemplates.BuiltIn.Select(t => t.Reference)];

    [Theory]
    [MemberData(nameof(BuiltIn))]
    public void Every_placeholder_of_a_kept_template_names_an_input_its_schema_declares(string reference)
    {
        var template = TemplateCatalogue.BuiltInOnly.Find(reference, PipelineDefinition.TherionProjectKind).ShouldNotBeNull();
        var declared = PipelineTemplates.DeclaredInputs(template);

        PipelineTemplates.Placeholders(template).ShouldNotBeEmpty();
        PipelineTemplates.Placeholders(template).ShouldAllBe(name => declared.Contains(name));
    }

    [Theory]
    [MemberData(nameof(BuiltIn))]
    public void A_kept_template_names_no_other_template(string reference)
    {
        var template = TemplateCatalogue.BuiltInOnly.Find(reference, PipelineDefinition.TherionProjectKind).ShouldNotBeNull();
        JsonNode.Parse(template.BodyJson)!.AsObject().ContainsKey("extends").ShouldBeFalse();
    }

    [Fact]
    public void The_default_template_is_found_by_its_reference_and_nothing_else_is()
    {
        const string Therion = PipelineDefinition.TherionProjectKind;
        TemplateCatalogue.BuiltInOnly.Find("silexgis/default@1", Therion).ShouldBeSameAs(PipelineTemplates.Default);
        PipelineTemplates.Default.Reference.ShouldBe(PipelineDefinition.DefaultTemplate);
        PipelineTemplates.Default.Kind.ShouldBe(Therion);
        TemplateCatalogue.BuiltInOnly.Find("silexgis/default@2", Therion).ShouldBeNull();
        TemplateCatalogue.BuiltInOnly.Find("silexgis/Default@1", Therion).ShouldBeNull();

        // A template is found only for the kind of project it builds.
        TemplateCatalogue.BuiltInOnly.Find("silexgis/default@1", "survex-project").ShouldBeNull();
    }

    [Fact]
    public void The_default_templates_output_list_is_the_catalogue()
    {
        var items = JsonNode.Parse(PipelineTemplates.Default.InputsSchemaJson)!["properties"]!["outputs"]!["items"]!["enum"]!.AsArray();
        items.Select(i => i!.GetValue<string>()).ShouldBe(SurveyOutputs.Catalogue);
    }

    [Fact]
    public void Every_input_given_replaces_its_placeholder_whole()
    {
        var resolved = PipelineTemplates.Resolve(
            PipelineTemplates.Default,
            new JsonObject { ["thconfig"] = "cave/thconfig", ["scale"] = 250, ["outputs"] = new JsonArray("lox", "plan-pdf") });

        var target = resolved["targets"]![0]!.AsObject();
        target["id"]!.GetValue<string>().ShouldBe("main");
        target["thconfig"]!.GetValue<string>().ShouldBe("cave/thconfig");
        target["scale"]!.GetValue<int>().ShouldBe(250);
        target["outputs"]!.AsArray().Select(o => o!.GetValue<string>()).ShouldBe(["lox", "plan-pdf"]);
    }

    [Fact]
    public void An_input_not_given_and_without_a_default_drops_the_member_that_held_it()
    {
        var resolved = PipelineTemplates.Resolve(PipelineTemplates.Default, new JsonObject { ["thconfig"] = "thconfig" });

        var target = resolved["targets"]![0]!.AsObject();
        target.Select(m => m.Key).ShouldBe(["id", "thconfig"]);
    }

    [Fact]
    public void An_input_not_given_takes_the_default_its_schema_declares()
    {
        var template = new PipelineTemplate(
            "club/defaulted", 1, "therion-project", "An invented template",
            """{"type":"object","properties":{"thconfig":{"type":"string"},"scale":{"type":"integer","default":750}}}""",
            """{"targets":[{"id":"main","thconfig":{"$input":"thconfig"},"scale":{"$input":"scale"}}]}""");

        var resolved = PipelineTemplates.Resolve(template, new JsonObject { ["thconfig"] = "a.thconfig" });

        resolved["targets"]![0]!["scale"]!.GetValue<int>().ShouldBe(750);
    }

    [Fact]
    public void A_placeholder_inside_an_array_is_replaced_in_place_or_dropped_from_it()
    {
        var template = new PipelineTemplate(
            "club/listed", 1, "therion-project", "An invented template",
            """{"type":"object","properties":{"first":{"type":"string"},"second":{"type":"string"}}}""",
            """{"names":[{"$input":"first"},"fixed",{"$input":"second"},{"$input":"first"}]}""");
        var origins = new Dictionary<string, string>();

        var resolved = PipelineTemplates.Resolve(template, new JsonObject { ["first"] = "one" }, origins);

        resolved["names"]!.AsArray().Select(n => n!.GetValue<string>()).ShouldBe(["one", "fixed", "one"]);
        origins.ShouldBe(new Dictionary<string, string> { ["/names/0"] = "first", ["/names/2"] = "first" }, ignoreOrder: true);
    }

    [Fact]
    public void A_placeholder_is_an_object_with_that_one_member_and_never_part_of_a_string()
    {
        var template = new PipelineTemplate(
            "club/strict", 1, "therion-project", "An invented template",
            """{"type":"object","properties":{"x":{"type":"string"}}}""",
            """{"a":{"$input":"x","other":1},"b":"{\"$input\":\"x\"}","c":"$input"}""");

        var resolved = PipelineTemplates.Resolve(template, new JsonObject { ["x"] = "given" });

        resolved["a"]!["other"]!.GetValue<int>().ShouldBe(1);
        resolved["b"]!.GetValue<string>().ShouldBe("""{"$input":"x"}""");
        resolved["c"]!.GetValue<string>().ShouldBe("$input");
    }

    [Fact]
    public void A_value_given_for_an_input_is_put_in_as_data_and_never_resolved_itself()
    {
        var resolved = PipelineTemplates.Resolve(
            PipelineTemplates.Default, new JsonObject { ["thconfig"] = "t", ["outputs"] = new JsonArray(new JsonObject { ["$input"] = "thconfig" }) });

        resolved["targets"]![0]!["outputs"]![0]!["$input"]!.GetValue<string>().ShouldBe("thconfig");
    }

    [Fact]
    public void Resolving_leaves_the_template_and_the_inputs_as_they_were()
    {
        var inputs = new JsonObject { ["thconfig"] = "cave/thconfig", ["outputs"] = new JsonArray("lox") };
        var before = inputs.ToJsonString();
        var first = PipelineTemplates.Resolve(PipelineTemplates.Default, inputs);
        first["targets"]![0]!["outputs"]!.AsArray().Add("3d");

        inputs.ToJsonString().ShouldBe(before);
        PipelineTemplates.Resolve(PipelineTemplates.Default, inputs)["targets"]![0]!["outputs"]!.AsArray().Count.ShouldBe(1);
    }
}
