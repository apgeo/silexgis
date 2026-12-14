// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Activity;

/// <summary>
/// What one request was shown of protected locations: how many protected places it was given
/// exactly. Filled where that decision is made, so the activity log learns of an exact protected
/// position without every route that answers one having to say so.
/// </summary>
public sealed class ProtectedExactReads
{
    private int count;

    /// <summary>Protected places this request was allowed to see exactly.</summary>
    public int Count => count;

    public void Saw(int places) => Interlocked.Add(ref count, places);
}
