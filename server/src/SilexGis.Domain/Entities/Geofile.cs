// SPDX-License-Identifier: AGPL-3.0-or-later
using NetTopologySuite.Geometries;

namespace SilexGis.Domain.Entities;

/// <summary>
/// An uploaded vector dataset (GPX, KML, GeoJSON, zipped shapefile, WKT/WKB). The raw
/// upload stays in the file store; a server-side import job materializes its rows into
/// <see cref="GeofileFeature"/> so the data becomes bbox-queryable and exportable.
/// </summary>
public class Geofile : IProtectedEntity, ITimestamped, IAuditable
{
    public Guid Id { get; set; } = Guid.CreateVersion7();

    public required string Name { get; set; }

    public string? Description { get; set; }

    public Guid FileId { get; set; }

    public GeofileFormat Format { get; set; }

    /// <summary>Source SRID when known; imported geometries are always stored in 4326.</summary>
    public int? Srid { get; set; }

    /// <summary>
    /// How to read a format that does not describe itself (jsonb, shape of
    /// <see cref="Import.GeofileSourceOptions"/>) — which columns of a delimited file carry the
    /// coordinates. Kept on the row rather than passed to one import, so correcting a wrong
    /// guess and reading the file again does not mean uploading it again.
    /// </summary>
    public string? SourceOptions { get; set; }

    public GeofileImportStatus ImportStatus { get; set; } = GeofileImportStatus.Uploaded;

    /// <summary>Human-readable reason the file was not read, the last time it was tried. A geofile that has rows from an earlier reading keeps them and stays Imported.</summary>
    public string? ImportError { get; set; }

    /// <summary>
    /// The hash of another file this geofile is to be read from, from the moment it is asked for until
    /// that file has taken the old one's place; it stays when the file was not taken, with
    /// <see cref="ReplacementError"/> saying why. Where a linked repository's file was refused and then
    /// one put there by hand, it is the repository's again: neither changed anything. Everything else on the row is of the file the geofile
    /// holds, so a layer in use goes on being drawn from it in the meantime.
    /// </summary>
    public string? ReplacementSha256 { get; set; }

    /// <summary>Human-readable reason the replacement was not taken; null while it is still to be read.</summary>
    public string? ReplacementError { get; set; }

    /// <summary>Whether another file is being read to take this one's place.</summary>
    public bool ReplacementPending => ReplacementSha256 is not null && ReplacementError is null;

    public int FeatureCount { get; set; }

    /// <summary>Envelope of all imported features (4326); null until imported.</summary>
    public Polygon? Bbox { get; set; }

    /// <summary>Optional client style overrides (jsonb): stroke, fill, marker, ….</summary>
    public string? Style { get; set; }

    public Guid OwnerUserId { get; set; }

    public Guid? CavingGroupId { get; set; }

    public Visibility Visibility { get; set; } = Visibility.Private;

    /// <summary>
    /// The cave a layer drawn of it is tied to (FK to the cave subtype row), or null for a layer of
    /// no cave. Set by the pipeline for the layers it makes, and by nothing else. A tied layer is
    /// withheld, as a whole, from whoever may not see that cave's exact position; it keeps the id of a
    /// cave purged for good, which nobody places.
    /// </summary>
    public Guid? CaveFeatureId { get; set; }

    /// <summary>
    /// Every cave a linked repository's publication may have drawn into this layer: the target's, every
    /// cave the repository was linked to and every cave its build covered. Null for a layer no
    /// repository wrote.
    /// <para>
    /// A build's file does not say which cave a shape belongs to, so the layer is shown only to a person
    /// who may read and place every one of them, asked at each read. The next publication adds the caves it
    /// covers and takes none away: the earlier revisions of the layer's file still draw them. No foreign
    /// key, on purpose: a cave purged for good is placed by nobody, and its id staying here says so.
    /// </para>
    /// </summary>
    public Guid[]? BuildCaves { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public string AuditId => Id.ToString();
}

/// <summary>
/// One vector row imported from a geofile. Derived, re-importable data — bigint key,
/// access control inherited from the owning geofile.
/// </summary>
public class GeofileFeature
{
    public long Id { get; set; }

    public Guid GeofileId { get; set; }

    public required Geometry Geom { get; set; }

    /// <summary>Source attributes as a JSON object (jsonb).</summary>
    public string Properties { get; set; } = "{}";
}
