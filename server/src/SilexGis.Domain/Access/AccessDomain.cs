// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Access;

/// <summary>
/// Resource domains access entries scope to. Stored as smallint and append-only:
/// values are part of the schema contract — never renumber, never reuse.
/// Survey models carry no access facts of their own and are governed through their
/// cave's feature row, so they have no domain here.
/// </summary>
public enum AccessDomain : short
{
    /// <summary>Every feature kind: caves, entrances, centerlines, generic — and, through
    /// their cave, 3D survey models.</summary>
    Features = 0,

    TripLogs = 1,

    Geofiles = 2,

    GeoreferencedMaps = 3,

    MapViews = 4,

    /// <summary>Stored files — the bytes, as distinct from the document identity they hang
    /// off. File access is derived from attachment targets and the uploader; the right to
    /// add one is Create in <see cref="Documents"/>, since an upload creates a document.
    /// Entries written here therefore currently decide nothing on their own, and the file
    /// routes are due to be brought under the document walk.</summary>
    Files = 5,

    MapLayers = 6,

    Tags = 7,

    // 8 governed named parallel hierarchies, which nothing ever wrote; the tables are gone and so
    // are the rules that named it. The number is spent and is never to be given to anything else.

    Taxonomies = 9,

    Cavers = 10,

    CavingGroups = 11,

    Users = 12,

    PermissionGroups = 13,

    /// <summary>Named feature sets. Part of the security surface: entries can hang on a
    /// set, so membership edits move access and are audited like entry edits.</summary>
    FeatureSets = 14,

    Settings = 15,

    MessageTemplates = 16,

    Audit = 17,

    Jobs = 18,

    /// <summary>
    /// Documents: the stable identity that versions, their files and their pages hang
    /// off. Document rows carry the owner/caving-group/visibility trio, so a document is
    /// governed like any other owned content — by entries written against it, by its
    /// owner, and by its visibility. Create here answers "who may upload a document",
    /// which for a document store is a first-class question rather than an afterthought.
    /// Document kinds are controlled vocabulary and stay under taxonomies: anyone who may
    /// author a document must not thereby be able to rewrite the metadata schema every
    /// other uploader is measured against.
    /// </summary>
    Documents = 19,

    /// <summary>
    /// Expeditions: a camp or a project that gathers many trips into one thing with one
    /// report. Expedition rows carry the owner/caving-group/visibility trio, so an
    /// expedition is governed like any other owned content.
    /// <para>
    /// It is a domain of its own rather than an arrangement governed through the trips
    /// inside it, the way an album is governed through its documents. An expedition is the
    /// natural boundary a partner club is invited across — "share this camp with them" is
    /// one act — and sharing one object needs an entry scoped to that object. An entry
    /// scoped to one object resolves what it is anchored to against the table its domain
    /// names, so an expedition id written under the trip-log domain names nothing and the
    /// entry is refused. Riding the trip domain would therefore mean giving up per-object
    /// grants on the expedition itself, which is the one thing the sharing it exists for
    /// needs.
    /// </para>
    /// </summary>
    Expeditions = 20,

    /// <summary>
    /// Checklists: the lists of what a party settles before it sets off. Checklist rows
    /// carry the owner/caving-group/visibility trio, so a checklist is governed like any
    /// other owned content — by entries written against it, by its owner, and by its
    /// audience. A list an administrator publishes for the whole installation is an
    /// ordinary row of this domain with an audience everyone falls inside, not a case of
    /// its own.
    /// <para>
    /// It is a domain of its own rather than something governed through the trips that
    /// use a list, and both halves of that are forced. An entry scoped to one object
    /// resolves what it is anchored to against the table its domain names, so a checklist
    /// id written under the trip domain names nothing and the entry is refused — which is
    /// exactly the grant "share this list with them" is made of. And the only shape left,
    /// a grant over every trip, is one flag: it would hand its holder every checklist in
    /// the installation, private ones included, and a grant meant for lists would confer
    /// read on every trip. There is no setting between the two.
    /// </para>
    /// </summary>
    Checklists = 21,

