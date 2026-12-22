// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Publishing;

/// <summary>
/// A release as the publication planner reads it: its targets, the files of each output, what the
/// definition asks of each, what was asked for and not made, and the figures its log gave.
/// </summary>
/// <param name="Number">The release's number within its link.</param>
/// <param name="Targets">The targets it was built for.</param>
/// <param name="Outputs">One entry per file of an output.</param>
/// <param name="Missing">The outputs asked for and not made.</param>
/// <param name="Figures">Per target, what its compile's log measured.</param>
/// <param name="ArchiveOnly">True when the server could not compile: sources only, no outputs.</param>
public sealed record ReleaseManifest(
    int Number,
    IReadOnlyList<string> Targets,
    IReadOnlyList<ManifestOutput> Outputs,
    IReadOnlyList<MissingOutput> Missing,
    IReadOnlyDictionary<string, TargetFigures> Figures,
    bool ArchiveOnly);

/// <summary>One file of a target's output.</summary>
/// <param name="TargetId">The target.</param>
/// <param name="OutputId">The output's id.</param>
/// <param name="Export">The catalogue name; null for a file the configuration exported itself.</param>
/// <param name="Path">The path the compile named.</param>
/// <param name="Sha256">The file's hash in the build store.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="Publish">What the definition asks of it, resolved.</param>
public sealed record ManifestOutput(
    string TargetId,
    string OutputId,
    string? Export,
    string Path,
    string Sha256,
    long SizeBytes,
    OutputPublish Publish);

/// <summary>
/// What the definition asks of one output, resolved: where it goes (<c>model</c>, <c>document</c>,
/// <c>map-sheet</c>, <c>vector-layer</c> or <c>none</c>), under what title, whether a model is made
/// the cave's current one, and how a sheet is placed.
/// </summary>
public sealed record OutputPublish(string To, string? Title = null, bool Current = false, string? Placement = null)
{
    /// <summary>For an output read as data: which kinds are read, every kind filled in; null for any other output.</summary>
    public PipelineDataBind? Bind { get; init; }
}

/// <summary>An output the definition asked for that the build did not make.</summary>
public sealed record MissingOutput(string TargetId, string OutputId);

/// <summary>What a target's compile measured; any of it may be absent from the log.</summary>
public sealed record TargetFigures(double? LengthM, double? DepthM, bool Georeferenced);
