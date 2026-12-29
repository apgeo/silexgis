// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.AspNetCore.Http.HttpResults;
using SilexGis.Infrastructure.Features;

namespace SilexGis.Api.Common;

/// <summary>The one refusal every route that edits an entrance gives to somebody who holds it and not its cave.</summary>
public static class EntranceRefusals
{
    /// <summary>What was asked would change the cave: which entrance is its main one, or where that one stands.</summary>
    public static ProblemHttpResult CaveWriteRequired() =>
        ApiProblems.Forbidden(
            EntranceRights.CaveWriteRequiredCode,
            "The cave is drawn where its main entrance is, so this also needs the right to edit the cave.");
}
