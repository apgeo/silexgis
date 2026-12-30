// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Scans;
using SilexGis.Domain.Surveys;
using SilexGis.Infrastructure.Jobs;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Scans;

namespace SilexGis.Api.Tests;

/// <summary>
/// How far apart a scan and a survey are, from the request to the figures: the scan prepared by its
/// own run the first time and not again, what is refused and why, when figures are out of date, what
/// becomes of a comparison whose scan could not be prepared, and that none of it is to be found
/// without the cave's exact location.
/// </summary>
/// <remarks>
/// The rock is an invented floor, sixty metres by ten, with a wall across it at thirty metres; the
/// survey is four invented stations standing at known heights over it. Nothing is a real cave.
/// </remarks>
public sealed class SurveyModelComparisonTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly ScanPlacement Truth = new(25.4472, 45.5312, 952, 40, ScanPlacementSource.Manual);

    /// <summary>On the floor, a metre over it, on it beyond the wall, and forty metres past the end of the scan.</summary>
    private static readonly (string Name, double X, double Y, double Z, SurveyStationFlags Flags)[] Stations =
    [
        ("st.1", 5, 5, 0, SurveyStationFlags.Underground),
        ("st.2", 20, 5, 1, SurveyStationFlags.Underground),
        ("st.3", 40, 5, 0, SurveyStationFlags.Underground),
        ("st.4", 100, 5, 0, SurveyStationFlags.Underground),
        ("st.5", 20, 5, 4, SurveyStationFlags.Surface),
    ];

    private static readonly (string From, string To, SurveyShotFlags Flags)[] Legs =
        [("st.1", "st.2", 0), ("st.2", "st.3", 0), ("st.3", "st.4", 0), ("st.4", "st.5", SurveyShotFlags.Surface)];

    private static readonly byte[] Rock = ScanBench.Outline([.. Floor(), .. Wall()], 0.2);

    private readonly string suffix = Guid.NewGuid().ToString("N")[..8];
    private byte[] outline = Rock;
    private ScanBench bench = null!;
    private HttpClient reader = null!;
    private Guid readerId;

    public async ValueTask InitializeAsync()
    {
        bench = await ScanBench.StartAsync(postgres, "cmp");
        bench.Worker.Answer = (directory, request) =>
        {
            if (request.GetProperty("step").GetString() != PointCloudOutlineStep.StepId)
            {
                return ScanBench.Answer(directory, request);
            }

            ScanBench.AnswerOutline(directory, outline);
            return Task.CompletedTask;
        };
        readerId = await AuthHelper.CreateUserAsync(bench.Factory, GlobalRoles.Viewer, $"cmp-read-{suffix}@t.local");
        reader = await AuthHelper.BearerClientAsync(bench.Factory, $"cmp-read-{suffix}@t.local");
    }

    public async ValueTask DisposeAsync() => await bench.DisposeAsync();

    [Fact]
    public async Task The_first_comparison_prepares_the_scan_and_the_next_only_compares()
    {
        var (caveId, uploadId, scanId, lineId) = await ReadyAsync();
        var notices = await bench.ReadAsync(db => db.Notifications.CountAsync());
        notices.ShouldBeGreaterThan(0, "its sender was told that the scan is ready");

        var asked = await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        asked.GetProperty("status").GetString().ShouldBe("pending");
        asked.GetProperty("lineModelId").GetGuid().ShouldBe(lineId);
        asked.GetProperty("lineName").GetString().ShouldBe("the survey");
        (await QueuedComparisonsAsync()).ShouldBeEmpty("it waits for the scan's run");

        await bench.RunAsync(uploadId);

        // Every step before it was kept, and the outline was asked for as the recipe has it.
        bench.Worker.Steps.ShouldBe([PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId, PointCloudOutlineStep.StepId]);
        bench.Worker.Requests[^1].GetProperty("parameters").GetProperty("cellCm").GetDouble().ShouldBe(10);
        (await bench.ShownAsync(uploadId)).GetProperty("status").GetString().ShouldBe("succeeded");
        (await bench.ReadAsync(db => db.Notifications.CountAsync())).ShouldBe(notices, "and is not told so again");
        await RunComparisonsAsync();

        var found = await OneAsync(bench.Owner, scanId, asked.GetProperty("id").GetGuid());
        var comparison = found.GetProperty("comparison");
        comparison.GetProperty("status").GetString().ShouldBe("done", found.ToString());
        comparison.GetProperty("age").GetString().ShouldBe("current");
        comparison.GetProperty("finishedAt").ValueKind.ShouldBe(JsonValueKind.String);
        var figures = comparison.GetProperty("figures");
        figures.GetProperty("stations").GetInt32().ShouldBe(4, "the one on the surface is not compared");
        figures.GetProperty("covered").GetInt32().ShouldBe(3);
        figures.GetProperty("halfM").ValueKind.ShouldBe(JsonValueKind.Null, "three are too few for a share");
        figures.GetProperty("worstStation").GetString().ShouldBe("st.2");
        figures.GetProperty("worstM").GetDouble().ShouldBe(1, 0.05);
        figures.GetProperty("cellM").GetDouble().ShouldBe(0.2);
        figures.GetProperty("legs").GetInt32().ShouldBe(3);
        figures.GetProperty("legsThrough").GetInt32().ShouldBe(1);
        var through = figures.GetProperty("through").EnumerateArray().ShouldHaveSingleItem();
        (through.GetProperty("from").GetString(), through.GetProperty("to").GetString()).ShouldBe(("st.2", "st.3"));
        figures.GetProperty("fitted").GetArrayLength().ShouldBe(0);
        found.GetProperty("stations").EnumerateArray().First().GetProperty("name").GetString().ShouldBe("st.2");
        found.GetProperty("stations").GetArrayLength().ShouldBe(3);

        // The list has the same figures and no stations.
        var listed = (await ListAsync(bench.Owner, scanId)).EnumerateArray().ShouldHaveSingleItem();
        listed.GetProperty("figures").ToString().ShouldBe(figures.ToString());

        // Asked again, nothing is prepared again and the answer is still one.
        await AcceptedAsync(await AskAsync(bench.Owner, scanId, lineId));
        (await ListAsync(bench.Owner, scanId)).EnumerateArray().ShouldHaveSingleItem()
            .GetProperty("figures").ValueKind.ShouldBe(JsonValueKind.Object, "the figures made before stay until there are others");
        await RunComparisonsAsync();
        bench.Worker.Steps.Count.ShouldBe(3);
        (await ListAsync(bench.Owner, scanId)).EnumerateArray().ShouldHaveSingleItem().GetProperty("status").GetString().ShouldBe("done");
    }

    [Fact]
    public async Task A_scan_with_an_outline_keeps_it_when_the_scan_is_processed_again()
    {
        var (_, uploadId, scanId, _) = await ComparedAsync();

        // A rerun asks for no outline, and the one there is still is of the cloud as it is.
        await bench.RerunAsync(uploadId, new { });
        await bench.RunAsync(uploadId);
        (await bench.RecipeAsync(uploadId)).Steps.ShouldNotContain(s => s.StepId == PointCloudOutlineStep.StepId);
        (await bench.ArtefactsAsync(uploadId)).Count(a => a.Kind == ScanArtifactKind.CloudOutline).ShouldBe(1);
        (await AgeAsync(scanId)).ShouldBe("current");
    }

    [Fact]
    public async Task Figures_of_a_scan_or_a_survey_that_changed_since_say_so()
    {
        var (_, uploadId, scanId, lineId) = await ComparedAsync();
        (await AgeAsync(scanId)).ShouldBe("current");

        await bench.PlaceAsync(scanId, Truth with { HeadingDeg = 41 });
        (await AgeAsync(scanId)).ShouldBe("scanMoved");
        await bench.PlaceAsync(scanId, Truth);
        (await AgeAsync(scanId)).ShouldBe("current", "moved back, it is where it was");

        await bench.ReadAsync(db => db.SurveyModels.Where(m => m.Id == lineId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.AnchorHeightM, 12.5)));
        (await AgeAsync(scanId)).ShouldBe("lineChanged");
        await bench.ReadAsync(db => db.SurveyModels.Where(m => m.Id == lineId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.AnchorHeightM, (double?)null)));

        // Read again by a newer reader, its stations may be others.
        await bench.ReadAsync(db => db.SurveyModels.Where(m => m.Id == lineId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ReaderVersion, 99)));
        (await AgeAsync(scanId)).ShouldBe("lineChanged");
        await bench.ReadAsync(db => db.SurveyModels.Where(m => m.Id == lineId)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.ReaderVersion, (int?)null)));

        // The cloud made again: its outline is of a cloud that is no more.
        await bench.ReadAsync(db => db.ScanArtifacts
            .Where(a => a.SurveyUploadId == uploadId && a.Kind == ScanArtifactKind.CloudOutline)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.InputArtifactIds, new[] { Guid.NewGuid() })));
        (await AgeAsync(scanId)).ShouldBe("scanReplaced");
    }

    [Fact]
    public async Task What_cannot_be_compared_is_refused_with_the_reason_and_starts_nothing()
    {
        var caveId = await bench.CreatePrivateCaveAsync();
        var (uploadId, scanId) = await bench.TiledScanAsync(caveId);

        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "scan_comparison.no_survey");
        var lineId = await LinePlotAsync(caveId);
        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "scan_comparison.not_placed");
        // A line plot has no tiles, and so no frame of its own.
        await RefusedAsync(await AskAsync(bench.Owner, lineId), HttpStatusCode.Conflict, "scan_comparison.not_tiled");
        await RefusedAsync(await AskAsync(bench.Owner, scanId, Guid.Empty), HttpStatusCode.BadRequest, null);

        await bench.PlaceAsync(scanId, Truth);
        var relative = await LinePlotAsync(caveId, current: false, relative: true);
        await RefusedAsync(await AskAsync(bench.Owner, scanId, relative), HttpStatusCode.Conflict, "scan_comparison.heights_relative");

        (await ListAsync(bench.Owner, scanId)).GetArrayLength().ShouldBe(0);
        (await bench.ShownAsync(uploadId)).GetProperty("status").GetString().ShouldBe("succeeded", "no run was queued");
    }

    /// <summary>Both count their heights from the same zero then, and the stations it was placed on are near by construction.</summary>
    [Fact]
    public async Task A_scan_placed_on_the_survey_is_compared_with_it_even_when_its_heights_are_relative()
    {
        var caveId = await bench.CreatePrivateCaveAsync();
        var (uploadId, scanId) = await bench.TiledScanAsync(caveId);
        await LinePlotAsync(caveId, relative: true);
        await PlaceOnStationsAsync(scanId);

        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await bench.RunAsync(uploadId);
        await RunComparisonsAsync();

        var figures = (await ListAsync(bench.Owner, scanId))[0].GetProperty("figures");
        figures.GetProperty("stations").GetInt32().ShouldBe(1, "three of the four were what it was placed on");
        figures.GetProperty("worstStation").GetString().ShouldBe("st.2");
        var fitted = figures.GetProperty("fitted").EnumerateArray().ToList();
        fitted.Select(f => f.GetProperty("name").GetString()).ShouldBe(["st.1", "st.3", "st.4"], ignoreOrder: true);
        fitted.ShouldAllBe(f => f.GetProperty("residualM").GetDouble() < 0.05);
        fitted.Single(f => f.GetProperty("name").GetString() == "st.4").GetProperty("distanceM").ValueKind.ShouldBe(JsonValueKind.Null);

        // Nothing says how high another survey lies in a scan whose height is that survey's own.
        var absolute = await LinePlotAsync(caveId, current: false);
        await RefusedAsync(await AskAsync(bench.Owner, scanId, absolute), HttpStatusCode.Conflict, "scan_comparison.heights_relative");
    }

    /// <summary>Its stations are another file's now, so where they lie says something: none is near by construction.</summary>
    [Fact]
    public async Task A_survey_replaced_since_the_scan_was_placed_on_it_is_compared_whole()
    {
        var caveId = await bench.CreatePrivateCaveAsync();
        var (uploadId, scanId) = await bench.TiledScanAsync(caveId);
        var lineId = await LinePlotAsync(caveId);
        await PlaceOnStationsAsync(scanId);
        await bench.ReplaceFileAsync(lineId);

        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await bench.RunAsync(uploadId);
        await RunComparisonsAsync();

        var figures = (await ListAsync(bench.Owner, scanId))[0].GetProperty("figures");
        figures.GetProperty("stations").GetInt32().ShouldBe(4);
        figures.GetProperty("fitted").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task However_often_a_comparison_is_asked_for_one_job_of_it_waits()
    {
        var (_, _, scanId, lineId) = await ComparedAsync();

        for (var i = 0; i < 5; i++)
        {
            await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        }

        foreach (var answer in await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => AskAsync(bench.Owner, scanId, lineId))))
        {
            (await AcceptedAsync(answer)).GetProperty("status").GetString().ShouldBe("pending");
        }

        var job = (await QueuedComparisonsAsync()).ShouldHaveSingleItem();

        // Under way on the same scan and survey, it is still the one; on others than they are now, it is not.
        await bench.ReadAsync(async db =>
        {
            var scan = await db.SurveyModels.SingleAsync(m => m.Id == scanId);
            var line = await db.SurveyModels.SingleAsync(m => m.Id == lineId);
            var outlineId = (await ScanComparisons.OutlineAsync(db, scan, CancellationToken.None))!.Id;
            var of = ScanComparisons.InputsHash(ScanSurveyLines.FrameOf(scan, line, fit: null).Frame!, line, outlineId);
            await db.ProcessingJobs.Where(j => j.Id == job).ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ProcessingJobStatus.Running));
            return await db.ScanComparisons.Where(c => c.ScanModelId == scanId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Status, ScanComparisonStatus.Running).SetProperty(c => c.RunningOf, of));
        });
        (await AcceptedAsync(await AskAsync(bench.Owner, scanId))).GetProperty("status").GetString().ShouldBe("running");
        (await QueuedComparisonsAsync()).ShouldBeEmpty();
        await bench.PlaceAsync(scanId, Truth with { HeadingDeg = 41 });
        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        (await QueuedComparisonsAsync()).ShouldHaveSingleItem();
    }

    /// <summary>Two people press the button at the same moment: the second finds the run the first has just asked for.</summary>
    [Fact]
    public async Task Asking_while_somebody_else_has_the_scan_prepared_is_answered_like_theirs()
    {
        var (_, uploadId, scanId, _) = await ReadyAsync();
        Task<HttpResponseMessage> second = null!;
        await bench.ReadAsync(async db =>
        {
            // What the first request writes, held open until the second has come to it.
            await using var transaction = await db.Database.BeginTransactionAsync();
            var recipe = ScanRecipes.FromOptionsJson((await db.SurveyUploads.SingleAsync(u => u.Id == uploadId)).Options)!;
            var options = ScanRecipes.ToOptionsJson(PointCloudRecipes.WithOutline(recipe));
            await db.SurveyUploads.Where(u => u.Id == uploadId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.Status, SurveyUploadStatus.Queued).SetProperty(u => u.Options, options));
            second = AskAsync(bench.Owner, scanId);
            await Task.Delay(TimeSpan.FromSeconds(2));
            second.IsCompleted.ShouldBeFalse("it waits for the first");
            await transaction.CommitAsync();
            return 0;
        });

        (await AcceptedAsync(await second)).GetProperty("status").GetString().ShouldBe("pending");
        (await QueuedComparisonsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_scan_whose_next_step_is_done_elsewhere_goes_on_waiting_for_it()
    {
        var (_, uploadId, scanId, _) = await ReadyAsync();
        await bench.ReadAsync(db => db.SurveyUploads.Where(u => u.Id == uploadId)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Stage, SurveyUploadStage.AwaitingExternal)));

        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "scan_comparison.awaiting_external");

        var shown = await bench.ShownAsync(uploadId);
        shown.GetProperty("stage").GetString().ShouldBe("awaitingExternal");
        shown.GetProperty("status").GetString().ShouldBe("succeeded");
    }

    /// <summary>The application stopped between the end of the scan's run and what follows it.</summary>
    [Fact]
    public async Task A_comparison_that_waits_for_nothing_is_taken_up_by_the_next_sweep()
    {
        var (_, uploadId, scanId, _) = await ReadyAsync();
        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await SweepAsync();
        (await QueuedComparisonsAsync()).ShouldBeEmpty("it waits for a run that is still to come");
        await bench.RunAsync(uploadId);
        await bench.ReadAsync(db => db.ProcessingJobs.Where(j => j.Kind == ProcessingJobKinds.ScanComparison).ExecuteDeleteAsync());

        await SweepAsync();
        await SweepAsync();

        (await QueuedComparisonsAsync()).ShouldHaveSingleItem();
        await RunComparisonsAsync();
        (await ListAsync(bench.Owner, scanId))[0].GetProperty("status").GetString().ShouldBe("done");
        await SweepAsync();
        (await QueuedComparisonsAsync()).ShouldBeEmpty();
    }

    /// <summary>
    /// The database is the class's and the order of its tests is another each time: one that ends with a
    /// comparison waiting must not have the next one find it, in the queue or through the sweep.
    /// </summary>
    [Fact]
    public async Task What_a_test_before_left_waiting_is_not_found_by_the_next()
    {
        var (caveId, uploadId, scanId, _) = await ReadyAsync();
        var second = await LinePlotAsync(caveId, current: false);
        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await bench.RunAsync(uploadId);
        var queued = (await QueuedComparisonsAsync()).ShouldHaveSingleItem();
        await AcceptedAsync(await AskAsync(bench.Owner, scanId, second));
        await bench.ReadAsync(db => db.ProcessingJobs
            .Where(j => j.Kind == ProcessingJobKinds.ScanComparison && j.Id > queued).ExecuteDeleteAsync());

        await using var next = await ScanBench.StartAsync(postgres, "cmpnext");

        (await QueuedComparisonsAsync()).ShouldBeEmpty();
        await SweepAsync();
        (await QueuedComparisonsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_comparison_that_takes_too_long_is_broken_off_and_says_that_it_failed()
    {
        var (_, _, scanId, _) = await ComparedAsync();
        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        var jobId = (await QueuedComparisonsAsync()).ShouldHaveSingleItem();
        await using (var scope = bench.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
            var job = await db.ProcessingJobs.AsNoTracking().SingleAsync(j => j.Id == jobId);
            await Should.ThrowAsync<InvalidOperationException>(
                () => ActivatorUtilities.CreateInstance<NoTimeAllowed>(scope.ServiceProvider).ExecuteAsync(job, CancellationToken.None));
        }

        var comparison = (await ListAsync(bench.Owner, scanId))[0];
        comparison.GetProperty("status").GetString().ShouldBe("failed");
        comparison.GetProperty("errorCode").GetString().ShouldBe("scan_comparison.failed");
        comparison.GetProperty("figures").ValueKind.ShouldBe(JsonValueKind.Object, "the figures made before stay");

        // Its turn was given back: the next one is not kept waiting for ever.
        await RunComparisonsAsync();
        (await ListAsync(bench.Owner, scanId))[0].GetProperty("status").GetString().ShouldBe("done");
    }

    private sealed class NoTimeAllowed(
        SilexGisDbContext db,
        IFileStore fileStore,
        SilexGis.Infrastructure.Pipelines.Releases.ReleaseSurveyReader releases,
        TimeProvider clock,
        Microsoft.Extensions.Logging.ILogger<ScanComparisonHandler> logger)
        : ScanComparisonHandler(db, fileStore, releases, clock, logger)
    {
        protected override TimeSpan TimeAllowed => TimeSpan.Zero;
    }

    [Fact]
    public async Task A_survey_of_another_place_is_refused_by_the_comparison_and_leaves_no_figure()
    {
        var (_, _, scanId, _) = await ComparedAsync();

        // Right over it, three hundred metres higher: that is said of the heights and not of the map.
        await bench.PlaceAsync(scanId, Truth with { HeightM = Truth.HeightM + 300 });
        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await RunComparisonsAsync();
        (await ListAsync(bench.Owner, scanId))[0].GetProperty("errorCode").GetString().ShouldBe("scan_comparison.heights_apart");

        await bench.PlaceAsync(scanId, Truth with { Latitude = 45.6 });
        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await RunComparisonsAsync();

        var comparison = (await ListAsync(bench.Owner, scanId)).EnumerateArray().ShouldHaveSingleItem();
        comparison.GetProperty("status").GetString().ShouldBe("refused");
        comparison.GetProperty("errorCode").GetString().ShouldBe("scan_comparison.far_apart");
        comparison.GetProperty("figures").ValueKind.ShouldBe(JsonValueKind.Null);
        (await OneAsync(bench.Owner, scanId, comparison.GetProperty("id").GetGuid())).GetProperty("stations").GetArrayLength().ShouldBe(0);
    }

    /// <summary>One way for each check of the file: what is kept in the store is only ever an outline that passes them all.</summary>
    [Theory]
    [InlineData("magic")]
    [InlineData("truncated")]
    [InlineData("count")]
    [InlineData("base")]
    [InlineData("offset")]
    [InlineData("cell")]
    [InlineData("empty")]
    public async Task An_outline_that_is_not_one_is_not_kept_and_the_comparison_says_there_is_none(string wrong)
    {
        outline = (byte[])Rock.Clone();
        switch (wrong)
        {
            case "magic":
                outline[0] = (byte)'x';
                break;
            case "truncated":
                outline = outline[..^5];
                break;
            case "count":
                BinaryPrimitives.WriteUInt32LittleEndian(outline.AsSpan(40), 3_999_999);
                break;
            case "base":
                BinaryPrimitives.WriteDoubleLittleEndian(outline.AsSpan(8), double.NaN);
                break;
            case "offset":
                BinaryPrimitives.WriteInt32LittleEndian(outline.AsSpan(ScanOutline.HeaderBytes), int.MaxValue);
                break;
            case "cell":
                BinaryPrimitives.WriteDoubleLittleEndian(outline.AsSpan(32), 0.05);
                break;
            case "empty":
                outline = [];
                break;
        }

        var (_, uploadId, scanId, _) = await ReadyAsync();
        var notices = await bench.ReadAsync(db => db.Notifications.CountAsync());
        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await bench.RunAsync(uploadId);
        await RunComparisonsAsync();

        // Only the comparison came to nothing: the scan is as finished as it was, and its sender is told nothing.
        var shown = await bench.ShownAsync(uploadId);
        shown.GetProperty("status").GetString().ShouldBe("succeeded", shown.ToString());
        shown.GetProperty("error").ValueKind.ShouldBe(JsonValueKind.Null);
        shown.GetProperty("pointCloud").GetProperty("tilesetUrl").ValueKind.ShouldBe(JsonValueKind.String);
        (await bench.ReadAsync(db => db.Notifications.CountAsync())).ShouldBe(notices);

        (await bench.ArtefactsAsync(uploadId)).ShouldNotContain(a => a.Kind == ScanArtifactKind.CloudOutline);
        bench.StoredFiles(".sxo").ShouldBeEmpty();
        var comparison = (await ListAsync(bench.Owner, scanId)).EnumerateArray().ShouldHaveSingleItem();
        comparison.GetProperty("status").GetString().ShouldBe("refused");
        comparison.GetProperty("errorCode").GetString().ShouldBe("scan_comparison.outline_missing");

        // The scan is as it was: another run, which asks for no outline, ends well.
        await bench.RerunAsync(uploadId, new { });
        await bench.RunAsync(uploadId);
        (await bench.ShownAsync(uploadId)).GetProperty("status").GetString().ShouldBe("succeeded");
    }

    /// <summary>What the store holds is read again when it is used, and may have changed on the disk since.</summary>
    [Fact]
    public async Task An_outline_damaged_in_the_store_is_refused_and_gives_no_figure_and_can_be_made_again()
    {
        var (_, uploadId, scanId, _) = await ComparedAsync();
        await File.WriteAllBytesAsync(bench.StoredFiles(".sxo").ShouldHaveSingleItem(), Rock[..^7]);

        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await RunComparisonsAsync();

        var comparison = (await ListAsync(bench.Owner, scanId))[0];
        comparison.GetProperty("errorCode").GetString().ShouldBe("scan_comparison.outline_invalid");
        comparison.GetProperty("figures").ValueKind.ShouldBe(JsonValueKind.Null);

        // It is gone from the store, so asking again has the scan prepared anew.
        bench.StoredFiles(".sxo").ShouldBeEmpty();
        await AskAndPrepareAsync();

        // The same when its file is missing altogether.
        File.Delete(bench.StoredFiles(".sxo").ShouldHaveSingleItem());
        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await RunComparisonsAsync();
        (await ListAsync(bench.Owner, scanId))[0].GetProperty("errorCode").GetString().ShouldBe("scan_comparison.outline_missing");
        await AskAndPrepareAsync();

        async Task AskAndPrepareAsync()
        {
            await AcceptedAsync(await AskAsync(bench.Owner, scanId));
            await bench.RunAsync(uploadId);
            await RunComparisonsAsync();
            (await ListAsync(bench.Owner, scanId))[0].GetProperty("status").GetString().ShouldBe("done");
        }
    }

    [Fact]
    public async Task A_comparison_waits_beside_a_run_that_prepares_the_scan_and_is_refused_beside_any_other()
    {
        var (caveId, uploadId, scanId, _) = await ReadyAsync();
        var second = await LinePlotAsync(caveId, current: false);

        // Queued for something else: the run would have to be changed under way.
        await bench.RerunAsync(uploadId, new { });
        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "survey_upload.run_in_progress");
        await bench.RunAsync(uploadId);

        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await AcceptedAsync(await AskAsync(bench.Owner, scanId, second));
        await bench.RunAsync(uploadId);
        await RunComparisonsAsync();

        bench.Worker.Steps.Count(s => s == PointCloudOutlineStep.StepId).ShouldBe(1);
        var both = (await ListAsync(bench.Owner, scanId)).EnumerateArray().ToList();
        both.Select(c => c.GetProperty("status").GetString()).ShouldBe(["done", "done"]);
        both[0].GetProperty("lineModelId").GetGuid().ShouldBe(second, "the last asked for comes first");
    }

    [Fact]
    public async Task A_run_that_is_stopped_or_given_up_lets_go_of_the_comparison_that_waited_for_it()
    {
        var (_, uploadId, scanId, _) = await ReadyAsync();

        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        var held = bench.Worker.Hold(PointCloudOutlineStep.StepId);
        var run = await bench.StartRunAsync(uploadId);
        await held.Reached;
        await bench.StopAsync(uploadId);
        await run.Run.WaitAsync(TimeSpan.FromSeconds(60));
        await RunComparisonsAsync();
        (await ListAsync(bench.Owner, scanId))[0].GetProperty("errorCode").GetString().ShouldBe("scan_comparison.outline_missing");

        // Asked again, the run is lost with the application, for good.
        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await AbandonAsync(ProcessingJobKinds.PointCloudPipeline, await bench.QueuedJobAsync(uploadId));
        await RunComparisonsAsync();
        (await ListAsync(bench.Owner, scanId))[0].GetProperty("errorCode").GetString().ShouldBe("scan_comparison.outline_missing");
    }

    [Fact]
    public async Task A_comparison_lost_with_the_application_says_that_it_failed_and_keeps_the_figures_before_it()
    {
        var (_, _, scanId, _) = await ComparedAsync();
        await AcceptedAsync(await AskAsync(bench.Owner, scanId));
        await AbandonAsync(ProcessingJobKinds.ScanComparison, (await QueuedComparisonsAsync()).ShouldHaveSingleItem());

        var comparison = (await ListAsync(bench.Owner, scanId))[0];
        comparison.GetProperty("status").GetString().ShouldBe("failed");
        comparison.GetProperty("errorCode").GetString().ShouldBe("scan_comparison.failed");
        comparison.GetProperty("figures").GetProperty("worstStation").GetString().ShouldBe("st.2");
    }

    [Fact]
    public async Task Without_a_worker_that_can_prepare_the_scan_nothing_is_queued()
    {
        var (_, uploadId, scanId, _) = await ReadyAsync();
        CannedScanWorker.Announce(bench.HandoffRoot, PointCloudEstimateStep.StepId, Py3dtilesTileStep.StepId);

        await RefusedAsync(await AskAsync(bench.Owner, scanId), HttpStatusCode.Conflict, "scan_comparison.worker_unavailable");

        (await ListAsync(bench.Owner, scanId)).GetArrayLength().ShouldBe(0);
        (await bench.ShownAsync(uploadId)).GetProperty("status").GetString().ShouldBe("succeeded");
    }

    [Fact]
    public async Task A_comparison_goes_with_its_scan()
    {
        var (_, _, scanId, _) = await ComparedAsync();
        await AcceptedAsync(await AskAsync(bench.Owner, scanId));

        (await bench.Owner.DeleteAsync($"/api/v1/survey-models/{scanId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await bench.ReadAsync(db => db.ScanComparisons.CountAsync(c => c.ScanModelId == scanId))).ShouldBe(0);
        await RefusedAsync(await bench.Owner.GetAsync($"/api/v1/survey-models/{scanId}/comparisons"), HttpStatusCode.NotFound, "survey_model.not_found");
        // Its job finds nothing to do.
        await RunComparisonsAsync();
    }

    [Fact]
    public async Task A_comparison_goes_with_its_survey_and_is_not_found_once_the_cave_is_gone()
    {
        var (caveId, _, scanId, lineId) = await ComparedAsync();
        var second = await LinePlotAsync(caveId, current: false);
        await AcceptedAsync(await AskAsync(bench.Owner, scanId, second));
        await AcceptedAsync(await AskAsync(bench.Owner, scanId, lineId));

        (await bench.Owner.DeleteAsync($"/api/v1/survey-models/{lineId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await RunComparisonsAsync();
        var left = (await ListAsync(bench.Owner, scanId)).EnumerateArray().ShouldHaveSingleItem();
        left.GetProperty("lineModelId").GetGuid().ShouldBe(second);
        left.GetProperty("status").GetString().ShouldBe("done");
        (await bench.ReadAsync(db => db.ScanComparisons.CountAsync(c => c.ScanModelId == scanId))).ShouldBe(1);

        (await bench.Owner.DeleteAsync($"/api/v1/caves/{caveId}")).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        await RefusedAsync(await bench.Owner.GetAsync($"/api/v1/survey-models/{scanId}/comparisons"), HttpStatusCode.NotFound, "survey_model.not_found");
        await RefusedAsync(await AskAsync(bench.Owner, scanId, second), HttpStatusCode.NotFound, "survey_model.not_found");
    }

    [Fact]
    public async Task A_comparison_is_nobodys_to_find_without_the_caves_exact_location()
    {
        var (caveId, uploadId, scanId, lineId) = await ReadyAsync(locationProtected: true);
        var id = (await AcceptedAsync(await AskAsync(bench.Owner, scanId))).GetProperty("id").GetGuid();
        await bench.RunAsync(uploadId);
        await RunComparisonsAsync();
        (await OneAsync(bench.Owner, scanId, id)).GetProperty("stations").GetArrayLength().ShouldBe(3);

        var anonymous = bench.Factory.CreateClient();
        var routes = new Func<HttpClient, Guid, Task<HttpResponseMessage>>[]
        {
            (client, scan) => client.GetAsync($"/api/v1/survey-models/{scan}/comparisons"),
            (client, scan) => client.GetAsync($"/api/v1/survey-models/{scan}/comparisons/{id}"),
            (client, scan) => AskAsync(client, scan),
            (client, scan) => AskAsync(client, scan, lineId),
        };
        foreach (var route in routes)
        {
            (await route(anonymous, scanId)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            var unknown = await RefusedAsync(await route(reader, Guid.NewGuid()), HttpStatusCode.NotFound, "survey_model.not_found");

            // The cave is not theirs to see at all; then it is, with its position closed, writing it included.
            foreach (var actions in new[] { null, "read", "read, write" })
            {
                await bench.GrantAsync(caveId, readerId, actions);
                (await RefusedAsync(await route(reader, scanId), HttpStatusCode.NotFound, "survey_model.not_found")).ShouldBe(unknown);
            }
        }

        // With the position they read it, and may still not ask for it.
        await bench.GrantAsync(caveId, readerId, "read, viewExactLocation");
        (await OneAsync(reader, scanId, id)).GetProperty("stations").GetArrayLength().ShouldBe(3);
        (await AskAsync(reader, scanId)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    /// <summary>
    /// The outline is the passage's shape at the cloud's own coordinates. Whoever sent the scan has its
    /// files as their own, and still not this one once the cave's position is closed to them.
    /// </summary>
    [Fact]
    public async Task The_outlines_own_file_is_read_only_with_the_exact_location()
    {
        var caveId = await bench.CreatePrivateCaveAsync(locationProtected: true);
        await bench.GrantAsync(caveId, readerId, "read, write, viewExactLocation");
        var (uploadId, scanId) = await bench.TiledScanAsync(caveId, reader);
        await bench.PlaceAsync(scanId, Truth);
        await LinePlotAsync(caveId);
        await AcceptedAsync(await AskAsync(reader, scanId));
        await bench.RunAsync(uploadId);
        var artefacts = await bench.ArtefactsAsync(uploadId);
        var outline = artefacts.Single(a => a.Kind == ScanArtifactKind.CloudOutline).FileId;
        var tiles = artefacts.Single(a => a.Kind == ScanArtifactKind.PointCloudTiles).FileId;
        (await reader.GetAsync($"/api/v1/files/{outline}")).StatusCode.ShouldBe(HttpStatusCode.OK);

        await bench.GrantAsync(caveId, readerId, "read, write");

        (await reader.GetAsync($"/api/v1/files/{outline}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await reader.GetAsync($"/api/v1/files/{tiles}")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_survey_or_a_comparison_of_another_cave_is_answered_as_one_that_does_not_exist()
    {
        var (_, _, scanId, _) = await ComparedAsync();
        var (_, _, otherScan, _) = await ComparedAsync();
        var otherCave = await bench.CreatePrivateCaveAsync();
        var elsewhere = await LinePlotAsync(otherCave);

        var other = await RefusedAsync(await AskAsync(bench.Owner, scanId, elsewhere), HttpStatusCode.NotFound, "survey_model.not_found");
        (await RefusedAsync(await AskAsync(bench.Owner, scanId, Guid.NewGuid()), HttpStatusCode.NotFound, "survey_model.not_found")).ShouldBe(other);

        var foreign = (await ListAsync(bench.Owner, otherScan))[0].GetProperty("id").GetGuid();
        var there = await RefusedAsync(
            await bench.Owner.GetAsync($"/api/v1/survey-models/{scanId}/comparisons/{foreign}"), HttpStatusCode.NotFound, "scan_comparison.not_found");
        (await RefusedAsync(
            await bench.Owner.GetAsync($"/api/v1/survey-models/{scanId}/comparisons/{Guid.NewGuid()}"), HttpStatusCode.NotFound, "scan_comparison.not_found"))
            .ShouldBe(there);
    }

    /// <summary>The outline has no route: nothing the application says about the scan carries a way to its file.</summary>
    [Fact]
    public async Task No_answer_about_the_scan_names_the_outlines_file()
    {
        var (caveId, uploadId, scanId, _) = await ComparedAsync();
        var file = (await bench.ArtefactsAsync(uploadId)).Single(a => a.Kind == ScanArtifactKind.CloudOutline).FileId;

        foreach (var path in new[]
        {
            $"/api/v1/survey-uploads/{uploadId}", $"/api/v1/survey-uploads?caveId={caveId}", $"/api/v1/caves/{caveId}/survey-models",
            $"/api/v1/survey-models/{scanId}/comparisons", $"/api/v1/survey-models/{scanId}/survey-line",
        })
        {
            var answer = await bench.Owner.GetAsync(path);
            answer.StatusCode.ShouldBe(HttpStatusCode.OK, path);
            var body = await answer.Content.ReadAsStringAsync();
            body.ShouldNotContain(file.ToString(), Case.Insensitive, path);
            body.ShouldNotContain(".sxo", Case.Insensitive, path);
        }
    }

    // ---- helpers ----

    private static IEnumerable<(double X, double Y, double Z)> Floor()
    {
        for (var x = 0.1; x < 60; x += 0.2)
        {
            for (var y = 0.1; y < 10; y += 0.2)
            {
                yield return (x, y, 0);
            }
        }
    }

    private static IEnumerable<(double X, double Y, double Z)> Wall()
    {
        for (var y = 0.1; y < 10; y += 0.2)
        {
            for (var z = 0.3; z < 4; z += 0.2)
            {
                yield return (30, y, z);
            }
        }
    }

    /// <summary>A cave with a placed scan and a current survey, nothing compared yet.</summary>
    private async Task<(Guid CaveId, Guid UploadId, Guid ScanId, Guid LineId)> ReadyAsync(bool locationProtected = false)
    {
        var caveId = await bench.CreatePrivateCaveAsync(locationProtected);
        var (uploadId, scanId) = await bench.TiledScanAsync(caveId);
        await bench.PlaceAsync(scanId, Truth);
        return (caveId, uploadId, scanId, await LinePlotAsync(caveId));
    }

    private async Task<(Guid CaveId, Guid UploadId, Guid ScanId, Guid LineId)> ComparedAsync()
    {
        var ready = await ReadyAsync();
        await AcceptedAsync(await AskAsync(bench.Owner, ready.ScanId));
        await bench.RunAsync(ready.UploadId);
        await RunComparisonsAsync();
        (await ListAsync(bench.Owner, ready.ScanId))[0].GetProperty("status").GetString().ShouldBe("done");
        return ready;
    }

    private async Task SweepAsync()
    {
        await using var scope = bench.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == ProcessingJobKinds.SurveyUploadSweep)
            .ExecuteAsync(new ProcessingJob { Kind = ProcessingJobKinds.SurveyUploadSweep }, CancellationToken.None);
    }

    /// <summary>Places the scan on three stations of the cave's current survey, all but the one off the floor.</summary>
    private async Task PlaceOnStationsAsync(Guid scanId)
    {
        const double shift = 0.5;
        var placed = await bench.Owner.PutAsJsonAsync($"/api/v1/survey-models/{scanId}/scan-placement/control-points", new
        {
            pairs = new[] { Stations[0], Stations[2], Stations[3] }
                .Select(p => new { scanX = p.X - shift, scanY = p.Y - shift, scanZ = p.Z - shift, station = p.Name }),
        });
        placed.StatusCode.ShouldBe(HttpStatusCode.OK, await placed.Content.ReadAsStringAsync());
    }

    private Task<Guid> LinePlotAsync(Guid caveId, bool current = true, bool relative = false) =>
        bench.LinePlotAsync(caveId, Truth, Stations, Legs, current: current, relative: relative);

    private static Task<HttpResponseMessage> AskAsync(HttpClient client, Guid scanId, Guid? line = null) =>
        client.PostAsJsonAsync($"/api/v1/survey-models/{scanId}/comparisons", new { lineModelId = line });

    private static async Task<JsonElement> AcceptedAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static Task<JsonElement> ListAsync(HttpClient client, Guid scanId) =>
        client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-models/{scanId}/comparisons");

    private static Task<JsonElement> OneAsync(HttpClient client, Guid scanId, Guid id) =>
        client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-models/{scanId}/comparisons/{id}");

    private async Task<string?> AgeAsync(Guid scanId) => (await ListAsync(bench.Owner, scanId))[0].GetProperty("age").GetString();

    /// <summary>Checks a refusal, and answers what it says apart from the request it names.</summary>
    private static async Task<string> RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string? code)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(status, body);
        var problem = JsonDocument.Parse(body).RootElement;
        if (code is not null)
        {
            problem.GetProperty("code").GetString().ShouldBe(code, body);
        }

        return string.Join('\n', problem.EnumerateObject()
            .Where(p => p.Name is not ("traceId" or "instance" or "requestId"))
            .Select(p => p.Name + "=" + p.Value));
    }

    private Task<List<long>> QueuedComparisonsAsync() => bench.ReadAsync(db => db.ProcessingJobs
        .Where(j => j.Kind == ProcessingJobKinds.ScanComparison && j.Status == ProcessingJobStatus.Queued)
        .OrderBy(j => j.Id).Select(j => j.Id).ToListAsync());

    /// <summary>Runs every comparison that is queued.</summary>
    private async Task RunComparisonsAsync()
    {
        foreach (var id in await QueuedComparisonsAsync())
        {
            await QueuedJob.RunAsync(bench.Factory.Services, id);
        }
    }

    /// <summary>What the queue does with a job whose runner was lost on the last attempt it was allowed.</summary>
    private async Task AbandonAsync(string kind, long jobId)
    {
        await using var scope = bench.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var job = await db.ProcessingJobs.SingleAsync(j => j.Id == jobId);
        job.Status = ProcessingJobStatus.Failed;
        await scope.ServiceProvider.GetServices<IProcessingJobHandler>().Single(h => h.Kind == kind).AbandonedAsync(job, CancellationToken.None);
        await db.SaveChangesAsync();
    }
}
