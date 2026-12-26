// SPDX-License-Identifier: AGPL-3.0-or-later
using Microsoft.EntityFrameworkCore;
using SilexGis.Domain.Entities;
using SilexGis.Infrastructure.Persistence;

namespace SilexGis.Infrastructure.Surveys;

/// <summary>
/// How a line plot's own file is placed in the world, whole: a point x, y, z of the file less the
/// origin, turned counter-clockwise by <paramref name="TurnDeg"/> and multiplied by
/// <paramref name="HorizontalScale"/>, is metres east and north of the anchor; its altitude is
/// <paramref name="AltitudeM"/> plus z less the origin's.
/// </summary>
/// <param name="AltitudeM">
/// The altitude of the origin; null when the file's heights are only relative to its own zero.
/// </param>
public sealed record SurveyFilePlacement(
    double OriginX,
    double OriginY,
    double OriginZ,
    double Longitude,
    double Latitude,
    double? AltitudeM,
    double TurnDeg,
    double HorizontalScale);

/// <summary>
/// What the readings of a survey model need to check where they place it, where they record what
/// the check found, and the one way back from the row to how its file is placed.
/// </summary>
public static class SurveyModelPlacement
{
    /// <summary>
    /// Where the model's cave is, as stored — its exact position, never a blurred one, because the
    /// comparison it feeds is made here on the server and only its conclusion is kept. Null for a
    /// cave with no geometry.
    /// </summary>
    public static async Task<(double Longitude, double Latitude)?> CavePositionAsync(
        SilexGisDbContext db, Guid caveFeatureId, CancellationToken ct)
    {
        var geom = await db.Features.AsNoTracking()
            .Where(f => f.Id == caveFeatureId)
            .Select(f => f.Geom)
            .FirstOrDefaultAsync(ct);
        if (geom is null || geom.IsEmpty)
        {
            return null;
        }

        var point = geom.InteriorPoint;
        return (point.X, point.Y);
    }

    /// <summary>
    /// Records what a reading found about the model's declaration, replacing what an earlier one
    /// found: null says the declaration placed the file at its cave, or that nothing better was
    /// found.
    /// </summary>
    public static void Record(SurveyModel model, SurveyPlacementAdvice? advice)
    {
        model.PlacementOffByKm = advice?.OffByKm;
        model.SuggestedSourceEpsg = advice?.SourceEpsg;
        model.SuggestsLocalMetres = advice is { UseLocalMetres: true };
        model.SuggestedOffByKm = advice?.SuggestedOffByKm;
    }

    /// <summary>
    /// Records what a reading of <paramref name="fileId"/> placed the file by, beyond the anchor,
    /// height and turn it writes itself.
    /// </summary>
    public static void RecordFile(SurveyModel model, SurveyPlacement placement, Guid fileId)
    {
        model.FileOriginX = placement.Origin.X;
        model.FileOriginY = placement.Origin.Y;
        model.FileGridScale = placement.HorizontalScale;
        model.PlacedFileId = fileId;
    }

    /// <summary>
    /// Forgets how the file is placed, for a declaration that is changed ahead of the reading that
    /// will work under it: the anchor on the row is then the new answer's, and beside the origin and
    /// scale of the old one it would place the file by half of each.
    /// </summary>
    public static void ForgetFile(SurveyModel model)
    {
        model.FileOriginX = null;
        model.FileOriginY = null;
        model.FileGridScale = null;
        model.PlacedFileId = null;
    }

    /// <summary>
    /// How the model's present file is placed, as its last reading worked it out; null when no
    /// reading of this very file kept it. Gives the cave's position away: only for a reader who may
    /// have it exactly.
    /// </summary>
    public static SurveyFilePlacement? OfFile(SurveyModel model) =>
        model.PlacedFileId == model.FileId
        && model is
        {
            FileOriginX: { } x,
            FileOriginY: { } y,
            FileGridScale: { } scale,
            Anchor: { } anchor,
            AnchorHeightM: { } height,
            AppliedRotationDeg: { } turn,
        }
            // A file's zero plane is where its heights are measured from, so its origin is always
            // at height zero; the altitude of that plane is what the row holds.
            // A file never on a grid is turned by minus nothing, which would be written "-0".
            ? new SurveyFilePlacement(
                x, y, 0, anchor.X, anchor.Y, model.AltitudesRelative ? null : height, turn == 0 ? 0 : turn, scale)
            : null;
}
