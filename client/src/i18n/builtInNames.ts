// SPDX-License-Identifier: AGPL-3.0-or-later
import type { TFunction } from 'i18next';

/**
 * The entries every installation is created with, by list, as their fixed code and the English
 * name the server stores them under. The server writes these names once, at installation, and
 * keeps the codes fixed; they are what this module recognises a built-in entry by.
 *
 * Keep in step with the server's seed lists: an entry missing here is simply shown under its
 * stored name, never wrongly.
 */
export const BUILT_IN_NAMES = {
  caveTypes: {
    cave: 'Cave',
    pit: 'Pit / Aven',
    spring_cave: 'Spring cave',
    mine: 'Mine / Artificial cavity',
    rock_shelter: 'Rock shelter',
  },
  entranceTypes: {
    natural: 'Natural',
    excavated: 'Excavated / Dug open',
    artificial: 'Artificial / Adit',
    collapsed: 'Collapsed',
  },
  rockTypes: {
    limestone: 'Limestone',
    dolomite: 'Dolomite',
    marble: 'Marble',
    gypsum: 'Gypsum',
    salt: 'Salt',
    conglomerate: 'Conglomerate',
    sandstone: 'Sandstone',
    volcanic: 'Volcanic rock',
    other: 'Other',
  },
  featureTypes: {
    sinkhole: 'Sinkhole / Doline',
    pitch: 'Pitch',
    chimney: 'Chimney',
    tunnel: 'Tunnel',
    lake: 'Lake / Pond',
    water_flow: 'Spring / Water flow',
    fracture_line: 'Fracture line / Fault',
    peak: 'Peak',
    wall: 'Wall / Crag',
    bivouac: 'Bivouac',
    exploration_point: 'Exploration point',
    desobstruction: 'Desobstruction',
    continuation: 'Continuation',
    calm: 'Calm',
    detritus: 'Detritus',
    driller: 'Drilling point',
    flag: 'Flag / Marker',
    generic: 'Generic feature',
    arrow: 'Arrow / Direction',
    stalactite: 'Stalactite / Speleothem',
    calcite_dome: 'Calcite dome',
    cave_sector: 'Cave sector',
    karst_area: 'Karst area',
    massif: 'Massif / Mountain',
    cave_system: 'Cave system',
    building: 'Building',
    work_area: 'Work area',
    cave_area: 'Cave area',
    cave_place: 'Cave place',
    surface_area: 'Surface area',
    cave: 'Cave',
    hill: 'Hill',
    geological_unit: 'Geological unit',
    structural_measurement: 'Structural measurement',
    lineament: 'Lineament',
    geophysical_line: 'Geophysical survey line',
    geophysical_anomaly: 'Geophysical anomaly',
  },
  // Permission groups are recognised by their slug, which the server keeps fixed.
  permissionGroups: {
    'full-administrators': 'Full Administrators',
    'all-users': 'All Users',
    administrators: 'Administrators',
    'caving-group-managers': 'Caving Group Managers',
    editors: 'Editors',
    reviewers: 'Reviewers',
  },
} as const;

export type BuiltInList = keyof typeof BUILT_IN_NAMES;

/**
 * The name to show for an entry of one of the built-in lists.
 *
 * A built-in entry that still carries the name it was installed with reads in the reader's
 * language, looked up by its fixed code. Once an administrator has renamed it, their words are
 * shown exactly as typed, in either language: they chose a name for their club, and a translation
 * of the name they replaced would be one nobody there uses. An entry the installation added is
 * shown under its own name.
 */
export function builtInName(list: BuiltInList, entry: { code: string; name: string }, t: TFunction): string {
  const installed = (BUILT_IN_NAMES[list] as Record<string, string>)[entry.code];
  return installed !== undefined && entry.name === installed ? t(`builtIn.${list}.${entry.code}`) : entry.name;
}

/** The same rule over a whole list, for the hooks that hand a list to many screens at once. */
export function withBuiltInNames<T extends { code: string; name: string }>(
  list: BuiltInList,
  entries: readonly T[],
  t: TFunction,
): T[] {
  return entries.map((entry) => {
    const name = builtInName(list, entry, t);
    return name === entry.name ? entry : { ...entry, name };
  });
}

/**
 * One line on what a built-in permission group is for, or null for a group the installation made.
 * "Administrators" and "Full Administrators" cannot be told apart by name alone.
 */
export function permissionGroupDescription(slug: string, t: TFunction): string | null {
  return slug in BUILT_IN_NAMES.permissionGroups ? t(`builtIn.permissionGroupDescriptions.${slug}`) : null;
}
