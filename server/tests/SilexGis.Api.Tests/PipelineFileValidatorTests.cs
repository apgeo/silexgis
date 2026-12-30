// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Planning;

namespace SilexGis.Api.Tests;

/// <summary>
/// A pipeline file checked and resolved: the schema with the text rule, the template, and the checks
/// a schema cannot make, each problem with its code and where it is in the file.
/// </summary>
/// <remarks>Every file here is invented by the test.</remarks>
public sealed class PipelineFileValidatorTests
{
    private const string Example = """
        # yaml-language-server: $schema=https://gis.example.org/api/v1/pipelines/schema/therion-1.json
        version: 1
        kind: therion-project
        targets:
          - id: main
            thconfig: therion/example.thconfig
            scale: 250
            outputs:
              - lox
              - id: plan
                export: { type: map, format: pdf, projection: plan }

        """;

    private static PipelineFileResult Validate(string text)
    {
        var read = PipelineYamlReader.Read(Encoding.UTF8.GetBytes(text));
        read.Problem.ShouldBeNull(read.Problem?.Message);
        return PipelineFileValidator.Validate(read.Root!, read.Positions, read.PlainScalars);
    }

    private static PipelineProblem SingleProblem(string text, string code, int line, int column)
    {
        var result = Validate(text);
        result.Definition.ShouldBeNull();
        var problem = result.Problems.ShouldHaveSingleItem(string.Join("; ", result.Problems));
        problem.Code.ShouldBe(code, problem.Message);
        (problem.Line, problem.Column).ShouldBe((line, column), problem.Message);
        PipelineFailureSentences.Codes.ShouldContain(code);
        return problem;
    }

    [Fact]
    public void The_full_example_is_valid_and_resolves_to_what_it_says()
    {
        var result = Validate(Example);

        result.Problems.ShouldBeEmpty();
        var definition = result.Definition.ShouldNotBeNull();
        definition.Template.ShouldBeNull();
        var target = definition.Targets.ShouldHaveSingleItem();
        target.Id.ShouldBe("main");
        target.Thconfig.ShouldBe("therion/example.thconfig");
        target.Scale.ShouldBe(250);
        target.Outputs.ShouldBe([new PipelineOutput("lox", "lox"), new PipelineOutput("plan", "plan-pdf")]);
    }

    [Fact]
    public void The_shortest_example_resolves_through_the_default_template()
    {
        var result = Validate("version: 1\nkind: therion-project\ninputs: { thconfig: therion/example.thconfig }\n");

        result.Problems.ShouldBeEmpty();
        var definition = result.Definition.ShouldNotBeNull();
        definition.Template.ShouldBe("silexgis/default@1");
        definition.Targets.ShouldHaveSingleItem().ShouldBe(new PipelineTarget("main", "therion/example.thconfig", null, null));
    }

    [Fact]
    public void A_files_inputs_fill_the_default_template_whole()
    {
        var definition = Validate("version: 1\nkind: therion-project\nextends: silexgis/default@1\ninputs:\n  thconfig: a/b\n  scale: 750\n  outputs: [3d, lox]\n")
            .Definition.ShouldNotBeNull();

        var target = definition.Targets.ShouldHaveSingleItem();
        target.Scale.ShouldBe(750);

        // In the catalogue's order, not the file's.
        target.Outputs.ShouldBe([new PipelineOutput("lox", "lox"), new PipelineOutput("3d", "3d")]);
    }

    [Fact]
    public void A_files_targets_replace_the_templates_whole()
    {
        var definition = Validate("version: 1\nkind: therion-project\nextends: silexgis/default@1\ninputs: { thconfig: ignored/by/targets }\ntargets:\n  - id: own\n    thconfig: own.thconfig\n")
            .Definition.ShouldNotBeNull();

        definition.Template.ShouldBe("silexgis/default@1");
        definition.Targets.ShouldHaveSingleItem().ShouldBe(new PipelineTarget("own", "own.thconfig", null, null));
    }

    [Fact]
    public void The_projects_stored_definition_validates_and_resolves_to_one_target_main()
    {
        var stored = DefaultSettings.Document("x.thconfig", 500);

        var result = PipelineFileValidator.Validate(stored, null, null);

        result.Problems.ShouldBeEmpty();
        result.Definition.ShouldNotBeNull().Targets.ShouldHaveSingleItem().ShouldBe(new PipelineTarget("main", "x.thconfig", 500, null));
        PipelineFileValidator.Validate(DefaultSettings.Document("x.thconfig"), null, null)
            .Definition.ShouldNotBeNull().Targets[0].Scale.ShouldBeNull();
    }

    [Fact]
    public void A_file_and_the_stored_settings_that_say_the_same_thing_hash_alike()
    {
        var stored = PipelineFileValidator.Validate(DefaultSettings.Document("cave/thconfig", 500), null, null);
        var file = Validate("version: 1\nkind: therion-project\nextends: silexgis/default@1\ninputs:\n  scale: 500\n  thconfig: cave/thconfig\n");

        file.Definition!.Hash().ShouldBe(stored.Definition!.Hash());
    }

    [Fact]
    public void The_layout_comments_and_key_order_of_a_file_do_not_change_its_hash()
    {
        var other = "# invented\nkind: therion-project\nversion: 1\ntargets: [{outputs: [lox, {export: {projection: plan, type: map, format: pdf}, id: plan}], scale: 250, thconfig: therion/example.thconfig, id: main}]\n";

        Validate(other).Definition!.Hash().ShouldBe(Validate(Example).Definition!.Hash());
        Validate(Example.Replace("scale: 250", "scale: 251", StringComparison.Ordinal)).Definition!.Hash().ShouldNotBe(Validate(Example).Definition!.Hash());
    }

    [Fact]
    public void A_backslash_path_and_its_forward_slash_form_are_one_definition()
    {
        Validate("version: 1\nkind: therion-project\ninputs: { thconfig: 'a\\b' }\n").Definition!.Hash()
            .ShouldBe(Validate("version: 1\nkind: therion-project\ninputs: { thconfig: a/b }\n").Definition!.Hash());
    }

    // The text rule.
    [Fact]
    public void A_plain_scalar_where_text_is_wanted_is_the_text_it_was_written_as()
    {
        var definition = Validate("version: 1\nkind: therion-project\ntargets:\n  - id: true\n    thconfig: 2024\n    outputs:\n      - id: null\n        export: { type: model, format: loch }\n")
            .Definition.ShouldNotBeNull();

        var target = definition.Targets.ShouldHaveSingleItem();
        target.Id.ShouldBe("true");
        target.Thconfig.ShouldBe("2024");
        target.Outputs.ShouldNotBeNull().ShouldHaveSingleItem().Id.ShouldBe("null");
    }

    [Theory]
    [InlineData("1.50")]
    [InlineData("0x1f")]
    [InlineData("007")]
    [InlineData("1e3")]
    public void A_path_written_as_a_plain_number_is_the_text_as_written_and_not_the_number_it_reads_as(string written) =>
        Validate($"version: 1\nkind: therion-project\ntargets:\n  - id: main\n    thconfig: {written}\n").Definition!.Targets[0].Thconfig.ShouldBe(written);

    [Fact]
    public void A_template_input_written_plain_is_text_where_the_template_wants_text() =>
        Validate("version: 1\nkind: therion-project\ninputs: { thconfig: true }\n").Definition!.Targets[0].Thconfig.ShouldBe("true");

    [Fact]
    public void The_text_rule_never_goes_the_other_way_a_quoted_number_is_not_a_number() =>
        SingleProblem(Example.Replace("scale: 250", "scale: \"500\"", StringComparison.Ordinal), PipelineFile.Schema, 7, 12)
            .Pointer.ShouldBe("/targets/0/scale");

    [Fact]
    public void An_empty_value_where_text_is_wanted_is_empty_text_and_refused_as_too_short() =>
        SingleProblem("version: 1\nkind: therion-project\ntargets:\n  - id: main\n    thconfig:\n", PipelineFile.Schema, 5, 14)
            .Pointer.ShouldBe("/targets/0/thconfig");

