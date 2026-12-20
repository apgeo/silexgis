// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text.Json;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Planning;
using SilexGis.PipelineLint;

namespace SilexGis.Api.Tests;

/// <summary>
/// The command-line checker, run in this process over invented files in a folder of its own: its
/// exit codes, its three formats and what each escapes, templates given and not given,
/// <c>--strict</c>, a file outside the working folder, and the schemas it prints.
/// </summary>
/// <remarks>
/// That the program opens no socket is shown where it can be shown for certain: the image check runs
/// it in a container with no network at all. Here it is run through its entry method, which reads
/// files and writes to the two writers it is handed and touches nothing else.
/// </remarks>
public sealed class PipelineLintTests : IDisposable
{
    private const string ValidText = """
        version: 1
        kind: therion-project
        extends: silexgis/default@1
        inputs:
          thconfig: thconfig
          scale: 500
        """;

    private const string InvalidText = """
        version: 1
        kind: therion-project
        targets:
          - id: main
            thconfig: ../outside/thconfig
        """;

    private readonly string folder = Directory.CreateDirectory(
        Path.Combine(TestScratch.Root, $"pipeline-lint-{Guid.NewGuid():N}")).FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public void A_valid_file_exits_0_an_invalid_one_1_and_a_missing_one_2()
    {
        Write("good.yaml", ValidText);
        Write("bad.yaml", InvalidText);

        Lint("good.yaml").Exit.ShouldBe(LintProgram.ExitClean);
        Lint("bad.yaml").Exit.ShouldBe(LintProgram.ExitProblems);
        Lint("good.yaml", "bad.yaml").Exit.ShouldBe(LintProgram.ExitProblems);

        var missing = Lint("good.yaml", "nothing.yaml");
        missing.Exit.ShouldBe(LintProgram.ExitUsage);
        missing.Error.ShouldContain("nothing.yaml");
        missing.Output.ShouldContain("good.yaml: ok", Case.Sensitive, "the files that could be read are still reported");

        Lint("--format", "xml", "good.yaml").Exit.ShouldBe(LintProgram.ExitUsage);
        Lint("--frobnicate").Exit.ShouldBe(LintProgram.ExitUsage);
        Lint("--templates").Exit.ShouldBe(LintProgram.ExitUsage);
        Lint("--templates", "no-such-folder", "good.yaml").Exit.ShouldBe(LintProgram.ExitUsage);
        Lint("--print-schema", "therion-1.json", "good.yaml").Exit.ShouldBe(LintProgram.ExitUsage);
    }

    [Fact]
    public void With_no_file_named_it_reads_the_pipeline_file_of_the_working_folder()
    {
        Lint().Exit.ShouldBe(LintProgram.ExitUsage);

        Write(PipelineDefinition.FileName, ValidText);
        var found = Lint();
        found.Exit.ShouldBe(LintProgram.ExitClean);
        found.Output.ShouldBe($"{PipelineDefinition.FileName}: ok{Environment.NewLine}");
    }

    [Fact]
    public void The_text_format_names_the_file_line_column_and_code_of_each_problem()
    {
        Write("bad.yaml", InvalidText);

        var lines = Lint("bad.yaml").Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        lines.ShouldHaveSingleItem().ShouldStartWith($"bad.yaml:5:15: {PipelineFile.PathRefused}: ");
    }