    /// <summary>
    /// Calendar events: the meetings, training, working days and deadlines a club puts in its
    /// calendar that are not trips and not camps. Event rows carry the
    /// owner/caving-group/visibility trio, so an event is governed like any other owned content —
    /// by entries written against it, by its owner, and by its audience.
    /// <para>
    /// It is a domain of its own rather than something governed through the trips that share its
    /// calendar, and that is forced rather than chosen. An entry scoped to one object resolves
    /// what it is anchored to against the table its domain names, so an event id written under
    /// the trip domain names nothing and the entry is refused — and that entry is exactly the
    /// grant "share this event with them" is made of, which is the whole of what a club calendar
    /// visible to a partner club means. The only shape left, a grant over every trip, is one
    /// flag: it would hand its holder every event in the installation, private ones included, and
    /// a grant meant for a club's meetings would confer read on every trip. There is no setting
    /// between the two.
    /// </para>
    /// </summary>
    Events = 22,
    /// <summary>
    /// Terrain: the elevation surface the 3D scene draws, and the builds that produce it.
    /// An installation-level domain like <see cref="Settings"/>, <see cref="Audit"/> and
    /// <see cref="Jobs"/> — a terrain build has no owner, no caving group and no audience,
    /// because it is an installation asset made from public elevation data and carries no
    /// cave position. So its rows hold none of the owner/caving-group/visibility facts,
    /// entries here are only ever valid at the whole-installation scope, and every check
    /// is asked of the domain rather than of a row. Execute starts a build and publishes
    /// one, Read lists builds with their status and size, Delete removes a retained build.
    /// <para>
    /// Numbered 23 rather than 21. This domain and the three above it were written on two
    /// lines of work at once, and both reached for the next free value: 21 was claimed
    /// twice. Nothing had been stored under either yet, so the collision was settled by
    /// moving this one, which had the fewer readers, and leaving 20-22 contiguous as the
    /// other line had already reserved them. Append-only resumes from here: 21 and 22 are
    /// spoken for above and are never to be reused.
    /// </para>
    /// </summary>
    Terrain = 23,

    /// <summary>
    /// Reviewing what an account placed under review uploaded from its phone or confirmed as a
    /// file import, which waits as proposals until somebody decides it. Read sees the queue and what
    /// each held batch proposes; Write decides — accepts or rejects a batch, a line of it, or the
    /// fields of a line.
    /// <para>
    /// An installation-level domain like <see cref="Terrain"/>: a held batch belongs to its
    /// uploader, but the right to judge it is not a right over the uploader's content — the
    /// content does not exist yet — so entries are only valid at the whole-installation scope and
    /// the question is asked of the domain, never of a row. Accepting still writes with the
    /// uploader's own rights, so holding this domain never lets a reviewer place anything the
    /// uploader could not have placed.
    /// </para>
    /// </summary>
    UploadReview = 24,

    /// <summary>
    /// Processing profiles shared beyond their author: the named sets of parameters a scan
    /// processing step runs with, kept for the whole installation or for one caving group.
    /// Create adds such a profile, Write edits one, Delete removes one, and Read sees every
    /// caving group's profiles rather than only those of the groups the caller belongs to.
    /// <para>
    /// An installation-level domain like <see cref="Terrain"/>: a profile carries no cave, no
    /// position and no audience column, so entries are only valid at the whole-installation
    /// scope and every check is asked of the domain, never of a row. A personal profile is
    /// outside this domain altogether — it is its author's alone, needs no entry to write, and
    /// no entry here reads it.
    /// </para>
    /// </summary>
    ScanProfiles = 25,

    /// <summary>
    /// Linked repositories: a git repository's branch built into one cave's survey. Rows carry the
    /// owner/caving-group/visibility trio, so a link is governed like other owned content — by
    /// entries written against it, by its owner, and by its audience — on top of a floor that is
    /// not the link's to lower: every question about a link is asked only of somebody who may
    /// place its cave exactly.
    /// <para>
    /// It is a domain of its own rather than something governed through the cave, because an
    /// entry scoped to one object resolves what it is anchored to against the table its domain
    /// names: a link's id written under the feature domain names nothing, so "let her build this
    /// repository" could not be granted without granting the cave. Read sees a link; Write edits
    /// its settings (and, with Write on the cave, where it fetches from); Execute builds, stops
    /// and reads logs; Delete unlinks; ManagePermissions grants and hands over. Share publishes a
    /// build into its caves, and is held only by a rule that names it — owning the link or full
    /// administration does not give it; Create and ViewExactLocation mean
    /// nothing here — linking is a change of the cave, and a link has no position of its own.
    /// </para>
    /// </summary>
    PipelineProjects = 26,

    /// <summary>
    /// The installation's own pipeline templates: versions of a settings skeleton a linked
    /// repository can take its build from. An installation-level domain like
    /// <see cref="ScanProfiles"/>: a template has no owner, no caving group and no audience, and
    /// holds no survey, so entries are only valid at the whole-installation scope and every
    /// check is asked of the domain, never of a row. Create adds a template, Write edits a draft
    /// and publishes or retires a version, Delete removes a draft; reading the catalogue needs
    /// only a session.
    /// </summary>
    PipelineTemplates = 27,
}