    // The schema's errors.
    [Fact]
    public void An_unknown_key_is_refused_at_the_key()
    {
        var problem = SingleProblem(Example.Replace("    scale: 250\n", "    scael: 250\n", StringComparison.Ordinal), PipelineFile.Schema, 7, 5);

        problem.Pointer.ShouldBe("/targets/0/scael");
        problem.Message.ShouldContain("'scael'");
    }

    [Theory]
    [InlineData("we/ird: 1")]
    [InlineData("ti~lde: 1")]
    [InlineData("cheie_ăș: 1")]
    [InlineData("'with space': 1")]
    [InlineData("'%20': 1")]
    public void An_unknown_key_of_any_spelling_is_placed_at_its_key(string line) =>
        SingleProblem("version: 1\nkind: therion-project\ninputs: { thconfig: t }\n" + line + "\n", PipelineFile.Schema, 4, 1);

    [Fact]
    public void An_unknown_key_in_an_output_of_any_spelling_is_placed_at_its_key() =>
        SingleProblem(Example.Replace("id: plan", "id: plan\n        a/b~c: 1", StringComparison.Ordinal), PipelineFile.Schema, 11, 9);

    [Fact]
    public void One_unknown_key_beside_two_valid_outputs_of_both_forms_is_exactly_one_problem()
    {
        var result = Validate(Example.Replace("version: 1\n", "version: 1\nbogus: x\n", StringComparison.Ordinal));

        result.Problems.ShouldHaveSingleItem().Pointer.ShouldBe("/bogus");
    }

    [Fact]
    public void A_missing_required_key_is_reported_at_its_parent_by_name()
    {
        var problem = SingleProblem("version: 1\nkind: therion-project\ntargets:\n  - id: main\n    scale: 250\n", PipelineFile.Schema, 4, 5);

        problem.Pointer.ShouldBe("/targets/0");
        problem.Message.ShouldContain("'thconfig'");
    }

    [Fact]
    public void A_missing_version_is_a_schema_problem_at_the_root() =>
        SingleProblem("kind: therion-project\ninputs: { thconfig: t }\n", PipelineFile.Schema, 1, 1).Message.ShouldContain("'version'");

    [Fact]
    public void An_output_of_the_wrong_type_is_reported_once_by_the_branch_its_type_matches()
    {
        var result = Validate(Example.Replace("      - lox\n", "      - 5\n      - not-an-export\n      - { id: x }\n", StringComparison.Ordinal));

        result.Problems.Select(p => (p.Code, p.Pointer)).ShouldBe(
        [
            (PipelineFile.Schema, "/targets/0/outputs/0"),
            (PipelineFile.Schema, "/targets/0/outputs/1"),
            (PipelineFile.Schema, "/targets/0/outputs/2"),
        ]);
        result.Problems[2].Message.ShouldContain("'export'");
    }

    [Fact]
    public void A_value_out_of_its_range_is_a_schema_problem_at_the_value() =>
        SingleProblem(Example.Replace("scale: 250", "scale: 10", StringComparison.Ordinal), PipelineFile.Schema, 7, 12);

    // One grammar for every name the file gives, the one a plan holds its steps' targets to.
    [Theory]
    [InlineData("id: 1")]
    [InlineData("id: 2024-main")]
    [InlineData("id: main-")]
    [InlineData("id: a--b")]
    [InlineData("id: Main")]
    [InlineData("id: '-main'")]
    public void A_target_id_outside_the_name_grammar_is_refused_at_the_id(string line) =>
        SingleProblem(Example.Replace("id: main", line, StringComparison.Ordinal), PipelineFile.Schema, 5, 9).Pointer.ShouldBe("/targets/0/id");

    [Fact]
    public void An_output_id_outside_the_name_grammar_is_refused_at_the_id() =>
        SingleProblem(Example.Replace("id: plan", "id: 2d-plan", StringComparison.Ordinal), PipelineFile.Schema, 10, 13).Pointer.ShouldBe("/targets/0/outputs/1/id");

    public static TheoryData<string, string, int, int> IdsEndingInALineFeed() => new()
    {
        { "a quoted target id", Example.Replace("id: main", "id: \"main\\n\"", StringComparison.Ordinal), 5, 9 },
        { "a block scalar target id", Example.Replace("  - id: main\n", "  - id: |\n      main\n", StringComparison.Ordinal), 5, 9 },
        { "a 40-letter target id and a line feed", Example.Replace("id: main", $"id: \"{new string('a', 40)}\\n\"", StringComparison.Ordinal), 5, 9 },
        { "a 40-letter output id and a line feed", Example.Replace("id: plan", $"id: \"{new string('p', 40)}\\n\"", StringComparison.Ordinal), 10, 13 },
    };

    // In .NET a pattern's '$' also matches before a final line feed: every one of these passed the
    // schema once, and two of them overflowed a 40-character column after the plan was made.
    [Theory]
    [MemberData(nameof(IdsEndingInALineFeed))]
    public void An_id_that_ends_in_a_line_feed_is_refused_at_the_id_before_anything_is_planned(string name, string text, int line, int column)
    {
        var result = Validate(text);

        result.Definition.ShouldBeNull(name);
        result.Problems.ShouldNotBeEmpty(name);
        result.Problems.ShouldAllBe(p => p.Code == PipelineFile.Schema && p.Line == line && p.Column == column, name);
    }

    [Fact]
    public void An_id_of_the_wrong_form_is_a_schema_problem_that_does_not_quote_it()
    {
        var problem = SingleProblem(Example.Replace("id: main", "id: Main_Secret", StringComparison.Ordinal), PipelineFile.Schema, 5, 9);

        problem.Message.ShouldNotContain("Secret");
    }

    [Fact]
    public void Problems_come_in_file_order_and_at_most_fifty()
    {
        var text = new StringBuilder("version: 1\nkind: therion-project\ninputs: { thconfig: t }\n");
        for (var i = 0; i < 60; i++)
        {
            text.Append("unknown").Append(i).Append(": 1\n");
        }

        var problems = Validate(text.ToString()).Problems;
        problems.Count.ShouldBe(50);
        problems.Select(p => p.Line!.Value).ShouldBeInOrder();
        problems[0].Line.ShouldBe(4);
    }

    // Found in another order than the file's: the schema's properties are checked before its
    // unknown keys, so the target's scale on line 7 is found before the unknown key on line 2.
    [Fact]
    public void Problems_found_out_of_file_order_are_answered_in_file_order()
    {
        var result = Validate("version: 1\nbogus: 1\nkind: therion-project\ntargets:\n  - id: main\n    thconfig: t\n    scale: 10\n");

        result.Problems.Select(p => (p.Pointer, p.Line, p.Column)).ShouldBe([("/bogus", 2, 1), ("/targets/0/scale", 7, 12)]);
    }

    // Version and kind.
    [Theory]
    [InlineData("version: 2\n")]
    [InlineData("version: '1'\n")]
    [InlineData("version: 1.5\n")]
    [InlineData("version: [1]\n")]
    public void Any_version_but_the_integer_one_is_unsupported_and_stops_validation(string version)
    {
        var problem = SingleProblem(version + "kind: x\nunknown: 1\n", PipelineFile.VersionUnsupported, 1, 10);

        problem.Message.ShouldContain("1");
    }

    [Fact]
    public void Version_one_written_as_a_float_is_version_one() =>
        Validate("version: 1.0\nkind: therion-project\ninputs: { thconfig: t }\n").Problems.ShouldBeEmpty();

    [Fact]
    public void Another_kind_is_unsupported_and_stops_validation() =>
        SingleProblem("version: 1\nkind: survex-project\nunknown: 1\n", PipelineFile.KindUnsupported, 2, 7);

    // Keys of the design that this version does not have.
    [Fact]
    public void The_designs_example_is_told_which_of_its_keys_this_version_does_not_have()
    {
        const string design = """
            version: 1
            kind: therion-project
            targets:
              - id: main
                thconfig: therion/example.thconfig
                needs: []
                outputs:
                  - id: model
                    export: { type: model, format: loch, encoding: utf-8 }
                    publish: { to: survey-model, visibility: members }
            checks:
              - loops
            after-publish:
              - notify
            """;

        var result = Validate(design);

        result.Definition.ShouldBeNull();
        result.Problems.Select(p => (p.Code, p.Line, p.Column)).ShouldBe(
        [
            (PipelineFile.FeatureUnsupported, 6, 5),
            (PipelineFile.FeatureUnsupported, 9, 46),
            (PipelineFile.FeatureUnsupported, 10, 38),
            // A check names one of the catalogue and its limits; a bare word is not one.
            (PipelineFile.Schema, 12, 5),

            // A step after a publication is in this version; a bare word is not one.
            (PipelineFile.Schema, 14, 5),
        ]);
    }

