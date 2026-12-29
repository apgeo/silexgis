// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.GroundSearch;
using SilexGis.Domain.Potential;
using SilexGis.Domain.Tests;
using SilexGis.Infrastructure.Analysis;
using SilexGis.Infrastructure.Surveys;
using SilexGis.Infrastructure.TerrainSearches;

namespace SilexGis.Api.Tests;

/// <summary>What crosses to the analysis program and back when the ground is filled, on made-up ground.</summary>
[Collection(RasterScratchCollection.Name)]
public sealed class GroundFillingTests : IDisposable
{
    private readonly string directory = Path.Combine(TestScratch.Root, $"silexgis-fill-{Guid.NewGuid():N}");

    public GroundFillingTests() => Directory.CreateDirectory(directory);

    public void Dispose()
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task The_program_is_handed_heights_at_a_place_that_is_not_theirs_and_gives_back_areas()
    {
        var tools = new FillingWhiteboxTools();
        var grid = InventedGround.Grid(40, 30, 2d);
        var ground = InventedGround.Surface(grid, (c, r) =>
            c is >= 30 and < 33 && r is >= 3 and < 6 ? double.NaN : 100d + InventedGround.Cone(c, r, 15, 15, 8, 4));

        var made = await Filling(tools).FillAsync(directory, grid, ground, withDrainage: true, CancellationToken.None);

        tools.Ran.ShouldBe([GroundFilling.FillTool, GroundFilling.DrainageTool]);
        tools.HandedOrigin.ShouldBe((500_000d, 1_000_000d));
        made.FilledM.ShouldBe(InventedGround.Filled(grid, ground));
        made.ToolVersion.ShouldBe(FillingWhiteboxTools.FakeVersion);
        made.DrainedM2.ShouldNotBeNull();
        float.IsNaN(made.FilledM[grid.IndexOf(31, 4)]).ShouldBeTrue();
        // A lone cell drains its own four square metres.
        made.DrainedM2[grid.IndexOf(1, 1)].ShouldBe(4f, 1e-3f);
        made.DrainedM2[grid.IndexOf(15, 15)].ShouldBeGreaterThan(400f);
    }

    [Fact]
    public async Task Water_is_not_asked_for_unless_wanted()
    {
        var tools = new FillingWhiteboxTools();
        var grid = InventedGround.Grid(20, 20);

        var made = await Filling(tools).FillAsync(
            directory, grid, InventedGround.Surface(grid, (_, _) => 5d), withDrainage: false, CancellationToken.None);

        made.DrainedM2.ShouldBeNull();
        tools.Ran.ShouldBe([GroundFilling.FillTool]);
    }

    [Fact]
    public async Task Each_way_the_program_can_fail_is_told_apart_without_repeating_what_it_said()
    {
        var grid = InventedGround.Grid(20, 20);
        var ground = InventedGround.Surface(grid, (_, _) => 5d);

        (await FailureAsync(new FillingWhiteboxTools { IsAvailable = false })).Code
            .ShouldBe(TerrainSearchFailures.AnalysisUnavailable);
        (await FailureAsync(new FillingWhiteboxTools { FailWith = new TimeoutException("/srv/secret") })).Code
            .ShouldBe(TerrainSearchFailures.AnalysisTimedOut);
        var broken = await FailureAsync(new FakeWhiteboxTools { FailWith = 101 });
        broken.Code.ShouldBe(TerrainSearchFailures.Failed);
        broken.Message.ShouldNotContain(directory);

        Task<TerrainSearchException> FailureAsync(IWhiteboxTools tools) =>
            Should.ThrowAsync<TerrainSearchException>(
                () => Filling(tools).FillAsync(directory, grid, ground, false, CancellationToken.None));
    }

    [Fact]
    public async Task A_run_the_programs_own_threads_stopped_is_tried_again()
    {
        var tools = new FillingWhiteboxTools { Stumbles = 2 };
        var grid = InventedGround.Grid(20, 20);
        var ground = InventedGround.Surface(grid, (c, r) => 5d + InventedGround.Cone(c, r, 10, 10, 6, 3));

        var made = await Filling(tools).FillAsync(directory, grid, ground, withDrainage: false, CancellationToken.None);

        made.FilledM.ShouldBe(InventedGround.Filled(grid, ground));
        tools.Ran.ShouldBe([GroundFilling.FillTool, GroundFilling.FillTool, GroundFilling.FillTool]);
    }

    [Fact]
    public async Task The_tries_together_stay_inside_the_time_one_run_is_given()
    {
        var limit = TimeSpan.FromMilliseconds(500);
        var tools = new FillingWhiteboxTools { Stumbles = 100, StumbleAfter = TimeSpan.FromMilliseconds(200) };
        WhiteboxArgument[] arguments = [WhiteboxArgument.Input("dem", "in.tif"), WhiteboxArgument.Output("output", "out.tif")];

        await Should.ThrowAsync<TimeoutException>(() => tools.RunSteadilyAsync(
            new WhiteboxRunRequest(directory, GroundFilling.FillTool, arguments, limit), CancellationToken.None));

        tools.Given[0].ShouldBe(limit);
        tools.Given.Count.ShouldBeInRange(2, 3);
        tools.Given.Zip(tools.Given.Skip(1)).ShouldAllBe(pair => pair.Second <= pair.First - tools.StumbleAfter + TimeSpan.FromMilliseconds(20));
    }

    [WhiteboxFact]
    public async Task The_real_program_fills_rough_ground_as_the_exact_method_does_and_gathers_all_its_water()
    {
        var grid = InventedGround.Grid(160, 120, 2d);
        var random = new Random(3);
        var ground = InventedGround.Surface(grid, (c, r) =>
            200d + (c * 0.05)
            + InventedGround.Cone(c, r, 50, 60, 30, 9)
            + Math.Max(-3d, InventedGround.Cone(c, r, 110, 60, 25, 12))
            + InventedGround.Cone(c, r, 118, 60, 5, 4)
            + InventedGround.Cone(c, r, 2, 20, 10, 6)
            + (random.NextDouble() * 0.3));
        var sandboxed = OperatingSystem.IsLinux() && ExecutableSearch.OnPath("bwrap") is not null;
        var options = Options.Create(new WhiteboxOptions
        {
            Mode = WhiteboxOptions.ModeLocal,
            WhiteboxPath = WhiteboxFactAttribute.Program ?? "",
            AllowUnsandboxed = !sandboxed,
        });
        var tools = new LocalWhiteboxTools(options, NullLogger<LocalWhiteboxTools>.Instance);
        tools.IsAvailable.ShouldBeTrue(tools.UnavailableReason);

        var made = await new GroundFilling(tools, options).FillAsync(
            directory, grid, ground, withDrainage: true, CancellationToken.None);

        var exact = InventedGround.Filled(grid, ground);
        for (var i = 0; i < exact.Length; i++)
        {
            made.FilledM[i].ShouldBe(exact[i], 1e-3f);
        }

        // Every drop ends in a cell it cannot leave, so what has gathered there is the whole ground.
        EntranceSigns.DrainedInto(grid, ground, made.DrainedM2!, [.. Enumerable.Range(0, grid.CellCount)])
            .ShouldBe(grid.CellCount * 4d, grid.CellCount * 4d * 1e-3);
    }

    private static GroundFilling Filling(IWhiteboxTools tools) => new(tools, Options.Create(new WhiteboxOptions()));
}
