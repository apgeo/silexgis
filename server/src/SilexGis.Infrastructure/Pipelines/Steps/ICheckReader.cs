// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;
using SilexGis.Domain.Pipelines.Checks;

namespace SilexGis.Infrastructure.Pipelines.Steps;

/// <summary>
/// Counts what one check of <see cref="PipelineChecks"/> looks at, from what one target's compile
/// left. One reader per check: a new check is an entry in the catalogue and a reader registered
/// beside these.
/// </summary>
/// <remarks>
/// A reader starts no process and answers for whatever it is given: a file that cannot be read is
/// an answer (<see cref="CheckMeasure.Not"/>), never an error of the build. What it counts is
/// figures; it answers no name and no place. A reader of the repository's own text must hold that
/// text to limits on its size and its nesting before anything parses it.
/// </remarks>
public interface ICheckReader
{
    /// <summary>The check's name in the catalogue.</summary>
    string Check { get; }

    /// <param name="compiled">The files the target's compile left, on every port.</param>
    /// <param name="ct">Cancelled when the build is stopped.</param>
    Task<CheckMeasure> MeasureAsync(IReadOnlyList<PipelineArtefact> compiled, CancellationToken ct);
}
