// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;

namespace SilexGis.Domain.Tests.Pipelines;

/// <summary>The checks a schema cannot make, on a definition already resolved, and the definition's hash.</summary>
public class PipelineFileRulesTests
{
    private static JsonObject Definition(params JsonNode[] targets) => new() { ["targets"] = new JsonArray(targets) };

    private static JsonObject Target(string id = "main", string thconfig = "cave/thconfig", JsonArray? outputs = null)
    {
        var target = new JsonObject { ["id"] = id, ["thconfig"] = thconfig };
        if (outputs is not null)
        {
            target["outputs"] = outputs;
        }

        return target;
    }

    private static JsonObject Export(string id, string type, string format, string? projection = null)
    {
        var export = new JsonObject { ["type"] = type, ["format"] = format };
        if (projection is not null)
        {
            export["projection"] = projection;
        }

        return new JsonObject { ["id"] = id, ["export"] = export };
    }

    [Fact]
    public void A_valid_definition_resolves_with_short_names_as_their_own_ids_and_described_exports_under_theirs()
    {
        var resolved = Definition(Target(outputs: new JsonArray("lox", Export("plan", "map", "pdf", "plan"))));
        resolved["targets"]![0]!["scale"] = 250;

        var result = PipelineFileRules.Check(resolved, "silexgis/default@1");

        result.Problems.ShouldBeEmpty();
        var definition = result.Definition.ShouldNotBeNull();
        definition.Version.ShouldBe(1);
        definition.Kind.ShouldBe("therion-project");
        definition.Template.ShouldBe("silexgis/default@1");
        var target = definition.Targets.ShouldHaveSingleItem();
        target.Id.ShouldBe("main");
        target.Thconfig.ShouldBe("cave/thconfig");
        target.Scale.ShouldBe(250);
        target.Outputs.ShouldBe([new PipelineOutput("lox", "lox"), new PipelineOutput("plan", "plan-pdf")]);
    }

