// SPDX-License-Identifier: AGPL-3.0-or-later
using System.Text;
using System.Text.Json;

namespace SilexGis.Domain.Pipelines;

/// <summary>One file a build reads: its path in the repository, its hash and its size.</summary>
public sealed record TherionInputFile(string Path, string Sha256, long SizeBytes);

/// <summary>
/// <c>silexgis/therion-inputs@1</c>: every file a Therion build reads, with its hash, and the hashes
/// of the two configurations the build writes around the repository's own. Its hash is the digest
/// of everything the build reads, and the compile's reuse key is made of it.
/// </summary>
/// <param name="Reader">The reading rules' version (<see cref="TherionInputs.ReaderVersion"/>).</param>
/// <param name="Thconfig">The repository's configuration the build starts from.</param>
/// <param name="Complete">Whether <paramref name="Files"/> is every file the build reads.</param>
/// <param name="Reason">Why not, when it is not.</param>
/// <param name="Snapshot">
/// The commit's snapshot's hash when the list is not complete, so the document — and every key
/// made of it — is the commit's own; null when it is complete.
/// </param>
/// <param name="BuildConfigSha256">The hash of the configuration the build writes at the root.</param>
/// <param name="SourceConfigSha256">The hash of the copy of the repository's configuration the build writes beside it.</param>
/// <param name="Files">The files, sorted by path ordinally; empty when the reading could not tell them.</param>
public sealed record TherionInputsDocument(
    int Reader,
    string Thconfig,
    bool Complete,
    string? Reason,
    string? Snapshot,
    string BuildConfigSha256,
    string SourceConfigSha256,
    IReadOnlyList<TherionInputFile> Files);

/// <summary>The document's fixed form and its reasons.</summary>
public static class TherionInputs
{
    public const string Schema = "silexgis/therion-inputs@1";

    /// <summary>
    /// The reading rules' version. Raised by any change to what the reader takes for a word or
    /// where it looks for one, which changes every compile's key once; the step that writes the
    /// document runs on every build, so a raise reaches every key at the next build.
    /// </summary>
    public const int ReaderVersion = 1;

    /// <summary>The most files the document lists; a walk that finds more ends incomplete.</summary>
    public const int MaxFiles = 20_000;

    /// <summary>A text file the build reads is larger than the reader reads.</summary>
    public const string TextTooLarge = "text-too-large";

    /// <summary>A text is not UTF-8 and a file name is not ASCII, so names cannot be matched.</summary>
    public const string NamesNotComparable = "names-not-comparable";

    /// <summary>The walk read more text, tried more words or found more files than it may.</summary>
    public const string Budget = "budget";

    /// <summary>A file the walk reached could not be read as an ordinary file.</summary>
    public const string Unreadable = "unreadable";

    /// <summary>
    /// A top-level <c>therion.ini</c> sets Therion's search path for data files (<c>source-path</c>),
    /// which the reading does not follow.
    /// </summary>
    public const string SearchPath = "search-path";

    /// <summary>
    /// Not a failure of the reading: the build is set to compile every commit, so the commit is in
    /// the document whatever was read. The files the reading found are still listed.
    /// </summary>
    public const string Policy = "policy";

    public static IReadOnlyList<string> Reasons { get; } = [TextTooLarge, NamesNotComparable, Budget, Unreadable, SearchPath, Policy];

    /// <summary>
    /// The document's bytes: its members in the order of the schema, UTF-8 without a byte-order
    /// mark, no white space, one line feed at the end. The same document gives the same bytes on
    /// every machine and in every version that writes this schema.
    /// </summary>
    public static byte[] ToBytes(TherionInputsDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
        {
            json.WriteStartObject();
            json.WriteString("schema", Schema);
            json.WriteNumber("reader", document.Reader);
            json.WriteString("thconfig", document.Thconfig);
            json.WriteBoolean("complete", document.Complete);
            WriteNullable(json, "reason", document.Reason);
            WriteNullable(json, "snapshot", document.Snapshot);
            json.WriteString("buildConfigSha256", document.BuildConfigSha256);
            json.WriteString("sourceConfigSha256", document.SourceConfigSha256);
            json.WriteStartArray("files");
            foreach (var file in document.Files.OrderBy(f => f.Path, StringComparer.Ordinal))
            {
                json.WriteStartObject();
                json.WriteString("path", file.Path);
                json.WriteString("sha256", file.Sha256);
                json.WriteNumber("sizeBytes", file.SizeBytes);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        buffer.WriteByte((byte)'\n');
        return buffer.ToArray();
    }

    /// <summary>The bytes as text, for a reader that wants to look: the same characters <see cref="ToBytes"/> writes.</summary>
    public static string ToText(TherionInputsDocument document) => Encoding.UTF8.GetString(ToBytes(document));

    private static void WriteNullable(Utf8JsonWriter json, string name, string? value)
    {
        if (value is null)
        {
            json.WriteNull(name);
        }
        else
        {
            json.WriteString(name, value);
        }
    }
}
