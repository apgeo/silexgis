// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Documents;

/// <summary>
/// What the bytes of an archived survey source have to look like for the file to be what its
/// name claims.
/// </summary>
public enum SurveySourceEvidence
{
    /// <summary>Characters — the source languages and the compiler's log are all plain text.</summary>
    Text = 0,

    /// <summary>A ZIP container — an exported project bundle.</summary>
    ZipArchive = 1,

    /// <summary>A LAS file — the four bytes <c>LASF</c> open every LAS and LAZ file.</summary>
    LasFile = 2,

    /// <summary>A POSIX tar archive — <c>ustar</c> at offset 257 of its first header.</summary>
    TarArchive = 3,
}

/// <summary>
/// Which raw survey sources may be archived, and how a file claiming to be one is checked.
///
/// <para>
/// A compiled survey is a derived artifact: it is what a source project produced on the day it was
/// compiled, with the compiler of that day. An installation that keeps only the compiled form
/// cannot re-compile when the toolchain moves on, so the sources are archived beside it. Nothing is
/// parsed here: what this type decides is which formats may be archived and whether a file is the
/// format its name claims, never what any of them says.
/// </para>
///
/// <para>
/// The name decides which format is <em>claimed</em>; the bytes decide whether the claim holds. A
/// list of accepted extensions on its own accepts an executable renamed to a source extension,
/// which is why every accepted kind names the evidence its content must show and
/// <see cref="ContentMatches"/> is asked before anything is recorded. The check is deliberately
/// coarse — it establishes the broad class the bytes belong to, not that the text is a valid
/// survey — because judging the contents is exactly what this archive does not do.
/// </para>
/// </summary>
public static class SurveySourceFormats
{
    /// <summary>The name claims a format nothing here accepts.</summary>
    public const string UnsupportedCode = "survey_source.format_unsupported";

    /// <summary>The name claims one format and the bytes are something else.</summary>
    public const string MismatchCode = "survey_source.content_mismatch";

    private static readonly (string Extension, SurveySourceKind Kind)[] Extensions =
    [
        // Therion's own languages: the survey data and the drawings that go with it.
        (".th", SurveySourceKind.TherionSource),
        (".th2", SurveySourceKind.TherionSource),
        (".thconfig", SurveySourceKind.TherionConfig),

        (".svx", SurveySourceKind.SurvexSource),

        // Kept because it is the only complete record of what the compilation actually did, and it
        // is lost for ever if it is not captured at upload. It is also the only archived kind whose
        // contents are read afterwards, for the loop-error table it carries.
        (".log", SurveySourceKind.TherionLog),

        // A survey app's export bundle, which is a ZIP whatever it holds inside.
        (".zip", SurveySourceKind.TopoDroidArchive),

        // A scan's point cloud. One kind for both spellings: a LAZ file is a LAS file whose
        // points are compressed, and its header — the part that is read — is the same.
        (".laz", SurveySourceKind.PointCloud),
        (".las", SurveySourceKind.PointCloud),
    ];

    /// <summary>The IANA media type of a LAS or LAZ point cloud.</summary>
    public const string PointCloudMediaType = "application/vnd.las";

    /// <summary>
    /// Whether a source of this kind may be archived on its own from the web. A point cloud may
    /// not: it arrives only as a survey upload, which reads its header and makes the model that
    /// shows it, and a cloud archived without that would be a file nothing can show.
    /// </summary>
    public static bool ArchivableOnTheWeb(SurveySourceKind kind) =>
        kind is not (SurveySourceKind.PointCloud or SurveySourceKind.LidarRawSession or SurveySourceKind.HdmSession
            or SurveySourceKind.RepositorySnapshot);

    /// <summary>The media type of a repository snapshot.</summary>
    public const string TarMediaType = "application/x-tar";

    /// <summary>The name a build's repository snapshot is archived under.</summary>
    public const string RepositorySnapshotName = "repository.tar";

    /// <summary>
    /// The media type every file of a raw scanner recording but its lidar chunks is recorded
    /// under. One survey-specific type rather than text or JSON, for the reason
    /// <see cref="MediaTypeFor"/> gives: these are a scanner's logs, kept to be processed, not
    /// prose to be indexed.
    /// </summary>
    public const string RawRecordingMediaType = "application/x-mandeye-recording";

    /// <summary>
    /// The kind a file name claims within an upload of this origin: a raw recording's files are
    /// all its original, whatever their extension, and the one session archive a scan's refined
    /// version is sent as is an HDMapping session; any other upload's are claimed by extension.
    /// </summary>
    public static SurveySourceKind? ClaimedKind(string? fileName, SurveyOrigin origin) =>
        origin switch
        {
            SurveyOrigin.Mandeye => Scans.MandeyeRecording.IsSessionName(fileName)
                ? SurveySourceKind.HdmSession
                : Scans.MandeyeRecording.Classify(fileName) is null ? null : SurveySourceKind.LidarRawSession,
            // A repository's build archives the commit it compiled as one snapshot; its outputs
            // are claimed by extension, like any upload's.
            SurveyOrigin.Therion when string.Equals(fileName, RepositorySnapshotName, StringComparison.Ordinal) =>
                SurveySourceKind.RepositorySnapshot,
            _ => ClaimedKind(fileName),
        };

    /// <summary>
    /// Whether the first bytes of a raw recording's file are what its name says: a lidar chunk
    /// is a LAS file, everything else a scanner writes beside it is text.
    /// </summary>
    public static bool RecordingContentMatches(string fileName, ReadOnlySpan<byte> header) =>
        Scans.MandeyeRecording.Classify(fileName)?.Kind == Scans.MandeyeFileKind.LidarChunk
            ? ContentMatches(SurveySourceKind.PointCloud, header)
            : ContentMatches(SurveySourceKind.TherionSource, header);

