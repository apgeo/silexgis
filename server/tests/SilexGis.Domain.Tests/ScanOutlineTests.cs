// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using Shouldly;
using SilexGis.Domain.Scans;

namespace SilexGis.Domain.Tests;

/// <summary>
/// The outline of a scan is written by a worker nobody trusts: a good one is read whole, and every
/// way of being wrong refuses the file.
/// </summary>
public class ScanOutlineTests
{
    private static readonly ScanRecipe Tiling = new([
        ScanRecipes.StepWithDefaults(new PointCloudInspectStep()),
        ScanRecipes.StepWithDefaults(new Py3dtilesTileStep()),
    ], DisplayChosen: true);

    private static readonly int[] TwoCells = [0, 100, -200, 50_000_000, -50_000_000, 7];

    [Fact]
    public async Task A_good_outline_is_read_with_its_base_its_cell_and_every_point()
    {
        var (outline, problem) = await ReadAsync(File(TwoCells));

        problem.ShouldBeNull();
        outline.ShouldNotBeNull();
        outline.Base.ShouldBe((1000.5, -2000.25, 300));
        outline.CellM.ShouldBe(0.1);
        outline.Count.ShouldBe(2);
        outline.Millimetres.ToArray().ShouldBe(TwoCells);
        (await ProblemAsync(File(TwoCells))).ShouldBeNull();
    }

