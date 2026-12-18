// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Files;
using SilexGis.Infrastructure.Pipelines.Engine;
using SilexGis.Infrastructure.Pipelines.Store;

namespace SilexGis.Api.Tests;

/// <summary>
/// The trusted side's dealings with an attempt's folder: what it makes, and how it reads back what a
/// possibly hostile step says it wrote — every refusal of the output check, a link at any depth, and
/// a FIFO named as an output or as the result, which must be refused without blocking.
/// </summary>
public sealed class StepFoldersTests : IDisposable
{
    private static readonly StepLimits Generous = new(1024 * 1024, 1024 * 1024, StepContract.MaxOutputFiles);
    private static readonly StepPort One = new("report", ArtefactKinds.TherionOutput);
    private static readonly StepPort Many = new("files", ArtefactKinds.TherionOutput, Many: true);
    private static readonly StepPort Maybe = new("extra", ArtefactKinds.TherionOutput, Optional: true);

    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-stepfolders-{Guid.NewGuid():N}");
    private readonly Guid attemptId = Guid.NewGuid();
    private readonly PipelineArtefactStore store;
    private readonly StepFolderPaths folders;

    public StepFoldersTests()
    {
        Directory.CreateDirectory(root);
        store = new PipelineArtefactStore(Path.Combine(root, "store"));
        folders = StepFolders.Create(Path.Combine(root, "work"), attemptId);
    }

    public void Dispose() => UntrustedFiles.DeleteTree(root);

    [Fact]
    public void An_attempts_folder_is_named_by_its_id_and_starts_empty()
    {
        folders.Root.ShouldBe(Path.Combine(Path.GetFullPath(Path.Combine(root, "work")), attemptId.ToString("N")));
        Directory.Exists(folders.Control).ShouldBeTrue();
        Directory.Exists(folders.Input).ShouldBeTrue();
        Directory.Exists(folders.Output).ShouldBeTrue();

        File.WriteAllText(Path.Combine(folders.Output, "left-over.txt"), "x");
        var again = StepFolders.Create(Path.Combine(root, "work"), attemptId);
        Directory.EnumerateFileSystemEntries(again.Output).ShouldBeEmpty();
    }

    [Fact]
    public async Task The_request_is_written_whole_and_leaves_no_temporary_file()
    {
        var request = new StepRequest(
            StepContract.RequestSchema, attemptId, Guid.NewGuid(), "make", "test.make@1", 1,
            JsonDocument.Parse("{}").RootElement, [], [new StepOutputSpec("report", ArtefactKinds.TherionOutput)],
            60, null, Generous, null);

        await StepFolders.WriteRequestAsync(folders, request, TestContext.Current.CancellationToken);

        Directory.GetFiles(folders.Control).Select(Path.GetFileName).ShouldBe([StepContract.RequestFile]);
        var written = StepContract.ParseRequest(await File.ReadAllTextAsync(Path.Combine(folders.Control, StepContract.RequestFile), TestContext.Current.CancellationToken));
        written.ShouldNotBeNull().AttemptId.ShouldBe(attemptId);
    }

    [Fact]
    public void The_cancel_marker_is_idempotent()
    {
        StepFolders.IsCancelMarked(folders).ShouldBeFalse();
        StepFolders.MarkCancelled(folders);
        StepFolders.MarkCancelled(folders);
        StepFolders.IsCancelMarked(folders).ShouldBeTrue();
    }

    [Fact]
    public async Task Inputs_are_copied_out_of_the_store_under_their_port()
    {
        var blob = await store.PutAsync(new MemoryStream("cave"u8.ToArray()), 1024, TestContext.Current.CancellationToken);

        await StepFolders.MaterialiseInputsAsync(
            folders, [new StepRequestInput("sources", ArtefactKinds.TherionOutput, "a/b.th", blob.Sha256, blob.SizeBytes)], store,
            TestContext.Current.CancellationToken);

        (await File.ReadAllTextAsync(Path.Combine(folders.Input, "sources", "a", "b.th"), TestContext.Current.CancellationToken)).ShouldBe("cave");
    }

    [Theory]
    [InlineData("../escape.th")]
    [InlineData("./a.th")]
    [InlineData("a//b.th")]
    [InlineData("/abs.th")]
    public async Task An_input_whose_path_is_not_in_normal_form_is_refused(string path)
    {
        var blob = await store.PutAsync(new MemoryStream("cave"u8.ToArray()), 1024, TestContext.Current.CancellationToken);

        var e = await Should.ThrowAsync<StepFolderException>(() => StepFolders.MaterialiseInputsAsync(
            folders, [new StepRequestInput("sources", ArtefactKinds.TherionOutput, path, blob.Sha256, blob.SizeBytes)], store,
            TestContext.Current.CancellationToken));

        e.Code.ShouldBe(PipelineFailureSentences.InputRefused);
    }

