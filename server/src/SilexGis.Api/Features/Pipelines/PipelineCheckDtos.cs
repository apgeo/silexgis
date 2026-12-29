// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Pipelines.Checks;

namespace SilexGis.Api.Features.Pipelines;

/// <summary>What one check of a repository's definition said of one target of a build.</summary>
/// <param name="Check">The check, by its name in the catalogue; the client has the words for it.</param>
/// <param name="TargetId">The target it was made on.</param>
/// <param name="Outcome"><c>passed</c>, <c>warned</c>, <c>failed</c> or <c>not-made</c>.</param>
/// <param name="Findings">What was over a limit; empty when nothing was.</param>
/// <param name="Reason">Why it could not be made: <c>not-compiled</c>, <c>unreadable</c> or <c>too-large</c>; null when it was made.</param>
/// <param name="HoldsBack">Because of it, the build is not published by itself.</param>
public sealed record PipelineCheckResultDto(
    string Check, string TargetId, string Outcome, IReadOnlyList<PipelineCheckFindingDto> Findings, string? Reason, bool HoldsBack)
{
    internal static IReadOnlyList<PipelineCheckResultDto> Of(IEnumerable<CheckResult> results) =>
        [.. results.Select(r => new PipelineCheckResultDto(
            r.Check, r.Target, r.Outcome, [.. r.Findings.Select(f => new PipelineCheckFindingDto(f.Kind, f.Level, f.Found, f.Limit))], r.Reason, r.Blocks))];
}

/// <summary>One thing a check counted that was over its limit.</summary>
/// <param name="Kind">What was counted, such as <c>errors</c> or <c>loop-closure</c>.</param>
/// <param name="Level"><c>fail</c> or <c>warn</c>.</param>
/// <param name="Found">What was found: a count, a percentage or metres, as the kind says.</param>
/// <param name="Limit">The most that was allowed.</param>
public sealed record PipelineCheckFindingDto(string Kind, string Level, double Found, double Limit);
