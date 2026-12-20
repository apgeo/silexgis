// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Publishing;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Pipelines.Publishing;

namespace SilexGis.Api.Tests;

/// <summary>
/// The figures of a cave's record a publication changes, written through the tracked cave: the values
/// before and after in the cave's history under the publisher's name, rounded by the one rule the plan
/// used, a value the record does not hold withheld, a second change of one field withheld, a change the
/// plan withheld left alone, and who wrote the value replaced passed through as the plan found it.
/// </summary>
/// <remarks>
/// Which changes a publication asks for, whether they were agreed to and who last wrote each value are
/// the plan's; this is the writer the plan's changes are handed to.
/// </remarks>
public sealed class PipelineCaveRecordTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private PipelineWriterKit kit = null!;

    public async ValueTask InitializeAsync() => kit = await PipelineWriterKit.StartAsync(postgres.ConnectionString, "pipe-caverecord");

    public ValueTask DisposeAsync() => kit.DisposeAsync();

    [Fact]
    public async Task The_changes_are_written_through_the_cave_with_before_and_after_in_its_history_under_the_publisher()
    {
        var caveId = await kit.CaveAsync(locationProtected: false);
        await kit.DbAsync(db => db.Caves.Where(c => c.Id == caveId).ExecuteUpdateAsync(s => s.SetProperty(c => c.SurveyedLength, 100m)));
        var person = new HeldBy(Holder.Person);

        var answered = await WriteAsync(caveId,
            Change(caveId, CaveRecordField.Length, 100, 1234.567, person),
            Change(caveId, CaveRecordField.Depth, null, 67.8, new HeldBy(Holder.Nobody)));

        answered.ShouldAllBe(c => c.WithheldCode == null);
        answered[0].New.ShouldBe(1234.57, "rounded by the rule the plan showed");
        answered[0].WrittenBy.ShouldBe(person, "who wrote the value replaced is passed through");
        await kit.DbAsync(async db =>
        {
            var cave = await db.Caves.AsNoTracking().SingleAsync(c => c.Id == caveId);
            cave.SurveyedLength.ShouldBe(1234.57m);
            cave.Depth.ShouldBe(67.8m);
            var key = caveId.ToString();
            var history = await db.AuditEntries.AsNoTracking()
                .Where(a => a.EntityId == key && a.Action == AuditActions.Updated && a.Changes != null)
                .ToListAsync();
            var entry = history.Where(a => a.Changes!.Contains("1234.57", StringComparison.Ordinal)).ShouldHaveSingleItem();
            entry.UserId.ShouldBe(kit.OwnerId, "under the publisher's name");
            entry.Changes!.ShouldContain("100");
        });
    }

    [Fact]
    public async Task A_value_the_record_does_not_hold_a_missing_one_a_second_change_of_one_field_and_a_withheld_change_are_not_written()
    {
        var caveId = await kit.CaveAsync(locationProtected: false);
        var nobody = new HeldBy(Holder.Nobody);

        var answered = await WriteAsync(caveId,
            Change(caveId, CaveRecordField.Length, null, 500_000_000, nobody),
            Change(caveId, CaveRecordField.Depth, null, null, nobody),
            Change(caveId, CaveRecordField.Depth, null, 42, nobody),
            Change(caveId, CaveRecordField.Depth, null, 43, nobody),
            Change(caveId, CaveRecordField.Length, null, 12, nobody) with { WithheldCode = PublishCodes.AcknowledgementRequired });

        answered.Select(c => c.WithheldCode).ShouldBe(
        [
            PublishCodes.FigureOutOfRange,
            PublishCodes.FigureMissing,
            null,
            PublishCodes.CaveRecordTwice,
            PublishCodes.AcknowledgementRequired,
        ]);
        await kit.DbAsync(async db =>
        {
            var cave = await db.Caves.AsNoTracking().SingleAsync(c => c.Id == caveId);
            cave.SurveyedLength.ShouldBeNull();
            cave.Depth.ShouldBe(42m);
        });
    }

    private static CaveRecordChange Change(Guid caveId, CaveRecordField field, double? old, double? value, HeldBy writtenBy) =>
        new("main", caveId, field, old, value, null, writtenBy);

    private async Task<IReadOnlyList<CaveRecordChange>> WriteAsync(Guid caveId, params CaveRecordChange[] changes)
    {
        await using var scope = kit.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var writer = scope.ServiceProvider.GetRequiredService<ICaveRecordWriter>();
        var publisher = await AccessContextResolver.ResolveAsync(db, kit.OwnerId);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var answered = await writer.WriteAsync(caveId, changes, publisher, CancellationToken.None);
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
        return answered;
    }
}
