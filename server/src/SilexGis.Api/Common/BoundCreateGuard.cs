// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain;
using SilexGis.Domain.Access;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Api.Common;

/// <summary>
/// Whether an upload may create a row of its domain, and bind it to the caving group it names.
/// </summary>
/// <remarks>
/// The group named on an upload is part of the question, not an afterthought: it is what lets a
/// ruleset granting a club's own content admit its members, rather than requiring an
/// installation-wide right to add anything at all. Binding is guarded on its own terms — belonging
/// to the group, or holding a rule that names its content — so naming a group cannot be a way
/// into one.
/// </remarks>
public static class BoundCreateGuard
{
    /// <param name="groupNotFoundCode">What the domain calls a caving group that does not exist.</param>
    public static async Task<ProblemHttpResult?> RefusalAsync(
        AccessContext ctx,
        SilexGisDbContext db,
        AccessDomain domain,
        Guid? cavingGroupId,
        string groupNotFoundCode,
        CancellationToken ct)
    {
        if (cavingGroupId is { } requestedGroupId)
        {
            if (!await db.CavingGroups.AsNoTracking().AnyAsync(g => g.Id == requestedGroupId, ct))
            {
                return ApiProblems.BadRequest(groupNotFoundCode, "The caving group does not exist.");
            }

            if (!CavingGroupBindingRules.MayBind(ctx, domain, requestedGroupId))
            {
                return ApiProblems.Forbidden(CavingGroupBindingRules.ForbiddenCode);
            }
        }

        return CreateRules.MayCreate(ctx, domain, cavingGroupId)
            ? null
            : ApiProblems.Forbidden(CreateRules.ForbiddenCode);
    }
}