    [Fact]
    public void The_json_format_is_the_validation_answer_for_each_file()
    {
        Write("good.yaml", ValidText);
        Write("bad.yaml", InvalidText);

        var result = Lint("--format", "json", "good.yaml", "bad.yaml");

        result.Exit.ShouldBe(LintProgram.ExitProblems);
        var answers = JsonDocument.Parse(result.Output).RootElement.EnumerateArray().ToList();
        answers.Count.ShouldBe(2);
        answers[0].GetProperty("file").GetString().ShouldBe("good.yaml");
        answers[0].GetProperty("valid").GetBoolean().ShouldBeTrue();
        answers[0].GetProperty("template").GetString().ShouldBe(PipelineDefinition.DefaultTemplate);
        answers[0].GetProperty("templateState").GetString().ShouldBe("published");
        var target = answers[0].GetProperty("targets").EnumerateArray().ShouldHaveSingleItem();
        target.GetProperty("thconfig").GetString().ShouldBe("thconfig");
        target.GetProperty("scale").GetInt32().ShouldBe(500);

        answers[1].GetProperty("valid").GetBoolean().ShouldBeFalse();
        var problem = answers[1].GetProperty("problems").EnumerateArray().ShouldHaveSingleItem();
        problem.GetProperty("code").GetString().ShouldBe(PipelineFile.PathRefused);
        problem.GetProperty("line").GetInt32().ShouldBe(5);
        problem.GetProperty("pointer").GetString().ShouldBe("/targets/0/thconfig");
    }

    [Fact]
    public void The_github_format_is_one_workflow_command_per_problem()
    {
        Write("bad.yaml", InvalidText);

        var line = Lint("--format", "github", "bad.yaml").Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .ShouldHaveSingleItem();

        line.ShouldStartWith($"::error file=bad.yaml,line=5,col=15,title={PipelineFile.PathRefused}::");
    }

    [Fact]
    public void The_github_format_escapes_a_path_holding_a_comma_and_a_colon_and_a_sentence_holding_a_percent_sign()
    {
        // A key holding '%' is quoted in the sentence that refuses it.
        const string text = "version: 1\nkind: therion-project\nextends: silexgis/default@1\ninputs:\n  thconfig: thconfig\n'50%': 1\n";
        var name = OperatingSystem.IsWindows() ? "a,b.yaml" : "a,b:c.yaml";
        Write(name, text);

        var line = Lint("--format", "github", name).Output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .ShouldHaveSingleItem();

        var escapedName = OperatingSystem.IsWindows() ? "a%2Cb.yaml" : "a%2Cb%3Ac.yaml";
        line.ShouldStartWith($"::error file={escapedName},line=6,col=1,title=pipeline.file_schema::");
        line.ShouldEndWith("The key '50%25' is not part of the file.");

        // The rules themselves, whatever the file system allows in a name.
        LintFormats.Property("a,b:c%d\r\ne").ShouldBe("a%2Cb%3Ac%25d%0D%0Ae");
        LintFormats.Data("a,b:c%d\r\ne").ShouldBe("a,b:c%25d%0D%0Ae");
        LintFormats.Command("warning", "x:y.yaml", new PipelineProblem("lint.x", "100% sure\nno", 2, 3))
            .ShouldBe("::warning file=x%3Ay.yaml,line=2,col=3,title=lint.x::100%25 sure%0Ano");
    }

    [Fact]
    public void The_text_format_cannot_be_given_a_second_line_by_a_file_name()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        Write("a\nb.yaml", InvalidText);

        var output = Lint("a\nb.yaml").Output;

