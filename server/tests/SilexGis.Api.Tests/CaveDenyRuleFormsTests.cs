// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Net.Http.Json;
using Dapper;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using SilexGis.Api.Tests.Support;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Migrations;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Tests;

/// <summary>
/// The rule that a deny of Read refuses every other action too is written in two forms, the
/// evaluator and the SQL walk; for every caller, action and row they have to answer the same, or a
/// list offers an act its route refuses.
/// </summary>
public sealed class CaveDenyRuleFormsTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private static readonly AccessAction[] Actions =
    [
        AccessAction.Read, AccessAction.Write, AccessAction.Delete, AccessAction.Share,
        AccessAction.ManagePermissions, AccessAction.ViewExactLocation, AccessAction.Execute,
    ];

    private CaveDenyWorld world = null!;

    public async ValueTask InitializeAsync() => world = await CaveDenyWorld.CreateAsync(postgres.ConnectionString);

    public ValueTask DisposeAsync()
    {
        world.Dispose();
        return ValueTask.CompletedTask;
    }

    [Fact]
    public async Task The_evaluator_and_the_sql_walk_agree_on_every_action_over_features_and_documents()
    {
        var onCave = (await world.AttachedDocumentAsync("on-cave.txt", world.Cave)).DocumentId;
        var onOther = (await world.AttachedDocumentAsync("on-other.txt", world.OtherCave)).DocumentId;
        var allowed = (await world.AttachedDocumentAsync("allowed.txt", world.Cave)).DocumentId;

        // Beside the plain deny: one person denied Write alone, who still reads; one denied Read on
        // the cave and allowed Read, or Read and Write, on a part of it and on a document.
        var (writeDenied, _) = await world.UserAsync(Domain.GlobalRoles.Editor, "wrd");
        await world.DenyAsync(writeDenied, world.Cave, AccessAction.Write);
        var (partReader, _) = await world.UserAsync(Domain.GlobalRoles.Editor, "prt");
        await world.DenyAsync(partReader, world.Cave);
        await world.EntryAsync(partReader, AccessEffect.Allow, AccessDomain.Features, AccessAction.Read, world.Entrance);
        await world.EntryAsync(partReader, AccessEffect.Allow, AccessDomain.Documents, AccessAction.Read | AccessAction.Write, allowed);
        (string Who, Guid Id)[] people =
        [
            ("owner", world.OwnerId), ("denied editor", world.DeniedEditorId), ("denied viewer", world.DeniedViewerId),
            ("denied writing", writeDenied), ("allowed a part", partReader),
        ];

        Guid[] featureIds = [world.Cave, world.Entrance, world.OtherCave];
        Guid[] documentIds = [onCave, onOther, allowed];
        await using var scope = world.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SilexGisDbContext>();
        var access = scope.ServiceProvider.GetRequiredService<IAccessService>();
        var connection = db.Database.GetDbConnection();
        var features = await db.Features.AsNoTracking().Where(f => featureIds.Contains(f.Id)).ToListAsync();
        var documents = await db.Documents.AsNoTracking().Where(d => documentIds.Contains(d.Id)).ToListAsync();
        var refused = 0;
        foreach (var (who, id) in people)
        {
            var ctx = await AccessContextResolver.ResolveAsync(db, id);
            foreach (var action in Actions)
            {
                var ofFeatures = new HashSet<Guid>();
                foreach (var feature in features)
                {
                    if ((await access.DecideAsync(ctx, action, feature)).Allowed)
                    {
                        ofFeatures.Add(feature.Id);
                    }
                }

                var (featureSql, featureParameters) = AccessSql.FeaturePermittedFragment(ctx, action, "f");
                featureParameters.Add("candidate_ids", AccessSql.UuidArray(featureIds));
                (await connection.QueryAsync<Guid>(
                        $"SELECT f.id FROM features f WHERE f.id = ANY(@candidate_ids) AND {featureSql}", featureParameters))
                    .ToHashSet().ShouldBe(ofFeatures, ignoreOrder: true, $"{who} {action} on features");

                var ofDocuments = new HashSet<Guid>();
                foreach (var document in documents)
                {
                    if (AccessEvaluator.Decide(ctx, AccessDomain.Documents, action, await access.FactsOfAsync(document)).Allowed)
                    {
                        ofDocuments.Add(document.Id);
                    }
                }

                var (documentSql, documentParameters) = AccessSql.PermittedFragment(ctx, AccessDomain.Documents, action, "d");
                documentParameters.Add("candidate_ids", AccessSql.UuidArray(documentIds));
                (await connection.QueryAsync<Guid>(
                        $"SELECT d.id FROM documents d WHERE d.id = ANY(@candidate_ids) AND {documentSql}", documentParameters))
                    .ToHashSet().ShouldBe(ofDocuments, ignoreOrder: true, $"{who} {action} on documents");

                if (id == world.DeniedEditorId || id == world.DeniedViewerId)
                {
                    ofFeatures.ShouldNotContain(world.Cave, $"{who} {action}");
                    ofFeatures.ShouldNotContain(world.Entrance, $"{who} {action}");
                    ofDocuments.ShouldNotContain(onCave, $"{who} {action}");
                    refused++;
                }
            }
        }

        refused.ShouldBe(2 * Actions.Length);

        // The parts allowed by a rule of their own, and a deny that names Write alone.
        var part = await AccessContextResolver.ResolveAsync(db, partReader);
        (await access.DecideAsync(part, AccessAction.Read, features.Single(f => f.Id == world.Entrance))).Allowed.ShouldBeTrue();
        (await access.DecideAsync(part, AccessAction.Write, features.Single(f => f.Id == world.Entrance))).Allowed
            .ShouldBeTrue("the entrance is read by a rule of its own, and the role still writes it");
        var writer = await AccessContextResolver.ResolveAsync(db, writeDenied);
        (await access.DecideAsync(writer, AccessAction.Read, features.Single(f => f.Id == world.Cave))).Allowed.ShouldBeTrue();
        (await access.DecideAsync(writer, AccessAction.Write, features.Single(f => f.Id == world.Cave))).Allowed.ShouldBeFalse();
        (await access.DecideAsync(writer, AccessAction.Share, features.Single(f => f.Id == world.Cave))).Allowed.ShouldBeTrue();
    }

    /// <summary>
    /// The statement an update runs over the write-ups an installation already holds: one replaced
    /// by a newer one hangs on nothing, and is given its trip or camp back where the history says
    /// which it was filed on and the file's own name says the same. One the two do not agree about
    /// is left as it is.
    /// </summary>
    [Fact]
    public async Task The_update_fills_in_what_a_replaced_write_up_is_of_only_where_the_data_proves_it()
    {
        var trip = await world.TripAsync("Invented trip", world.Cave);
        var second = await world.TripAsync("Another invented trip", world.Cave);
        var camp = await CaveDenyWorld.CreatedIdAsync(await world.Owner.PostAsJsonAsync(
            "/api/v1/expeditions/", new
            {
                name = $"Invented camp {world.Marker}", startDate = "2026-07-01", endDate = "2026-07-14", visibility = "authenticated",
            }));
        var ofTrip = await world.FiledReportAsync($"/api/v1/trip-logs/{trip}/report");
        var tripNow = await world.FiledReportAsync($"/api/v1/trip-logs/{trip}/report");
        var ofCamp = await world.FiledReportAsync($"/api/v1/expeditions/{camp}/report");
        await world.FiledReportAsync($"/api/v1/expeditions/{camp}/report");
        var renamed = await world.FiledReportAsync($"/api/v1/trip-logs/{second}/report");
        await world.FiledReportAsync($"/api/v1/trip-logs/{second}/report");

        // As the installation stood before write-ups said it themselves, and one whose name no
        // longer carries the trip's mark.
        await world.DbAsync(async db =>
        {
            await db.Documents.ExecuteUpdateAsync(s => s.SetProperty(d => d.WriteUpOfId, (Guid?)null));
            await db.StoredFiles.Where(f => f.Id == renamed.FileId)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.OriginalName, "a report.docx"));
            await db.Database.ExecuteSqlRawAsync(WriteUpOfSql.Backfill.Replace("{", "{{").Replace("}", "}}"));
        });

        var filled = await world.DbAsync(db => db.Documents.AsNoTracking().ToDictionaryAsync(d => d.Id, d => d.WriteUpOfId));
        filled[ofTrip.DocumentId].ShouldBe(trip);
        filled[tripNow.DocumentId].ShouldBe(trip);
        filled[ofCamp.DocumentId].ShouldBe(camp);
        filled[renamed.DocumentId].ShouldBeNull();

        // Running it again changes nothing.
        (await world.DbAsync(db => db.Database.ExecuteSqlRawAsync(
            WriteUpOfSql.Backfill.Replace("{", "{{").Replace("}", "}}")))).ShouldBe(0);
    }
}