    /// <summary>The media type a raw recording's file is recorded under: a lidar chunk as a LAS file, the rest as the recording's own.</summary>
    public static string RecordingMediaType(string fileName) =>
        Scans.MandeyeRecording.Classify(fileName)?.Kind == Scans.MandeyeFileKind.LidarChunk
            ? PointCloudMediaType
            : RawRecordingMediaType;

    /// <summary>The extensions the web's archive route accepts: every accepted one but the point cloud's.</summary>
    public static IReadOnlyList<string> WebAcceptedExtensions { get; } =
        [.. Extensions.Where(e => ArchivableOnTheWeb(e.Kind)).Select(e => e.Extension).Distinct(StringComparer.Ordinal)];

    /// <summary>Every extension this archive accepts, lower-cased and dotted.</summary>
    public static IReadOnlyList<string> AcceptedExtensions { get; } =
        [.. Extensions.Select(e => e.Extension).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// The kind the file name claims, or null when nothing here accepts that name. The extension
    /// is read from the last dot, so a name with no extension claims nothing.
    /// </summary>
    public static SurveySourceKind? ClaimedKind(string? fileName)
    {
        var extension = ExtensionOf(fileName);
        if (extension is null)
        {
            return null;
        }

        foreach (var (candidate, kind) in Extensions)
        {
            if (string.Equals(candidate, extension, StringComparison.Ordinal))
            {
                return kind;
            }
        }

        return null;
    }

    /// <summary>What a file of this kind must be, for the refusal to say what was expected.</summary>
    public static SurveySourceEvidence EvidenceFor(SurveySourceKind kind) => kind switch
    {
        SurveySourceKind.TopoDroidArchive or SurveySourceKind.HdmSession => SurveySourceEvidence.ZipArchive,
        SurveySourceKind.PointCloud => SurveySourceEvidence.LasFile,
        SurveySourceKind.RepositorySnapshot => SurveySourceEvidence.TarArchive,
        _ => SurveySourceEvidence.Text,
    };

    /// <summary>
    /// Whether the first bytes of the file are consistent with the kind its name claims.
    ///
    /// <para>
    /// Text is accepted only when no binary signature claimed the bytes first: a format that is
    /// recognisably something else is that thing, whatever its name says, and every such format is
    /// already named by the shared signature table. The declared media type takes no part — it is
    /// supplied by whoever is uploading, exactly like the name, so letting it vouch for the bytes
    /// would leave the same hole this check exists to close.
    /// </para>
    /// </summary>
    /// <param name="header">
    /// The first bytes of the file, up to <see cref="FileFormats.HeaderBytes"/>.
    /// </param>
    public static bool ContentMatches(SurveySourceKind kind, ReadOnlySpan<byte> header)
    {
        var signature = FileFormats.FromHeader(header);
        return EvidenceFor(kind) switch
        {
            SurveySourceEvidence.ZipArchive =>
                signature is not null
                && string.Equals(
                    signature.MimeType, FileFormats.ZipContainerMimeType, StringComparison.Ordinal),
            // The shared signature table does not know LAS, so the file's own magic is asked for
            // here: the reader that follows checks the rest of the header.
            SurveySourceEvidence.LasFile => signature is null && header.StartsWith("LASF"u8),
            SurveySourceEvidence.TarArchive => header.Length >= 262 && header[257..262].SequenceEqual("ustar"u8),
            _ => signature is null && FileFormats.LooksLikeText(header),
        };
    }

    /// <summary>
    /// The media type an archived source of this kind is recorded under.
    ///
    /// <para>
    /// Survey-specific types rather than <c>text/plain</c>, because these files are survey data
    /// kept to be re-compiled, not prose kept to be read: recording them as text would enrol every
    /// one of them in the text-extraction path, which would index a survey's station names as
    /// searchable prose. The compilation log is read for the figures it reports, and that reading
    /// is a different path with a different answer to who may see the result.
    /// </para>
    /// </summary>
    public static string MediaTypeFor(SurveySourceKind kind) => kind switch
    {
        SurveySourceKind.TherionSource => "application/x-therion",
        SurveySourceKind.TherionConfig => "application/x-therion-config",
        SurveySourceKind.TherionLog => "application/x-therion-log",
        SurveySourceKind.SurvexSource => "application/x-survex",
        SurveySourceKind.TopoDroidArchive or SurveySourceKind.HdmSession => FileFormats.ZipContainerMimeType,
        SurveySourceKind.PointCloud => PointCloudMediaType,
        SurveySourceKind.RepositorySnapshot => TarMediaType,
        _ => FileFormats.UnknownMimeType,
    };

    /// <summary>
    /// What the file was expected to contain, in words worth putting in front of whoever
    /// uploaded it.
    /// </summary>
    public static string ExpectedContent(SurveySourceKind kind) => EvidenceFor(kind) switch
    {
        SurveySourceEvidence.ZipArchive => "a ZIP archive",
        SurveySourceEvidence.LasFile => "a LAS or LAZ point cloud",
        SurveySourceEvidence.TarArchive => "a tar archive",
        _ => "a text file",
    };

    private static string? ExtensionOf(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return null;
        }

        var name = Path.GetFileName(fileName);
        var dot = name.LastIndexOf('.');
        return dot <= 0 || dot == name.Length - 1 ? null : name[dot..].ToLowerInvariant();
    }
}