        output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).ShouldHaveSingleItem().ShouldStartWith("a?b.yaml:5:15: ");
        Lint("--format", "json", "a\nb.yaml").Output.ShouldContain("\"file\": \"a\\nb.yaml\"");
    }

    [Fact]
    public void A_template_given_with_templates_is_checked_and_resolves_and_one_not_given_is_named()
    {
        var template = PipelineTemplateRulesTests.Valid();
        Directory.CreateDirectory(Path.Combine(folder, "templates"));
        Write(Path.Combine("templates", "invented.json"), template.ToJsonString());
        const string text = "version: 1\nkind: therion-project\nextends: local/invented@1\ninputs:\n  config: cave/thconfig\n";
        Write("local.yaml", text);
        Write("wrong-input.yaml", text.Replace("config:", "configuration:", StringComparison.Ordinal));

        var given = Lint("--format", "json", "--templates", "templates", "local.yaml");
        given.Exit.ShouldBe(LintProgram.ExitClean, given.Output + given.Error);
        var answers = JsonDocument.Parse(given.Output).RootElement.EnumerateArray().ToList();
        answers.Select(a => a.GetProperty("file").GetString()).ShouldBe(["templates/invented.json", "local.yaml"]);
        answers[1].GetProperty("template").GetString().ShouldBe("local/invented@1");
        answers[1].GetProperty("warnings").EnumerateArray().Select(w => w.GetProperty("code").GetString())
            .ShouldBe([PipelineFileCheck.TemplateLocalCode]);

        Lint("--templates", "templates", "wrong-input.yaml").Exit.ShouldBe(LintProgram.ExitProblems);

        // Not given: everything but the inputs is checked, a warning says so, and only --strict fails it.
        var notGiven = Lint("local.yaml", "wrong-input.yaml");
        notGiven.Exit.ShouldBe(LintProgram.ExitClean, notGiven.Output);
        notGiven.Output.ShouldContain($"local.yaml:3:10: warning: {LintProgram.TemplateNotGivenCode}: ");
        Lint("--strict", "local.yaml").Exit.ShouldBe(LintProgram.ExitProblems);
        Write("climbs.yaml", text + "targets:\n  - id: main\n    thconfig: ../outside\n");
        Lint("climbs.yaml").Exit.ShouldBe(LintProgram.ExitProblems, "a file's own targets are checked without its template");
    }

    [Fact]
    public void A_template_that_fails_the_template_check_is_a_problem_of_its_own_file()
    {
        var template = PipelineTemplateRulesTests.Valid();
        template["example"] = new System.Text.Json.Nodes.JsonObject { ["scale"] = 1000 };
        Directory.CreateDirectory(Path.Combine(folder, "templates"));
        Write(Path.Combine("templates", "broken.json"), template.ToJsonString());
        Write(Path.Combine("templates", "not-json.json"), "{ nope");
        var shipped = PipelineTemplates.ToDocument(PipelineTemplates.Default);
        Write(Path.Combine("templates", "shipped.json"), shipped.ToJsonString());
        Write("local.yaml", "version: 1\nkind: therion-project\nextends: local/invented@1\ninputs:\n  config: thconfig\n");

        var result = Lint("--templates", "templates", "local.yaml");

        result.Exit.ShouldBe(LintProgram.ExitProblems);
        result.Output.ShouldContain($"templates/broken.json: {PipelineTemplateRules.ExampleInvalidCode}: ");
        result.Output.ShouldContain($"templates/not-json.json: {PipelineTemplateRules.DocumentCode}: ");
        result.Output.ShouldContain($"templates/shipped.json: {PipelineTemplateRules.DocumentCode}: ");
        result.Output.ShouldContain($"local.yaml:3:10: warning: {LintProgram.TemplateNotGivenCode}: ", Case.Sensitive, "a template that failed is not given");
    }

    [Fact]
    public void Strict_adds_a_missing_configuration_beside_the_file()
    {
        Write("good.yaml", ValidText);

        Lint("good.yaml").Exit.ShouldBe(LintProgram.ExitClean);
        var strict = Lint("--strict", "good.yaml");
        strict.Exit.ShouldBe(LintProgram.ExitProblems);
        strict.Output.ShouldContain($"good.yaml:5:13: warning: {LintProgram.ThconfigMissingCode}: ");

        Write("thconfig", "# an invented configuration\n");
        Lint("--strict", "good.yaml").Exit.ShouldBe(LintProgram.ExitClean);
    }

    [Fact]
    public void A_file_outside_the_working_folder_is_read_and_named_by_its_whole_path()
    {
        Write("good.yaml", ValidText);
        var inner = Directory.CreateDirectory(Path.Combine(folder, "inner")).FullName;
        var path = Path.Combine(folder, "good.yaml");

        var result = Run(inner, Path.Combine("..", "good.yaml"));

        result.Exit.ShouldBe(LintProgram.ExitClean);
        result.Output.ShouldBe($"{path.Replace('\\', '/')}: ok{Environment.NewLine}");
    }

    [Fact]
    public void Print_schema_writes_each_published_schema_as_the_server_serves_it_and_the_public_copy_holds()
    {
        PipelineSchemas.Published.Keys.ShouldBe(["therion-1.json", PipelineTemplateSchema.Name], ignoreOrder: true);
        PipelineSchemas.Published["therion-1.json"].ShouldBe(PipelineSchemas.TherionProjectV1);
        PipelineSchemas.Published[PipelineTemplateSchema.Name].ShouldBe(PipelineTemplateSchema.Document);

        foreach (var (name, schema) in PipelineSchemas.Published)
        {
            var printed = Lint("--print-schema", name);
            printed.Exit.ShouldBe(LintProgram.ExitClean);
            printed.Output.ShouldBe(schema);
            File.ReadAllText(Path.Combine(RepositoryRoot(), "contract", "pipeline-file", "v1", name)).ShouldBe(schema, name);
        }

        Lint("--print-schema", "run-plan-2.json").Exit.ShouldBe(LintProgram.ExitUsage);
    }

    [Fact]
    public void Max_targets_says_what_the_server_allows_and_a_sheet_placed_by_the_surveys_extent_is_refused_everywhere()
    {
        var three = "version: 1\nkind: therion-project\ntargets:\n"
            + string.Concat(Enumerable.Range(0, 3).Select(i => $"  - id: t{i}\n    thconfig: part{i}/main.thconfig\n"));
        const string Sheet = """
            version: 1
            kind: therion-project
            targets:
              - id: main
                thconfig: main.thconfig
                outputs:
                  - id: plan
                    export: { type: map, format: pdf, projection: plan }
                    publish: { to: document, overlay: { kind: map-sheet, placement: bbox } }
            """;
        Write("three.yaml", three);
        Write("sheet.yaml", Sheet);

        Lint("three.yaml").Exit.ShouldBe(LintProgram.ExitClean);
        Lint("--max-targets", "3", "three.yaml").Exit.ShouldBe(LintProgram.ExitClean);
        var two = Lint("--max-targets=2", "three.yaml");
        two.Exit.ShouldBe(LintProgram.ExitProblems);
        two.Output.ShouldContain(PipelineFile.TargetsTooMany);

        var sheet = Lint("sheet.yaml");
        sheet.Exit.ShouldBe(LintProgram.ExitProblems);
        sheet.Output.ShouldContain(PipelineFile.PlacementUnsupported);
        Lint("--placement", "bbox", "sheet.yaml").Exit.ShouldBe(LintProgram.ExitUsage);

        Lint("--max-targets", "0", "three.yaml").Exit.ShouldBe(LintProgram.ExitUsage);
        Lint("--max-targets", "17", "three.yaml").Exit.ShouldBe(LintProgram.ExitUsage);
        Lint("--max-targets", "two", "three.yaml").Exit.ShouldBe(LintProgram.ExitUsage);
        Lint("--print-schema", "therion-1.json", "--max-targets", "2").Exit.ShouldBe(LintProgram.ExitUsage);
    }

    [Fact]
    public void Version_names_the_program()
    {
        var result = Lint("--version");

        result.Exit.ShouldBe(LintProgram.ExitClean);
        result.Output.ShouldStartWith("silexgis-pipeline-lint ");
    }

    private (int Exit, string Output, string Error) Lint(params string[] args) => Run(folder, args);

    private static (int Exit, string Output, string Error) Run(string workingDirectory, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = LintProgram.Run(args, output, error, workingDirectory);
        return (exit, output.ToString(), error.ToString());
    }

    private void Write(string name, string text) => File.WriteAllText(Path.Combine(folder, name), text);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "server", "SilexGis.slnx")))
        {
            directory = directory.Parent;
        }

        directory.ShouldNotBeNull("Could not find the working tree above the test assembly.");
        return directory.FullName;
    }
}
