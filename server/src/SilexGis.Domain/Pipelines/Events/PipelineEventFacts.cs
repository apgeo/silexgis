// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Pipelines.Events;

/// <summary>
/// What the row of a <c>run.finished</c> keeps: ids and plain facts as they were when the build
/// ended. Never the run's error message — it can quote a log line, and a log names stations and
/// people — and never a cave: the caves a delivery is judged by are read from the run's own row.
/// </summary>
/// <param name="RunId">The build.</param>
/// <param name="Status"><c>succeeded</c>, <c>failed</c> or <c>cancelled</c>.</param>
/// <param name="Trigger"><c>poll</c>, <c>manual</c> or <c>retry</c>.</param>
/// <param name="SourceRef">The branch built.</param>
/// <param name="CommitSha">The commit built, when the fetch got that far.</param>
/// <param name="StartedAt">When the build started.</param>
/// <param name="FinishedAt">When it ended.</param>
/// <param name="ErrorCode">The build's stable code of failure.</param>
/// <param name="ReleaseNumber">The release it recorded or found standing.</param>
/// <param name="ReleaseUnchanged">Whether that release was one that stood already.</param>
public sealed record RunFinishedFacts(
    Guid RunId,
    string Status,
    string Trigger,
    string SourceRef,
    string? CommitSha,
    DateTimeOffset? StartedAt,
    DateTimeOffset FinishedAt,
    string? ErrorCode,
    int? ReleaseNumber,
    bool ReleaseUnchanged);

/// <summary>
/// What the row of a <c>release.published</c> keeps: ids and plain facts of an applied
/// publication. No cave and no person: the caves a delivery is judged by are read from the
/// publication's own row, and who published is not told.
/// </summary>
/// <param name="PublicationId">The publication.</param>
/// <param name="PublicationNumber">Its number.</param>
/// <param name="Kind"><c>publish</c> or <c>rollback</c>.</param>
/// <param name="Mode"><c>manual</c> or <c>automatic</c>.</param>
/// <param name="ReleaseNumber">The release published.</param>
/// <param name="PreviousReleaseNumber">The release the link showed before, when there was one.</param>
/// <param name="SourceRef">The branch the release was built from.</param>
/// <param name="CommitSha">The commit it was built from.</param>
/// <param name="Targets">The targets the publication covered.</param>
/// <param name="PublishedAt">When it was applied.</param>
public sealed record ReleasePublishedFacts(
    Guid PublicationId,
    int PublicationNumber,
    string Kind,
    string Mode,
    int ReleaseNumber,
    int? PreviousReleaseNumber,
    string SourceRef,
    string CommitSha,
    IReadOnlyList<string> Targets,
    DateTimeOffset PublishedAt);

/// <summary>What the row of a check keeps: nothing.</summary>
public sealed record PingFacts;