    private static string WithChecks(string checks) => Example + "checks:\n" + checks;

    [Fact]
    public void Checks_name_what_they_look_at_and_the_most_there_may_be()
    {
        var result = Validate(WithChecks("""
              - uses: quality.therion-log
                with: { fail-on: { errors: 0, loop-closure: 2.5 }, warn-on: { warnings: 0 } }
              - uses: quality.survey-model
                target: main
                with: { warn-on: { longest-leg: 60 } }

            """));

        result.Problems.ShouldBeEmpty();
        var checks = result.Definition!.Checks.ShouldNotBeNull();
        checks.Select(c => (c.Uses, c.Target)).ShouldBe([("quality.therion-log", null), ("quality.survey-model", "main")]);
        checks[0].FailOn!.OrderBy(l => l.Key, StringComparer.Ordinal).ShouldBe([new("errors", 0), new("loop-closure", 2.5)]);
        checks[0].WarnOn!.ShouldHaveSingleItem().ShouldBe(new KeyValuePair<string, double>("warnings", 0));
        checks[1].FailOn.ShouldBeNull();
    }

    [Fact]
    public void A_file_without_checks_hashes_as_it_did_before_there_were_any()
    {
        var without = Validate(Example).Definition!;
        without.Checks.ShouldBeNull();
        System.Text.Json.JsonSerializer.Serialize(without, System.Text.Json.JsonSerializerOptions.Web).ShouldNotContain("checks");
        Validate(WithChecks("  - uses: quality.therion-log\n    with: { fail-on: { errors: 0 } }\n")).Definition!.Hash().ShouldNotBe(without.Hash());
    }

    public static TheoryData<string, string, string, string> WrongChecks() => new()
    {
        { "a check of no catalogue", "  - uses: quality.nothing\n    with: { fail-on: { errors: 0 } }\n", PipelineFile.CheckUnknown, "/checks/0/uses" },
        { "a name every object has", "  - uses: constructor\n    with: { fail-on: { errors: 0 } }\n", PipelineFile.CheckUnknown, "/checks/0/uses" },
        { "another name every object has", "  - uses: __proto__\n    with: { fail-on: { errors: 0 } }\n", PipelineFile.CheckUnknown, "/checks/0/uses" },
        { "a check of a later version", "  - uses: quality.survey-report\n    with: { fail-on: { errors: 0 } }\n", PipelineFile.FeatureUnsupported, "/checks/0/uses" },
        { "a target the file does not have", "  - uses: quality.therion-log\n    target: other\n    with: { fail-on: { errors: 0 } }\n", PipelineFile.TargetUnknown, "/checks/0/target" },
        { "a path for a target", "  - uses: quality.therion-log\n    target: ../../etc\n    with: { fail-on: { errors: 0 } }\n", PipelineFile.Schema, "/checks/0/target" },
        { "the same check twice", "  - uses: quality.therion-log\n    with: { fail-on: { errors: 0 } }\n  - uses: quality.therion-log\n    with: { warn-on: { warnings: 0 } }\n", PipelineFile.CheckTwice, "/checks/1" },
        { "a kind the check does not count", "  - uses: quality.therion-log\n    with: { fail-on: { longest-leg: 5 } }\n", PipelineFile.Schema, "/checks/0/with/fail-on/longest-leg" },
        { "a kind named like an object's own", "  - uses: quality.therion-log\n    with: { fail-on: { hasOwnProperty: 5 } }\n", PipelineFile.Schema, "/checks/0/with/fail-on/hasOwnProperty" },
        { "a limit below nothing", "  - uses: quality.therion-log\n    with: { fail-on: { errors: -1 } }\n", PipelineFile.Schema, "/checks/0/with/fail-on/errors" },
        { "a limit that is no number", "  - uses: quality.therion-log\n    with: { fail-on: { errors: many } }\n", PipelineFile.Schema, "/checks/0/with/fail-on/errors" },
    };

    [Theory]
    [MemberData(nameof(WrongChecks))]
    public void A_wrong_check_is_refused_once_with_its_code_at_its_place(string what, string checks, string code, string pointer)
    {
        var result = Validate(WithChecks(checks));

        result.Definition.ShouldBeNull(what);
        result.Problems.Select(p => (p.Code, p.Pointer)).ShouldBe([(code, pointer)], what);
        PipelineFailureSentences.Codes.ShouldContain(code);
    }

    [Theory]
    [InlineData("  - uses: quality.therion-log\n")]
    [InlineData("  - uses: quality.therion-log\n    with: {}\n")]
    [InlineData("  - uses: quality.therion-log\n    with: { fail-on: {} }\n")]
    [InlineData("  - uses: quality.therion-log\n    fail-on: { errors: 0 }\n")]
    [InlineData("  - with: { fail-on: { errors: 0 } }\n")]
    [InlineData("  - {}\n")]
    [InlineData("  - [[[[[[]]]]]]\n")]
    public void A_check_that_says_nothing_is_refused_by_the_schema(string checks)
    {
        var result = Validate(WithChecks(checks));

        result.Definition.ShouldBeNull();
        result.Problems.ShouldNotBeEmpty();
        result.Problems.ShouldAllBe(p => p.Code == PipelineFile.Schema && p.Pointer!.StartsWith("/checks/0"));
    }

    [Fact]
    public void A_long_list_of_checks_is_refused_and_answered_in_a_bounded_list()
    {
        var many = string.Concat(Enumerable.Range(0, 60).Select(i => $"  - uses: x{i}\n    with: {{ fail-on: {{ errors: 0 }} }}\n"));

        var problems = Validate(WithChecks(many)).Problems;

        problems.Count.ShouldBeInRange(1, 50);
    }

    private const string TwoTargets = """
        version: 1
        kind: therion-project
        targets:
          - { id: main, thconfig: a.thconfig, outputs: [lox, 3d] }
          - { id: side, thconfig: b.thconfig }

        """;

    [Fact]
    public void Steps_are_put_in_an_order_they_can_run_in_and_taking_a_steps_file_is_needing_it()
    {
        var result = Validate(TwoTargets + """
            steps:
              - { id: all, uses: files.bundle, target: main, with: { outputs: [3d], steps: [loops] } }
              - { id: loops, uses: survey.loops, target: main }
              - { id: other, uses: files.bundle, target: side, needs: [all], with: { outputs: [lox] } }
            """);

        result.Problems.ShouldBeEmpty();
        var steps = result.Definition!.Steps.ShouldNotBeNull();
        steps.Select(s => s.Id).ShouldBe(["loops", "all", "other"]);
        steps[1].Needs.ShouldBe(["loops"]);
        steps[1].Outputs.ShouldBe(["3d"]);
        steps[2].Target.ShouldBe("side");
    }

    [Fact]
    public void A_step_of_a_file_with_one_target_need_not_name_it()
    {
        Validate(Example + "steps: [ { id: loops, uses: survey.loops } ]\n").Definition!.Steps!.ShouldHaveSingleItem().Target.ShouldBe("main");
    }