    [Fact]
    public async Task An_outline_longer_than_one_block_is_read_to_its_end()
    {
        var many = Enumerable.Range(0, 30_000).ToArray();

        var (outline, problem) = await ReadAsync(File(many));

        problem.ShouldBeNull();
        outline!.Count.ShouldBe(10_000);
        outline.Millimetres.ToArray().ShouldBe(many);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("headerOnly")]
    [InlineData("magic")]
    [InlineData("noCells")]
    [InlineData("fewerThanItSays")]
    [InlineData("moreThanItSays")]
    [InlineData("oneByteMore")]
    [InlineData("countOverTheLimit")]
    [InlineData("baseNotANumber")]
    [InlineData("baseInfinite")]
    [InlineData("baseBeyondTheEarth")]
    [InlineData("cellNotANumber")]
    [InlineData("cellNothing")]
    [InlineData("cellBelowNothing")]
    [InlineData("cellTooLarge")]
    [InlineData("pointTooFar")]
    [InlineData("pointTooFarTheOtherWay")]
    [InlineData("smallestNumber")]
    public async Task One_bad_value_refuses_the_file(string wrong)
    {
        var file = File(TwoCells);
        file = wrong switch
        {
            "empty" => [],
            "headerOnly" => file[..ScanOutline.HeaderBytes],
            "noCells" => File([]),
            "fewerThanItSays" => file[..^ScanOutline.CellBytes],
            "moreThanItSays" => [.. file, .. new byte[ScanOutline.CellBytes]],
            "oneByteMore" => [.. file, 0],
            _ => file,
        };
        switch (wrong)
        {
            case "magic":
                file[7] = (byte)'2';
                break;
            case "countOverTheLimit":
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(40), uint.MaxValue);
                break;
            case "baseNotANumber":
                BinaryPrimitives.WriteDoubleLittleEndian(file.AsSpan(8), double.NaN);
                break;
            case "baseInfinite":
                BinaryPrimitives.WriteDoubleLittleEndian(file.AsSpan(16), double.NegativeInfinity);
                break;
            case "baseBeyondTheEarth":
                BinaryPrimitives.WriteDoubleLittleEndian(file.AsSpan(24), 1e12);
                break;
            case "cellNotANumber":
                BinaryPrimitives.WriteDoubleLittleEndian(file.AsSpan(32), double.NaN);
                break;
            case "cellNothing":
                BinaryPrimitives.WriteDoubleLittleEndian(file.AsSpan(32), 0);
                break;
            case "cellBelowNothing":
                BinaryPrimitives.WriteDoubleLittleEndian(file.AsSpan(32), -0.1);
                break;
            case "cellTooLarge":
                BinaryPrimitives.WriteDoubleLittleEndian(file.AsSpan(32), 0.8);
                break;
            case "pointTooFar":
                BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(ScanOutline.HeaderBytes + 12), 50_000_001);
                break;
            case "pointTooFarTheOtherWay":
                BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(ScanOutline.HeaderBytes + 16), -50_000_001);
                break;
            case "smallestNumber":
                BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(ScanOutline.HeaderBytes), int.MinValue);
                break;
        }

        var (outline, problem) = await ReadAsync(file);
        outline.ShouldBeNull();
        problem.ShouldNotBeNullOrWhiteSpace();
        (await ProblemAsync(file)).ShouldBe(problem);
    }

    /// <summary>The length comes from the storage and the bytes from the file: they may disagree.</summary>
    [Fact]
    public async Task A_file_that_ends_before_its_length_is_refused()
    {
        var file = File(TwoCells);
        foreach (var kept in new[] { 10, ScanOutline.HeaderBytes, file.Length - 1 })
        {
            using var stream = new MemoryStream(file[..kept]);
            var (outline, problem) = await ScanOutline.ReadAsync(stream, file.Length, CancellationToken.None);
            outline.ShouldBeNull();
            problem.ShouldNotBeNull();
        }
    }

    /// <summary>
    /// A file that says it is of a size no outline has is refused by its length, before one byte of
    /// it is read: the stream here would throw.
    /// </summary>
    [Fact]
    public async Task A_file_too_large_to_be_an_outline_is_refused_unread()
    {
        ScanOutline.MaxBytes.ShouldBe(48_000_044);
        ScanOutline.MaxBytes.ShouldBeLessThan(ScanStorageNeeds.OutlineBytes);

        await using var unread = new ClosedStream();
        var (outline, problem) = await ScanOutline.ReadAsync(unread, ScanOutline.MaxBytes + 1, CancellationToken.None);

        outline.ShouldBeNull();
        problem.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(0.1, 0.1, true)]
    [InlineData(0.1, 0.2, true)]
    [InlineData(0.1, 0.4, true)]
    [InlineData(0.1, 0.3, false)]
    [InlineData(0.1, 0.05, false)]
    [InlineData(0.2, 0.1, false)]
    [InlineData(0.5, 0.5, true)]
    public async Task A_worker_may_only_have_doubled_the_cell_it_was_asked_for(double asked, double made, bool taken)
    {
        using var stream = new MemoryStream(File(TwoCells, made));
        var problem = await ScanOutline.ProblemOfAsync(stream, stream.Length, asked, CancellationToken.None);
        (problem is null).ShouldBe(taken);
    }

    [Fact]
    public void Asking_for_an_outline_keeps_every_other_step_and_marks_none_to_be_done_again()
    {
        var plain = Tiling;

        var asked = PointCloudRecipes.WithOutline(plain);

        asked.Steps.Select(s => s.StepId).ShouldBe([.. plain.Steps.Select(s => s.StepId), PointCloudOutlineStep.StepId]);
        asked.RerunFrom.ShouldBeNull();
        asked.Steps.ShouldAllBe(s => asked.MayReuse(s.StepId));
        PointCloudRecipes.WithOutline(asked).Steps.Count(s => s.StepId == PointCloudOutlineStep.StepId).ShouldBe(1);

        // It survives the upload's options document, which carries it to the run.
        ScanRecipes.FromOptionsJson(ScanRecipes.ToOptionsJson(asked))!.Steps.Select(s => s.StepId)
            .ShouldContain(PointCloudOutlineStep.StepId);

        PointCloudRecipes.WithoutOutline(asked).Steps.Select(s => s.StepId).ShouldBe(plain.Steps.Select(s => s.StepId));
    }

    /// <summary>Each of the two belongs to the run that was asked for it, and to no other.</summary>
    [Fact]
    public void An_outline_and_a_surface_are_never_asked_for_by_the_same_run()
    {
        var plain = Tiling;
        var request = new ScanSurfaceRequest(Guid.NewGuid(), Guid.NewGuid());

        var surface = PointCloudRecipes.WithSurface(PointCloudRecipes.WithOutline(plain), request);
        surface.Steps.Select(s => s.StepId).ShouldNotContain(PointCloudOutlineStep.StepId);

        var outline = PointCloudRecipes.WithOutline(PointCloudRecipes.WithSurface(plain, request));
        outline.Steps.Select(s => s.StepId).ShouldNotContain(MeshSurfaceStep.StepId);
        outline.Surface.ShouldBeNull();
        outline.RerunFrom.ShouldBeNull();
    }

    [Fact]
    public void An_outline_is_allowed_its_largest_size_whatever_the_cloud_weighs()
    {
        ScanStorageNeeds.For(PointCloudOutlineStep.StepId, 5_000_000_000, null, null)
            .ShouldBe(new ScanStepNeed(ScanStorageNeeds.OutlineBytes, 5_000_000_000 + ScanStorageNeeds.OutlineBytes));
    }

    private static byte[] File(int[] millimetres, double cellM = 0.1)
    {
        var file = new byte[ScanOutline.HeaderBytes + (millimetres.Length * 4)];
        "SXOUTL01"u8.CopyTo(file);
        BinaryPrimitives.WriteDoubleLittleEndian(file.AsSpan(8), 1000.5);
        BinaryPrimitives.WriteDoubleLittleEndian(file.AsSpan(16), -2000.25);
        BinaryPrimitives.WriteDoubleLittleEndian(file.AsSpan(24), 300);
        BinaryPrimitives.WriteDoubleLittleEndian(file.AsSpan(32), cellM);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(40), (uint)(millimetres.Length / 3));
        for (var i = 0; i < millimetres.Length; i++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(ScanOutline.HeaderBytes + (i * 4)), millimetres[i]);
        }

        return file;
    }

    private static async Task<(ScanOutline? Outline, string? Problem)> ReadAsync(byte[] file)
    {
        using var stream = new MemoryStream(file);
        return await ScanOutline.ReadAsync(stream, file.Length, CancellationToken.None);
    }

    private static async Task<string?> ProblemAsync(byte[] file)
    {
        using var stream = new MemoryStream(file);
        return await ScanOutline.ProblemOfAsync(stream, file.Length, 0.1, CancellationToken.None);
    }

    private sealed class ClosedStream : MemoryStream
    {
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Read.");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Read.");
    }
}
