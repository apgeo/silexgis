// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Globalization;
using System.Security.Cryptography;
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Pipelines.Publishing;

/// <summary>
/// The tag a publication leaves on its release's commit in a repository on the installation's own
/// git server, so whoever clones the repository sees in their own git client what was published and
/// when.
/// </summary>
/// <remarks>
/// <para>
/// A mirror: SilexGIS reads nothing back from it. One tag for each publication, never moved — a
/// client that has fetched a tag does not see it move.
/// </para>
/// <para>
/// Whoever may clone the repository reads the tag, which can be more people than see the link here,
/// so it holds numbers and a time and nothing else: no account, no cave, no name of the link. Two
/// links may build one repository; the key in the name, made from the link's id and saying nothing
/// of it, keeps their numbers apart.
/// </para>
/// </remarks>
public static class PublicationTags
{
    public const string Prefix = "silexgis/live/";

    /// <summary>The first wait before a tag that could not be written is tried again; it doubles up to <see cref="LongestRetry"/>.</summary>
    public static readonly TimeSpan FirstRetry = TimeSpan.FromMinutes(1);

    public static readonly TimeSpan LongestRetry = TimeSpan.FromHours(1);

    /// <summary>How long after the publication its tag is still tried.</summary>
    public static readonly TimeSpan TriedFor = TimeSpan.FromDays(7);

    /// <summary>The tag has not been written yet and is tried again.</summary>
    public const string RetryingCode = "pipeline_publish.tag_retrying";

    /// <summary>The tag could not be written for as long as it is tried.</summary>
    public const string FailedCode = "pipeline_publish.tag_failed";

    /// <summary>The repository has a tag of that name on another commit; it is left as it is.</summary>
    public const string NameTakenCode = "pipeline_publish.tag_name_taken";

    /// <summary><c>silexgis/live/&lt;key&gt;/&lt;publication's number, five digits&gt;</c>: names of one link sort in the order it published.</summary>
    public static string NameOf(Guid projectId, int publicationNumber) =>
        string.Create(CultureInfo.InvariantCulture, $"{Prefix}{KeyOf(projectId)}/{publicationNumber:D5}");

    /// <summary>What the tag says: the release's and the publication's numbers, the kind and the time.</summary>
    public static string MessageOf(int releaseNumber, int publicationNumber, PipelinePublicationKind kind, DateTimeOffset publishedAt) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"Published by SilexGIS\n\nrelease: {releaseNumber}\npublication: {publicationNumber}\nkind: {(kind == PipelinePublicationKind.Rollback ? "rollback" : "publish")}\ntime: {publishedAt.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}\n");

    /// <summary>The wait before the <paramref name="retry"/>-th retry, counted from one.</summary>
    public static TimeSpan DelayBefore(int retry)
    {
        var delay = FirstRetry;
        for (var i = 1; i < retry && delay < LongestRetry; i++)
        {
            delay += delay;
        }

        return delay < LongestRetry ? delay : LongestRetry;
    }

    private static string KeyOf(Guid projectId) =>
        Convert.ToHexStringLower(SHA256.HashData(projectId.ToByteArray(bigEndian: true)))[..8];
}