    public static TheoryData<string, string, string, string> WrongSteps() => new()
    {
        { "a step of no catalogue", "[ { id: a, uses: files.nothing, target: main } ]", PipelineFile.StepUnknown, "/steps/0/uses" },
        { "a name every object has", "[ { id: a, uses: constructor, target: main } ]", PipelineFile.StepUnknown, "/steps/0/uses" },
        { "another name every object has", "[ { id: a, uses: __proto__, target: main } ]", PipelineFile.StepUnknown, "/steps/0/uses" },
        { "a path for a step", "[ { id: a, uses: ../../bin/sh, target: main } ]", PipelineFile.StepUnknown, "/steps/0/uses" },
        { "commands in no image", "[ { id: a, uses: run.shell, target: main, with: { script: 'true' } } ]", PipelineFile.Schema, "/steps/0/with" },
        { "commands in an image's address", "[ { id: a, uses: run.shell, target: main, with: { image: 'evil.example/x:latest', script: 'true' } } ]", PipelineFile.Schema, "/steps/0/with/image" },
        { "commands that ask for the network", "[ { id: a, uses: run.shell, target: main, with: { image: tools, script: 'true', network: egress } } ]", PipelineFile.Schema, "/steps/0/with/network" },
        { "commands that ask for a secret", "[ { id: a, uses: run.shell, target: main, with: { image: tools, script: 'true', secrets: [token] } } ]", PipelineFile.Schema, "/steps/0/with/secrets" },
        { "commands without end", "[ { id: a, uses: run.shell, target: main, with: { image: tools, script: 'true', seconds: 999999 } } ]", PipelineFile.Schema, "/steps/0/with/seconds" },
        { "a step that takes commands' settings", "[ { id: a, uses: files.bundle, target: main, with: { script: 'true' } } ]", PipelineFile.Schema, "/steps/0/with/script" },
        { "an id that climbs out", "[ { id: ../../a, uses: survey.loops, target: main } ]", PipelineFile.Schema, "/steps/0/id" },
        { "no target among several", "[ { id: a, uses: survey.loops } ]", PipelineFile.StepTargetNeeded, "/steps/0" },
        { "a target the file does not have", "[ { id: a, uses: survey.loops, target: other } ]", PipelineFile.TargetUnknown, "/steps/0/target" },
        { "one id twice", "[ { id: a, uses: survey.loops, target: main }, { id: a, uses: survey.loops, target: side } ]", PipelineFile.IdDuplicate, "/steps/1/id" },
        { "an outputs name", "[ { id: lox, uses: survey.loops, target: main } ]", PipelineFile.IdDuplicate, "/steps/0/id" },
        { "an output its target does not make", "[ { id: a, uses: files.bundle, target: main, with: { outputs: [plan-pdf] } } ]", PipelineFile.StepOutputUnknown, "/steps/0/with/outputs/0" },
        { "an output that climbs out", "[ { id: a, uses: files.bundle, target: main, with: { outputs: [../../etc/passwd] } } ]", PipelineFile.Schema, "/steps/0/with/outputs/0" },
        { "a step that is not there", "[ { id: a, uses: survey.loops, target: main, needs: [b] } ]", PipelineFile.NeedsUnknown, "/steps/0" },
        { "a step that needs itself", "[ { id: a, uses: survey.loops, target: main, needs: [a] } ]", PipelineFile.NeedsCycle, "/steps/0" },
        { "a circle through the files taken", "[ { id: a, uses: files.bundle, target: main, with: { steps: [b] } }, { id: b, uses: survey.loops, target: main, needs: [a] } ]", PipelineFile.NeedsCycle, "/steps/0" },
    };

    [Theory]
    [MemberData(nameof(WrongSteps))]
    public void A_wrong_step_is_refused_once_with_its_code_at_its_place(string what, string steps, string code, string pointer)
    {
        var result = Validate(TwoTargets + "steps: " + steps + "\n");

        result.Definition.ShouldBeNull(what);
        result.Problems.Select(p => (p.Code, p.Pointer)).ShouldBe([(code, pointer)], what);
        PipelineFailureSentences.Codes.ShouldContain(code);
    }

    [Fact]
    public void More_steps_than_a_file_may_have_are_refused_once_however_many_they_are()
    {
        static string Steps(int count) =>
            TwoTargets + "steps:\n" + string.Concat(Enumerable.Range(0, count).Select(i => $"  - {{ id: s{i}, uses: survey.loops, target: main }}\n"));

        Validate(Steps(PipelineYamlReader.MaxItems)).Problems.Select(p => p.Code).ShouldBe([PipelineFile.StepsTooMany]);

        // A list longer than any the format has is given up on while it is read.
        PipelineYamlReader.Read(Encoding.UTF8.GetBytes(Steps(300))).Problem.ShouldNotBeNull().Code.ShouldBe(PipelineFile.TooLarge);
    }

    [Fact]
    public void A_long_list_of_needs_is_refused_and_answered_in_a_bounded_list()
    {
        static string Names(int count) => string.Join(", ", Enumerable.Range(0, count).Select(i => $"n{i}"));
        static string[] Files(int needs) =>
        [
            TwoTargets + $"steps: [ {{ id: a, uses: survey.loops, target: main, needs: [{Names(needs)}] }} ]\n",
            TwoTargets + $"stages: [ {{ id: a, needs: [{Names(needs)}] }} ]\n",
        ];

        foreach (var file in Files(PipelineYamlReader.MaxItems))
        {
            Validate(file).Problems.Count.ShouldBeInRange(1, 50);
        }

        foreach (var file in Files(5000))
        {
            PipelineYamlReader.Read(Encoding.UTF8.GetBytes(file)).Problem.ShouldNotBeNull().Code.ShouldBe(PipelineFile.TooLarge);
        }
    }

    [Fact]
    public void Stages_say_who_may_move_a_release_there_and_what_it_must_have_passed()
    {
        var result = Validate(TwoTargets + """
            stages:
              - { id: drawn, title: Drawn, who: build, checks: any }
              - { id: reviewed, needs: [drawn] }
              - { id: live, needs: [reviewed] }
            """);

        result.Problems.ShouldBeEmpty();
        var stages = result.Definition!.Stages.ShouldNotBeNull();
        stages.Select(s => (s.Id, s.Title, s.Who, s.Checks)).ShouldBe(
            [("drawn", "Drawn", "build", "any"), ("reviewed", null, "publish", "passed"), ("live", null, "publish", "any")]);
        stages[2].Needs.ShouldBe(["reviewed"]);
    }

    public static TheoryData<string, string, string, string> WrongStages() => new()
    {
        { "the name of the newest release", "[ { id: preview } ]", PipelineFile.StageReserved, "/stages/0/id" },
        { "a title for what is published", "[ { id: live, title: Shown } ]", PipelineFile.StageReserved, "/stages/0/id" },
        { "who may publish", "[ { id: live, who: build } ]", PipelineFile.StageReserved, "/stages/0/id" },
        { "one id twice", "[ { id: a }, { id: a } ]", PipelineFile.IdDuplicate, "/stages/1/id" },
        { "a stage that is not there", "[ { id: a, needs: [constructor] } ]", PipelineFile.NeedsUnknown, "/stages/0" },
        { "a circle", "[ { id: a, needs: [b] }, { id: b, needs: [a] } ]", PipelineFile.NeedsCycle, "/stages/0" },
        { "a circle through what is published", "[ { id: a, needs: [live] }, { id: live, needs: [a] } ]", PipelineFile.NeedsCycle, "/stages/0" },
        { "somebody else", "[ { id: a, who: everybody } ]", PipelineFile.Schema, "/stages/0/who" },
        { "an id that climbs out", "[ { id: ../../a } ]", PipelineFile.Schema, "/stages/0/id" },
        { "a name every object has as a member", "[ { id: a, __proto__: 1 } ]", PipelineFile.Schema, "/stages/0/__proto__" },
    };

    [Theory]
    [MemberData(nameof(WrongStages))]
    public void A_wrong_stage_is_refused_once_with_its_code_at_its_place(string what, string stages, string code, string pointer)
    {
        var result = Validate(TwoTargets + "stages: " + stages + "\n");

        result.Definition.ShouldBeNull(what);
        result.Problems.Select(p => (p.Code, p.Pointer)).ShouldBe([(code, pointer)], what);
        PipelineFailureSentences.Codes.ShouldContain(code);
    }

    [Theory]
    [InlineData("steps")]
    [InlineData("stages")]
    [InlineData("checks")]
    public void A_section_nested_as_deep_as_the_reader_lets_it_is_refused_by_the_schema(string section)
    {
        var deep = new string('[', PipelineYamlReader.MaxDepth - 2) + new string(']', PipelineYamlReader.MaxDepth - 2);

        var problems = Validate(TwoTargets + $"{section}: {deep}\n").Problems;

        problems.ShouldNotBeEmpty();
        problems.ShouldAllBe(p => p.Code == PipelineFile.Schema);
    }

