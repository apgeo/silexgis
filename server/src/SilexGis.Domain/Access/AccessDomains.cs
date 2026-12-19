// SPDX-License-Identifier: AGPL-3.0-or-later
using SilexGis.Domain.Entities;

namespace SilexGis.Domain.Access;

/// <summary>Maps a protected entity to the resource domain that governs it.</summary>
public static class AccessDomains
{
    public static AccessDomain Of(IProtectedEntity entity) => entity switch
    {
        Feature => AccessDomain.Features,
        TripLog => AccessDomain.TripLogs,
        // A phone's recording of a trip is governed with the trips: one right over "the club's
        // trips" should reach the recordings they are made from, and a second domain would mean
        // writing every rule twice.
        TripRecording => AccessDomain.TripLogs,
        Geofile => AccessDomain.Geofiles,
        GeoreferencedMap => AccessDomain.GeoreferencedMaps,
        MapView => AccessDomain.MapViews,
        // A saved filter is saved workspace state like a view, and a club's rules over its saved
        // views should reach its saved filters without a second set of rules to keep in step.
        SavedFilter => AccessDomain.MapViews,
        // A cave-potential model is a kept recipe, saved workspace like a view or a filter, and
        // holds no position; what a run of it may read is decided when it runs.
        CavePotentialModel => AccessDomain.MapViews,
        Document => AccessDomain.Documents,
        // An album is an arrangement of documents and is governed with them: one right over
        // "the club's photographs" should reach the albums made of them, and a second domain
        // would mean writing every rule twice.
        Album => AccessDomain.Documents,
        Expedition => AccessDomain.Expeditions,
        Checklist => AccessDomain.Checklists,
        Event => AccessDomain.Events,
        PipelineProject => AccessDomain.PipelineProjects,
        _ => throw new ArgumentException($"No access domain for {entity.GetType().Name}.", nameof(entity)),
    };
}
