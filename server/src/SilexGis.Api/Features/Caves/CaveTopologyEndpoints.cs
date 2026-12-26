// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Permissions;
using SilexGis.Infrastructure.Persistence;
using SilexGis.Infrastructure.Surveys;

namespace SilexGis.Api.Features.Caves;

/// <summary>
/// The shape of a cave's passage network — how many loops it holds, how its passages meet, how
/// evenly they run — as the figures the karst literature uses to tell one kind of cave from
/// another.
///
/// <para>
/// <b>Answered to everyone who may read the cave, whether or not they may place it exactly.</b>
/// The figures say how the passages are joined and how evenly they run, never where they lie, so a
/// reader kept from a protected cave's position may still learn what kind of network it is — and
/// with it that the cave has been surveyed, which the installation's owner accepted. A cave the
/// caller may not read is "no such cave", never "you may not". Anything positional — the survey
/// drawn, altitudes, the ground above, the distance to another cave — stays behind the
/// exact-location gate on its own routes.
/// </para>
/// <para>
/// <b>A cave with no measured network is answered, not refused.</b> That is the ordinary state of
/// most caves, and a reader without exact location cannot see the uploads that would tell the page
/// whether to ask, so the page asks every readable cave and is told "nothing measured" as a 200 with
/// no figures rather than as an error on every such page's console.
/// </para>
/// <para>
/// <b>Read back rather than computed on demand.</b> The contraction and the betweenness behind
/// these figures are superlinear in the station count, so they are measured when the file is read
/// and stored beside it, written and rewritten inside the same transaction as the stations and
/// shots. A cave whose survey has not been read, or whose file held no network, has no figures
/// rather than figures of zero.
/// </para>
/// <para>
/// <b>Every answer carries what the reading dropped and merged.</b> A network that silently lost
/// legs still produces entirely reasonable-looking numbers, so the two counts travel with the
/// figures rather than being available separately for anyone who thinks to ask.
/// </para>
/// </summary>
public static class CaveTopologyEndpoints
{
    public static RouteGroupBuilder MapCaveTopologyEndpoints(this RouteGroupBuilder api)
    {
        var caves = api.MapGroup("/caves").WithTags("Caves");

        caves.MapGet("/{id:guid}/topology", TopologyAsync)
            .WithValidation<CaveTopologyRequest>()
            .WithSummary(
                "The shape of one cave's passage network, for everyone who may read the cave; no "
                + "figures when the network was never measured.");

        return api;
    }

    private static async Task<Results<Ok<CaveTopologyAnswerDto>, UnauthorizedHttpResult, ProblemHttpResult>>
        TopologyAsync(
            [AsParameters] CaveTopologyRequest request,
            SilexGisDbContext db,
            IAccessContextAccessor accessAccessor,
            IAccessService access,
            CancellationToken ct)
    {
        var ctx = await accessAccessor.GetAsync(ct);
        if (ctx is null)
        {
            return TypedResults.Unauthorized();
        }

        if (await SurveyModelAccess.ShapeReadableCaveAsync(db, access, ctx, request.Id, ct) is null)
        {
            return ApiProblems.NotFound("cave.not_found");
        }

        var row = await SurveyTopologySql.ForCaveAsync(db, ctx, request.Id, ct);
        if (row is null)
        {
            // A cave that exists and that the caller may read, but whose passage network has never
            // been measured — no survey file uploaded, or one holding nothing that joins up. Not
            // "not found": that would say the cave had gone.
            return TypedResults.Ok(new CaveTopologyAnswerDto(request.Id, null));
        }

        var confirmation = await db.SurveyTopologyReferences.AsNoTracking()
            .Where(r => r.SurveyModelId == row.SurveyModelId && r.Outcome == KarstReferenceOutcome.Agrees)
            .Select(r => new KarstnetConfirmationDto(r.KarstnetVersion, r.CheckedAt))
            .FirstOrDefaultAsync(ct);

        return TypedResults.Ok(new CaveTopologyAnswerDto(request.Id, new CaveTopologyDto(
            request.Id,
            row.SurveyModelId,
            row.DroppedShotCount,
            row.MergedStationCount,
            row.NodeCount,
            row.EdgeCount,
            row.ComponentCount,
            row.ReducedNodeCount,
            row.ReducedEdgeCount,
            row.ReducedComponentCount,
            row.CyclomaticNumber,
            row.ExtremityCount,
            row.JunctionCount,
            row.Alpha,
            row.Beta,
            row.Gamma,
            row.MeanDegree,
            row.DegreeStandardDeviation,
            row.DegreeCoefficientOfVariation,
            row.CorrelationOfVertexDegree,
            row.BranchCount,
            row.LoopingBranchCount,
            row.MeanBranchLengthM,
            row.BranchLengthCoefficientOfVariation,
            row.MinBranchLengthM,
            row.MaxBranchLengthM,
            row.LengthEntropy,
            row.OrientationEntropy,
            row.OrientationEntropy3D,
            row.MeanTortuosity,
            row.AverageShortestPathLength,
            row.CentralPointDominance,
            row.AverageClusteringCoefficient,
            row.ComputedAt,
            confirmation)));
    }

}
