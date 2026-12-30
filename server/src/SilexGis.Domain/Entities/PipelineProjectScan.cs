// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>
/// A laser scan a linked repository's surveys are measured against, by a name: written by the
/// definition its newest build read, or by a person on the repository's page.
/// </summary>
/// <remarks>
/// <para>
/// A row is a name and says nothing of a right. Whoever may push writes the file, so the scan a row
/// names may be another cave's, or none at all; it is looked for each time the row is read, among
/// the caves the link covers then, and one that is not found there is told in one way whatever the
/// reason. That is why <see cref="CaveSurveyId"/> is no foreign key.
/// </para>
/// <para>
/// The rows of a definition are replaced as a whole when a build of the link's own branch reads it;
/// those a person wrote stay until a person removes them.
/// </para>
/// </remarks>
public class PipelineProjectScan : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineProjectId { get; set; }

    /// <summary>What the scan is called on the repository's pages.</summary>
    public required string Name { get; set; }

    /// <summary>The survey of a cave whose newest scan is meant, when there is one with this id.</summary>
    public Guid CaveSurveyId { get; set; }

    /// <summary>The target whose survey is measured.</summary>
    public required string TargetId { get; set; }

    /// <summary>In metres: nine of ten stations further from scanned rock than this is a warning; null for none.</summary>
    public double? WarnOver { get; set; }

    /// <summary>The definition names it; otherwise a person did.</summary>
    public bool FromFile { get; set; }

    /// <summary>Who named it; null for a definition's, and once the account is gone.</summary>
    public Guid? LinkedBy { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