    private const string Scan = "0193f0c2-1111-7222-8333-444455556666";

    [Fact]
    public void Scans_are_read_in_the_files_order_and_take_the_only_target_when_none_is_said()
    {
        var result = Validate(Example + $"scans:\n  - id: old\n    scan: {Scan.ToUpperInvariant()}\n    warn-over: 1\n  - {{ id: entrance, scan: 0193f0c2-1111-7222-8333-444455556667, target: main }}\n");

        result.Problems.ShouldBeEmpty();
        result.Definition!.Scans.ShouldBe(
        [
            new PipelineScan("old", Guid.Parse(Scan), "main", 1),
            new PipelineScan("entrance", Guid.Parse("0193f0c2-1111-7222-8333-444455556667"), "main", null),
        ]);
    }

    [Theory]
    [InlineData("scans: []\n")]
    [InlineData("scans:\n  - { id: old, scan: 0193f0c2-1111-7222-8333-444455556666, warn-over: 0.5 }\n")]
    public void Naming_scans_leaves_the_definition_with_the_hash_it_had(string extra) =>
        Validate(Example + extra).Definition!.Hash().ShouldBe(Validate(Example).Definition!.Hash());

    /// <summary>Lines 13 on: the first scan is on 13 to 15, the second begins on line 16.</summary>
    [Theory]
    [InlineData("  - id: old\n    scan: main-passage\n", PipelineFile.ScanId, 14, 11)]
    [InlineData("  - id: old\n    scan: 2024\n", PipelineFile.ScanId, 14, 11)]
    [InlineData("  - id: old\n    scan: {0193f0c2-1111-7222-8333-444455556666}\n", PipelineFile.Schema, 14, 11)]
    [InlineData("  - id: old\n", PipelineFile.Schema, 13, 5)]
    [InlineData("  - id: Old Scan\n    scan: 0193f0c2-1111-7222-8333-444455556666\n", PipelineFile.Schema, 13, 9)]
    [InlineData("  - id: old\n    scan: 0193f0c2-1111-7222-8333-444455556666\n    target: other\n", PipelineFile.TargetUnknown, 15, 13)]
    [InlineData("  - id: old\n    scan: 0193f0c2-1111-7222-8333-444455556666\n    warn-over: 0.01\n", PipelineFile.Schema, 15, 16)]
    [InlineData("  - id: old\n    scan: 0193f0c2-1111-7222-8333-444455556666\n    warn-over: 6\n", PipelineFile.Schema, 15, 16)]
    [InlineData("  - id: old\n    scan: 0193f0c2-1111-7222-8333-444455556666\n    warn-over: far\n", PipelineFile.Schema, 15, 16)]
    [InlineData("  - id: old\n    scan: 0193f0c2-1111-7222-8333-444455556666\n    file: old.laz\n", PipelineFile.Schema, 15, 5)]
    [InlineData("  - id: old\n    scan: 0193f0c2-1111-7222-8333-444455556666\n    target: main\n  - id: old\n    scan: 0193f0c2-1111-7222-8333-444455556667\n", PipelineFile.ScanTwice, 16, 9)]
    [InlineData("  - id: old\n    scan: 0193f0c2-1111-7222-8333-444455556666\n    target: main\n  - id: new\n    scan: 0193f0c2-1111-7222-8333-444455556666\n", PipelineFile.ScanTwice, 17, 11)]
    public void A_scan_named_wrongly_is_refused_where_it_stands(string scans, string code, int line, int column) =>
        SingleProblem(Example + "scans:\n" + scans, code, line, column);

    /// <summary>Rock further from a station than the comparison looks is no rock of it, so no distance is ever over that.</summary>
    [Fact]
    public void A_distance_no_figure_can_be_over_is_refused_with_the_greatest_there_is()
    {
        PipelineScan.MostWarnOverM.ShouldBe(SilexGis.Domain.Scans.ScanComparison.ReachM);
        var limits = JsonNode.Parse(PipelineSchemas.TherionProjectV1)!["$defs"]!["scan"]!["properties"]!["warn-over"]!;
        limits["maximum"]!.GetValue<double>().ShouldBe(PipelineScan.MostWarnOverM);
        limits["minimum"]!.GetValue<double>().ShouldBe(PipelineScan.LeastWarnOverM);

        string Over(string metres) => Example + $"scans:\n  - {{ id: old, scan: {Scan}, warn-over: {metres} }}\n";
        Validate(Over("5")).Definition!.Scans.ShouldHaveSingleItem().WarnOver.ShouldBe(5);
        Validate(Over("5.1")).Problems.ShouldHaveSingleItem().Message.ShouldContain("from 0.05 to 5");
    }

    [Fact]
    public void Of_several_targets_a_scan_says_whose_it_is()
    {
        var two = Example + "  - id: second\n    thconfig: other.thconfig\n";
        SingleProblem(two + $"scans:\n  - id: old\n    scan: {Scan}\n", PipelineFile.ScanTargetNeeded, 15, 5);

        // One scan may show the passages of two targets.
        Validate(two + $"scans:\n  - {{ id: old, scan: {Scan}, target: main }}\n  - {{ id: low, scan: {Scan}, target: second }}\n")
            .Definition!.Scans.Select(s => s.Target).ShouldBe(["main", "second"]);
    }

    [Fact]
    public void A_ninth_scan_is_refused_at_itself()
    {
        string Named(int count) => Example + "scans:\n" + string.Concat(
            Enumerable.Range(0, count).Select(i => $"  - {{ id: s{i}, scan: 0193f0c2-1111-7222-8333-44445555666{i} }}\n"));

        Validate(Named(8)).Definition!.Scans.Count.ShouldBe(8);
        SingleProblem(Named(9), PipelineFile.ScansTooMany, 21, 5);
    }

    [Fact]
    public void Scans_written_back_out_as_a_file_read_as_they_were()
    {
        var first = Validate(Example + $"scans:\n  - {{ id: old, scan: {Scan}, target: main, warn-over: 0.5 }}\n");

        var text = PipelineFileWriter.Write(first.Document!);

        text.ShouldContain($"scans:\n  - id: \"old\"\n    scan: \"{Scan}\"\n    target: \"main\"\n    warn-over: 0.5\n");
        Validate(text).Definition!.Scans.ShouldBe(first.Definition!.Scans);
    }

    [Fact]
    public void A_targets_from_thconfig_key_is_not_in_this_version() =>
        SingleProblem(Example.Replace("    scale: 250\n", "    from-thconfig: true\n", StringComparison.Ordinal), PipelineFile.FeatureUnsupported, 7, 5);

    [Fact]
    public void A_second_target_is_built_beside_the_first()
    {
        var result = Validate(Example + "  - id: second\n    thconfig: other.thconfig\n");

        result.Problems.ShouldBeEmpty();
        result.Definition!.Targets.Select(t => t.Id).ShouldBe(["main", "second"]);
    }

    private static PipelineFileResult Validate(string text, PipelineFileLimits limits)
    {
        var read = PipelineYamlReader.Read(Encoding.UTF8.GetBytes(text));
        read.Problem.ShouldBeNull(read.Problem?.Message);
        return PipelineFileValidator.Validate(read.Root!, read.Positions, read.PlainScalars, TemplateCatalogue.BuiltInOnly, limits);
    }

    private static string Targets(int count) =>
        "version: 1\nkind: therion-project\ntargets:\n"
        + string.Concat(Enumerable.Range(0, count).Select(i => $"  - id: t{i}\n    thconfig: part{i}/main.thconfig\n"));

    [Fact]
    public void A_target_past_the_most_a_server_builds_is_refused_at_the_first_too_many()
    {
        Validate(Targets(3), PipelineFileLimits.ForServer(3)).Problems.ShouldBeEmpty();

        var problem = Validate(Targets(4), PipelineFileLimits.ForServer(3)).Problems.ShouldHaveSingleItem();
        (problem.Code, problem.Pointer, problem.Line, problem.Column).ShouldBe((PipelineFile.TargetsTooMany, "/targets/3", 10, 5));

        // Past sixteen, no server builds it: the schema refuses it under the same code.
        var past = Validate(Targets(17), PipelineFileLimits.Widest).Problems.ShouldHaveSingleItem();
        (past.Code, past.Pointer).ShouldBe((PipelineFile.TargetsTooMany, "/targets/16"));
        PipelineFailureSentences.Codes.ShouldContain(PipelineFile.TargetsTooMany);
    }

