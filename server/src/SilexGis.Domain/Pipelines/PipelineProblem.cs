// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines;

/// <summary>One thing wrong with a pipeline file or definition.</summary>
/// <param name="Code">A stable code; the client translates by it.</param>
/// <param name="Message">
/// A sentence written by SilexGIS, in English, from the code and the pointer. It never quotes the
/// file's text beyond a key name or an id that already passed its pattern, clipped to 40
/// characters: the file is somebody's repository.
/// </param>
/// <param name="Line">The line, counted from 1; null when the definition did not come from a file.</param>
/// <param name="Column">The column, counted from 1; null when the definition did not come from a file.</param>
/// <param name="Pointer">A JSON pointer into the document, when there is one.</param>
public sealed record PipelineProblem(string Code, string Message, int? Line = null, int? Column = null, string? Pointer = null);

/// <summary>What planning a run gave: a plan, or why there is none.</summary>
/// <param name="Plan">The plan; null when there are problems.</param>
/// <param name="Problems">Why the definition cannot be planned; empty when it can.</param>
public sealed record PlannerResult(RunPlan? Plan, IReadOnlyList<PipelineProblem> Problems)
{
    /// <summary>
    /// The outside addresses the planned definition names, after a build and after a publication;
    /// null where the source that planned it does not read a definition's steps. No part of the plan:
    /// whom a build is told to re-compiles nothing.
    /// </summary>
    public Events.LinkEventWiring? Wiring { get; init; }

    /// <summary>
    /// The scans the planned definition names, for each release's survey to be measured against; null
    /// where the source that planned it does not read a definition. No part of the plan either.
    /// </summary>
    public IReadOnlyList<PipelineScan>? Scans { get; init; }
}