    [Fact]
    public async Task An_input_no_longer_stored_fails_as_missing()
    {
        var e = await Should.ThrowAsync<StepFolderException>(() => StepFolders.MaterialiseInputsAsync(
            folders, [new StepRequestInput("sources", ArtefactKinds.TherionOutput, "a.th", new string('a', 64), 4)], store,
            TestContext.Current.CancellationToken));

        e.Code.ShouldBe(PipelineFailureSentences.InputMissing);
    }

    [Fact]
    public void A_link_anywhere_among_the_inputs_is_refused_and_none_passes()
    {
        var deep = Directory.CreateDirectory(Path.Combine(folders.Input, "sources", "a", "b", "c")).FullName;
        File.WriteAllText(Path.Combine(deep, "plain.th"), "x");
        Should.NotThrow(() => StepFolders.AssertNoLinks(folders.Input));

        CreateLink(Path.Combine(deep, "elsewhere"), root, directory: true);

        Should.Throw<StepFolderException>(() => StepFolders.AssertNoLinks(folders.Input))
            .Code.ShouldBe(PipelineFailureSentences.InputRefused);
    }

    [Fact]
    public void A_link_to_a_file_among_the_inputs_is_refused()
    {
        var outside = Path.Combine(root, "secret.txt");
        File.WriteAllText(outside, "x");
        Directory.CreateDirectory(Path.Combine(folders.Input, "sources"));
        CreateLink(Path.Combine(folders.Input, "sources", "a.th"), outside, directory: false);

        Should.Throw<StepFolderException>(() => StepFolders.AssertNoLinks(folders.Input))
            .Code.ShouldBe(PipelineFailureSentences.InputRefused);
    }

    [Fact]
    public async Task Named_outputs_are_stored_and_others_ignored()
    {
        var report = Write("report.txt", "made");
        var first = Write("set/1.txt", "one");
        var second = Write("set/2.txt", "two");
        Write("scratch.tmp", "ignored");

        var check = await Check([Out(One, report), Out(Many, first), Out(Many, second)], [One, Many, Maybe]);

        check.Check.ShouldBe(OutputCheck.Good);
        check.Outputs.Select(o => (o.Port, o.Path)).ShouldBe([("report", "report.txt"), ("files", "set/1.txt"), ("files", "set/2.txt")]);
        check.Outputs.ShouldAllBe(o => store.Exists(o.Sha256));
        check.Outputs[0].Sha256.ShouldBe(Sha("made"));
        check.Outputs[0].SizeBytes.ShouldBe(4);
    }