    private const string OwnExports = """
        version: 1
        kind: therion-project
        targets:
          - id: main
            thconfig: cave/main.thconfig
            ownExports: true
            caveRecord: { length: update }
            outputs:
              - lox
              - id: plan
                export: { type: map, format: pdf, projection: plan }
                publish: { to: document, title: Plan, overlay: { kind: map-sheet } }
              - id: outline
                from-thconfig: cave/outline.kml
                publish: { to: vector-layer }

        """;

    [Fact]
    public void A_file_that_keeps_its_own_exports_takes_one_and_lays_the_plan_on_the_map_resolves_to_what_it_says()
    {
        var result = Validate(OwnExports);

        result.Problems.ShouldBeEmpty();
        var target = result.Definition.ShouldNotBeNull().Targets.ShouldHaveSingleItem();
        target.OwnExports.ShouldBeTrue();
        target.CaveRecord.ShouldBe(new PipelineCaveRecord("update"));
        target.Outputs!.Select(o => (o.Id, o.Export, o.FromThconfig, o.Publish?.To)).ShouldBe([
            ("lox", "lox", null, null),
            ("plan", "plan-pdf", null, "document"),
            ("outline", null, "cave/outline.kml", "vector-layer"),
        ]);
        target.Outputs![1].Publish!.Overlay.ShouldBe(new PipelineOverlay("map-sheet"));
    }

    [Fact]
    public void A_map_sheet_placed_by_the_surveys_extent_is_refused_by_name_at_its_placement() =>
        Validate(OwnExports.Replace("{ kind: map-sheet }", "{ kind: map-sheet, placement: bbox }", StringComparison.Ordinal), PipelineFileLimits.Widest)
            .Problems.Select(p => (p.Code, p.Line, p.Column)).ShouldBe([(PipelineFile.PlacementUnsupported, 12, 86)]);

    [Fact]
    public void A_taken_file_of_a_target_that_does_not_keep_its_own_exports_is_refused_at_its_path() =>
        SingleProblem(OwnExports.Replace("    ownExports: true\n", "", StringComparison.Ordinal), PipelineFile.OwnExportsRequired, 13, 24);

    [Fact]
    public void A_table_of_the_survey_is_not_a_vector_layer() =>
        SingleProblem(
            OwnExports.Replace("from-thconfig: cave/outline.kml", "export: { type: database, format: csv }", StringComparison.Ordinal),
            PipelineFile.PublishMismatch,
            15,
            24);

    // A target whose export of the survey's database is read as its data; line 11 is the publish line.
    private const string DataFile = """
        version: 1
        kind: therion-project
        targets:
          - id: main
            thconfig: cave/main.thconfig
            ownExports: true
            outputs:
              - lox
              - id: db
                export: { type: database, format: sql }
                publish: { to: data }

        """;

    [Fact]
    public void The_catalogues_sql_export_is_read_as_data_and_every_kind_is_reviewed_when_the_file_does_not_say()
    {
        var result = Validate(DataFile);

        result.Problems.ShouldBeEmpty();
        var output = result.Definition.ShouldNotBeNull().Targets.ShouldHaveSingleItem().Outputs![1];
        output.Publish!.To.ShouldBe("data");
        output.Publish.Bind.ShouldBeNull();
        PublishDefaults.Resolved(output.Publish).Bind.ShouldBe(PipelineDataBind.All);
    }

    [Fact]
    public void A_taken_sql_file_is_read_as_data_with_the_kinds_the_file_names()
    {
        var result = Validate(DataFile.Replace(
            "export: { type: database, format: sql }\n        publish: { to: data }",
            "from-thconfig: cave/out.sql\n        publish: { to: data, bind: { persons: review, sessions: off } }",
            StringComparison.Ordinal));

        result.Problems.ShouldBeEmpty();
        var publish = PublishDefaults.Resolved(result.Definition!.Targets[0].Outputs![1].Publish!);
        publish.Bind.ShouldBe(new PipelineDataBind("review", "off", "review", "review"));
        publish.Bind!.Kinds().ShouldBe(["persons", "entrances", "leads"]);
        PublishDefaults.IsData(publish).ShouldBeTrue();
        PublishDefaults.IsAction(publish).ShouldBeFalse();
    }

    [Theory]
    [InlineData("export: { type: map, format: pdf, projection: plan }")]
    [InlineData("export: { type: database, format: csv }")]
    [InlineData("from-thconfig: cave/out.csv")]
    public void Only_an_sql_export_is_read_as_data(string output) =>
        SingleProblem(
            DataFile.Replace("export: { type: database, format: sql }", output, StringComparison.Ordinal),
            PipelineFile.PublishMismatch,
            11,
            24);

    [Fact]
    public void Bind_on_an_output_that_is_not_read_as_data_is_refused() =>
        SingleProblem(OwnExports.Replace("{ to: vector-layer }", "{ to: vector-layer, bind: { persons: review } }", StringComparison.Ordinal), PipelineFile.PublishMismatch, 15, 24);

    [Theory]
    [InlineData("on")]
    [InlineData("propose")]
    public void Binding_without_review_is_refused_with_its_own_sentence(string mode)
    {
        var problem = SingleProblem(
            DataFile.Replace("{ to: data }", "{ to: data, bind: { leads: " + mode + " } }", StringComparison.Ordinal),
            PipelineFile.FeatureUnsupported,
            11,
            45);
        problem.Message.ShouldContain("Binding without review is not in this version");
    }

    [Fact]
    public void Binding_surveys_is_refused_with_its_own_sentence()
    {
        var problem = SingleProblem(
            DataFile.Replace("{ to: data }", "{ to: data, bind: { surveys: review } }", StringComparison.Ordinal),
            PipelineFile.FeatureUnsupported,
            11,
            38);
        problem.Message.ShouldContain("Binding surveys is not in this version");
    }

    [Fact]
    public void A_bind_mode_that_is_not_one_of_its_two_is_a_schema_problem() =>
        Validate(DataFile.Replace("{ to: data }", "{ to: data, bind: { persons: sometimes } }", StringComparison.Ordinal))
            .Problems.Select(p => p.Code).ShouldBe([PipelineFile.Schema]);

    [Fact]
    public void Two_outputs_of_one_target_read_as_data_are_refused_at_the_second()
    {
        var problem = SingleProblem(
            DataFile + "      - id: again\n        from-thconfig: cave/again.sql\n        publish: { to: data }\n",
            PipelineFile.DataTwice,
            14,
            24);
        PipelineFailureSentences.Codes.ShouldContain(problem.Code);
    }

    [Fact]
    public void A_definition_that_reads_no_data_writes_no_bind_into_its_hash() =>
        JsonSerializer.Serialize(Validate(OwnExports).Definition, new JsonSerializerOptions(JsonSerializerDefaults.Web)).ShouldNotContain("\"bind\"");

    [Fact]
    public void A_wrong_key_in_a_taken_output_is_one_problem_at_the_key_by_the_branch_its_keys_name() =>
        SingleProblem(OwnExports.Replace("publish: { to: vector-layer }", "colour: red", StringComparison.Ordinal), PipelineFile.Schema, 15, 9);

    [Fact]
    public void The_second_default_puts_a_problem_with_a_taken_file_at_the_input_that_named_it()
    {
        var problem = SingleProblem(
            "version: 1\nkind: therion-project\nextends: silexgis/default@2\ninputs:\n  thconfig: cave/main.thconfig\n  take:\n    - { id: outline, path: cave/outline.dxf }\n",
            PipelineFile.TakeExtension,
            7,
            7);

        problem.Pointer.ShouldBe("/inputs/take/0");
    }

