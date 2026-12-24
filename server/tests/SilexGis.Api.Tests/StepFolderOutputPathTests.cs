// SPDX-License-Identifier: AGPL-3.0-or-later
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Pipelines;
using SilexGis.Infrastructure.Pipelines.Engine;

namespace SilexGis.Api.Tests;

/// <summary>
/// The one rule for the path of an output, whoever names it: a step's result, or a machine sending
/// a file. A path that is accepted lies under the outputs folder; every other is refused as it is,
/// never put right.
/// </summary>
public sealed class StepFolderOutputPathTests
{
    private static readonly string Root = Path.Combine(TestScratch.Root, "silexgis-test-outputpath", "out");

    [Theory]
    [InlineData("report.txt")]
    [InlineData("files/set/1.txt")]
    [InlineData("files/peștera/planul mare.pdf")]
    [InlineData("files/..hidden/a.txt")]
    [InlineData("files/result.json")]
    public void A_path_in_normal_form_lies_under_the_folder(string path)
    {
        var (full, refusal) = StepFolders.OutputPath(Root, path);

        refusal.ShouldBeNull();
        full.ShouldBe(Path.Combine([Path.GetFullPath(Root), .. path.Split('/')]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../out/a.txt")]
    [InlineData("files/../../a.txt")]
    [InlineData("files/../a.txt")]
    [InlineData("./a.txt")]
    [InlineData("files//a.txt")]
    [InlineData("files/")]
    [InlineData("/abs.txt")]
    [InlineData("files\\a.txt")]
    [InlineData("C:/a.txt")]
    [InlineData("files/a\0.txt")]
    [InlineData("result.json")]
    public void Any_other_path_is_refused_and_never_put_right(string? path)
    {
        var (full, refusal) = StepFolders.OutputPath(Root, path);

        full.ShouldBeNull();
        refusal.ShouldBe("has a path that is not in normal form");
    }

    [Fact]
    public void A_name_the_engine_reads_is_left_to_whoever_writes_the_file()
    {
        // The result's own name is the one the rule refuses; the others may lie in the folder, and it
        // is the writer of a file that must not be a step's outputs who is asked about them.
        StepFolders.OutputPath(Root, StepContract.ProgressFile).Refusal.ShouldBeNull();
        StepContract.IsEngineFile(StepContract.ProgressFile).ShouldBeTrue();
    }
}
