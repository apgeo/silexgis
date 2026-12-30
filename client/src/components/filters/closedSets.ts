// SPDX-License-Identifier: AGPL-3.0-or-later
import type {
  ActivityState, FeatureCategory, FeatureKind, GeofileFormat, MapKind, SurveyModelFormat, Visibility,
} from '../../api/hooks.ts';

/** The values of one of the server's enumerations, in this order; the type check misses any left out. */
const every = <T extends string>(values: Record<T, true>): readonly string[] => Object.keys(values);

/** The closed sets: their values are the application's own words, translated rather than fetched. */
export const CLOSED_SETS: Record<string, readonly string[]> = {
  featureKinds: every<FeatureKind>({ generic: true, cave: true, caveEntrance: true, centerline: true }),
  featureCategories: every<FeatureCategory>({ surface: true, underground: true, area: true, structure: true }),
  visibilities: every<Visibility>({ private: true, cavingGroup: true, authenticated: true, public: true }),
  activityStates: every<ActivityState>({
    draft: true, proposed: true, planned: true, confirmed: true, done: true, published: true, cancelled: true, delayed: true,
  }),
  mapKinds: every<MapKind>({ geological: true, topographic: true, tourist: true, caveMap: true, other: true }),
  surveyModelFormats: every<SurveyModelFormat>({ lox: true, survex3d: true, stl: true, laz: true, las: true }),
  geofileFormats: every<GeofileFormat>({
    gpx: true, kml: true, geoJson: true, shapefile: true, wkt: true, wkb: true, kmz: true, csv: true,
  }),
};