    [Fact]
    public void The_second_default_with_a_taken_kml_as_a_layer_and_the_plan_on_the_map_is_valid()
    {
        var result = Validate(
            "version: 1\nkind: therion-project\nextends: silexgis/default@2\ninputs:\n  thconfig: cave/main.thconfig\n  mapSheet: manual\n  take:\n    - { id: outline, path: cave/outline.kml, to: vector-layer }\n");

        result.Problems.ShouldBeEmpty();
        var target = result.Definition.ShouldNotBeNull().Targets.ShouldHaveSingleItem();
        result.Definition!.Template.ShouldBe("silexgis/default@2");
        target.Outputs!.Single(o => o.Id == "outline").Publish!.To.ShouldBe("vector-layer");
        target.Outputs!.Single(o => o.Id == "plan-pdf").Publish!.Overlay!.Placement.ShouldBe("manual");
    }

    [Fact]
    public void A_design_key_where_the_design_does_not_put_it_is_an_ordinary_unknown_key() =>
        SingleProblem(Example.Replace("    scale: 250\n", "    checks: []\n", StringComparison.Ordinal), PipelineFile.Schema, 7, 5);

    // Templates.
    [Fact]
    public void An_unknown_template_is_refused_at_its_name() =>
        SingleProblem("version: 1\nkind: therion-project\nextends: club/other@1\ninputs: { thconfig: t }\n", PipelineFile.TemplateUnknown, 3, 10);

    [Fact]
    public void A_template_reference_of_the_wrong_form_is_a_schema_problem() =>
        SingleProblem("version: 1\nkind: therion-project\nextends: default\ninputs: { thconfig: t }\n", PipelineFile.Schema, 3, 10);

    [Fact]
    public void An_input_the_template_does_not_declare_is_refused_at_the_input()
    {
        var problem = SingleProblem("version: 1\nkind: therion-project\ninputs:\n  thconfig: t\n  colour: red\n", PipelineFile.TemplateInputsInvalid, 5, 3);

        problem.Pointer.ShouldBe("/inputs/colour");
    }

    [Fact]
    public void An_input_of_the_wrong_value_is_refused_at_the_input() =>
        SingleProblem("version: 1\nkind: therion-project\ninputs:\n  thconfig: t\n  scale: 20\n", PipelineFile.TemplateInputsInvalid, 5, 10);

    [Fact]
    public void An_output_input_outside_the_catalogue_is_refused_at_the_item() =>
        SingleProblem("version: 1\nkind: therion-project\ninputs:\n  thconfig: t\n  outputs: [lox, pdf]\n", PipelineFile.TemplateInputsInvalid, 5, 18);

    [Fact]
    public void A_missing_required_input_is_refused_at_the_inputs() =>
        SingleProblem("version: 1\nkind: therion-project\ninputs:\n  scale: 500\n", PipelineFile.TemplateInputsInvalid, 4, 3)
            .Message.ShouldContain("'thconfig'");

    [Fact]
    public void A_file_with_neither_targets_nor_inputs_lacks_the_templates_required_input() =>
        SingleProblem("version: 1\nkind: therion-project\n", PipelineFile.TemplateInputsInvalid, 1, 1);

    // The template's target is replaced whole by the file's, so a problem in the file's target is
    // the file target's, never the input that filled the template's.
    [Fact]
    public void A_problem_in_a_files_own_target_is_placed_there_and_not_at_the_input_of_the_target_it_replaced()
    {
        var problem = SingleProblem(
            "version: 1\nkind: therion-project\nextends: silexgis/default@1\ninputs:\n  thconfig: t\ntargets:\n  - id: main\n    thconfig: ../outside\n",
            PipelineFile.PathRefused, 8, 15);

        problem.Pointer.ShouldBe("/targets/0/thconfig");
    }

    [Fact]
    public void An_output_given_twice_as_an_input_is_a_duplicate_export_at_the_second() =>
        SingleProblem("version: 1\nkind: therion-project\ninputs:\n  thconfig: t\n  outputs: [lox, lox]\n", PipelineFile.ExportDuplicate, 5, 18)
            .Pointer.ShouldBe("/inputs/outputs/1");

    [Fact]
    public void Inputs_with_targets_and_no_template_have_nothing_to_go_to() =>
        SingleProblem("version: 1\nkind: therion-project\ninputs: { thconfig: t }\ntargets: [{ id: main, thconfig: t }]\n", PipelineFile.InputsWithoutTemplate, 3, 1);

    // The checks a schema cannot make, positioned in the file.
    [Fact]
    public void A_path_that_climbs_is_refused_at_the_path() =>
        SingleProblem(Example.Replace("therion/example.thconfig", "../outside.thconfig", StringComparison.Ordinal), PipelineFile.PathRefused, 6, 15);

    [Fact]
    public void A_path_that_climbs_given_as_an_input_is_refused_at_the_input() =>
        SingleProblem("version: 1\nkind: therion-project\ninputs:\n  thconfig: /etc/passwd\n", PipelineFile.PathRefused, 4, 13)
            .Pointer.ShouldBe("/inputs/thconfig");

    [Fact]
    public void An_export_outside_the_table_is_refused_at_the_export() =>
        SingleProblem(Example.Replace("{ type: map, format: pdf, projection: plan }", "{ type: map, format: pdf }", StringComparison.Ordinal), PipelineFile.ExportUnknown, 11, 17);

    [Fact]
    public void The_same_export_twice_is_refused_at_the_second() =>
        SingleProblem(Example.Replace("      - lox\n", "      - plan-pdf\n", StringComparison.Ordinal), PipelineFile.ExportDuplicate, 10, 9);

    [Fact]
    public void Two_outputs_with_one_id_are_refused_at_the_second() =>
        SingleProblem(Example.Replace("id: plan", "id: lox", StringComparison.Ordinal), PipelineFile.IdDuplicate, 10, 9);

    [Fact]
    public void No_message_quotes_a_value_of_the_file()
    {
        const string marker = "zz-marker-zz";
        string[] files =
        [
            Example.Replace("therion/example.thconfig", $"../{marker}", StringComparison.Ordinal),
            Example.Replace("scale: 250", $"scale: {marker}", StringComparison.Ordinal),
            Example.Replace("format: pdf", $"format: {marker}", StringComparison.Ordinal),
            $"version: 1\nkind: therion-project\ninputs: {{ thconfig: t, outputs: [{marker}] }}\n",
        ];

        foreach (var file in files)
        {
            var problems = Validate(file).Problems;
            problems.ShouldNotBeEmpty();
            problems.ShouldAllBe(p => !p.Message.Contains(marker, StringComparison.Ordinal));
        }

        // Nor does the reader quote one, whatever construct it refuses the value in.
        string[] refused =
        [
            $"a: &{marker} 1\n",
            $"a: !{marker} 1\n",
            $"a: *{marker}\n",
            $"a: [{marker}\n",
            $"a: '{marker}\n",
            $"a: {marker}\n---\nb: 1\n",
            $"%{marker}\n---\na: 1\n",
            $"a: \"{marker}\u0007\"\n",
            $"a: [{string.Join(", ", Enumerable.Repeat(marker, PipelineYamlReader.MaxItems + 1))}]\n",
            $"{marker}\n",
            $"- {marker}\n",
        ];
        foreach (var file in refused)
        {
            var problem = PipelineYamlReader.Read(Encoding.UTF8.GetBytes(file)).Problem.ShouldNotBeNull(file);
            problem.Message.ShouldNotContain(marker, Case.Sensitive, file);
        }
    }

