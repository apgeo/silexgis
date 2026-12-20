// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Api.Tests;

/// <summary>
/// What changed between the plan a publication was asked with and the moment it is applied: the
/// plan made under the link's lock is the one applied, and what changed is withheld rather than
/// failing the publication. And the files staged in between: named on the publication's row before
/// they are written, so a process killed at any point leaves nothing the sweep cannot find, and an
/// attempt after a failure in passing uses them instead of copying again.
/// </summary>
/// <remarks>Run against stand-in writers. Every account, cave and file is invented.</remarks>
public sealed class PipelinePublishReplanTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PublishingWorld world = null!;

    public async ValueTask InitializeAsync() => world = await PublishingWorld.CreateAsync(postgres.ConnectionString);

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task A_document_changed_by_hand_meanwhile_is_written_from_its_new_head()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.PublishAsync(1);
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        var wanted = await ShaOfAsync(release, "atlas");

        // Somebody adds a revision while the files are staged.
        world.Fakes.OnStage = () =>
        {
            foreach (var thing in world.Fakes.Things.Values)
            {
                thing.Sha256 = new string('e', 64);
            }

            return Task.CompletedTask;
        };

        var publication = await world.PublishAsync(2);

        PublishingWorld.Actions(publication).ShouldBe([("main", "atlas", "update", null)]);
        publication.GetProperty("actions")[0].GetProperty("changedByHand").GetBoolean().ShouldBeTrue();
        world.Fakes.Things.Values.Single().Sha256.ShouldBe(wanted);
    }

    [Fact]
    public async Task A_sheet_made_busy_between_the_plan_and_the_apply_is_withheld_and_the_rest_is_applied()
    {
        await world.ReleaseAsync(new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")));
        await world.PublishAsync(1);

        // A sheet the repository wrote before, holding the file it wrote.
        var drawn = Convert.ToHexStringLower(SHA256.HashData(PublishingWorld.Bytes("sheet 1")));
        var sheetId = await world.World.DbAsync(async db =>
        {
            var id = FakePublishing.AddRows(db, PipelineSlotRole.MapSheet, world.CaveId, world.PublisherId, file: null);
            await db.SaveChangesAsync();
            return id;
        });
        var sheet = world.Fakes.Add(sheetId, PipelineSlotRole.MapSheet, drawn);
        await world.World.DbAsync(db => PublishingTestData.SlotAsync(
            db, world.LinkId, world.CaveId, "main", "sheet", PipelineSlotRole.MapSheet, sheet.Id, lastSha256: drawn));
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 2")),
            new MadeUpOutput("main", "sheet", "map-sheet", PublishingWorld.Bytes("sheet 2")));
        world.Fakes.BusyUnderLock[sheet.Id] = true;
        var writesBefore = world.Fakes.Writes.Count;

        var publication = await world.PublishAsync(2);

        publication.GetProperty("status").GetString().ShouldBe("applied");
        PublishingWorld.Actions(publication).ShouldBe(
            [("main", "plan", "update", null), ("main", "sheet", "withheld", PublishCodes.EntityBusy)]);
        // Withheld by the plan made under the lock: its writer was never asked.
        world.Fakes.Writes.Count.ShouldBe(writesBefore + 1);
        world.Fakes.Writes.ShouldNotContain(w => w.EntityId == sheet.Id);
        sheet.Sha256.ShouldBe(drawn);
        // The sheet's staged file was taken by nothing and is gone: the two models' files are left.
        world.StoredFiles.Count.ShouldBe(2);
        (await world.PublicationAsync(2)).Staged.ShouldBe("[]");
    }

    [Fact]
    public async Task A_thing_deleted_meanwhile_is_withheld_as_changed_meanwhile()
    {
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")),
            new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.PublishAsync(1);
        var atlas = (await world.SlotsAsync()).Single(s => s.OutputId == "atlas").DocumentId!.Value;
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 2")),
            new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 2")));
        world.Fakes.OnLockedFacts = thing =>
        {
            if (thing.Id == atlas)
            {
                world.Fakes.Things.TryRemove(atlas, out _);
            }
        };

        var publication = await world.PublishAsync(2);

        publication.GetProperty("status").GetString().ShouldBe("applied");
        PublishingWorld.Actions(publication).ShouldBe(
            [("main", "plan", "update", null), ("main", "atlas", "withheld", PublishCodes.ChangedMeanwhile)]);
    }

    [Fact]
    public async Task A_power_that_arose_meanwhile_withholds_the_part_that_needs_it()
    {
        var release = await world.ReleaseAsync(new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        await world.World.DbAsync(db => db.PipelineReleases.Where(r => r.Id == release.Id).ExecuteUpdateAsync(s => s.SetProperty(
            r => r.Figures, """{"main":{"lengthM":1234.5,"depthM":67.8,"georeferenced":true,"caveRecord":{"length":"update"}}}""")));
        await SetLengthAsync(1234.5m);

        // The record agrees with the release when it is asked for, and is changed by hand while the files are staged.
        world.Fakes.OnStage = () => SetLengthAsync(999m);
        var publication = await world.PublishAsync(1);

        publication.GetProperty("status").GetString().ShouldBe("applied");
        PublishingWorld.Actions(publication).ShouldBe([("main", "atlas", "create", null)]);
        var change = publication.GetProperty("caveRecord").EnumerateArray().Single();
        change.GetProperty("field").GetString().ShouldBe("length");
        change.GetProperty("code").GetString().ShouldBe(PublishCodes.ChangedMeanwhile);
        (await world.World.DbAsync(db => db.Caves.AsNoTracking().Where(c => c.Id == world.CaveId).Select(c => c.SurveyedLength).SingleAsync()))
            .ShouldBe(999m);
    }

    [Fact]
    public async Task A_job_killed_between_the_copy_and_the_apply_leaves_no_file_after_the_sweep()
    {
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")),
            new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        using var death = new CancellationTokenSource();
        world.Fakes.OnVersion = () =>
        {
            death.Cancel();
            death.Token.ThrowIfCancellationRequested();
        };
        var number = await world.AskAcceptedAsync(1);

        (await world.RunAsync(number, death.Token)).End.ShouldBe(PublishRunEnd.Interrupted);
        world.StoredFiles.Count.ShouldBe(2);
        PublicationStaged.Read(await world.PublicationAsync(number)).Count.ShouldBe(2);

        // The queue gives the job up; the sweep finds the publication by its row and clears it.
        await PublishJob.SetAsync(world.Services, (await world.PublicationAsync(number)).JobId!.Value, ProcessingJobStatus.Failed);
        await using (var scope = world.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<PublicationCleanup>().SweepAsync(CancellationToken.None);
        }

        var publication = await world.PublicationAsync(number);
        publication.Status.ShouldBe(PipelinePublicationStatus.Failed);
        publication.ErrorCode.ShouldBe(PublishCodes.Abandoned);
        publication.Staged.ShouldBe("[]");
        world.StoredFiles.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_attempt_after_a_failure_in_passing_uses_the_staged_files_and_copies_nothing_twice()
    {
        await world.ReleaseAsync(
            new MadeUpOutput("main", "plan", "model", PublishingWorld.Bytes("plan 1")),
            new MadeUpOutput("main", "atlas", "document", PublishingWorld.Bytes("atlas 1")));
        var failures = 0;
        world.Fakes.OnVersion = () =>
        {
            if (failures++ == 0)
            {
                throw new TimeoutException("An invented passing failure.");
            }
        };
        var number = await world.AskAcceptedAsync(1);

        (await world.RunAsync(number)).End.ShouldBe(PublishRunEnd.PutBack);
        var saves = world.FileStore.Saves;
        var opens = world.FileStore.ExclusiveOpens;
        saves.ShouldBe(2);
        world.StoredFiles.Count.ShouldBe(2);

        var (end, failure) = await world.RunAsync(number);

        end.ShouldBe(PublishRunEnd.Succeeded, failure?.ToString());
        world.FileStore.Saves.ShouldBe(saves);
        world.FileStore.ExclusiveOpens.ShouldBe(opens);
        world.StoredFiles.Count.ShouldBe(2);
        (await world.PublicationAsync(number)).Status.ShouldBe(PipelinePublicationStatus.Applied);
        (await world.LiveAsync()).ShouldBe(new Dictionary<string, int> { ["main"] = 1 });
    }

    private Task SetLengthAsync(decimal metres) =>
        world.World.DbAsync(db => db.Caves.Where(c => c.Id == world.CaveId).ExecuteUpdateAsync(s => s.SetProperty(c => c.SurveyedLength, metres)));

    private Task<string> ShaOfAsync(PipelineRelease release, string outputId) =>
        world.World.DbAsync(db => db.PipelineReleaseOutputs.AsNoTracking()
            .Where(o => o.PipelineReleaseId == release.Id && o.OutputId == outputId).Select(o => o.Sha256).SingleAsync());
}
