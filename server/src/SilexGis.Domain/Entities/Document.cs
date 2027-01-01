// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Entities;

/// <summary>
/// The stable identity of a piece of content, independent of the bytes that currently
/// represent it. Four levels hang off it:
/// <code>
/// Document           title, owner/visibility trio, timestamps, audit
/// └── DocumentVersion    ordered; exactly one is current, the rest are superseded
///     └── StoredFile         one or more physical files per version
///         └── DocumentPage       ordered page rows carrying extracted text
/// </code>
/// Every stored file belongs to a version, so a photo is simply a document with one
/// version and one page. Anything that must survive a re-upload — links, cabinets,
/// comments — anchors here rather than on a file id, because file ids change with every
/// new version while this one never does.
/// </summary>
public class Document : IProtectedEntity, ITimestamped, IAuditable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    /// <summary>Human-readable name; defaults to the first upload's file name.</summary>
    public required string Title { get; set; }

    /// <summary>
    /// Which kind of document this is, naming the row that carries the metadata schema
    /// <see cref="Metadata"/> is validated against. Null means untyped: the document
    /// accepts any metadata object, which is what every upload starts as.
    /// </summary>
    public long? DocumentTypeId { get; set; }

    /// <summary>
    /// Typed, user-set metadata for this document's kind, as jsonb. Facts read out of the
    /// file itself — page count, author, embedded dates, media duration — are columns on
    /// the file rather than entries here, because those are queried and sorted on.
    /// </summary>
    public string Metadata { get; set; } = "{}";

    /// <summary>
    /// The document type's metadata-schema version this row's <see cref="Metadata"/> was
    /// last validated against. Null when the type carries no schema, or when the document
    /// has no type. A row behind its type's current version stays valid as written — it is
    /// re-checked against the version stamped here, and against the current one only when
    /// the metadata itself is rewritten.
    /// </summary>
    public int? MetadataSchemaVersion { get; set; }

    /// <summary>
    /// Primary language subtag of the text this document holds, or null when nothing has said.
    /// It picks the stemmer content search indexes and parses with, which is why it lives on the
    /// document rather than on a page: a revision replaces the bytes, not the language, and a
    /// scan and its rendition are the same words twice.
    /// <para>
    /// Detected from the text and correctable afterwards, never trusted: an unknown or wrong code
    /// costs stemming quality, not findability, because the fallback indexes language-neutrally.
    /// </para>
    /// </summary>
    public string? Language { get; set; }

    public Guid OwnerUserId { get; set; }

    public Guid? CavingGroupId { get; set; }

    public Visibility Visibility { get; set; } = Visibility.Private;

    /// <summary>
    /// The drop this document arrived in, when it arrived in one. Null for a document
    /// uploaded on its own, which is most of them.
    /// <para>
    /// This is what makes an import findable and reversible afterwards: "everything that came
    /// out of that archive" is one indexed lookup rather than a guess from timestamps, and it
    /// keeps answering after whoever did it has forgotten which afternoon it was. It is set
    /// once, when the document is created, and never moves — a document re-filed elsewhere
    /// still arrived where it arrived.
    /// </para>
    /// </summary>
    public Guid? UploadBatchId { get; set; }

    /// <summary>
    /// The phone user who added this file on a phone, by the phone's own identifier, when it came
    /// from one that said so. Set when the document is created and never moved.
    /// <para>
    /// Not a caver: who that phone user is lives in one place, the phone-user record, and is
    /// resolved through it whenever it is read — so a link made in the browser afterwards applies
    /// to every picture already here, and an unlink takes it back off them.
    /// </para>
    /// </summary>
    public Guid? CreatedByDeviceUserId { get; set; }

    /// <summary>
    /// The trip or the camp this document is a write-up of, when the application made it from one.
    /// Null for everything a person wrote or uploaded, a club's own trip report included.
    /// <para>
    /// The write-up also hangs on its trip or camp, but only until a newer one takes its place:
    /// the document is kept then, for whoever holds it, and nothing else says what it describes.
    /// Which caves it names is read through this, so a write-up of a trip into a cave denied to
    /// somebody stays kept from them after it was replaced. No foreign key, as the attachment
    /// has none: it names one of two tables, and it is a record of where the text came from.
    /// </para>
    /// </summary>
    public Guid? WriteUpOfId { get; set; }

    /// <summary>
    /// The caves a linked repository's build covered, when a person saved this document out of that
    /// build or a publication writes it (<see cref="WrittenByRepository"/>): its file may draw every one
    /// of them. Null for a document of no build.
    /// <para>
    /// It is the document's own and lasts as long as it does — not the link's, which may be deleted, nor
    /// the build's — because what it answers is asked for good: whoever may not place one of these caves that
    /// is protected does not reach the drawing through the cave it hangs on, and protecting one of them later narrows
    /// the document. A revision from another build adds that build's caves and takes none away: the
    /// earlier revisions still draw them. No foreign key, on purpose: a cave purged for good is placed by
    /// nobody, and its id staying here is what says so.
    /// </para>
    /// </summary>
    public Guid[]? BuildCaves { get; set; }

    /// <summary>
    /// Whether a linked repository's publications write this document, whether or not the repository is
    /// still linked.
    /// <para>
    /// One a person saved out of a build is that person's: they decide who reads it, and
    /// <see cref="BuildCaves"/> only keeps it from being reached through the cave it hangs on. This one
    /// is nobody's to open: it takes the audience of its cave, later publications add drawings to it over
    /// whatever caves they cover, and it is shown only to a person who may read and place every protected cave
    /// among <see cref="BuildCaves"/> and those its repository is linked to, asked at each read.
    /// </para>
    /// </summary>
    public bool WrittenByRepository { get; set; }

    /// <summary>
    /// The caves of a removed vector layer or map sheet whose file this document was, when the document
    /// outlives it: a sheet's files stay when it is deleted, and a layer's stay when something else uses
    /// another revision of them. Null for every other document.
    /// <para>
    /// While the layer or the sheet is there, its document is withheld from whoever is not shown it; this
    /// goes on saying it afterwards: whoever may not read and place each of these caves is refused the
    /// document. For a sheet it is the cave somebody tied it to; what a published one may draw beside that
    /// passes to <see cref="BuildCaves"/>, and is asked as it was of the sheet. No foreign key, for the reason above.
    /// </para>
    /// </summary>
    public Guid[]? LayerCaves { get; set; }

    /// <summary>
    /// When somebody deleted this, if they have.
    ///
    /// <para>
    /// Deleting is soft because a document is reached from many directions — attachments,
    /// albums, cabinets, links, search — and a hard delete would have to unpick all of them in
    /// one transaction while the person deleting is looking at one of them. A marked document
    /// disappears from every listing at once, which is what they asked for, and the bytes go
    /// later when nothing is going to change its mind.
    /// </para>
    /// <para>
    /// Every read path filters on this. That is a rule and not a convention: a listing that
    /// forgot would show a document the interface has already told somebody is gone.
    /// </para>
    /// </summary>
    public DateTimeOffset? DeletedAt { get; set; }

    public Guid? DeletedByUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string AuditId => Id.ToString();

    public bool IsDeleted => DeletedAt is not null;

    /// <summary>
    /// Marks the document deleted. Already deleted is left as it is, so the first deletion's
    /// moment and person stay the record of it.
    /// </summary>
    public void MarkDeleted(DateTimeOffset at, Guid? byUserId)
    {
        if (DeletedAt is not null)
        {
            return;
        }

        DeletedAt = at;
        DeletedByUserId = byUserId;
    }

    /// <summary>Puts the document back by clearing the deletion mark.</summary>
    public void MarkRestored()
    {
        DeletedAt = null;
        DeletedByUserId = null;
    }
}
