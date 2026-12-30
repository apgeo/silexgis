// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using SilexGis.Domain.Terrain;

namespace SilexGis.Api.Common;

/// <summary>
/// The refusal of a run over the ground that would put its asker past <see cref="TerrainRunLimits"/>,
/// the same for every kind of run.
/// </summary>
public static class TerrainRunGate
{
    /// <param name="routePrefix">The route's code prefix, e.g. <c>terrain_flow</c>.</param>
    /// <param name="waiting">How many the account has waiting or being computed.</param>
    /// <param name="kept">How many it has altogether.</param>
    public static ProblemHttpResult? Refusal(string routePrefix, int waiting, int kept)
    {
        if (waiting >= TerrainRunLimits.MaxWaiting)
        {
            return ApiProblems.Conflict(
                routePrefix + ".too_many_waiting",
                FormattableString.Invariant(
                    $"You already have {TerrainRunLimits.MaxWaiting} waiting or being computed. Wait for one to finish, or delete one."),
                "limit",
                TerrainRunLimits.MaxWaiting);
        }

        return kept >= TerrainRunLimits.MaxKept
            ? ApiProblems.Conflict(
                routePrefix + ".too_many_kept",
                FormattableString.Invariant(
                    $"You keep {TerrainRunLimits.MaxKept} already, which is the most one account may. Delete one first."),
                "limit",
                TerrainRunLimits.MaxKept)
            : null;
    }
}
