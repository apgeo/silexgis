// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Shouldly;
using SilexGis.Api.Features.Pipelines;
using SilexGis.Api.Tests.Support;

namespace SilexGis.Api.Tests;

/// <summary>
/// The survey data routes answer names, counts and whole metres, never a place: for a placed survey,
/// no number of any answer of any data route is a coordinate of a station, an entrance or the cave,
/// and no type those routes answer has a member that could carry one. The one answer that shows places
/// is the move of an entrance, which has its own rules and its own tests.
/// </summary>
/// <remarks>Every account, cave, repository and place is invented.</remarks>
public sealed class PipelineDataNoCoordinateTests(PostgresFixture postgres) : IAsyncLifetime, IClassFixture<PostgresFixture>
{
    private StationTestWorld world = null!;

    public async ValueTask InitializeAsync() => world = await StationTestWorld.CreateAsync(
        postgres.ConnectionString, caveAt: (25.4321, 45.4321), stationsAt: (25.4322, 45.4322));

    public async ValueTask DisposeAsync() => await world.DisposeAsync();

    [Fact]
    public async Task No_answer_of_a_data_route_holds_a_coordinate_of_a_station_an_entrance_or_the_cave()
    {
        var coordinates = await CoordinatesAsync();
        coordinates.Count.ShouldBeGreaterThan(8);
        var session = await world.World.World.DbAsync(db => db.PipelineSurveySessions.AsNoTracking()
            .FirstAsync(s => s.PipelineProjectId == world.World.LinkId));
        var answers = new List<(string What, string Body)>();

        foreach (var path in new[]
        {
            world.Data,
            $"{world.Data}/people",
            $"{world.Data}/sessions",
            $"{world.Data}/sessions/{session.Id}/trips",
            $"{world.Data}/sessions/{session.Id}/new-trip",
            $"{world.Data}/stations?kind=entrance",
            $"{world.Data}/stations?kind=lead",
            $"{world.Data}/stations?kind=lead&state=open",
            $"/api/v1/caves/{world.CaveId}/pipeline-projects",
        })
        {
            var answer = await world.Owner.GetAsync(path);
            answer.StatusCode.ShouldBe(HttpStatusCode.OK, path);
            answers.Add((path, await answer.Content.ReadAsStringAsync()));
        }

        // The acts' answers too: a station bound to the entrance, one made a lead, one ignored and opened again.
        var entrance = await world.ActAsync("ent.1", new { action = "bind", featureId = world.EntranceId });
        var lead = await world.ActAsync("lead.1", new { action = "create", name = "Invented lead" });
        var ignored = await world.ActAsync("lead.1", new { action = "unbind" });
        var source = await world.Owner.PostAsJsonAsync($"{world.Data}/stations/source", new { target = StationTestWorld.Target, output = "lox", preview = true });
        foreach (var (what, response) in new[] { ("bind", entrance), ("create", lead), ("unbind", ignored), ("source", source) })
        {
            response.StatusCode.ShouldBe(HttpStatusCode.OK, $"{what}: {await response.Content.ReadAsStringAsync()}");
            answers.Add((what, await response.Content.ReadAsStringAsync()));
        }

        foreach (var (what, body) in answers)
        {
            var numbers = new List<double>();
            using (var document = JsonDocument.Parse(body))
            {
                Numbers(document.RootElement, numbers);
            }

            var found = numbers.Where(n => coordinates.Any(c => Math.Abs(n - c) < 1e-7)).ToList();
            found.ShouldBeEmpty($"{what} answered a coordinate");
        }
    }

    [Fact]
    public void No_type_the_data_routes_answer_has_a_member_that_could_hold_a_place()
    {
        Type[] answered =
        [
            typeof(PipelineDataDto), typeof(TargetDataDto), typeof(PipelineDataSummaryDto),
            typeof(SurveyPersonDto), typeof(SurveySessionDto), typeof(SessionPersonDto), typeof(TripSuggestionDto),
            typeof(NewTripDraftDto),
            typeof(StationEvidenceDto), typeof(PipelineDataStationSourceDto), typeof(FeatureRefDto), typeof(CaverRefDto), typeof(TripRefDto),
        ];
        string[] placeWords = ["geom", "coordinate", "position", "latitude", "longitude", "lat", "lon", "lng", "bbox", "extent", "point", "x", "y", "z"];
        var refused = new List<string>();
        var seen = new HashSet<Type>();
        var pending = new Queue<Type>(answered);
        while (pending.TryDequeue(out var type))
        {
            if (!seen.Add(type))
            {
                continue;
            }

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                var name = property.Name.ToLowerInvariant();
                var member = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (typeof(Geometry).IsAssignableFrom(member) || placeWords.Any(w => name == w || name.StartsWith(w, StringComparison.Ordinal) && w.Length > 2))
                {
                    refused.Add($"{type.Name}.{property.Name}");
                }

                foreach (var inner in member.IsGenericType ? member.GetGenericArguments() : [member])
                {
                    if (inner.Namespace?.StartsWith("SilexGis", StringComparison.Ordinal) == true)
                    {
                        pending.Enqueue(inner);
                    }
                }
            }
        }

        refused.ShouldBeEmpty();
        seen.Count.ShouldBeGreaterThanOrEqualTo(answered.Length);
    }

    /// <summary>Every coordinate the world placed: the model's stations, the cave's entrance, the cave's own point.</summary>
    private Task<List<double>> CoordinatesAsync() => world.World.World.DbAsync(async db =>
    {
        var stations = await db.SurveyStations.AsNoTracking().Where(s => s.SurveyModelId == world.Model.Id).Select(s => s.Position).ToListAsync();
        var features = await db.Features.AsNoTracking()
            .Where(f => (f.Id == world.CaveId || f.AncestorIds.Contains(world.CaveId)) && f.Geom != null)
            .Select(f => f.Geom!).ToListAsync();
        return stations.Cast<Geometry>().Concat(features)
            .SelectMany(g => g.Coordinates)
            .SelectMany(c => new[] { c.X, c.Y })
            .Where(v => Math.Abs(v) > 1)
            .Distinct()
            .ToList();
    });

    private static void Numbers(JsonElement element, List<double> into)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                into.Add(element.GetDouble());
                break;
            case JsonValueKind.String when double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var spelled):
                into.Add(spelled);
                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Numbers(item, into);
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    Numbers(property.Value, into);
                }

                break;
        }
    }
}
