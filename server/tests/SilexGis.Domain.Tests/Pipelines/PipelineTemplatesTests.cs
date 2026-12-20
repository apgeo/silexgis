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
        TemplateCatalogue.BuiltInOnly.Find("silexgis/default@2", Therion).ShouldBeSameAs(PipelineTemplates.DefaultV2);
        TemplateCatalogue.BuiltInOnly.Find("silexgis/default@3", Therion).ShouldBeNull();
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

    private static JsonObject V2Target(JsonObject inputs, IDictionary<string, string>? origins = null) =>
        PipelineTemplates.Resolve(PipelineTemplates.DefaultV2, inputs, origins)["targets"]![0]!.AsObject();

    [Fact]
    public void The_first_default_is_the_text_it_was()
    {
        // The shipped version 1 is a constant: a definition that names it resolves as it always did.
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(PipelineTemplates.DefaultDocument)))
            .ShouldBe("dcc4b80e83dd1a4e413d83a5d5573a4c7435ff4a44942d0a29fc4157c28d2685");
        PipelineTemplates.MayExpand(PipelineTemplates.Default).ShouldBeTrue();
        PipelineTemplates.Default.BodyJson.ShouldNotContain(PipelineTemplates.ExpandKey);
    }

    [Fact]
    public void The_second_default_with_its_example_takes_the_file_lays_the_plan_by_hand_and_keeps_the_record()
    {
        var example = JsonNode.Parse(JsonNode.Parse(PipelineTemplates.DefaultV2Document)!["example"]!.ToJsonString())!.AsObject();
        var origins = new Dictionary<string, string>();

        var target = V2Target(example, origins);

        target["thconfig"]!.GetValue<string>().ShouldBe("cave/main.thconfig");
        target["ownExports"]!.GetValue<bool>().ShouldBeTrue();
        target["caveRecord"]!.ToJsonString().ShouldBe("""{"length":"keep","depth":"keep"}""");
        var outputs = target["outputs"]!.AsArray();
        outputs.Select(o => o is JsonValue v ? v.GetValue<string>() : o!["id"]!.GetValue<string>())
            .ShouldBe(["lox", "3d", "plan-pdf", "extended-pdf", "outline"]);
        outputs[2]!.ToJsonString().ShouldBe(
            """{"id":"plan-pdf","export":{"type":"map","format":"pdf","projection":"plan"},"publish":{"to":"document","overlay":{"kind":"map-sheet","placement":"manual"}}}""");
        outputs[4]!.ToJsonString().ShouldBe("""{"id":"outline","from-thconfig":"cave/outline.kml","publish":{"to":"vector-layer"}}""");

        // A problem with an output made from an input is shown at the input it came from.
        origins["/targets/0/outputs/4"].ShouldBe("/take/0");
        origins["/targets/0/outputs/2"].ShouldBe("/mapSheet");
    }

    [Fact]
    public void The_second_default_with_only_its_configuration_keeps_the_projects_exports_and_takes_the_installations_outputs()
    {
        var target = V2Target(new JsonObject { ["thconfig"] = "main.thconfig" });

        target.Select(m => m.Key).ShouldBe(["id", "thconfig", "ownExports", "caveRecord"]);
        target["ownExports"]!.GetValue<bool>().ShouldBeTrue();
    }

    [Fact]
    public void A_taken_file_without_a_destination_is_published_by_the_default_and_with_one_as_it_says()
    {
        var target = V2Target(new JsonObject
        {
            ["thconfig"] = "main.thconfig",
            ["ownExports"] = false,
            ["outputs"] = new JsonArray("lox"),
            ["take"] = new JsonArray(
                new JsonObject { ["id"] = "atlas", ["path"] = "out/atlas.pdf" },
                new JsonObject { ["id"] = "outline", ["path"] = "out/outline.kml", ["to"] = "vector-layer" }),
        });

        target["ownExports"]!.GetValue<bool>().ShouldBeFalse();
        target["outputs"]!.ToJsonString().ShouldBe(
            """["lox",{"id":"atlas","from-thconfig":"out/atlas.pdf"},{"id":"outline","from-thconfig":"out/outline.kml","publish":{"to":"vector-layer"}}]""");
    }

    [Fact]
    public void The_plan_laid_on_the_map_is_added_to_outputs_that_do_not_name_it()
    {
        var target = V2Target(new JsonObject { ["thconfig"] = "main.thconfig", ["outputs"] = new JsonArray("lox", "csv"), ["mapSheet"] = "manual" });

        var outputs = target["outputs"]!.AsArray();
        outputs.Count.ShouldBe(3);
        outputs[2]!["publish"]!["overlay"]!["placement"]!.GetValue<string>().ShouldBe("manual");
    }

    [Fact]
    public void An_expansion_in_a_template_not_shipped_with_silexgis_is_never_run()
    {
        var template = new PipelineTemplate(
            "local/expanding", 1, "therion-project", "An invented template",
            """{"type":"object","properties":{"thconfig":{"type":"string"}}}""",
            """{"targets":[{"id":"main","thconfig":{"$input":"thconfig"},"outputs":{"$expand":"default-2-outputs"}}]}""");

        PipelineTemplates.MayExpand(template).ShouldBeFalse();
        var resolved = PipelineTemplates.Resolve(template, new JsonObject { ["thconfig"] = "t", ["mapSheet"] = "manual" });

        resolved["targets"]![0]!["outputs"]!.ToJsonString().ShouldBe("""{"$expand":"default-2-outputs"}""");
    }
}
