// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Api.Tests;

/// <summary>
/// The reader of a progress file written where a step or a compile service could write anything:
/// only an ordinary file, reached through no link, small, valid and naming the attempt is read, and
/// a stage code it does not know is dropped with the fraction kept. The files are invented.
/// </summary>
public sealed class StepFoldersProgressTests : IDisposable
{
    private static readonly Guid Attempt = Guid.Parse("0b9f1c55-7a43-4d2e-9a61-3f0c2d8e4b17");
    private readonly string root = Path.Combine(TestScratch.Root, $"silexgis-test-progress-{Guid.NewGuid():N}");

    public StepFoldersProgressTests() => Directory.CreateDirectory(root);

    private string FilePath => Path.Combine(root, StepContract.ProgressFile);

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_valid_file_naming_the_attempt_is_read_with_the_servers_words_for_its_code()
    {
        Write(Attempt, 0.4, StepProgressCodes.CompileCalculating);

        var progress = StepFolders.ReadProgress(FilePath, Attempt).ShouldNotBeNull();

        progress.Fraction.ShouldBe(0.4);
        progress.Code.ShouldBe(StepProgressCodes.CompileCalculating);
        progress.Message.ShouldBe(StepProgressCodes.Words(StepProgressCodes.CompileCalculating));
    }

    [Fact]
    public void A_code_it_does_not_know_is_dropped_and_the_fraction_kept()
    {
        Write(Attempt, 0.7, "compile.made-up-stage");

        var progress = StepFolders.ReadProgress(FilePath, Attempt).ShouldNotBeNull();

        progress.Fraction.ShouldBe(0.7);
        progress.Code.ShouldBeNull();
    }

    [Fact]
    public void A_file_naming_another_attempt_is_not_read()
    {
        Write(Guid.NewGuid(), 0.4, StepProgressCodes.CompileCalculating);

        StepFolders.ReadProgress(FilePath, Attempt).ShouldBeNull();
    }

    [Fact]
    public void A_file_with_text_the_schema_does_not_know_is_not_read()
    {
        File.WriteAllText(FilePath,
            $"{{\"schema\":\"{StepContract.ProgressSchema}\",\"attemptId\":\"{Attempt}\",\"at\":\"2026-01-01T00:00:00Z\",\"message\":\"invented words\"}}");

        StepFolders.ReadProgress(FilePath, Attempt).ShouldBeNull();
    }

    [Fact]
    public void A_file_past_its_size_is_not_read()
    {
        var padding = new string(' ', StepContract.MaxProgressBytes);
        File.WriteAllText(FilePath, StepContract.ToJson(Progress(Attempt, 0.4, null)) + padding);

        StepFolders.ReadProgress(FilePath, Attempt).ShouldBeNull();
    }

    [Fact]
    public void A_link_at_the_files_name_is_not_followed()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Links need privileges on Windows.");
        }

        var elsewhere = Path.Combine(root, "elsewhere.json");
        File.WriteAllText(elsewhere, StepContract.ToJson(Progress(Attempt, 0.4, null)));
        File.CreateSymbolicLink(FilePath, elsewhere);

        StepFolders.ReadProgress(FilePath, Attempt).ShouldBeNull();
    }

    [Fact]
    public void No_file_reads_as_nothing()
    {
        StepFolders.ReadProgress(FilePath, Attempt).ShouldBeNull();
    }

    private static StepProgressFile Progress(Guid attempt, double fraction, string? code) =>
        new(StepContract.ProgressSchema, attempt, fraction, code, DateTimeOffset.UnixEpoch.AddDays(20000));

    private void Write(Guid attempt, double fraction, string? code) =>
        File.WriteAllText(FilePath, StepContract.ToJson(Progress(attempt, fraction, code)));
}
