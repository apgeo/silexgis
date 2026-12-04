// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// Makes the public link to a survey upload's results, as the upload's completion makes it. The
/// link's token is sealed with the host's data-protection keys, which only the web host holds, so
/// work that runs below it — a test-data run — asks the host for the link rather than minting one.
/// </summary>
public interface ISurveyUploadLinkIssuer
{
    /// <summary>Whether the installation makes and serves public links at all.</summary>
    bool InstallationOn { get; }

    /// <summary>Adds a live link for <paramref name="upload"/> to the tracked context; the caller's save commits it.</summary>
    void Issue(SurveyUpload upload, Guid createdBy, SurveyUploadLinkAudience audience);
}