    // The reader refuses any list longer than this before the schema sees it; these are the
    // largest lists it lets through, in the two places a file may make long ones, every item wrong.
    [Fact]
    public void The_longest_lists_the_reader_lets_through_are_validated_within_the_caps()
    {
        var items = PipelineYamlReader.MaxItems;
        string[] files =
        [
            $"version: 1\nkind: therion-project\ninputs: {{ thconfig: a, outputs: [{string.Join(", ", Enumerable.Range(0, items).Select(i => $"x{i}"))}] }}\n",
            $"version: 1\nkind: therion-project\ntargets:\n  - id: main\n    thconfig: a\n    outputs: [{string.Join(", ", Enumerable.Range(0, items).Select(i => $"bad{i}"))}]\n",
        ];

        foreach (var file in files)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var result = Validate(file);
            clock.Stop();

            result.Definition.ShouldBeNull();
            result.Problems.Count.ShouldBe(PipelineFile.MaxProblems);
            clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(5));
        }
    }

    // Each schema is built once and evaluated by every request at once.
    [Fact]
    public async Task Files_validated_at_once_on_many_threads_are_answered_as_they_are_one_at_a_time()
    {
        string[] files =
        [
            Example,
            Example.Replace("scale: 250", "scale: 10", StringComparison.Ordinal),
            "version: 1\nkind: therion-project\ninputs: { thconfig: t, outputs: [lox, pdf] }\n",
            "version: 1\nbogus: 1\nkind: therion-project\ntargets:\n  - id: 2024-main\n    thconfig: t\n",
        ];
        var alone = files.Select(f => Describe(Validate(f))).ToList();

        var together = await Task.WhenAll(Enumerable.Range(0, 400).Select(i => Task.Run(() => (i % files.Length, Describe(Validate(files[i % files.Length]))))));

        together.ShouldAllBe(r => r.Item2 == alone[r.Item1]);

        static string Describe(PipelineFileResult result) =>
            result.Definition?.Hash() ?? string.Join("; ", result.Problems.Select(p => $"{p.Code} {p.Line}:{p.Column} {p.Message}"));
    }

    public static TheoryData<string> SchemasTheTextRuleReads() =>
        [PipelineSchemas.TherionProjectV1, .. PipelineTemplates.BuiltIn.Select(t => t.InputsSchemaJson)];

    [Theory]
    [MemberData(nameof(SchemasTheTextRuleReads))]
    public void No_place_in_a_schema_the_text_rule_reads_admits_both_text_and_another_scalar_type(string schemaJson)
    {
        var schema = JsonNode.Parse(schemaJson)!;
        var mixed = new List<string>();
        var pending = new Stack<(JsonNode Node, string Path)>();
        pending.Push((schema, ""));
        while (pending.Count > 0)
        {
            var (node, path) = pending.Pop();
            switch (node)
            {
                case JsonObject members:
                    var types = new HashSet<string>();
                    if (members["type"] is JsonValue one)
                    {
                        types.Add(one.GetValue<string>());
                    }
                    else if (members["type"] is JsonArray many)
                    {
                        types.UnionWith(many.Select(t => t!.GetValue<string>()));
                    }

                    if (members["enum"] is JsonArray values)
                    {
                        types.UnionWith(values.Select(v => TypeOf(v!)));
                    }

                    if (members["const"] is { } constant)
                    {
                        types.Add(TypeOf(constant));
                    }

                    if (types.Remove("integer"))
                    {
                        types.Add("number");
                    }

                    if (types.Contains("string") && types.Count > 1)
                    {
                        mixed.Add(path);
                    }

                    foreach (var (key, child) in members)
                    {
                        if (child is not null)
                        {
                            pending.Push((child, path + "/" + key));
                        }
                    }

                    break;
                case JsonArray items:
                    for (var i = 0; i < items.Count; i++)
                    {
                        if (items[i] is { } child)
                        {
                            pending.Push((child, path + "/" + i));
                        }
                    }

                    break;
            }
        }

        mixed.ShouldBeEmpty();
    }

    [Fact]
    public void The_files_one_oneOf_separates_text_from_an_object_never_from_another_scalar()
    {
        var schema = JsonNode.Parse(PipelineSchemas.TherionProjectV1)!;
        var branches = schema["$defs"]!["output"]!["oneOf"]!.AsArray();
        branches[0]!["enum"]!.AsArray().ShouldAllBe(v => v!.GetValueKind() == System.Text.Json.JsonValueKind.String);
        branches[1]!["type"]!.GetValue<string>().ShouldBe("object");
    }

    // What follows a build or a publication: the outside addresses a file names.
    private const string Told = """
        after-build:
          - uses: webhook
            with: { endpoint: build-relay }
        after-publish:
          - uses: webhook
            with: { endpoint: club-site }
          - uses: webhook
            with: { endpoint: build-relay }

        """;

    [Fact]
    public void The_addresses_after_a_build_and_after_a_publication_are_read_in_order_and_change_no_hash()
    {
        var result = Validate(Example + Told);

        result.Problems.ShouldBeEmpty();
        var definition = result.Definition.ShouldNotBeNull();
        definition.AfterBuild.ShouldBe(["build-relay"]);
        definition.AfterPublish.ShouldBe(["club-site", "build-relay"]);

        // Whom a link tells re-compiles nothing and records no new release.
        definition.Hash().ShouldBe(Validate(Example).Definition!.Hash());
    }

    [Fact]
    public void A_file_without_them_names_nobody() =>
        Validate(Example).Definition.ShouldNotBeNull().AfterPublish.ShouldBeEmpty();

    [Fact]
    public void The_lists_a_file_gives_replace_its_templates() =>
        Validate("version: 1\nkind: therion-project\ninputs:\n  thconfig: cave/thconfig\n" + Told)
            .Definition.ShouldNotBeNull().AfterBuild.ShouldBe(["build-relay"]);

    [Fact]
    public void The_watchers_step_of_the_design_is_refused_with_why_at_its_kind()
    {
        var problem = SingleProblem(Example + "after-publish:\n  - uses: notify.watchers\n", PipelineFile.FeatureUnsupported, 13, 11);
        problem.Message.ShouldBe("Watchers are always told; remove this step.");
    }

    [Fact]
    public void Another_step_is_refused_once_at_its_kind_whatever_else_it_has() =>
        SingleProblem(Example + "after-build:\n  - uses: deploy\n    with: { site: x, extra: 1 }\n", PipelineFile.FeatureUnsupported, 13, 11)
            .Message.ShouldBe("Only 'webhook' can follow a build or a publication in this version of SilexGIS.");

    [Fact]
    public void An_address_named_twice_in_one_list_is_refused_at_the_second()
    {
        var problem = SingleProblem(
            Example + "after-publish:\n  - uses: webhook\n    with: { endpoint: club-site }\n  - uses: webhook\n    with: { endpoint: club-site }\n",
            PipelineFile.EndpointTwice, 16, 23);
        problem.Pointer.ShouldBe("/after-publish/1/with/endpoint");
    }

    [Theory]
    [InlineData("after-build:\n  - uses: webhook\n    with: { endpoint: Club Site }\n")]
    [InlineData("after-build:\n  - uses: webhook\n    with: { endpoint: club-site, secret: x }\n")]
    [InlineData("after-build:\n  - uses: webhook\n")]
    [InlineData("after-build:\n  - uses: webhook\n    with: { endpoint: club-site }\n    url: https://203.0.113.10/\n")]
    [InlineData("after-build: webhook\n")]
    public void A_step_of_the_wrong_shape_is_a_schema_problem(string told)
    {
        var result = Validate(Example + told);
        result.Definition.ShouldBeNull();
        result.Problems.ShouldNotBeEmpty();
        result.Problems.ShouldAllBe(p => p.Code == PipelineFile.Schema);
    }

    [Fact]
    public void At_most_eight_steps_follow_each()
    {
        var nine = "after-build:\n" + string.Concat(Enumerable.Range(0, 9).Select(i => $"  - uses: webhook\n    with: {{ endpoint: relay-{i} }}\n"));
        Validate(Example + nine).Problems.ShouldHaveSingleItem().Code.ShouldBe(PipelineFile.Schema);
        var eight = "after-build:\n" + string.Concat(Enumerable.Range(0, 8).Select(i => $"  - uses: webhook\n    with: {{ endpoint: relay-{i} }}\n"));
        Validate(Example + eight).Definition.ShouldNotBeNull().AfterBuild.Count.ShouldBe(8);
    }

    [Fact]
    public void The_writer_writes_the_two_lists_back_as_a_file_that_reads_the_same()
    {
        var first = Validate(Example + Told).Document!;
        var text = PipelineFileWriter.Write(first);
        text.IndexOf("after-build", StringComparison.Ordinal).ShouldBeGreaterThan(text.IndexOf("targets", StringComparison.Ordinal));
        var again = Validate(text).Definition.ShouldNotBeNull();
        again.AfterPublish.ShouldBe(["club-site", "build-relay"]);
    }

    private static string TypeOf(JsonNode value) =>
        value.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.String => "string",
            System.Text.Json.JsonValueKind.Number => "number",
            System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False => "boolean",
            System.Text.Json.JsonValueKind.Null => "null",
            System.Text.Json.JsonValueKind.Array => "array",
            _ => "object",
        };
}
