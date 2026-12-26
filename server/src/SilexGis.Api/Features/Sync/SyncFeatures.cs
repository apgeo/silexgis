// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Api.Common;
using SilexGis.Domain.Access;
using SilexGis.Domain.Settings;

namespace SilexGis.Api.Features.Sync;

/// <summary>
/// The optional parts of the contract, announced by name in the capabilities answer. A device
/// that meets a server serving only some of them takes the parts that are there instead of
/// failing at the first transfer — which is why reading rows is announced separately from writing
/// them, and why a build that can only be read from says so.
/// </summary>
/// <remarks>
/// The list is worked out for each request rather than fixed for the build, because some parts
/// are an installation's choice: a part an installation has switched off is not announced, and a
/// device that does not see it announced does not ask for it. Adding a name is how something new
/// reaches a device without the contract version moving — a device ignores names it does not
/// recognise.
/// </remarks>
public static class SyncFeatures
{
    public const string Download = "download";
    public const string Upload = "upload";
    public const string Documents = "documents";

    /// <summary>
    /// Photos and documents from the phone: bytes staged through the resumable transfer routes, and
    /// the upload's <c>documents</c> and <c>documentLinks</c> sections that name them.
    /// </summary>
    public const string DocumentUpload = "documentUpload";

    /// <summary>
    /// Phone trip recordings both ways: <c>GET /sync/sets/{id}/trips</c> and the upload's
    /// <c>tripRecordings</c> and <c>tripPoints</c> sections.
    /// </summary>
    public const string Trips = "trips";

    /// <summary>
    /// Review of an account's uploads: <c>GET /sync/sets/{id}/reviews</c>, and the upload's
    /// <c>held</c> row answer to a device that says it understands one. Served everywhere, because
    /// whether an account is under review is decided per account and can change at any time; an
    /// account that is not simply reads an empty stream.
    /// </summary>
    public const string Reviews = "reviews";

    /// <summary>
    /// Raster maps and their pins both ways: <c>GET /sync/sets/{id}/rasters</c> and the upload's
    /// <c>rasterMaps</c> and <c>rasterPins</c> sections.
    /// </summary>
    public const string Rasters = "rasters";

    /// <summary>
    /// Survey models both ways: <c>GET /sync/sets/{id}/survey-models</c> — the line plots of the
    /// set's caves handed with their exact position, and the places mapped to their stations — and
    /// the upload's <c>placeStations</c> section.
    /// </summary>
    public const string SurveyModels = "surveyModels";

    /// <summary>
    /// The survey-models stream says how each model's file is placed in the world
    /// (<c>placement</c>). A name of its own because a device that read the stream from a server
    /// without it holds a cursor past models that now have one, and reads once from the beginning
    /// when the name appears.
    /// </summary>
    public const string SurveyModelPlacement = "surveyModelPlacement";

    /// <summary>
    /// The parts every installation running this build serves, whatever it has switched — the
    /// baseline the recorded exchanges are pinned to.
    /// </summary>
    public static readonly IReadOnlyList<string> Unconditional = [Download, Upload, Documents, DocumentUpload, Trips, Reviews, Rasters, SurveyModels, SurveyModelPlacement];

    /// <summary>
    /// The people directory and the phone-user links (<c>GET /sync/people</c> and the upload's
    /// <c>people</c> section). Switchable by the installation.
    /// </summary>
    public const string People = "people";

    /// <summary>
    /// The grounds a phone may keep for its 3D view (<c>GET /sync/terrain</c>). Announced only while
    /// this installation has one to name.
    /// </summary>
    public const string TerrainGround = "terrainGround";

    /// <summary>
    /// The parts answered to one request: the unconditional ones, in their fixed order, followed by
    /// each part the installation has switched on, or has something to serve for, and this caller
    /// may use.
    /// </summary>
    /// <remarks>
    /// Both are read for every call and never cached beside the list, so switching a part off, or
    /// deleting the last ground, takes it out of the next capabilities answer.
    /// </remarks>
    public static IReadOnlyList<string> Answered(SyncSettings settings, AccessContext ctx, bool hasGround)
    {
        List<string> parts = [.. Unconditional];
        if (settings.PeopleDirectoryEnabled && CaverDirectory.MayReadPeople(ctx))
        {
            parts.Add(People);
        }

        if (hasGround)
        {
            parts.Add(TerrainGround);
        }

        return parts;
    }
}
