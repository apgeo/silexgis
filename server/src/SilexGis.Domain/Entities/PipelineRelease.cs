// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>How a release's commit reached the branch it was built from. Stored as smallint; append, never renumber.</summary>
public enum PipelineReleaseOrigin : short
{
    /// <summary>Pushed to the branch outside SilexGIS: nobody approved it here.</summary>
    Outside = 0,

    /// <summary>Merged by SilexGIS after an approval. Nothing writes it until changes can be approved here.</summary>
    Approved = 1,
}

/// <summary>
/// What one successful build of a linked repository's branch left: the commit, the settings it was
/// built from, the tools, and the list of files it made, each by its hash. The files stay in the
/// build store; nothing of a release is written to a cave until somebody publishes it.
/// </summary>
/// <remarks>
/// <para>
/// A result, like a build: written once and never changed afterwards, except <see cref="RunId"/>
/// going null when the build that recorded it is removed. Several builds may point at one release —
/// a commit that changes nothing a target reads reuses the compile and the release that stands.
/// </para>
/// <para>
/// Whether its files are still there is asked by their hashes, never by <see cref="RunId"/>: a
/// file lives as long as some build names it, whichever build recorded the release.
/// </para>
/// </remarks>
public class PipelineRelease : ITimestamped
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineProjectId { get; set; }

    /// <summary>1, 2, … per link, taken under the link's row lock; never reused.</summary>
    public int Number { get; set; }

    /// <summary>The build that recorded it; null once that build was removed.</summary>
    public Guid? RunId { get; set; }

    /// <summary>
    /// The caves the recording build was planned for, copied from the build when the release is
    /// written. The release, its manifest and its figures are held to them for good: somebody who
    /// cannot place one of them is not shown it, whatever the link covers later. An id that no
    /// longer names a cave is ignored.
    /// </summary>
    public Guid[] CoveredCaves { get; set; } = [];

    /// <summary>The branch it was built from.</summary>
    public required string SourceRef { get; set; }

    public required string CommitSha { get; set; }

    public DateTimeOffset? CommitTime { get; set; }

    /// <summary>The hash of the resolved definition the build was planned from.</summary>
    public required string DefinitionHash { get; set; }

    public PipelineDefinitionSource DefinitionSource { get; set; }

    /// <summary>The template the definition was made from, as name@version; null for none.</summary>
    public string? Template { get; set; }

    /// <summary>Per target, the compile step's tool version and environment (jsonb).</summary>
    public string Tools { get; set; } = "{}";

    /// <summary>
    /// Per target, what the compiler's log says of the survey — its length, its vertical range,
    /// whether it has a coordinate system, and the counts the log's summary gives (jsonb). Empty
    /// for a release of a commit that could not be compiled.
    /// </summary>
    public string Figures { get; set; } = "{}";

    /// <summary>The outputs asked for and not made, as <c>[{ "target", "output" }]</c> (jsonb).</summary>
    public string Missing { get; set; } = "[]";

    /// <summary>What the definition's checks said of the build (jsonb): figures and limits, no name and no place. Empty for none asked.</summary>
    public string Checks { get; set; } = "[]";

    /// <summary>The stages of the definition it was built by (jsonb), each with what it asks of a release. Empty for none.</summary>
    public string Stages { get; set; } = "[]";

    public PipelineReleaseOrigin Origin { get; set; } = PipelineReleaseOrigin.Outside;

    /// <summary>True when the installation could not compile: the release holds the sources only, and no output.</summary>
    public bool ArchiveOnly { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>One file of one target's output in a release's manifest.</summary>
public class PipelineReleaseOutput
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public Guid PipelineReleaseId { get; set; }

    public required string TargetId { get; set; }

    /// <summary>The output's id in the pipeline file.</summary>
    public required string OutputId { get; set; }

    /// <summary>The export catalogue's name for it; null for a file taken from the configuration's own exports.</summary>
    public string? Export { get; set; }

    /// <summary>The path the compile gave the file.</summary>
    public required string Path { get; set; }

    /// <summary>The hash of the file in the build store.</summary>
    public required string Sha256 { get; set; }

    public long SizeBytes { get; set; }

    /// <summary>0 for an output of one file; 1… for the files of an output that is a folder.</summary>
    public short Part { get; set; }

    /// <summary>
    /// What the definition asks of this output, resolved — where it is published, its title,
    /// whether it asks for the cave's current mark, whether it is also laid on the map (jsonb).
    /// May hold the place a map sheet is laid at, which is a bounding box of the cave: it is read
    /// by the sheet's writer and answered by no route.
    /// </summary>
    public string Publish { get; set; } = "{}";

    /// <summary>
    /// Gives a manifest's rows ids that sort in the order the rows are in, which is the order the
    /// manifest is read back in.
    /// </summary>
    /// <remarks>
    /// Ids made one after another do not do that by themselves: a version 7 id is ordered by its
    /// millisecond and random within it, and the rows of a manifest are made in the same one. So each
    /// row is given a millisecond of its own, counted from <paramref name="recorded"/>.
    /// </remarks>
    public static IReadOnlyList<PipelineReleaseOutput> InOrder(IEnumerable<PipelineReleaseOutput> rows, DateTimeOffset recorded)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var ordered = rows.ToList();
        for (var i = 0; i < ordered.Count; i++)
        {
            ordered[i].Id = Guid.CreateVersion7(recorded.AddMilliseconds(i));
        }

        return ordered;
    }
}
