// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Reflection;
using System.Text;
using System.Text.Json;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Steps;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Tests;

/// <summary>
/// The reading step by itself, over invented snapshots: the list it writes, what it counts, and each
/// way it ends incomplete rather than list less than the build reads.
/// </summary>
public sealed class TherionInputsStepTests : IDisposable
{
    private const string Config = "encoding utf-8\nsource cave.th\nlayout local\n  scale 1 500\nendlayout\nexport model -o cave.lox\n";
    private const string Survey = "encoding utf-8\nsurvey invented\n  input more/side.th\nendsurvey\n";

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-inputs-{Guid.NewGuid():N}");

    public void Dispose() => UntrustedFiles.DeleteTree(root);

    private static SnapshotEntry[] Project(params SnapshotEntry[] extra) =>
    [
        SnapshotEntry.Text("thconfig", Config),
        SnapshotEntry.Text("cave.th", Survey),
        SnapshotEntry.Text("more/side.th", "survey side\nendsurvey\n"),
        SnapshotEntry.Text("README.md", "Nothing here is read by a build.\n"),
        .. extra,
    ];

    [Fact]
    public async Task The_document_lists_what_the_configuration_reaches_with_its_hashes_and_the_counts_are_in_the_data()
    {
        var outcome = await InputsReading.ReadAsync(root, Project(), InputsReading.Parameters("thconfig"));

        outcome.Result.Status.ShouldBe(StepContract.StatusOk, outcome.Log);
        outcome.Result.Outputs.ShouldHaveSingleItem().Port.ShouldBe("inputs");
        var document = outcome.Parsed;
        document.GetProperty("schema").GetString().ShouldBe(TherionInputs.Schema);
        document.GetProperty("reader").GetInt32().ShouldBe(TherionInputs.ReaderVersion);
        document.GetProperty("complete").GetBoolean().ShouldBeTrue();
        document.GetProperty("snapshot").ValueKind.ShouldBe(JsonValueKind.Null);
        outcome.Paths.ShouldBe(["cave.th", "more/side.th", "thconfig"]);
        var cave = document.GetProperty("files").EnumerateArray().Single(f => f.GetProperty("path").GetString() == "cave.th");
        cave.GetProperty("sha256").GetString().ShouldBe(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Survey))));
        cave.GetProperty("sizeBytes").GetInt64().ShouldBe(Encoding.UTF8.GetByteCount(Survey));
        PipelineSchemaValidation.Validate(PipelineSchemas.TherionInputsV1, document).ShouldBeEmpty();

        outcome.Data.GetProperty("complete").GetBoolean().ShouldBeTrue();
        outcome.Data.GetProperty("files").GetInt32().ShouldBe(3);
        outcome.Data.GetProperty("textFilesRead").GetInt32().ShouldBe(3);
        outcome.Data.GetProperty("wordsTried").GetInt32().ShouldBeGreaterThan(0);
        outcome.Data.GetProperty("outside").GetInt32().ShouldBe(0);

        // Another commit with a different unread file gives the same bytes: the README is not in the key.
        var other = await InputsReading.ReadAsync(root, Project(SnapshotEntry.Text("notes.txt", "other\n")), InputsReading.Parameters("thconfig"));
        other.Document.ShouldBe(outcome.Document);
    }

    public static TheoryData<string> Reasons => [.. TherionInputs.Reasons];

    [Theory]
    [MemberData(nameof(Reasons))]
    public void An_incomplete_document_has_its_reason_and_the_snapshot_and_a_complete_one_has_neither(string reason)
    {
        var hash = new string('a', 64);
        JsonElement Document(bool complete, string? why, string? snapshot) =>
            JsonDocument.Parse(TherionInputs.ToBytes(new TherionInputsDocument(1, "thconfig", complete, why, snapshot, hash, hash, []))).RootElement;

        PipelineSchemaValidation.Validate(PipelineSchemas.TherionInputsV1, Document(false, reason, hash)).ShouldBeEmpty();
        PipelineSchemaValidation.Validate(PipelineSchemas.TherionInputsV1, Document(false, reason, null)).ShouldNotBeEmpty();
        PipelineSchemaValidation.Validate(PipelineSchemas.TherionInputsV1, Document(false, null, hash)).ShouldNotBeEmpty();
        PipelineSchemaValidation.Validate(PipelineSchemas.TherionInputsV1, Document(true, reason, null)).ShouldNotBeEmpty();
        PipelineSchemaValidation.Validate(PipelineSchemas.TherionInputsV1, Document(true, null, hash)).ShouldNotBeEmpty();
        PipelineSchemaValidation.Validate(PipelineSchemas.TherionInputsV1, Document(true, null, null)).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_top_level_therion_ini_that_sets_a_source_path_ends_the_reading_incomplete_with_the_snapshot()
    {
        var outcome = await InputsReading.ReadAsync(
            root, Project(SnapshotEntry.Text("therion.ini", "source-path \"liba:libb\"\n")), InputsReading.Parameters("thconfig"));

        outcome.Result.Status.ShouldBe(StepContract.StatusOk, outcome.Log);
        outcome.Parsed.GetProperty("complete").GetBoolean().ShouldBeFalse();
        outcome.Parsed.GetProperty("reason").GetString().ShouldBe(TherionInputs.SearchPath);
        outcome.Parsed.GetProperty("snapshot").GetString().ShouldBe(new string('5', 64));
        outcome.Paths.ShouldBeEmpty();
        PipelineSchemaValidation.Validate(PipelineSchemas.TherionInputsV1, outcome.Parsed).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_survey_file_that_holds_a_zero_byte_ends_the_reading_unreadable()
    {
        byte[] survey = [.. Encoding.UTF8.GetBytes("survey side\n# note"), 0, .. Encoding.UTF8.GetBytes(" rest\nendsurvey\n")];
        var outcome = await InputsReading.ReadAsync(
            root, [.. Project().Where(e => e.Name != "more/side.th"), new SnapshotEntry("more/side.th", survey)], InputsReading.Parameters("thconfig"));

        outcome.Parsed.GetProperty("complete").GetBoolean().ShouldBeFalse();
        outcome.Parsed.GetProperty("reason").GetString().ShouldBe(TherionInputs.Unreadable);
    }

    [Fact]
    public async Task A_configuration_that_is_not_there_is_refused_with_its_code()
    {
        var refusal = await Should.ThrowAsync<ApiStepRefusal>(
            () => InputsReading.ReadAsync(root, Project(), InputsReading.Parameters("missing.thconfig")));
        refusal.Code.ShouldBe(SurveyPipelineFailures.SourceMissing);
    }

    [Fact]
    public async Task A_text_file_past_its_bound_ends_the_reading_incomplete_with_the_snapshot_in_place_of_the_list()
    {
        var large = new byte[(int)MentionReader.MaxTextFileBytes + (1024 * 1024)];
        Array.Fill(large, (byte)'a');
        var outcome = await InputsReading.ReadAsync(
            root,
            [SnapshotEntry.Text("thconfig", "source big.th\n"), new SnapshotEntry("big.th", large)],
            InputsReading.Parameters("thconfig"));

        outcome.Result.Status.ShouldBe(StepContract.StatusOk, outcome.Log);
        var document = outcome.Parsed;
        document.GetProperty("complete").GetBoolean().ShouldBeFalse();
        document.GetProperty("reason").GetString().ShouldBe(TherionInputs.TextTooLarge);
        document.GetProperty("snapshot").GetString().ShouldBe(new string('5', 64));
        document.GetProperty("files").GetArrayLength().ShouldBe(0);
        outcome.Data.GetProperty("reason").GetString().ShouldBe(TherionInputs.TextTooLarge);
        PipelineSchemaValidation.Validate(PipelineSchemas.TherionInputsV1, document).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_name_outside_ascii_beside_a_text_that_is_not_utf8_ends_the_reading_incomplete()
    {
        // ISO 8859-2 bytes for an invented name: the reader cannot tell which file the text names.
        var latin2 = Encoding.ASCII.GetBytes("encoding iso8859-2\nsource pe").Concat(new byte[] { 0xBA }).Concat(Encoding.ASCII.GetBytes("tera.th\n")).ToArray();
        var outcome = await InputsReading.ReadAsync(
            root,
            [new SnapshotEntry("thconfig", latin2), SnapshotEntry.Text("peștera.th", "survey x\nendsurvey\n")],
            InputsReading.Parameters("thconfig"));

        outcome.Parsed.GetProperty("complete").GetBoolean().ShouldBeFalse();
        outcome.Parsed.GetProperty("reason").GetString().ShouldBe(TherionInputs.NamesNotComparable);

        // The control: the same text in UTF-8 names the file and the reading is whole.
        var utf8 = await InputsReading.ReadAsync(
            root,
            [SnapshotEntry.Text("thconfig", "encoding utf-8\nsource peștera.th\n"), SnapshotEntry.Text("peștera.th", "survey x\nendsurvey\n")],
            InputsReading.Parameters("thconfig"));
        utf8.Parsed.GetProperty("complete").GetBoolean().ShouldBeTrue();
        utf8.Paths.ShouldContain("peștera.th");
    }

    [Fact]
    public async Task Reading_more_than_the_budget_allows_ends_incomplete_with_budget()
    {
        var hooks = new TherionInputsHooks { Budget = new MentionBudget(TextBytes: 16, Words: 5_000_000, Files: 20_000) };
        var outcome = await InputsReading.ReadAsync(root, Project(), InputsReading.Parameters("thconfig"), hooks);

        outcome.Parsed.GetProperty("complete").GetBoolean().ShouldBeFalse();
        outcome.Parsed.GetProperty("reason").GetString().ShouldBe(TherionInputs.Budget);
    }

    [Fact]
    public async Task A_link_in_the_commit_changes_nothing_of_the_list()
    {
        var plain = await InputsReading.ReadAsync(root, Project(), InputsReading.Parameters("thconfig"));
        var linked = await InputsReading.ReadAsync(
            root,
            Project(new SnapshotEntry("more/linked.th", null, LinkTo: "../cave.th"), new SnapshotEntry("outside.th", null, LinkTo: "/etc/hostname")),
            InputsReading.Parameters("thconfig"));

        linked.Document.ShouldBe(plain.Document);
    }

    [Fact]
    public async Task The_repositorys_own_scratch_folder_is_neither_read_nor_listed_and_is_counted()
    {
        var scratch = SandboxedTherionRunner.ScratchDirectoryName;
        var outcome = await InputsReading.ReadAsync(
            root,
            [
                SnapshotEntry.Text("thconfig", $"source cave.th\nsource {scratch}/kept.th\n"),
                SnapshotEntry.Text("cave.th", "survey x\nendsurvey\n"),
                SnapshotEntry.Text($"{scratch}/kept.th", "survey y\nendsurvey\n"),
                SnapshotEntry.Text($"{scratch}/.therion/therion.ini", "mpost-path x\n"),
            ],
            InputsReading.Parameters("thconfig"));

        outcome.Paths.ShouldNotContain(p => p.StartsWith(scratch + "/", StringComparison.Ordinal));
        outcome.Data.GetProperty("scratchSkipped").GetInt32().ShouldBe(2);
    }

    [Fact]
    public async Task Set_to_compile_every_commit_the_list_is_kept_and_the_snapshot_is_beside_it()
    {
        var outcome = await InputsReading.ReadAsync(root, Project(), InputsReading.Parameters("thconfig", everyCommit: true));

        var document = outcome.Parsed;
        document.GetProperty("complete").GetBoolean().ShouldBeFalse();
        document.GetProperty("reason").GetString().ShouldBe(TherionInputs.Policy);
        document.GetProperty("snapshot").GetString().ShouldBe(new string('5', 64));
        outcome.Paths.ShouldBe(["cave.th", "more/side.th", "thconfig"]);
        PipelineSchemaValidation.Validate(PipelineSchemas.TherionInputsV1, document).ShouldBeEmpty();
    }

    [Fact]
    public async Task Another_scale_or_other_outputs_change_the_build_configuration_and_so_the_document()
    {
        var one = await InputsReading.ReadAsync(root, Project(), InputsReading.Parameters("thconfig", ["lox"], scale: 500, scaleGiven: true));
        var scaled = await InputsReading.ReadAsync(root, Project(), InputsReading.Parameters("thconfig", ["lox"], scale: 1000, scaleGiven: true));
        var more = await InputsReading.ReadAsync(root, Project(), InputsReading.Parameters("thconfig", ["lox", "3d"], scale: 500, scaleGiven: true));

        scaled.Document.ShouldNotBe(one.Document);
        more.Document.ShouldNotBe(one.Document);
        scaled.Paths.ShouldBe(one.Paths);
    }

    [Fact]
    public void The_reading_is_never_reused_so_a_new_reader_always_reads_again()
    {
        PipelineSteps.Find(PipelineSteps.TherionInputs)!.Reusable.ShouldBeFalse();
    }

    // The reading writes the configurations the compile will write, so whatever the scaffold is given
    // must reach the reading from its own parameters — or two builds the compile tells apart would
    // read as one.
    [Fact]
    public void Every_parameter_of_the_scaffolds_preview_has_its_source_in_the_readings_parameters()
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["thconfig"] = "thconfig",
            ["outputs"] = "exports",
            ["scale"] = "scale",
            ["scaleGiven"] = "scaleGiven",
            ["ownExports"] = "ownExports",
        };
        // The overload with every setting: the shorter one passes the same with its own exports off.
        var preview = typeof(RepositoryScaffold).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name == nameof(RepositoryScaffold.Preview))
            .MaxBy(m => m.GetParameters().Length)!;
        var named = preview.GetParameters().Select(p => p.Name!).Where(n => n != "projectDirectory").ToList();
        named.ShouldBe(sources.Keys.ToList(), ignoreOrder: true);

        using var schema = JsonDocument.Parse(PipelineSteps.Find(PipelineSteps.TherionInputs)!.ParameterSchemaJson);
        var required = schema.RootElement.GetProperty("required").EnumerateArray().Select(r => r.GetString()!).ToList();
        var properties = schema.RootElement.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToList();
        required.ShouldBeSubsetOf(properties);
        sources.Values.ShouldBeSubsetOf(properties);
        // Keeping the configuration's own exports may be left out of the reading, and absent reads as
        // false, which is what the scaffold is given then; every other setting must be there.
        sources.Values.Where(v => v != "ownExports").ShouldBeSubsetOf(required);
    }
}
