// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using SilexGis.Domain.Access;

namespace SilexGis.Api.Common;

/// <summary>
/// The bound on naming the permission groups every new account joins: may this caller change the
/// list from one to the other?
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it exists.</b> The list is a setting, and the settings are a different job from the
/// permission model: somebody who may change a mail server may hold no right over a single cave.
/// Yet a group on this list is a group whose trustees are written automatically, and where an
/// installation lets people register, or lets this caller create accounts, putting a group on it
/// and then making an account is the same act as handing that account the group. So every name put
/// on the list is bounded exactly as adding a trustee to that group is, and every name taken off
/// it exactly as taking one out.
/// </para>
/// <para>
/// <b>What nobody may do.</b> Full Administrators is refused to every caller, a full administrator
/// included. Appointing one is a decision about one person, and an installation where each new
/// account is one is never what was meant.
/// </para>
/// <para>
/// <b>Why it is an interface here.</b> The bound is the permission model's rule and is judged by
/// the permission area; the settings area only asks.
/// </para>
/// </remarks>
public interface IDefaultMembershipBound
{
    /// <summary>
    /// The refusal the save must be answered with, or null when the caller may make this change.
    /// Names standing on both lists are not judged again, except that every name kept must still
    /// name a group that accounts can be put in.
    /// </summary>
    Task<ProblemHttpResult?> RefuseAsync(
        AccessContext caller,
        IReadOnlyCollection<string> current,
        IReadOnlyCollection<string> requested,
        CancellationToken ct);
}
