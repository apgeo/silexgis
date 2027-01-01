// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// One answer of the trip listing is counted over one moment of the table. Every such answer is
/// read in several statements — a total and a page, a total and the options that add up to it — and
/// here a trip is written before each of them, which is what other people recording trips do to it
/// on a busy evening. An answer whose parts are read from different moments then disagrees with
/// itself: "15 of 14".
/// </summary>
public sealed class TripListOneMomentTests : IAsyncLifetime, IDisposable, IClassFixture<PostgresFixture>
{
    private readonly SilexGisApiFactory factory;
    private readonly WriteBeforeEachRead between = new();
    private readonly string marker = Guid.NewGuid().ToString("N")[..8];
    private HttpClient owner = null!;
    private Guid ownerId;

    public TripListOneMomentTests(PostgresFixture postgres) =>
        factory = new SilexGisApiFactory(
            postgres.ConnectionString,
            configureServices: services =>
            {
                JobWorkers.RemoveFrom(services);
                services.ConfigureDbContext<SilexGisDbContext>(options => options.AddInterceptors(between));
            });

    public async ValueTask InitializeAsync()
    {
        var email = $"moment-{marker}@t.local";
        // An account that reads only its own trips: an editor reads everybody's, and the tests of a
        // class share one database, so the other test's trips would be counted in "overall".
        ownerId = await AuthHelper.CreateUserAsync(factory, GlobalRoles.Viewer, email);
        owner = await AuthHelper.BearerClientAsync(factory, email);
        await WriteTripAsync();
        await WriteTripAsync();
    }

    [Fact]
    public async Task Every_answer_of_the_listing_agrees_with_itself_while_trips_are_being_written()
    {
        var page = await ReadAsync($"/api/v1/trip-logs/?search={marker}&pageSize=200");
        page.GetProperty("items").GetArrayLength().ShouldBe(page.GetProperty("totalItems").GetInt32());

        // Every trip here is the caller's, so filtered by the marker or not the two halves of
        // "Showing N of M" are one number, and each trip is in exactly one state.
        var facets = await ReadAsync($"/api/v1/trip-logs/facets?search={marker}");
        var matching = facets.GetProperty("matching").GetInt32();
        facets.GetProperty("overall").GetInt32().ShouldBe(matching);
        SumOf(facets.GetProperty("states")).ShouldBe(matching);
        SumOf(facets.GetProperty("visibilities")).ShouldBe(matching);

        var grouping = await ReadAsync($"/api/v1/trip-logs/grouping?search={marker}&groupBy=state");
        SumOf(grouping.GetProperty("groups")).ShouldBe(grouping.GetProperty("matching").GetInt32());

        var stats = await ReadAsync($"/api/v1/trip-logs/stats?search={marker}");
        matching = stats.GetProperty("matching").GetInt32();
        stats.GetProperty("overall").GetInt32().ShouldBe(matching);
        stats.GetProperty("years").EnumerateArray().Sum(y => y.GetProperty("trips").GetInt32()).ShouldBe(matching);
    }

    [Fact]
    public async Task The_callers_own_list_of_trips_agrees_with_its_total()
    {
        var mine = await ReadAsync("/api/v1/trip-logs/mine?from=2026-01-01&pageSize=100");
        mine.GetProperty("items").GetArrayLength().ShouldBe(mine.GetProperty("totalItems").GetInt32());
    }

    private static int SumOf(JsonElement slices) =>
        slices.EnumerateArray().Sum(slice => slice.GetProperty("count").GetInt32());

    /// <summary>One answer read with a trip written before each statement about trips it asks.</summary>
    private async Task<JsonElement> ReadAsync(string url)
    {
        // Read once undisturbed, so that the disturbed read carries no first request's one-off reads.
        await TripFixtures.JsonAsync(owner, url);
        between.Arm(WriteTripAsync);
        try
        {
            return await TripFixtures.JsonAsync(owner, url);
        }
        finally
        {
            // At least two: with one statement about trips there would be nothing to disagree.
            between.Disarm().ShouldBeGreaterThan(1, url);
        }
    }

    /// <summary>A trip of the caller's, with the caller on its party, straight into the tables.</summary>
    private async Task WriteTripAsync()
    {
        var caver = await RosterHelper.CaverIdForAsync(factory, ownerId);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var trip = new TripLog
        {
            Title = $"Trip {marker}",
            TripDate = new DateOnly(2026, 4, 10),
            OwnerUserId = ownerId,
            Visibility = Visibility.Private,
        };
        db.TripLogs.Add(trip);
        var role = await db.TripParticipantRoles.OrderBy(r => r.Id).Select(r => r.Id).FirstAsync();
        db.TripLogParticipants.Add(new TripLogParticipant { TripLogId = trip.Id, CaverId = caver, RoleId = role });
        await db.SaveChangesAsync();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        owner.Dispose();
        factory.Dispose();
    }

    /// <summary>Runs one write to its end before every statement over the trips, while armed.</summary>
    private sealed class WriteBeforeEachRead : DbCommandInterceptor
    {
        private readonly AsyncLocal<bool> writing = new();
        private Func<Task>? write;
        private int writes;

        public void Arm(Func<Task> action)
        {
            writes = 0;
            write = action;
        }

        public int Disarm()
        {
            write = null;
            return writes;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (write is { } action && !writing.Value
                && command.CommandText.Contains("trip_logs", StringComparison.Ordinal))
            {
                writing.Value = true;
                try
                {
                    await action();
                    writes++;
                }
                finally
                {
                    writing.Value = false;
                }
            }

            return result;
        }
    }
}
