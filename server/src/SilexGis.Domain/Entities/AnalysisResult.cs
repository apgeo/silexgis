// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>
/// The last answer of an analysis that is too slow to work out at every page view, kept with the
/// mark of what it was computed from.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only a result that does not depend on who asked may be kept here.</b> One reader's request
/// writes the row and another's reads it, so whoever reads it applies the asking reader's own rights
/// first, on every request, exactly as if it were about to compute. Nothing that names, counts or
/// leaves out things by the reader's rights belongs in <see cref="Result"/>, and neither does a name:
/// names are read afresh.
/// </para>
/// <para>
/// There is one row for each subject and kind. A changed input gives another
/// <see cref="Fingerprint"/>, the row then answers nobody, and the next computation replaces it, so
/// nothing has to be told that a survey changed and no old rows gather. The row goes with either of
/// the features it is about.
/// </para>
/// </remarks>
public class AnalysisResult
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>One of <see cref="Geo.AnalysisResultKinds"/>.</summary>
    public required string Kind { get; set; }

    /// <summary>The feature the result is about.</summary>
    public Guid SubjectId { get; set; }

    /// <summary>The second feature, for a result about two; null for a result about one.</summary>
    public Guid? OtherSubjectId { get; set; }

    /// <summary>What it was computed from; see <see cref="Geo.AnalysisFingerprint"/>.</summary>
    public required string Fingerprint { get; set; }

    /// <summary>The figures, as JSON of the kind's own record.</summary>
    public required string Result { get; set; }

    public DateTimeOffset ComputedAt { get; set; }
}
