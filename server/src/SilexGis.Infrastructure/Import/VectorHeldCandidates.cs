// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Import;

namespace SilexGis.Infrastructure.Import;

/// <summary>
/// What a vector file's confirmation waits for a reviewer with, wherever it is held from: the
/// confirmation route of an account under review, or a test-data run that leaves an import
/// waiting as such an account would.
/// </summary>
public static class VectorHeldCandidates
{
    /// <summary>The section a held vector file's lines are filed under.</summary>
    public const string Section = "vectorFile";

    /// <summary>The candidates a held vector confirmation waits with: every selected row not set aside.</summary>
    public static IReadOnlyList<HeldCandidate> CandidatesOf(
        IReadOnlyList<long> selection,
        IReadOnlyDictionary<long, ImportDecision> decisions,
        IReadOnlyDictionary<long, string?> names,
        bool locationProtected)
    {
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(decisions);
        ArgumentNullException.ThrowIfNull(names);
        return [.. selection.Distinct()
            .Select(id => (Id: id, Decision: decisions.GetValueOrDefault(id) ?? new ImportDecision()))
            .Where(c => c.Decision.Action != ImportDecisionAction.Skip)
            .Select(c => new HeldCandidate(
                ImportCommitService.KeyOf(c.Id),
                c.Decision.Name ?? names.GetValueOrDefault(c.Id),
                c.Decision,
                c.Decision.AttachToFeatureId is { } target ? [target] : [],
                locationProtected))];
    }
}
