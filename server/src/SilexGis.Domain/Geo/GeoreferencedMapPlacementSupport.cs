// SPDX-License-Identifier: AGPL-3.0-or-later
namespace SilexGis.Domain.Geo;

/// <summary>
/// How a map sheet made from a repository build may be placed on this server: the values a pipeline
/// file's <c>placement</c> may take, and whether placing by the build's bounding box is built. The one
/// place the file's checker, the checker on the command line and a publication's plan read it from.
/// </summary>
/// <remarks>
/// <para>
/// Placing by the bounding box is not built. Therion's <c>bbox</c> export writes the smallest and
/// largest longitude and latitude of the survey's stations — four numbers, a box drawn square to the
/// meridians — while the plan's page is drawn square to the survey's grid, with the symbols' and the
/// walls' widths around the stations and, in the ordinary layout, a header and a margin besides. The
/// box's corners are neither the page's corners nor the drawing's, and nothing else in the same build
/// says how far they are from them.
/// </para>
/// <para>
/// It is not needed either: a plan Therion writes as a PDF for a survey with a coordinate system
/// carries its own georeferencing — the stations' corner positions on the page matched to where they
/// lie, in the survey's coordinate system — which the sheet feature reads as the document's own
/// place. Such a sheet is on the map as soon as it is drawn; one of a survey without a coordinate
/// system waits to be placed by hand, once, and keeps that place when it is replaced.
/// </para>
/// </remarks>
public static class GeoreferencedMapPlacementSupport
{
    /// <summary>Placed by the document's own georeferencing when it has some, otherwise by hand, once.</summary>
    public const string Manual = "manual";

    /// <summary>Placed by the corners of the build's bounding-box export.</summary>
    public const string Bbox = "bbox";

    /// <summary>Whether <see cref="Bbox"/> is accepted on this server. It is not: see the remarks.</summary>
    public const bool BboxBuilt = false;

    /// <summary>The stable code a pipeline file's check answers for a placement this server does not build.</summary>
    public const string UnsupportedCode = "pipeline.file_placement_unsupported";

    /// <summary>Whether a pipeline file may ask for <paramref name="placement"/> on this server.</summary>
    public static bool Accepts(string? placement) =>
        placement is null or Manual || (placement == Bbox && BboxBuilt);
}