    [Fact]
    public void Two_targets_with_one_id_are_a_duplicate_at_the_second()
    {
        var result = PipelineFileRules.Check(Definition(Target("main"), Target("main", "other/thconfig")), null);

        result.Definition.ShouldBeNull();
        result.Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.IdDuplicate);
        result.Problems[0].Pointer.ShouldBe("/targets/1/id");
    }

    [Fact]
    public void Two_outputs_of_a_target_with_one_id_are_a_duplicate_at_the_second()
    {
        var result = PipelineFileRules.Check(Definition(Target(outputs: new JsonArray("lox", Export("lox", "model", "survex")))), null);

        result.Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.IdDuplicate);
        result.Problems[0].Pointer.ShouldBe("/targets/0/outputs/1");
    }

    [Theory]
    [InlineData("../outside/thconfig")]
    [InlineData("/absolute/thconfig")]
    [InlineData("a/../../b")]
    [InlineData("c:thconfig")]
    [InlineData("quoted\"name")]
    [InlineData("tab\tname")]
    [InlineData("   ")]
    [InlineData("./")]
    public void A_configuration_path_that_is_absolute_climbs_or_holds_a_refused_character_is_refused(string path)
    {
        var result = PipelineFileRules.Check(Definition(Target(thconfig: path)), null);

        result.Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.PathRefused);
        result.Problems[0].Pointer.ShouldBe("/targets/0/thconfig");
    }

    [Fact]
    public void A_path_over_the_length_limit_is_refused()
    {
        var result = PipelineFileRules.Check(Definition(Target(thconfig: new string('a', 261))), null);

        result.Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.PathRefused);
    }

    [Theory]
    [InlineData(@"cave\survey.thconfig", "cave/survey.thconfig")]
    [InlineData("./cave//survey.thconfig", "cave/survey.thconfig")]
    [InlineData("  cave/survey.thconfig ", "cave/survey.thconfig")]
    public void A_path_is_held_in_normal_form(string written, string normal)
    {
        var definition = PipelineFileRules.Check(Definition(Target(thconfig: written)), null).Definition.ShouldNotBeNull();

        definition.Targets[0].Thconfig.ShouldBe(normal);
        definition.Hash().ShouldBe(PipelineFileRules.Check(Definition(Target(thconfig: normal)), null).Definition!.Hash());
    }

    private static readonly (string Type, string Format, string? Projection, string Name)[] Table =
    [
        ("model", "loch", null, "lox"),
        ("model", "survex", null, "3d"),
        ("model", "kml", null, "kml"),
        ("model", "dxf", null, "dxf"),
        ("model", "esri", null, "shp"),
        ("map", "pdf", "plan", "plan-pdf"),
        ("map", "pdf", "extended", "extended-pdf"),
        ("map", "svg", "plan", "plan-svg"),
        ("map", "svg", "extended", "extended-svg"),
        ("database", "sql", null, "sql"),
        ("database", "csv", null, "csv"),
        ("survey-list", "html", null, "survey-list-html"),
        ("continuation-list", "html", null, "continuation-list-html"),
    ];

    public static TheoryData<string, string, string?, string> ExportTable()
    {
        var data = new TheoryData<string, string, string?, string>();
        foreach (var row in Table)
        {
            data.Add(row.Type, row.Format, row.Projection, row.Name);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(ExportTable))]
    public void Every_row_of_the_export_table_names_its_catalogue_output(string type, string format, string? projection, string name)
    {
        PipelineFile.ExportName(type, format, projection).ShouldBe(name);
        SurveyOutputs.Catalogue.ShouldContain(name);

        var definition = PipelineFileRules.Check(Definition(Target(outputs: new JsonArray(Export("x", type, format, projection)))), null).Definition.ShouldNotBeNull();
        definition.Targets[0].Outputs.ShouldBe([new PipelineOutput("x", name)]);
    }

    [Fact]
    public void The_export_table_covers_the_whole_catalogue_once() =>
        Table.Select(row => row.Name).ShouldBe(SurveyOutputs.Catalogue, ignoreOrder: true);

    [Theory]
    [InlineData("map", "pdf", null)]
    [InlineData("model", "loch", "plan")]
    [InlineData("map", "esri", "plan")]
    [InlineData("database", "html", null)]
    [InlineData("survey-list", "csv", null)]
    [InlineData("model", "pdf", null)]
    public void Any_other_combination_is_an_unknown_export(string type, string format, string? projection)
    {
        PipelineFile.ExportName(type, format, projection).ShouldBeNull();

        var result = PipelineFileRules.Check(Definition(Target(outputs: new JsonArray(Export("x", type, format, projection)))), null);
        result.Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.ExportUnknown);
        result.Problems[0].Pointer.ShouldBe("/targets/0/outputs/0/export");
    }

    [Fact]
    public void A_short_name_outside_the_catalogue_is_an_unknown_export() =>
        PipelineFileRules.Check(Definition(Target(outputs: new JsonArray("not-an-export"))), null)
            .Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.ExportUnknown);

    [Fact]
    public void One_catalogue_output_asked_for_twice_in_a_target_is_a_duplicate_export()
    {
        var result = PipelineFileRules.Check(Definition(Target(outputs: new JsonArray("plan-pdf", Export("plan", "map", "pdf", "plan")))), null);

        result.Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.ExportDuplicate);
        result.Problems[0].Pointer.ShouldBe("/targets/0/outputs/1");
    }

    [Fact]
    public void A_short_name_given_twice_is_a_duplicate_export_rather_than_a_duplicate_id() =>
        PipelineFileRules.Check(Definition(Target(outputs: new JsonArray("lox", "lox"))), null)
            .Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.ExportDuplicate);

    [Fact]
    public void A_problem_quotes_an_id_clipped_and_never_a_path()
    {
        var longId = new string('x', 60);
        var path = "../secret-marker/thconfig";

        var result = PipelineFileRules.Check(Definition(Target(longId, path)), null);

        var message = result.Problems.ShouldHaveSingleItem().Message;
        message.ShouldNotContain("secret-marker");
        message.ShouldContain(new string('x', PipelineFile.MaxQuoted) + "…");
        message.ShouldNotContain(new string('x', PipelineFile.MaxQuoted + 1));
    }

    [Theory]
    [InlineData("\u202E", "a right-to-left override")]
    [InlineData("\u2066", "a left-to-right isolate")]
    [InlineData("\u200B", "a zero-width space")]
    [InlineData("\uFEFF", "a byte-order mark")]
    [InlineData("\u2028", "a line separator")]
    [InlineData("\u2029", "a paragraph separator")]
    [InlineData("\u0007", "a control character")]
    [InlineData("\u0085", "a next-line control")]
    [InlineData("\uE000", "a private-use character")]
    [InlineData("\u0378", "an unassigned character")]
    public void A_quoted_name_never_carries_a_character_that_can_reorder_hide_or_break_its_sentence(string character, string what) =>
        PipelineFile.Quote("ab" + character + "cd").ShouldBe("ab?cd", what);

    // Built in code: a test case's text cannot carry a lone surrogate through to the test.
    [Fact]
    public void A_quoted_name_never_carries_a_surrogate() =>
        PipelineFile.Quote("ab" + (char)0xD800 + "cd" + (char)0xDC00).ShouldBe("ab?cd?");

    [Fact]
    public void A_quoted_name_keeps_letters_of_any_script() =>
        PipelineFile.Quote("peșteră-ăîâșț").ShouldBe("peșteră-ăîâșț");

    [Theory]
    [InlineData("main\n")]
    [InlineData("ma\rin")]
    [InlineData("main\u0085")]
    public void A_target_id_holding_a_control_character_is_refused_at_the_id_whatever_the_schema_let_through(string id)
    {
        var result = PipelineFileRules.Check(Definition(Target(id)), null);

        var problem = result.Problems.ShouldHaveSingleItem();
        problem.Code.ShouldBe(PipelineFile.Schema);
        problem.Pointer.ShouldBe("/targets/0/id");
        result.Definition.ShouldBeNull();
    }

    [Fact]
    public void An_output_id_holding_a_control_character_is_refused_at_the_id()
    {
        var result = PipelineFileRules.Check(Definition(Target(outputs: new JsonArray("lox", Export("plan\n", "map", "pdf", "plan")))), null);

        var problem = result.Problems.ShouldHaveSingleItem();
        problem.Code.ShouldBe(PipelineFile.Schema);
        problem.Pointer.ShouldBe("/targets/0/outputs/1/id");
    }

    [Fact]
    public void Outputs_are_kept_in_the_catalogues_order_so_their_order_in_the_file_does_not_change_the_hash()
    {
        var written = PipelineFileRules.Check(Definition(Target(outputs: new JsonArray("kml", Export("plan", "map", "pdf", "plan"), "lox"))), null).Definition!;
        var other = PipelineFileRules.Check(Definition(Target(outputs: new JsonArray("lox", "kml", Export("plan", "map", "pdf", "plan")))), null).Definition!;

        written.Targets[0].Outputs.ShouldBe([new PipelineOutput("lox", "lox"), new PipelineOutput("plan", "plan-pdf"), new PipelineOutput("kml", "kml")]);
        written.Hash().ShouldBe(other.Hash());
    }

    [Fact]
    public void The_hash_does_not_change_with_key_order_and_changes_with_every_value()
    {
        var first = new JsonObject { ["targets"] = new JsonArray(new JsonObject { ["id"] = "main", ["thconfig"] = "a/b", ["scale"] = 500, ["outputs"] = new JsonArray("lox") }) };
        var reordered = new JsonObject { ["targets"] = new JsonArray(new JsonObject { ["outputs"] = new JsonArray("lox"), ["scale"] = 500, ["thconfig"] = "a/b", ["id"] = "main" }) };
        var hash = PipelineFileRules.Check(first, "silexgis/default@1").Definition!.Hash();

        hash.ShouldMatch("^[0-9a-f]{64}$");
        PipelineFileRules.Check(reordered, "silexgis/default@1").Definition!.Hash().ShouldBe(hash);

        var definition = PipelineFileRules.Check(first, "silexgis/default@1").Definition!;
        var target = definition.Targets[0];
        string[] others =
        [
            (definition with { Template = null }).Hash(),
            (definition with { Targets = [target with { Id = "other" }] }).Hash(),
            (definition with { Targets = [target with { Thconfig = "a/c" }] }).Hash(),
            (definition with { Targets = [target with { Scale = 501 }] }).Hash(),
            (definition with { Targets = [target with { Scale = null }] }).Hash(),
            (definition with { Targets = [target with { Outputs = null }] }).Hash(),
            (definition with { Targets = [target with { Outputs = [new PipelineOutput("model", "lox")] }] }).Hash(),
            (definition with { Targets = [target with { Outputs = [new PipelineOutput("lox", "3d")] }] }).Hash(),
        ];
        others.ShouldNotContain(hash);
        others.ShouldBeUnique();
    }

    [Fact]
    public void A_target_becomes_the_planners_with_its_outputs_by_catalogue_name_and_their_ids()
    {
        var target = new PipelineTarget("main", "a/b", 250, [new PipelineOutput("model", "lox"), new PipelineOutput("plan-pdf", "plan-pdf")]);

        var planner = target.ToPlannerTarget();

        planner.Outputs.ShouldBe(["lox", "plan-pdf"]);
        planner.OutputIds.ShouldNotBeNull()["lox"].ShouldBe("model");
        planner.Scale.ShouldBe(250);
        new PipelineTarget("main", "a/b", null, null).ToPlannerTarget().ShouldBe(new PlannerTarget("main", "a/b", null, null, null));
    }

    /// <summary>
    /// Definitions written before the file took several targets, publishing and a configuration's
    /// own exports, with the hashes they had then: a definition that uses none of what was added
    /// keeps its hash, so no linked repository builds again because SilexGIS changed.
    /// </summary>
    [Fact]
    public void A_definition_that_uses_nothing_added_later_keeps_the_hash_it_had()
    {
        var everything = Target(outputs: new JsonArray("lox", Export("plan", "map", "pdf", "plan"), "survey-list-html"));
        everything["scale"] = 500;
        everything["everyCommit"] = true;
        var plain = PipelineFileRules.Check(Definition(Target()), null).Definition!;
        var full = PipelineFileRules.Check(Definition(everything), null).Definition!;
        var templated = PipelineFileRules.Check(
            PipelineTemplates.Resolve(PipelineTemplates.Default, new JsonObject { ["thconfig"] = "cave/main.thconfig", ["scale"] = 250 }),
            PipelineDefinition.DefaultTemplate).Definition!;

        new[] { plain.Hash(), full.Hash(), templated.Hash() }.ShouldBe([
            "672158fbe6f007578bf359560da40b31636b46af6a330979481f5e4214ccfc4f",
            "72b3af12f2fc095606d6ebd8d12a8aef55108fbac1bf5758133ba739b3e8317a",
            "073c7b6f8a247282cfe3707012ca3e33f5c4ecf598d018c6f2eba4f923fa06a9",
        ]);
    }

    private static JsonObject Taken(string id, string path, JsonObject? publish = null)
    {
        var output = new JsonObject { ["id"] = id, ["from-thconfig"] = path };
        if (publish is not null)
        {
            output["publish"] = publish;
        }

        return output;
    }

    private static JsonObject Published(JsonObject output, JsonObject publish)
    {
        output["publish"] = publish;
        return output;
    }

    private static JsonObject Own(JsonObject target)
    {
        target["ownExports"] = true;
        return target;
    }

    private static IEnumerable<(string Code, string? Pointer)> Problems(JsonObject definition, PipelineFileLimits? limits = null) =>
        PipelineFileRules.Check(definition, null, limits ?? PipelineFileLimits.Widest).Problems.Select(p => (p.Code, p.Pointer));

    [Fact]
    public void Several_targets_resolve_each_with_its_own_settings_up_to_the_servers_most()
    {
        var targets = Enumerable.Range(0, 3).Select(i => (JsonNode)Target($"t{i}", $"part{i}/main.thconfig")).ToArray();

        var result = PipelineFileRules.Check(Definition(targets), null, PipelineFileLimits.ForServer(3));

        result.Problems.ShouldBeEmpty();
        result.Definition!.Targets.Select(t => t.Thconfig).ShouldBe(["part0/main.thconfig", "part1/main.thconfig", "part2/main.thconfig"]);
        Problems(Definition([.. targets.Select(t => t.DeepClone()), Target("t3", "part3/main.thconfig")]), PipelineFileLimits.ForServer(3))
            .ShouldBe([(PipelineFile.TargetsTooMany, "/targets/3")]);
    }

    [Fact]
    public void A_server_takes_from_one_to_sixteen_targets_whatever_it_is_set_to()
    {
        PipelineFileLimits.ForServer(0).MaxTargets.ShouldBe(1);
        PipelineFileLimits.ForServer(40).MaxTargets.ShouldBe(16);
        PipelineFileLimits.Widest.ShouldBe(new PipelineFileLimits(16));
    }

    [Fact]
    public void A_taken_file_becomes_an_output_after_the_catalogues_with_its_path_in_normal_form()
    {
        var target = Own(Target(outputs: new JsonArray(Taken("outline", "./cave//outline.kml"), "lox")));

        var definition = PipelineFileRules.Check(Definition(target), null).Definition.ShouldNotBeNull();

        var built = definition.Targets.Single();
        built.OwnExports.ShouldBeTrue();
        built.Outputs!.Select(o => (o.Id, o.Export, o.FromThconfig)).ShouldBe([("lox", "lox", null), ("outline", null, "cave/outline.kml")]);
        built.ToPlannerTarget().Take.ShouldBe([new PlannerTake("outline", "cave/outline.kml")]);
    }

    [Fact]
    public void A_taken_file_needs_the_targets_own_exports_kept()
    {
        Problems(Definition(Target(outputs: new JsonArray(Taken("outline", "cave/outline.kml")))))
            .ShouldBe([(PipelineFile.OwnExportsRequired, "/targets/0/outputs/0/from-thconfig")]);
    }

    [Theory]
    [InlineData("cave/outline.KML", true)]
    [InlineData("cave/atlas.pdf", true)]
    [InlineData("cave/list.html", true)]
    [InlineData("cave/model.3d", true)]
    [InlineData("gis/plan.shp", true)]
    [InlineData("gis/plan.shx", false)]
    [InlineData("cave/outline.dxf", false)]
    [InlineData("cave/outline", false)]
    [InlineData("cave/run.sh", false)]
    public void Only_files_of_a_few_kinds_can_be_taken(string path, bool taken)
    {
        var problems = Problems(Definition(Own(Target(outputs: new JsonArray(Taken("file", path)))))).ToList();

        if (taken)
        {
            problems.ShouldBeEmpty();
        }
        else
        {
            problems.ShouldBe([(PipelineFile.TakeExtension, "/targets/0/outputs/0/from-thconfig")]);
        }
    }

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData("../outside.kml")]
    public void A_taken_path_that_leaves_the_repository_is_refused(string path)
    {
        Problems(Definition(Own(Target(outputs: new JsonArray(Taken("file", path))))))
            .ShouldBe([(PipelineFile.PathRefused, "/targets/0/outputs/0/from-thconfig")]);
    }

    [Fact]
    public void A_kml_or_a_shapefile_is_a_vector_layer_whether_the_catalogue_or_the_projects_own_exports_write_it_and_nothing_else_is()
    {
        var vector = new JsonObject { ["to"] = "vector-layer" };
        Problems(Definition(Own(Target(outputs: new JsonArray(
            Published(Export("model-kml", "model", "kml"), vector.DeepClone().AsObject()),
            Published(Export("model-shp", "model", "esri"), vector.DeepClone().AsObject()),
            Taken("plan", "gis/plan.shp", vector.DeepClone().AsObject()),
            Taken("outline", "cave/outline.kml", vector.DeepClone().AsObject())))))).ShouldBeEmpty();

        Problems(Definition(Own(Target(outputs: new JsonArray(
            Published(Export("table", "database", "csv"), vector.DeepClone().AsObject()),
            Taken("atlas", "cave/atlas.pdf", vector.DeepClone().AsObject()))))))
            .ShouldBe([
                (PipelineFile.PublishMismatch, "/targets/0/outputs/0/publish/to"),
                (PipelineFile.PublishMismatch, "/targets/0/outputs/1/publish/to"),
            ]);
    }

    [Fact]
    public void Only_a_model_is_published_as_the_survey_model_and_only_it_asks_for_the_current_mark()
    {
        Problems(Definition(Own(Target(outputs: new JsonArray(
            Published(Export("model", "model", "loch"), new JsonObject { ["to"] = "survey-model", ["current"] = true }),
            Taken("twin", "cave/twin.3d", new JsonObject { ["to"] = "survey-model" })))))).ShouldBeEmpty();

        Problems(Definition(Target(outputs: new JsonArray(
            Published(Export("plan", "map", "pdf", "plan"), new JsonObject { ["to"] = "survey-model" }),
            Published(Export("csv", "database", "csv"), new JsonObject { ["to"] = "document", ["current"] = true })))))
            .ShouldBe([
                (PipelineFile.PublishMismatch, "/targets/0/outputs/0/publish/to"),
                (PipelineFile.PublishMismatch, "/targets/0/outputs/1/publish/to"),
            ]);
    }

    [Fact]
    public void Two_models_of_one_kind_cannot_both_ask_for_the_current_mark()
    {
        Problems(Definition(Own(Target(outputs: new JsonArray(
            "lox",
            Taken("other", "cave/other.lox", new JsonObject { ["to"] = "survey-model", ["current"] = true }))))))
            .ShouldBe([(PipelineFile.CurrentTwice, "/targets/0/outputs/1/publish/current")]);

        // A Loch model and its Survex twin are two kinds; each may hold its own.
        Problems(Definition(Target(outputs: new JsonArray(
            "lox", Published(Export("twin", "model", "survex"), new JsonObject { ["to"] = "survey-model", ["current"] = true })))))
            .ShouldBeEmpty();
    }

    [Fact]
    public void Only_the_plan_in_pdf_is_laid_on_the_map_and_by_its_extent_only_where_the_server_can()
    {
        JsonObject Sheet(string? placement = null)
        {
            var overlay = new JsonObject { ["kind"] = "map-sheet" };
            if (placement is not null)
            {
                overlay["placement"] = placement;
            }

            return new JsonObject { ["to"] = "document", ["overlay"] = overlay };
        }

        Problems(Definition(Target(outputs: new JsonArray(Published(Export("plan", "map", "pdf", "plan"), Sheet()))))).ShouldBeEmpty();
        Problems(Definition(Target(outputs: new JsonArray(Published(Export("plan", "map", "pdf", "plan"), Sheet("bbox"))))), PipelineFileLimits.ForServer(8))
            .ShouldBe([(PipelineFile.PlacementUnsupported, "/targets/0/outputs/0/publish/overlay/placement")]);
        Problems(Definition(Target(outputs: new JsonArray(Published(Export("plan", "map", "pdf", "plan"), Sheet("bbox"))))), PipelineFileLimits.Widest)
            .ShouldBe([(PipelineFile.PlacementUnsupported, "/targets/0/outputs/0/publish/overlay/placement")]);
        Problems(Definition(Target(outputs: new JsonArray(Published(Export("ext", "map", "pdf", "extended"), Sheet())))))
            .ShouldBe([(PipelineFile.OverlayNotPlan, "/targets/0/outputs/0/publish/overlay")]);
        Problems(Definition(Own(Target(outputs: new JsonArray(Taken("atlas", "cave/atlas.pdf", Sheet()))))))
            .ShouldBe([(PipelineFile.OverlayNotPlan, "/targets/0/outputs/0/publish/overlay")]);
    }

    [Fact]
    public void What_the_cave_record_is_given_and_what_publishing_does_are_part_of_the_hash()
    {
        var before = PipelineFileRules.Check(Definition(Target(outputs: new JsonArray("lox"))), null).Definition!.Hash();
        var record = Target(outputs: new JsonArray("lox"));
        record["caveRecord"] = new JsonObject { ["length"] = "update" };
        var published = Target(outputs: new JsonArray(Published(Export("lox", "model", "loch"), new JsonObject { ["to"] = "none" })));
        var own = Own(Target(outputs: new JsonArray("lox")));

        var hashes = new[] { record, published, own }.Select(t => PipelineFileRules.Check(Definition(t.DeepClone()), null).Definition!.Hash()).ToList();

        hashes.ShouldAllBe(h => h != before);
        hashes.Distinct().Count().ShouldBe(3);
        PipelineFileRules.Check(Definition(record), null).Definition!.Targets[0].CaveRecord.ShouldBe(new PipelineCaveRecord("update"));
    }
}
