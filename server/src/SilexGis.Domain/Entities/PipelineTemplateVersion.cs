// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>Where a version of an installation's template stands. Stored as smallint; append, never renumber.</summary>
public enum PipelineTemplateState : short
{
    /// <summary>Being written; resolves for nobody, and is the only state a version can be deleted in.</summary>
    Draft = 0,

    /// <summary>Offered when choosing, and never changed again.</summary>
    Published = 1,

    /// <summary>No longer offered when choosing, and still resolves for every link and file that names it.</summary>
    Retired = 2,
}

/// <summary>
/// One version of a template kept by this installation, named <c>local/&lt;name&gt;@&lt;version&gt;</c>.
/// </summary>
/// <remarks>
/// <para>
/// Templates shipped with SilexGIS are constants in code, the same on every installation and
/// changed only by a release; rows are the installation's own. Not called a template because the
/// template is what a row is read into.
/// </para>
/// <para>
/// A published version is immutable and never deleted: SilexGIS cannot know which repositories'
/// files name it, and a build run again must resolve it to the same content. Editing makes a new
/// version, which starts as a draft.
/// </para>
/// </remarks>
public class PipelineTemplateVersion : ITimestamped, IAuditable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary><c>local/&lt;name&gt;</c>.</summary>
    public required string Name { get; set; }

    /// <summary>1–9999; a change of meaning is a new version.</summary>
    public int Version { get; set; }

    /// <summary>The kind of project it builds.</summary>
    public required string Kind { get; set; }

    /// <summary>Shown where a template is chosen.</summary>
    public required string Title { get; set; }

    public string? Description { get; set; }

    /// <summary>The JSON Schema of the inputs it takes.</summary>
    public string InputsSchema { get; set; } = "{}";

    /// <summary>The settings skeleton, with <c>{"$input": …}</c> placeholders.</summary>
    public string Body { get; set; } = "{}";

    /// <summary>Inputs the template was checked with when it was saved.</summary>
    public string Example { get; set; } = "{}";

    /// <summary>The canonical hash of the kind, the inputs schema and the body, as lowercase hex.</summary>
    public required string ContentHash { get; set; }

    public PipelineTemplateState State { get; set; } = PipelineTemplateState.Draft;

    /// <summary>The reference it was copied from, as a fact; null when written from nothing.</summary>
    public string? CopiedFrom { get; set; }

    /// <summary>Who made it; null once that account is gone, as the template is the installation's.</summary>
    public Guid? CreatedBy { get; set; }

    public DateTimeOffset? PublishedAt { get; set; }

    public DateTimeOffset? RetiredAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string AuditId => Id.ToString();
}
