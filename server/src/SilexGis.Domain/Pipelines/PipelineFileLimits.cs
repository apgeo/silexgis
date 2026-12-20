// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines;

/// <summary>
/// What a server allows a pipeline definition that the file's own schema cannot say: how many
/// targets one repository may have.
/// </summary>
/// <param name="MaxTargets">The most targets one definition may have, from one to <see cref="MostTargets"/>.</param>
public sealed record PipelineFileLimits(int MaxTargets)
{
    /// <summary>The most targets the file's format allows, whatever a server allows.</summary>
    public const int MostTargets = 16;

    /// <summary>
    /// The widest limits: every target the format allows. What a check made away from any server —
    /// the command-line checker, a template's own check — holds a definition to.
    /// </summary>
    public static PipelineFileLimits Widest { get; } = new(MostTargets);

    /// <summary>This server's limits, with <paramref name="maxTargets"/> held to one to <see cref="MostTargets"/>.</summary>
    public static PipelineFileLimits ForServer(int maxTargets) => new(Math.Clamp(maxTargets, 1, MostTargets));
}
