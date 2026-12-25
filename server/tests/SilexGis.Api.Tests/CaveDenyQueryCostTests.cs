// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// Which documents a cave's deny withholds is read from every tie a document can have, for the
/// people such a deny reaches. A request that asks about no document — the map drawn while it is
/// panned, a feature opened — does not read them; a request that does reads them once.
/// </summary>
public sealed class CaveDenyQueryCostTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    /// <summary>A table only the ties read among everything the requests below ask.</summary>
    private const string OnlyTheTies = "survey_upload_files";

    private readonly Statements statements = new();
    private CaveDenyWorld world = null!;

    public async ValueTask InitializeAsync() => world = await CaveDenyWorld.CreateAsync(
        postgres.ConnectionString,
        services =>
        {
            JobWorkers.RemoveFrom(services);
            services.ConfigureDbContext<SilexGisDbContext>(options => options.AddInterceptors(statements));
        });

    public ValueTask DisposeAsync()
    {
        world.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task A_map_or_feature_request_by_a_person_a_cave_is_denied_to_reads_no_ties_of_documents()
    {
        var ofCave = await world.AttachedDocumentAsync("ofcave.txt", world.Cave);
        await using (var scope = world.Factory.Services.CreateAsyncScope())
        {
            scope.ServiceProvider.GetRequiredService<SilexGisDbContext>()
                .SurveyUploadFiles.EntityType.GetTableName().ShouldBe(OnlyTheTies, "the marker is a real table");
        }

        string[] ofNoDocument =
        [
            "/api/v1/map/cave-entrances?bbox=25.5,45.5,25.7,45.7&zoom=14",
            "/api/v1/map/features?bbox=25.5,45.5,25.7,45.7&zoom=14",
            "/api/v1/map/cave-centerlines?bbox=25.5,45.5,25.7,45.7&zoom=14",
            $"/api/v1/features/{world.OtherCave}",
            "/api/v1/features?pageSize=20",
        ];
        foreach (var route in ofNoDocument)
        {
            statements.Seen.Clear();
            var answer = await world.DeniedEditor.GetAsync(route);
            answer.StatusCode.ShouldBe(HttpStatusCode.OK, $"{route} {await answer.Content.ReadAsStringAsync()}");
            statements.Seen.Count(s => s.Contains(OnlyTheTies, StringComparison.Ordinal)).ShouldBe(0, route);
        }

        // One about a document reads the ties twice — the documents of the cave, then everything
        // those are tied to — however many times the request asks.
        statements.Seen.Clear();
        (await world.DeniedEditor.GetAsync($"/api/v1/documents/{ofCave.DocumentId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        statements.Seen.Count(s => s.Contains(OnlyTheTies, StringComparison.Ordinal)).ShouldBe(2);

        // And nobody else reads them at all.
        statements.Seen.Clear();
        (await world.Bystander.GetAsync($"/api/v1/documents/{ofCave.DocumentId}")).StatusCode.ShouldBe(HttpStatusCode.OK);
        statements.Seen.Count(s => s.Contains(OnlyTheTies, StringComparison.Ordinal)).ShouldBe(0);
    }

    /// <summary>
    /// The survey lines of a map view are read in one statement, which also says of each whether
    /// its cave may be named; only the protection rule asks about the features besides it.
    /// </summary>
    [Fact]
    public async Task Whether_a_survey_lines_cave_may_be_named_costs_the_map_no_statement_of_its_own()
    {
        var line = await world.SurveyLineOfTheCaveAsync();

        statements.Seen.Clear();
        var drawn = await world.Bystander.GetAsync("/api/v1/map/cave-centerlines?bbox=25.5,45.5,25.7,45.7&zoom=14");
        var read = statements.Seen.Where(s => s.Contains("FROM features", StringComparison.Ordinal)).ToList();

        (await drawn.Content.ReadAsStringAsync()).ShouldContain(line.ToString());
        read.Count.ShouldBe(1, string.Join("\n---\n", read));
    }

    /// <summary>The text of every query the host reads with.</summary>
    private sealed class Statements : DbCommandInterceptor
    {
        public ConcurrentQueue<string> Seen { get; } = new();

        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Seen.Enqueue(command.CommandText);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Seen.Enqueue(command.CommandText);
            return new(result);
        }
    }
}