    [Theory]
    [InlineData("../climbs.txt")]
    [InlineData("/abs.txt")]
    [InlineData("a\\b.txt")]
    [InlineData("./a.txt")]
    [InlineData("a//b.txt")]
    [InlineData("result.json")]
    [InlineData("")]
    public async Task An_output_path_not_in_normal_form_is_refused(string path)
    {
        Write("a.txt", "x");
        Write("a/b.txt", "x");
        Write("b.txt", "x");

        var check = await Check([new StepResultOutput("report", path, Sha("x"), 1)], [One]);

        check.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputRefused);
        check.Outputs.ShouldBeEmpty();
    }

    [Fact]
    public async Task The_same_file_named_twice_on_a_port_is_refused()
    {
        var file = Write("set/1.txt", "one");

        var check = await Check([Out(Many, file), Out(Many, file)], [Many]);

        check.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputRefused);
    }

    [Fact]
    public async Task An_output_on_a_port_the_step_does_not_have_is_refused()
    {
        var file = Write("a.txt", "x");

        var check = await Check([Out(new StepPort("invented", ArtefactKinds.TherionOutput), file)], [One]);

        check.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputRefused);
    }

    [Fact]
    public async Task Two_files_on_a_port_that_takes_one_are_refused()
    {
        var a = Write("a.txt", "a");
        var b = Write("b.txt", "b");

        var check = await Check([Out(One, a), Out(One, b)], [One]);

        check.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputRefused);
    }

    [Fact]
    public async Task A_missing_output_and_an_unwritten_required_port_are_mismatches_and_an_optional_port_may_stay_empty()
    {
        var gone = await Check([new StepResultOutput("report", "gone.txt", Sha("x"), 1)], [One]);
        gone.Check.ProblemCode.ShouldBe(PipelineFailureSentences.ArtefactMismatch);

        var nothing = await Check([], [One]);
        nothing.Check.ProblemCode.ShouldBe(PipelineFailureSentences.ArtefactMismatch);

        var optional = await Check([], [Maybe]);
        optional.Check.ShouldBe(OutputCheck.Good);
    }

    [Fact]
    public async Task An_output_of_another_size_or_content_than_said_is_a_mismatch()
    {
        var file = Write("a.txt", "four");

        var size = await Check([Out(One, file) with { SizeBytes = 5 }], [One]);
        size.Check.ProblemCode.ShouldBe(PipelineFailureSentences.ArtefactMismatch);

        var hash = await Check([Out(One, file) with { Sha256 = Sha("five") }], [One]);
        hash.Check.ProblemCode.ShouldBe(PipelineFailureSentences.ArtefactMismatch);
    }

    [Fact]
    public async Task A_link_named_as_an_output_is_refused_and_not_followed()
    {
        var outside = Path.Combine(root, "secret.txt");
        File.WriteAllText(outside, "secret");
        CreateLink(Path.Combine(folders.Output, "a.txt"), outside, directory: false);

        var check = await Check([new StepResultOutput("report", "a.txt", Sha("secret"), 6)], [One]);

        check.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputRefused);
        store.Exists(Sha("secret")).ShouldBeFalse();
    }

    [Fact]
    public async Task An_output_behind_a_linked_folder_is_refused_and_not_followed()
    {
        var outside = Directory.CreateDirectory(Path.Combine(root, "outside")).FullName;
        File.WriteAllText(Path.Combine(outside, "a.txt"), "secret");
        CreateLink(Path.Combine(folders.Output, "via"), outside, directory: true);

        var check = await Check([new StepResultOutput("report", "via/a.txt", Sha("secret"), 6)], [One]);

        check.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputRefused);
        store.Exists(Sha("secret")).ShouldBeFalse();
    }

    [Fact]
    public async Task A_folder_named_as_an_output_is_refused()
    {
        Directory.CreateDirectory(Path.Combine(folders.Output, "dir"));

        var check = await Check([new StepResultOutput("report", "dir", Sha("x"), 1)], [One]);

        check.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputRefused);
    }

    [Fact(Timeout = 20_000)]
    public async Task A_fifo_named_as_an_output_is_refused_without_blocking()
    {
        var fifo = MakeFifo(Path.Combine(folders.Output, "pipe.txt"));

        // Opening a FIFO to read blocks until a writer comes, which a gone step never does; the
        // check runs on a thread of its own so a regression fails this test rather than hanging it.
        var check = await Task.Run(() => Check([new StepResultOutput("report", "pipe.txt", Sha(""), 0)], [One]))
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        check.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputRefused);
        File.Exists(fifo).ShouldBeTrue();
    }

    [Fact(Timeout = 20_000)]
    public async Task A_fifo_as_the_result_is_unreadable_without_blocking()
    {
        MakeFifo(Path.Combine(folders.Output, StepContract.ResultFile));

        var (reading, result) = await Task.Run(() => StepFolders.ReadResultAsync(folders, attemptId, null, TestContext.Current.CancellationToken))
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        reading.ShouldBe(ResultReading.Unreadable);
        result.ShouldBeNull();
    }

    [Fact]
    public async Task An_output_left_read_only_is_refused_and_its_mode_is_left_as_it_was()
    {
        // A read-only file may be another name of a file outside the step's folder, a hard link:
        // making it writable to open it would change that file's mode too.
        var file = Path.Combine(folders.Output, Write("ro.txt", "kept"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows opens a file for reading alone, read-only or not.");
        }
        else
        {
            const UnixFileMode readOnly = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
            File.SetUnixFileMode(file, readOnly);

            UntrustedFiles.OpenRegularFile(file).ShouldBeNull();
            var check = await Check([Out(One, "ro.txt")], [One]);

            check.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputRefused);
            File.GetUnixFileMode(file).ShouldBe(readOnly);
        }
    }

    [Fact]
    public void An_attempts_folder_is_removed_whole_with_folders_the_step_made_unreadable_and_links_not_followed()
    {
        var keptElsewhere = Directory.CreateDirectory(Path.Combine(root, "kept-elsewhere")).FullName;
        File.WriteAllText(Path.Combine(keptElsewhere, "kept.txt"), "kept");
        Write("locked/inner/file.txt", "x");
        Write("readonly/file.txt", "x");
        CreateLink(Path.Combine(folders.Output, "via"), keptElsewhere, directory: true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path.Combine(folders.Output, "locked", "inner"), UnixFileMode.None);
            File.SetUnixFileMode(Path.Combine(folders.Output, "locked"), UnixFileMode.None);
            File.SetUnixFileMode(Path.Combine(folders.Output, "readonly"), UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        StepFolders.Delete(folders);

        Directory.Exists(folders.Root).ShouldBeFalse();
        File.ReadAllText(Path.Combine(keptElsewhere, "kept.txt")).ShouldBe("kept");
    }

    [Fact]
    public void A_folder_nested_past_the_longest_path_is_removed_whole()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("The nesting is built with the Linux limits on a path in mind.");
        }

        // Two chains each short of the limit, one moved to the end of the other: a path of about
        // 7,000 bytes, which no call that takes a full path can reach.
        var name = new string('n', 200);
        var first = Path.Combine([folders.Output, "deep", .. Enumerable.Repeat(name, 17)]);
        var second = Path.Combine([folders.Output, "deeper", .. Enumerable.Repeat(name, 17)]);
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(second, "bottom.txt"), "x");
        Directory.Move(Path.Combine(folders.Output, "deeper"), Path.Combine(first, "deeper"));

        StepFolders.Delete(folders);

        Directory.Exists(folders.Root).ShouldBeFalse();
    }

    [Fact]
    public async Task One_output_above_its_bound_and_outputs_above_their_sum_are_too_large()
    {
        var a = Write("a.txt", "12345");
        var b = Write("b.txt", "67890");

        var single = await Check([Out(Many, a)], [Many], new StepLimits(100, 4, 10));
        single.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputTooLarge);

        var together = await Check([Out(Many, a), Out(Many, b)], [Many], new StepLimits(8, 5, 10));
        together.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputTooLarge);

        var fits = await Check([Out(Many, a), Out(Many, b)], [Many], new StepLimits(10, 5, 10));
        fits.Check.ShouldBe(OutputCheck.Good);
    }

    [Fact]
    public async Task More_files_than_a_step_may_write_are_too_large()
    {
        var outputs = new List<StepResultOutput>();
        for (var i = 0; i <= StepContract.MaxOutputFiles; i++)
        {
            outputs.Add(Out(Many, Write($"many/{i}.txt", "x")));
        }

        var over = await Check(outputs, [Many]);
        over.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputTooLarge);

        var atTheBound = await Check(outputs[..StepContract.MaxOutputFiles], [Many]);
        atTheBound.Check.ShouldBe(OutputCheck.Good);
        atTheBound.Outputs.Count.ShouldBe(StepContract.MaxOutputFiles);
    }

    [Fact]
    public async Task A_result_naming_another_attempt_or_not_valid_is_not_believed()
    {
        var ct = TestContext.Current.CancellationToken;
        (await StepFolders.ReadResultAsync(folders, attemptId, null, ct)).Reading.ShouldBe(ResultReading.Missing);

        await File.WriteAllTextAsync(ResultPath, "{ not json", ct);
        (await StepFolders.ReadResultAsync(folders, attemptId, null, ct)).Reading.ShouldBe(ResultReading.Unreadable);

        await File.WriteAllTextAsync(ResultPath, StepContract.ToJson(Result(Guid.NewGuid())), ct);
        (await StepFolders.ReadResultAsync(folders, attemptId, null, ct)).Reading.ShouldBe(ResultReading.WrongAttempt);

        await File.WriteAllTextAsync(ResultPath, StepContract.ToJson(Result(attemptId)), ct);
        var (reading, result) = await StepFolders.ReadResultAsync(folders, attemptId, null, ct);
        reading.ShouldBe(ResultReading.Valid);
        result.ShouldNotBeNull().Status.ShouldBe(StepContract.StatusOk);
    }

    [Theory]
    [InlineData("a member the schema does not have")]
    [InlineData("a status not among the four")]
    [InlineData("a path of 261 characters")]
    [InlineData("2,001 outputs")]
    [InlineData("an output member the schema does not have")]
    public async Task A_result_the_schema_refuses_is_unreadable(string what)
    {
        var ct = TestContext.Current.CancellationToken;
        var output = new StepResultOutput("report", "a.txt", Sha("x"), 1);
        var document = JsonNode.Parse(StepContract.ToJson(Result(attemptId) with { Outputs = [output] }))!.AsObject();
        switch (what)
        {
            case "a member the schema does not have":
                document["invented"] = true;
                break;
            case "a status not among the four":
                document["status"] = "done";
                break;
            case "a path of 261 characters":
                document["outputs"]![0]!["path"] = new string('a', 261);
                break;
            case "2,001 outputs":
                document["outputs"] = new JsonArray([.. Enumerable.Range(0, StepContract.MaxOutputFiles + 1)
                    .Select(i => JsonNode.Parse(JsonSerializer.Serialize(new { port = "report", path = $"f{i}.txt", sha256 = Sha("x"), sizeBytes = 1 })))]);
                break;
            case "an output member the schema does not have":
                document["outputs"]![0]!["invented"] = 1;
                break;
        }

        // The same document without the change is believed, so the change is what is refused.
        await File.WriteAllTextAsync(ResultPath, StepContract.ToJson(Result(attemptId) with { Outputs = [output] }), ct);
        (await StepFolders.ReadResultAsync(folders, attemptId, null, ct)).Reading.ShouldBe(ResultReading.Valid);

        await File.WriteAllTextAsync(ResultPath, document.ToJsonString(), ct);
        (await StepFolders.ReadResultAsync(folders, attemptId, null, ct)).Reading.ShouldBe(ResultReading.Unreadable);
    }

    [Fact]
    public async Task A_result_that_is_a_link_is_unreadable_and_its_target_is_not_read()
    {
        var ct = TestContext.Current.CancellationToken;
        var outside = Path.Combine(root, "result-elsewhere.json");
        await File.WriteAllTextAsync(outside, StepContract.ToJson(Result(attemptId)), ct);
        CreateLink(ResultPath, outside, directory: false);

        (await StepFolders.ReadResultAsync(folders, attemptId, null, ct)).Reading.ShouldBe(ResultReading.Unreadable);
    }

    [Fact]
    public async Task A_dangling_link_named_as_an_output_is_refused_as_a_link()
    {
        CreateLink(Path.Combine(folders.Output, "gone.txt"), Path.Combine(root, "never-there.txt"), directory: false);

        var check = await Check([new StepResultOutput("report", "gone.txt", Sha("x"), 1)], [One]);

        check.Check.ProblemCode.ShouldBe(PipelineFailureSentences.OutputRefused);
    }

    [Fact]
    public async Task A_result_above_a_mebibyte_or_with_too_much_data_is_unreadable()
    {
        var ct = TestContext.Current.CancellationToken;
        await File.WriteAllTextAsync(ResultPath, new string(' ', StepContract.MaxResultBytes) + StepContract.ToJson(Result(attemptId)), ct);
        (await StepFolders.ReadResultAsync(folders, attemptId, null, ct)).Reading.ShouldBe(ResultReading.Unreadable);

        var data = JsonDocument.Parse(JsonSerializer.Serialize(new { blob = new string('x', StepContract.MaxDataBytes) })).RootElement;
        (await StepFolders.ReadResultAsync(folders, attemptId, Result(attemptId) with { Data = data }, ct)).Reading.ShouldBe(ResultReading.Unreadable);
    }

    private string ResultPath => Path.Combine(folders.Output, StepContract.ResultFile);

    private StepResult Result(Guid attempt) =>
        new(StepContract.ResultSchema, attempt, StepContract.StatusOk, null, null, [], new StepTool("test", "1"), null);

    private Task<OutputCheckResult> Check(IReadOnlyList<StepResultOutput> outputs, IReadOnlyList<StepPort> ports, StepLimits? limits = null) =>
        StepFolders.CheckAndStoreAsync(folders.Output, Result(attemptId) with { Outputs = outputs }, ports, limits ?? Generous, store, TestContext.Current.CancellationToken);

    private string Write(string relative, string content)
    {
        var full = Path.Combine([folders.Output, .. relative.Split('/')]);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return relative;
    }

    /// <summary>What an honest step would say of a file it wrote under <c>out/</c>.</summary>
    private StepResultOutput Out(StepPort port, string relative)
    {
        var bytes = File.ReadAllBytes(Path.Combine([folders.Output, .. relative.Split('/')]));
        return new(port.Name, relative, Convert.ToHexStringLower(SHA256.HashData(bytes)), bytes.Length);
    }

    private static string Sha(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private static void CreateLink(string path, string target, bool directory)
    {
        try
        {
            if (directory)
            {
                Directory.CreateSymbolicLink(path, target);
            }
            else
            {
                File.CreateSymbolicLink(path, target);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Links were not exercised: this host refuses to create a symbolic link. ({e.GetType().Name})");
        }
    }

    private static string MakeFifo(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Windows has no FIFOs among files.");
        }

        using var mkfifo = Process.Start(new ProcessStartInfo("mkfifo", [path]) { UseShellExecute = false })
            ?? throw new InvalidOperationException("mkfifo did not start.");
        mkfifo.WaitForExit(10_000).ShouldBeTrue();
        mkfifo.ExitCode.ShouldBe(0);
        return path;
    }
}
