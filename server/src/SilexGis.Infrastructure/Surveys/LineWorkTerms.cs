// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// On what terms a cave's line work is read on a caller's behalf: whether being able to read the
/// cave is enough, or the caller must also be able to place it exactly.
/// </summary>
/// <remarks>
/// <para>
/// The line work is cave coordinates, every vertex of it, so by default it is read only for a
/// caller who may place the cave exactly. Some answers are computed from it and carry nothing of
/// it — how the passages are joined, how evenly they run, how steep they are on the whole — and
/// those may be given to anyone who may read the cave. The read is the same either way; what
/// differs is what the route that asked may then send.
/// </para>
/// <para>
/// <see cref="ShapeOnly"/> is for a route whose answer holds no coordinate, no drawing, no height,
/// no station name and no value measured at one place: figures over the network as a whole. A
/// route that sends any of those reads on <see cref="ExactPlacement"/>, which is why it is the
/// default and why the other value has to be asked for by name.
/// </para>
/// </remarks>
public enum LineWorkTerms
{
    /// <summary>The caller must be able to read the cave and to place it exactly.</summary>
    ExactPlacement,

    /// <summary>
    /// The caller must be able to read the cave; its exact position may be closed to them. Only for
    /// an answer made of whole-network figures, never one that passes the line work on.
    /// </summary>
    ShapeOnly,
}
